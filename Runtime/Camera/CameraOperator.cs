using CoCoFlow.Runtime.Core;
using CoCoFlow.Runtime.StateGraph;
using CoCoFlow.Runtime.Camera.Contracts;
using UnityEngine;

// Host 将 State 写入的离散请求交给摄像机执行者。启用的请求应用到 Director 并捕获机位快照。
namespace CoCoFlow.Runtime.Camera
{
    /// <summary>消费本步已启用的离散机位请求，并将摄像机现场捕获到可恢复的 Context。</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("CoCoFlow/Camera/Camera Operator")]
    public sealed class CameraOperator : MonoBehaviour, IHostPersistenceRestoreOperator
    {
        [SerializeField] private CameraDirector director;
        private static readonly OperationRequirement Requirement;
        [OperatorDefinition]
        private static HostOperatorDefinition Definition { get; }
        /// <summary>声明一个离散的机位请求和一个保存现场的 Durable 槽。</summary>
        public OperatorDescriptor Descriptor => Definition.Descriptor;

        #region Public API

        /// <summary>仅应用已启用的请求，随后捕获现场并写入候选槽。若取不到请求条目，或应用、捕获、写入任一步失败，则拒绝执行并返回诊断。</summary>
        public bool TryExecute(in OperatorExecutionContext context, out OperatorOutcome outcome)
        {
            if (director == null || !context.IsValid ||
                !context.TryGet(Requirement, out OperationEntry<CameraOperation> request))
            {
                outcome = OperatorOutcome.Rejected(Error("Camera execution requires a Director and valid request."));
                return false;
            }

            // 条目存在但未启用时，场景代码仍可能改过机位。本步也要捕获这些变化。
            var operation = request.View;
            if (request.Header.Enabled && !director.ApplyRequest(operation.RigId, operation.Active,
                    operation.Priority, operation.CameraId, operation.SchedulingEnabled, out var requestDiagnostic))
            {
                outcome = OperatorOutcome.Rejected(requestDiagnostic);
                return false;
            }

            if (!director.GetState(out var snapshot, out var diagnostic))
            {
                outcome = OperatorOutcome.Rejected(diagnostic);
                return false;
            }
            // 这里只写候选。Host 提交成功后，存档才会读到这份快照。
            if (!context.TryWriteOutcome(CamContractIds.SnapshotSlotId, snapshot))
            {
                outcome = OperatorOutcome.Rejected(Error("Camera snapshot write was rejected."));
                return false;
            }
            outcome = OperatorOutcome.Success;
            return true;
        }

        /// <summary>从存档的 Durable 槽读取快照，交给 Director 校验并恢复。读取或应用失败时返回诊断。</summary>
        public bool TryRestore(in HostRestoreContext context, out CoCoDiagnostic diagnostic)
        {
            if (director == null || !context.IsValid ||
                !context.Reader.TryRead(CamContractIds.SnapshotSlotId, out CamSnapshotState snapshot))
            {
                diagnostic = CoCoDiagnostic.Error(CoCoDiagnosticDomain.Restore,
                    CoCoDiagnosticCode.MissingDescriptor, "Camera restore requires a Director and saved snapshot.");
                return false;
            }
            return director.SetState(in snapshot, out diagnostic);
        }

        #endregion

        #region Internal Logic

        static CameraOperator()
        {
            var builder = new HostOperatorBuilder();
            Requirement = builder.Require<CameraOperation>(CamContractIds.OperationId, CamContractIds.Fingerprint);
            builder.OwnOutcome(CamContractIds.SnapshotBlockId, CamContractIds.SnapshotSlotId,
                ContextProjection.Durable, ContextRestorePolicy.Stored,
                default(CamSnapshotState), CamContractIds.Fingerprint);
            Definition = builder.Freeze<CameraOperator>(CamContractIds.OperatorId);
        }

        private static CoCoDiagnostic Error(string message) => CoCoDiagnostic.Error(
            CoCoDiagnosticDomain.Operator, CoCoDiagnosticCode.OperatorExecutionFailed, message);

        #endregion
    }
}
