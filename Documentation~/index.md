# CoCoFlow Documentation

This is the Unity Package Manager documentation entry point for CoCoFlow
`0.4.11`.

The mature Runtime surfaces are the Core Engine, Camera, Persistence, and UI.
Here, mature means stable public Runtime APIs, proven project use, and documented
boundaries—not maximum performance, complete Editor tooling, zero defects, or
marketplace certification. Map and Pooling are explicitly immature and do not
guarantee API, configuration, or serialized compatibility. Other modules are
unrated in this release. See the [changelog](../CHANGELOG.md) for version-specific
breaking changes and compatibility boundaries.

## Start here

- [Package overview](../README.md)
- [简体中文概览](../README.zh-CN.md)
- [Changelog](../CHANGELOG.md)
- [Dependency matrix](../Docs/DependencyMatrix.md)

## Animation in 0.4.11

The legacy Animation module has been removed. Projects own animation playback,
progress and root motion in this version. If a scene or prefab used the old
Animation Operator, follow the [StateGraph Host migration
steps](../Docs/StateGraphRuntime.md#migrating-a-0410-scene). A new Animation
module is planned for 0.5.0.

## Windows Player validation for 0.4.8

Recorded Windows x64 implementation runs on Unity 6000.3.27f2 passed 456/456
tests with [Mono / Disabled](https://github.com/YunXEE/CoCoFlow/actions/runs/42481797870)
and [IL2CPP / Medium / OptimizeSpeed](https://github.com/YunXEE/CoCoFlow/actions/runs/42481773588).
Each suite contains 455 package cases and one Player environment guard, with no
failed, skipped or inconclusive cases. Evidence is bound to those runs; the final
integrated release candidate still requires its complete CI gate.

High stripping, other platforms and real-game smoke builds without test
assemblies remain unverified. Test references can retain types that an ordinary
game would otherwise strip, so these results do not certify every game or build
configuration.

## Core Engine

### Runtime Core API migration for 0.4.11

- Use `CoCoLog.Log(string)` for ordinary diagnostics and `CoCoLog.Warning(string)`
  for output that previously appeared as a Unity warning through
  `CoCoStateLog.Print`. Convert objects to text at the call site. The public
  `CoCoStateLog.Install` custom sink has been removed. Ordinary calls and their
  arguments are compiled out when the calling assembly lacks `COCOFLOW_LOG`.
- Use `CoCoEventBus.Publish(value)` for typed events and `to` for an addressed
  reply. See [publication timing](../Docs/StateGraphRuntime.md#publication-and-delivery).
- Put `PersistenceContext` and `StateGraphHost` on the same GameObject.
  Entity saves use the Host's durable context frame. Legacy provider/adapter
  records are unsupported. `PersistenceContext.StableEntityId` and the
  separate container save section remain available.
- Rebuild callers of `LifecycleContext` against
  `CoCoFlow.Runtime.StateGraph.EntityLifecycleState`. Existing serialized
  state values retain their numeric mapping from 0 through 6.

- [StateGraph Asset and Compiler](../Docs/StateGraphCompiler.md)
- [StateGraph Runtime and Host](../Docs/StateGraphRuntime.md)
- [State Flow / Event Boundary](../Docs/ContextNetworkBoundary.md)
- [Temporal Rewind](../Docs/TemporalRewind.md)
- [StateGraph Editor and Runtime Debugger](../Docs/StateGraphEditor.md)

The StateGraph Editor page describes current tooling; Editor behavior is not
part of the Runtime API maturity guarantee. Older EventBus, Services, and
Context facilities under `Runtime/Core/*.cs` are also outside the Core Engine
maturity statement.

### AnyState and submachine folding

Each Layer may bind one `AnyStateLogic`, updating after the ordinary active
path with eligible transition priority and the full Logic binding surface.
Its Memory survives leaf changes; self-reentry resets the current leaf while
preserving ancestors and AnyState. Graphs without AnyState need no migration.
See the [runtime contract](../Docs/StateGraphRuntime.md#anystate-one-persistent-logic-per-layer)
and [Editor setup](../Docs/StateGraphEditor.md#configuring-anystate).

[Collapse Subtree](../Docs/StateGraphEditor.md#collapsing-a-sub-state-machine)
hides descendants and groups crossing transitions with one triangle per real
transition. This Editor session preference preserves graph data and Runtime inputs.

## Modules

- [Camera](../Docs/Module-Camera.md) — mature
- [Persistence](../Docs/Module-Persistence.md) — mature
- [UI](../Docs/Module-UI.md) — mature, with documented efficiency limits
- [Map Region Fidelity](../Docs/Module-Map.md) — immature
- [Object Pooling](../Docs/ObjectPooling.md) — immature
- [Content acquisition and ownership](../Docs/ContentOwnership.md)
- [Input](../Docs/Module-Input.md)
- [Localization](../Docs/Module-Localization.md)

## Typed Persistence Containers

Declare pure business structs with `[Serializable, PersistenceData]`.
`PersistenceContainerHost` stores one table per type, while a
`PersistenceContainer` locks the type, ID and initial values on a business
GameObject. Its business script reads and writes a typed handle; matching type
and ID share data. `PersistenceHost` provides Inspector save configuration and
Editor Debug Mode without changing the existing Graph path.

See [Persistence](../Docs/Module-Persistence.md) for the four Mono roles, lifecycle,
nested data and save format. Old Container gameplay APIs are removed without
data migration. Player save/load cases are included in the tested Windows
profiles above; real-game save/load smoke and other stripping levels remain
unverified.

## Automatic binding and events in 0.4.12

A pure input contract derives from `IIntentContract`. The first Host source
with a non-null value supplies each field. Declare one Operation mode on its
interface with `IOperation<Continuous>` or `IOperation<Discrete>`. A `partial`
component implements the contract and supplies `Sample()` or `Execute`.
Put `[Intent]` and `[Operation]` on Logic properties. Rebind scene references
and verify their order after upgrading. Legacy graph aliases have been removed.
See [component examples](../Docs/StateGraphRuntime.md#standard-binding-startup).

Implement `ICoCoEventListener<T>.OnEvent(in T value)` directly on Logic.
Host startup finds the graph’s receiving types. Each active listener receives
the sealed events in order before Update. Ordinary scripts subscribe explicitly.
Call `CoCoEventBus.Publish(value)` to publish immediately from an independent
script or after a successful Tick from Logic and Operators. See
[directed replies](../Docs/StateGraphRuntime.md#directed-replies) for
`Sender`, `replyTo` and `to`.

Mark a State with `[State("Attack", ProvidesActionProgress = true)]` and call
`context.TrySetActionProgress(value)` to supply its normalized progress.
Evaluate project-specific rules in the source State's Update before calling
`TryRequestTransitionTo<TTargetLogic>()`. The frame evaluates the requested
edge's window and priority. Empty requests leave the active leaf in place.

## Operator recovery

In the Host's Operators list, each component exposes only the recovery switches
supported by its interfaces: `IHostPersistenceRestoreOperator` for save/load and
`IHostTemporalRestoreOperator` for history. Both switches start off and are independent.
Configure them before starting the Host; running Hosts keep their startup settings.
Reordering the list keeps settings with the component, not the row number.

On a generated Operator, declare a nested `struct State`, use
`Execute(float deltaTime, ref State state)` and implement `Restore(in State state)`.
Explicit `IOperator` implementations read `context.Reader` only inside
`TryRestore(in HostRestoreContext, out CoCoDiagnostic)`.
The Host dispatches enabled Operators in binding order. Normal execution and
Context capture continue whether recovery is enabled or disabled.

Disabled or unsupported recovery retains that Operator's current Outcome slots
(layout defaults before the first commit). Graph/Memory restore from the target
snapshot, then Derived values rebuild from those combined inputs. Preview keeps
the current committed frame as its reference until confirmation.

LocomotionOperator supports both interfaces. CameraOperator
supports save/load only. Non-Operator resource bindings keep their separate role;
Map and Pooling behavior is unchanged.

History capacity remains zero or at least two; zero still permits save/load.
A failed recovery keeps its original recovery purpose for world correction.
Correcting a normal Tick fault requires enabled recovery for every bound Operator.
Scene recovery uses the components configured on the Host.

Locomotion sources now live under `Runtime/Modules/Locomotion`. Its pure C#
contracts remain in the separate `CoCoFlow.Runtime.Locomotion.Contracts` assembly,
in `Runtime/Locomotion/Contracts/LocomotionContract.cs`; existing type names remain unchanged.

## StateLogic properties

Declare reads with `[Intent] public InputIntentContract Input { get; set; }` and writes with
`[Operation] public ILocomotionOperation Movement { get; set; }`.
Use `Movement.MoveZ = speed;` or `Movement.Jump(impulse);` inside the normal callback.
The framework refreshes Intent before the callback. Operation fields compose
by Layer, then AnyState, leaf and ancestor priority. Each State’s last value
wins at its rank, with null yielding to the next State. Bind the corresponding
Intent source and Operator on the Host. Module sources can provide their own
standard registration; see [Host startup](../Docs/StateGraphRuntime.md#standard-binding-startup).
The script template leaves both dependency declarations to the author.

## Config and Memory fields

On the standard binding path, declare public instance fields on StateLogic:

```csharp
[Config] public float Speed = 6f;
[Memory] public bool ImpulseSent;
```

Config values belong to each Graph State. The Graph Editor edits State name,
Logic and Config as a draft; Save applies them together and Discard restores
the saved values. Numeric text commits on confirmation or focus loss.
Use strings, numbers, enums, booleans, nullable values, pure structs, arrays
and `List<T>` in both Config and Memory. Collections are copied by value.
Missing overrides keep initializers, while explicit null, zero, false and
empty collections retain their meanings. Memory is captured and restored
with Context. See [Config collections](../Docs/StateGraphCompiler.md#standard-config-collections).
Standard runtime generic binding is covered by the Windows IL2CPP / Medium
Player suite above. Game-specific reflected types and build settings still need
their own validation.
