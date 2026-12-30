import hashlib
import io
import json
import tempfile
import unittest
import xml.etree.ElementTree as ET
from contextlib import redirect_stdout
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import api_changes as changes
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
        docs = {("Core", key): xml for key, xml in docs.items()}
        for member in ("M:Start", "M:Start(System.Int32)", "implicit"):
            self.assertIsNone(documentation_error(("Core", member), docs, {("Core", "implicit"): ["M:Start"]}))
        for member in ("M:Start(System.String)", "blank", "todo", "unknown", "implicit"):
            self.assertIsNotNone(documentation_error(("Core", member), docs, {}))
        for targets in (["implicit"], ["M:Start", "M:Start(System.Int32)"]):
            self.assertIsNotNone(documentation_error(("Core", "implicit"), docs, {("Core", "implicit"): targets}))

        docs["Other", "M:Start"] = docs["Core", "M:Start"]
        self.assertIn("uniquely", documentation_error(("Core", "M:Start(System.Int32)"), docs, {}))

    def test_inline_inheritance_must_reach_one_documented_member(self):
        key = ("Core", "M:Start")
        target = ("Core", "M:IService.Start")
        docs = {target: ET.fromstring("<member><summary>Starts.</summary></member>")}

        def check(summary):
            docs[key] = ET.fromstring(f"<member><summary>{summary}</summary></member>")
            return documentation_error(key, docs, {key: [target[1]]})

        self.assertIsNone(check('<see cref="M:IService.Start"/>'))
        self.assertIsNone(check('<inheritdoc cref="M:IService.Start"/>'))
        self.assertIsNone(check("<inheritdoc/>"))
        self.assertEqual("inheritdoc cycle", check('<inheritdoc cref="M:Start"/>'))
        self.assertEqual("inheritdoc cycle", check('See <para><inheritdoc cref="M:Start"/></para>'))
        self.assertIn("uniquely", check('<inheritdoc cref="M:Unknown"/>'))
        docs["Other", target[1]] = docs[target]
        self.assertIn("uniquely", check('<inheritdoc cref="M:IService.Start"/>'))

    def test_inheritdoc_path_must_select_the_summary(self):
        key = ("Camera", "M:Director.Register")
        target = ("Camera", "M:IDirector.Register")
        docs = {target: ET.fromstring("<member><summary>Registers.</summary></member>")}

        def check(path, inline=False):
            link = f'<inheritdoc cref="{target[1]}" path="{path}"/>'
            body = f"<summary>{link}</summary>" if inline else link
            docs[key] = ET.fromstring(f"<member>{body}</member>")
            return documentation_error(key, docs, {})

        for path in ("summary", "/summary", "./summary"):
            self.assertIsNone(check(path))
        self.assertIsNone(check("/summary/node()", inline=True))
        self.assertIn("inheritdoc path", check("/summary/node()") or "")
        for path in ("/remarks", "/missing", "/summary[", "/summary/unknown", ""):
            for inline in (True, False):
                with self.subTest(path=path, inline=inline):
                    self.assertIn("inheritdoc path", check(path, inline) or "")
        docs[target] = ET.fromstring("<member><summary> </summary></member>")
        self.assertEqual("empty or missing summary", check("/summary"))
        docs[target] = ET.fromstring('<member><inheritdoc cref="M:Base.Register"/></member>')
        docs["Camera", "M:Base.Register"] = ET.fromstring("<member><summary>Base.</summary></member>")
        self.assertIn("inheritdoc path", check("/summary") or "")

    def test_local_summary_takes_precedence_over_member_inheritance(self):
        key = ("Core", "T:Derived")
        base = ("Core", "T:Base")
        docs = {base: ET.fromstring("<member><summary>Base.</summary></member>")}
        for link in ("<inheritdoc/>", '<inheritdoc path="/remarks"/>'):
            for body, expected in ((" ", "empty or missing summary"), ("TODO", "placeholder summary"),
                                   ("Valid.", None), ("<inheritdoc/>", None)):
                with self.subTest(link=link, body=body):
                    docs[key] = ET.fromstring(f'<member><summary>{body}</summary>{link}</member>')
                    self.assertEqual(expected, documentation_error(key, docs, {key: [base[1]]}))

    def test_implicit_property_inheritance_requires_one_target(self):
        key = ("Contracts", "P:Factory.LogicType")
        docs = {key: ET.fromstring("<member><inheritdoc/></member>")}
        targets = ["P:IFactory.LogicType", "P:IOther.LogicType"]
        for target in targets:
            docs["Contracts", target] = ET.fromstring("<member><summary>Logic type.</summary></member>")
        self.assertIsNone(documentation_error(key, docs, {key: targets[:1]}))
        self.assertIn("uniquely", documentation_error(key, docs, {key: targets}))

    def test_camera_assembly_boundaries(self):
        root = changes.HERE.parents[1]
        camera = root / "Runtime/Camera"
        component = "CoCoFlow.Runtime"
        contracts = "CoCoFlow.Core"
        self.assertIn(contracts, api.MODULES["Shared"])
        self.assertFalse((root / "Runtime/Modules/Camera").exists())
        self.assertFalse((root / "Runtime/Modules/Camera.meta").exists())
        for assembly, folder, expected_namespace in ((component, root / "Runtime", "CoCoFlow.Camera"),
                                                      (contracts, root / "Runtime/Core", "CoCoFlow.Camera")):
            data = json.loads((folder / (assembly + ".asmdef")).read_text())
            self.assertEqual(assembly, data["name"])
            self.assertEqual(assembly, data["rootNamespace"])
            self.assertEqual(assembly == contracts, data["noEngineReferences"])
            if assembly == contracts:
                self.assertEqual([], data["references"])
                folder = folder / "Camera"
            else:
                self.assertIn(contracts, data["references"])
                folder = camera
            for source in folder.glob("*.cs"):
                self.assertIn("namespace " + expected_namespace + "\n", source.read_text(encoding="utf-8"))
        for name in ("CameraAimCoupler", "CameraDirector", "CameraIntent", "CameraOperator", "CameraRig", "ICameraDirector"):
            self.assertTrue((camera / (name + ".cs")).is_file(), name)
        for folder in ("Runtime/Camera", "StateGraph/Runtime"):
            definition, = (root / "Tests" / folder).glob("*.asmdef")
            references = json.loads(definition.read_text())["references"]
            self.assertTrue({component, contracts} <= set(references))
            self.assertNotIn("CoCoFlow.Runtime.Modules.Camera", references)


    def test_collector_matches_each_required_assembly_after_migration(self):
        approved = changes.checkout()
        names = {name: {"module": group} for group, assemblies in api.MODULES.items() for name in assemblies}
        sources = api.api_overloads.inventory(changes.HERE.parents[1])
        api.check_coverage(approved, {"assemblies": names}, sources)
        for name in list(names):
            with patch.dict(names), self.assertRaisesRegex(ValueError, name):
                del names[name]
                api.check_coverage(approved, {"assemblies": names}, sources)


