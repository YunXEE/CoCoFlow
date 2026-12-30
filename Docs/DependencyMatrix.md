# CoCoFlow Dependency Matrix

> Documentation baseline: `0.4.0` · Updated 2026-12-30. The source of truth is
> `package.json`, asmdef files, and source. This page summarizes the current
> consumer-facing boundary.

## Package dependencies

| Package | Version | Primary consumer |
|---|---:|---|
| `com.unity.inputsystem` | `1.18.0` | Input, Camera, UI |
| `com.unity.localization` | `1.5.9` | Localization and Localization UI |
| `com.unity.addressables` | `2.9.1` | Content Addressables backend |
| `com.unity.ugui` | `2.0.0` | UI and TextMeshPro |
| `com.unity.cinemachine` | `3.1.6` | Camera |
| `com.unity.mathematics` | `1.3.3` | No direct package consumer; resolved transitively via Cinemachine → Splines |
| `com.unity.nuget.newtonsoft-json` | `3.2.2` | Persistence and Container commands |

UPM installs Addressables even for Direct-only projects. Both backends compile.
Choose a backend per resource and ensure the resolved Addressables
version is in `[2.9.1,3.0.0)`.

## Core Engine assembly boundary

| Assembly | Direct package/module references | Unity engine reference |
|---|---|---|
| `CoCoFlow.Runtime.Core` | None | No |
| `CoCoFlow.Runtime.StateGraph.Contracts` | Core | No |
| `CoCoFlow.Runtime.Input.Contracts` | None | No |
| `CoCoFlow.Runtime.StateGraph` | Core, StateGraph.Contracts | Yes |

Use Core for services, diagnostics, logging and the event bus. Add StateGraph.Contracts for
gameplay logic and frame contracts. Add StateGraph for graph assets, scene
components, compilation and Unity lifecycle integration. The corresponding
Editor directories are Core, StateGraph and StateGraphHost. PlayerMetadata stays
in its own engine-free Editor assembly for isolated Player DLL inspection.

## Required integrations

UniTask and DOTween are not entries in `package.json`.

| Integration | Setup before importing CoCoFlow | Current Runtime consumers |
|---|---|---|
| UniTask `[2.5.11,3.0.0)` | Use `https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask#2.5.11` in UPM | Content, Map, Pooling, UI |
| DOTween | Import DOTween `1.3.045`, generate `DOTween.Modules` and enable `DOTWEEN` | UI and UI extensions |
| UniTask.DOTween | Enable `UNITASK_DOTWEEN_SUPPORT` on each target and verify the integration assembly | UI and UI extensions |

The CoCoFlow Utility panel can inspect these packages/assemblies and reconcile
the manual support defines for the active build target. Missing assemblies may
prevent the panel itself from compiling. Resolve missing dependencies first.

## Runtime module matrix

All modules are included in a full installation. The last column lists the integrations each
module needs, including those used through its dependencies.

| Runtime assembly | External assembly references | Required integrations |
|---|---|---|
| `CoCoFlow.Runtime.Locomotion.Contracts` | none | none |
| `CoCoFlow.Runtime.Modules.Locomotion` | none | none |
| `CoCoFlow.Runtime.Camera.Contracts` | none | none |
| `CoCoFlow.Runtime.Camera` | `Unity.Cinemachine`, `Unity.InputSystem` | none |
| `CoCoFlow.Runtime.Modules.Input` | `Unity.InputSystem` | none |
| `CoCoFlow.Runtime.Modules.Persistence` | none | none |
| `CoCoFlow.Runtime.Modules.Localization` | `Unity.Localization` | none |
| `CoCoFlow.Runtime.Content` | `UniTask` | UniTask support |
| `CoCoFlow.Runtime.Content.Addressables` | `Unity.Addressables`, `Unity.ResourceManager`, `UniTask` | Addressables + UniTask support |
| `CoCoFlow.Runtime.Modules.Map` | `UniTask` | UniTask support |
| `CoCoFlow.Runtime.Modules.Map.Pooling` | `UniTask` | UniTask support |
| `CoCoFlow.Runtime.Pooling` | `UniTask` | UniTask support |
| `CoCoFlow.Runtime.Modules.UI` | `DOTween.Modules`, `UniTask`, `UniTask.DOTween`, `Unity.TextMeshPro`, `Unity.InputSystem` | UniTask + DOTween + UniTask.DOTween support |
| `CoCoFlow.Runtime.Modules.Input.UI` | `Unity.InputSystem` | UniTask + DOTween + UniTask.DOTween support |
| `CoCoFlow.Runtime.Modules.Localization.UI` | `Unity.Localization`, `Unity.ResourceManager`, `Unity.TextMeshPro` | UniTask + DOTween + UniTask.DOTween support |

Editor and test assemblies are intentionally omitted from this consumer matrix.
Their exact references remain enforced by asmdef import and package boundary
tests. Test discovery additionally requires `com.yunxee.cocoflow` in the host's
`testables` list and `UNITY_INCLUDE_TESTS`.
