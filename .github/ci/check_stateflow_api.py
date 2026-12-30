"""Compile the StateFlow public API consumer against the package's source assemblies."""

import argparse
import json
import os
import re
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CHECK = Path(__file__).with_name("stateflow-api")
CONSUMER = "CoCoFlow.CI.ExternalStateFlowConsumer"
CORE_CONSUMER = "CoCoFlow.CI.CoreConsumer"
GAME_CONSUMER = "CoCoFlow.CI.GameplayConsumer"
# Each expression is checked in an otherwise compiling external Host consumer.
DENIED = (
    ("HostProjectBindings.ResetForTests()", "CS0117", "ResetForTests"),
    ("StateGraphInstance.TryCreate(null, default, null, null, null, out _, out _)",
     "CS0122", "StateGraphInstance"),
    ("ContextFrameReadView.TryCreate(default, out _)", "CS0117", "TryCreate"),
    ("_ = new GraphAssetCompiler()", "CS0122", "GraphAssetCompiler"),
    ("_ = typeof(GraphAssetCompileResult)", "CS0122", "GraphAssetCompileResult"),
    ("_ = new StateGraphCompiler()", "CS0122", "StateGraphCompiler"),
    ("_ = default(StateExecutionContext).Operations", "CS1061", "Operations"),
    ("_ = new StateExecutionContext()", "CS1729", "StateExecutionContext"),
    ("_ = new TransitionHandle(new object(), 0, 0, default, default, default, 0)", "CS1729", "TransitionHandle"),
    ("_ = typeof(StateEventOutboxWriter)", "CS0246", "StateEventOutboxWriter"),
    ("_ = typeof(IEventInboxAdapter<>)", "CS0246", "IEventInboxAdapter"),
    ("_ = default(StateExecutionContext).Inbox", "CS1061", "Inbox"),
    ("_ = default(StateExecutionContext).Outbox", "CS1061", "Outbox"),
    ("_ = default(OperatorExecutionContext).EventOutbox", "CS1061", "EventOutbox"),
    ("_ = new StateGraphSource(0, 0, default, null, null)", "CS1729", "StateGraphSource"),
    ("_ = typeof(OperationReader)", "CS0122", "OperationReader"),
    ("_ = typeof(OperationViewContext<>)", "CS0122", "OperationViewContext"),
    ("_ = typeof(IOperationViewFactory<>)", "CS0122", "IOperationViewFactory"),
    ("_ = typeof(InstanceClock)", "CS0122", "InstanceClock"),
    ("_ = typeof(IntentConsumeAttribute)", "CS0246", "IntentConsumeAttribute"),
    ("_ = typeof(OperationProvideAttribute)", "CS0246", "OperationProvideAttribute"),
    ("_ = typeof(ConditionAttribute)", "CS0246", "ConditionAttribute"),
    ("_ = typeof(OperationSectionAttribute)", "CS0246", "OperationSectionAttribute"),
    ("_ = RawIntents.Player", "CS0103", "RawIntents"),
    ("_ = typeof(CoCoFlow.Runtime.Input.Contracts.InputIntent)", "CS0234", "InputIntent"),
    ("_ = typeof(CoCoFlow.Runtime.Animation.Contracts.AnimFeedbackIntent)", "CS0234", "Animation"),
    ("default(FinalizedContextCommit).Commit()", "CS1061", "Commit"),
    ("default(ContextFrameArena).TryPrepare(default, default, out _, out _)", "CS1061", "TryPrepare"),
    ("default(FinalizedContextCommit).CommitNoFailUnchecked()", "CS1061", "CommitNoFailUnchecked"),
)
ENGINE = "UnityEngine.CoreModule"
HOST_REFERENCES = (
    "CoCoFlow.Runtime.Core",
    "CoCoFlow.Runtime.StateGraph.Contracts",
    "CoCoFlow.Runtime.Input.Contracts",
    "CoCoFlow.Runtime.StateGraph",
)
GAME_REFERENCES = (
    "CoCoFlow.Runtime.Core", "CoCoFlow.Runtime.StateGraph.Contracts",
    "CoCoFlow.Runtime.Input.Contracts", "CoCoFlow.Runtime.Camera.Contracts",
)
RUNTIME = tuple(dict.fromkeys(HOST_REFERENCES + GAME_REFERENCES))


