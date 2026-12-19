using CoCoFlow.Runtime.StateGraph;
using CoCoFlow.Runtime.Camera.Contracts;
using UnityEngine;

// Host 每步通过 CameraIntent 采样 CinemachineBrain 输出相机的实际位姿，供 State 读取。
// 镜头混合期间，输出相机的位姿可能与 CameraDirector 刚选中的虚拟相机不同。
namespace CoCoFlow.Runtime.Camera
{
    [DisallowMultipleComponent]
    [AddComponentMenu("CoCoFlow/Camera/Camera Intent")]
    public sealed class CameraIntent : MonoBehaviour, IIntentFrameSource<CameraIntentContract>
    {
        [SerializeField] private CameraDirector director;

        #region Public API

        /// <summary>读取输出相机的世界位置和世界欧拉角。组件未启用、缺少 Director 或无输出相机时返回 false，输出为默认值。</summary>
        public bool TrySample(in TickFrame tickFrame, out CameraIntentContract intent)
        {
            intent = default;
            if (!isActiveAndEnabled || director == null || director.OutputCamera == null) return false;
            Transform output = director.OutputCamera.transform;
            Vector3 position = output.position;
            Vector3 rotation = output.eulerAngles;
            intent = new CameraIntentContract
            {
                PositionX = position.x, PositionY = position.y, PositionZ = position.z,
                RotationX = rotation.x, RotationY = rotation.y, RotationZ = rotation.z
            };
            return true;
        }

        #endregion
    }
}
