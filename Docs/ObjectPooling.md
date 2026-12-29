# Object Pooling and Instance Ownership

> **Maturity: Immature** · `0.4.0` implementation snapshot · Updated 2026-12-30
>
> The current implementation is usable, but its public APIs, configuration, and
> serialized structures are not compatibility-guaranteed and may change during
> later 0.4.x releases.

Pooling provides a Unity-facing GameObject instance-ownership boundary on top of
Content. It reduces repeated `Instantiate`/`Destroy` work for high-frequency
transient objects without bypassing content acquisition or exposing a competing
generic pool API.

The public contract is CoCoFlow-specific. `UnityEngine.Pool.ObjectPool<T>` is a
private implementation detail and may be replaced without changing consumers.

## Three ownership layers

```text
ContentReference
  -> ContentLease<GameObject> owns one loaded Prefab Source
       -> PoolScope / Pool Entry owns physical GameObject instances
            -> PooledHandle grants one generation of consumer authority
```

- Content decides how a Prefab Source is acquired and when its backend ownership
  can be released.
- One prepared Pool Entry retains exactly one Prefab Source `ContentLease` while
  any idle, rented, or pending-destroy instance still exists.
- A readonly `PooledHandle` identifies one Pool, Scope, physical-instance
  sequence, and rental generation. The raw GameObject is not return authority.
- Returning an instance invalidates every copy of that generation's handle.
  Duplicate, stale, and cross-Scope returns produce diagnostics and leave
  the current rental unchanged.

Direct and optional Addressables sources use the same Content path. Pooling
never stores an Addressables handle and does not add Addressables to
`package.json`.

## Explicit composition

`PoolHost` references the intended `ContentHost` explicitly. It creates
one `PoolRuntime`; the runtime creates owner-scoped `PoolScope` instances. There
is no global Pool singleton or implicit Host lookup.

One Scope may prepare multiple `PoolId` entries. It owns their asynchronous
preparation, source leases, rented generations, retained instances, diagnostics,
and final close.

The built-in Map Pool participant creates a Scope for one stable committed Map
plan node. The Scope is not owned by a transition generation: an unchanged node
reuses it, while a fingerprint change prepares a candidate Scope. After the new
node commits, Map closes the replaced Scope before releasing that node's Scene
lease. A Chunk-scoped Pool participant must directly depend on that Chunk's
owning Content slot, so the compiler can guarantee Pool-before-Content reverse
cleanup.

Pool operations are Unity-main-thread operations. The runtime rejects calls
from other threads with a structured diagnostic before touching Unity objects
or internal pool state.

## Profile, prepare, and prewarm

A serializable `PoolProfile` contains:

- one stable `PoolId`;
- one Prefab Source `ContentReference`;
- `PrewarmCount`;
- `MaxRetained`.

`PrewarmCount` is the desired prepared idle count. `MaxRetained` is the maximum
number of idle instances kept after returns. Both are non-negative, and
`PrewarmCount` cannot exceed `MaxRetained`.

Preparation is asynchronous:

```csharp
PoolPrepareResult result =
    await scope.PrepareAsync(profile, cancellationToken);
```

The first prepare acquires the Prefab Source through the Scope's Content
ownership, creates and validates the Entry, prewarms it, and publishes `Ready`
only after all required instances succeed. A cancelled or failed initial
prepare destroys partial instances and releases the unpublished source
ownership. An exact concurrent prepare is single-flight; cancellation removes
only that caller's waiter.

Preparing the same `PoolId` with a conflicting source or capacity is rejected.
Runtime profile mutation and hot capacity reconfiguration are not supported.

`PrewarmAsync(poolId, cancellationToken)` explicitly refills a Ready Entry
toward `PrewarmCount`. `TryClearInactive(poolId, ...)` explicitly destroys only
idle instances while keeping the Entry and source lease Ready. Clear does not
auto-prewarm again.

There is no automatic trim, LRU, grace period, memory-pressure policy, or hidden
background refill.

## Rent, bind, activate, and return

Rent is synchronous after an Entry is Ready:

```csharp
if (scope.TryRent(poolId, out PooledHandle handle, out CoCoDiagnostic diagnostic))
{
    if (handle.TryGetInstance(out GameObject instance, out diagnostic))
    {
        // Bind parent, transform, and domain data while the instance is inactive.
        handle.TryActivate(out diagnostic);
    }
}
```

`TryRent` returns an inactive instance. The consumer binds its data and transform
before `TryActivate` runs Pool callbacks and calls `SetActive(true)`. This
guarantees bind-before-activation; it does not promise that first `Awake` waits
for consumer binding.

Pool-aware components implement the synchronous `IPoolable` contract:

```csharp
bool TryOnRent(in PoolRentContext context, out CoCoDiagnostic diagnostic);
bool TryOnReturn(in PoolReturnContext context, out CoCoDiagnostic diagnostic);
```

Participants are discovered once when the physical instance is created.
Rent callbacks run in deterministic hierarchy/component order; Return callbacks
run in the exact reverse order.

`PooledHandle.TryReturn`, `PoolScope.TryReturn`, and `Dispose` all converge on
the same generation-safe return path:

