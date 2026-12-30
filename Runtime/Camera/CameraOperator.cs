using CoCoFlow.Core;
using CoCoFlow.StateGraph;
using CoCoFlow.Runtime.StateGraph;
using CoCoFlow.Camera;
using UnityEngine;

// CameraOperator 把 State 本步启用的机位请求交给 CameraDirector，再将相机快照写入候选 Context。
// 即使本步没有启用请求，也要记录场景中的变化。存档取最近提交的快照，读档时交回 CameraDirector 恢复。
namespace CoCoFlow.Runtime.Camera
{
    [DisallowMultipleComponent]
    [AddComponentMenu("CoCoFlow/Camera/Camera Operator")]
    public sealed class CameraOperator : MonoBehaviour, IHostPersistenceRestoreOperator
    {
        #region Public API

        public OperatorDescriptor Descriptor => Definition.Descriptor;

        /// <summary>仅应用已启用的请求，随后捕获现场并写入候选槽。若取不到请求条目，或应用、捕获、写入任一步失败，则拒绝执行并返回诊断。</summary>
        public bool TryExecute(in OperatorExecutionContext context, out OperatorOutcome outcome)
        {
            if (director == null || !context.IsValid ||
                !context.TryGet(Descriptor.Requires[0], out OperationEntry<CameraOperation> request))
            {
                outcome = OperatorOutcome.Rejected(Error("Camera execution requires a Director and valid request."));
                return false;
            }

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

        [SerializeField] private CameraDirector director;
        [OperatorDefinition]
        private static HostOperatorDefinition Definition { get; } =
            HostOperatorDefinition.For<CameraOperator, CameraOperation, CamSnapshotState>(
                CamContractIds.OperatorId, CamContractIds.OperationId, CamContractIds.Fingerprint,
                CamContractIds.SnapshotBlockId, CamContractIds.SnapshotSlotId);

        private static CoCoDiagnostic Error(string message) => CoCoDiagnostic.Error(
            CoCoDiagnosticDomain.Operator, CoCoDiagnosticCode.OperatorExecutionFailed, message);

        #endregion
    }
}
