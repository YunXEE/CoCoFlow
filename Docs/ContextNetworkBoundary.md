# CoCoFlow State Flow / Event Boundary

> Runtime contract baseline: `0.4.0` · Operation and event contracts: `0.4.12`
>
> This is the authoritative Core Engine data-flow and cross-object communication
> boundary for Contracts, StateFlow, StateGraph, and StateGraphHost.

## 1. 每台 Host 的数据流

```text
Input / AI → IntentFrame ─┐
待收事件 → 封存的有序事件 ├→ Logic → OperationFrame → Operators
上次提交的 ContextFrame ─┘                           ↓
                            结果、候选事件 → 提交 ContextFrame
                                                    ↓
                                             按序发布事件
```

每台 Host 独占本次候选状态、输入游标、事件队列和历史。多个 Host 可以共用
同一张编译图。输入和收件各有自己的截止点，跨对象事件只能进入接收方尚未
封存的下一拍。普通脚本、Logic 与 Operator 共用下文的发布入口。

## 2. Frame 职责与所有权

### 字段与快照

Config、Intent 属性、Memory、Context、Operation 属性、事件和执行器状态使用
相同的数据规则。数值（含 `decimal`）、布尔、枚举、字符串、可空值、纯数据结构、
一维数组和 `List<T>` 均可作为数据。结构可包含列表，列表元素也可以是这种结构。
直接嵌套集合、循环引用、指针、业务 `class`、组件和场景对象不属于可保存字段。
需要发出伤害来源时，在采样时复制位置坐标。

可变集合按内容复制，读者各自持有副本。配置默认值和显式 null 单独表达。
保存时按实际长度记录文本和集合，保留顺序、重复项、空值以及空集合。
读档检查布局与字段身份，失败时保留当前权威状态。

### IntentFrame

在纯玩法程序集中声明继承 `IIntentContract` 的接口，在 Unity 程序集中用
`partial` 组件实现它并提供 `Sample()`。Logic 用 `[Intent]` 声明该接口。
组件放入 Host 的 Intent Sources，首行优先。按字段读取第一个非 null 值。
例如上方来源提供目标 `[9, 7]` 和移动量 `0`，下方来源提供目标 `[7]` 和名字
“青禾”，结果为 `[9, 7]`、`0`、青禾。列表整份替换，空串、空列表和 false
都算有效值。允许缺省的数值可用 `int?`、`float?` 等类型。

每个来源在一个采样周期内提供一次候选值，冻结后供同拍各层读取。模块自带的
`IIntentFrameSource<T>` 也按输入类型匹配。每台 Host 的输入状态独立，取消时
不提交消费游标。IntentFrame 不进入历史或存档。

### OperationFrame

输出接口直接继承 `IOperation<Continuous>` 或 `IOperation<Discrete>`。
Logic 在自己的 `[Operation]` 属性上写入接口字段。只有声明对应接口的状态有
写权。`partial` 执行器实现接口并提供 `Execute(float deltaTime)`。需要状态时
声明嵌套的 `struct State` 并提供 `Execute(float deltaTime, ref State state)`。
需要恢复时实现对应恢复接口、提供 `Restore(in State state)` 并在 Host 启用相应选项。

同一状态对同一字段取最后一次赋值。末次写 null 时，向排在后面的状态取值。
先比层级，图层列表中靠后的层优先。同层按 AnyState、叶、直接父节点直到根的
顺序逐字段取首个非 null 值。所有执行器按 Host 列表顺序读取同一合并结果。
连续模式每拍可读，未提供的可空字段为 null。离散模式全空时没有新命令。

Finalize 冻结候选值，成功提交才消耗新命令的序号。未决 Tick 禁止重入。
取消保留上一次已提交的路径、记忆、时钟、Context Revision 和序号。
[图编译契约](StateGraphCompiler.md)描述接口身份与布局校验。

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

Logic 和 Operator 的事件按实际调用顺序排队，所有事件类型共用当前 Host 的
发件容量及连续 EventSequence。超出容量或无法分配序号会使候选失败。
提交后若普通监听者抛异常，总线记录错误并继续派发。基础设施异常记录 Fault，
继续尝试其余已提交事件，已分配的序号不回收，已送达的事件不自动重发。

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

## 4. 同一发布方法的两种时机

普通脚本在主线程独立调用 `CoCoEventBus.Publish(value)` 时即时发布。
Logic 与 Operator 在回调中调用同一方法时，事件随当前 Host 的 Tick 暂存。
同步辅助方法继承调用范围。退出或异常时恢复外层范围，异步延续不继承写权。
提交成功后，Host 先结束候选写入，再在主线程发布。取消不发。

