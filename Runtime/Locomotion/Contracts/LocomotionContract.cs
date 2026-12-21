using System;
using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;

// State 通过移动合同写入平移、跳跃和施力，移动 Operator 按预定义字段和标识应用本步输出。
namespace CoCoFlow.Runtime.Locomotion.Contracts
{
    #region Public API

    /// <summary>让 State 逐步写入移动速度、跳跃或施力，由 LocomotionOperator 消费。</summary>
    public interface ILocomotionOperation : IOperation<Continuous>
    {
                float MoveX { get; set; }

                float MoveZ { get; set; }

                float ForcedX { get; set; }

                float ForcedZ { get; set; }

                bool UseGravity { get; set; }

                float GravityScale { get; set; }

                bool JumpRequested { get; set; }

                bool LaunchForced { get; set; }

                float VerticalImpulse { get; set; }

                float LookX { get; set; }

                float LookZ { get; set; }

                bool InstantRotation { get; set; }

                bool TeleportRequested { get; set; }

        float TeleportX { get; set; }
        float TeleportY { get; set; }
        float TeleportZ { get; set; }

        float TeleportRotationX { get; set; }
        float TeleportRotationY { get; set; }
        float TeleportRotationZ { get; set; }
        float TeleportRotationW { get; set; }
    }

    /// <summary>保存角色已提交的速度、着地与外力信息，供移动和恢复读取。</summary>
    public struct LocomotionState
    {

        public float VerticalVelocity;
        public float RotationVelocity;
        public float Rotation;

        public float PositionX;
        public float PositionY;
        public float PositionZ;
        public float RotationQX;
        public float RotationQY;
        public float RotationQZ;
        public float RotationQW;
        public bool IsGrounded;
    }

    /// <summary>约定移动 Operation 各字段在帧布局中的索引。</summary>
    public static class LocomotionOperationFields
    {
        public const int ForcedX = 0;
        public const int ForcedZ = 1;
        public const int GravityScale = 2;
        public const int InstantRotation = 3;
        public const int JumpRequested = 4;
        public const int LaunchForced = 5;
        public const int LookX = 6;
        public const int LookZ = 7;
        public const int MoveX = 8;
        public const int MoveZ = 9;
        public const int TeleportRequested = 10;
        public const int TeleportRotationW = 11;
        public const int TeleportRotationX = 12;
        public const int TeleportRotationY = 13;
        public const int TeleportRotationZ = 14;
        public const int TeleportX = 15;
        public const int TeleportY = 16;
        public const int TeleportZ = 17;
        public const int UseGravity = 18;
        public const int VerticalImpulse = 19;
    }

    /// <summary>一次写入同一跳跃或施力操作所需的两个字段。</summary>
    public static class LocomotionCommands
    {
        /// <summary>在地面等条件满足时请求跳跃。</summary>
        public static void Jump(this ILocomotionOperation operation, float verticalImpulse)
        {
            operation.JumpRequested = true;
            operation.VerticalImpulse = verticalImpulse;
        }

        /// <summary>请求强制起跳。</summary>
        public static void Launch(this ILocomotionOperation operation, float verticalImpulse)
        {
            operation.LaunchForced = true;
            operation.VerticalImpulse = verticalImpulse;
        }
    }

    /// <summary>为移动操作、Operator 和可恢复状态槽提供固定标识。</summary>
    public static class LocoContractIds
    {
        public const ulong OperationSemanticFingerprint = 0x4C4F434F00001001UL;

        public static OperationId OperationId { get; }
        public static OperatorId OperatorId { get; }
        public static StateBlockId StateBlockId { get; }
        public static StateSlotId StateSlotId { get; }

        #endregion

        #region Internal Logic

        private const ulong High = 0x434F434F4C4F434FUL;

        static LocoContractIds()
        {
            if (!OperationId.TryCreate(
                    High,
                    1UL,
                    out OperationId operationId) ||
                !OperatorId.TryCreate(
                    High,
                    2UL,
                    out OperatorId operatorId) ||
                !StateBlockId.TryCreate(
                    High,
                    3UL,
                    out StateBlockId blockId) ||
                !StateSlotId.TryCreate(
                    High,
                    4UL,
                    out StateSlotId slotId))
            {
                throw new InvalidOperationException(
                    "Locomotion contract ids must be valid.");
            }

            OperationId = operationId;
            OperatorId = operatorId;
            StateBlockId = blockId;
            StateSlotId = slotId;
        }

        #endregion
    }
}
