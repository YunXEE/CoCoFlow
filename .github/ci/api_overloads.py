"""Pin the CI-only analyzer, inventory Unity sources, and verify its execution evidence."""

import hashlib
import io
import json
import re
import subprocess
import tempfile
import urllib.request
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

from api_changes import HERE, unique
from prepare_unity_host import checked_bytes

ROOT = HERE.parents[1]
RULES = {"RS0026": "Warning", "RS0027": "Warning"}
SELF_TESTS = {
    "original": [], "renamed": [], "ambiguous": ["RS0026", "CS0121"],
    "shorter": ["RS0027"], "longest": [], "noInterface": [],
}


def config():
    lock = json.loads((HERE / "api-overloads.json").read_bytes(), object_pairs_hook=unique)
    if (lock["id"], lock["version"], lock["rules"]) != ("Microsoft.CodeAnalysis.PublicApiAnalyzers", "3.3.4", RULES):
        raise ValueError("Unexpected analyzer identity or rule policy")
    return lock


def install(directory, lock):
    cache = directory / "analyzer.nupkg"
    if cache.exists():
        data = cache.read_bytes()
    else:
        with urllib.request.urlopen(lock["source"], timeout=60) as response:
            data = response.read()
    checked_bytes(data, lock["packageSha256"], cache.name)
    with zipfile.ZipFile(io.BytesIO(data)) as package:
        meta = ET.fromstring(package.read(lock["id"] + ".nuspec")).find("{*}metadata")
        if any(meta.findtext("{*}" + field) != lock[field] for field in ("id", "version")):
            raise ValueError("NuGet package identity mismatch")
        dll = checked_bytes(package.read(lock["path"]), lock["dllSha256"], lock["path"])
    if not cache.exists():
        cache.write_bytes(data)
    path = directory / Path(lock["path"]).name
    if not path.exists():
        path.write_bytes(dll)
    checked_bytes(path.read_bytes(), lock["dllSha256"], path.name)
    return path


def inventory(root):
    folders = (root / "Runtime", root / "Editor")
    definitions = {}
    guids = {}
    for folder in folders:
        paths = list(folder.rglob("*.asmdef"))
        if not paths:
            raise ValueError(f"No assemblies in {folder}")
        for path in paths:
            name = json.loads(path.read_bytes())["name"]
            meta = path.with_suffix(".asmdef.meta").read_text(encoding="utf-8")
            guid, = re.findall(r"^guid: (\w+)$", meta, re.M)
            if not name or name in definitions.values() or path.parent in definitions or guid in guids:
                raise ValueError(f"Duplicate or empty assembly definition: {path}")
            definitions[path.parent] = guids[guid] = name
    sources = {name: {} for name in sorted(definitions.values())}
    for folder in folders:
        for path in folder.rglob("*.asmref"):
            ref = json.loads(path.read_bytes())["reference"]
            name = guids.get(ref[5:]) if ref.startswith("GUID:") else ref
            if name not in sources or path.parent in definitions:
                raise ValueError(f"Invalid assembly reference: {path}")
            definitions[path.parent] = name
        for path in sorted(folder.rglob("*.cs")):
            owner = next((definitions[p] for p in path.parents if p in definitions), None)
            if not owner:
                raise ValueError(f"Unassigned C# source: {path}")
            # Compare Windows and Linux checkouts in Git's LF convention.
            data = path.read_bytes().replace(b"\r\n", b"\n")
            sources[owner][path.relative_to(root).as_posix()] = hashlib.sha256(data).hexdigest()
    for name, files in sources.items():
        if not files:
            raise ValueError(f"{name}: no C# files")
    return sources


def annotate(name, hit, sources):
    rule, path, line, member = (hit[key] for key in ("rule", "file", "line", "member"))
    if rule not in RULES or path not in sources or type(line) is not int or line < 1 or not member:
        raise ValueError(f"{name}: invalid diagnostic {hit}")

    def escape(value):
        return value.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")

    file = escape(path).replace(",", "%2C").replace(":", "%3A")
    print(f"::warning file={file},line={line},title={rule}::{escape(name)} {escape(member)} {escape(hit['message'])}")


def verify(report, provenance, sources, warnings=True):
    lock = config()
    for field in ("sha", "tree", "unity"):
        if not provenance[field] or report[field] != provenance[field]:
            raise ValueError(f"Overload report {field} mismatch")
    if report["tool"] != lock or report["selfTests"] != SELF_TESTS:
        raise ValueError("Overload analyzer identity, configuration or self-tests differ")
    assemblies = report["assemblies"]
    if sources.keys() != assemblies.keys():
        raise ValueError(f"Overload assembly mismatch: {sorted(sources.keys() ^ assemblies.keys())}")
    for name, files in sources.items():
        result = assemblies[name]
        if result["sources"] != files:
            raise ValueError(f"{name}: wrong C# inputs or content")
        if (result["analyzer"] != lock["analyzer"] or result["rules"] != RULES or
                type(result["actions"]) is not int or result["actions"] <= 0 or result["executed"] is not True):
            raise ValueError(f"{name}: missing analyzer execution or disabled rules")
        inputs = result["inputs"]
        for suffix in (".dll", ".rsp", ".rsp2"):
            key = name + suffix
            if not re.fullmatch("[0-9a-f]{64}", inputs[key]):
                raise ValueError(f"{name}: malformed {suffix} digest")
            if name in provenance["assemblies"] and provenance["assemblies"][name]["inputs"][key] != inputs[key]:
                raise ValueError(f"{name}: different {suffix} from API extraction")
        if not isinstance(result["diagnostics"], list):
            raise ValueError(f"{name}: missing diagnostic list")
        if warnings:
            for hit in result["diagnostics"]:
                annotate(name, hit, files)
    print(f"Overloads: verified {len(assemblies)} assemblies, {sum(map(len, sources.values()))} files, "
          f"{sum(len(a['diagnostics']) for a in assemblies.values())} warnings; {lock['id']} {lock['version']}")


def check_report(inputs, provenance, sources):
    data = (inputs / "overloads.json").read_bytes()
    checked_bytes(data, provenance["overloadsSha256"], "overloads.json")
    verify(json.loads(data, object_pairs_hook=unique), provenance, sources)


def run(reader, host, package, responses, provenance, output):
    lock = config()
    tool = install(reader.parent, lock)
    with tempfile.TemporaryDirectory(prefix="cocoflow-overloads-") as temp:
        request, result = Path(temp) / "request.json", Path(temp) / "result.json"
        request.write_text(json.dumps({"host": str(host), "package": str(package), "dll": str(tool),
                                       "tool": lock, "responses": {k: str(v) for k, v in responses.items()}}),
                           encoding="utf-8")
        subprocess.run(["dotnet", reader, "overloads", request, result], check=True)
        report = json.loads(result.read_bytes(), object_pairs_hook=unique)
    report.update({key: provenance[key] for key in ("sha", "tree", "unity")}, tool=lock)
    verify(report, provenance, inventory(ROOT), warnings=False)
    data = (json.dumps(report, indent=2) + "\n").encode()
    (output / "overloads.json").write_bytes(data)
    provenance["overloadsSha256"] = hashlib.sha256(data).hexdigest()
