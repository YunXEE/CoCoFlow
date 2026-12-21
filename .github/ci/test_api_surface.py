import hashlib
import io
import json
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
from contextlib import redirect_stdout
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import check_api_surface as api
from check_api_surface import compare, documentation_error


class ApiContractTests(unittest.TestCase):
    def test_new_missing_and_changed_api_entries_name_the_symbol(self):
        key = ("Core", "M:Core.Service.Start(System.Int32)")
        overload = ("Core", "M:Core.Service.Start")
        approved = {key: ["public void Start(int mode = 0)"]}
        self.assertFalse(compare("Core", approved, approved.copy()))
        self.assertIn("missing", compare("Core", approved, {})[0])
        self.assertIn("added", compare("Core", approved, {**approved, overload: ["public void Start()"]})[0])
        for signature in ("protected void Start(int mode = 0)", "public void Start(int mode = 1)"):
            self.assertIn("changed", compare("Core", approved, {key: [signature]})[0])

    def test_each_overload_requires_a_real_or_resolved_summary(self):
        docs = {
            "M:Start": ET.fromstring("<member><summary>Starts the service.</summary></member>"),
            "M:Start(System.Int32)": ET.fromstring('<member><inheritdoc cref="M:Start" /></member>'),
            "blank": ET.fromstring("<member><summary> </summary></member>"),
            "todo": ET.fromstring("<member><summary>TODO: write later.</summary></member>"),
            "unknown": ET.fromstring('<member><inheritdoc cref="unavailable" /></member>'),
            "implicit": ET.fromstring("<member><inheritdoc /></member>"),
        }
        for member in ("M:Start", "M:Start(System.Int32)", "implicit"):
            self.assertIsNone(documentation_error(member, docs, {"implicit": ["M:Start"]}))
        for member in ("M:Start(System.String)", "blank", "todo", "unknown", "implicit"):
            self.assertIsNotNone(documentation_error(member, docs, {}))
        for targets in (["implicit"], ["M:Start", "M:Start(System.Int32)"]):
            self.assertIsNotNone(documentation_error("implicit", docs, {"implicit": targets}))

    def test_camera_assembly_boundaries(self):
        root = api.BASELINES.parents[2]
        camera = root / "Runtime/Camera"
        component = "CoCoFlow.Runtime.Camera"
        contracts = component + ".Contracts"
        self.assertEqual((contracts, component), api.MODULES["Camera"])
        self.assertFalse((root / "Runtime/Modules/Camera").exists())
        self.assertFalse((root / "Runtime/Modules/Camera.meta").exists())
        for directory, assembly in ((camera, component), (camera / "Contracts", contracts)):
            data = json.loads((directory / (assembly + ".asmdef")).read_text())
            self.assertEqual(assembly, data["name"])
            self.assertEqual(assembly, data["rootNamespace"])
            self.assertEqual(assembly == contracts, data["noEngineReferences"])
            if assembly == contracts:
                self.assertEqual(["CoCoFlow.Runtime.StateGraph.Contracts"], data["references"])
            for source in directory.glob("*.cs"):
                self.assertIn("namespace " + assembly + "\n", source.read_text(encoding="utf-8"))
        for name in ("CameraAimCoupler", "CameraDirector", "CameraIntent", "CameraOperator", "CameraRig", "ICameraDirector"):
            self.assertTrue((camera / (name + ".cs")).is_file(), name)
        for folder in ("Runtime/Camera", "StateGraph/Runtime"):
            definition, = (root / "Tests" / folder).glob("*.asmdef")
            references = json.loads(definition.read_text())["references"]
            self.assertTrue({component, contracts, "CoCoFlow.Runtime.StateGraph.Contracts"} <= set(references))
            self.assertNotIn("CoCoFlow.Runtime.Modules.Camera", references)


class CameraGuardTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        root = Path(scratch.name)
        self.lists = root / ".github/ci/api-baselines"
        self.lists.mkdir(parents=True)
        self.args = SimpleNamespace(mode="api", inputs=root, base=api.CAMERA_BASE, head="source",
                                    head_branch=api.CAMERA_BRANCH, base_branch="dev/0.4.12")
        self.assemblies = {}
        self.owners = {}
        for module, assemblies in api.MODULES.items():
            for name in assemblies:
                key = "M:" + name + ".Start"
                entry = dict(Id=key, Owner=name, Source="Source.cs", NeedsDocs=True, Inherits="", Signature="void Start()")
                xml = f'<doc><assembly><name>{name}</name></assembly><members><member name="{key}">' \
                      '<summary>Start.</summary></member></members></doc>'
                self.assemblies[name] = dict(module=module, inputs={})
                for suffix, data in ((".dll", "binary"), (".json", json.dumps([entry])), (".xml", xml)):
                    self.write(name, suffix, data)
                if module == "StateGraph":
                    self.owners[name, name] = "Host" if name.endswith(".StateGraph") else module
        self.contract, self.component = api.MODULES["Camera"]
        records = self.collect()[0]
        api.write_lines(self.lists / "StateGraph.types.jsonl", [(*k, v) for k, v in self.owners.items()])
        self.original = {}
        for module, rows in records.items():
            path = self.lists / (module + ".jsonl")
            api.write_lines(path, rows.values())
            self.original[path.name] = path.read_bytes()
        self.digest = hashlib.sha256(self.original["Camera.jsonl"]).hexdigest()

    def write(self, name, suffix, data):
        path = self.args.inputs / (name + suffix)
        path.write_bytes(data.encode())
        self.assemblies[name]["inputs"][path.name] = hashlib.sha256(path.read_bytes()).hexdigest()

    def collect(self):
        data = dict(sha="checkout", tree="checkout", assemblies=self.assemblies)
        (self.args.inputs / "inputs.json").write_text(json.dumps(data))
        return api.collect_lists(self.args.inputs, self.owners, verify_tree=False)

    def check(self, present=False, expected_error=None):
        def git(command, *args):
            return "checkout" if command == "rev-parse" else "Camera.jsonl" if present else ""

        def read_target(command):
            ref, path = command[-1].split(":")
            expected = "source" if path.endswith("Camera.jsonl") and not present else self.args.base
            self.assertEqual(expected, ref)
            return self.original[Path(path).name]

        with patch.object(api, "BASELINES", self.lists), patch.object(api, "CAMERA_SHA256", self.digest), \
                patch.object(api, "git", git), patch.object(subprocess, "check_output", read_target), \
                patch.object(subprocess, "run", return_value=SimpleNamespace(returncode=0)), \
                redirect_stdout(io.StringIO()) as output:
            self.assertEqual(bool(expected_error), api.check(self.args), output.getvalue())
            if expected_error:
                self.assertIn(expected_error, output.getvalue())

    def test_operation_migration_requires_both_digests_route_and_complete_set(self):
        original = b"target"
        prior = hashlib.sha256(original).hexdigest()
        pairs = {name: (prior, hashlib.sha256((self.lists / (name + ".jsonl")).read_bytes()).hexdigest())
                 for name in api.MODULES}
        with patch.object(api, "BASELINES", self.lists), patch.object(api, "P003_LISTS", pairs):
            for route in (api.P003_ROUTE, api.RELEASE_ROUTE):
                self.args.head_branch, self.args.base_branch = route
                self.assertTrue(api.is_operation_migration(self.args, "Core", original))
                self.assertFalse(api.is_operation_migration(self.args, "Core", b"unrelated change"))
            self.args.head_branch = "dev/0.4.13"
            self.assertFalse(api.is_operation_migration(self.args, "Core", original))
            self.args.head_branch, self.args.base_branch = api.P003_ROUTE
            (self.lists / "StateGraph.jsonl").write_bytes(b"unreviewed")
            self.assertFalse(api.is_operation_migration(self.args, "Core", original))

    def test_exclusive_and_shared_owners(self):
        records, docs, _, _ = self.collect()
        self.assertEqual({self.contract, self.component}, {name for name, _ in records["Camera"]})
        self.assertTrue(all(row[2] == "Camera" and docs[k] for k, row in records["Camera"].items()))
        self.assertTrue(any(row[2] == "Host" and not docs[k] for k, row in records["StateGraph"].items()))
        self.owners.clear()
        with self.assertRaisesRegex(ValueError, "unclaimed"):
            self.collect()

    def test_incomplete_or_corrupt_inputs(self):
        for name in (self.contract, self.component):
            with patch.dict(self.assemblies):
                del self.assemblies[name]
                with self.assertRaisesRegex(ValueError, name):
                    self.collect()
        (self.args.inputs / (self.component + ".dll")).write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "artifact differs"):
            self.collect()
        self.write(self.contract, ".json", "[]")
        with self.assertRaisesRegex(ValueError, "no API entries"):
            self.collect()

    def test_initial_routes_and_existing_targets(self):
        self.check()
        path = self.lists / "Camera.jsonl"
        with patch.object(api, "git", side_effect=subprocess.CalledProcessError(128, "git ls-tree")):
            with self.assertRaises(subprocess.CalledProcessError):
                api.camera_reference(self.args, path, ".github/ci/api-baselines/Camera.jsonl")
        for attr in ("base", "head_branch", "base_branch"):
            with patch.object(self.args, attr, "other"), self.assertRaisesRegex(ValueError, "no approved"):
                self.check()
        for digest in (None, "0" * 64):
            with patch.object(self, "digest", digest), self.assertRaisesRegex(ValueError, "SHA-256"):
                self.check()
        self.args.head_branch, self.args.base_branch = "dev/0.4.12", "master"
        self.check()
        with patch.object(self.args, "head_branch", "dev/0.4.13"), self.assertRaisesRegex(ValueError, "no approved"):
            self.check()
        self.original["Camera.jsonl"] = b" " + self.original["Camera.jsonl"]
        self.check(expected_error="initial release source")
        self.original["Camera.jsonl"] = b""
        self.check(present=True, expected_error="Camera target: added")

    def test_target_detects_matching_edits_to_artifact_and_candidate_list(self):
        path = self.args.inputs / (self.component + ".json")
        self.write(self.component, ".json", path.read_text().replace("void", "int"))
        changed = self.collect()[0]["Camera"]
        api.write_lines(self.lists / "Camera.jsonl", changed.values())
        self.check(present=True, expected_error="Camera target: changed")

    def test_camera_differences_and_existing_groups(self):
        for module in ("Camera", "Core", "StateGraph"):
            with patch.dict(self.original, {module + ".jsonl": b""}):
                self.check(present=module == "Camera", expected_error=module + " target: added")
        for suffix, old, new in ((".json", "Source.cs", "Moved.cs"), (".json", "void", "int"),
                                 (".xml", "Start.", "Stop."), (".xml", "Start.", "")):
            path = self.args.inputs / (self.component + suffix)
            original = path.read_text()
            self.write(self.component, suffix, original.replace(old, new))
            self.collect()
            self.check(expected_error=None if new == "Moved.cs" else "Camera: changed")
            if not new:
                self.args.mode = "docs"
                self.check(expected_error="empty or missing summary")
            self.write(self.component, suffix, original)
