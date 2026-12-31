using System;
using System.Threading;
using CoCoFlow.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;

// 参与者实现这些接口，将配置冻结为计划，再按区域切换请求创建、准备、提交和清理候选。
// 各阶段通过上下文取得片段解析等能力，并将失败原因交还切换流程。
namespace CoCoFlow.Map
{
    #region Public API
    public enum RegionParticipantCleanupReason
    {
        CandidateCancelled = 0,
        CandidateFailed = 1,
        Replaced = 2,
        Removed = 3,
        HostShutdown = 4
    }

    public interface IRegionParticipantPlan
    {
        string Fingerprint { get; }
    }

    /// <summary>
    /// Marks a frozen participant plan whose candidate behavior depends on the
    /// effective capability set supplied by the runtime.
    /// </summary>
    /// <remarks>
    /// Unmarked plans are reused while their structural fingerprint is stable.
    /// Marked plans are replaced when their effective capability set changes.
    /// </remarks>
    public interface IRegionCapabilitySensitivePlan :
        IRegionParticipantPlan
    {
    }

    public interface IRegionParticipantConfigFreezer
    {
        Type ConfigurationType { get; }
        Type PlanType { get; }

        bool TryFreeze(
            in RegionParticipantFreezeContext context,
            RegionParticipantConfig configuration,
            out IRegionParticipantPlan plan,
            out CoCoDiagnostic diagnostic);
    }
    #endregion

    #region Internal Logic
    /// <summary>
    /// Internal adapter contract for participants whose owned resources must be
    /// released before the Chunk's authoritative Content lease.
    /// </summary>
    internal interface IRegionRequiresOwningContentDependency
    {
    }

    internal interface IRegionContentMonitorSource
    {
        CoCoFlow.Content.ContentId ContentId { get; }
        long ContentScopeSequence { get; }
        long ContentLeaseSequence { get; }
    }
    #endregion

    #region Public API
    public interface IRegionParticipantFactory
    {
        Type CandidateType { get; }

        bool TryCreateCandidate(
            in RegionParticipantCreateContext context,
            IRegionParticipantPlan plan,
            out IRegionParticipantCandidate candidate,
            out CoCoDiagnostic diagnostic);
    }

    public interface IRegionParticipantCandidate
    {
        /// <summary>
        /// Prepares candidate-owned resources. Implementations must observe
        /// cancellation and must not retain or publish resources from a late
        /// continuation after cleanup or terminal cleanup has begun.
        /// </summary>
        UniTask<RegionParticipantPrepareResult> PrepareAsync(
            in RegionParticipantPrepareContext context,
            CancellationToken cancellationToken);

        bool TryCommit(
            in RegionParticipantCommitContext context,
            out CoCoDiagnostic diagnostic);

        UniTask<RegionParticipantCleanupResult> CleanupAsync(
            RegionParticipantCleanupReason reason,
            CancellationToken cancellationToken);
    }

    public interface IRegionParticipantTerminalCleanup
    {
        /// <summary>
        /// Atomically fences late asynchronous continuations and releases
        /// candidate-owned resources without throwing. Map may invoke this
        /// after its bounded shutdown wait while Prepare or Cleanup is still
        /// incomplete.
        /// </summary>
        void ForceCleanupNoFail();
    }
    #endregion

    #region Internal Logic
    internal interface IRegionParticipantTerminalCleanupInterrupt
    {
        void InterruptPendingCleanupForTerminalFallback();
    }
    #endregion

    #region Public API
    public interface IRegionFragmentResolver
    {
        bool TryResolveGameObject(
            string fragmentId,
            out GameObject gameObject,
            out CoCoDiagnostic diagnostic);
    }

