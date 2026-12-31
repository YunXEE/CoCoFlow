<!-- CoCoFlow 0.4 冻结契约清单。方案与 PR 按所属模块引用对应节核对，非全量。 -->

## 当前发布证据入口

Z/Y 发布分级与新 CI 启用条件见 [CI 文档](ci/README.md) 和项目 AGENTS.md。
任务只核对实际触及的契约；Windows Editor 编译/EditMode/PlayMode 结果不扩展为
Player、IL2CPP、裁剪或其他平台通过。以下冻结契约保留原始含义和历史验收状态。

## 0.4.13 P011 · 完整安装

以下条目替代 Pre8、Pre9 中按可选依赖裁剪模块、按缺包组合验收和 Direct 项目无需 Addressables 的约定。

- [ ] 包声明 Addressables 2.9.1 与 uGUI 2.0.0。只用 Direct 的项目也安装两者。
- [ ] 导入前配齐 UniTask、DOTween、DOTween.Modules 和 UniTask.DOTween。保留 `DOTWEEN` 和 `UNITASK_DOTWEEN_SUPPORT`，模块不再按支持宏裁剪。
- [ ] 完整安装后运行 Direct、Addressables、UI、Map 和 Pooling 用例。原始资源句柄仅由 Content 后端持有，UI、Map 和 Pooling 继续通过 Content 使用资源。

## 0.4.12 P003 · Operation 与数据契约

以下条目替代历史章节中的图事件声明、适配器、批次读取、旧模式特性及非托管字段限制。
参见[编译用例](ci/stateflow-api/boundaries.md)和[数据流与事件时机](../Docs/ContextNetworkBoundary.md)。

- [ ] D0412-003-06 · Logic 用 `[Intent]`、`[Operation]` 声明接口，`partial` 场景组件实现接口，图不引用具体组件。
- [ ] D0412-003-07 · Host 显式保存顺序，来源首行优先，执行器按行执行。
- [ ] D0412-003-08 · 删除旧图别名、旧收发 API 和兼容样例，同步 API 清单，重编译并复核场景引用。
- [ ] D0412-003-09 · 同一契约可绑定多个来源或执行器，每个读者持有独立的集合副本。
- [ ] D0412-003-10 · 输入和输出各逐字段合并一次，首个非 null 值胜出，零、false、空串、空列表有效，列表整体替换。
      输出按图层从后到前、同层按 AnyState、叶到根排序，同一状态取末次赋值。
- [ ] D0412-003-11 · 采样时复制位置坐标，场景对象留在组件内。
- [ ] D0412-003-12 · 普通脚本即时发布，Logic、执行器及同步调用在提交后按序发布，取消不发。
      Host 在普通回调前记录顺序。活跃状态在 Enter 及注入后、Update 前收件，暂停、预览、停止时关闭收件。
- [ ] D0412-003-13 · 订阅返回地址，Host 自动附址。`Sender` 在嵌套或异常后恢复，过期地址不投递、不转广播。
- [ ] D0412-003-14 · 接口直接继承 `IOperation<Continuous>` 或 `IOperation<Discrete>`。连续每拍可读，离散全空时无命令。
      旧特性、缺模式、伪造标记和双模式均应编译失败。
