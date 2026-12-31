# CoCoFlow State Flow / Event Boundary

> Runtime contract baseline: `0.4.0` · Operation and event contracts: `0.4.12`
>
> This document covers data flow and cross-object communication in `CoCoFlow.Core`
> and the `StateGraphHost` component in `CoCoFlow.Runtime`.

## 目标

CoCoFlow 0.4 将一个 Actor 的 gameplay 处理收束成单向 State Flow：外部输入先变成
冻结 Intent，StateGraph 只负责解释和生成执行指南，Operator 执行世界副作用，最后
在 Commit Barrier 产生完整 Actor 状态。跨 Object 通信不能绕过这条 Flow 直接修改
StateGraph 或 ContextFrame。

本文中的 `ContextFrame` 是 Tick 结束后的完整 Actor 已提交逻辑状态。它不是
“StateGraph 前冻结事实面”，也不是世界级 Snapshot 或 Unity Object Graph。

## 1. 权威 State Flow

```text
Actor A
StateGraph -> OperationFrame -> Operators
  -> Outcomes + staged events
  -> Commit ContextFrame A
  -> assign EventSequence and publish committed events

Cross Object
CoCoEventBus.Publish -> Actor B pending events

Actor B next accepted CoCoTick
Input / AI -> IntentFrame B
  + sealed events
  + Previous ContextFrame B
  -> StateGraph
  -> OperationFrame entries
  -> Operators
  -> Outcomes + staged events
  -> Commit ContextFrame B
```

## 2. Frame 职责与所有权