1. consume the current rental generation;
2. deactivate the GameObject;
3. run reverse reset callbacks;
4. restore the retention parent/baseline transform;
5. retain the instance as idle or destroy it.

The baseline is the prefab root's local position, rotation, and scale captured
when the physical instance is created under the Retention Root. Every successful
Return restores those root-local values.
Nested transforms and domain-specific state remain the responsibility of
`IPoolable`; Pooling does not infer a deep object reset.

If a Rent or Return callback refuses or throws, the runtime continues
best-effort cleanup and destroys that physical instance. It is never silently
reused with unknown state. External destruction is also detected, reconciled
against authoritative counts, and recorded as a diagnostic. When an external
`Destroy` overlaps a same-frame force shutdown, the event category is
best-effort according to the first observable owner. The strong guarantees are
one terminal record, invalidated generations, and source ownership retained
through the physical-destruction barrier.

## Capacity semantics

`MaxRetained` limits only idle retention. It is not `MaxActive` or `MaxTotal`.

- An empty Ready pool creates on demand.
- A burst may rent more instances than `PrewarmCount` or `MaxRetained`.
- Returning above `MaxRetained` destroys the overflow instance.
- `MaxRetained == 0` is valid and means every returned instance is destroyed.
- Returning overflow is still a successful return; it does not restore consumer
  authority.

Projects that need admission control, projectile budgets, spawn limits, or
back-pressure implement that policy in their domain layer before Rent. Pooling
does not decide gameplay capacity.

## Scope close and source release

Closing a Scope rejects new prepare, prewarm, and rent operations, cancels
pending preparation, and destroys idle instances. Active instances may still
return, but a late return is reset and destroyed instead of entering idle
retention.

The Scope releases an Entry's Prefab Source lease only after every physical
instance reaches a terminal state. Pooling waits for its destruction observer
to confirm that Unity has destroyed the last instance. It
disposes its Content Scope after all Entries finish. This order keeps source
ownership valid through the physical instance's final destruction callbacks.

`PoolHost` destruction has a force-cleanup fallback for leaked handles. It
invalidates generations, performs best-effort reset/destruction, waits for the
same terminal barrier, releases source ownership, and records leak/forced-
shutdown diagnostics.

Map has package-internal terminal access only to force-close a Pool Scope that
Map itself owns. It may use that path during terminal Map Host shutdown after
normal close cannot complete; it cannot force-stop the shared `PoolRuntime` or a
Scope owned by another consumer.

Map's graceful and terminal shutdown paths share this same owned-Scope barrier:
new Map operations are frozen, demand ownership is disposed, and participant
cleanup closes each Map-owned Scope before its corresponding Scene lease can be
released. Repeated Disable, Destroy, explicit shutdown, or Content-first
fallback therefore converge on one terminal task rather than force-closing the
shared Pool runtime more than once.

Pooling registers a shutdown dependency with its `ContentRuntime`.
When Content shuts down first, Pooling checks each Entry for outstanding
rentals. An instance leased before activation counts as an outstanding rental.
If any remain, Pooling invalidates their handles, attempts a reverse reset,
and reports `PoolForcedShutdown`. Idle instances and pending destruction alone
allow graceful shutdown. Both paths wait for physical destruction before
releasing source ownership.

Actor history reserves no pooled instances. After Return, a later Rent may
issue the same GameObject with a new generation, even during Actor preview.
The previous handle stays invalid when the Actor restores an earlier frame.

## Consumer fit

Good first-wave consumers are muzzle flashes, projectiles, repeated indicators,
virtualized inventory cells, and disposable enemies whose domain owner can
reset all instance state explicitly.

Do not use this module to pool Additive Scenes, permanent world roots, durable
entities, or objects whose ownership/reset contract is unknown. Raw local Unity
pooling remains available to project code outside CoCoFlow guarantees.

Map may opt a participant slot into Pooling through an explicit compiled
plan. It does not pool Additive Scenes or permanent world roots, and it does not
grant a participant access to the shared Pool Runtime. The retained UI and Enemy
implementations keep their existing ownership behavior unless their owning
module or project explicitly adopts Pooling.

## Diagnostics

Runtime snapshots and the fixed-capacity ledger contain Pool/Scope/instance
identity, lifecycle state, capacity, active and idle counts, hit/miss
counts, creation/destruction totals, and structured diagnostics. They never
retain Unity objects, source leases, handles, delegates, backend handles, or
exception objects.

Rental stack capture remains explicit and bounded. It should be disabled when
measuring the Ready idle-hit allocation path.

## Current limits

- generic non-GameObject pools and a custom public container;
- Unity versions below Unity 6;
- hard active/total caps and automatic trim/LRU;
- runtime hot profile mutation;
- direct Addressables ownership outside Content;
- automatic migration of UI, Enemy, or permanent scene objects;
- automatic Map pooling without an explicit participant/profile contract;
- multi-Actor or whole-world rollback;
- reflection-driven automatic cleanup.

See [Content Acquisition and Ownership](ContentOwnership.md) for source
ownership and [Temporal Rewind](TemporalRewind.md) for Host history and
authority rules. See [Map Region Fidelity](Module-Map.md) for committed-node
Scope ownership and transaction ordering.
