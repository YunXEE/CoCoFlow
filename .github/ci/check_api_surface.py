"""Compare the candidate's observed module contracts and compiler XML with approved lists."""

import argparse
import hashlib
import json
import re
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path

import api_changes
import api_overloads
import check_stateflow_api
from api_changes import unique
from collect_api_surface import MODULES, git


PLACEHOLDER = re.compile(r"^(?:todo\b|tbd\b|fixme\b|placeholder\b|待补|占位)", re.I)


def read_docs(path, assembly):
    tree = ET.parse(path)
    if tree.findtext("assembly/name") != assembly:
        raise ValueError(f"{path}: XML identity is not {assembly}")
    entries = tree.findall("members/member")
    return unique((entry.attrib["name"], entry) for entry in entries)


def normalize_doc(element):
    for node in element.iter():
        if node.tag != "code" and node.text:
            node.text = re.sub(r"\s+", " ", node.text).strip() if node.text.isspace() else re.sub(r"\s+", " ", node.text)
        if node.tail:
            node.tail = re.sub(r"\s+", " ", node.tail) if not node.tail.isspace() else ""
    element.tail = None
    return ET.canonicalize(ET.tostring(element, encoding="unicode"))


def documentation_error(key, all_docs, inherits, seen=()):
    if key in seen:
        return "inheritdoc cycle"
    document = all_docs.get(key)
    if document is None:
        return "missing XML member"
    summary = document.find("summary")
    if summary is None:
        links = document.findall("inheritdoc")
    else:
        text = " ".join("".join(summary.itertext()).split())
        if PLACEHOLDER.match(text):
            return "placeholder summary"
        links = summary.findall(".//inheritdoc")
        if not links and (text or any(node.get("cref") or node.get("name") for node in summary)):
            return None
    if len(links) > 1:
        return "inheritdoc does not resolve uniquely"
    if not links:
        return "empty or missing summary"
    inherit, = links
    targets = [inherit.get("cref")] if inherit.get("cref") else inherits.get(key, [])
    if len(targets) != 1:
        return "inheritdoc does not resolve uniquely"
    matches = [identity for identity in all_docs if identity[1] == targets[0]]
    if len(matches) != 1:
        return "inheritdoc does not resolve uniquely"
    target, = matches
    path = inherit.get("path")
    if path is not None:
        # Only an inline link can supply the contents without the summary element.
        selector = path.strip()
        if summary is not None:
            selector = selector.removesuffix("/node()")
        if selector not in ("summary", "/summary", "./summary"):
            return f"unsupported inheritdoc path {path!r} for summary; use /summary or omit path"
        if all_docs[target].find("summary") is None:
            return f"inheritdoc path {path!r} selected no summary"
    return documentation_error(target, all_docs, inherits, (*seen, key))


def write_lines(path, rows):
    path.write_text("".join(json.dumps(row, ensure_ascii=False, separators=(",", ":")) + "\n" for row in rows),
                    encoding="utf-8")


def check_coverage(target, provenance, sources):
    modules = {}
    for table in api_changes.TABLES:
        for name, _ in target.module(table):
            modules.setdefault(name, set()).add(table)
    expected = {name: next(iter(groups)) if len(groups) == 1 else "Shared" for name, groups in modules.items()}
    configured = unique((name, module) for module, names in MODULES.items() for name in names)
    observed = {name: entry["module"] for name, entry in provenance["assemblies"].items()}
    missing = expected.keys() - (observed.keys() & configured.keys() & sources.keys())
    print(f"Signature assemblies: expected {expected}, collected {observed}, missing {sorted(missing)}")
    if expected != configured or expected != observed or missing:
        raise ValueError(f"API coverage mismatch: configured {configured}, missing {sorted(missing)}")


def shared_module(owner):
    for module in api_changes.TABLES:
        if owner.startswith((f"T:CoCoFlow.{module}.", f"T:CoCoFlow.Editor.{module}.")):
            return module
    if owner.startswith("T:CoCoFlow.Editor.PlayerMetadata."):
        return "StateGraph"
    return None


