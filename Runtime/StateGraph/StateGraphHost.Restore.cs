using System;
using CoCoFlow.Core;

// 宿主在这里校验并应用历史预览、确认、取消和存档恢复请求，必要时根据已提交状态纠正场景。
namespace CoCoFlow.StateGraph
{
    public sealed partial class StateGraphHost
    {
        #region Internal Logic

        private bool TryRunTemporalOperation(
            TemporalOperation operation,
            int historyDepth,
            out CoCoDiagnostic diagnostic)
        {
            if (_isStarting || _isAdvancing || _isTemporalOperation ||
                _isPublishingCommittedEvents)
            {
                diagnostic = LifecycleError(
                    "Temporal control requires one idle Host boundary and cannot reenter project callbacks.");
                _lastDiagnostic = diagnostic;
                return false;
            }

            if (_temporal == null || _instance == null || _transaction == null)
            {
                diagnostic = LifecycleError(
                    "Temporal control requires one live StateGraph Host instance.");
                _lastDiagnostic = diagnostic;
                return false;
            }

            if (operation != TemporalOperation.Correct &&
                LatchPendingOverflow(out diagnostic))
            {
                _lastDiagnostic = diagnostic;
                return false;
            }

            AdvanceInputAuthorityRevision(clearStateInbox: false);
            bool succeeded;
            _isTemporalOperation = true;
            try
            {
                switch (operation)
                {
                    case TemporalOperation.Begin:
                        succeeded = TryBegin(_instance, out diagnostic);
                        break;
                    case TemporalOperation.Preview:
                        succeeded = TryPreview(
                            _instance,
                            historyDepth,
                            out diagnostic);
                        break;
                    case TemporalOperation.Confirm:
                        succeeded = TryConfirm(_instance, out diagnostic);
                        break;
                    case TemporalOperation.Cancel:
                        succeeded = TryCancel(_instance, out diagnostic);
                        break;
                    case TemporalOperation.Correct:
                        succeeded = TryCorrectWorld(
                            _instance,
                            _requiresWorldCorrection,
                            out diagnostic);
                        break;
                    default:
                        succeeded = false;
                        diagnostic = LifecycleError("Temporal operation is not defined.");
                        break;
                }

                if (succeeded)
                {
                    _events?.Invalidate();
                }
            }
            finally
            {
                _isTemporalOperation = false;
            }

            bool destroyRequested = _destroyRequested;
            if (destroyRequested)
            {
                _destroyRequested = false;
                _stopAfterPublish = false;
                _disposeAfterPublish = false;
                ForceDisposeHost();
                diagnostic = LifecycleError(
                    "Unity destruction cancelled the Temporal operation before publication.");
                succeeded = false;
            }

            _lastDiagnostic = diagnostic;
            return succeeded;
        }

