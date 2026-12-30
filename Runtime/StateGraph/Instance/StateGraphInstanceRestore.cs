using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;

// 恢复时先校验并重建各层候选，应用或取消时同步处理实例时钟。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal sealed partial class StateGraphInstance
    {
        internal bool TryValidateRestore(
            IStateGraphContextRuntime contextRuntime,
            ContextRestoreReadView source,
            in TickFrame resumedTickFrame,
            out CoCoDiagnostic diagnostic)
        {
            return TryValidateRestoreCore(
                contextRuntime,
                source,
                resumedTickFrame,
                out _,
                out diagnostic);
        }

        internal bool TryPrepareRestore(
            IStateGraphContextRuntime contextRuntime,
            ContextRestoreReadView source,
            in TickFrame resumedTickFrame,
            out PreparedGraphRestore preparedRestore,
            out CoCoDiagnostic diagnostic)
        {
            preparedRestore = default;
            if (!TryValidateRestoreCore(
                    contextRuntime,
                    source,
                    resumedTickFrame,
                    out ulong nextActivationValue,
                    out diagnostic) ||
                !_clock.TryPrepareRestore(
                    _transitionHandleOwner,
                    resumedTickFrame,
                    out PreparedInstanceClockRestore preparedClock,
                    out diagnostic))
            {
                return false;
            }

            bool preparedStates = false;
            try
            {
                int orderedStateIndex = 0;
                for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
                {
                    LayerRuntime layer = _layers[layerIndex];
                    int activeLeafIndex = -1;
                    int activeLeafCount = 0;
                    for (int stateIndex = 0; stateIndex < layer.States.Length; stateIndex++)
                    {
                        StateRuntime state = layer.States[stateIndex];
                        if (!contextRuntime.TryPrepareStateRestore(
                                orderedStateIndex++,
                                source,
                                state.CandidateMemory,
                                out StateGraphRestoreState restoreState,
                                out diagnostic) ||
                            !restoreState.IsValid ||
                            restoreState.LayerId != layer.Compiled.LayerId ||
                            restoreState.StateId != state.Compiled.StateId ||
                            !state.TryPrepareRestoreCandidate(restoreState))
                        {
                            if (!diagnostic.IsError)
                            {
                                diagnostic = RestoreError(
                                    "A Graph State restore record or prepared StateActivationMemory is inconsistent.");
                            }

                            preparedClock.Cancel();
                            return false;
                        }

                        if (restoreState.IsOnActivePath && state.Compiled.IsLeaf)
                        {
                            activeLeafIndex = stateIndex;
                            activeLeafCount++;
                        }
                    }

                    if (activeLeafCount != 1 ||
                        !TryPrepareRestoredLayer(layer, activeLeafIndex, out diagnostic))
                    {
                        preparedClock.Cancel();
                        return false;
                    }
                }

                if (!TryValidateCommittedMemoryIntegrity(null, out diagnostic))
                {
                    preparedClock.Cancel();
                    return false;
                }

                _candidateNextActivationValue = nextActivationValue;
                _restoreGeneration = _restoreGeneration == ulong.MaxValue
                    ? 1UL
                    : _restoreGeneration + 1UL;
                _activeRestoreToken = _restoreGeneration;
                _preparedClockRestore = preparedClock;
                preparedRestore = new PreparedGraphRestore(
                    this,
                    _activeRestoreToken,
                    resumedTickFrame);
                preparedStates = true;
                diagnostic = CoCoDiagnostic.None;
                return true;
            }
            catch (Exception)
            {
                diagnostic = RestoreError(
                    "Graph restore preparation threw while rebuilding candidate StateActivationMemory.");
                return false;
            }
            finally
            {
                if (!preparedStates)
                {
                    preparedClock.Cancel();
                }
            }
        }

        internal bool IsPreparedRestoreTokenCurrent(ulong token) =>
            token != 0UL &&
            token == _activeRestoreToken &&
            _preparedClockRestore.IsValid;

        internal void ApplyPreparedRestoreNoFail()
        {
            for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
            {
                LayerRuntime layer = _layers[layerIndex];
                for (int stateIndex = 0; stateIndex < layer.States.Length; stateIndex++)
                {
                    layer.States[stateIndex].CommitCandidate();
                }

                layer.CommittedLeafIndex = layer.CandidateLeafIndex;
                layer.CommittedEnterStartDepth = layer.CandidateEnterStartDepth;
                layer.CommittedWinnerTransitionId = default;
            }

            _nextActivationValue = _candidateNextActivationValue;
            _preparedClockRestore.ApplyNoFail();
            _preparedClockRestore = default;
            _activeRestoreToken = 0UL;
        }

        internal bool CancelPreparedRestore(ulong token)
        {
            if (!IsPreparedRestoreTokenCurrent(token))
            {
                return false;
            }

            _preparedClockRestore.Cancel();
            _preparedClockRestore = default;
            _activeRestoreToken = 0UL;
            return true;
        }

        private bool TryValidateRestoreCore(
            IStateGraphContextRuntime contextRuntime,
            ContextRestoreReadView source,
            in TickFrame resumedTickFrame,
            out ulong nextActivationValue,
            out CoCoDiagnostic diagnostic)
        {
            nextActivationValue = 0UL;
            if (contextRuntime == null ||
                (_lifecycle != RuntimeLifecycleState.Running &&
                 _lifecycle != RuntimeLifecycleState.Suspended) ||
                HasStagedStep ||
                HasPreparedRestore ||
                _isExecutingStep ||
                _disposeRequested ||
                _isDisposed ||
                !source.IsValid ||
                source.Header.Identity.GraphInstanceId != _graphInstanceId)
            {
                diagnostic = RestoreError(
                    "Graph restore validation requires one idle Runtime at a resolved Tick boundary and an alive frame from the same GraphInstance.");
                return false;
            }

            if (!_clock.TryValidateRestore(
                    _transitionHandleOwner,
                    resumedTickFrame,
                    out diagnostic) ||
                !contextRuntime.TryValidateRestore(
                    source,
                    out nextActivationValue,
                    out diagnostic) ||
                nextActivationValue == 0UL ||
                nextActivationValue == ulong.MaxValue)
            {
                if (!diagnostic.IsError)
                {
                    diagnostic = RestoreError(
                        "Graph Context records cannot rebuild a complete restore candidate.");
                }

                return false;
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        internal bool TryPrepareTemporalRecovery(
            out PreparedTemporalRecovery prepared,
            out CoCoDiagnostic diagnostic)
        {
            prepared = default;
            if (!_fault.IsFaulted ||
                (_lifecycle != RuntimeLifecycleState.Running &&
                 _lifecycle != RuntimeLifecycleState.Suspended) ||
                HasStagedStep ||
                HasPreparedRestore ||
                _isExecutingStep ||
                _disposeRequested ||
                _isDisposed ||
                _activeTemporalRecoveryToken != 0UL ||
                _temporalRecoveryGeneration == ulong.MaxValue)
            {
                diagnostic = RestoreError(
                    "Temporal Fault recovery requires one faulted, idle Runtime boundary.");
                return false;
            }

            _activeTemporalRecoveryToken = ++_temporalRecoveryGeneration;
            prepared = new PreparedTemporalRecovery(
                this,
                _activeTemporalRecoveryToken);
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        internal bool IsTemporalRecoveryTokenCurrent(ulong token) =>
            !_isDisposed &&
            _fault.IsFaulted &&
            token != 0UL &&
            token == _activeTemporalRecoveryToken;

        internal void CompleteTemporalRecoveryNoFail(ulong token)
        {
            if (!IsTemporalRecoveryTokenCurrent(token))
            {
                return;
            }

            _fault = default;
            _activeTemporalRecoveryToken = 0UL;
        }

        internal bool CancelTemporalRecovery(ulong token)
        {
            if (!IsTemporalRecoveryTokenCurrent(token))
            {
                return false;
            }

            _activeTemporalRecoveryToken = 0UL;
            return true;
        }

        private static bool TryPrepareRestoredLayer(
            LayerRuntime layer,
            int activeLeafIndex,
            out CoCoDiagnostic diagnostic)
        {
            IReadOnlyList<int> path =
                layer.Compiled.States[activeLeafIndex].RootPathStateIndices;
            int activeCount = 0;
            int enterPendingStart = -1;
            for (int stateIndex = 0; stateIndex < layer.States.Length; stateIndex++)
            {
                StateRuntime state = layer.States[stateIndex];
                int pathDepth = FindPathDepth(path, stateIndex);
                bool expectedActive = pathDepth >= 0;
                if (state.Compiled.IsAnyState && !state.CandidateActivationId.IsValid)
                {
                    diagnostic = RestoreError("Restored AnyState requires its persistent activation identity.");
                    return false;
                }

                if (state.RestoreIsOnActivePath != expectedActive ||
                    state.RestoreEnterPending && !expectedActive)
                {
                    diagnostic = RestoreError(
                        "Restored Graph active markers do not form one compiled Root-to-Leaf path.");
                    return false;
                }

                if (!expectedActive)
                {
                    continue;
                }

                activeCount++;
                if (state.RestoreEnterPending)
                {
                    if (enterPendingStart < 0)
                    {
                        enterPendingStart = pathDepth;
                    }
                }
                else if (enterPendingStart >= 0)
                {
                    diagnostic = RestoreError(
                        "Restored EnterPending markers must be one active-path suffix.");
                    return false;
                }
            }

            if (activeCount != path.Count)
            {
                diagnostic = RestoreError(
                    "Restored Graph active markers do not cover the exact compiled path.");
                return false;
            }

            layer.CandidateLeafIndex = activeLeafIndex;
            layer.CandidateEnterStartDepth = enterPendingStart;
            layer.CandidateWinnerTransitionId = default;
            Array.Clear(
                layer.CandidateAcceptedTransitions,
                0,
                layer.CandidateAcceptedTransitions.Length);
            diagnostic = CoCoDiagnostic.None;
            return true;
        }
    }

    #endregion
}