def collect_lists(inputs, owners, provenance):
    if (provenance["sha"], provenance["tree"]) != (
        git("rev-parse", "HEAD"), git("rev-parse", "HEAD^{tree}"),
    ):
        raise ValueError("Unity API inputs were collected from a different checkout")
    records = {module: {} for module in api_changes.TABLES}
    docs = {}
    all_docs = {}
    inherits = {}
    for bucket, assemblies in MODULES.items():
        for assembly in assemblies:
            source = provenance["assemblies"].get(assembly)
            if not source or source.get("module") != bucket:
                raise ValueError(f"{assembly}: missing or misassigned {bucket} input")
            fingerprints = source["inputs"]
            for suffix in (".dll", ".xml", ".json"):
                path = inputs / (assembly + suffix)
                data = path.read_bytes()
                if not data or hashlib.sha256(data).hexdigest() != fingerprints.get(path.name):
                    raise ValueError(f"{path}: artifact differs from the collection record")
            entries = json.loads((inputs / (assembly + ".json")).read_bytes(), object_pairs_hook=unique)
            if not entries:
                raise ValueError(f"{assembly}: no API entries")
            documents = read_docs(inputs / (assembly + ".xml"), assembly)
            all_docs.update({(assembly, key): document for key, document in documents.items()})
            for entry in entries:
                module = shared_module(entry["Owner"]) if bucket == "Shared" else bucket
                if not module:
                    continue
                key = entry["Id"]
                group = module if module != "StateGraph" else owners.get((assembly, entry["Owner"]))
                if group not in (module, "Host"):
                    raise ValueError(f"{assembly}: unclaimed declaring type {entry['Owner']} ({entry['Source']})")
                identity = assembly, key
                if identity in records[module]:
                    raise ValueError(f"{assembly}: duplicate {key}")
                if type(entry["NeedsDocs"]) is not bool:
                    raise ValueError(f"{identity}: invalid NeedsDocs")
                docs[identity] = entry["NeedsDocs"] and group != "Host"
                inherits[identity] = entry["Inherits"].splitlines()
                contract = normalize_doc(documents[key]) if key in documents else ""
                records[module][identity] = [assembly, key, group, entry["Signature"], contract]
    return records, docs, all_docs, inherits


def compare(label, expected, actual):
    errors = []
    for key in sorted(expected.keys() | actual.keys()):
        before = expected.get(key)
        after = actual.get(key)
        if before != after:
            kind = "added" if before is None else "missing" if after is None else "changed"
            errors.append(f"{label}: {kind} {key[0]} {key[1]}\n  expected: {before}\n  actual:   {after}")
    return errors


def check(args):
    provenance = json.loads((args.inputs / "inputs.json").read_bytes(), object_pairs_hook=unique)
    candidate = api_changes.checkout(include_plans=args.mode == "api")
    owners = {key: row[2] for key, row in candidate.module(api_changes.OWNERS).items()}
    if args.mode == "api":
        print(f"PR target {args.base}, source {args.head}, tested {provenance['sha']}, tree {provenance['tree']}")
        target = api_changes.at(args.base)
        sources = api_overloads.inventory(api_overloads.ROOT)
        api_changes.verify(args, target, candidate)
        if candidate.migration and (args.head_branch.startswith(api_changes.PREFIX) or not target.migration):
            assemblies = candidate.migration["assemblies"]
            names = {name for new, old in assemblies.items() for name in ([new] if new in sources else old)}
            if names != set(sources):
                raise ValueError(f"Unexpected production assemblies: {sorted(names ^ set(sources))}")
        check_coverage(candidate, provenance, sources)
    records, docs, all_docs, inherits = collect_lists(args.inputs, owners, provenance)
    errors = []
    for module, actual in records.items():
        if args.mode == "record":
            output = args.output / (module + ".jsonl")
            write_lines(output, (actual[key] for key in sorted(actual)))
            print(f"{module}: proposed {len(actual)} records in {output}")
            continue
        approved = candidate.module(module)
        summaries = {key for key, row in approved.items() if row[4] and ET.fromstring(row[4]).find("summary") is not None}
        required = summaries | {key for key in actual if docs[key]}
        if args.mode == "api":
            errors.extend(compare(module, {k: v[2:4] for k, v in approved.items()},
                                  {k: v[2:4] for k, v in actual.items()}))
            for key in sorted(actual.keys() & approved.keys()):
                if actual[key][4] != approved[key][4]:
                    message = f"{module}: XML changed {key[0]} {key[1]}"
                    if args.head_branch.startswith(api_changes.PREFIX) or candidate.migration and not target.migration:
                        errors.append(message)
                    else:
                        print(message)
        else:
            for assembly, member in sorted(required & actual.keys()):
                if error := documentation_error((assembly, member), all_docs, inherits):
                    errors.append(f"{module}: {assembly} {member}: {error}")
        print(f"{module}: {len(actual)} API entries, {len(required)} required summaries")
    if errors:
        print("\n".join(errors))
        return True
    if args.mode == "api":
        check_stateflow_api.verify(args.inputs, provenance)
        api_overloads.check_report(args.inputs, provenance, sources)
    return False


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("api", "docs", "record"))
    parser.add_argument("inputs", type=Path)
    parser.add_argument("--base")
    parser.add_argument("--head")
    parser.add_argument("--head-branch", default="")
    parser.add_argument("--base-branch", default="")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    if args.mode == "record" and args.output is None:
        parser.error("record requires --output")
    if args.mode == "api" and not (args.base and args.head):
        parser.error("api requires --base and --head")
    try:
        raise SystemExit(check(args))
    except (OSError, ValueError, KeyError, TypeError, ET.ParseError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"API input error: {error}\n")