    public readonly struct RegionParticipantFreezeContext
    {
        internal RegionParticipantFreezeContext(
            RegionPlanNodeId nodeId,
            RegionTierId tierId,
            RegionCapabilitySet capabilities,
            string fragmentId,
            RegionCompiledSceneReference sceneReference)
        {
            NodeId = nodeId;
            TierId = tierId;
            Capabilities = capabilities ?? RegionCapabilitySet.Empty;
            FragmentId = fragmentId ?? string.Empty;
            SceneReference = sceneReference;
        }

        public RegionPlanNodeId NodeId { get; }
        public RegionTierId TierId { get; }
        public RegionCapabilitySet Capabilities { get; }
        public string FragmentId { get; }
        public RegionCompiledSceneReference SceneReference { get; }
    }

    public readonly struct RegionParticipantCreateContext
    {
        internal RegionParticipantCreateContext(
            RegionPlanNodeId nodeId,
            RegionTierId tierId,
            RegionCapabilitySet capabilities,
            string fragmentId,
            IRegionFragmentResolver fragmentResolver)
        {
            NodeId = nodeId;
            TierId = tierId;
            Capabilities = capabilities ?? RegionCapabilitySet.Empty;
            FragmentId = fragmentId ?? string.Empty;
            FragmentResolver = fragmentResolver;
        }

        public RegionPlanNodeId NodeId { get; }
        public RegionTierId TierId { get; }
        public RegionCapabilitySet Capabilities { get; }
        public string FragmentId { get; }
        public IRegionFragmentResolver FragmentResolver { get; }
    }

    public readonly struct RegionParticipantPrepareContext
    {
        internal RegionParticipantPrepareContext(
            RegionPlanNodeId nodeId,
            RegionTierId tierId,
            RegionCapabilitySet capabilities,
            long transitionGeneration,
            IRegionFragmentResolver fragmentResolver)
        {
            NodeId = nodeId;
            TierId = tierId;
            Capabilities = capabilities ?? RegionCapabilitySet.Empty;
            TransitionGeneration = transitionGeneration;
            FragmentResolver = fragmentResolver;
        }

        public RegionPlanNodeId NodeId { get; }
        public RegionTierId TierId { get; }
        public RegionCapabilitySet Capabilities { get; }
        public long TransitionGeneration { get; }
        public IRegionFragmentResolver FragmentResolver { get; }
    }

    public readonly struct RegionParticipantCommitContext
    {
        internal RegionParticipantCommitContext(
            RegionPlanNodeId nodeId,
            RegionTierId tierId,
            RegionCapabilitySet capabilities,
            long transitionGeneration)
        {
            NodeId = nodeId;
            TierId = tierId;
            Capabilities = capabilities ?? RegionCapabilitySet.Empty;
            TransitionGeneration = transitionGeneration;
        }

        public RegionPlanNodeId NodeId { get; }
        public RegionTierId TierId { get; }
        public RegionCapabilitySet Capabilities { get; }
        public long TransitionGeneration { get; }
    }

    public readonly struct RegionParticipantPrepareResult
    {
        private RegionParticipantPrepareResult(
            bool succeeded,
            CoCoDiagnostic diagnostic)
        {
            Succeeded = succeeded;
            Diagnostic = diagnostic;
        }

        public bool Succeeded { get; }
        public CoCoDiagnostic Diagnostic { get; }

        public static RegionParticipantPrepareResult Success() =>
            new RegionParticipantPrepareResult(true, CoCoDiagnostic.None);

        public static RegionParticipantPrepareResult Failure(
            CoCoDiagnostic diagnostic) =>
            new RegionParticipantPrepareResult(false, diagnostic);
    }

    public readonly struct RegionParticipantCleanupResult
    {
        private RegionParticipantCleanupResult(
            bool succeeded,
            CoCoDiagnostic diagnostic)
        {
            Succeeded = succeeded;
            Diagnostic = diagnostic;
        }

        public bool Succeeded { get; }
        public CoCoDiagnostic Diagnostic { get; }

        public static RegionParticipantCleanupResult Success() =>
            new RegionParticipantCleanupResult(true, CoCoDiagnostic.None);

        public static RegionParticipantCleanupResult Failure(
            CoCoDiagnostic diagnostic) =>
            new RegionParticipantCleanupResult(false, diagnostic);
    }
    #endregion
}