普通订阅通过 `CoCoEventBus.Subscribe<TResult>(listener)` 取得回信地址。
用 `CoCoEventBus.Publish(request, replyTo: address)` 发起请求。Host 发件默认
附上当前时间线的地址。`ICoCoEventListener<T>.OnEvent(in T value)` 中可读取
`CoCoEventBus.Sender`。存在发件地址时，用 `CoCoEventBus.Publish(result, to: sender)`
定向回复。回调结束后可继续使用先前复制的地址。退订、销毁、Host 重启或时间线
切换会使相应旧地址失效。定向投递失败时直接丢弃。只有省略目标才广播。

## 5. 有序收件与容量

普通脚本手动订阅并在结束时退订。Logic 直接实现监听接口，由 Host 根据图中的
接收类型自动收件。总线先让各 Host 记录本次到达，再执行普通订阅者。
因此普通回调中嵌套发布不同类型的事件也能按原始发布顺序交付。

Host 准备好本拍 Context 后封存来件。每个活跃监听状态在 Enter 和属性注入后、
该状态 Update 前逐条接收，Exit 不再重复。封存后的来件留给下一拍。
同一拍重试使用原先封存的数据。暂停、预览和停止期间不接收新事件，
成功切换时间线后不重放历史事件。

每种载荷最多保留 `eventLaneCapacity` 条，普通事件超量时丢弃新来件。
需要可靠性结果时，运行中的 Host 可用 `TryEnqueueLocal(in packet)` 投递
`EventPacket<T>`。包必须有效，来源必须是当前实例，定向包的目标也必须匹配。
不可靠事件溢出时返回丢弃结果，可靠事件溢出会在安全边界触发故障。
每拍可发总量由 `eventOutboxCapacity` 限制。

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

Host 启动先完成 Compile、Provider Configure/Freeze 与 Transaction Preflight；只有 Graph
producer、按序显式引用的 Intent Sources 与 Operators、必需的
Actor Context Binding、启用 Temporal History 时的 Restore Binding，以及
Operator/Outcome/Claim、Temporal 容量与事件容量全部合法，才创建 Clock、Runtime、
执行 Start 和初始 Graph/default validation，最后公开 Host 字段并注册事件接收端。
因此配置错误不会触发 Logic/Memory factory、Reset、Fingerprint、Graph capture、
Operator 或 Actor callback，Host 保持 `Created`。

`StateGraphHost` 仍是框架唯一 public MonoBehaviour；Asset 是唯一必填项，其他
Driver、AutoStart、TimeScale、Temporal history 与诊断容量都是同一 Host 的设置。
这些 Host 引用只决定当前 Actor 使用哪些具体场景实例及其顺序；Project Provider 继续
拥有冻结 Catalog、State Factory、Intent binding、Operation/
Context 类型、Codec、Default 与 AOT-safe construction 的类型权威。Editor 可以提出建议，
但必须由用户确认后才保存；Running 配置只读。Host 不通过场景扫描发现这些引用。
Runtime、Clock、事件队列、Logic、Memory 与 Temporal Ring 都是内部普通
对象。0.4.11 已移除旧 Animation 模块。Playable 动画、播放进度和 Root Motion 由项目表现层
负责。旧场景和 Prefab 的处理见 [StateGraph Host 迁移步骤](StateGraphRuntime.md#migrating-a-0410-scene)。

## 8. 架构依赖门禁

StateLogic 保持纯 C#。玩法程序集可引用 Core 的事件接口、回信地址和
`CoCoEventBus.Publish`。Unity Object、Animator 和 Playable 留在表现层。
状态回调不能直接驱动其他 Host 的执行或提交。

Editor Analyze 与 Player build preflight 会从 Catalog 记录的全部作者类型 root
遍历完整已解析程序集依赖闭包。每个可达自定义程序集都必须有 asmdef 且
`noEngineReferences:true`；命中 Unity、Editor、StateGraphHost、
Modules，或遇到无法证明安全的自定义 precompiled dependency 时失败关闭。
Runtime 的 direct-reference guard 只是快速防线，不代替闭包验证；纯 Compiler 本身不
扫描程序集。

纯数值路径可以复用预热后的存储。字符串与集合的复制和编码成本需单独测量。
本次沿用 Host 原有串行与并行调度。

## 9. 0.4 Core 边界

- Core、StateGraph 和 StateGraphHost 构成本次成熟的 Core Engine。
- StateGraph Editor 是当前可用工具，但不属于 Runtime API 成熟保证。
- Persistence 通过 Durable Context projection 接入 Host；它独立负责 schema v2、
  StableEntityId、Container 和文件生命周期。
- Input、Locomotion、Content、Map、Pooling 等模块只能通过已声明的 Intent、
  Operation、Context、Event 或 restore-binding 边界接入，不能绕过 Commit authority。
- Core 成熟不表示跨 Actor 原子事务、全世界回滚、Jobs/Burst 调度、零分配覆盖所有
  Unity 回调、完整 Editor 工具或商店级认证。