def runtime_sources(root=ROOT):
    """Group checked-in C# sources by their nearest Unity assembly definition."""
    directories = {}
    definitions = {}
    for path in sorted((root / "Runtime").rglob("*.asmdef")):
        definition = json.loads(path.read_text(encoding="utf-8-sig"))
        name = definition["name"]
        directories[path.parent] = name
        definitions[name] = definition
    for path in (root / "Runtime").rglob("*.asmref"):
        reference = json.loads(path.read_text(encoding="utf-8-sig"))["reference"]
        if reference.startswith("GUID:"):
            for definition in (root / "Runtime").rglob("*.asmdef"):
                if f"guid: {reference[5:]}" in definition.with_suffix(".asmdef.meta").read_text().splitlines():
                    reference = directories[definition.parent]
                    break
        directories[path.parent] = reference

    sources = {name: [] for name in RUNTIME}
    for path in sorted((root / "Runtime").rglob("*.cs")):
        owner = next((directories[parent] for parent in path.parents if parent in directories), None)
        if owner in sources:
            sources[owner].append(path)
    pure = "CoCoFlow.Runtime.StateGraph.Contracts"
    unity = "CoCoFlow.Runtime.StateGraph"
    for folder in ("State", "Graph", "Instance", "Temporal"):
        if (root / "Runtime/StateGraph" / folder).exists():
            raise ValueError(f"Runtime/StateGraph/{folder}: expected under Runtime/StateGraph/Contracts")
        if directories.get(root / "Runtime/StateGraph/Contracts" / folder) != pure:
            raise ValueError(f"Runtime/StateGraph/Contracts/{folder}: expected its own .asmref to {pure}, not just the parent .asmdef")
    owners = {path: name for name, files in sources.items() for path in files}
    for module in ("StateGraph", "StateGraphHost"):
        module_path = root / "Runtime" / module
        for path in sorted(module_path.rglob("*.cs")):
            relative = path.relative_to(module_path)
            if module == "StateGraph":
                namespaces = re.findall(r"^\s*namespace\s+([\w.]+)", path.read_text(encoding="utf-8-sig"), re.MULTILINE)
                if any(namespace != "CoCoFlow.Runtime.StateGraph" for namespace in namespaces):
                    raise ValueError(f"{path.relative_to(root)}: expected the shared StateGraph namespace")
            expected = pure if module == "StateGraph" and relative.parts[0] == "Contracts" else unity
            if path.name in ("StateConfig.cs", "FieldConfig.cs"):
                expected = pure
            if owners.get(path) != expected:
                raise ValueError(f"{path.relative_to(root)}: expected {expected}, compiled in {owners.get(path)}")
    return definitions, sources


def write_project(directory, name, framework, sources, projects=(), engine=None, unsafe=False, analyzer=False):
    project = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
    props = ET.SubElement(project, "PropertyGroup")
    ET.SubElement(props, "TargetFramework").text = framework
    ET.SubElement(props, "EnableDefaultCompileItems").text = "false"
    ET.SubElement(props, "AllowUnsafeBlocks").text = str(unsafe).lower()
    ET.SubElement(props, "DisableTransitiveProjectReferences").text = "true"
    ET.SubElement(props, "LangVersion").text = "9.0"
    # Unity fills serialized fields and does not report the SDK's serialization obsoletion.
    ET.SubElement(props, "NoWarn").text = "CS0649;SYSLIB0050"
    items = ET.SubElement(project, "ItemGroup")
    if analyzer:
        dll = ROOT / "Runtime/StateGraph/Contracts/CoCoFlow.StateFlow.Generator.dll"
        ET.SubElement(items, "Analyzer", Include=str(dll.resolve(strict=True)))
    for path in sources:
        ET.SubElement(items, "Compile", Include=str(path))
    for reference in projects:
        ET.SubElement(items, "ProjectReference", Include=f"../{reference}/{reference}.csproj")
    if engine:
        assembly = ET.SubElement(items, "Reference", Include=ENGINE)
        ET.SubElement(assembly, "HintPath").text = str(engine)
    path = directory / name / f"{name}.csproj"
    path.parent.mkdir()
    ET.indent(project)
    ET.ElementTree(project).write(path, encoding="utf-8")
    return path


