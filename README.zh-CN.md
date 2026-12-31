![CoCoFlow](.github/assets/cocoflow-banner.svg)

> **版本**：0.4.13 · **Unity**：6000+
>
> [English](README.md)

CoCoFlow 是面向 Unity 6 的状态流框架，核心包括类型化输入、分层
StateGraph、事务式 Context 提交、Temporal 恢复和显式 Runtime ownership。

## 0.4.13 更新

CoCoFlow 的生产程序集已归并为 `CoCoFlow.Core`、`CoCoFlow.Runtime` 和
`CoCoFlow.Editor`。请更新程序集引用和命名空间后重新编译。角色仍可回溯，
恢复历史帧时不会重新加载地图区块，也不会取回已归还的池对象。部分 0.4.12 存档
可能无法载入。重新保存资产前，请查看[迁移说明](CHANGELOG.md#0413---2026-12-31)。

## “成熟”的定义

本次发布中的 **成熟** 表示：公共 Runtime API 稳定、模块已在实际项目中完成过其职责，
并且已知边界能够被准确说明；各版本更新记录中明确列出的变更优先于兼容预期。
它**不表示**架构最新、效能最高、Editor 工具完整、
零缺陷或通过商店级认证。

| 模块 | 状态 | 准确说明 |
|---|---|---|
| Core Engine | **成熟** | 纯玩法引用 CoCoFlow.Core，场景组件由 Unity 加载。 |
| Camera | **成熟** | 起源于 0.3.9，当前 Rig、priority、mode API 可稳定使用。 |
| Persistence | **成熟** | 起源于 0.3.9，现已支持 schema v2、Container 与 StateGraph ContextFrame 持久化。 |
| UI | **成熟** | 起源于 0.3.9，Panel、Widget、Input、Content ownership API 可用且稳定，但不是高效能 UI 框架。 |
| Map | **不成熟** | 当前实现可用，但公共 API、配置和序列化结构暂不保证兼容。 |
| Pooling | **不成熟** | 当前实现可用，但公共 API、配置和序列化结构暂不保证兼容。 |
| 其他模块 | **暂不评级** | 本次不作成熟或不成熟判断。 |

Core Engine 的成熟声明不包含 StateGraph Editor，也不包含
`Runtime/Core/*.cs` 下旧 EventBus、Services 和 Context 设施。

## Core Flow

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
                    原子提交
                        ├─ committed ContextFrame
                        ├─ Committed events + Trace
                        └─ Temporal / persistence projection
```

每个 Actor 独占自己的 Runtime 状态。StateLogic 读取不可变的 Tick 输入，更新激活
Memory，写入已声明的 Operation，并暂存待发送事件。Host 在启动前校验绑定。
普通脚本独立调用 `CoCoEventBus.Publish` 时即时发布。Logic 和执行器调用时，
Host 在整个 Actor 事务提交后按序发布，取消时保留上次提交的状态。
参见 [0.4.12 绑定方式](Docs/StateGraphRuntime.md#standard-binding-startup)
和[定向回信](Docs/StateGraphRuntime.md#directed-replies)。

Temporal Restore 是同会话、精确 Layout 的恢复。持久化存档使用独立的 Persistence
Schema；两者不是同一种 Wire Format。

## 安装

在 Unity Package Manager 中使用 Git URL：

```text
https://github.com/YunXEE/CoCoFlow.git#v0.4.13
```

或在 `Packages/manifest.json` 中加入：

```json
{
  "dependencies": {
    "com.yunxee.cocoflow": "https://github.com/YunXEE/CoCoFlow.git#v0.4.13"
  }
}
```

导入 CoCoFlow 0.4.13 前，先安装 UniTask、DOTween 及其 Modules，启用 `DOTWEEN` 和 `UNITASK_DOTWEEN_SUPPORT`。
即使只使用 Direct，UPM 也会安装 uGUI 和 Addressables。编译后可用 **CoCoFlow > Utility Panel** 检查依赖。版本要求见
[依赖矩阵](Docs/DependencyMatrix.md)。

## 文档

- [文档入口](Documentation~/index.md)
- [StateGraph Asset 与 Compiler](Docs/StateGraphCompiler.md)
- [StateGraph Runtime 与 Host](Docs/StateGraphRuntime.md)
- [State Flow / Event 边界](Docs/ContextNetworkBoundary.md)
- [Temporal Rewind](Docs/TemporalRewind.md)
- [Input](Docs/Module-Input.md)
- [Camera](Docs/Module-Camera.md)
- [Persistence](Docs/Module-Persistence.md)
- [UI](Docs/Module-UI.md)
- [Map](Docs/Module-Map.md)
- [Pooling](Docs/ObjectPooling.md)
- [Changelog](CHANGELOG.md)

## 发布策略

真实 Unity CI 门禁启用后，补丁级（Z）发布依靠完整自动包验证与一个版本收口提交；
次版本级（Y）保留完整版本验收。两者均保留代码任务本人验收。
执行与证据边界见 [CI 与发布门禁](.github/ci/README.md)。

CoCoFlow 0.4.x 采用小步迭代。成熟的 Runtime surface 按稳定 API 对待，破坏性变更会在
对应版本中明确列出。Map 与 Pooling 可能在 0.4.x 调整 API、配置和序列化结构。
未评级模块应依据实际实现和模块文档判断，
不能从本表推导成熟度。

## License

MIT
