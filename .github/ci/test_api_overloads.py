import hashlib
import io
import json
import tempfile
import unittest
import zipfile
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import patch

import api_overloads as overloads
import check_stateflow_api as consumers
from collect_api_surface import match_response


class OverloadTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.sources = overloads.inventory(overloads.ROOT)
        self.name = "CoCoFlow.Runtime.Pooling"
        self.dll = b"analyzer"
        self.tool = overloads.config()
        self.inputs = dict(sha="sha", tree="tree", unity="6000.3", assemblies={})
        self.report = dict(self.inputs, selfTests=overloads.SELF_TESTS.copy(), tool=self.tool, assemblies={})
        for name, files in self.sources.items():
            self.report["assemblies"][name] = dict(
                analyzer=self.tool["analyzer"], rules=overloads.RULES, executed=True, actions=1,
                inputs={name + ext: "a" * 64 for ext in (".dll", ".rsp", ".rsp2")},
                sources=files.copy(), diagnostics=[])
        self.result = self.report["assemblies"][self.name]

    def verify(self):
        with redirect_stdout(io.StringIO()) as output:
            overloads.verify(self.report, self.inputs, self.sources)
        return output.getvalue()

    def cache(self, version="3.3.4"):
        path = self.root / "analyzer.nupkg"
        with zipfile.ZipFile(path, "w") as package:
            package.writestr(self.tool["id"] + ".nuspec", "<package><metadata><id>" + self.tool["id"] +
                             f"</id><version>{version}</version></metadata></package>")
            package.writestr(self.tool["path"], self.dll)
        self.tool["packageSha256"] = hashlib.sha256(path.read_bytes()).hexdigest()
        self.tool["dllSha256"] = hashlib.sha256(self.dll).hexdigest()
        return path

    def test_consumer_evidence_requires_every_result_and_identical_inputs(self):
        report = dict(sha="sha", tree="tree", results=consumers.expected())
        path = self.root / "consumers.json"
        for field, wrong in (("sha", "other"), ("tree", "other"), ("results", {}), ("results", {"extra": "ok"})):
            data = json.dumps({**report, field: wrong}).encode()
            path.write_bytes(data)
            self.inputs["consumersSha256"] = hashlib.sha256(data).hexdigest()
            with self.assertRaisesRegex(ValueError, "diagnostics"):
                consumers.verify(self.root, self.inputs)
        path.write_text(json.dumps(report))
        with self.assertRaisesRegex(ValueError, "digest"):
            consumers.verify(self.root, self.inputs)
        self.inputs["consumersSha256"] = hashlib.sha256(path.read_bytes()).hexdigest()
        consumers.verify(self.root, self.inputs)
        self.inputs["assemblies"]["other"] = {}
        with self.assertRaisesRegex(ValueError, "inputs"):
            consumers.verify(self.root, self.inputs)

    def test_cached_package_and_disk_dll_rechecked(self):
        path = self.cache()
        binary = overloads.install(self.root, self.tool)
        self.assertEqual(self.dll, binary.read_bytes())
        binary.write_bytes(b"corrupt")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            overloads.install(self.root, self.tool)
        path.write_bytes(b"bad package")
        with self.assertRaisesRegex(ValueError, "analyzer.nupkg"):
            overloads.install(self.root, self.tool)

    def test_wrong_package_and_embedded_dll(self):
        self.cache("3.3.3")
        with self.assertRaisesRegex(ValueError, "NuGet package identity"):
            overloads.install(self.root, self.tool)
        self.cache()
        self.tool["dllSha256"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            overloads.install(self.root, self.tool)

    def test_inventory_uses_asmref_not_just_directory_name(self):
        contracts = self.sources["CoCoFlow.Runtime.StateGraph.Contracts"]
        self.assertTrue(any(path.startswith("Runtime/StateGraph/Contracts/Instance/") for path in contracts))
        self.assertIn("Runtime/Pooling/PoolScope.cs", self.sources[self.name])
        for folder in ("Runtime", "Editor"):
            path = self.root / folder / "Test.asmdef"
            path.parent.mkdir()
            path.write_text('{"name":"Test"}')
            path.with_suffix(".asmdef.meta").write_text("guid: " + folder)
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            overloads.inventory(self.root)
        path.write_text('{"name":"Editor"}')
        with self.assertRaisesRegex(ValueError, "no C# files"):
            overloads.inventory(self.root)

    def test_only_one_matching_final_dll(self):
        folder = self.root / "Library"
        dll = folder / "ScriptAssemblies/Test.dll"
        dll.parent.mkdir(parents=True)
        dll.write_bytes(b"product")
        for index in range(2):
            rsp = folder / "Bee/artifacts" / f"{index}.dag/Test.rsp"
            rsp.parent.mkdir(parents=True)
            rsp.write_bytes(b"")
            if index == 0:
                rsp.with_suffix(".dll").write_bytes(b"stale")
                with self.assertRaisesRegex(ValueError, "found 0"):
                    match_response(self.root, "Test")
            rsp.with_suffix(".dll").write_bytes(b"product")
            if index == 0:
                self.assertEqual(rsp, match_response(self.root, "Test"))
        with self.assertRaisesRegex(ValueError, "found 2"):
            match_response(self.root, "Test")

    def test_missing_or_substituted_assembly(self):
        results = self.report["assemblies"]
        value = results.pop(self.name)
        with self.assertRaisesRegex(ValueError, self.name):
            self.verify()
        results["Other"] = value
        with self.assertRaisesRegex(ValueError, self.name):
            self.verify()

    def test_execution_self_tests_and_rules_required(self):
        for field, value in (("analyzer", "other"), ("actions", 0), ("executed", False),
                             ("rules", {"RS0026": "Warning"}), ("rules", {"RS0027": "Warning"})):
            with patch.dict(self.result, {field: value}), self.assertRaisesRegex(ValueError, "execution"):
                self.verify()
        for key in ("ambiguous", "shorter"):
            with patch.dict(self.report["selfTests"], {key: []}), self.assertRaisesRegex(ValueError, "self-tests"):
                self.verify()
        with patch.dict(self.tool, version="3.3.3"), self.assertRaisesRegex(ValueError, "identity"):
            self.verify()

    def test_wrong_candidate_or_source(self):
        for key in ("sha", "tree", "unity"):
            with patch.dict(self.report, {key: "different"}), self.assertRaisesRegex(ValueError, key):
                self.verify()
        for sources in ({}, {"Runtime/Wrong.cs": "a" * 64}, dict.fromkeys(self.result["sources"], "b" * 64)):
            with patch.dict(self.result, sources=sources), self.assertRaisesRegex(ValueError, "C# inputs"):
                self.verify()
        with patch.dict(self.result["inputs"], {self.name + ".rsp2": ""}), self.assertRaisesRegex(ValueError, "digest"):
            self.verify()
        self.inputs["assemblies"][self.name] = dict(inputs={self.name + ".dll": "b" * 64})
        with self.assertRaisesRegex(ValueError, "different .dll"):
            self.verify()

    def test_report_is_required_and_bound_to_collection(self):
        path = self.root / "overloads.json"
        data = json.dumps(self.report).encode()
        self.inputs["overloadsSha256"] = hashlib.sha256(data).hexdigest()
        with self.assertRaises(FileNotFoundError):
            overloads.check_report(self.root, self.inputs, self.sources)
        path.write_bytes(data + b" ")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            overloads.check_report(self.root, self.inputs, self.sources)
        path.write_bytes(data)
        with redirect_stdout(io.StringIO()):
            overloads.check_report(self.root, self.inputs, self.sources)

    def test_findings_annotate_without_rejecting(self):
        self.assertIn("0 warnings", self.verify())
        for rule in ("RS0026", "RS0027"):
            hit = dict(rule=rule, file="Runtime/Pooling/PoolScope.cs", line=48,
                       member="PoolScope.PrepareAsync", message="Optional\n::error::")
            self.result["diagnostics"] = [hit]
            output = self.verify()
            self.assertIn(f"::warning file=Runtime/Pooling/PoolScope.cs,line=48,title={rule}", output)
            self.assertIn(self.name + " PoolScope.PrepareAsync", output)
            self.assertNotIn("\n::error", output)
        hit["rule"] = "RS0016"
        with self.assertRaisesRegex(ValueError, "invalid diagnostic"):
            self.verify()
