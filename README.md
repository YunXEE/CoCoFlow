![CoCoFlow](.github/assets/cocoflow-banner.svg)

> **Version**: 0.4.13 · **Unity**: 6000+
>
> [简体中文](README.zh-CN.md)

CoCoFlow is a Unity 6 state-flow framework built around typed input, a layered
StateGraph, transactional Context commits, Temporal restore, and explicit
runtime ownership.

## New in 0.4.13

CoCoFlow now groups production code into `CoCoFlow.Core`, `CoCoFlow.Runtime` and
`CoCoFlow.Editor`. Update assembly references and namespaces before recompiling.
Actor rewind remains available. Restoring a frame does not reload map regions
or reclaim returned objects from a pool. Some 0.4.12 saves may fail to load. Read the
[migration notes](CHANGELOG.md#0413---2026-12-31) before resaving assets.

## What “mature” means

For this release, **mature** means that the public Runtime API is stable, the
module has been used in a real project to complete its stated responsibility,
and its known boundaries are documented. Explicit changes in the release's
changelog take precedence over compatibility expectations. It does **not** mean newest
architecture, maximum performance, complete Editor tooling, zero defects, or
marketplace certification.

| Module | Status | Accurate scope |
|---|---|---|
| Core Engine | **Mature** | CoCoFlow.Core for pure gameplay, with StateGraph components in Unity. |
| Camera | **Mature** | Originated in 0.3.9; the current Rig, priority, and mode APIs are stable and usable. |
| Persistence | **Mature** | Originated in 0.3.9; supports schema v2, Containers, and StateGraph ContextFrame persistence. |
| UI | **Mature** | Originated in 0.3.9; Panel, Widget, Input, and Content-ownership APIs are stable and usable, but this is not a high-performance UI framework. |
| Map | **Immature** | The current implementation is usable, but public APIs and configuration/serialized shapes are not compatibility-guaranteed. |
| Pooling | **Immature** | The current implementation is usable, but public APIs and configuration/serialized shapes are not compatibility-guaranteed. |
| Other modules | **Unrated** | No maturity or immaturity judgment is made for this release. |

The Core Engine maturity statement does not include the StateGraph Editor or
the older `Runtime/Core/*.cs` EventBus, Services, and Context facilities.

## Core flow

```text
Ordered Intent sources          CoCoEventBus.Publish
          ↓                               ↓
      IntentFrame                Sealed events → OnEvent
          └──────────────┬────────────────┘
               Layered StateGraph Step
                        ↓
              Finalized OperationFrame
                        ↓
      Operators + staged Context candidate
                        ↓
                    Atomic commit
                        ├─ committed ContextFrame
                        ├─ Committed events + Trace
                        └─ Temporal / persistence projection
```

Each actor owns its runtime state. StateLogic reads immutable Tick input,
updates activation Memory, writes declared Operations, and stages
outgoing events. The Host validates bindings before
start, stages one candidate tick, and either commits the full actor transaction
or keeps the previous authority unchanged. `CoCoEventBus.Publish` delivers
immediately in independent scripts and after commit in Logic and Operators.
See [0.4.12 bindings](Docs/StateGraphRuntime.md#standard-binding-startup)
and [directed replies](Docs/StateGraphRuntime.md#directed-replies).

Temporal restore is same-session and exact-layout. Durable save data is a
separate Persistence schema; the two are intentionally not the same wire
format.

## Install

Add the package from Unity Package Manager with the Git URL:

```text
https://github.com/YunXEE/CoCoFlow.git#v0.4.13
```

Or add this entry to `Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.yunxee.cocoflow": "https://github.com/YunXEE/CoCoFlow.git#v0.4.13"
  }
}
```

Before importing CoCoFlow 0.4.13, install UniTask, DOTween and its Modules,
then enable `DOTWEEN` and `UNITASK_DOTWEEN_SUPPORT`. UPM installs uGUI and Addressables
even for Direct-only projects. Check **CoCoFlow > Utility Panel** after compilation. See
the [dependency matrix](Docs/DependencyMatrix.md).

## Documentation

- [Documentation index](Documentation~/index.md)
- [StateGraph Asset and Compiler](Docs/StateGraphCompiler.md)
- [StateGraph Runtime and Host](Docs/StateGraphRuntime.md)
- [State Flow / Event Boundary](Docs/ContextNetworkBoundary.md)
- [Temporal Rewind](Docs/TemporalRewind.md)
- [Input](Docs/Module-Input.md)
- [Camera](Docs/Module-Camera.md)
- [Persistence](Docs/Module-Persistence.md)
- [UI](Docs/Module-UI.md)
- [Map](Docs/Module-Map.md)
- [Pooling](Docs/ObjectPooling.md)
- [Changelog](CHANGELOG.md)

## Release policy

Once the Unity CI gate is enabled, patch (Z) releases use complete automated
package validation and a small version-closing commit. Minor (Y) releases retain
full version acceptance. Task acceptance remains required for both.
See the [CI and release-gate scope](.github/ci/README.md).

CoCoFlow 0.4.x will iterate in small steps. Mature Runtime surfaces are treated
as stable APIs, with explicit breaking changes documented per release. Map and
Pooling may change their APIs, configuration, and serialized structures during
0.4.x. Unrated modules should be evaluated from
their implementation and module documentation rather than inferred from this
table.

## License

MIT
