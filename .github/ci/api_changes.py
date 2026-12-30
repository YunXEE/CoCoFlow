"""Compare reviewed lists with the PR target and replay release approvals in first-parent order."""

import hashlib
import json
import re
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
TABLES = ("Camera", "Core", "StateGraph")
OWNERS = "StateGraph.types"
VERSION = r"\d+\.\d+\.\d+"
TASK = rf"(?:feat|fix|refactor)/({VERSION}-P\d{{3}})-[a-zA-Z0-9][a-zA-Z0-9._-]*"
P011 = "0.4.13-P011.json"
PLAN_SHA = "24c83ce0ad3c34483aeb1435a04d8c6250bff8ef7712952f1c388c5858160265"
PREFIX = "refactor/0.4.13-P011-"
INTEGRATION = PREFIX + "align-assembly-namespaces"
LAYERS = (PREFIX + "full-dependencies", PREFIX + "api-migration-checks",
          PREFIX + "pure-core", PREFIX + "runtime-editor")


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
        self.migration = None
        if P011 in manifests:
            if hashlib.sha256(manifests[P011]).hexdigest() != PLAN_SHA:
                raise ValueError("P011: invalid migration registration")
            self.migration = json.loads(manifests[P011], object_pairs_hook=unique)
        self.plans = {name: parse_manifest(name, data) for name, data in manifests.items() if name != P011}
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


def footprint(snapshot):
    return hashlib.sha256(b"\0".join(snapshot.tables[t] for t in (*TABLES, OWNERS))).hexdigest()


def migrate(before, step):
    plan = before.migration
    if not plan or step not in ("C", "D") or footprint(before) != plan[step]["from"]:
        raise ValueError(f"P011 {step}: unexpected migration input")
    assemblies = {old: new for new, names in plan["assemblies"].items()
                  if (new == "CoCoFlow.Core") == (step == "C") for old in names}
    names = {member[2:].split("`")[0] for _, assembly, member in before.rows
             if assembly in assemblies and member.startswith("T:")}
    names.update(plan[step]["extraTypes"])
    symbols = {name: name.replace("CoCoFlow.Runtime.", "CoCoFlow.")
               .replace(".Camera.Contracts.", ".Camera.").replace(".Modules.Input.", ".Input.") for name in names}
    pattern = re.compile(r"(?<![\w.])(?:" + "|".join(map(re.escape, sorted(names))) + r")(?!\w)")

    def rename(text):
        return pattern.sub(lambda match: symbols[match[0]], text)

    tables = {table: bytearray() for table in before.tables}
    for (table, assembly, key), tail in before.rows.items():
        row = [assemblies.get(assembly, assembly), rename(key), tail[0]]
        if table != OWNERS:
            xml = re.sub(r'(?:name|cref)="[^"]*"', lambda match: rename(match[0]), tail[2])
            row.extend((rename(tail[1]), xml))
        tables[table].extend((json.dumps(row, ensure_ascii=False, separators=(",", ":")) + "\n").encode())
    candidate = Snapshot({t: bytes(b) for t, b in tables.items()}, before.manifests)
    unique((key[1:], key[0]) for key in candidate.rows if key[0] != OWNERS)
    if footprint(candidate) != plan[step]["to"]:
        raise ValueError(f"P011 {step}: unexpected migration output")
    return candidate


def same(left, right):
    return left.tables == right.tables and left.manifests == right.manifests


def layer(before, after, step):
    if step == "B":
        if (before.migration or not after.migration or before.tables != after.tables
                or footprint(before) != after.migration["C"]["from"]
                or after.manifests != {**before.manifests, P011: after.manifests[P011]}):
            raise ValueError("P011 B: registration must precede migration on approved originals")
    elif not same(migrate(before, step), after):
        raise ValueError(f"P011 {step}: changed migration or baseline")


def replay(before, after, base, head):
    if not all(re.fullmatch("[0-9a-f]{40}", ref) for ref in (base, head)):
        raise ValueError("P011: expected full base and source SHAs")
    refs = git_bytes("rev-list", "--first-parent", "--reverse", head, "^" + base).decode().splitlines()
    if (not refs or refs[-1] != head or
            not same(before, at(git_bytes("rev-parse", refs[0] + "^1").decode().strip()))):
        raise ValueError("P011: missing integration history or stale branch")
    steps = iter("BCD")
    for ref in refs:
        current = at(ref)
        if not same(before, current):
            layer(before, current, next(steps, None))
            before = current
    if next(steps, None) or not same(before, after):
        raise ValueError("P011: incomplete migration or merge differs from integration")


def delta(before, after, version):
    if after.migration and not before.migration:
        raise ValueError("P011: unapproved registration route")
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
        if current.migration and not previous.migration:
            parents = git_bytes("show", "-s", "--format=%P", ref).decode().split()
            if version != "0.4.13" or len(parents) != 2:
                raise ValueError(f"{ref}: expected P011 integration merge on dev/0.4.13")
            replay(previous, current, *parents)
            exact("release before P011", applied, before.rows.keys() - previous.rows.keys())
            before = previous = current
            applied.clear()
            continue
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
    if args.base_branch == "dev/0.4.13" and args.head_branch == INTEGRATION:
        replay(target, candidate, args.base, args.head)
    elif args.head_branch in LAYERS:
        index = LAYERS.index(args.head_branch)
        if args.base_branch != INTEGRATION and (not index or args.base_branch != LAYERS[index - 1]):
            raise ValueError("P011: wrong comparison branch")
        if index:
            layer(target, candidate, "ABCD"[index])
        elif target.migration or not same(target, candidate):
            raise ValueError("P011 A: unexpected API changes")
    elif args.head_branch.startswith(PREFIX):
        raise ValueError("P011: unexpected branch")
    elif args.base_branch == "master" and re.fullmatch("dev/" + VERSION, args.head_branch):
        release(target, candidate, args.base, args.head, args.head_branch[4:])
    elif re.fullmatch("dev/" + VERSION, args.base_branch):
        task(target, candidate, args.head_branch, args.base_branch[4:])
    else:
        raise ValueError(f"Unsupported API route: {args.head_branch} -> {args.base_branch}")


def route(base, head, stack):
    if base == INTEGRATION or base in LAYERS:
        if stack and stack != INTEGRATION:
            raise ValueError("Unexpected P011 stack target")
        if head not in LAYERS or base != INTEGRATION and LAYERS.index(head) != LAYERS.index(base) + 1:
            raise ValueError("Unexpected P011 layer")
        return "dev/0.4.13"
    return base


if __name__ == "__main__":
    import sys
    print(route(*sys.argv[1:]))
