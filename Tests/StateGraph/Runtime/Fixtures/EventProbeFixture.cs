using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;

namespace CoCoFlow.Tests.Runtime.StateGraphHost.Fixtures
{
    public readonly struct ProbeDamage
    {
        public readonly float Amount;
        public ProbeDamage(float amount) => Amount = amount;
    }

    public readonly struct ProbeHeal
    {
        public readonly float Amount;
        public ProbeHeal(float amount) => Amount = amount;
    }

    public struct ProbeNotice { public int Value; }

    public struct ProbeRequest
    {
        public List<string> Tags;
        public int[] Targets;
    }

    [State(nameof(EventProbeLogic), ProvidesActionProgress = true)]
    public sealed class EventProbeLogic : StateLogic, IStateUpdate, IStateEnter, IStateExit,
        ICoCoEventListener<ProbeDamage>, ICoCoEventListener<ProbeHeal>,
        ICoCoEventListener<ProbeRequest>, ICoCoEventListener<ProbeNotice>
    {
        [Memory] public float Health = 100f;
        public static bool IgnoreDamage;
        public static Action<EventProbeLogic, StateExecutionContext> Tick;
        public static Action<StateExecutionContext> Enter;
        public static Action<StateExecutionContext> Exit;
        public static Action<EventProbeLogic, ProbeRequest> Request;
        public static Action<EventProbeLogic, ProbeNotice> Notice;
        public static Action<float> Changed;
        public void OnEnter(StateExecutionContext context) => Enter?.Invoke(context);
        public void OnExit(StateExecutionContext context) => Exit?.Invoke(context);

        public void OnEvent(in ProbeRequest value) => Request?.Invoke(this, value);
        public void OnEvent(in ProbeNotice value) => Notice?.Invoke(this, value);
        public void OnEvent(in ProbeDamage value)
        {
            if (IgnoreDamage) return;
            Health = Math.Max(0f, Health - value.Amount);
            Changed?.Invoke(Health);
        }

        public void OnEvent(in ProbeHeal value)
        {
            Health = Math.Min(100f, Health + value.Amount);
            Changed?.Invoke(Health);
        }

        public void Update(StateExecutionContext context)
        {
            context.TrySetActionProgress(0.8);
            Tick?.Invoke(this, context);
        }
    }

    [State(nameof(EventPlainLogic), ProvidesActionProgress = true)]
    public sealed class EventPlainLogic : StateLogic, IStateUpdate
    {
        public static Action<StateExecutionContext> Tick;
        public void Update(StateExecutionContext context)
        {
            context.TrySetActionProgress(0.8);
            Tick?.Invoke(context);
        }
    }

    [State(nameof(EventAnyLogic))]
    public sealed class EventAnyLogic : AnyStateLogic, ICoCoEventListener<ProbeDamage>
    {
        [Config] public int Increment = 2;
        [Memory] public int Total = 10;
        public static Action Tick;

        public void OnEvent(in ProbeDamage value) => Total -= (int)value.Amount;

        public override void Update(StateExecutionContext context)
        {
            Total += Increment;
            CoCoEventBus.Publish(new ProbeNotice { Value = Total });
            Tick?.Invoke();
        }
    }

    [State(nameof(EventStatelessAnyLogic))]
    public sealed class EventStatelessAnyLogic : AnyStateLogic
    {
        public override void Update(StateExecutionContext context) { }
    }
}
