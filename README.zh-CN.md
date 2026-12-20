![CoCoFlow](.github/assets/cocoflow-banner.svg)

> **版本**：0.4.11 · **Unity**：6000+
>
> [English](README.md)

CoCoFlow 是面向 Unity 6 的状态流框架，核心包括类型化输入、分层
StateGraph、事务式 Context 提交、Temporal 恢复和显式 Runtime ownership。

## 0.4.10 更新

- 统一 StateGraph 声明式玩法接入，将必备 Runtime 程序集收为 Core、
  StateGraph 和 StateGraphHost。
- 升级时调整包外程序集引用、命名空间和已改名的 API 类型。冻结 Config
  指纹变化可能影响旧档恢复，详见 [Changelog](CHANGELOG.md#0410---2026-11-23)。

## 0.4.9 更新

- Player Intent 按采集顺序保留短按的按下与松开。每个 StateGraph Tick
  也可读取当前按住的动作和轴值。
- 使用旧八槽 API 的输入生产方改用只读数组视图构造 `InputIntentContract`。
  见 [Input 模块](Docs/Module-Input.md)。

## 0.4.8 更新

- 在现有 GameCI 中接入完整 Windows Mono 与 IL2CPP Player 测试，
  按 PR 目标分支选择必需测试组合。
- 保留 IL2CPP 裁剪下模块注册、State 绑定、Context 和持久化所需的反射元数据，
  覆盖运行时创建的图。
- 统一 Mono 与 IL2CPP 的 State 工厂约束检查。

## 0.4.7 更新

- 修复 Host 成功或失败启动后的临时 Config 图副本清理。
- 增加 Windows 真实 Unity 完整包 CI、依赖检查和发布版本一致性检查。

## 0.4.6 功能概览

- 每个 Layer 可绑定一个 `AnyStateLogic`，在普通活跃枝之后执行，
  请求的转移满足条件时优先。保留完整 Config/Memory/Intent/Operation 和事件
  能力，沿用事务与恢复规则。AnyState Memory 跨换叶保留；重入当前叶只重置
  该叶的 Activation、Memory 和时钟，祖先与 AnyState 保持，作者可每 Tick 请求。
  见 [Runtime 契约](Docs/StateGraphRuntime.md#anystate-one-persistent-logic-per-layer)
  和 [Editor 接线](Docs/StateGraphEditor.md#configuring-anystate)。
- Composite 卡的“整理子级”下提供“收起子机”。跨边界转移共享连线，每个真实
  转移对应一个三角，通过菜单选择原转移。折叠仅存于 Editor Session，保留图数据
  和 Runtime 输入。收起后保留紫色高亮；三角放大、AnyState 常驻玫红边框，
  谱系线透明度降低。见 [子机折叠](Docs/StateGraphEditor.md#collapsing-a-sub-state-machine)。
- PersistenceContext ID 改为在 Prefab 资产上显式维护，变体使用独立覆盖。
  Lock ID、只读 Scan 和 Regenerate ID 支持此流程；生命周期回调不再自动生成
  或去重 ID。既有 ID 保留；重新生成会改变存档身份，多个独立存档实体须使用
  不同身份。见 [身份边界](Docs/Module-Persistence.md#stable-entity-identity)。

没有 AnyState 的旧图无需迁移或补边。Windows x64 测试 Player 已在
Unity 6000.3.27f2 上通过 Mono / Disabled 和 IL2CPP / Medium / OptimizeSpeed
的完整 Player 适用测试套件。High 裁剪、其他平台、不含测试程序集的真实游戏
smoke 构建、完整 Umbra 动画和脚 IK 仍未验证。修复与兼容边界见 [Changelog](CHANGELOG.md)。

## “成熟”的定义

本次发布中的 **成熟** 表示：公共 Runtime API 稳定、模块已在实际项目中完成过其职责，
并且已知边界能够被准确说明；各版本更新记录中明确列出的变更优先于兼容预期。
它**不表示**架构最新、效能最高、Editor 工具完整、
零缺陷或通过商店级认证。

| 模块 | 状态 | 准确说明 |
|---|---|---|
| Core Engine | **成熟** | Core、StateGraph.Contracts 和 StateGraph；0.4 原生核心。 |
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
Logic 和执行器的事件只在整个 Actor 事务成功提交后发布。普通脚本在主线程独立
调用时即时发布。活跃监听状态在下一次可接收的 Update 前逐条处理来件。

0.4.12 使用 `IOperation<Continuous>` 或 `IOperation<Discrete>` 声明输出接口。
Logic 在对应属性上写 `[Operation]`。输入接口继承 `IIntentContract`。
来源与执行器分别用 `partial` 组件实现这些接口，在 Host 列表指定顺序。
参见[输入与输出示例](Docs/StateGraphRuntime.md#standard-binding-startup)
和[定向回信示例](Docs/StateGraphRuntime.md#directed-replies)。

Temporal Restore 是同会话、精确 Layout 的恢复。持久化存档使用独立的 Persistence
Schema；两者不是同一种 Wire Format。

## 安装

在 Unity Package Manager 中使用 Git URL：

```text
https://github.com/YunXEE/CoCoFlow.git#v0.4.11
```

或在 `Packages/manifest.json` 中加入：

```json
{
  "dependencies": {
    "com.yunxee.cocoflow": "https://github.com/YunXEE/CoCoFlow.git#v0.4.11"
  }
}
```

通过 **CoCoFlow > Utility Panel**（CoCoFlow Utility 窗口）检查可选集成依赖和项目设置。
部分集成程序集只有在外部包和对应 support define 存在时才会编译，详见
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
