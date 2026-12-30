using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;

// 每拍按层执行状态回调、选出胜出边，再由 Host 采集候选状态。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal sealed partial class StateGraphInstance
    {
        bool IStateTransitionRequests.TryGetStateLogicType(
            StateId stateId,
            out Type logicType)
        {
            for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
            {
                IReadOnlyList<CompiledState> states =
                    _layers[layerIndex].Compiled.States;
                for (int stateIndex = 0; stateIndex < states.Count; stateIndex++)
                {
                    if (states[stateIndex].StateId == stateId)
                    {
                        logicType = states[stateIndex].Descriptor.LogicType;
                        return logicType != null;
                    }
                }
            }

            logicType = null;
            return false;
        }

        public bool TryPreviewNextTick(
            double deltaTime,
            double instanceTimeScale,
            out TickFrame tickFrame,
            out CoCoDiagnostic diagnostic)
        {
            if (_lifecycle != RuntimeLifecycleState.Running ||
                IsFaulted ||
                HasStagedStep ||
                HasPreparedRestore ||
                _isExecutingStep ||
                _disposeRequested)
            {
                tickFrame = default;
                diagnostic = LifecycleError("Only a healthy Running Runtime can preview its next resolved Tick.");
                return false;
            }

            return _clock.TryPreviewNext(
                _transitionHandleOwner,
                deltaTime,
                instanceTimeScale,
                out tickFrame,
                out diagnostic);
        }

        internal bool TryStageStep(
            in TickFrame tickFrame,
            IIntentFrame intents,
            in ContextFrameReadView previousContext,
            out StagedGraphStep stagedStep,
            out CoCoDiagnostic diagnostic)
        {
            stagedStep = default;
            if (_lifecycle != RuntimeLifecycleState.Running ||
                IsFaulted ||
                HasStagedStep ||
                HasPreparedRestore ||
                _isExecutingStep ||
                _disposeRequested)
            {
                diagnostic = LifecycleError("Only a healthy Running Runtime with no unresolved Tick can Step.");
                return false;
            }

            if (!ValidateIntentFrame(tickFrame, intents, out diagnostic) ||
                !_clock.TryStage(_transitionHandleOwner, tickFrame))
            {
                if (diagnostic.IsNone)
                {
                    diagnostic = LifecycleError("TickFrame is not the next candidate produced by this Runtime Clock.");
                }

                return false;
            }

            _isExecutingStep = true;
            if (!TryPrepareCandidateState(out diagnostic) || _disposeRequested || IsFaulted)
            {
                if (_disposeRequested)
                {
                    diagnostic = LifecycleError("Dispose was requested while preparing the candidate Tick.");
                }
                else if (IsFaulted)
                {
                    diagnostic = _fault.Diagnostic;
                }

                EndFailedStep(tickFrame, false, diagnostic);
                return false;
            }

            if (!_operationFrame.TryBegin(
                    _transitionHandleOwner,
                    tickFrame,
                    out _operationWriter))
            {
                diagnostic = OperationError(
                    CoCoDiagnosticCode.CommitPreparationFailed,
                    "OperationFrame could not begin the candidate Tick.");
                EndFailedStep(tickFrame, false, diagnostic);
                return false;
            }

            bool callbacksSucceeded;
            try
            {
                callbacksSucceeded = ExecuteLayers(tickFrame, intents, previousContext, out diagnostic);
            }
            catch (Exception)
            {
                callbacksSucceeded = false;
                diagnostic = StateError("State execution threw while staging the Tick.");
            }
            finally
            {
                _acceptsTransitionRequests = false;
                _executingLayerIndex = -1;
                _executingStateIndex = -1;
            }

            if (!callbacksSucceeded)
            {
                EndFailedStep(tickFrame, true, diagnostic);
                return false;
            }

            if (!TryValidateCandidateMemory(out diagnostic) || _disposeRequested || IsFaulted)
            {
                if (_disposeRequested)
                {
                    diagnostic = LifecycleError("Dispose was requested while validating the candidate Tick.");
                }
                else if (IsFaulted)
                {
                    diagnostic = _fault.Diagnostic;
                }

                EndFailedStep(tickFrame, true, diagnostic);
                return false;
            }

            if (!_operationWriter.TryFinalize(out _finalizedOperationFrame))
            {
                diagnostic = OperationError(
                    CoCoDiagnosticCode.CommitPreparationFailed,
                    "OperationFrame finalization failed; the candidate Tick was cancelled.");
                EndFailedStep(tickFrame, true, diagnostic);
                return false;
            }

            _stagedTickFrame = tickFrame;
            _stageGeneration = _stageGeneration == ulong.MaxValue ? 1UL : _stageGeneration + 1UL;
            _activeStageToken = _stageGeneration;
            stagedStep = new StagedGraphStep(
                this,
                _activeStageToken,
                tickFrame,
                _finalizedOperationFrame);
            _isExecutingStep = false;
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        bool IStateTransitionRequests.TryRequestTransition(TransitionHandle handle, StateId stateId)
        {
            if (!_acceptsTransitionRequests ||
                _executingLayerIndex < 0 ||
                _executingStateIndex < 0 ||
                !handle.IsOwnedBy(_transitionHandleOwner) ||
                handle.LayerIndex != _executingLayerIndex ||
                handle.SourceStateId != stateId)
            {
                return false;
            }

            LayerRuntime layer = _layers[_executingLayerIndex];
            if ((_executingStateIndex != layer.CommittedLeafIndex &&
                 _executingStateIndex != layer.Compiled.AnyStateIndex) ||
                handle.TransitionIndex < 0 ||
                handle.TransitionIndex >= layer.Compiled.Transitions.Count ||
                layer.Compiled.Transitions[handle.TransitionIndex].SourceStateIndex != _executingStateIndex)
            {
                return false;
            }

            _requestedTransitionsScratch[handle.TransitionIndex] = true;
            return true;
        }

        internal bool TryCaptureGraphContext(
            IStateGraphContextRuntime contextRuntime,
            in StagedGraphStep stagedStep,
            ContextFrameReadView previousContext,
            in PreparedContextCommit preparedContext,
            ulong transactionToken,
            out CoCoDiagnostic diagnostic)
        {
            diagnostic = CoCoDiagnostic.None;
            if (contextRuntime == null || !Owns(stagedStep) ||
                !contextRuntime.TryBeginGraphCapture(
                    stagedStep,
                    previousContext,
                    preparedContext,
                    transactionToken,
                    out diagnostic))
            {
                if (!diagnostic.IsError)
                {
                    diagnostic = Error(
                        CoCoDiagnosticDomain.Context,
                        CoCoDiagnosticCode.ContextCaptureFailed,
                        "Staged Graph authority could not begin Context capture.");
                }

                return false;
            }

            int orderedStateIndex = 0;
            for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
            {
                LayerRuntime layer = _layers[layerIndex];
                IReadOnlyList<int> path =
                    layer.Compiled.States[layer.CandidateLeafIndex].RootPathStateIndices;
                for (int stateIndex = 0; stateIndex < layer.States.Length; stateIndex++)
                {
                    StateRuntime state = layer.States[stateIndex];
                    int pathDepth = FindPathDepth(path, stateIndex);
                    bool isOnActivePath = pathDepth >= 0;
                    bool enterPending = isOnActivePath &&
                                        layer.CandidateEnterStartDepth >= 0 &&
                                        pathDepth >= layer.CandidateEnterStartDepth;
                    if (!contextRuntime.TryCaptureState(
                            orderedStateIndex++,
                            state.CandidateMemory,
                            isOnActivePath,
                            state.CandidateActivationId,
                            state.CandidateLocalSeconds,
                            state.CandidateActionProgress,
                            enterPending,
                            state.CandidateMemoryFingerprint,
                            out diagnostic))
                    {
                        contextRuntime.CancelCapture();
                        return false;
                    }
                }
            }

            if (!TryValidateStagedMemoryIntegrity(out diagnostic))
            {
                contextRuntime.CancelCapture();
                return false;
            }

            return contextRuntime.TryCompleteGraphCapture(out diagnostic);
        }

        private bool ExecuteLayers(
            in TickFrame tickFrame,
            IIntentFrame intents,
            in ContextFrameReadView previousContext,
            out CoCoDiagnostic diagnostic)
        {
            for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
            {
                LayerRuntime layer = _layers[layerIndex];
                Array.Clear(_requestedTransitionsScratch, 0, layer.Compiled.Transitions.Count);
                IReadOnlyList<int> sourcePath =
                    layer.Compiled.States[layer.CommittedLeafIndex].RootPathStateIndices;
                for (int depth = 0; depth < sourcePath.Count; depth++)
                {
                    StateRuntime state = layer.States[sourcePath[depth]];
                    state.CandidateLocalSeconds += tickFrame.DeltaTime;
                }

                if (layer.CommittedEnterStartDepth >= 0)
                {
                    for (int depth = layer.CommittedEnterStartDepth; depth < sourcePath.Count; depth++)
                    {
                        StateRuntime state = layer.States[sourcePath[depth]];
                        if (state.Logic is IStateEnter &&
                            !InvokeState(
                                StateCallbackPhase.Enter,
                                layerIndex,
                                sourcePath[depth],
                                depth,
                                false,
                                tickFrame,
                                intents,
                                previousContext,
                                out diagnostic))
                        {
                            return false;
                        }
                    }
                }

                for (int depth = 0; depth < sourcePath.Count; depth++)
                {
                    int stateIndex = sourcePath[depth];
                    StateRuntime state = layer.States[stateIndex];
                    if (!(state.Logic is IStateUpdate))
                    {
                        diagnostic = StateError("Every State logic must provide Update.");
                        return false;
                    }

                    if (!InvokeState(
                            StateCallbackPhase.Update,
                            layerIndex,
                            stateIndex,
                            depth,
                            stateIndex == layer.CommittedLeafIndex,
                            tickFrame,
                            intents,
                            previousContext,
                            out diagnostic))
                    {
                        return false;
                    }
                }

                if (layer.Compiled.HasAnyState)
                {
                    StateRuntime anyState = layer.States[layer.Compiled.AnyStateIndex];
                    anyState.CandidateLocalSeconds += tickFrame.DeltaTime;
                    if (!InvokeState(
                            StateCallbackPhase.Update,
                            layerIndex,
                            layer.Compiled.AnyStateIndex,
                            sourcePath.Count,
                            true,
                            tickFrame,
                            intents,
                            previousContext,
                            out diagnostic))
                    {
                        return false;
                    }
                }

                if (!TryChooseWinner(
                        layerIndex,
                        tickFrame,
                        intents,
                        previousContext,
                        out int winnerIndex,
                        out diagnostic))
                {
                    return false;
                }

                if (winnerIndex < 0)
                {
                    layer.CandidateLeafIndex = layer.CommittedLeafIndex;
                    layer.CandidateEnterStartDepth = -1;
                    continue;
                }

                CompiledTransition winner = layer.Compiled.Transitions[winnerIndex];
                IReadOnlyList<int> targetPath =
                    layer.Compiled.States[winner.TargetStateIndex].RootPathStateIndices;
                int commonCount = CountCommonPrefix(sourcePath, targetPath);
                if (layer.CommittedLeafIndex == winner.TargetStateIndex)
                {
                    commonCount = Math.Max(0, sourcePath.Count - 1);
                }

                for (int depth = sourcePath.Count - 1; depth >= commonCount; depth--)
                {
                    int stateIndex = sourcePath[depth];
                    StateRuntime state = layer.States[stateIndex];
                    if (state.Logic is IStateExit &&
                        !InvokeState(
                            StateCallbackPhase.Exit,
                            layerIndex,
                            stateIndex,
                            depth,
                            false,
                            tickFrame,
                            intents,
                            previousContext,
                            out diagnostic))
                    {
                        return false;
                    }
                }

                for (int depth = commonCount; depth < targetPath.Count; depth++)
                {
                    StateRuntime state = layer.States[targetPath[depth]];
                    state.Factory.ResetMemory(state.CandidateMemory);
                    state.CaptureCandidateMemoryFingerprint();
                    if (!TryTakeCandidateActivation(out ActivationId activationId))
                    {
                        diagnostic = StateError("State activation identity capacity is exhausted.");
                        return false;
                    }

                    state.CandidateActivationId = activationId;
                    state.CandidateLocalSeconds = 0d;
                    state.CandidateActionProgress = 0d;
                }

                layer.CandidateLeafIndex = winner.TargetStateIndex;
                layer.CandidateEnterStartDepth = commonCount;
                layer.CandidateWinnerTransitionId = winner.TransitionId;
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool InvokeState(
            StateCallbackPhase phase,
            int layerIndex,
            int stateIndex,
            int pathDepth,
            bool canRequestTransition,
            in TickFrame tickFrame,
            IIntentFrame intents,
            in ContextFrameReadView previousContext,
            out CoCoDiagnostic diagnostic)
        {
            LayerRuntime layer = _layers[layerIndex];
            StateRuntime state = layer.States[stateIndex];
            if (!state.IsCandidateMemoryFingerprintCurrent)
            {
                diagnostic = StateError(
                    "StateActivationMemory changed outside its owning State callback.");
                return false;
            }

            if (!OperationWriteRank.TryCreate(layerIndex, pathDepth, out OperationWriteRank rank))
            {
                diagnostic = OperationError(
                    CoCoDiagnosticCode.InvalidOperationContract,
                    "State callback composition rank is invalid.");
                return false;
            }

            StateExecutionContext stateContext = state.ExecutionContext;
            if (!_stateCallbackOperationLease.TryBegin())
            {
                diagnostic = StateError("State callback Operation lease is already active.");
                return false;
            }

            double resultActionProgress;
            bool contextHasError;
            try
            {
                stateContext.Prepare(
                    this,
                    state.CandidateMemory,
                    state.Compiled.Config,
                    intents,
                    previousContext,
                    tickFrame,
                    _operationWriter,
                    rank,
                    state.AllowedOperations,
                    _stateCallbackOperationLease,
                    layer.Compiled.LayerId,
                    state.Compiled.StateId,
                    layer.Compiled.States[layer.CommittedLeafIndex].StateId,
                    state.CandidateActivationId,
                    state.CommittedLocalSeconds,
                    state.CandidateLocalSeconds,
                    state.CommittedActionProgress,
                    state.CandidateActionProgress,
                    canRequestTransition,
                    state.Compiled.Descriptor.ProvidesActionProgress);
                using var scope = new CoCoEventBus.Scope(_events);
                state.PropertyBindings.Refresh(intents);
                (state.CandidateMemory as IFieldMemory)?.Load(state.Logic);
                _executingLayerIndex = layerIndex;
                _executingStateIndex = stateIndex;
                _acceptsTransitionRequests = canRequestTransition;
                switch (phase)
                {
                    case StateCallbackPhase.Enter:
                        ((IStateEnter)state.Logic).OnEnter(stateContext);
                        break;
                    case StateCallbackPhase.Update:
                        _events?.Deliver(state.Logic);
                        ((IStateUpdate)state.Logic).Update(stateContext);
                        break;
                    case StateCallbackPhase.Exit:
                        ((IStateExit)state.Logic).OnExit(stateContext);
                        break;
                    default:
                        throw new InvalidOperationException("State callback phase is invalid.");
                }

                (state.CandidateMemory as IFieldMemory)?.Store(state.Logic);
                resultActionProgress = stateContext.ResultActionProgress;
                contextHasError = stateContext.HasError ||
                                  _stateCallbackOperationLease.HasError;
            }
            finally
            {
                stateContext.Clear();
                _stateCallbackOperationLease.End();
                _acceptsTransitionRequests = false;
                _executingLayerIndex = -1;
                _executingStateIndex = -1;
            }

            if (_disposeRequested)
            {
                diagnostic = LifecycleError("Dispose was requested during State callback execution.");
                return false;
            }

            if (IsFaulted)
            {
                diagnostic = _fault.Diagnostic;
                return false;
            }

            state.CandidateActionProgress = resultActionProgress;
            if (contextHasError)
            {
                diagnostic = StateError(
                    "State callback used an invalid Memory type, ActionProgress value, Transition Handle, or Operation write.");
                return false;
            }

            state.CaptureCandidateMemoryFingerprint();

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryChooseWinner(
            int layerIndex,
            in TickFrame tickFrame,
            IIntentFrame intents,
            in ContextFrameReadView previousContext,
            out int winnerIndex,
            out CoCoDiagnostic diagnostic)
        {
            LayerRuntime layer = _layers[layerIndex];
            if (layer.Compiled.HasAnyState)
            {
                if (!TryChooseWinnerForState(
                        layerIndex,
                        layer.Compiled.AnyStateIndex,
                        tickFrame,
                        intents,
                        previousContext,
                        out winnerIndex,
                        out diagnostic))
                {
                    return false;
                }

                if (winnerIndex >= 0)
                {
                    return true;
                }
            }

            return TryChooseWinnerForState(
                layerIndex,
                layer.CommittedLeafIndex,
                tickFrame,
                intents,
                previousContext,
                out winnerIndex,
                out diagnostic);
        }

        private bool TryChooseWinnerForState(
            int layerIndex,
            int sourceStateIndex,
            in TickFrame tickFrame,
            IIntentFrame intents,
            in ContextFrameReadView previousContext,
            out int winnerIndex,
            out CoCoDiagnostic diagnostic)
        {
            LayerRuntime layer = _layers[layerIndex];
            StateRuntime source = layer.States[sourceStateIndex];
            winnerIndex = -1;
            int winningPriority = int.MinValue;
            int first = source.Compiled.FirstOutgoingTransitionIndex;
            int end = first + source.Compiled.OutgoingTransitionCount;
            for (int transitionIndex = first;
                 transitionIndex < end;
                 transitionIndex++)
            {
                if (!_requestedTransitionsScratch[transitionIndex])
                {
                    continue;
                }

                CompiledTransition transition = layer.Compiled.Transitions[transitionIndex];
                if (!WindowMatches(transition.Window, source))
                {
                    continue;
                }

                if (winnerIndex < 0 || transition.Priority > winningPriority)
                {
                    winningPriority = transition.Priority;
                    winnerIndex = transitionIndex;
                }

                layer.CandidateAcceptedTransitions[transitionIndex] = true;
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryPrepareCandidateState(out CoCoDiagnostic diagnostic)
        {
            _candidateNextActivationValue = _nextActivationValue;
            try
            {
                for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
                {
                    LayerRuntime layer = _layers[layerIndex];
                    for (int stateIndex = 0; stateIndex < layer.States.Length; stateIndex++)
                    {
                        if (!layer.States[stateIndex].TryPrepareCandidate())
                        {
                            diagnostic = StateError(
                                "StateActivationMemory copy changed committed state or produced a non-equivalent candidate.");
                            return false;
                        }
                    }

                    layer.CandidateLeafIndex = layer.CommittedLeafIndex;
                    layer.CandidateEnterStartDepth = layer.CommittedEnterStartDepth;
                    layer.CandidateWinnerTransitionId = default;
                    Array.Clear(
                        layer.CandidateAcceptedTransitions,
                        0,
                        layer.CandidateAcceptedTransitions.Length);
                }
            }
            catch (Exception)
            {
                diagnostic = StateError("StateActivationMemory copy failed while preparing the candidate Tick.");
                return false;
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool ValidateIntentFrame(
            in TickFrame tickFrame,
            IIntentFrame intents,
            out CoCoDiagnostic diagnostic)
        {
            if (_graph.IntentRequirements.Count == 0)
            {
                if (intents == null)
                {
                    diagnostic = CoCoDiagnostic.None;
                    return true;
                }
            }
            else if (intents == null)
            {
                diagnostic = Error(
                    CoCoDiagnosticDomain.Intent,
                    CoCoDiagnosticCode.InvalidIntentDescriptor,
                    "This StateGraph requires a frozen IntentFrame for every Tick.");
                return false;
            }

            if (!intents.IsFrozen ||
                intents.GraphInstanceId != _graphInstanceId ||
                intents.LayoutId != _graph.IntentRequirements.LayoutId ||
                intents.Header.TickFrame != tickFrame)
            {
                diagnostic = Error(
                    CoCoDiagnosticDomain.Intent,
                    CoCoDiagnosticCode.InvalidIntentDescriptor,
                    "IntentFrame must be frozen for this GraphInstance, layout, and exact Tick.");
                return false;
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryTakeCandidateActivation(out ActivationId activationId)
        {
            if (_candidateNextActivationValue == 0UL ||
                _candidateNextActivationValue == ulong.MaxValue ||
                !ActivationId.TryCreate(_candidateNextActivationValue, out activationId))
            {
                activationId = default;
                return false;
            }

            _candidateNextActivationValue++;
            return true;
        }

        private void EndFailedStep(
            in TickFrame tickFrame,
            bool cancelOperation,
            CoCoDiagnostic diagnostic)
        {
            if (cancelOperation)
            {
                _operationWriter.Cancel();
            }

            _clock.Cancel(_transitionHandleOwner, tickFrame);
            _isExecutingStep = false;
            if (_disposeRequested)
            {
                _disposeRequested = false;
                DisposeAtSafeBoundary();
                return;
            }

            LatchFault(diagnostic);
        }

        private bool TryValidateCandidateMemory(out CoCoDiagnostic diagnostic)
        {
            try
            {
                for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
                {
                    StateRuntime[] states = _layers[layerIndex].States;
                    for (int stateIndex = 0; stateIndex < states.Length; stateIndex++)
                    {
                        if (!states[stateIndex].IsCandidateMemoryFingerprintCurrent)
                        {
                            diagnostic = StateError(
                                "StateActivationMemory changed outside its owning State callback.");
                            return false;
                        }
                    }
                }
            }
            catch (Exception)
            {
                diagnostic = StateError("StateActivationMemory fingerprint evaluation failed.");
                return false;
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private static int CountCommonPrefix(IReadOnlyList<int> left, IReadOnlyList<int> right)
        {
            int count = Math.Min(left.Count, right.Count);
            int index = 0;
            while (index < count && left[index] == right[index])
            {
                index++;
            }

            return index;
        }

        private static bool WindowMatches(TransitionWindow window, StateRuntime leaf)
        {
            switch (window.Mode)
            {
                case TransitionWindowMode.Always:
                    return true;
                case TransitionWindowMode.LocalSeconds:
                    return CrossesWindow(
                        leaf.CommittedLocalSeconds,
                        leaf.CandidateLocalSeconds,
                        window.StartInclusive,
                        window.EndExclusive);
                case TransitionWindowMode.ActionProgress:
                    return CrossesWindow(
                        leaf.CommittedActionProgress,
                        leaf.CandidateActionProgress,
                        window.StartInclusive,
                        window.EndExclusive);
                default:
                    return false;
            }
        }

        private static bool CrossesWindow(double previous, double current, double start, double end) =>
            previous < end && current >= start;
    }

    #endregion
}
