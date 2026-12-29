using System.Collections;
using System.Collections.Generic;
using CoCoFlow.Runtime.Content;
using CoCoFlow.Runtime.Core;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace CoCoFlow.Runtime.Modules.Map.Tests
{
    public sealed class RegionDemandResolverTests
    {
        [UnityTest]
        public IEnumerator OtherOwnerChangesDoNotSupersedeAndChunkFidelityDoesNotSpread() =>
            UniTask.ToCoroutine(async () =>
            {
                CreateRuntime(
                    autoReady: true,
                    out ContentRuntime contentRuntime,
                    out RegionRuntime regionRuntime,
                    out RecordingTransitionSink sink);
                Assert.IsTrue(RegionId.TryCreate("world.wilderness", out RegionId regionId));
                Assert.IsTrue(RegionChunkId.TryCreate("west", out RegionChunkId west));
                Assert.IsTrue(RegionChunkId.TryCreate("east", out RegionChunkId east));
                sink.Configure(regionId, west, east);
                RegionDemandScope player = CreateScope(regionRuntime, "player");
                RegionDemandScope observer = CreateScope(regionRuntime, "observer");
                try
                {
                    Assert.IsTrue(RegionCoverage.TryCreateChunks(
                        new[] { west },
                        out RegionCoverage westOnly));
                    Assert.IsTrue(player.TryDemand(
                        regionId,
                        FullCapabilities(),
                        westOnly,
                        out RegionDemandLease playerLease,
                        out RegionDemandRevision playerRevision,
                        out CoCoDiagnostic diagnostic),
                        diagnostic.Message);
                    Assert.AreEqual(
                        RegionReadinessStatus.Ready,
                        (await playerLease.WaitUntilReadyAsync(playerRevision)).Status);

                    Assert.IsTrue(RegionCoverage.TryCreateChunks(
                        new[] { east },
                        out RegionCoverage eastOnly));
                    Assert.IsTrue(observer.TryDemand(
                        regionId,
                        RepresentedCapabilities(),
                        eastOnly,
                        out RegionDemandLease observerLease,
                        out RegionDemandRevision observerRevision,
                        out diagnostic),
                        diagnostic.Message);

                    Assert.AreEqual(playerRevision, playerLease.Revision);
                    Assert.AreEqual(
                        RegionReadinessStatus.Ready,
                        (await playerLease.WaitUntilReadyAsync(playerRevision)).Status);
                    Assert.AreEqual(
                        RegionReadinessStatus.Ready,
                        (await observerLease.WaitUntilReadyAsync(observerRevision)).Status);
                    Assert.IsTrue(
                        sink.LastResolution.GetChunkCapabilities(west)
                            .Contains(RegionCapabilityId.Full));
                    Assert.IsFalse(
                        sink.LastResolution.GetChunkCapabilities(east)
                            .Contains(RegionCapabilityId.Full));
                    Assert.IsTrue(
                        sink.LastResolution.GetChunkCapabilities(east)
                            .Contains(RegionCapabilityId.Represented));
                }
                finally
                {
                    player.Dispose();
                    observer.Dispose();
                    await regionRuntime.ShutdownAsync();
                    await contentRuntime.ShutdownAsync();
                }
            });

        [UnityTest]
        public IEnumerator SameLeaseUpdateAndReleaseSupersedeOutstandingRevisions() =>
            UniTask.ToCoroutine(async () =>
            {
                CreateRuntime(
                    autoReady: false,
                    out ContentRuntime contentRuntime,
                    out RegionRuntime regionRuntime,
                    out RecordingTransitionSink sink);
                Assert.IsTrue(RegionId.TryCreate("world.castle", out RegionId regionId));
                Assert.IsTrue(RegionChunkId.TryCreate("keep", out RegionChunkId keep));
                sink.Configure(regionId, keep);
                RegionDemandScope scope = CreateScope(regionRuntime, "player");
                try
                {
                    Assert.IsTrue(RegionCoverage.TryCreateChunks(
                        new[] { keep },
                        out RegionCoverage keepOnly));
                    Assert.IsTrue(scope.TryDemand(
                        regionId,
                        RepresentedCapabilities(),
                        keepOnly,
                        out RegionDemandLease lease,
                        out RegionDemandRevision first,
                        out CoCoDiagnostic diagnostic),
                        diagnostic.Message);
                    UniTask<RegionReadinessResult> firstWait =
                        lease.WaitUntilReadyAsync(first);

                    Assert.IsTrue(lease.TryUpdate(
                        BackgroundCapabilities(),
                        keepOnly,
                        out RegionDemandRevision second,
                        out diagnostic),
                        diagnostic.Message);
                    Assert.AreEqual(
                        RegionReadinessStatus.Superseded,
                        (await firstWait).Status);

                    UniTask<RegionReadinessResult> secondWait =
                        lease.WaitUntilReadyAsync(second);
                    lease.Dispose();
                    Assert.AreEqual(
                        RegionReadinessStatus.Superseded,
                        (await secondWait).Status);
                    Assert.AreEqual(
                        RegionReadinessStatus.Disposed,
                        (await lease.WaitUntilReadyAsync(second)).Status);
                }
                finally
                {
                    scope.Dispose();
                    await regionRuntime.ShutdownAsync();
                    await contentRuntime.ShutdownAsync();
                }
            });

        [UnityTest]
        public IEnumerator ReadyWaiterObservesCommittedSnapshotBeforeCompletion() =>
            UniTask.ToCoroutine(async () =>
            {
                CreateRuntime(
                    autoReady: false,
                    out ContentRuntime contentRuntime,
                    out RegionRuntime regionRuntime,
                    out RecordingTransitionSink sink);
                Assert.IsTrue(RegionId.TryCreate(
                    "world.atomic-ready",
                    out RegionId regionId));
                Assert.IsTrue(RegionChunkId.TryCreate(
                    "center",
                    out RegionChunkId chunkId));
                sink.Configure(regionId, chunkId);
                RegionDemandScope scope =
                    CreateScope(regionRuntime, "atomic-ready-owner");
                try
                {
                    Assert.IsTrue(RegionCoverage.TryCreateChunks(
                        new[] { chunkId },
                        out RegionCoverage coverage));
                    Assert.IsTrue(scope.TryDemand(
                        regionId,
                        FullCapabilities(),
                        coverage,
                        out RegionDemandLease lease,
                        out RegionDemandRevision revision,
                        out CoCoDiagnostic diagnostic),
                        diagnostic.Message);
                    RegionDemandResolution resolution = sink.LastResolution;
                    UniTask<RegionReadinessResult> pending =
                        lease.WaitUntilReadyAsync(revision);
                    RegionRuntimeSnapshot observed = null;
                    pending.GetAwaiter().OnCompleted(
                        () => observed = regionRuntime.CaptureSnapshot());

                    regionRuntime.PublishTransitionProgress(
                        regionId,
                        resolution.DesiredGeneration,
                        new[] { chunkId },
                        2,
                        3,
                        false,
                        false,
                        false,
                        CoCoDiagnostic.None);
                    regionRuntime.PublishTransitionReady(
                        regionId,
                        resolution.DesiredGeneration);

                    Assert.That(observed, Is.Not.Null);
                    Assert.That(observed.Regions.Count, Is.EqualTo(1));
                    RegionRuntimeRegionState committed = observed.Regions[0];
                    Assert.That(
                        committed.CommittedGeneration,
                        Is.EqualTo(resolution.DesiredGeneration));
                    Assert.That(
                        committed.CommittedCapabilities,
                        Is.EqualTo(resolution.RegionCapabilities));
                    Assert.That(
                        committed.CommittedCoverage,
                        Is.EqualTo(resolution.MergedCoverage));
                    Assert.That(committed.CandidateNodeCount, Is.Zero);
                    Assert.That(committed.Faulted, Is.False);
                    Assert.That(committed.Diagnostic.IsNone, Is.True);
                    Assert.That(observed.LastDiagnostic.IsNone, Is.True);
                    Assert.That(observed.Demands.Count, Is.EqualTo(1));
                    Assert.That(
                        observed.Demands[0].Readiness,
                        Is.EqualTo(RegionReadinessStatus.Ready));
                    Assert.That(
                        (await pending).Status,
                        Is.EqualTo(RegionReadinessStatus.Ready));
                }
                finally
                {
                    scope.Dispose();
                    await regionRuntime.ShutdownAsync();
                    await contentRuntime.ShutdownAsync();
                }
            });

        [UnityTest]
        public IEnumerator ReadyContinuationCanMutateDemandWithoutCompletingNewRevision() =>
            UniTask.ToCoroutine(async () =>
            {
                CreateRuntime(
                    autoReady: false,
                    out ContentRuntime contentRuntime,
                    out RegionRuntime regionRuntime,
                    out RecordingTransitionSink sink);
                Assert.IsTrue(RegionId.TryCreate(
                    "world.ready-reentry",
                    out RegionId regionId));
                Assert.IsTrue(RegionChunkId.TryCreate(
                    "center",
                    out RegionChunkId chunkId));
                sink.Configure(regionId, chunkId);
                RegionDemandScope triggerScope =
                    CreateScope(regionRuntime, "ready-reentry-trigger");
                RegionDemandScope updateScope =
                    CreateScope(regionRuntime, "ready-reentry-update");
                RegionDemandScope disposeScope =
                    CreateScope(regionRuntime, "ready-reentry-dispose");
                RegionDemandScope createScope =
                    CreateScope(regionRuntime, "ready-reentry-create");
                try
                {
                    Assert.IsTrue(RegionCoverage.TryCreateChunks(
                        new[] { chunkId },
                        out RegionCoverage coverage));
                    Assert.IsTrue(triggerScope.TryDemand(
                        regionId,
                        RepresentedCapabilities(),
                        coverage,
                        out RegionDemandLease triggerLease,
                        out RegionDemandRevision triggerRevision,
                        out CoCoDiagnostic diagnostic),
                        diagnostic.Message);
                    Assert.IsTrue(updateScope.TryDemand(
                        regionId,
                        RepresentedCapabilities(),
                        coverage,
                        out RegionDemandLease updateLease,
                        out _,
                        out diagnostic),
                        diagnostic.Message);
                    Assert.IsTrue(disposeScope.TryDemand(
                        regionId,
                        RepresentedCapabilities(),
                        coverage,
                        out RegionDemandLease disposeLease,
                        out _,
                        out diagnostic),
                        diagnostic.Message);

                    RegionDemandResolution readyResolution =
                        sink.LastResolution;
                    UniTask<RegionReadinessResult> pending =
                        triggerLease.WaitUntilReadyAsync(triggerRevision);
                    bool continuationRan = false;
                    RegionDemandRevision updatedRevision = default;
                    RegionDemandLease createdLease = null;
                    RegionDemandRevision createdRevision = default;
                    pending.GetAwaiter().OnCompleted(
                        () =>
                        {
                            continuationRan = true;
                            Assert.IsTrue(updateLease.TryUpdate(
                                BackgroundCapabilities(),
                                coverage,
                                out updatedRevision,
                                out CoCoDiagnostic updateDiagnostic),
                                updateDiagnostic.Message);
                            Assert.IsTrue(createScope.TryDemand(
                                regionId,
                                FullCapabilities(),
                                coverage,
                                out createdLease,
                                out createdRevision,
                                out CoCoDiagnostic createDiagnostic),
                                createDiagnostic.Message);
                            disposeLease.Dispose();
                        });

                    regionRuntime.PublishTransitionReady(
                        regionId,
                        readyResolution.DesiredGeneration);

                    Assert.That(continuationRan, Is.True);
                    Assert.That(
                        (await pending).Status,
                        Is.EqualTo(RegionReadinessStatus.Ready));
                    Assert.That(updatedRevision.IsValid, Is.True);
                    Assert.That(createdLease, Is.Not.Null);
                    Assert.That(createdRevision.IsValid, Is.True);
                    Assert.That(disposeLease.IsDisposed, Is.True);

                    RegionRuntimeSnapshot snapshot =
                        regionRuntime.CaptureSnapshot();
                    RegionRuntimeRegionState region = snapshot.Regions[0];
                    Assert.That(
                        region.CommittedGeneration,
                        Is.EqualTo(readyResolution.DesiredGeneration));
                    Assert.That(
                        region.DesiredGeneration,
                        Is.GreaterThan(region.CommittedGeneration));
                    RegionDemandRuntimeSnapshot updatedDemand =
                        FindDemand(snapshot, updateLease.LeaseSequence);
                    RegionDemandRuntimeSnapshot createdDemand =
                        FindDemand(snapshot, createdLease.LeaseSequence);
                    Assert.That(
                        updatedDemand.Revision,
                        Is.EqualTo(updatedRevision));
                    Assert.That(updatedDemand.Readiness, Is.Null);
                    Assert.That(
                        createdDemand.Revision,
                        Is.EqualTo(createdRevision));
                    Assert.That(createdDemand.Readiness, Is.Null);
                    Assert.That(
                        HasDemand(snapshot, disposeLease.LeaseSequence),
                        Is.False);
                }
                finally
                {
                    triggerScope.Dispose();
                    updateScope.Dispose();
                    disposeScope.Dispose();
                    createScope.Dispose();
                    await regionRuntime.ShutdownAsync();
                    await contentRuntime.ShutdownAsync();
                }
            });

        [UnityTest]
        public IEnumerator UnknownChunkRejectsWholeDemandWithoutIssuingRevision() =>
            UniTask.ToCoroutine(async () =>
            {
                CreateRuntime(
                    autoReady: true,
                    out ContentRuntime contentRuntime,
                    out RegionRuntime regionRuntime,
                    out RecordingTransitionSink sink);
                Assert.IsTrue(RegionId.TryCreate("world.mine", out RegionId regionId));
                Assert.IsTrue(RegionChunkId.TryCreate("entrance", out RegionChunkId entrance));
                Assert.IsTrue(RegionChunkId.TryCreate("external", out RegionChunkId external));
                sink.Configure(regionId, entrance);
                RegionDemandScope scope = CreateScope(regionRuntime, "player");
                try
                {
                    Assert.IsTrue(RegionCoverage.TryCreateChunks(
                        new[] { external },
                        out RegionCoverage invalidCoverage));
                    Assert.IsFalse(scope.TryDemand(
                        regionId,
                        FullCapabilities(),
                        invalidCoverage,
                        out RegionDemandLease lease,
                        out RegionDemandRevision revision,
                        out CoCoDiagnostic diagnostic));
                    Assert.IsNull(lease);
                    Assert.IsFalse(revision.IsValid);
                    Assert.AreEqual(
                        CoCoDiagnosticCode.InvalidRegionCoverage,
                        diagnostic.Code);
                    Assert.AreEqual(0, regionRuntime.CaptureSnapshot().Demands.Count);
                }
                finally
                {
                    scope.Dispose();
                    await regionRuntime.ShutdownAsync();
                    await contentRuntime.ShutdownAsync();
                }
            });

        [UnityTest]
        public IEnumerator ForceShutdownDisposesLiveScopesAndTerminatesWaiters() =>
            UniTask.ToCoroutine(async () =>
            {
                CreateRuntime(
                    autoReady: false,
                    out ContentRuntime contentRuntime,
                    out RegionRuntime regionRuntime,
                    out RecordingTransitionSink sink);
                Assert.IsTrue(RegionId.TryCreate(
                    "world.shutdown",
                    out RegionId regionId));
                Assert.IsTrue(RegionChunkId.TryCreate(
                    "center",
                    out RegionChunkId chunkId));
                sink.Configure(regionId, chunkId);
                RegionDemandScope scope =
                    CreateScope(regionRuntime, "shutdown-owner");
                Assert.IsTrue(RegionCoverage.TryCreateChunks(
                    new[] { chunkId },
                    out RegionCoverage coverage));
                Assert.IsTrue(scope.TryDemand(
                    regionId,
                    RepresentedCapabilities(),
                    coverage,
                    out RegionDemandLease lease,
                    out RegionDemandRevision revision,
                    out CoCoDiagnostic diagnostic),
                    diagnostic.Message);
                UniTask<RegionReadinessResult> pending =
                    lease.WaitUntilReadyAsync(revision);

                regionRuntime.ForceShutdown();

                Assert.That(scope.IsDisposed, Is.True);
                Assert.That(lease.IsDisposed, Is.True);
                Assert.That(
                    (await pending).Status,
                    Is.EqualTo(RegionReadinessStatus.Superseded));
                Assert.That(
                    (await lease.WaitUntilReadyAsync(revision)).Status,
                    Is.EqualTo(RegionReadinessStatus.Disposed));
                Assert.That(
                    (await regionRuntime.ShutdownAsync()).IsNone,
                    Is.True,
                    "Force and graceful shutdown callers must converge on one completed result.");

                await contentRuntime.ShutdownAsync();
            });

        [UnityTest]
        public IEnumerator DemandUpdateAndFinalReleaseEachDispatchOnce() =>
            UniTask.ToCoroutine(async () =>
            {
                CreateRuntime(
                    autoReady: true,
                    out ContentRuntime content,
                    out RegionRuntime runtime,
                    out RecordingTransitionSink sink);
                Assert.IsTrue(RegionId.TryCreate("world.castle", out RegionId region));
                Assert.IsTrue(RegionChunkId.TryCreate("keep", out RegionChunkId keep));
                sink.Configure(region, keep);
                RegionDemandScope scope = CreateScope(runtime, "player");
                try
                {
                    Assert.IsTrue(scope.TryDemand(
                        region, RepresentedCapabilities(), RegionCoverage.All,
                        out RegionDemandLease lease, out _, out CoCoDiagnostic diagnostic),
                        diagnostic.Message);
                    Assert.AreEqual(1, sink.RequestCount);
                    Assert.IsTrue(sink.LastResolution.HasDemand);
                    Assert.IsFalse(sink.LastResolution.GetChunkCapabilities(keep)
                        .Contains(RegionCapabilityId.Full));

                    Assert.IsTrue(lease.TryUpdate(
                        FullCapabilities(), RegionCoverage.All, out _, out diagnostic),
                        diagnostic.Message);
                    Assert.AreEqual(2, sink.RequestCount);
                    Assert.IsTrue(sink.LastResolution.GetChunkCapabilities(keep)
                        .Contains(RegionCapabilityId.Full));

                    lease.Dispose();
                    Assert.AreEqual(3, sink.RequestCount);
                    Assert.IsFalse(sink.LastResolution.HasDemand);
                }
                finally
                {
                    scope.Dispose();
                    await runtime.ShutdownAsync();
                    await content.ShutdownAsync();
                }
            });

        private static void CreateRuntime(
            bool autoReady,
            out ContentRuntime contentRuntime,
            out RegionRuntime regionRuntime,
            out RecordingTransitionSink sink)
        {
            RegionMainThreadGuard.CaptureCurrentThread();
            Assert.IsTrue(ContentRuntime.TryCreate(
                out contentRuntime,
                out CoCoDiagnostic diagnostic),
                diagnostic.Message);
            Assert.IsTrue(RegionRuntime.TryCreate(
                contentRuntime,
                out regionRuntime,
                out diagnostic),
                diagnostic.Message);
            sink = new RecordingTransitionSink(regionRuntime, autoReady);
            Assert.IsTrue(regionRuntime.TryAttachTransitionSink(
                sink,
                out diagnostic),
                diagnostic.Message);
        }

        private static RegionDemandScope CreateScope(
            RegionRuntime runtime,
            string owner)
        {
            Assert.IsTrue(RegionDemandOwnerId.TryCreate(
                owner,
                out RegionDemandOwnerId ownerId));
            Assert.IsTrue(runtime.TryCreateDemandScope(
                ownerId,
                out RegionDemandScope scope,
                out CoCoDiagnostic diagnostic),
                diagnostic.Message);
            return scope;
        }

        private static RegionDemandRuntimeSnapshot FindDemand(
            RegionRuntimeSnapshot snapshot,
            long leaseSequence)
        {
            for (int index = 0; index < snapshot.Demands.Count; index++)
            {
                if (snapshot.Demands[index].LeaseSequence == leaseSequence)
                {
                    return snapshot.Demands[index];
                }
            }

            Assert.Fail(
                "Expected Region Demand Lease " + leaseSequence + ".");
            return default;
        }

        private static bool HasDemand(
            RegionRuntimeSnapshot snapshot,
            long leaseSequence)
        {
            for (int index = 0; index < snapshot.Demands.Count; index++)
            {
                if (snapshot.Demands[index].LeaseSequence == leaseSequence)
                {
                    return true;
                }
            }

            return false;
        }

        private static RegionCapabilitySet RepresentedCapabilities()
        {
            Assert.IsTrue(RegionCapabilitySet.TryCreate(
                new[] { RegionCapabilityId.Represented },
                out RegionCapabilitySet capabilities));
            return capabilities;
        }

        private static RegionCapabilitySet BackgroundCapabilities()
        {
            Assert.IsTrue(RegionCapabilitySet.TryCreate(
                new[]
                {
                    RegionCapabilityId.Represented,
                    RegionCapabilityId.Background
                },
                out RegionCapabilitySet capabilities));
            return capabilities;
        }

        private static RegionCapabilitySet FullCapabilities()
        {
            Assert.IsTrue(RegionCapabilitySet.TryCreate(
                new[]
                {
                    RegionCapabilityId.Represented,
                    RegionCapabilityId.Background,
                    RegionCapabilityId.Enterable,
                    RegionCapabilityId.Full
                },
                out RegionCapabilitySet capabilities));
            return capabilities;
        }

        private sealed class RecordingTransitionSink :
            IRegionDemandTransitionSink
        {
            private readonly RegionRuntime runtime;
            private readonly bool autoReady;
            private RegionId regionId;
            private readonly HashSet<RegionChunkId> knownChunks =
                new HashSet<RegionChunkId>();

            internal RecordingTransitionSink(
                RegionRuntime runtime,
                bool autoReady)
            {
                this.runtime = runtime;
                this.autoReady = autoReady;
            }

            internal int RequestCount { get; private set; }
            internal RegionDemandResolution LastResolution { get; private set; }
            public bool IsInvokingParticipantCallback => false;

            internal void Configure(
                RegionId configuredRegionId,
                params RegionChunkId[] chunks)
            {
                regionId = configuredRegionId;
                knownChunks.Clear();
                for (int index = 0; index < chunks.Length; index++)
                {
                    knownChunks.Add(chunks[index]);
                }
            }

            public bool TryValidateDemand(
                RegionId requestedRegionId,
                RegionCapabilitySet capabilities,
                RegionCoverage coverage,
                out CoCoDiagnostic diagnostic)
            {
                if (requestedRegionId != regionId)
                {
                    diagnostic = RegionErrors.DemandConflict(
                        "Unknown Region.");
                    return false;
                }

                if (!coverage.CoversAll)
                {
                    for (int index = 0; index < coverage.Chunks.Count; index++)
                    {
                        if (!knownChunks.Contains(coverage.Chunks[index]))
                        {
                            diagnostic = RegionErrors.InvalidCoverage(
                                "Unknown Chunk.");
                            return false;
                        }
                    }
                }

                diagnostic = CoCoDiagnostic.None;
                return true;
            }

            public void RequestTransition(RegionDemandResolution resolution)
            {
                RequestCount++;
                LastResolution = resolution;
                if (autoReady)
                {
                    runtime.PublishTransitionProgress(
                        resolution.RegionId,
                        resolution.DesiredGeneration,
                        knownChunks,
                        0,
                        0,
                        false,
                        false,
                        false,
                        CoCoDiagnostic.None);
                    runtime.PublishTransitionReady(
                        resolution.RegionId,
                        resolution.DesiredGeneration);
                }
            }

            public bool TryAcceptRetry(
                RegionId requestedRegionId,
                RegionDemandResolution resolution,
                out CoCoDiagnostic diagnostic)
            {
                diagnostic = CoCoDiagnostic.None;
                return true;
            }

            public void StartAcceptedRetry(
                RegionId requestedRegionId,
                RegionDemandResolution resolution)
            {
                RequestTransition(resolution);
            }

            public UniTask<CoCoDiagnostic> ShutdownAsync() =>
                UniTask.FromResult(CoCoDiagnostic.None);

            public void ForceShutdown()
            {
            }
        }
    }
}