        private bool TryImportPersistence(
            StateGraphInstance runtime,
            HostPersistenceFrameCodec codec,
            in StateGraphPersistenceEnvelope envelope,
            in ProjectionRestoreSource persistedSource,
            out CoCoDiagnostic diagnostic)
        {
            diagnostic = CoCoDiagnostic.None;
            if (_isDisposed ||
                runtime == null ||
                codec == null ||
                !envelope.IsValid ||
                !persistedSource.IsValid ||
                runtime.IsFaulted ||
                (runtime.Lifecycle != RuntimeLifecycleState.Running &&
                 runtime.Lifecycle != RuntimeLifecycleState.Suspended) ||
                _temporal.Mode == HostHistoryMode.Previewing)
            {
                diagnostic = TemporalLifecycleError(
                    "Persistence import requires one healthy Running or Suspended Host outside Temporal preview.");
                return false;
            }

            if (!HostPersistenceFrameCodec.TryCreateImportedTickFrame(
                    runtime.Clock,
                    envelope,
                    persistedSource,
                    out TickFrame importedTickFrame,
                    out diagnostic) ||
                !HostPersistenceFrameCodec.TryCreatePersistedSourceInfo(
                    envelope,
                    persistedSource,
                    out HostHistoryFrame persistedInfo,
                    out diagnostic))
            {
                return false;
            }

            _restore.Projection = ContextProjection.Durable;
            if (!_restore.IsLive || !_restore.TryAttachParticipant(0, out diagnostic))
            {
                if (diagnostic.IsNone)
                {
                    diagnostic = ConfigurationError(
                        "Persistence import requires its original live Restore Binding inside the Host boundary.");
                }

                return false;
            }

            if (!_transaction.TryPreparePersistenceRestore(
                    runtime,
                    codec.Projection,
                    envelope.DurablePayload,
                    importedTickFrame,
                    _restore.RetainedSlots,
                    _temporal.History,
                    out PreparedHostRestore preparedRestore,
                    out ContextRestoreReadView restoreSource,
                    out _,
                    out HostHistoryFrame targetAuthority,
                    out _,
                    out diagnostic))
            {
                _temporal.History?.CancelPreparedCapture();
                return false;
            }

            try
            {
                if (_restore.Participant != null &&
                    (!_restore.Participant.IsTemporalParticipantLive(this) ||
                     !_restore.Participant.TryPrepareAuthorityReset(
                         targetAuthority,
                         out diagnostic)))
                {
                    _restore.Participant.CancelPreparedAuthorityResetNoFail();
                    _temporal.History?.CancelPreparedCapture();
                    preparedRestore.Cancel();
                    if (!diagnostic.IsError)
                    {
                        diagnostic = HistoryError(
                            CoCoDiagnosticCode.CommitPreparationFailed,
                            "Temporal participant rejected the imported authority baseline.");
                    }

                    return false;
                }
            }
            catch (Exception)
            {
                _restore.Participant?.CancelPreparedAuthorityResetNoFail();
                _temporal.History?.CancelPreparedCapture();
                preparedRestore.Cancel();
                diagnostic = HistoryError(
                    CoCoDiagnosticCode.CommitPreparationFailed,
                    "Temporal participant authority reset threw before the Persistence authority barrier.");
                return false;
            }

            bool worldMayBeDirty = false;
            if (!_restore.TryApply(
                    HostRestoreKind.Confirm,
                    persistedInfo,
                    importedTickFrame,
                    restoreSource,
                    out worldMayBeDirty,
                    out diagnostic))
            {
                _restore.Participant?.CancelPreparedAuthorityResetNoFail();
                _temporal.History?.CancelPreparedCapture();
                preparedRestore.Cancel();
                if (worldMayBeDirty)
                {
                    LatchWorldCorrectionFault(diagnostic);
                }

                return false;
            }

            if (IsTemporalOperationCancellationRequested ||
                !preparedRestore.IsValid ||
                (_temporal.History != null && !_temporal.History.HasPreparedCapture) ||
                (_restore.Participant != null &&
                 !_restore.Participant.IsTemporalParticipantLive(this)) ||
                !_restore.IsLive)
            {
                _restore.Participant?.CancelPreparedAuthorityResetNoFail();
                _temporal.History?.CancelPreparedCapture();
                preparedRestore.Cancel();
                diagnostic = TemporalLifecycleError(
                    "Persistence import proof changed during Unity projection before authority publication.");
                if (worldMayBeDirty)
                {
                    LatchWorldCorrectionFault(diagnostic);
                }

                return false;
            }

            preparedRestore.CommitNoFail();
            _temporal.History?.PublishAuthorityResetNoFail();
            _restore.Participant?.CommitPreparedAuthorityResetNoFail();
            _temporal.FinishPreview();
            _restore.DrainParticipantCleanup();
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryBegin(
            StateGraphInstance runtime,
            out CoCoDiagnostic diagnostic)
        {
            if (!TryRequireHealthyRunning(runtime, HostHistoryMode.Ready, out diagnostic) ||
                _temporal.History == null ||
                _temporal.History.Count < 2)
            {
                if (diagnostic.IsNone)
                {
                    diagnostic = TemporalLifecycleError(
                        "Temporal preview requires at least current authority and one older committed entry.");
                }

                return false;
            }

            _restore.Projection = ContextProjection.Temporal;
            if (!TryRequireLiveBinding(out diagnostic))
            {
                return false;
            }

            if (_restore.Participant != null &&
                !_restore.Participant.TryBeginPreview(_temporal.History.Count, out diagnostic))
            {
                return false;
            }

            _temporal.TryBeginPreview();
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryPreview(
            StateGraphInstance runtime,
            int historyDepth,
            out CoCoDiagnostic diagnostic)
        {
            if (!TryRequireHealthyRunning(runtime, HostHistoryMode.Previewing, out diagnostic) ||
                _temporal.History == null ||
                historyDepth < 0 ||
                historyDepth >= _temporal.History.Count)
            {
                if (diagnostic.IsNone)
                {
                    diagnostic = HistoryError(
                        CoCoDiagnosticCode.InvalidRestoreMetadata,
                        "Temporal preview depth is outside the current bounded history.");
                }

                return false;
            }

            if (!TryRequireLiveBinding(out diagnostic))
            {
                if (_temporal.HasAppliedPreview)
                {
                    LatchWorldCorrectionFault(diagnostic);
                }

                return false;
            }

            bool applied;
            bool worldMayBeDirty;
            HostHistoryFrame previewInfo;
            if (historyDepth == 0)
            {
                ContextFrameReadView authority = _transaction.PreviousContext;
                previewInfo = HostHistoryFrame.From(_transaction.CurrentContext);
                if (_restore.Participant != null &&
                    !_restore.Participant.TryPrepareProjection(
                        HostRestoreKind.Preview,
                        historyDepth,
                        previewInfo,
                        previewInfo.TickFrame,
                        out diagnostic))
                {
                    return false;
                }

                applied = _restore.TryApply(
                    HostRestoreKind.Preview,
                    previewInfo,
                    previewInfo.TickFrame,
                    authority,
                    out worldMayBeDirty,
                    out diagnostic);
                _restore.Participant?.FinishProjectionNoFail(applied);
            }
            else
            {
                if (!_temporal.TrySelect(historyDepth, _restore.RetainedSlots, _transaction.CurrentContext.Buffer,
                        out TemporalSelection selection, out diagnostic))
                {
                    return false;
                }

                previewInfo = HostHistoryController.GetFrame(selection.Info);
                if (_restore.Participant != null &&
                    !_restore.Participant.TryPrepareProjection(
                        HostRestoreKind.Preview,
                        historyDepth,
                        previewInfo,
                        previewInfo.TickFrame,
                        out diagnostic))
                {
                    return false;
                }

                applied = _restore.TryApply(
                    HostRestoreKind.Preview,
                    previewInfo,
                    previewInfo.TickFrame,
                    selection.RestoreView,
                    out worldMayBeDirty,
                    out diagnostic);
                _restore.Participant?.FinishProjectionNoFail(applied);
            }

            if (!applied)
            {
                if (_temporal.HasAppliedPreview || worldMayBeDirty)
                {
                    LatchWorldCorrectionFault(diagnostic);
                }

                return false;
            }

            _temporal.AcceptProjection(historyDepth, previewInfo);
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryConfirm(
            StateGraphInstance runtime,
            out CoCoDiagnostic diagnostic)
        {
            if (!TryRequireHealthyRunning(runtime, HostHistoryMode.Previewing, out diagnostic) ||
                _temporal.History == null ||
                _temporal.PreviewDepth <= 0 ||
                _temporal.PreviewDepth >= _temporal.History.Count)
            {
                if (diagnostic.IsNone)
                {
                    diagnostic = TemporalLifecycleError(
                        "Temporal Confirm requires one successfully previewed historical depth greater than zero.");
                }

                return false;
            }

            if (!TryRequireLiveBinding(out diagnostic))
            {
                LatchWorldCorrectionFault(diagnostic);
                return false;
            }

            if (!_temporal.TrySelect(_temporal.PreviewDepth, _restore.RetainedSlots, _transaction.CurrentContext.Buffer,
                    out TemporalSelection selection, out diagnostic))
            {
                return false;
            }

            if (!HostHistoryController.TryCreateResumedTickFrame(
                    runtime.Clock.TimelineEpoch, runtime.Clock.ExecutionSequence,
                    selection.Info,
                    out TickFrame resumedTickFrame,
                    out diagnostic) ||
                !_transaction.TryPrepareTemporalRestore(
                    runtime,
                    _temporal.History,
                    selection,
                    _restore.RetainedSlots,
                    resumedTickFrame,
                    out PreparedHostRestore preparedRestore,
                    out ContextRestoreReadView restoreSource,
                    out _,
                    out diagnostic))
            {
                _temporal.History.CancelPreparedCapture();
                return false;
            }

            HostHistoryFrame sourceInfo = HostHistoryController.GetFrame(selection.Info);
            if (_restore.Participant != null &&
                (!_restore.Participant.TryPrepareBranchCapture(
                     _temporal.PreviewDepth,
                     sourceInfo,
                     out diagnostic) ||
                 !_restore.Participant.TryPrepareProjection(
                     HostRestoreKind.Confirm,
                     _temporal.PreviewDepth,
                     sourceInfo,
                     resumedTickFrame,
                     out diagnostic)))
            {
                _restore.Participant.CancelPreparedCaptureNoFail();
                preparedRestore.Cancel();
                _temporal.History.CancelPreparedCapture();
                return false;
            }

            bool applied = _restore.TryApply(
                HostRestoreKind.Confirm,
                sourceInfo,
                resumedTickFrame,
                restoreSource,
                out _,
                out diagnostic);
            _restore.Participant?.FinishProjectionNoFail(applied);
            if (!applied)
            {
                _restore.Participant?.CancelPreparedCaptureNoFail();
                preparedRestore.Cancel();
                _temporal.History.CancelPreparedCapture();
                LatchWorldCorrectionFault(diagnostic);
                return false;
            }

            if (IsTemporalOperationCancellationRequested ||
                !preparedRestore.IsValid ||
                !_temporal.History.HasPreparedCapture)
            {
                _restore.Participant?.CancelPreparedCaptureNoFail();
                preparedRestore.Cancel();
                _temporal.History.CancelPreparedCapture();
                diagnostic = TemporalLifecycleError(
                    "Temporal restore proof changed during Unity projection before authority publication.");
                LatchWorldCorrectionFault(diagnostic);
                return false;
            }

            preparedRestore.CommitNoFail();
            _temporal.History.PublishBranchCaptureNoFail();
            _restore.Participant?.PublishBranchCaptureNoFail();
            _restore.Participant?.CompletePreviewNoFail(HostRestoreKind.Confirm);
            _temporal.FinishPreview();
            if (_temporal.History != null) _restore.DrainParticipantCleanup();
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryCancel(
            StateGraphInstance runtime,
            out CoCoDiagnostic diagnostic)
        {
            if (!TryRequireHealthyRunning(runtime, HostHistoryMode.Previewing, out diagnostic))
            {
                return false;
            }

            if (_temporal.HasAppliedPreview &&
                !TryRequireLiveBinding(out diagnostic))
            {
                LatchWorldCorrectionFault(diagnostic);
                return false;
            }

            HostHistoryFrame current = HostHistoryFrame.From(_transaction.CurrentContext);
            if (_temporal.HasAppliedPreview)
            {
                ContextFrameReadView authority = _transaction.PreviousContext;
                if (_restore.Participant != null &&
                    !_restore.Participant.TryPrepareProjection(
                        HostRestoreKind.Cancel,
                        0,
                        current,
                        current.TickFrame,
                        out diagnostic))
                {
                    return false;
                }

                bool applied = _restore.TryApply(
                        HostRestoreKind.Cancel,
                        current,
                        current.TickFrame,
                        authority,
                        out _,
                        out diagnostic);
                _restore.Participant?.FinishProjectionNoFail(applied);
                if (!applied)
                {
                    LatchWorldCorrectionFault(diagnostic);
                    return false;
                }
            }

            _restore.Participant?.CompletePreviewNoFail(HostRestoreKind.Cancel);
            _temporal.FinishPreview();
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryCorrectWorld(
            StateGraphInstance runtime,
            bool requiresWorldCorrection,
            out CoCoDiagnostic diagnostic)
        {
            if (_isDisposed ||
                runtime == null ||
                !requiresWorldCorrection ||
                !runtime.IsFaulted ||
                (runtime.Lifecycle != RuntimeLifecycleState.Running &&
                 runtime.Lifecycle != RuntimeLifecycleState.Suspended))
            {
                diagnostic = TemporalLifecycleError(
                    "World correction requires one live faulted Host with an explicit correction requirement.");
                return false;
            }

            if (!TryRequireLiveBinding(out diagnostic))
            {
                return false;
            }

            if (!_restore.Projection.HasValue && !_restore.OperatorsLive(requireCoverage: true))
            {
                diagnostic = BindingError("Tick fault correction requires enabled recovery for every bound Operator.");
                return false;
            }

            if (!runtime.TryPrepareTemporalRecovery(
                    out PreparedTemporalRecovery recovery,
                    out diagnostic))
            {
                return false;
            }

            ContextFrameReadView authority = _transaction.PreviousContext;
            HostHistoryFrame current = HostHistoryFrame.From(_transaction.CurrentContext);
            if (_restore.Participant != null &&
                !_restore.Participant.TryPrepareProjection(
                    HostRestoreKind.Correction,
                    0,
                    current,
                    current.TickFrame,
                    out diagnostic))
            {
                recovery.Cancel();
                return false;
            }

            bool applied = _restore.TryApply(
                HostRestoreKind.Correction,
                current,
                current.TickFrame,
                authority,
                out _,
                out diagnostic);
            _restore.Participant?.FinishProjectionNoFail(applied);
            if (!applied)
            {
                recovery.Cancel();
                return false;
            }

            if (IsTemporalOperationCancellationRequested ||
                !recovery.IsValid)
            {
                recovery.Cancel();
                diagnostic = TemporalLifecycleError(
                    "World correction proof changed during Unity projection.");
                return false;
            }

            recovery.CompleteNoFail();
            ClearWorldCorrectionRequirementNoFail();
            _restore.Participant?.CompletePreviewNoFail(
                HostRestoreKind.Correction);
            _temporal.FinishPreview();
            if (_temporal.History != null) _restore.DrainParticipantCleanup();
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        #endregion
    }
}