def require_denied(command, env, directory, probe, imports, expression, code, symbol):
    probe.write_text(imports + "\nclass Denied { void Probe() {\n" + expression + ";\n} }\n", encoding="utf-8")
    build = subprocess.run([*command, "--no-restore"], cwd=directory, env=env,
                           stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    errors = {line.strip() for line in build.stdout.splitlines() if ": error " in line}
    expected = re.compile(r"(?:^|[/\\])" + re.escape(probe.name) + r"\(\d+,\d+\): error " +
                          code + r": .*'" + re.escape(symbol) + r"(?:<[^']*>)?'")
    if not build.returncode or not errors or any(not expected.search(line) for line in errors):
        print(f"Expected only {code} for {symbol}.\n{build.stdout}")
        return False
    print(f"Denied {symbol}: {code}", flush=True)
    return True


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--framework", default="net10.0")
    parser.add_argument("--unity-core-module", type=Path, help="Use an installed Unity CoreModule in place of the CI reference shim.")
    args = parser.parse_args()
    engine = args.unity_core_module.resolve(strict=True) if args.unity_core_module else None
    definitions, sources = runtime_sources()
    with tempfile.TemporaryDirectory(prefix="cocoflow-stateflow-api-") as temporary:
        directory = Path(temporary)
        (directory / "NuGet.Config").write_text(
            '<?xml version="1.0"?><configuration><packageSources><clear /></packageSources></configuration>',
            encoding="utf-8",
        )
        if not engine:
            write_project(directory, ENGINE, args.framework, [CHECK / "UnityReference.cs"], unsafe=True)
        for name in RUNTIME:
            definition = definitions[name]
            if not sources[name]:
                raise ValueError(f"{name}: no source files found")
            references = definition["references"]
            if not set(references) <= set(RUNTIME):
                raise ValueError(f"{name}: unexpected reference outside the StateFlow build: {references}")
            uses_engine = not definition["noEngineReferences"]
            print(f"{name}: {len(sources[name])} C# files; references {', '.join(references) or 'none'}", flush=True)
            write_project(
                directory, name, args.framework, sources[name],
                references + ([ENGINE] if uses_engine and not engine else []),
                engine if uses_engine else None,
                unsafe=definition["allowUnsafeCode"],
            )
        core_probe = directory / CORE_CONSUMER / "Denied.cs"
        core = write_project(directory, CORE_CONSUMER, args.framework, [CHECK / "CoreApi.cs", core_probe], [RUNTIME[0]])
        core_probe.write_text("", encoding="utf-8")
        declaration = directory / "Declaration.cs"
        declaration.write_text("", encoding="utf-8")
        gameplay = write_project(directory, GAME_CONSUMER, args.framework,
                                 [CHECK / "GameplayApi.cs", CHECK / "CameraApi.cs", declaration],
                                 [*GAME_REFERENCES, CORE_CONSUMER], analyzer=True)
        probe = directory / "Denied.cs"
        probe.write_text("", encoding="utf-8")
        consumer = write_project(
            directory, CONSUMER, args.framework, [CHECK / "RequiredApi.cs", probe],
            [*HOST_REFERENCES, GAME_CONSUMER] + ([] if engine else [ENGINE]), engine, analyzer=True,
        )
        # Isolate CLI first-run files from the user's .dotnet directory.
        env = dict(os.environ, DOTNET_CLI_HOME=temporary, DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")
        flags = ["--nologo", "-v", "quiet", "-warnaserror", "--disable-build-servers", "-m:1"]
        core_command = ["dotnet", "build", str(core), *flags]
        build = subprocess.run(core_command, cwd=directory, env=env)
        if build.returncode:
            return build.returncode
        print("Core: external consumer may register, query and wait for services, and create diagnostics", flush=True)
        for expression in ("_ = CoCoLog.WarningSink", "CoCoLog.WarningSink = null"):
            if not require_denied(core_command, env, directory, core_probe, "using CoCoFlow.Runtime.Core;",
                                  expression, "CS0117", "WarningSink"):
                return 1
        core_probe.write_text("", encoding="utf-8")
        command = ["dotnet", "build", str(consumer), *flags]
        build = subprocess.run(command, cwd=directory, env=env)
        if build.returncode:
            return build.returncode
        print("StateGraph: external gameplay and Host consumers compile", flush=True)
        for symbol in ("CameraIntentData", "CameraOperationSection"):
            expression = f"_ = typeof(CoCoFlow.Runtime.Camera.Contracts.{symbol})"
            if not require_denied(["dotnet", "build", str(gameplay), *flags], env, directory,
                                  declaration, "", expression, "CS0234", symbol):
                return 1
        declaration.write_text("", encoding="utf-8")
        imports = "using CoCoFlow.Runtime.StateGraph;\nusing CoCoFlow.Runtime.Input.Contracts;"
        for expression, code, symbol in DENIED:
            if not require_denied(command, env, directory, probe, imports, expression, code, symbol):
                return 1
        probe.write_text("", encoding="utf-8")
        direct = "must directly inherit IOperation<Continuous> or IOperation<Discrete>"
        invalid = (
            ("interface IBad : IOperation { }", "COCOOP001", direct),
            ("interface IChild : IExternalOperation { }", "COCOOP001", direct),
            ("struct Continuous { } interface IBad : IOperation<Continuous> { }", "COCOOP001", direct),
            ("interface IBad : IOperation<Continuous>, IOperation<Discrete> { }", "COCOOP001", direct),
            ("[Operation] interface IBad : IOperation<Continuous> { }", "CS0592", "Operation"),
            ("[Operation(Mode.Continuous)] interface IBad : IOperation<Continuous> { }", "CS1729", "Operation"),
            ("class Bad { [Operation(Mode.Discrete)] public IExternalOperation Output {get; set;} }",
             "CS1729", "Operation"),
        )
        for source, code, reason in invalid:
            declaration.write_text("using CoCoFlow.Runtime.StateGraph;\nnamespace CoCoFlow.CI.Probes { " + source + " }",
                                   encoding="utf-8")
            build = subprocess.run([*command, "--no-restore"], cwd=directory, env=env,
                                   stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
            errors = {line for line in build.stdout.splitlines() if ": error " in line}
            if not build.returncode or not errors or any(
                not re.search(r"Declaration\.cs\(\d+,\d+\): error " + code + ":", line) or reason not in line
                for line in errors
            ):
                print(f"Expected {code} with {reason}.\n{build.stdout}")
                return 1
            print(f"Denied {source}: {code}", flush=True)
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
