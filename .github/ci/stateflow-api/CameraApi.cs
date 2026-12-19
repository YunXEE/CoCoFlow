using CoCoFlow.Runtime.Camera.Contracts;
using CoCoFlow.Runtime.StateGraph;

// 模拟外部玩法程序集读取相机位姿、写入机位请求和访问快照，验证这些操作只需引用纯契约。
namespace CoCoFlow.CI
{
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
