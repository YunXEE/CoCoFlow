using System.Collections.Generic;
using Unity.Mathematics;
using CoCoFlow.Tests.StateGraphTransitiveDependencyHelper;
using CoCoFlow.Runtime.Camera.Contracts;
using CoCoFlow.Runtime.Locomotion.Contracts;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;

// 为 Host 联合测试提供独立的玩法声明。EnemyLogic 处理战斗输入和事件，CameraProbeLogic 读取相机位姿并按需请求切镜和移动。
namespace CoCoFlow.Tests.GameplayBinding
{
    public interface EnemyIntentData : IIntentContract
    {
        string Target { get; }
        string Snapshot { get; }
        int? value { get; }
    }

    public struct EnemyInjected
    {
        public string Target;
    }

    public interface IDamageWindowSection : IOperation<Continuous>
    {
        int Window { get; set; }
    }

    public static class DamageSections
    {
        public interface IDamagePulseSection : IOperation<Discrete>
        {
            int Window { get; set; }
        }
    }

    public struct Interaction
    {
        public int PlayerId;
        public int Window;
    }

    public struct CombatContactEvent
    {
        public int Window;
    }

    public struct AttackStarted
    {
        public int Window;
    }

    public sealed class GameplayCoreService { }

    [State("P001.Enemy")]
    public sealed class EnemyLogic : StateLogic, IStateUpdate, ICoCoEventListener<Interaction>, ICoCoEventListener<CombatContactEvent>
    {
        private EnemyIntentData _enemy;
        [Intent]
        public EnemyIntentData Enemy
        {
            get => _enemy;
            private set
            {
                _enemy = value;
                CoCoEventBus.Publish(new EnemyInjected { Target = value.Target });
            }
        }
        [Operation] public IDamageWindowSection Damage { get; private set; }
        [Operation] public DamageSections.IDamagePulseSection Pulse { get; private set; }
        public static GameplayCoreService DirectService { get; private set; }
        public static GameplayCoreService HelperService { get; private set; }
        public static string Target { get; private set; }
        public static int LastContact { get; private set; }
        public static StateSlotId Ledger { get; set; }
        public static int PreviousLedger { get; private set; }

        public void Update(StateExecutionContext context)
        {
            DirectService = CoCoServices.Get<GameplayCoreService>();
            HelperService = TransitiveDependencyHelperToken.GetService<GameplayCoreService>();
            Target = Enemy.Target;
            if (context.PreviousContext.Layout.TryResolveSlot(Ledger, out StateSlot<int> slot))
                PreviousLedger = context.PreviousContext.Read(slot);
        }

        public void OnEvent(in Interaction interaction)
        {
            if (interaction.PlayerId != 7) return;
            Damage.Window = interaction.Window;
            Pulse.Window = interaction.Window + 1;
            CoCoEventBus.Publish(new AttackStarted { Window = interaction.Window });
        }

        public void OnEvent(in CombatContactEvent contact) => LastContact = contact.Window;
    }

    [State("P001.Camera")]
    public sealed class CameraProbeLogic : StateLogic, IStateUpdate
    {
        [Intent] public CameraIntentContract Camera { get; private set; }
        public static CameraIntentContract Sample { get; private set; }
        [Operation] public CameraOperation Shot { get; private set; }
        [Operation] public ILocomotionOperation Movement { get; private set; }
        public static bool RequestShot { get; set; }

        public void Update(StateExecutionContext context)
        {
            Sample = Camera;
            if (!RequestShot) return;
            Movement.MoveZ = 2f;
            Shot.RigId = 1;
            Shot.CameraId = 2;
            Shot.Active = true;
            Shot.Priority = 20;
            Shot.SchedulingEnabled = true;
        }
    }

    public interface SampleIntentContract : IIntentContract
    {
        SampleEvent? Hit { get; }
        List<int> TargetIds { get; }
        string ActorName { get; }
        float? AimHeight { get; }
        float? MoveAmount { get; }
    }

    public struct SampleEvent
    {
        public int TargetId;
        public int Damage;
        public string Skill;
        public float? Scale;
        public float3 SourcePosition;
        public List<string> Tags;
    }

    public interface SampleOperation : IOperation<Continuous>
    {
        SampleEvent Latest { get; set; }
        List<SampleEvent> Events { get; set; }
        string Message { get; set; }
        float? TargetY { get; set; }
        int? Speed { get; set; }
    }

    [State("P003.ListMemory")]
    public sealed class ListMemoryLogic : StateLogic, IStateUpdate
    {
        [Memory] public List<int> Ids = new List<int> { 7 };
        [Memory] public List<int> Empty = new List<int>();
        public static List<int> InitialIds { get; private set; }
        public static List<int> InitialEmpty { get; private set; }

        public void Update(StateExecutionContext context)
        {
            InitialIds = Ids;
            InitialEmpty = Empty;
        }
    }

    [State("P003.Sample")]
    public sealed class SampleLogic : StateLogic, IStateUpdate, ICoCoEventListener<SampleEvent>
    {
        [Config] public SampleEvent DefaultHit = new SampleEvent { Skill = "青禾=出手", Damage = 100, Tags = new List<string> { "火", "", "火" } };
        [Memory] public SampleEvent? LastHit;
        [Intent] public SampleIntentContract Input { get; private set; }
        [Operation] public SampleOperation Output { get; private set; }

        [Memory] public SampleEvent? Received;
        [System.ThreadStatic] public static SampleEvent? PriorHit;
        [System.ThreadStatic] public static SampleEvent? PriorDelivery;
        public void OnEvent(in SampleEvent value) => Received = value;

        public void Update(StateExecutionContext context)
        {
            PriorHit = LastHit;
            PriorDelivery = Received;
            if (Input.TargetIds is { } ids)
            {
                var events = new List<SampleEvent>(ids.Count);
                foreach (int id in ids)
                {
                    var hit = Input.Hit ?? DefaultHit;
                    hit.TargetId = id;
                    events.Add(hit);
                    LastHit = hit;
                }
                if (events.Count > 0) Output.Latest = events[events.Count - 1];
                Output.Events = events;
            }

            if (Input.ActorName is string actor)
                Output.Message = actor.Length == 0 ? "" : actor + " 出手";

            Output.TargetY = Input.AimHeight;
            if (Input.MoveAmount is float amount)
                Output.Speed = (int)(amount * 500f);
        }
    }
}
