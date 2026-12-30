"""Compile the StateFlow public API consumer against Unity's compiled DLLs."""

import hashlib
import json
import re
import subprocess
import tempfile
from pathlib import Path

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
    ("default(FinalizedContextCommit).Commit()", "CS1061", "Commit"),
    ("default(ContextFrameArena).TryPrepare(default, default, out _, out _)", "CS1061", "TryPrepare"),
    ("default(FinalizedContextCommit).CommitNoFailUnchecked()", "CS1061", "CommitNoFailUnchecked"),
)
HOST_REFERENCES = ("CoCoFlow.Core", "CoCoFlow.Runtime.StateGraph")
GAME_REFERENCES = ("CoCoFlow.Core",)


def check_sources(package):
    runtime = package / "Runtime"
    definition = json.loads((runtime / "Core/CoCoFlow.Core.asmdef").read_bytes())
    if (not definition["noEngineReferences"] or not definition["overrideReferences"]
            or definition["references"] or definition["precompiledReferences"]):
        raise ValueError("Core must compile without engine or third-party references")
    if list(runtime.rglob("*.asmref")) or (runtime / "StateGraph/Contracts").exists():
        raise ValueError("Unexpected legacy StateGraph reference or directory")
    for folder in ("State", "Graph", "Instance", "Temporal"):
        if not (runtime / "Core/StateGraph" / folder).is_dir() or (runtime / "StateGraph" / folder).exists():
            raise ValueError(f"Expected Core/StateGraph/{folder}")
    for folder, namespace in (("Core/StateGraph", "CoCoFlow.StateGraph"), ("StateGraph", "CoCoFlow.Runtime.StateGraph")):
        for path in (runtime / folder).rglob("*.cs"):
            declared = re.findall(r"^\s*namespace\s+([\w.]+)", path.read_text(encoding="utf-8-sig"), re.M)
            if any(name != namespace for name in declared):
                raise ValueError(f"{path}: expected {namespace}")


def probes():
    for expr in ("_ = CoCoLog.WarningSink", "CoCoLog.WarningSink = null"):
        yield CORE_CONSUMER, "using CoCoFlow.Core;", expr, "CS0117", "WarningSink"
    for retired in ("Input.Contracts.InputIntent", "Animation.Contracts.AnimFeedbackIntent"):
        yield GAME_CONSUMER, "", f"_ = typeof(CoCoFlow.Runtime.{retired})", "CS0234", "Runtime"
    yield CORE_CONSUMER, "", "_ = typeof(CoCoFlow.Input.InputIntent)", "CS0234", "InputIntent"
    for symbol in ("CameraIntentData", "CameraOperationSection"):
        yield GAME_CONSUMER, "", f"_ = typeof(CoCoFlow.Runtime.Camera.Contracts.{symbol})", "CS0234", "Runtime"
        yield GAME_CONSUMER, "", f"_ = typeof(CoCoFlow.Camera.{symbol})", "CS0234", symbol
    imports = "using CoCoFlow.StateGraph;\nusing CoCoFlow.Runtime.StateGraph;\nusing CoCoFlow.Input;"
    for expr, code, symbol in DENIED:
        yield CONSUMER, imports, expr, code, symbol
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
        yield GAME_CONSUMER, None, source, code, reason


def expected():
    return {CORE_CONSUMER: "ok", GAME_CONSUMER: "ok", CONSUMER: "ok",
            **{expr: code for _, _, expr, code, _ in probes()}}


def verify(inputs, provenance):
    report = (inputs / "consumers.json").read_bytes()
    if hashlib.sha256(report).hexdigest() != provenance["consumersSha256"]:
        raise ValueError("Consumer report digest mismatch")
    if json.loads(report) != {**provenance["assemblies"], "sha": provenance["sha"],
                              "tree": provenance["tree"], "results": expected()}:
        raise ValueError("Consumer identity, inputs or diagnostics mismatch")


def collect(host, package, compiler, responses, output, provenance):
    check_sources(package)
    product = host / "Library/ScriptAssemblies"
    generator = package / "Runtime/Core/StateGraph/CoCoFlow.StateFlow.Generator.dll"
    results = {}
    with tempfile.TemporaryDirectory(prefix="cocoflow-stateflow-api-") as temporary:
        directory = Path(temporary)
        probe = directory / "Denied.cs"
        probe.write_text("", encoding="utf-8")
        commands = {}

        def build(name, files, assemblies, dependency=None):
            engine = name == CONSUMER
            rsp = responses[HOST_REFERENCES[-1] if engine else GAME_REFERENCES[0]]
            refs = [line for line in rsp.read_text(encoding="utf-8-sig").splitlines()
                    if line.startswith("-r:") and not re.search(r"[/\\]CoCoFlow\.", line)
                    and (engine or "/NetStandard/" in line.replace("\\", "/"))]
            if not refs:
                raise ValueError(f"{name}: no Unity compiler references")
            refs.extend(f'-r:"{product / assembly}.dll"' for assembly in assemblies)
            if dependency:
                refs.extend([f'-r:"{directory / dependency}.dll"', f'-analyzer:"{generator}"'])
            options = directory / (name + ".rsp")
            options.write_text("\n".join(refs), encoding="utf-8")
            commands[name] = [*compiler, "-noconfig", "-nostdlib", "-target:library", "-langversion:9",
                              "-warnaserror+", "-nowarn:0649", "-preferreduilang:en-US", "-utf8output",
                              f"-out:{directory / name}.dll", "@" + str(options), probe, *(CHECK / f for f in files)]
            subprocess.run(commands[name], cwd=host, check=True)
            results[name] = "ok"

        build(CORE_CONSUMER, ["CoreApi.cs"], GAME_REFERENCES[:1])
        build(GAME_CONSUMER, ["GameplayApi.cs", "CameraApi.cs"], GAME_REFERENCES, CORE_CONSUMER)
        build(CONSUMER, ["RequiredApi.cs"], HOST_REFERENCES, GAME_CONSUMER)
        for name, imports, expr, code, reason in probes():
            if imports is None:
                source = "using CoCoFlow.StateGraph;\nnamespace CoCoFlow.CI.Probes { " + expr + " }"
            else:
                source = imports + "\nclass Denied { void Probe() {\n" + expr + ";\n} }"
            probe.write_text(source, encoding="utf-8")
            result = subprocess.run(commands[name], cwd=host, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                    encoding="utf-8")
            errors = {line for line in result.stdout.splitlines() if ": error " in line}
            pattern = rf"(?:^|[/\\])Denied\.cs\(\d+,\d+\): error {code}: "
            if imports is not None:
                pattern += r".*'" + re.escape(reason) + r"(?:<[^']*>)?'"
            if not result.returncode or not errors or any(
                    not re.search(pattern, line) or reason not in line for line in errors):
                raise ValueError(f"{expr}: expected only {code} for {reason}\n{result.stdout}")
            results[expr] = code
            print(f"Denied {expr}: {code}", flush=True)
    report = json.dumps({**provenance["assemblies"], "sha": provenance["sha"],
                         "tree": provenance["tree"], "results": results}, indent=2).encode()
    (output / "consumers.json").write_bytes(report)
    provenance["consumersSha256"] = hashlib.sha256(report).hexdigest()
