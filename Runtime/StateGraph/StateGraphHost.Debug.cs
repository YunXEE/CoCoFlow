using System;
using CoCoFlow.Core;

// 调试器仅在宿主空闲的提交边界复制状态，先核对图、时钟和 Context 是否对应同一次提交。
// 本分部还提供历史和存档帧的调试读取，以及健康宿主挂起时的单步入口。
namespace CoCoFlow.StateGraph
{
    public sealed partial class StateGraphHost
    {
        #region Internal Logic

        internal bool TryCaptureDebugSnapshot(
            out HostDebugSnapshot snapshot,
            out CoCoDiagnostic diagnostic)
        {
            snapshot = null;
            if (_instance == null ||
                _transaction == null ||
                _isStarting ||
                _isAdvancing ||
                _isTemporalOperation ||
                _isPublishingCommittedEvents ||
                (_temporal != null && _temporal.Mode == HostHistoryMode.Previewing))
            {
                diagnostic = LifecycleError(
                    "Debugger snapshot capture requires one live idle committed Host boundary.");
                return false;
            }

            if (!_instance.TryCaptureCommittedDebugState(
                    out StateGraphCommittedDebugState graphState,
                    out diagnostic) ||
                !_transaction.TryCaptureCommittedDebugState(
                    out ContextFrame context,
                    out diagnostic))
            {
                return false;
            }

            if (context.IsAlive)
            {
                StateFlowFrameHeader header = context.Header;
                TickFrame tickFrame = header.TickFrame;
                if (!header.IsValid ||
                    header.Identity.GraphInstanceId != graphState.GraphInstanceId ||
                    tickFrame.TimelineId != graphState.TimelineId ||
                    tickFrame.ClockDomainId != graphState.ClockDomainId ||
                    tickFrame.TimelineEpoch != graphState.TimelineEpoch ||
                    tickFrame.Tick != graphState.Tick ||
                    tickFrame.ExecutionSequence != graphState.ExecutionSequence ||
                    !tickFrame.TimelinePosition.Seconds.Equals(graphState.Seconds))
                {
                    diagnostic = LifecycleError(
                        "Committed Graph, Clock, and Context identities were not one atomic debugger boundary.");
                    return false;
                }
            }

            snapshot = HostDebugSnapshot.CopyFrom(
                graphState,
                _instance.Lifecycle,
                _instance.Fault,
                _requiresWorldCorrection,
                _lastDiagnostic,
                context);
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

#if UNITY_EDITOR
        /// <summary>
        /// Captures one immutable committed debugger snapshot together with a
        /// logical-depth copy of the Temporal ring metadata. No retained
        /// payload or mutable Context handle crosses this boundary.
        /// </summary>
        internal bool TryCaptureTemporalDebugSnapshot(
            out HostHistoryDebugSnapshot snapshot,
            out CoCoDiagnostic diagnostic)
        {
            snapshot = null;
            if (!TryCaptureDebugSnapshot(
                    out HostDebugSnapshot current,
                    out diagnostic))
            {
                return false;
            }

            int capacity = _temporal?.History?.Capacity ?? 0;
            HostHistoryFrame[] frames;
            if (_temporal == null)
            {
                capacity = temporalHistoryCapacity < 0
                    ? 0
                    : temporalHistoryCapacity;
                frames = Array.Empty<HostHistoryFrame>();
            }
            else if (!_temporal.TryCopyFrames(out frames))
            {
                diagnostic = LifecycleError(
                    "Temporal debugger metadata changed outside one committed Host boundary.");
                return false;
            }

            if (frames.Length > 0 &&
                (current.ContextHeader.Identity.GraphInstanceId !=
                 frames[0].GraphInstanceId ||
                 current.ContextHeader.TickFrame != frames[0].TickFrame ||
                 current.ContextRevision != frames[0].Revision))
            {
                diagnostic = LifecycleError(
                    "Current Context and Temporal ring head were not one atomic debugger boundary.");
                return false;
            }

            snapshot = new HostHistoryDebugSnapshot(
                current,
                capacity,
                frames);
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        /// <summary>
        /// Validates and decodes only the source-frame metadata in an existing
        /// persistence payload. It never imports the payload and never updates
        /// Host diagnostics or lifecycle state.
        /// </summary>
        internal bool TryDecodePersistenceDebugFrame(
            byte[] payload,
            out HostHistoryFrame frame,
            out CoCoDiagnostic diagnostic)
        {
            frame = default;
            if (payload == null ||
                payload.Length == 0 ||
                _instance == null ||
                _bindings == null ||
                _isStarting ||
                _isAdvancing ||
                _isTemporalOperation ||
                _isPublishingCommittedEvents)
            {
                diagnostic = LifecycleError(
                    "Persistence debugger decoding requires one live idle Host and one existing payload.");
                return false;
            }

            try
            {
                return HostPersistenceFrameCodec.TryCreate(
                           _instance.Graph.GraphId,
                           _bindings.ContextLayout,
                           _bindings.ContextCodecs,
                           out HostPersistenceFrameCodec codec,
                           out diagnostic) &&
                       codec.TryDecode(
                           payload,
                           out StateGraphPersistenceEnvelope envelope,
                           out ProjectionRestoreSource source,
                           out diagnostic) &&
                       HostPersistenceFrameCodec.TryCreatePersistedSourceInfo(
                           envelope,
                           source,
                           out frame,
                           out diagnostic);
            }
            catch (Exception)
            {
                frame = default;
                diagnostic = CoCoDiagnostic.Error(
                    CoCoDiagnosticDomain.Restore,
                    CoCoDiagnosticCode.InvalidRestoreMetadata,
                    "Persistence debugger decoding rejected an unreadable payload.");
                return false;
            }
        }
#endif

        internal bool TryDebugStepWhileSuspended(
            double deltaTime,
            out CoCoDiagnostic diagnostic)
        {
            if (_instance == null ||
                _transaction == null ||
                _instance.Lifecycle != RuntimeLifecycleState.Suspended ||
                _instance.IsFaulted ||
                !IsPositiveFinite(deltaTime) ||
                _isStarting ||
                _isAdvancing ||
                _isTemporalOperation ||
                _isPublishingCommittedEvents ||
                (_temporal != null && _temporal.Mode == HostHistoryMode.Previewing) ||
                _requiresWorldCorrection)
            {
                diagnostic = LifecycleError(
                    "Debug Step requires one healthy idle Suspended Host and a positive finite DeltaTime.");
                _lastDiagnostic = diagnostic;
                return false;
            }

            if (LatchPendingOverflow(out diagnostic))
            {
                _lastDiagnostic = diagnostic;
                return false;
            }

            _isAdvancing = true;
            try
            {
                if (!TryResumeCore(false, out diagnostic))
                {
                    _lastDiagnostic = diagnostic;
                    return false;
                }

                bool advanced = TryAdvanceCore(deltaTime, out diagnostic);
                CoCoDiagnostic advanceDiagnostic = diagnostic;
                bool canReturnToSuspended =
                    _instance != null &&
                    _instance.Lifecycle == RuntimeLifecycleState.Running &&
                    !_instance.IsFaulted &&
                    !_destroyRequested &&
                    !_stopAfterPublish &&
                    !_disposeAfterPublish &&
                    !_requiresWorldCorrection;
                if (!canReturnToSuspended)
                {
                    if (advanced)
                    {
                        diagnostic = LifecycleError(
                            "Debug Step committed, but deferred lifecycle or fault handling prevented a healthy Suspended return.");
                        _lastDiagnostic = diagnostic;
                    }

                    return false;
                }

                if (!TrySuspendCore(true, out CoCoDiagnostic suspendDiagnostic))
                {
                    if (!_instance.IsFaulted)
                    {
                        CoCoDiagnostic synchronizationFailure = suspendDiagnostic.IsError
                            ? suspendDiagnostic
                            : LifecycleError(
                                "Debug Step could not synchronize Runtime back to Suspended.");
                        _instance.TryLatchExternalFault(synchronizationFailure);
                    }

                    diagnostic = _instance.IsFaulted
                        ? _instance.Fault.Diagnostic
                        : suspendDiagnostic;
                    _lastDiagnostic = diagnostic;
                    return false;
                }

                if (!advanced)
                {
                    diagnostic = advanceDiagnostic;
                    _lastDiagnostic = diagnostic;
                    return false;
                }

                diagnostic = CoCoDiagnostic.None;
                _lastDiagnostic = diagnostic;
                return true;
            }
            finally
            {
                EndAdvance();
            }
        }

        #endregion
    }
}
