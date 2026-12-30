using System.Collections.Generic;
using CoCoFlow.Runtime.Core;

// 暂存时记录候选边和胜出边，调试快照和活动路径只读取已提交状态。
namespace CoCoFlow.Runtime.StateGraph
{
    #region Internal Logic

    internal sealed partial class StateGraphInstance
    {
        internal bool TryCaptureCommittedDebugState(
            out StateGraphCommittedDebugState state,
            out CoCoDiagnostic diagnostic)
        {
            state = null;
            if (_isDisposed ||
                (_lifecycle != RuntimeLifecycleState.Running &&
                 _lifecycle != RuntimeLifecycleState.Suspended) ||
                _isExecutingStep ||
                _activeStageToken != 0UL ||
                _activePreparedCommitToken != 0UL ||
                _activeRestoreToken != 0UL ||
                _activeTemporalRecoveryToken != 0UL ||
                _clock.HasStagedTick)
            {
                diagnostic = LifecycleError(
                    "Committed debugger state requires one live idle Runtime with no candidate authority.");
                return false;
            }

            var layers = new StateGraphCommittedDebugLayer[_layers.Length];
            for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
            {
                LayerRuntime layer = _layers[layerIndex];
                if (layer.CommittedLeafIndex < 0 ||
                    layer.CommittedLeafIndex >= layer.States.Length)
                {
                    diagnostic = StateError(
                        "Committed debugger state found a Layer without a valid active leaf.");
                    return false;
                }

                IReadOnlyList<int> path =
                    layer.Compiled.States[layer.CommittedLeafIndex].RootPathStateIndices;
                var activeStates = new StateGraphCommittedDebugActiveState[path.Count];
                for (int pathIndex = 0; pathIndex < path.Count; pathIndex++)
                {
                    int stateIndex = path[pathIndex];
                    StateRuntime active = layer.States[stateIndex];
                    activeStates[pathIndex] = new StateGraphCommittedDebugActiveState(
                        active.Compiled.StateId,
                        active.CommittedActivationId,
                        active.CommittedLocalSeconds,
                        active.CommittedActionProgress);
                }

                layers[layerIndex] = new StateGraphCommittedDebugLayer(
                    layer.Compiled.LayerId,
                    layer.CommittedWinnerTransitionId,
                    activeStates);
            }

            state = new StateGraphCommittedDebugState(
                _graph.SchemaVersion,
                _graph.ContentFingerprint,
                _graph.GraphId,
                _graph.CatalogFingerprint,
                _graphInstanceId,
                _clock.TimelineId,
                _clock.ClockDomainId,
                _clock.TimelineEpoch,
                _clock.Tick,
                _clock.ExecutionSequence,
                _clock.Seconds,
                layers);
            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        internal int CommittedTraceLayerCount => _layers.Length;

        internal LayerId GetCommittedTraceLayerId(int layerIndex) =>
            _layers[layerIndex].Compiled.LayerId;

        internal int GetCommittedTracePathCount(int layerIndex)
        {
            LayerRuntime layer = _layers[layerIndex];
            return layer.Compiled.States[layer.CommittedLeafIndex].RootPathStateIndices.Count;
        }

        internal StateId GetCommittedTracePathStateId(int layerIndex, int pathIndex)
        {
            LayerRuntime layer = _layers[layerIndex];
            IReadOnlyList<int> path =
                layer.Compiled.States[layer.CommittedLeafIndex].RootPathStateIndices;
            return layer.Compiled.States[path[pathIndex]].StateId;
        }

        internal TransitionId GetCommittedTraceWinnerTransitionId(int layerIndex) =>
            _layers[layerIndex].CommittedWinnerTransitionId;

        internal void AppendCommittedStateTrace(
            StateFlowTraceBuffer trace,
            in TickFrame tickFrame)
        {
            if (trace == null)
            {
                return;
            }

            for (int layerIndex = 0; layerIndex < CommittedTraceLayerCount; layerIndex++)
            {
                LayerId layerId = GetCommittedTraceLayerId(layerIndex);
                int pathCount = GetCommittedTracePathCount(layerIndex);
                for (int pathIndex = 0; pathIndex < pathCount; pathIndex++)
                {
                    trace.Append(StateFlowTraceEntry.Path(
                        _graphInstanceId,
                        tickFrame,
                        layerId,
                        GetCommittedTracePathStateId(layerIndex, pathIndex)));
                }

                TransitionId winner =
                    GetCommittedTraceWinnerTransitionId(layerIndex);
                if (winner.IsValid)
                {
                    trace.Append(StateFlowTraceEntry.Transition(
                        _graphInstanceId,
                        tickFrame,
                        layerId,
                        winner));
                }
            }
        }

        internal void AppendStagedTransitionTrace(
            StateFlowTraceBuffer trace,
            in StagedGraphStep stagedStep,
            StateFlowTraceFrameReference previousContext)
        {
            if (trace == null || !Owns(stagedStep))
            {
                return;
            }

            for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
            {
                LayerRuntime layer = _layers[layerIndex];
                for (int transitionIndex = 0;
                     transitionIndex < layer.CandidateAcceptedTransitions.Length;
                     transitionIndex++)
                {
                    if (!layer.CandidateAcceptedTransitions[transitionIndex])
                    {
                        continue;
                    }

                    trace.Append(StateFlowTraceEntry.Transition(
                        _graphInstanceId,
                        stagedStep.TickFrame,
                        layer.Compiled.LayerId,
                        layer.Compiled.Transitions[transitionIndex].TransitionId,
                        StateFlowTransitionRole.Candidate,
                        previousContext));
                }
            }

            for (int layerIndex = 0; layerIndex < _layers.Length; layerIndex++)
            {
                LayerRuntime layer = _layers[layerIndex];
                if (!layer.CandidateWinnerTransitionId.IsValid)
                {
                    continue;
                }

                trace.Append(StateFlowTraceEntry.Transition(
                    _graphInstanceId,
                    stagedStep.TickFrame,
                    layer.Compiled.LayerId,
                    layer.CandidateWinnerTransitionId,
                    StateFlowTransitionRole.Winner,
                    previousContext));
            }
        }

        internal void AppendCommittedPathTrace(
            StateFlowTraceBuffer trace,
            in TickFrame tickFrame,
            StateFlowTraceFrameReference frame)
        {
            if (trace == null)
            {
                return;
            }

            for (int layerIndex = 0; layerIndex < CommittedTraceLayerCount; layerIndex++)
            {
                LayerId layerId = GetCommittedTraceLayerId(layerIndex);
                int pathCount = GetCommittedTracePathCount(layerIndex);
                for (int pathIndex = 0; pathIndex < pathCount; pathIndex++)
                {
                    trace.Append(StateFlowTraceEntry.Path(
                        _graphInstanceId,
                        tickFrame,
                        layerId,
                        GetCommittedTracePathStateId(layerIndex, pathIndex),
                        frame));
                }
            }
        }
    }

    #endregion
}