- [ ] D0412-003-15 · 各环节遵循[统一字段规则](../Docs/StateGraphCompiler.md#standard-config-collections)，快照按内容隔离，回溯与读档不重放事件。
- [ ] D0412-003-16 · [动作和映射名](../Docs/Module-Input.md#inputintentcontract-broadcast)用 `string`，保留原文、重复记录、时间及游标。
      沿用 Host 串行和并行调度，分别测量纯数值与集合路径，暂缓 Burst。

## 0.4.6 AnyState 增量

- [ ] One optional `AnyStateLogic` per Layer; Update only, outside ordinary
      parent/child topology. Ordinary States and transition targets exclude AnyState.
- [ ] Ordinary path Update completes before AnyState.Update; eligible AnyState
      requests arbitrate first, with one winner per Layer and Tick.
- [ ] Any → current leaf uses real leaf self-reentry: reset that leaf's Activation,
      Memory and progress; preserve common ancestors and AnyState's own authority.
- [ ] AnyState rank is current leaf depth + 1; Exit cannot reverse it, higher
      Layers still override it, and transition winners do not filter Outbox entries.
- [ ] Memory survives ordinary transitions/Suspend and participates in failed-Tick
      rollback and Context/Temporal restore. New Graph instances initialize it again.
- [ ] Missing AnyState means no migration, ID/layout/hash/Context-slot/Activation
      changes. Compare old-graph fingerprints against the actual 0.4.5 baseline.

## Pre3~Pre6 StateFlow / Runtime / Commit / Temporal 核心契约

- [ ] The PR implements only the named Pre and does not pull later-Pre runtime or
      editor work forward.
- [ ] Core dependency direction remains one-way; Core does not reference
      presentation modules, Editor, or project code.
- [ ] New 0.4 public API, serialized schemas, Editor, and user documentation use
      Graph/Layer/State/Transition concepts rather than Machine/Node; retained
      0.3.9 Controller names remain transitional and are not migrated by this PR.
- [ ] There is no cross-Layer reference, transition, signal, call, message, or
      state-query entry point.
- [ ] StateLogic remains pure C# and does not expose Unity objects, Animator,
      Playable, EventBus, CoCoEventAgent, EventEnvelope, EventRouter, or EventInbox
      types.
- [ ] StateGraph reads the current frozen IntentFrame, callback-scoped typed
      Inbox payload batches (D043-11), and Previous
      ContextFrame; it cannot observe an Outcome produced during the same Tick.
- [ ] IntentFrame does not reuse Operations and does not enter
      Temporal or Durable storage.
- [ ] OperationFrame is a complete read-only execution guide; identical Operation
      identities deduplicate, shape-equal identities remain distinct, and
      Operation-to-Operation inheritance is rejected.
- [ ] Every compiled Operation provide contains the complete Operation shape, and
      Catalog/Registry binding compares every field rather than treating the
      Shape fingerprint as correctness proof.
- [ ] FrozenConfig snapshots are framework-owned canonical Schema values:
      fields are exact and complete, arrays are defensively copied, writers are
      sealed, and authors cannot supply arbitrary frozen objects or hashes.
- [ ] ContextFrame is the complete committed state of one Actor and contains no
      Inbox, IntentFrame, raw Envelope, unpublished Outbox, or Unity Object graph.
      It is the sole retainable/restorable Actor commit record; Graph, Clock, and
      Claim caches are mirrors or can be rebuilt uniquely from it.
- [ ] Every non-Derived Context Slot has exactly one Graph-state, Graph-value,
      canonical-Claim, Operator-Outcome, or Actor-binding producer; Derived Slots
      remain exclusively owned by their declared rebuilders.
- [ ] Project Context bindings supply the actual Layout defaults. Their semantic
      fingerprints are trusted Manifest-compatibility declaration tokens, not
      framework-computed canonical hashes of `defaultValue`.
- [ ] Missing or invalid graph-internal Intent requirements, Operation provides,
      and ContextFrame state requirements reject compilation with a structured
      diagnostic; actual project runtime binding coverage rejects Host startup.
- [ ] A Graph compile with any Error produces no partial/pruned compiled graph;
      Warnings remain non-blocking and location-capable.
- [ ] Compiled graph data is immutable and shared only as read-only topology;
      per-Host activation, lifecycle, Inbox, and Context state is never cached in
      the Asset result.
- [ ] The only required Actor component is `StateGraphHost` with one
      `StateGraphAsset`; Runtime, Clock, Inbox, Router, Logic, and
      Memory are not components, and Host performs no scene/child/legacy scan.
- [ ] Runtime binding coverage is immutable and exact for every State,
      Memory, Intent Source, and Event Adapter; a mismatch leaves the
      Host in Created with zero callback, Tick, or Router registration.
- [ ] Context/Operator/Claim/Actor/Outbox transaction preflight completes before
      Clock or Runtime creation; invalid setup invokes no Logic,
      Memory factory/reset/fingerprint, Graph capture, Operator, or Actor callback.
- [ ] Legacy Event-to-Intent Adapter execution follows Asset declaration-list order preserved by
      the compiled manifest; the binding Provider cannot reorder semantics.
- [ ] D043-04/11: Host Event Adapters support multiple components and closed
      event interfaces; raw TEvent delivery filters into one per-type sealed
      batch without a business Intent or Packet envelope. OR filters enqueue
      each delivery once; reads do not consume and expire with the State callback.
- [ ] D043-14: Direct Adapter components belong to their Host boundary. Only
      Running accepts direct input; full typed queues drop new arrivals without
      faulting the Host. Legacy Packet reliable-overflow rules remain unchanged.
- [ ] D043-15: Rejected Temporal calls preserve direct Inbox mail while still
      advancing InputAuthorityRevision. Successful Temporal operations and other
      lifecycle input-authority boundaries continue to clear direct mail.
- [ ] D043-12: State Outbox.Publish snapshots raw unmanaged payloads without
      sender registration, shares bounded outbox capacity, publishes only after
      successful commit, and clears candidates on cancellation. Existing Packet
      Operator publication remains supported.
- [ ] D043-09/10: the State evaluates its gameplay rule before requesting an edge.
      ProvidesActionProgress reaches both registration paths. Window, priority, and
      the commit decide whether the requested transition takes effect.
- [ ] Start selects ordinary leaves and initializes AnyState. Enter is parent-to-child, mandatory
      Update is root-to-leaf, Exit is leaf-to-parent, and a Transition keeps its
      source path effective until the target enters on the next accepted Tick.
- [ ] `Created` cannot Stop; Host public `TryDispose` accepts only `Created` or
      `Stopped`; Runtime `Dispose()` and Unity destruction force live cleanup
      internally through `Stopped`. Startup/Tick lifecycle reentry is rejected,
      and destruction cannot publish or commit an unresolved candidate.
- [ ] Transition sources are ordinary leaves or AnyState; targets are ordinary leaves.
      Priority is explicit and source-unique; Update requests only predeclared handles.
      Completion and InterruptPolicy are not present.
- [ ] Within one Activation, ActionProgress is finite and monotonically
      non-decreasing; equal values may stall, while a decrease cancels the
      candidate and latches Fault. Rollback restores committed authority and
      never permits progress to move backwards.
- [ ] Operation writes use fixed Layer/path-depth composition rank, Finalize
      consumes no sequence or LastTick, and only the composite Actor commit
      barrier may accept staged path/memory/clock/context/claim/sequence state.
- [ ] The explicit Host Operator order is validated before Running; its deduplicated
      requirements exactly cover Graph Operation-provides, and null, destroyed,
      non-interface, duplicate, or nested-Host-crossing entries are rejected.
- [ ] Claims are arbitrated before every real Operator callback; multi-Claim
      Operators win all-or-none, and `ClaimDenied` performs no callback or write
      without faulting an otherwise valid Tick.
- [ ] Outcome writers expire after their callback and can write only the owning
      Operator's declared non-Derived Context Slots. The first Tick reads layout
      defaults and the first successful Context commit is Revision 1.
- [ ] Unchanged Graph/content/catalog/schema keys share both successful and
      failed compile-result identities; failed results keep `Graph == null`, and
      a throwing cache factory is evicted.
- [ ] Cross-Object gameplay input follows
      `EventPacket -> Router -> EventInbox -> Event-to-Intent Adapter`; no raw
      callback enters StateLogic.
- [ ] Pre3 compiles graph-level Event-to-Intent static declarations into the
      Intent manifest without Adapter instances; Pre4 owns missing, extra,
      duplicate, and type-exact runtime coverage and binding.
- [ ] One Graph uses at most one EventDomain; no declarations create no
      Inbox/Router, local ingress bypasses Router, and cross-Actor routing uses
      atomic `EventPacket<TEvent>`.
- [ ] ContextFrame commit succeeds before final EventSequence allocation and
      EventOutbox publication. Failure produces zero Event and zero cross-Actor
      side effect.
- [ ] All Event types of one GraphInstance/Epoch share one contiguous committed
      EventSequence range and publish in Host Operator plus append order. Trace
      entries contain no payload, Unity Object, mutable Frame, Router, or Inbox.
- [ ] Trace records accepted Transition Candidates in compiled order and the
      Winner separately; value-only Frame references carry exact Layout identity
      and never retain a ContextFrame or invent first-Tick Revision 0.
- [ ] Pre5 Restore validation is pure and complete for Context, Clock, Graph, and
      Claims. Its internal prepare/apply seam swaps Context and cache mirrors
      without callbacks; public history, world correction, Resume, and new-Epoch
      orchestration remain owned by Pre6.
- [ ] No compatibility runtime, dual execution path, or automatic 0.3.9 migration
      layer was introduced.
- [ ] Any Sample change is explicitly classified as removal of the 0.3.9 legacy
      surface or as new Pre15/Pre16 0.4 content.
- [ ] This PR targets `dev/0.4.0`, never `master` directly.
- [ ] Every accepted Tick has a finite positive delta; Pause/Suspend produces
      zero Tick and zero Intent sampling, and rewind does not use negative delta.
- [ ] Actor TimeScale is finite and positive; Unity Update/FixedUpdate schedules
      at most one CoCoTick per frame, while each Manual call is one independent
      Tick without accumulator or catch-up.

## Pre7 StateGraph Editor and debugger

- [ ] New 0.4 Editor and public documentation use only Graph, Layer, State, and
      Transition vocabulary. Sources are ordinary leaves or AnyState; targets
      remain same-Layer ordinary leaves. Transitions expose
      one Window, and a source-unique Priority; Interrupt is not an
      authoring field.
- [ ] Every topology write uses the Editor authoring-operation boundary and one
      Unity Undo group per accepted gesture. Rejected operations do not dirty
      serialized data or create Undo history.
- [ ] State-subtree deletion removes every incident Transition. Deleting an
      initial State requires an explicit valid surviving sibling when one
      exists; with no survivor, the user must explicitly confirm clearing the
      reference and leaving a compiler-invalid draft.
- [ ] Copy/paste is limited to the same Asset, assigns new State/Transition IDs,
      remaps only copied internal references, and drops external Transitions.
      Cross-Asset and cross-session clipboard transfer remain deferred.
- [ ] State positions use stable State IDs in a separately versioned Editor
      layout. Layout and session state are excluded from runtime schema v1,
      compiler snapshots, content fingerprints, and compilation-cache keys;
      opening/importing an Asset does not synthesize layout or dirty it.
- [ ] Layer/breadcrumb/foldout/pan/zoom/search/selection state survives Domain
      Reload through session storage only. Diagnostics are recomputed, and only
      a still-valid selected diagnostic location is restored.
- [ ] The deterministic internal Catalog overlay exposes exactly the existing
      Intent, Graph Operation, and ContextFrame State manifests. Simple creates
      two generic leaf States and one same-Layer Transition; Combo creates
      `Step1 -> Step2 -> Step3 -> Step4 -> Exit`; neither adds gameplay logic,
      Samples, public category metadata, or a fourth Manifest.
- [ ] Host stores user-confirmed ordered scene references for Intent Sources,
      Event Adapters, Operators, Actor Context, and Restore, while the Project
      Provider remains authoritative for Catalog/types/factories/Codecs/defaults
      and AOT construction. Suggestions are unsaved until confirmed and Running
      configuration is read-only.
- [ ] The debugger snapshot is an internal immutable point-in-time copy of the
      latest committed authority and is distinct from identity-only Trace.
      Trace capacity defaults to zero and cannot change while Running; neither
      surface exposes payload, mutable Frame, retained Context handles, Inbox,
      Envelope, or reflected private fields.
- [ ] A healthy Suspended Host can execute exactly one ordinary forward Tick
      with an explicit finite positive delta under every Driver. Success returns
      to Suspended; faults and world-correction requirements remain real. This
      operation is not Rewind or authority-neutral Preview.

## Pre8 Content acquisition and ownership

- [ ] `ContentRuntime` is an explicit project/world instance; Core Contracts,
      StateFlow, StateGraph, StateGraphHost, Temporal, and Persistence do not
      depend on Content or retain Content leases, Unity Objects, or backend
      handles.
- [ ] `ContentId` is independent of backend locator. Asset, Prefab Source, and
      Additive Scene requests use the same backend-neutral Runtime API for
      Direct and optional Addressables implementations.
- [ ] Every successful Acquire returns one reference-type idempotent Lease owned
      by one Scope. Same-key overlapping requests single-flight; cancelling one
      waiter does not cancel another; late success after ownership closes is
      released without publication.
- [ ] The final Lease immediately starts backend release. Load failure permits a
      new generation; release failure preserves a fail-closed tombstone and does
      not silently load a second generation. No hidden cache, grace period, LRU,
      or release retry was introduced.
- [ ] Direct Asset/Prefab Source release does not destroy the source. Direct and
      Addressables Additive Scenes unload only after the final scene Lease.
- [ ] Raw Addressables handles remain private to the optional conditional
      adapter. `package.json` does not hard-depend on Addressables, and a
      Direct-only host compiles without that package.
- [ ] UI keeps its Prefab Source lease until the corresponding panel instance is
      actually destroyed; UI still owns Instantiate/Destroy and does not pool.
- [ ] Content's shared Additive Scene ownership still isolates every Lease.
      Pre10 Map reaches that authority only through its built-in Content
      participant; the removed requester-scene pusher is not retained as a
      second consumer path.
- [ ] Content debug snapshots and the fixed-capacity ledger are immutable and
      identity-only; they retain no resource, Scene, backend handle, Lease, or
      exception object. Release-build stack capture is explicit and bounded.

## Pre9 Object Pool ownership and Temporal entities

- [ ] `PoolRuntime` is an explicit project/world instance and `PoolHost`
      references the intended `ContentHost`; there is no global Pool
      singleton or implicit Host lookup.
- [ ] One prepared Pool Entry owns exactly one Prefab Source `ContentLease`
      while any idle, rented, pending-destroy, or Temporal-retained physical
      instance exists. Direct and optional Addressables sources use the same
      Content path, and Pooling retains no raw Addressables handle.
- [ ] Unity's Object Pool remains a private implementation detail. The public
      contract is GameObject-specific and does not introduce a competing
      generic pool or expose Unity pool callbacks.
- [ ] Prepare and initial Prewarm are asynchronous and publish Ready atomically;
      exact concurrent preparation is single-flight. Rent is synchronous and
      rejects an Entry that is not Ready.
- [ ] `PrewarmCount` is a preparation target and `MaxRetained` limits only idle
      retention. Empty pools may burst, return overflow is destroyed, and no
      hard active/total cap, automatic Trim, LRU, grace period, or hidden refill
      was introduced.
- [ ] `PooledHandle` is a readonly generation token. The raw GameObject has no
      Return authority; duplicate, stale, copied-generation, and cross-Scope
      returns are detected without mutating a newer rental.
- [ ] Rent returns an inactive instance so consumer binding occurs before
      activation. `IPoolable` callbacks run synchronously in deterministic Rent
      and reverse Return order; refusal/exception/reset failure terminally
      destroys the physical instance.
- [ ] Scope Closing rejects new prepare/prewarm/rent work, cancels pending
      preparation, destroys idle instances, destroys late returns after reset,
      and releases Content ownership only after every physical instance is
      terminal. Host destruction records and force-cleans leaked generations.
- [ ] Requested destruction is not treated as terminal until the physical
      observer completes. Content-first shutdown starts and awaits Pool's
      registered dependency drain before disposing Content Scopes.
- [ ] Pool snapshots and the fixed-capacity ledger are immutable and
      identity/count-only; they retain no Unity Object, Lease, Handle, delegate,
      backend handle, or exception object. Monitor actions are manual and do not
      alter domain capacity policy.
- [ ] `TemporalEntityId` remains a pure Core Contracts identity. Temporal
      history stores no GameObject, Component, `PooledHandle`, `ContentLease`,
      backend handle, Transform, or arbitrary domain payload.
- [ ] The optional `Pooling.Temporal` sidecar is Host-scoped and one-way
      dependent on Pooling and StateGraphHost. Adoption consumes the consumer
      generation, the same physical instance remains quarantined while
      historically reachable, and Preview/Cancel/Confirm/Correction never
      revive an old handle.
- [ ] Reappearing Temporal entities recover the live record's most recent
      activation parent. That Transform reference is not stored in history or
      snapshots and is cleared when the physical instance becomes terminal.
- [ ] Pooling Temporal projects entity presence and invokes a separate
      synchronous Temporal Apply hook. It is not multi-Actor/world rollback,
      durable reconstruction, physics/animation/navigation reversal, or
      automatic domain-payload capture.
- [ ] Existing UI and Enemy consumers were not migrated. Pre10 Map Pooling is
      opt-in through an explicit compiled participant. Additive Scenes and
      permanent world roots remain outside Pooling; downstream modules must opt
      in with an explicit reset and ownership contract.

## Pre10 Map Region fidelity

- [ ] A Region is a logical fidelity unit and a Chunk is its owned optimization
      partition. Region, Chunk, participant-slot, participant-mode, and
      capability identities are stable values; Scene ownership is unique per
      Region/Chunk/slot.
- [ ] `RegionCapabilityId` is a string value. `cocoflow.*` is reserved for the
      ordered Represented/Background/Enterable/Full capabilities, while
      project/TA namespaces can register custom capabilities without reflection
      discovery or silent downgrade.
- [ ] Tier zero is empty and every later Profile tier is a strict capability
      superset. Standard capability order is fixed; custom capabilities may be
      inserted. Unsupported capabilities fail with `UnsupportedCapability`.
- [ ] `RegionCoverage` is `All` or a non-empty known Chunk set. Invalid Chunk
      identity rejects the whole create/update. Region-global nodes merge every
      live demand; each Chunk merges only demands covering that Chunk.
- [ ] Demand ownership is Scope/Lease based. Lease revision is independent from
      transition generation; only update/dispose of the same Lease supersedes
      an older revision, and readiness is exactly Ready/Cancelled/Superseded/
      Failed/Disposed.
- [ ] `RegionProfile` uses `[SerializeReference]` extension configuration;
      an explicit Catalog/Provider registers config freezers, immutable plans,
      modes, and participant types. Registered types are snapshotted; plans are
      exact sealed pure-data types and copied collections use
      `RegionImmutableArray<T>`. Player builds use no reflection discovery.
- [ ] Profile/Binding compilation validates strict tier growth, dependency DAG,
      stable binding identity, Required bindings, duplicate `ContentId`,
      canonical Direct/Addressables Scene locators, and unique Scene ownership.
      Compiled plans retain no Unity Object or runtime Lease.
- [ ] Plan nodes use `(RegionId, optional RegionChunkId, ParticipantSlotId)`.
      Unchanged fingerprints reuse committed nodes and stable resources across
      generations; only changed nodes create candidates.
- [ ] Candidate ownership begins before `PrepareAsync` and every success,
      failure, cancellation, replacement, removal, and shutdown path cleans it
      exactly once. Phase/order/Slot sorting and complete reverse cleanup are
      deterministic.
- [ ] Dependencies are limited to Region-global or same-Chunk nodes; no
      Region-global-to-Chunk or cross-Chunk edge exists, and Required never
      depends on Optional. Optional Prepare failure publishes
      `Absent + OptionalDegraded`.
- [ ] Commit exception enters terminal non-retryable `FaultedCommit`, stops
      remaining commits, and preserves old/candidate ownership for Host
      shutdown. Cleanup timeout uses unscaled time, reports `BlockedCleanup`,
      observes late completion, and explicit retry resolves cleanup first.
- [ ] `MapHost` references Content Host, bootstrap bindings, and catalog
      provider explicitly. It uses no singleton, `FindObjects*`, implicit
      registration, runtime Profile write-back, or unloaded-Scene scanning.
- [ ] A managed Chunk Scene cold-starts with one metadata-only
      `RegionChunkAnchor` root and inactive managed roots. Runtime scans only
      the exact leased Scene, and public participant context exposes no raw
      `ContentScope`.
- [ ] Built-in participants cover Content, GameObject, Collider, Renderer,
      Animator, Particle, Behaviour, and Pool-backed content. An external TA
      fixture references only the public Map SDK from a production-like asmdef
      and receives no test IVT.
- [ ] A Pool Scope belongs to a stable committed Map node. Replacement closes
      the old Scope after commit and before Scene release; terminal Map shutdown
      may force-close only its own Scope and never the shared Pool Runtime.
      Every Chunk Pool slot directly depends on its owning Content slot, and
      compilation rejects any configuration that could reverse cleanup order.
- [ ] The Temporal decorator chain is
      `Map -> optional Pool -> project restore binding`. Map records committed
      capability/Coverage only for retention and availability; Preview does not
      load, prepare, or tier-commit, and post-branch retention decrease waits
      until the callback returns.
- [ ] Profile/Binding authoring, compiler diagnostics, the Participant-by-Tier
      matrix, and Runtime Monitor expose demand/revision, desired/committed
      per-Chunk capability, generation/reuse/candidate, degraded, fault, and
      blocked-cleanup state without mutating runtime policy implicitly.
- [ ] `MapResourceManager`, `MapStreamTrigger`, `MapChunkLoadedEvent`, and the
      two legacy script GUIDs are absent. No compatibility layer or migration
      component remains; legacy Demand/Release/event use is mapped to Lease
      demand/disposal/readiness or immutable snapshots in documentation.

## Serialization and rollback

- ContextFrame Descriptor/Slot changes (including stable ID impact):
- Region Profile/Binding stable-ID and managed-reference impact:
- StateGraph Editor layout/version/session-state impact:
- Temporal/Durable/Derived projection impact:
- Existing asset/prefab impact:
- Rollback or revert path:

- [ ] If this PR owns a serialized stable-ID schema, IDs survive asset copy,
      Layer/subtree duplication, save, reload, and domain reload without runtime
      regeneration; otherwise Evidence marks this gate N/A and names the owning
      Pre.
- [ ] Inbox, IntentFrame, CoCoEventAgent subscriptions, deduplication windows, and
      unpublished Outbox candidates are excluded from persistence.
- [ ] This PR can be reverted without leaving a partially migrated package or
      silently changing serialized identity.

## Package surface

- [ ] `package.json` is valid JSON and uses the expected release version
      (`0.4.0` for this final release; `0.4.0-rc.N` only for RC branches).
- [ ] Every `ValidationExceptions.json` entry targets the same package version;
      new exceptions are justified individually rather than added broadly.
- [ ] Package dependencies changed only when this Pre owns the affected module.
- [ ] No obsolete `samples` manifest property or `CoCoFlow.Runtime.Addon.*`
      assembly is exposed.
- [ ] Public README and module docs distinguish mature 0.4 Runtime surfaces,
      mature modules that originated in 0.3.9, explicitly immature modules,
      and unrated modules without implying scheduled replacement.
- [ ] `CHANGELOG.md` describes user-visible contract, package, migration, and
      deferred-work consequences without rewriting prior release history.
- [ ] New Unity-visible files include their `.meta` files; GUIDs are unique.

### 0.4.0 final release

- [ ] The release commit changes no `Runtime/`, `Editor/`, asmdef, prefab,
      scene, or serialized asset relative to `v0.4.0-rc.2`.
- [ ] Inherited Unity evidence names its tested Runtime SHA and is not presented
      as a rerun on the final documentation/version commit.
- [ ] The `dev/0.4.0 -> master` PR passes `CI Static / gate` before merge.
- [ ] After the approved merge commit, remote `master`, lightweight tag
      `v0.4.0`, and the tagged `package.json` all identify version `0.4.0`.
- [ ] No GitHub Release is created for this release.

## Verification（验证证据规范）

### 集成验证（Unity 6 clean host）

- 宿主工程 / 版本 / 包引用 / 受测 Final Head：

- [ ] Clean package import completed without Console compile errors.
- [ ] Core contract EditMode tests passed.
- [ ] State Flow Frame/Operation/Descriptor EditMode tests passed.
- [ ] Mailbox, Intent projection, Commit protocol, and Restore contract tests
      passed for the scope owned by this Pre.
- [ ] Architecture/package-boundary EditMode tests passed.
- [ ] StateGraph compiler, validator, manifest, stable-ID serialization, copy,
      Layer/subtree duplication, cache, and diagnostic navigation EditMode tests
      passed.
- [ ] Pre7 Editor add/delete/rename/reorder/transition/Undo/Redo, initial-State
      replacement-or-confirmed-empty, same-Asset copy/paste, preset, and
      diagnostic-navigation smoke tests passed without raw Inspector mutation.
- [ ] State positions survived save/reload and identity remap; Domain Reload
      restored only session view state, recomputed diagnostics, and did not dirty
      the Asset or change content/cache fingerprints.
- [ ] Relevant existing EditMode and PlayMode tests passed.
- [ ] Pre8 Content ownership, race, tombstone, Direct backend, UI, and Map
      focused suites passed; the optional Addressables suite passed when the
      Addressables backend was installed.
- [ ] Dependency variants were checked: Core-only, UniTask + Direct, and
      UniTask + Addressables. UI/Map contain no raw Addressables reference.
- [ ] Real Addressables/Scene residency evidence distinguishes released
      resource retention from Unity allocator reserved-memory behavior; Direct
      references make no false unload claim.
- [ ] Pre9 Pooling contracts, Unity Object Pool black-box behavior,
      Content-source ownership, handle generations, capacity, callback order,
      Scope Closing, leak/external-destroy cleanup, and manual Clear focused
      suites passed.
- [ ] Pre9 Temporal adoption, Preview/Cancel/Confirm/Correction, quarantine,
      history wrap/branch discard, unavailable-entity failure, and single-Host
      boundary focused suites passed.
- [ ] Pre9 dependency variants were checked in isolated hosts: UniTask + Direct
      without Addressables, and UniTask + supported optional Addressables.
      Pooling adds no separate installation action or hard package dependency.
- [ ] Pre10 capability/Profile/compiler suites passed for standard and custom
      capabilities, strict tier growth, Coverage validation, dependency DAG,
      duplicate content/Scene ownership, deterministic cache, and AOT catalog.
- [ ] Pre10 demand/runtime suites passed for per-Chunk merge, Lease revision,
      plan diff/reuse, Required/Optional failures, late completion,
      `FaultedCommit`, `BlockedCleanup`, retry, and terminal shutdown.
- [ ] Pre10 integration suites passed for the 2 km wilderness plus
      castle/chapel/mine model, Direct and Addressables Scenes, cold-start
      anchors, unique Scene owner, Pool Scope reuse, Content-first terminal
      fallback, and the complete Temporal decorator chain.
- [ ] Pre10 authoring/build validation passed for project-copied templates,
      Participant-by-Tier matrix, compiler diagnostics, runtime monitor,
      production-like external TA assembly, missing managed references,
      assembly closure, AOT types, and deterministic generated `link.xml`.
- [ ] Exact Unity `6000.3.20f1` validation hosts were recorded for Direct-only
      and Addressables `2.9.1`. Any explicitly authorized developer host
      preserved its pre-existing tracked changes; disposable hosts left no
      retained project state.
- [ ] Warm transition, large Coverage, overlapping Region,
      old-plus-candidate peak, and cleanup duration were recorded as
      observations only; no hidden budget or automatic downgrade threshold was
      introduced.
- [ ] StateGraph Runtime EditMode and Host lifecycle/event PlayMode suites passed
      for this Pre's focused and full-package runs.
- [ ] Committed debugger snapshot, default-disabled/fixed-while-Running Trace,
      and Suspended one-step behavior passed for Update, FixedUpdate, and Manual
      Drivers, including rejection/fault/world-correction paths.
- [ ] Test result files, allocation/performance evidence, build logs, or
      screenshots are linked in the PR Evidence section.

### 静态验证

- [ ] `git diff --check`
- [ ] All changed JSON and asmdef files parse successfully.
- [ ] Dead-link, obsolete-term, and forbidden-dependency scans were reviewed.
- [ ] Pre10 static scans reject legacy Map types/GUIDs, Map-to-Core reverse
      dependency, Map/Map-extension code that bypasses Content through raw
      Addressables/SceneManager use, compiled Unity Objects or Leases, missing
      managed references, and missing/duplicate `.meta` GUIDs.
- [ ] Fixed Layout hot paths contain no runtime reflection or string-key lookup.
- [ ] Pure StateGraph compiler/validator assemblies have no Unity reference;
      Unity authoring and Editor tooling remain in one-way dependent asmdefs.
- [ ] Editor Analyze and Player build preflight validate the complete resolved
      dependency closure of every registered author type; direct-reference
      guards are not reported as proof of transitive isolation.
- [ ] No unintended generated files, imported project assets, or unrelated user
      changes are included.
- [ ] Test result files, allocation/performance evidence, build logs are linked
      in the PR Evidence section.
- [ ] After 100 warm-up and 10,000 measured iterations, normal Step, layered
      composition, Transition, Router-to-Inbox-to-Step, and Suspend/Resume meet
      the zero steady-state managed-allocation gate.
- [ ] Required generic Operation, EventPacket, Adapter, Codec, StateGraph snapshot,
      descriptor, and manifest paths passed an IL2CPP/AOT smoke build with the
      configured stripping level.
- [ ] macOS Universal IL2CPP with High Managed Stripping completed as the smoke
      target for this Head.
- [ ] Unity Package Validation Suite passed without adding an unexplained
      exception, and package/version metadata matches `package.json`.

## Evidence（证据字段规范）

- Reviewed final PR Head SHA:
- Clean UPM Host import/result:
- Focused EditMode/PlayMode totals:
- Full-package EditMode/PlayMode totals:
- Dependency variants result:
- Allocation summary (100 warm-up / 10,000 measured):
- macOS Universal IL2CPP + High Stripping artifact/log:
- Unity Package Validation Suite result/log:

If any fix changes the Head after evidence was captured, mark the affected
evidence stale and rerun it. A green run from an earlier commit is not final-head
evidence.

## Deferred work（延期工作规范）

List intentionally deferred behavior and its owning Pre. Do not use this section
to silently waive a required acceptance criterion.

## 0.4.13 P001 · 撤销地图和对象池回溯扩展

本节取代 Pre9、Pre10 中有关地图历史保留、延迟派发、物体接管、隔离和恢复的要求。
历史条目及原验收状态保留。

- [ ] 移除地图和池的回溯程序集及绑定。角色沿用 StateGraph 历史、恢复接口与
      `TemporalEntityId`。Core 诊断码 102–105、122–124 保留原值。
- [ ] 地图按当前需求派发和卸载。保留地图池的显式注册与作用域边界，以及 Animator、
      Particle、Renderer、Behaviour 四种附件。
- [ ] 普通池移除五个回溯专属属性和八个枚举项。其余编号保持不变，销毁状态为 8、9，
      强关原因为 5。旧句柄不能归还新一轮租借，物理销毁完成后才释放源资源。
