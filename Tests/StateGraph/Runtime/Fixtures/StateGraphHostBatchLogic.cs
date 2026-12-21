using CoCoFlow.Runtime.Input.Contracts;
using CoCoFlow.Runtime.Locomotion.Contracts;
using CoCoFlow.Runtime.StateGraph;

namespace CoCoFlow.Tests.Runtime.StateGraphHost.Fixtures
{
    [State("StateGraphHostBatch")]
    public sealed class StateGraphHostBatchLogic : StateLogic, IStateUpdate
    {
        [Intent] public InputIntentContract Input { get; set; }
        [Operation] public ILocomotionOperation Move { get; set; }
        [Memory] public int Visits;

        public static System.Action<int, float> Observed;

        public void Update(StateExecutionContext context)
        {
            if (!Input.TryGet(0, out RawInputRecord record))
                throw new System.InvalidOperationException("Test input missing.");
            Visits++;
            Move.UseGravity = true;
            Move.MoveZ = record.ValueY + (Visits % 4) * 0.03125f;
            int lane = (int)record.ValueX;
            Observed?.Invoke(lane, Move.MoveZ);
            int tick = (int)context.TickFrame.Tick.Value;
            if ((tick + lane) % 4 != 0) return;

            var edges = context.OutgoingTransitions;
            int first = (tick / 4 + lane) % edges.Count;
            context.RequestTransition(edges[first]);
            context.RequestTransition(edges[(first + 1) % edges.Count]);
        }
    }
}
