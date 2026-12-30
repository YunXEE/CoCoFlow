import json
import re
import shutil
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path
from unittest.mock import Mock, call, patch

import cocoflow_ci as ci
import api_changes
import prepare_unity_host as host
import release_receipt as receipts


ROOT = Path(__file__).resolve().parents[2]


class ScopeAndReleaseTests(unittest.TestCase):
    def test_p011_layers_keep_the_editor_gate(self):
        integration = api_changes.INTEGRATION
        layers = api_changes.LAYERS
        for i, branch in enumerate(layers):
            for base, stack in [(integration, ""), (layers[i-1] if i else integration, integration)]:
                plan = ci.validation_plan("pull_request", api_changes.route(base, branch, stack))
                self.assertTrue(plan["editor"] and plan["api"] and not plan["release"])
        self.assertEqual("experiment", api_changes.route("experiment", "topic", ""))
        self.assertEqual("master", api_changes.route("master", "dev/0.4.13", ""))
        with self.assertRaises(ValueError):
            api_changes.route(layers[1], layers[2], "dev/0.4.13")

    def test_pr_routes(self):
        for target in ("dev/0.4.8", "dev/0.5.0"):
            plan = ci.validation_plan("pull_request", target)
            self.assertTrue(plan["editor"])
            self.assertTrue(plan["api"])
            self.assertFalse(plan["release"])
        plan = ci.validation_plan("pull_request", "master", head_branch="dev/0.4.11")
        self.assertFalse(plan["editor"])
        self.assertTrue(plan["release"])
        self.assertTrue(plan["api"])
        self.assertEqual(["mono", "il2cpp"], plan["player_backends"])
        with self.assertRaises(ValueError):
            ci.validation_plan("pull_request", "master", head_branch="fix/example")
        plan = ci.validation_plan("pull_request", "experiment")
        self.assertFalse(plan["editor"] or plan["api"] or plan["release"])

    def test_push_verifies_only_the_receipt_and_manual_routes_are_diagnostic(self):
        plan = ci.validation_plan("push", ref_name="master")
        self.assertTrue(plan["master_push"])
        self.assertFalse(plan["editor"] or plan["release"] or plan["api"])
        self.assertTrue(ci.validation_plan("workflow_dispatch", ref_name="master")["editor"])
        for backend in ("mono", "il2cpp"):
            plan = ci.validation_plan("workflow_dispatch", ref_name="master",
                                      player_probe=True, player_backend=backend)
            self.assertFalse(plan["editor"] or plan["api"] or plan["release"])
            self.assertEqual([backend], plan["player_backends"])

    def test_gate_rejects_any_unsuccessful_required_job(self):
        dev = ("success", "true", "true", "false", "success", "success", "success", "skipped")
        release = ("success", "false", "true", "true", "skipped", "success", "success", "success")
        for results, required in ((dev, (0, 4, 5, 6)), (release, (0, 5, 6, 7))):
            self.assertEqual([], ci.gate_errors(*results))
            for index in required:
                for outcome in ("failure", "cancelled", "skipped", ""):
                    variation = list(results)
                    variation[index] = outcome
                    self.assertTrue(ci.gate_errors(*variation), (index, outcome))

    def test_release_receipt_binds_pr_candidate_tree_run_and_attempt(self):
        pull = {"number": 42, "head": {"sha": "head"}}
        run = {"id": 123, "run_attempt": 2}
        merged = {"tree": "tree", "base": "base"}
        receipt = {"pr": 42, "head": "head", "base": "base", "sha": "1" * 40,
                   "tree": "tree", "run": 123, "attempt": 2}
        self.assertTrue(receipts.matches(receipt, pull, run, merged))
        for field in receipt:
            self.assertFalse(receipts.matches({**receipt, field: "different"}, pull, run, merged), field)

    def test_release_identity_rejects_mismatched_refs_changelog_exceptions_and_tag(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            files = ("package.json", "CHANGELOG.md", "README.md", "README.zh-CN.md",
                     "Documentation~/index.md", "ValidationExceptions.json")
            for name in files:
                target = root / name
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(ROOT / name, target)
            self.assertEqual([], ci.release_errors(root))
            version = json.loads((root / "package.json").read_text())["version"]
            self.assertTrue(ci.release_errors(root, previous=version))
            self.assertTrue(ci.release_errors(root, tag="v9.9.9"))
            for name in ("CHANGELOG.md", "README.md", "ValidationExceptions.json"):
                path = root / name
                original = path.read_text()
                path.write_text(original.replace(version, "9.9.9"))
                self.assertTrue(ci.release_errors(root), name)
                path.write_text(original)

    def test_changed_download_is_rejected_before_extraction(self):
        with self.assertRaises(ValueError):
            host.checked_bytes(b"unexpected archive", "0" * 64, "DOTween")


class ReleaseTagTests(unittest.TestCase):
    repo = "owner/package"
    sha = "a" * 40
    version = json.loads((ROOT / "package.json").read_text())["version"]
    ref = "refs/tags/v" + version
    show = call.git("show", "b" * 40 + ":package.json")
    lookup = call.git("ls-remote", "origin", ref, ref + "^{}")
    gate = {"app": {"id": 15368}, "status": "completed", "conclusion": "success",
            "details_url": f"https://github.com/{repo}/actions/runs/123/job/456"}

    def test_tag_requires_uncancelled_master_push_and_successful_gate(self):
        workflow = (ROOT / ".github/workflows/ci-static.yml").read_text()
        jobs = workflow.split("\njobs:\n", 1)[1]
        tag, = re.findall(r"^  tag: *\n((?:    .*\n|\n)+)", jobs, re.M)

        def field(name):
            value, = re.findall(rf"^    {name}: *(.*(?:\n      .*)*)", tag, re.M)
            return re.sub(r"^>-? *\n", "", value).strip()

        self.assertEqual(field("needs"), "gate")
        condition = re.sub(r"\s*(==|&&)\s*", r" \1 ", field("if"))
        self.assertEqual(condition, "github.event_name == 'push' && github.ref == 'refs/heads/master' && "
                                    "!cancelled() && needs.gate.result == 'success'")

    def publish(self, *targets, previous="0.0.0", checks=None):
        env = {"GITHUB_RUN_ID": "123", "GITHUB_EVENT_PATH": "push.json"}
        read = Path.read_text

        def read_event(path, *args, **kwargs):
            if path == Path(env["GITHUB_EVENT_PATH"]):
                return json.dumps({"before": "b" * 40})
            return read(path, *args, **kwargs)

        self.commands = Mock()
        with patch.dict("os.environ", env), patch.object(Path, "read_text", read_event), \
                patch.object(receipts, "api") as self.api, patch.object(receipts, "git", self.commands.git), \
                patch.object(receipts.subprocess, "run", self.commands.run), patch("builtins.print"):
            self.api.return_value = {"check_runs": [self.gate] if checks is None else checks}
            remote = [f"{target}\t{self.ref}" if target else "" for target in targets]
            self.commands.git.side_effect = [json.dumps({"version": previous}), *remote]
            receipts.tag(self.repo, {"sha": self.sha})

    def test_requires_successful_gate_for_merged_sha_and_current_run(self):
        other = self.gate["details_url"].replace("/123/", "/1234/")
        endpoint = f"repos/{self.repo}/commits/{self.sha}/check-runs?check_name=gate"
        for checks in ([], [dict(self.gate, conclusion="failure")], [dict(self.gate, details_url=other)]):
            with self.subTest(checks=checks):
                with self.assertRaisesRegex(ValueError, "No successful gate"):
                    self.publish(checks=checks)
                self.api.assert_called_once_with(endpoint)
                self.assertEqual(self.commands.mock_calls, [])

    def test_requires_version_increase(self):
        with self.assertRaisesRegex(ValueError, "Package version must increase"):
            self.publish(previous=self.version)
        self.assertEqual(self.commands.mock_calls, [self.show])

    def test_missing_tag_pushes_merge_once_and_verifies_remote(self):
        push = call.run(["git", "push", "origin", f"{self.sha}:{self.ref}"], check=False)
        for target in (self.sha, None, "c" * 40):
            with self.subTest(target=target):
                if target == self.sha:
                    self.publish(None, target)
                else:
                    with self.assertRaisesRegex(ValueError, "must target"):
                        self.publish(None, target)
                self.assertEqual(self.commands.mock_calls, [self.show, self.lookup, push, self.lookup])

    def test_existing_tag_is_never_moved(self):
        self.publish(self.sha)
        self.assertEqual(self.commands.mock_calls, [self.show, self.lookup])
        with self.assertRaisesRegex(ValueError, "must target"):
            self.publish("c" * 40)
        self.assertEqual(self.commands.mock_calls, [self.show, self.lookup])


class FullSuiteTests(unittest.TestCase):
    def write_result(self, path, suites):
        total = sum(len(cases) for cases in suites.values())
        root = ET.Element("test-run", total=str(total), passed=str(total),
                          failed="0", inconclusive="0", skipped="0", result="Passed")
        for assembly, cases in suites.items():
            suite = ET.SubElement(root, "test-suite", type="Assembly", name=assembly + ".dll")
            for case in cases:
                ET.SubElement(suite, "test-case", name=case, result="Passed")
        ET.ElementTree(root).write(path)

    def test_green_xml_is_insufficient_when_optional_suites_or_required_cases_are_missing(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            prepared = root / "prepared.json"
            prepared.write_text(json.dumps({"expectedTestAssemblies": {
                "editmode": ["CoCoFlow.Tests.Editor.StateGraph"],
                "playmode": ["CoCoFlow.Tests.Runtime.Localization"]}}))
            edit = {
                "CoCoFlow.Tests.Editor.StateGraph": [
                    "BuildCallbacksNoOpWithoutStateGraphAssetsOrProvider"],
                "CoCoFlow.CI.Tests.Editor": [
                    "RequiredDependenciesAndOptionalModulesAreCompiled"]}
            self.write_result(root / "editmode-results.xml", edit)
            self.write_result(root / "playmode-results.xml", {
                "CoCoFlow.Tests.Runtime.Localization": ["RealOptionalTest"]})
            (root / "dependencies.json").write_text("{}")
            self.assertTrue(ci.checked_suites(root, prepared)["passedGate"])
            self.write_result(root / "playmode-results.xml", {"UnrelatedTests": ["Other"]})
            self.assertFalse(ci.checked_suites(root, prepared)["passedGate"])
            self.write_result(root / "playmode-results.xml", {
                "CoCoFlow.Tests.Runtime.Localization": ["RealOptionalTest"]})
            tree = ET.parse(root / "editmode-results.xml")
            tree.getroot().attrib.update(passed="1", skipped="1")
            next(tree.iter("test-case")).set("result", "Skipped")
            tree.write(root / "editmode-results.xml")
            self.assertFalse(ci.checked_suites(root, prepared)["passedGate"])
            (root / "playmode-results.xml").unlink()
            self.assertFalse(ci.checked_suites(root, prepared)["passedGate"])


if __name__ == "__main__":
    unittest.main()
