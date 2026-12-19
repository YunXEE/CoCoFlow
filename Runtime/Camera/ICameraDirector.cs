using System;
using Unity.Cinemachine;

namespace CoCoFlow.Runtime.Camera
{
    /// <summary>一次选择变化的前后值。首次选中时旧值可为空，暂停或失去候选时新值可为空。</summary>
    public readonly struct CameraRigChangedEvent
    {
        /// <summary>保留两次选择的机位和虚拟相机，便于区分换机位和同机位切镜。</summary>
        public CameraRigChangedEvent(
            CameraRig previousRig,
            CameraRig activeRig,
            CinemachineVirtualCameraBase previousVirtualCamera,
            CinemachineVirtualCameraBase activeVirtualCamera)
        {
            PreviousRig = previousRig;
            ActiveRig = activeRig;
            PreviousVirtualCamera = previousVirtualCamera;
            ActiveVirtualCamera = activeVirtualCamera;
        }

        public CameraRig PreviousRig { get; }
        public CameraRig ActiveRig { get; }
        public CinemachineVirtualCameraBase PreviousVirtualCamera { get; }
        public CinemachineVirtualCameraBase ActiveVirtualCamera { get; }
    }

    /// <summary>管理机位选择。实际出画和混合由 CinemachineBrain 决定。</summary>
    public interface ICameraDirector
    {
        CameraRig ActiveRig { get; }
        CinemachineVirtualCameraBase ActiveVirtualCamera { get; }
        bool IsSchedulingSuspended { get; }

        /// <summary>更新选择后，机位或虚拟相机任一改变时触发。切换到同机位的另一台相机也会触发。</summary>
        event Action<CameraRigChangedEvent> ActiveRigChanged;

        /// <summary>按注册顺序加入候选。重复注册只刷新选择，保留原有的同优先级次序。</summary>
        void RegisterRig(CameraRig rig);

        /// <summary>移除已注册机位，清零其相机优先级后重新选择。</summary>
        void UnregisterRig(CameraRig rig);

        /// <summary>已注册机位的模式、相机或参与条件变化时，重新评估所有候选。</summary>
        void RefreshRig(CameraRig rig);

        /// <summary>改变单个机位的参与标志，保留注册次序。</summary>
        void SetRigActive(CameraRig rig, bool active);

        /// <summary>更新机位的候选优先级。只有胜出机位的当前相机会获得该值。</summary>
        void SetRigPriority(CameraRig rig, int priority);

        /// <summary>暂停时清零所有注册机位的相机优先级并清空选择。恢复时按当前配置重选。</summary>
        void SetSchedulingSuspended(bool suspended);
    }
}