Config、Intent、Memory、Context、Operation、事件和执行器状态遵循[同一套字段规则](StateGraphCompiler.md#standard-config-collections)。
各读者独立持有集合副本。位置在采样时复制为坐标，场景对象留在组件内。

### IntentFrame

Logic 通过 `[Intent]` 读取冻结的输入，事件单独交付。对 `IIntentContract` 接口，
按 Host 列表从上到下逐字段取首个非 null 值。零、false、空串和空列表均有效，列表整份替换。

- 每个 Source 每 Tick 最多采样一次，Frame 只冻结一次；
- 每个 GraphRuntimeInstance 通过 setup-only Factory 创建并独占 Reducer 实例，Actor
  之间不共享 Reducer 可变状态；
- Freeze 前对各 Reducer 的值状态建立 Checkpoint；任一 Reducer 失败或生命周期中断时，
  所有 Reducer 与部分 IntentFrame 一起回滚；
- 同 Tick 的所有 Layer 读取相同 Frame Identity 和值；
- 无候选时仍产生合法空 IntentFrame；
- 不保存 raw EventPacket、Envelope、Source 对象或 Unity 输入 API；
- 不进入 ContextFrame、Temporal History 或 Persistence；
- Pause/Suspend 不产生 Tick，因此不采样、不仲裁，也不生成新 IntentFrame。
- 开始下一轮 Collection、Cancel、Timeline Reset 与 Dispose 都立即使旧 IntentFrame
  失效；Source 或 Reducer 抛异常时先回滚 Collection 再继续抛出；
- 用户 Source/Reducer Callback 不能重入 Begin、Sample、Freeze 或
  Cancel。Callback 中请求 Dispose 会延后到 Callback 退出并最终优先执行。

每台 Host 的[输入游标](Module-Input.md#inputintentcontract-broadcast)只在本拍成功提交后推进。

### OperationFrame

State 通过已声明的 Operation 属性写入本步输出。框架按操作接口的身份登记布局，Operator 通过已登记的要件读取本步数据。

- 每个操作接口直接继承 `IOperation<Continuous>` 或 `IOperation<Discrete>`。
- 同一合同的多个消费者共用一个注册项。不同接口各有独立身份，即使字段相同。
- 图和执行者的操作要件必须匹配。编译清单记录总字节数，以及各字段的索引、名字、类型、偏移和尺寸。
- 离散条目记录启用状态、激活身份和序号。本步没有写入时，连续字段为默认值，离散条目未启用。

两种模式都逐字段取首个非 null 值。后面的图层优先，同层按 AnyState、叶到根的顺序取值。
同一状态的末次赋值生效，写 null 会让位。连续模式每拍可读，离散模式全空时不产生新命令。

OperationFrame 使用独立的两阶段协议：

```text
TryBegin -> Write -> TryFinalize -> FinalizedFrame -> Commit / Cancel
```

`TryFinalize` 只冻结候选数据，不更新 LastTick，也不消耗 OperationSequence。Runtime 把
Finalized OperationFrame 与候选 ActiveLeaf、Memory 和 Clock 一起放入单次使用的 staged
Tick；该 Tick 接受或取消前不能开始下一 Step。Host 只通过与 Context、Claim、
Clock 和 Sequence 共享的复合提交屏障接受它。取消会保持旧 Path、Memory、Clock、
Context Revision 与序列权威不变。

Contracts 定义 Descriptor、Registry、固定 Layout 输入和显式测试构造入口。Compiler 从
Graph 声明自动汇总、验证并编译 Provides Manifest 与不可变 Graph Lookup。Catalog
和 Registry 使用同一 Shape Validator；运行 binding 必须逐字段精确比较，不能只相信
Shape fingerprint。Host 按显式序列化顺序执行 Operator。Compiler 的具体
Schema 与诊断见
[StateGraph Asset and Compiler](StateGraphCompiler.md)。

### ContextFrame

`ContextFrame` 是一个 GraphRuntimeInstance 在 Commit Barrier 上的完整已提交逻辑
状态的 generation-scoped 只读 Handle。Arena 内部 Storage Cell 可以复用，但 Handle
捕获的 Generation 不可复用：

- 包含 GraphInstanceId、TimelineEpoch、Tick、Revision 和 Layout 兼容身份；
- 使用固定 StateBlock/Slot Layout，而不是公开 Root Context 或 Operation；
- StateBlock Owner 固定为 Graph、Operator 或 Actor；Graph state、Graph auxiliary、
  canonical Claim、Operator Outcome、Actor Binding 与 Derived rebuilder 必须把每个 Slot
  精确分类并覆盖一次，但可以有多个 Reader；
- 包含继续运行所需的 active state、transition progress、Activation、Actor 连续值和
  参与恢复的可控 Operator 进度，或包含能够唯一重建它们的值；
- 不包含事件队列、IntentFrame、回信地址、来源组件、执行中局部变量、待发事件
  或 Unity Object 引用图；
- 不同 GraphRuntimeInstance 不共享可变 StateBlock；
- 首 Tick 使用 Layout 中的真实 Default 建立 `ContextFrameReadView`，不构造伪
  Tick 0 或 Revision 0 Frame；首次成功 Commit 产生 Revision 1；
- Retain 一个存活 Frame 会阻止对应 Cell 被复用；Release 后 Cell 可以服务新的
  Generation，但所有旧 Handle 永久失效，不会因 Cell 复用重新变为可读；
- 包括无操作 Tick 在内，每次成功 Commit 都递增 Revision；
- Restore 只接受已提交 ContextFrame 或合法投影，在新 TimelineEpoch 形成新 Revision，
  并记录 Source GraphInstanceId、TimelineEpoch、Tick 与 Revision。

ContextFrame 是唯一可以携带、Retain 与 Restore 的 Actor 提交记录。Graph
Path/Memory/Activation、InstanceClock 与 Claim 的 live cache 只能是它的镜像，或由它唯一
重建，不能形成第二份权威。ContextFrame 只承诺单 Actor 逻辑恢复；它不恢复世界、其他
Actor，或撤销已经交付给其他 Actor 的 Event 后果。

Layout 的实际 Default 由可信 Project Provider 提供；semantic fingerprint 是 Provider
对该值与 Manifest 语义一致性的声明 token，不是框架从 `defaultValue` 重算的 canonical
hash。Runtime 初始化后、公开前会捕获一次初始 Graph State 并与这些 Default 比较，
但不产生 Revision。

## 3. Operation、Outcome 与 Commit Barrier

Operator 是允许接触 Unity 对象和项目服务的执行边界。StateGraph 不调用具体 Unity
API，而是交付 OperationFrame；Operator 读取对应 Operation，执行后产生 Outcome 与
待发事件。

Commit 顺序固定：

```text
Preview -> Context Prepare -> Intent Collect/Freeze -> Graph Stage + Trace
  -> Graph-owned State/Value Capture -> Claim Arbitration/Claim Capture
  -> Operators/Outcomes/Staged events -> Actor-owned Capture -> Derived Finalize
  -> Composite Preflight -> Temporal Projection Capture
  -> no-fail Commit + Temporal Publish -> publish committed events
```

ContextFrame Commit 是当前 Tick 唯一已提交的 gameplay 逻辑权威边界：

- Commit 成功产生一个完整的新 ContextFrame；
- 所有可预检的验证与容量预留都发生在 Operator 执行前；Context 无空 Cell 是可
  重试结果，不推进 Tick 或封存来件；Prepared Token 只提供 Writer 与 `TryFinalize`；
- 任何真实 Operator Callback 前一次性计算 Claim。Discrete Claim 绑定
  `Enabled + ActivationId`；一个 Operator 的多个 Claim all-or-none，按 Priority、Host
  列表顺序、OperatorId 稳定仲裁；每个 Claim 指向一个 Graph-owned Claim State Slot，
  同 ClaimId 的竞争者必须指向同一 Slot；正常败者得到 `ClaimDenied` 而不 Fault，
  canonical Slot 仍由仲裁器写一次；
- Outcome Writer 绑定 OperatorId、Transaction Token 与该 Operator 的 Slot 白名单，
  Callback 退出后立即失效。它只能写 Manifest 内非 Derived、Operator-owned 且唯一
  owner 的 Slot；后序 Operator 仍只读上一个 committed Context；
- Writer 拒绝 Derived Slot。Finalize 在每个成功 Tick（包括 no-op Tick）从权威输入按
  确定拓扑重建所有 Derived；只有 Finalized Token 可以 Commit；
- Graph-owned 捕获在 Claim 与任何真实 Operator Callback 前完成；Actor Binding 在
  Operators 后捕获 Actor-owned Slot。两者与后序 Operator 都只能读取 Previous Context，
  不能读取本 Tick candidate；
- Derived Rebuilder 返回失败或抛异常时先放弃 Candidate，旧 ContextFrame 继续权威；
  Host 在完成取消后将抛出路径收敛为结构化 Fault Diagnostic；
- 启用 Temporal 时，从 finalized candidate 编码 projection staging 仍属于可失败段。
  Codec 失败会取消整个 Tick；权威屏障后发布已准备 Ring entry 不再失败；
- StateGraph 不能在当前 Tick 读取执行中的 Outcome；
- 候选事件在提交前不可见；
- Commit 失败、Cancel、Preview 或 Restore 时，旧 ContextFrame 继续权威；
- 失败路径同时取消 staged Tick，不发布 Event、不消耗最终 EventSequence 或
  OperationSequence，也不产生跨 Actor 副作用；
- no-fail barrier 内禁止 Callback、分配、容量申请与可失败 Mutation；它一次性交换
  Context 权威，提交 OperationSequence、Graph Path/Memory/Activation、InstanceClock、Claim、
  连续 EventSequence range 与 Intent Tick；
- 真实 Operator Callback 之后失败时，旧 Context 保持权威，Host Fault 并标记
  `RequiresWorldCorrection`；不伪造 Unity 世界回滚。

Logic 和 Operator 共用每拍的 `eventOutboxCapacity`。超量或序号溢出会取消本拍。
同一 GraphInstance/Epoch 的所有事件类型按调用顺序共用连续 EventSequence。
监听者异常互相隔离。发布设施异常时记录 Fault 并继续发布剩余事件，不回收序号或自动重发。

Trace 先按 compiled order 记录 State 已请求且源和执行窗口均匹配的 Transition
Candidate，再为 Winner 单独记录一条。Frame Reference 只保存 identity、精确 Layout
metadata、Revision 与 `HasCommittedFrame`，不 Retain Context Handle；首 Tick Previous
引用精确 Layout Default 且 `HasCommittedFrame=false`，不伪造 Revision 0。失败事务以
Cancelled 结束，不得出现 Commit、Sequence 或 Published。

Runtime Debugger 的 Snapshot 与 Trace 不是同一数据面。Snapshot 是最近一次已提交
权威边界的内部不可变点状副本，用于读取 Host/Lifecycle/Fault、Context Revision、
Tick/Clock/Epoch、各 Layer Active Path 与已提交 Transition；它不暴露 candidate、payload、
事件队列、回信地址、Context Handle 或反射私有字段。Trace 是可选的 identity-only 事件历史，
capacity 默认为 0，Running 时不可改变。失败或取消的 Tick 不能成为 committed Snapshot，
也不能伪造 Trace Commit、Sequence 或 Published 记录。

## 4. 事件发布与回信

普通脚本在主线程独立调用 `CoCoEventBus.Publish(value)` 时即时发布。
Logic、Operator 及其同步辅助方法调用时暂存，提交成功后在主线程按序发布，取消不发。
调用返回或抛错时恢复外层范围，异步延续不继承写权。

Host 自动附上回信地址。普通脚本可把 `Subscribe<T>` 返回的地址传给 `replyTo`。
在回调中读取 `CoCoEventBus.Sender`，有地址时才用 `to` [定向回复](StateGraphRuntime.md#directed-replies)。
退订、销毁、Host 重启或时间线切换后，发往旧地址的消息会被丢弃。

`TryEnqueueLocal(in packet)` 只接收运行中的 Host 所监听的事件类型。
事件包的来源必须是当前实例，定向包的目标也必须匹配。

```text
EventPacket<TEvent> = GraphEventEnvelope + immutable typed payload
```

Envelope 至少表达：

- EventTypeId
- EventDomainId
- SourceGraphInstanceId
- TargetGraphInstanceId 仅在 Targeted 模式下有效
- SourceTimelineEpoch
- SourceTick
- SourceEventSequence
- DeliveryMode：Targeted 或 DeclaredBroadcast
- Reliability
- 可选 StableEntityId、ActivationId 和 CorrelationId

## 5. 有序收件与容量

Host 根据 Logic 的 `ICoCoEventListener<T>` 自动收件。总线先让各 Host 记录顺序，
再调用普通订阅者，确保嵌套发布时不同类型的事件仍按发布顺序到达。
Host 在准备好本拍 Context 后封存来件。同一拍重试使用原先封存的数据。

```text
Incoming buffer
  -- seal at Step start --> current Tick sealed batch

messages arriving after seal
  -> Incoming buffer for the next accepted Tick
```

每个活跃监听状态在 Enter 和属性注入后、Update 前逐条接收，Exit 不重发。
暂停、预览、停止时清空队列并关闭收件。回溯和读档不重放事件。

- 每种载荷最多保留 `eventLaneCapacity` 条。普通事件和不可靠包超量时丢弃新来件。
- 可靠包溢出时，Host 在安全边界记录 Fault，拒绝新输入和普通 Resume。

## 6. Projection Flags 与 Restore Policy

ContextFrame 是完整内存状态。Descriptor 使用两组正交元数据，而不是三套平行事实面：

- Projection Flags 独立包含 `Temporal` 与 `Durable`；前者进入 Actor 时间历史，后者进入
  StateGraphHost 的持久化 payload；同一 Slot 可以同时拥有两项；
- Restore Policy 独立选择 `Stored`、`ResetToDefault` 或 `Derived`；
- `Derived` 必须声明依赖，在每次 Commit Finalize 和 Restore Finalize 中由已恢复 Slot
  确定重建，不允许 Writer 直接写入，也不单独保存为权威值；
- 某 Projection 包含 Derived Slot 时，也必须包含其全部传递 Stored/Derived 依赖；
  ResetToDefault 依赖可以确定恢复，因此豁免。Layout Freeze 主验证这项闭包，Codec
  创建时再次防御性验证；
- Derived 缺少依赖或出现不兼容 Layout/Codec 时，Restore 必须确定失败并诊断。

Temporal Ring 不保存或 Retain 完整 ContextFrame。每个 Host 独占一个预分配、
固定条目容量的 Ring：

- 只编码 `Temporal + Stored` Slot 的 exact-layout payload；
- `Temporal + ResetToDefault` 不存值，Restore 时取 Layout default；
- `Temporal + Derived` 不存结果，Restore 时从闭包完整依赖重建；
- 未标记 Temporal 的 Stored Slot 也取 Layout default，不与 Rewind 前 current 值混合；
- Entry 另存不可变 GraphInstance、TickFrame、Revision 和 Origin 元数据；
- Capacity 包含 current，首次成功 Commit 后 Count 为 1；0 关闭 History，启用时至少为
  2，容量 1 在启动时拒绝；满后覆盖 oldest，Running 期间不扩容或热换。

Capacity 0 不要求 Restore Binding：错误类型、已销毁或 Host 边界外的 assignment
会被忽略；合法且位于本 Host 内的 Binding 可仅为非 Temporal 脏失败后的通用
World Correction 保留。

捕获源是已 Finalize Context candidate，但捕获在 authority swap 之前完成。
Codec/capture 失败会令整个 Tick 失败，旧 Context/Graph/Clock/Claim/History 不变，
不发事件也不消耗最终序号。权威成功交换后，Ring publish/overwrite 必须 no-fail。
普通 ContextFrame `Retain`/`Release` 契约继续有效，只是 Temporal Ring 不使用它。

Preview 只移动非权威游标并调用 Host 的唯一同步
`IHostRestoreBinding`。它不使用负 Delta，不运行 State Enter/Exit、
Transition、Operator、Actor capture、Event 或 Trace。Cancel 仅在本次
会话至少成功完成一次 Preview 投射后通过同一 Binding 重新投射 current authority；
Begin 后直接 Cancel 不调用 Binding。两条路径都不交换逻辑权威或切换 Epoch。

Confirm 先在屏障外完整验证与准备 Context、Graph Path/Memory、Clock 和 Claim，
再只调用一次 Binding。Unity 投射成功后，no-fail barrier 原子交换逻辑权威，
丢弃所选点之后的 future，并把新 Epoch restore commit 记为新 branch head。Restore 保持
Source TimelineId 与 ClockDomainId，ExecutionSequence 严格推进，TimelineEpoch 严格大于
Source 与 Current Epoch。下一次被接受的正 Delta Tick 才恢复正常计算。

没有早先 Preview 投射且 callback 尚未开始时，Binding preflight 失败只拒绝请求，
Host 保持健康。一旦 callback 已开始，或会话仍有成功 Preview 投射，Binding 拒绝、
抛异常、被销毁或可能局部修改 Unity 时，旧逻辑权威继续有效，Host Fault 且
`RequiresWorldCorrection=true`。Correction 从最后逻辑权威经同一 Binding 重新投射
Unity，只在成功后清除对应的可恢复 Fault。Temporal payload 只是
same-session、exact-layout 内部表示，不是稳定 Wire Identity 或跨会话存档格式。
Persistence 使用独立 Durable codec 和 schema v2 Save Document，负责 StableEntityId、
Migration、Container 与文件存储。

## 7. Tick、Unity 与外部 Driver

- 一个 Unity Update 或 FixedUpdate 最多触发一个 CoCoTick；是否触发以及 Delta 由
  Host 内部 Clock/Driver 决定；Manual 每次调用都是独立 Tick，不使用 accumulator 或
  catch-up；
- `TickFrame` 只接受有限正 Delta；
- Actor TimeScale 同样必须有限且大于零；Pause/Suspend 等价于零 Tick，不创建 Delta
  为零的 Frame；
- 倒放不使用负 Delta；Preview 只投射历史，Confirm 在新 Epoch 执行一次正式 Restore；
- 健康 Suspended Host 的内部 Debug Step 接受一个显式有限正 Delta，并在 Update、
  FixedUpdate 或 Manual Driver 下执行恰好一个普通正向 Tick；它可以 Commit、写入已启用
  的 Trace/Temporal history 并发布 committed Event，成功后回到 Suspended，因此既不是
  Rewind，也不是 authority-neutral Preview；
- Unity Callback 或 Manual Driver 都只能作为 Host/Driver 输入；
- Animator/SMB Callback 不能立即调用 StateGraph 或修改当前 Frame；它只能进入表现
  路径，或经 Event/Intent 边界供后续 Tick 消化。

## 8. Host 启动与绑定

Host 在编译图并冻结绑定后，预检 Context 生产者、按序绑定的来源和执行器、
Claim、恢复配置及各项容量。预检失败时 Host 保持 `Created`。
预检成功后才创建 Clock 和 Runtime，执行 Start 并校验初始状态，最后注册事件接收端。

`StateGraphHost` 仍是框架唯一 public MonoBehaviour；Asset 是唯一必填项，其他
Driver、AutoStart、TimeScale、Temporal history 与诊断容量都是同一 Host 的设置。
这些 Host 引用只决定当前 Actor 使用哪些具体场景实例及其顺序；Project Provider 继续
拥有冻结 Catalog、State Factory、Intent binding、Operation/
Context 类型、Codec、Default 与 AOT-safe construction 的类型权威。Editor 可以提出建议，
但必须由用户确认后才保存；Running 配置只读。Host 不通过场景扫描发现这些引用。
Runtime、Clock、事件队列、Logic、Memory 与 Temporal Ring 都是内部普通
对象。0.4.11 已移除旧 Animation 模块。Playable 动画、播放进度和 Root Motion 由项目表现层
负责。旧场景和 Prefab 的处理见 [StateGraph Host 迁移步骤](StateGraphRuntime.md#migrating-a-0410-scene)。

## 9. 架构依赖门禁

StateLogic 保持纯 C#。玩法程序集可引用 Core 的事件接口、回信地址和
`CoCoEventBus.Publish`。Unity Object、Animator 和 Playable 留在表现层。
状态回调不能直接驱动其他 Host 的执行或提交。

Editor Analyze 与 Player build preflight 会从 Catalog 记录的全部作者类型 root
遍历完整已解析程序集依赖闭包。每个可达自定义程序集都必须有 asmdef 且
`noEngineReferences:true`。检查允许引用 `CoCoFlow.Core` 和 `Unity.Mathematics`，
拒绝 `CoCoFlow.Runtime`、`CoCoFlow.Editor`、以 `UnityEngine`、`UnityEditor` 或
`Unity.` 开头的其他程序集，以及无法验证的自定义预编译依赖。
Runtime 的 direct-reference guard 只是快速防线，不代替闭包验证；纯 Compiler 本身不
扫描程序集。

Host 沿用串行和并行调度。纯数值路径与字符串、集合的复制和编码成本分别测量。

## 10. 0.4 Core 边界

- 纯玩法引用 `CoCoFlow.Core`。场景组件 `CoCoFlow.StateGraph.StateGraphHost`
  位于 `CoCoFlow.Runtime` 程序集。编辑器工具位于 `CoCoFlow.Editor` 程序集。
- StateGraph Editor 是当前可用工具，但不属于 Runtime API 成熟保证。
- Persistence 通过 Durable Context projection 接入 Host；它独立负责 schema v2、
  StableEntityId、Container 和文件生命周期。
- Input、Locomotion、Content、Map、Pooling 等模块只能通过已声明的 Intent、
  Operation、Context、Event 或 restore-binding 边界接入，不能绕过 Commit authority。
- Core 成熟不表示跨 Actor 原子事务、全世界回滚、Jobs/Burst 调度、零分配覆盖所有
  Unity 回调、完整 Editor 工具或商店级认证。

## 11. 旧 Core 设施

`Runtime/Core/*.cs` 下保留的 Services、旧可变 Context 和相关设施不在本次
Core Engine 成熟声明内。它们仍可被 Camera 等现有模块作为兼容实现细节使用，但不能
据此推导为 0.4 StateFlow/StateGraph 契约的一部分。0.4 不提供旧 Runtime 到新
StateGraph 的自动迁移层。
