using CoCoFlow.Runtime.Camera.Contracts;
using UnityEngine;

// Host 每步通过 CameraIntent 采样 CinemachineBrain 输出相机的实际位姿，供 State 读取。
// 镜头混合期间，输出相机的位姿可能与 CameraDirector 刚选中的虚拟相机不同。
namespace CoCoFlow.Runtime.Camera
{
    [DisallowMultipleComponent]
    [AddComponentMenu("CoCoFlow/Camera/Camera Intent")]
    public sealed partial class CameraIntent : MonoBehaviour, CameraIntentContract
    {
        #region Internal Logic
        [SerializeField] private CameraDirector director;

        private bool Sample()
        {
            if (!isActiveAndEnabled || director == null || director.OutputCamera == null) return false;
            Transform output = director.OutputCamera.transform;
            Vector3 position = output.position;
            Vector3 rotation = output.eulerAngles;
            (PositionX, PositionY, PositionZ) = (position.x, position.y, position.z);
            (RotationX, RotationY, RotationZ) = (rotation.x, rotation.y, rotation.z);
            return true;
        }

        #endregion
    }
}
