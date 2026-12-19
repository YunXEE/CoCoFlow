using System;
using System.Runtime.InteropServices;
using CoCoFlow.Runtime.StateGraph;

// State 写入离散机位请求，CameraOperator 将目标、优先级和调度状态交给 CameraDirector 并保存可恢复快照。
namespace CoCoFlow.Runtime.Camera.Contracts
{

    // ReSharper disable once InconsistentNaming
    /// <summary>State 发出一次离散请求时须写齐五项。省略的属性不会沿用上一步的值。</summary>
    [Operation(Mode.Discrete)]
    public interface CameraOperation : IOperation
    {
        /// <summary>Director 映射表中的数字机位 ID，与机位组件的字符串标识分开配置。</summary>
        int RigId { get; set; }

        /// <summary>仅控制目标机位是否参与选择。</summary>
        bool Active { get; set; }

        /// <summary>候选机位按此值从高到低选择，同值时后注册者优先。</summary>
        int Priority { get; set; }

        /// <summary>目标机位内的数字 ID，经该机位的映射表解析为字符串 ModeId。</summary>
        int CameraId { get; set; }

        /// <summary>控制整个 Director 的调度。关闭时清空选择，Brain 仍可更新输出。</summary>
        bool SchedulingEnabled { get; set; }
    }

    /// <summary>保存一个机位的选择及优先级，供摄像机恢复使用。</summary>
    public struct CamRigState
    {
        public int RigId;
        public bool Active;
        public int Priority;
        public int CameraId;
    }

    /// <summary>记录输出相机的世界位置、四元数、调度开关和按注册顺序排列的至多 64 个机位。存档取最近提交的快照。</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct CamSnapshotState
    {
        public const int RigCapacity = 64;
        private const int WordsPerRig = 4;

        public float PositionX, PositionY, PositionZ;
        public float RotationX, RotationY, RotationZ, RotationW;
        private int _schedulingEnabled;
        private int _rigCount;
        private unsafe fixed int _rigData[RigCapacity * WordsPerRig];

        public int RigCount => _rigCount;

        /// <summary>仅检查机位数量和调度标志，具体映射和位姿由 Director 恢复时校验。</summary>
        public bool HasValidHeader =>
            _rigCount >= 0 && _rigCount <= RigCapacity &&
            (_schedulingEnabled == 0 || _schedulingEnabled == 1);

        public bool SchedulingEnabled
        {
            get => _schedulingEnabled != 0;
            set => _schedulingEnabled = value ? 1 : 0;
        }

        #region Public API

        /// <summary>在快照仍有容量时追加一项机位状态，无法追加时返回 false。</summary>
        public bool TryAddRig(in CamRigState rig)
        {
            if (_rigCount < 0 || _rigCount >= RigCapacity)
                return false;

            unsafe
            {
                fixed (int* data = _rigData)
                {
                    int offset = _rigCount * WordsPerRig;
                    data[offset] = rig.RigId;
                    data[offset + 1] = rig.Active ? 1 : 0;
                    data[offset + 2] = rig.Priority;
                    data[offset + 3] = rig.CameraId;
                }
            }

            _rigCount++;
            return true;
        }

        /// <summary>按注册顺序读取机位。计数无效、索引越界或激活标志异常时返回 false。</summary>
        public bool TryGetRig(int index, out CamRigState rig)
        {
            rig = default;
            if (_rigCount < 0 || _rigCount > RigCapacity ||
                index < 0 || index >= _rigCount)
                return false;

            unsafe
            {
                fixed (int* data = _rigData)
                {
                    int offset = index * WordsPerRig;
                    if (data[offset + 1] != 0 && data[offset + 1] != 1)
                        return false;
                    rig = new CamRigState
                    {
                        RigId = data[offset],
                        Active = data[offset + 1] != 0,
                        Priority = data[offset + 2],
                        CameraId = data[offset + 3]
                    };
                }
            }

            return true;
        }

        #endregion
    }

    /// <summary>为摄像机输入、输出及可恢复槽提供跨步稳定的标识。</summary>
    public static class CamContractIds
    {
        private const ulong High = 0x434F434F43414D45UL;
        public const ulong Fingerprint = 1UL;
        public static IntentId IntentId { get; }
        public static OperationId OperationId { get; }
        public static OperatorId OperatorId { get; }
        public static StateBlockId SnapshotBlockId { get; }
        public static StateSlotId SnapshotSlotId { get; }

        #region Internal Logic

        static CamContractIds()
        {
            if (!IntentId.TryCreate(High, 1, out var intent) ||
                !OperationId.TryCreate(High, 2, out var operation) ||
                !OperatorId.TryCreate(High, 3, out var executor) ||
                !StateBlockId.TryCreate(High, 4, out var block) ||
                !StateSlotId.TryCreate(High, 5, out var slot))
                throw new InvalidOperationException("Camera contract identifiers are invalid.");
            IntentId = intent;
            OperationId = operation;
            OperatorId = executor;
            SnapshotBlockId = block;
            SnapshotSlotId = slot;
        }

        #endregion
    }
}
