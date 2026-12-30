import json
import subprocess
import unittest
from types import SimpleNamespace
from unittest.mock import patch

import api_changes as changes


NAME = "0.4.13-P009.json"
TASK = "refactor/0.4.13-P009-remove-lifecycle"
DEV = "dev/0.4.13"
VERSION = "0.4.13"
BASE = "0" * 40


class ChangeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        current = changes.checkout()
        cls.data = current.manifests[NAME]
        cls.plan = current.plans[NAME]
        # Keep the fixture usable after P009 removes the registered rows.
        tables = current.tables.copy()
        for (table, assembly, member), value in cls.plan.items():
            if (table, assembly, member) not in current.rows:
                row = [assembly, member, *value] + ([] if table == changes.OWNERS else [""])
                tables[table] += (json.dumps(row) + "\n").encode()
        cls.base = changes.Snapshot(tables, {})
        cls.registered = changes.Snapshot(tables, {NAME: cls.data})
        cls.removed = cls.delete(set(cls.plan))
        cls.method = next(key for key in cls.plan if ".TryTransitionTo(" in key[2])
        cls.other = next(key for key in cls.base.rows if key[0] == "StateGraph" and
                         key[2].startswith("M:") and key not in cls.plan)

    @classmethod
    def delete(cls, keys):
        tables = {table: b"".join(line for key, line in cls.base.lines.items()
                                  if key[0] == table and key not in keys) for table in cls.base.tables}
        return changes.Snapshot(tables, {NAME: cls.data})

    def release(self, *states, candidate=None, version=VERSION):
        refs = {f"{i:040x}": state for i, state in enumerate(states, 1)}
        head = list(refs)[-1]
        chain = ("\n".join([*reversed(refs), BASE]) + "\n").encode()
        with patch.object(changes, "git_bytes", return_value=chain) as history, \
                patch.object(changes, "at", side_effect=refs.__getitem__):
            changes.release(self.base, candidate or states[-1], BASE, head, version)
            history.assert_called_once_with("rev-list", "--first-parent", head)

    def test_no_change_registration_exact_task_and_followup(self):
        plan = json.loads(self.data)
        self.assertEqual((19, 2), (len(plan["api"]), len(plan["owners"])))
        self.assertEqual(2, sum(row[2].endswith(".#ctor") for row in plan["api"]))
        for before, after, branch in (
            (self.base, self.base, "feat/0.4.13-P007-other"),
            (self.base, self.registered, "refactor/0.4.13-P008-checks"),
            (self.registered, self.removed, TASK),
            (self.removed, self.removed, "refactor/0.4.13-P010-next"),
            (self.removed, self.removed, "release/0.4.13"),
        ):
            changes.task(before, after, branch, VERSION)
        self.release(self.base, self.registered, self.registered, self.removed, self.removed)

    def test_18_20_swapped_or_other_module(self):
        core = next(key for key in self.base.rows if key[0] == "Core")
        keys = set(self.plan)
        for removed in (keys - {self.method}, keys | {self.other}, keys - {self.method} | {self.other},
                        keys | {core}, set()):
            candidate = self.delete(removed)
            with self.subTest(removed=len(removed)), self.assertRaisesRegex(ValueError, "deletion mismatch"):
                changes.task(self.registered, candidate, TASK, VERSION)
            with self.assertRaisesRegex(ValueError, "prior registration|Unapplied"):
                self.release(self.registered, candidate)

    def test_missing_or_stale_owner_mapping(self):
        mapping = next(key for key in self.plan if key[0] == changes.OWNERS)
        for keys in ({mapping}, set(self.plan) - {mapping}):
            with self.assertRaisesRegex(ValueError, "type/owner mismatch"):
                self.delete(keys)
        plan = json.loads(self.data)
        plan["owners"].pop()
        with self.assertRaisesRegex(ValueError, "type/owner mismatch"):
            changes.parse_manifest(NAME, json.dumps(plan))

    def test_wrong_route_and_reuse(self):
        for branch in ("release/0.4.13", TASK + "/next", "x" + TASK, TASK.replace("009", "0090"),
                       TASK.replace("009", "008"), TASK.replace("0.4.13", "0.4.12")):
            with self.assertRaisesRegex(ValueError, "deletion mismatch"):
                changes.task(self.registered, self.removed, branch, VERSION)
        with self.assertRaisesRegex(ValueError, "already removed"):
            changes.task(self.removed, self.removed, TASK, VERSION)
        with self.assertRaisesRegex(ValueError, "outside"):
            self.release(self.registered, self.removed, version="0.4.14")
        with self.assertRaisesRegex(ValueError, "Unsupported"):
            changes.verify(SimpleNamespace(head_branch=TASK, base_branch="master"), self.base, self.removed)

    def test_registration_cannot_accompany_or_follow_deletion(self):
        with self.assertRaisesRegex(ValueError, "must precede"):
            changes.task(self.base, self.removed, TASK, VERSION)
        with self.assertRaisesRegex(ValueError, "must precede"):
            self.release(self.removed)
        unregistered = changes.Snapshot(self.removed.tables, {})
        with self.assertRaisesRegex(ValueError, "prior registration"):
            self.release(unregistered, self.removed)
        with self.assertRaisesRegex(ValueError, "differs from source"):
            self.release(self.base, candidate=self.registered)

    def test_reintroduction_or_repeated_deletion(self):
        with self.assertRaisesRegex(ValueError, "added or changed"):
            self.release(self.registered, self.removed, self.registered, self.removed)

    def test_registrations_are_immutable_even_after_use(self):
        for after in (self.base, changes.Snapshot(self.base.tables, {NAME: self.data + b"\n"})):
            with self.assertRaisesRegex(ValueError, "changed or removed"):
                changes.task(self.registered, after, "release/0.4.13", VERSION)
            with self.assertRaisesRegex(ValueError, "changed or removed"):
                self.release(self.registered, after)
        with self.assertRaisesRegex(ValueError, "changed or removed"):
            self.release(self.registered, self.removed, changes.Snapshot(self.removed.tables, {}))

    def test_same_pr_cannot_expand_the_registered_set(self):
        plan = json.loads(self.data)
        plan["api"].append([*self.other, *self.base.rows[self.other][:2]])
        expanded = self.delete(set(self.plan) | {self.other})
        candidate = changes.Snapshot(expanded.tables, {NAME: json.dumps(plan)})
        with self.assertRaisesRegex(ValueError, "changed or removed"):
            changes.task(self.registered, candidate, TASK, VERSION)
        with self.assertRaisesRegex(ValueError, "changed or removed"):
            self.release(self.registered, candidate)

    def test_cannot_reclassify_type_as_host_in_both_tables(self):
        tables = self.base.tables.copy()
        for table in ("StateGraph", changes.OWNERS):
            key = next(k for k, row in self.base.rows.items()
                       if k[0] == table and k[2].startswith("T:") and row[0] == "StateGraph")
            line = self.base.lines[key]
            tables[table] = tables[table].replace(line, line.replace(b'"StateGraph"', b'"Host"'))
        with self.assertRaisesRegex(ValueError, "target: added or changed"):
            changes.task(self.base, changes.Snapshot(tables, {}), TASK, VERSION)

    def test_bad_registration_originals(self):
        for position in (1, 2, 3, 4):
            plan = json.loads(self.data)
            plan["api"][0][position] += "x"
            candidate = changes.Snapshot(self.base.tables, {NAME: json.dumps(plan)})
            with self.assertRaisesRegex(ValueError, "wrong or already removed"):
                changes.task(self.base, candidate, "refactor/0.4.13-P008-checks", VERSION)

    def test_duplicate_json_keys_rows_and_unknown_operation(self):
        for data in (self.data.replace(b'"delete"', b'"add"'), self.data.replace(b'"P009"', b'"P010"'),
                     b'{"task":"P009",' + self.data[1:]):
            with self.assertRaisesRegex(ValueError, "Duplicate|invalid registration"):
                changes.parse_manifest(NAME, data)
        for section in ("owners", "api"):
            plan = json.loads(self.data)
            plan[section].append(plan[section][0])
            with self.assertRaisesRegex(ValueError, "Duplicate"):
                changes.parse_manifest(NAME, json.dumps(plan))
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            changes.Snapshot(self.base.tables, {NAME: self.data, "0.4.13-P010.json": self.data.replace(b"P009", b"P010")})

    def test_unchanged_rows_cannot_be_rewritten(self):
        for old, new in ((b"85", b"86"), (b"<summary>", b"<summary>edited"), (b'["', b'[ "')):
            tables = self.base.tables.copy()
            tables["Core"] = tables["Core"].replace(old, new, 1)
            with self.assertRaisesRegex(ValueError, "added or changed|rewritten"):
                changes.task(self.base, changes.Snapshot(tables, {}), TASK, VERSION)

    def test_missing_git_objects_and_truncated_history_fail_closed(self):
        with patch.object(changes, "git_bytes", side_effect=subprocess.CalledProcessError(128, "git")):
            with self.assertRaises(subprocess.CalledProcessError):
                changes.at(BASE)
        with patch.object(changes, "git_bytes", return_value=b"1" * 40):
            with self.assertRaisesRegex(ValueError, "first-parent"):
                changes.release(self.base, self.removed, BASE, "1" * 40, VERSION)
        with self.assertRaisesRegex(ValueError, "empty target list"):
            changes.Snapshot({**self.base.tables, "Camera": b""}, {})
