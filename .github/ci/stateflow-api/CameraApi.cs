using CoCoFlow.Runtime.Camera.Contracts;
using CoCoFlow.Runtime.StateGraph;

namespace CoCoFlow.CI
{
    // 仅引用纯契约，确保玩法程序集无需引用 Cinemachine 或场景组件。
    [State("ExternalCamera")]
    public sealed class ExternalCameraState : StateLogic, IStateUpdate
    {
        [Intent] public CameraIntentContract Pose { get; set; }
        [Operation] public CameraOperation Shot { get; set; }

        void IStateUpdate.Update(StateExecutionContext context)
        {
            float x = Pose.PositionX, y = Pose.PositionY, z = Pose.PositionZ;
            float pitch = Pose.RotationX, yaw = Pose.RotationY, roll = Pose.RotationZ;
            Shot.RigId = 1001;
            Shot.Active = true;
            Shot.Priority = 60;
            Shot.CameraId = 2003;
            Shot.SchedulingEnabled = true;

            CamSnapshotState snapshot = default;
            var rig = new CamRigState { RigId = 1001, Active = true, Priority = 60, CameraId = 2003 };
            if (snapshot.TryAddRig(in rig))
                snapshot.TryGetRig(0, out CamRigState saved);
        }
    }
}
