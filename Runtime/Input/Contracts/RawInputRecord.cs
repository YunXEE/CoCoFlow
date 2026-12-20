// InputReader 原样记录动作名、阶段、数值、时间与序号。
namespace CoCoFlow.Runtime.Input.Contracts
{
    #region Public API

    /// <summary>区分一条输入记录对应的动作开始、执行和取消。</summary>
    public enum RawInputPhase : byte
    {
        Started = 1,
        Performed = 2,
        Canceled = 3,
        Held = 4
    }

    /// <summary>保存单次输入动作的顺序、名称、阶段、数值与采样时间。</summary>
    public struct RawInputRecord
    {
        public string Action;
        public float ValueX;
        public float ValueY;
        public RawInputPhase Phase;
        public ulong Sequence;
                public double InputTime;
    }

    #endregion
}
