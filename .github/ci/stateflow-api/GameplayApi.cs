using CoCoFlow.Runtime.Input.Contracts;
using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;

// 外部纯玩法程序集通过这个样例编译状态、输入和输出属性，持续验证公开合同。
namespace CoCoFlow.CI
{
    /// <summary>模拟只引用纯合同的项目状态，同时使用输入、输出、配置、收件和转换请求。</summary>
    [State("ExternalState", ProvidesActionProgress = true)]
    public sealed class ExternalState : StateLogic, IStateEnter, IStateUpdate, IStateExit, ICoCoEventListener<ExternalHit>
    {

        #region Public API

        [Intent] public InputIntentContract Input { get; set; }
        [Intent] public IExternalIntent CustomIntent { get; set; }
        [Operation] public IExternalOperation Output { get; set; }
        [Config] public float Duration;
        [Config] public string ClipKey;
        [Config] public ExternalHit DefaultHit;
        [Memory] public ExternalHit? LastHit;
        [Memory] public int Visits;

        public void OnEvent(in ExternalHit hit)
        {
            LastHit = hit;
            if (CoCoEventBus.Sender is { } sender) CoCoEventBus.Publish(hit.Skill, to: sender);
        }

        /// <summary>在进入回调读取当前输入，编译检查变更列表、动作名与采样栅栏均可从纯项目访问。</summary>
        void IStateEnter.OnEnter(StateExecutionContext context) => ReadInput(Input);

        /// <summary>读上一份 Context 与输入，写项目输出，并编译验证记忆、进度和出边请求的公开读写法。</summary>
        void IStateUpdate.Update(StateExecutionContext context)
        {
            _ = CoCoServices.Get<object>();
            _ = CoreApi.GetService<object>();
            ContextFrameReadView previous = context.PreviousContext;
            if (previous.Layout.TryResolveSlot<int>(default, out var slot))
                _ = previous.Read(slot);
            bool requestedByHandle = context.RequestTransition(default);
            bool requestedByType = context.TryRequestTransitionTo<ExternalState>();
            bool progressed = context.TrySetActionProgress(Duration);
            ExternalMemory memory = context.Memory<ExternalMemory>();
            Output.Value = Visits;
            Output.Hit = CustomIntent.Hit ?? DefaultHit;
            Output.Targets = CustomIntent.Targets;
            CoCoEventBus.Publish(CustomIntent.Hit ?? DefaultHit);
        }

        /// <summary>以外部程序集的显式接口实现接收退出回调，供编译器核对参数和可见性。</summary>
        void IStateExit.OnExit(StateExecutionContext context) { }

        #endregion

        #region Internal Logic

        private static void ReadInput(InputIntentContract input)
        {
            string activeMap = input.ActiveMap;
            ReadOnlyMemory<RawInputRecord> changes = input.Changes;
            ReadOnlyMemory<RawInputRecord> current = input.Current;
            ulong fence = input.FenceGeneration;
            int count = input.Count;
            bool indexed = input.TryGet(0, out RawInputRecord record);
            bool foundByName = input.TryFind("ExternalAction", RawInputPhase.Performed, out record);
            string action = record.Action;
            bool held = input.TryFind(action, RawInputPhase.Held, out record);
            ulong sequence = record.Sequence;
            double inputTime = record.InputTime;
        }

        /// <summary>让外部状态通过公开回调取回该激活的类型化记忆。</summary>
        private sealed class ExternalMemory : StateActivationMemory { }

        #endregion
    }

    public struct ExternalHit
    {
        public string Skill;
        public float? Scale;
        public List<string> Tags;
    }

    public interface IExternalIntent : IIntentContract
    {
        ExternalHit? Hit { get; }
        int[] Targets { get; }
    }

    public interface IExternalOperation : IOperation<Continuous>
    {
        int Value { get; set; }
        ExternalHit? Hit { get; set; }
        int[] Targets { get; set; }
    }

    public interface IExternalTrigger : IOperation<Discrete>
    {
        List<ExternalHit> Events { get; set; }
    }
}