class SurfaceTests(unittest.TestCase):
    core = "CoCoFlow.Runtime.Core"
    host = "CoCoFlow.Runtime.StateGraph"

    def setUp(self):
        legacy = {
            "Camera": ("CoCoFlow.Runtime.Camera.Contracts", "CoCoFlow.Runtime.Camera"),
            "Core": ("CoCoFlow.Runtime.Core", "CoCoFlow.Editor.Core"),
            "StateGraph": ("CoCoFlow.Runtime.StateGraph.Contracts", "CoCoFlow.Runtime.StateGraph",
                           "CoCoFlow.Editor.StateGraph", "CoCoFlow.Editor.PlayerMetadata"),
        }
        mapping = patch.object(api, "MODULES", legacy)
        mapping.start()
        self.addCleanup(mapping.stop)
        inventory = patch.object(api.api_overloads, "inventory", return_value={a: {} for v in legacy.values() for a in v})
        inventory.start()
        self.addCleanup(inventory.stop)
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        root = Path(scratch.name)
        self.lists = root / ".github/ci/api-baselines"
        self.lists.mkdir(parents=True)
        self.args = SimpleNamespace(mode="api", inputs=root, base="target", head="source",
                                    head_branch="refactor/0.4.13-P008-checks", base_branch="dev/0.4.13")
        self.assemblies = {}
        self.owners = {}
        self.provenance = dict(sha="checkout", tree="checkout", assemblies=self.assemblies)
        real = changes.checkout().module("Core")
        for module, assemblies in api.MODULES.items():
            for name in assemblies:
                key = "M:" + name + ".Start"
                owner = "T:" + name + ".Service"
                method = dict(Id=key, Owner=owner, Source="Source.cs", NeedsDocs=True, Inherits="", Signature="void Start()")
                entries = [method, dict(method, Id=owner, NeedsDocs=False, Signature="public class Service")]
                docs = f'<member name="{key}"><summary>Start.</summary></member>'
                if name == self.core:
                    for symbol in ("CoCoEventAgent", "PoolScopeClosing", "CoCoDiagnostic", "CoCoServices.Get``1"):
                        row, = [row for row in real.values() if row[1].endswith("." + symbol)]
                        entries.append(dict(method, Id=row[1], Signature=row[3], NeedsDocs=row[1].startswith("M:")))
                        docs += row[4]
                if module == "StateGraph":
                    self.owners[name, owner] = "Host" if name == self.host else module
                xml = f"<doc><assembly><name>{name}</name></assembly><members>{docs}</members></doc>"
                self.assemblies[name] = dict(module=module, inputs={})
                for suffix, data in ((".dll", "binary"), (".json", json.dumps(entries)), (".xml", xml)):
                    self.write(name, suffix, data)
        self.contract, self.component = api.MODULES["Camera"]
        self.git = patch.object(api, "git", return_value="checkout")
        self.git.start()
        self.addCleanup(self.git.stop)
        records = self.collect()[0]
        api.write_lines(self.lists / "StateGraph.types.jsonl", [(*k, v) for k, v in self.owners.items()])
        for module, rows in records.items():
            api.write_lines(self.lists / (module + ".jsonl"), rows.values())
        directory = patch.object(changes, "HERE", self.lists.parent)
        directory.start()
        self.addCleanup(directory.stop)
        self.original = changes.checkout()

    def write(self, name, suffix, data):
        path = self.args.inputs / (name + suffix)
        path.write_bytes(data.encode())
        self.assemblies[name]["inputs"][path.name] = hashlib.sha256(path.read_bytes()).hexdigest()

    def collect(self):
        return api.collect_lists(self.args.inputs, self.owners, self.provenance)

    def check(self, mode="api", error=None):
        self.args.mode = mode
        (self.args.inputs / "inputs.json").write_text(json.dumps(self.provenance))
        with patch.object(changes, "at", return_value=self.original), patch.object(api.api_overloads, "check_report"), \
                patch.object(api.check_stateflow_api, "verify"), redirect_stdout(io.StringIO()) as output:
            failed = api.check(self.args)
        self.assertEqual(bool(error), failed, output.getvalue())
        if error:
            self.assertIn(error, output.getvalue())
        return output.getvalue()

    def test_shared_assembly_routes_by_declaring_type_and_namespace_boundary(self):
        for group in changes.TABLES:
            self.assertEqual(group, api.shared_module(f"T:CoCoFlow.{group}.NewType"))
        self.assertEqual("StateGraph", api.shared_module("T:CoCoFlow.Editor.PlayerMetadata.Entry"))
        self.assertIsNone(api.shared_module("T:CoCoFlow.CameraExtension.Unrelated"))

    def test_migration_rejects_reworded_xml(self):
        self.args.head_branch = changes.LAYERS[0]
        self.args.base_branch = changes.INTEGRATION
        path = self.args.inputs / (self.component + ".xml")
        self.write(self.component, ".xml", path.read_text().replace("Start.", "Revised wording."))
        self.check(error="XML changed")

    def test_release_reports_valid_wording_changes_after_migration(self):
        self.args.base_branch, self.args.head_branch = "master", "dev/0.4.13"
        path = self.args.inputs / (self.component + ".xml")
        self.write(self.component, ".xml", path.read_text().replace("Start.", "Revised wording."))
        candidate = changes.checkout()
        candidate.migration = {"assemblies": {name: [name] for name in self.assemblies}}
        with patch.object(changes, "checkout", return_value=candidate), patch.object(changes, "release") as replay, \
                patch.object(api.api_overloads, "inventory", return_value=self.assemblies):
            self.assertIn("XML changed", self.check())
            replay.assert_called_once()
            self.check("docs")

    def test_exclusive_and_shared_owners(self):
        records, docs, _, _ = self.collect()
        self.assertEqual({self.contract, self.component}, {name for name, _ in records["Camera"]})
        self.assertTrue(all(row[2] == "Camera" for row in records["Camera"].values()))
        self.assertFalse(docs[self.host, "M:" + self.host + ".Start"])
        self.owners.clear()
        with self.assertRaisesRegex(ValueError, "unclaimed"):
            self.collect()

    def test_target_independently_requires_all_eight_assemblies(self):
        self.assertEqual(8, len(self.assemblies))
        for name in list(self.assemblies):
            with self.subTest(name=name), patch.dict(self.assemblies), patch.dict(api.MODULES):
                module = self.assemblies.pop(name)["module"]
                with self.assertRaisesRegex(ValueError, name):
                    self.check()
                api.MODULES[module] = tuple(x for x in api.MODULES[module] if x != name)
                with self.assertRaisesRegex(ValueError, name):
                    self.check()
        with patch.dict(self.assemblies[self.component], module="Core"), self.assertRaisesRegex(ValueError, "coverage"):
            self.check()
        sources = dict(self.assemblies)
        del sources[self.component]
        with patch.object(api.api_overloads, "inventory", return_value=sources), self.assertRaisesRegex(ValueError, self.component):
            self.check()

    def test_incomplete_or_corrupt_inputs(self):
        for field in ("sha", "tree"):
            with patch.dict(self.provenance, {field: "wrong"}), self.assertRaisesRegex(ValueError, "different checkout"):
                self.collect()
        for suffix in (".dll", ".json", ".xml"):
            path = self.args.inputs / (self.component + suffix)
            original = path.read_bytes()
            path.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "artifact differs"):
                self.collect()
            path.write_bytes(original)
        self.write(self.contract, ".json", "[]")
        with self.assertRaisesRegex(ValueError, "no API entries"):
            self.collect()

    def test_xml_required_per_assembly_and_unique(self):
        path = self.args.inputs / (self.core + ".xml")
        xml = path.read_text()
        path.unlink()
        with self.assertRaises(FileNotFoundError):
            self.check("docs")
        self.write(self.core, ".xml", xml.replace(self.core, "Other", 1))
        with self.assertRaisesRegex(ValueError, "XML identity"):
            self.check("docs")
        self.write(self.core, ".xml", xml.replace("<members>", '<members><member name="M:CoCoFlow.Runtime.Core.Start"/>'))
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            self.check("docs")

    def test_target_detects_matching_edits_to_artifact_and_candidate_list(self):
        path = self.args.inputs / (self.component + ".json")
        self.write(self.component, ".json", path.read_text().replace("void", "int"))
        changed = self.collect()[0]["Camera"]
        api.write_lines(self.lists / "Camera.jsonl", changed.values())
        with self.assertRaisesRegex(ValueError, "Camera target: added or changed"):
            self.check()

    def test_core_real_signatures(self):
        original = json.loads((self.args.inputs / (self.core + ".json")).read_bytes())
        for symbol, before, after in (("CoCoEventAgent", "base=System.Object", "base=Service"),
                                      ("PoolScopeClosing", "85", "86"),
                                      ("CoCoDiagnostic", "System.IEquatable<CoCoFlow.Core.CoCoDiagnostic>", "")):
            entries = [dict(row) for row in original]
            entry, = [row for row in entries if row["Id"].endswith("." + symbol)]
            entry["Signature"] = entry["Signature"].replace(before, after)
            self.write(self.core, ".json", json.dumps(entries))
            output = self.check(error="Core: changed " + self.core + " " + entry["Id"])
            self.assertIn("expected:", output)
            self.assertIn("actual:", output)
        original[-1]["Id"] += "Replacement"
        self.write(self.core, ".json", json.dumps(original))
        output = self.check(error="Core: added")
        self.assertIn("Core: missing", output)
        self.assertIn("CoCoServices.Get", output)

    def test_documentation_is_independent_and_existing_summaries_survive(self):
        for name, text in ((self.core, "按确切类型获取服务，未注册时返回 null。"), (self.host, "Start."),
                           (self.core, "集中持有和退订调用方注册的事件回调。"), (self.component, "Start.")):
            xml = (self.args.inputs / (name + ".xml")).read_text()
            self.assertIn(text, xml)
            self.write(name, ".xml", xml.replace(text, "Revised wording."))
            self.assertIn("XML changed", self.check())
            self.check("docs")
            self.write(name, ".xml", xml.replace(text, " "))
            self.check()
            self.check("docs", "empty or missing summary")
            self.write(name, ".xml", xml)

    def test_remarks_inheritance_cannot_replace_a_required_summary(self):
        xml = (self.args.inputs / (self.component + ".xml")).read_text()
        link = f'<inheritdoc cref="M:{self.contract}.Start"/>'
        summary = "<summary>Start.</summary>"
        self.write(self.component, ".xml", xml.replace(summary, link))
        self.check("docs")
        self.write(self.component, ".xml", xml.replace(summary, f"<remarks>{link}</remarks>"))
        self.assertIn("XML changed", self.check())
        self.check("docs", "empty or missing summary")
        for path, error in (("/remarks", "inheritdoc path"), ("/summary", None)):
            self.write(self.component, ".xml", xml.replace(summary, link.replace("/>", f' path="{path}"/>')))
            self.assertIn("XML changed", self.check())
            self.check("docs", error)

    def test_missing_overload_and_moved_source(self):
        entries = json.loads((self.args.inputs / (self.component + ".json")).read_bytes())
        entries[0]["Source"] = "Moved.cs"
        self.write(self.component, ".json", json.dumps(entries))
        self.check()
        entries.append(dict(entries[0], Id=entries[0]["Id"] + "(System.Int32)"))
        self.write(self.component, ".json", json.dumps(entries))
        self.check("docs", "missing XML member")
        entries.append(entries[-1])
        self.write(self.component, ".json", json.dumps(entries))
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.collect()
