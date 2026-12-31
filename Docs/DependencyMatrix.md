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
| `CoCoFlow.Core` | None | No |
| `CoCoFlow.Runtime` | Core and the integrations below | Yes |
| `CoCoFlow.Editor` | Core, Runtime | Editor only |

Reference `CoCoFlow.Core` for pure gameplay. Add `CoCoFlow.Runtime` for
components and scene assets. A script that consumes both must reference
both assemblies, even when their types share a namespace. Keep editor
tools in editor-only assemblies and reference `CoCoFlow.Editor` there.

Update asmdefs that refer to removed assemblies, including GUID references.
The three surviving definitions retain the GUIDs of the former Runtime.Core,
Runtime.StateGraph and Editor.StateGraph definitions respectively.
Recompile consumers and check saved type names and graph layouts before
saving any migrated assets. This change provides no forwarding aliases.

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

## Runtime integrations

`CoCoFlow.Runtime` references `CoCoFlow.Core`, `Unity.Cinemachine`,
`Unity.InputSystem`, `Unity.Addressables`, `Unity.ResourceManager`,
`Unity.Localization`, `Unity.TextMeshPro`, `UniTask`, `DOTween.Modules` and
`UniTask.DOTween`. DOTween and Newtonsoft.Json also contribute precompiled
DLLs. All modules compile together. Addressables handles stay in Content's
backend, and Pooling participates in Map through its explicit participant.

Editor and test assemblies are intentionally omitted from this consumer matrix.
Their exact references remain enforced by asmdef import and package boundary
tests. Test discovery additionally requires `com.yunxee.cocoflow` in the host's
`testables` list and `UNITY_INCLUDE_TESTS`.
