"""Compare reviewed lists with the PR target and replay release approvals in first-parent order."""

import json
import re
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
TABLES = ("Camera", "Core", "StateGraph")
OWNERS = "StateGraph.types"
VERSION = r"\d+\.\d+\.\d+"
TASK = rf"(?:feat|fix|refactor)/({VERSION}-P\d{{3}})-[a-zA-Z0-9][a-zA-Z0-9._-]*"


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate identity: {key}")
        result[key] = value
    return result


def require_row(row, width):
    if not isinstance(row, list) or len(row) != width or not all(isinstance(x, str) for x in row):
        raise ValueError(f"Invalid API row: {row}")
    return row


def validate_owners(rows):
    types = {key[1:]: value[0] for key, value in rows.items()
             if key[0] == "StateGraph" and key[2].startswith("T:")}
    owners = {key[1:]: value[0] for key, value in rows.items() if key[0] == OWNERS}
    if types != owners:
        raise ValueError(f"StateGraph type/owner mismatch: {sorted(types.items() ^ owners.items())}")


def parse_manifest(name, data):
    spec = json.loads(data, object_pairs_hook=unique)
    if (set(spec) != {"version", "task", "operation", "api", "owners"} or spec["operation"] != "delete"
            or not re.fullmatch(rf"{VERSION}-P\d{{3}}\.json", name)
            or name != f"{spec['version']}-{spec['task']}.json"
            or not isinstance(spec["api"], list) or not spec["api"] or not isinstance(spec["owners"], list)):
        raise ValueError(f"{name}: invalid registration or unsupported operation")
    rows = [require_row(row, 5) for row in spec["api"]]
    if any(row[0] not in TABLES for row in rows):
        raise ValueError(f"{name}: unknown API module")
    rows.extend([OWNERS, *require_row(row, 3)] for row in spec["owners"])
    changes = unique((tuple(row[:3]), row[3:]) for row in rows)
    validate_owners(changes)
    return changes


class Snapshot:
    def __init__(self, tables, manifests):
        self.tables = tables
        self.manifests = manifests
        self.rows = {}
        self.lines = {}
        for table in (*TABLES, OWNERS):
            lines = tables[table].splitlines(keepends=True)
            if not lines:
                raise ValueError(f"{table}: empty target list")
            for line in lines:
                row = require_row(json.loads(line), 3 if table == OWNERS else 5)
                key = (table, *row[:2])
                if key in self.rows:
                    raise ValueError(f"Duplicate baseline identity: {key}")
                self.rows[key] = row[2:]
                self.lines[key] = line
        validate_owners(self.rows)
        self.plans = {name: parse_manifest(name, data) for name, data in manifests.items()}
        unique((key, name) for name, plan in self.plans.items() for key in plan)

    def module(self, table):
        return {key[1:]: [*key[1:], *value] for key, value in self.rows.items() if key[0] == table}

    def require_originals(self, name, plan):
        for key, original in plan.items():
            actual = self.rows.get(key, [])[:len(original)]
            if actual != original:
                raise ValueError(f"{name}: wrong or already removed {key}, expected {original}, actual {actual}")


def checkout(include_plans=True):
    changes = HERE / "api-changes"
    manifests = {}
    if include_plans and changes.exists():
        manifests = {path.name: path.read_bytes() for path in changes.iterdir()}
    return Snapshot({name: (HERE / "api-baselines" / (name + ".jsonl")).read_bytes()
                     for name in (*TABLES, OWNERS)}, manifests)


def git_bytes(*args):
    return subprocess.check_output(["git", *args], cwd=HERE.parents[1])


def at(ref):
    if not re.fullmatch("[0-9a-f]{40}", ref):
        raise ValueError(f"Expected full Git SHA: {ref}")

    def read(path):
        return git_bytes("show", f"{ref}:.github/ci/{path}")

    paths = git_bytes("ls-tree", "-r", "--name-only", ref, "--", ".github/ci/api-changes").decode().splitlines()
    manifests = {path.removeprefix(".github/ci/api-changes/"): read(path.removeprefix(".github/ci/"))
                 for path in paths}
    return Snapshot({name: read(f"api-baselines/{name}.jsonl") for name in (*TABLES, OWNERS)},
                    manifests)


def delta(before, after, version):
    for name, data in before.manifests.items():
        if after.manifests.get(name) != data:
            raise ValueError(f"{name}: registration changed or removed")
    added = after.plans.keys() - before.plans.keys()
    for name in sorted(added):
        if not name.startswith(version + "-"):
            raise ValueError(f"{name}: registration outside {version}")
        if before.tables != after.tables:
            raise ValueError(f"{name}: registration must precede changes in a separate PR")
        before.require_originals(name, after.plans[name])
        print(f"{name}: pre-registered {len(after.plans[name])} exact rows")
    for key, value in after.rows.items():
        if before.rows.get(key) != value:
            raise ValueError(f"{key[0]} target: added or changed {key[1:]} expected {before.rows.get(key)}, actual {value}")
    removed = before.rows.keys() - after.rows.keys()
    for table, data in after.tables.items():
        expected = b"".join(line for key, line in before.lines.items() if key[0] == table and key not in removed)
        if data != expected:
            raise ValueError(f"{table}: surviving baseline lines rewritten or reordered")
    return removed


def exact(label, expected, actual):
    if expected != actual:
        raise ValueError(f"{label}: deletion mismatch, missing {sorted(expected - actual)}, unexpected {sorted(actual - expected)}")


def task(before, after, head_branch, version):
    removed = delta(before, after, version)
    match = re.fullmatch(TASK, head_branch)
    name = match[1] + ".json" if match and match[1].startswith(version + "-") else None
    plan = before.plans.get(name, {})
    before.require_originals(name, plan)
    exact(head_branch, set(plan), removed)


def release(before, candidate, base, head, version):
    if not re.fullmatch("[0-9a-f]{40}", head):
        raise ValueError(f"Expected full source SHA: {head}")
    history = git_bytes("rev-list", "--first-parent", head).decode().splitlines()
    if base not in history or not history or history[0] != head or head == base:
        raise ValueError("Missing first-parent history back to master target")
    previous = before
    pending = set()
    applied = set()
    for ref in reversed(history[:history.index(base)]):
        current = at(ref)
        removed = delta(previous, current, version)
        if removed:
            matches = [name for name in pending if previous.plans[name].keys() == removed]
            if len(matches) != 1:
                raise ValueError(f"{ref}: no exact prior registration for {sorted(removed)}")
            name = matches[0]
            previous.require_originals(name, previous.plans[name])
            pending.remove(name)
            applied.update(previous.plans[name])
            print(f"{ref}: verified {name}")
        pending.update(current.plans.keys() - previous.plans.keys())
        previous = current
    if pending:
        raise ValueError(f"Unapplied release registrations: {sorted(pending)}")
    if (candidate.tables, candidate.manifests) != (previous.tables, previous.manifests):
        raise ValueError("Release candidate differs from source lists or registrations")
    exact("release", applied, before.rows.keys() - candidate.rows.keys())


def verify(args, target, candidate):
    if args.base_branch == "master" and re.fullmatch("dev/" + VERSION, args.head_branch):
        release(target, candidate, args.base, args.head, args.head_branch[4:])
    elif re.fullmatch("dev/" + VERSION, args.base_branch):
        task(target, candidate, args.head_branch, args.base_branch[4:])
    else:
        raise ValueError(f"Unsupported API route: {args.head_branch} -> {args.base_branch}")
