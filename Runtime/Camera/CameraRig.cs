using System;
using System.Collections.Generic;
using CoCoFlow.Runtime.Core;
using Unity.Cinemachine;
using UnityEngine;

namespace CoCoFlow.Runtime.Camera
{
    /// <summary>将项目定义的模式名绑定到一台虚拟相机。</summary>
    [Serializable]
    public sealed class CameraRigCameraEntry
    {
        [SerializeField] private string modeId;
        [SerializeField] private CinemachineVirtualCameraBase camera;

        /// <summary>创建空条目，供 Inspector 填写模式和相机。</summary>
        public CameraRigCameraEntry() { }

        /// <summary>保存模式名和相机引用，供机位按名称查找。</summary>
        public CameraRigCameraEntry(
            string modeId,
            CinemachineVirtualCameraBase camera)
        {
            this.modeId = modeId;
            this.camera = camera;
        }

        public string ModeId => modeId;
        public CinemachineVirtualCameraBase Camera => camera;

        internal void SetCamera(CinemachineVirtualCameraBase virtualCamera)
        {
            camera = virtualCamera;
        }
    }

    /// <summary>维护一组模式与相机。机位参与调度且当前模式能解析到相机时才有资格胜出。</summary>
    public sealed class CameraRig : MonoBehaviour
    {
        [Header("Identity")]
        [SerializeField] private string rigId;

        [Header("Scheduling")]
        [SerializeField] private int priority = 10;
        [SerializeField] private bool isActive = true;
        [SerializeField] private bool registerOnEnable = true;
        [SerializeField] private MonoBehaviour cameraDirector;

        [Header("Current Mode")]
        [SerializeField] private string currentModeId;

        [Header("Virtual Cameras")]
        [SerializeField] private List<CameraRigCameraEntry> cameras =
            new List<CameraRigCameraEntry>();

        private ICameraDirector _director;
        private IDisposable _directorWait;
        private bool _isRegistered;

        /// <summary>场景侧的字符串标识，留空时使用对象名。离散请求使用 Director 映射表里的数字 ID。</summary>
        public string RigId => string.IsNullOrWhiteSpace(rigId) ? name : rigId;
        public int Priority => priority;
        public bool IsActive => isActive;
        public bool IsAvailable => isActive && isActiveAndEnabled && CurrentCamera != null;
        public bool IsRegistered => _isRegistered;
        public string CurrentModeId => currentModeId;
        public CinemachineVirtualCameraBase CurrentCamera => ResolveCamera(currentModeId);

        private List<CameraRigCameraEntry> Cameras
        {
            get
            {
                if (cameras == null)
                {
                    cameras = new List<CameraRigCameraEntry>();
                }

                return cameras;
            }
        }

        private void OnEnable()
        {
            if (registerOnEnable)
            {
                RegisterRig();
            }
        }

        private void OnDisable()
        {
            UnregisterRig();
        }

        #region Public API

        /// <summary>更改场景标识并通知调度器，已有数字映射仍指向同一组件。</summary>
        public void SetRigId(string id)
        {
            rigId = id;
            NotifyRigChanged();
        }

        /// <summary>改变候选优先级，已注册的机位会通知调度器重选。</summary>
        public void SetPriority(int value)
        {
            if (priority == value) return;

            priority = value;
            NotifyRigChanged();
        }

        /// <summary>控制是否参与调度，关闭后仍保留注册和模式。</summary>
        public void SetActive(bool active)
        {
            if (isActive == active) return;

            isActive = active;
            NotifyRigChanged();
        }

        /// <summary>选择模式并清除旧相机的优先级。空白或未映射的模式会使机位暂时失去候选资格。</summary>
        public void SetMode(string modeId)
        {
            var nextModeId = string.IsNullOrWhiteSpace(modeId)
                ? string.Empty
                : modeId;
            if (string.Equals(currentModeId, nextModeId, StringComparison.Ordinal)) return;

            var previousCamera = CurrentCamera;
            currentModeId = nextModeId;
            if (previousCamera != CurrentCamera && previousCamera != null)
            {
                previousCamera.Priority = 0;
            }

            NotifyRigChanged();
        }

        /// <summary>添加或替换模式绑定。忽略空白模式名，替换时清除旧相机的优先级。</summary>
        public void SetCamera(
            string modeId,
            CinemachineVirtualCameraBase virtualCamera)
        {
            if (string.IsNullOrWhiteSpace(modeId)) return;

            var previousCamera = ResolveCamera(modeId);
            var entry = FindCameraEntry(modeId);
            if (entry != null)
            {
                entry.SetCamera(virtualCamera);
            }
            else
            {
                Cameras.Add(new CameraRigCameraEntry(modeId, virtualCamera));
            }

            // 旧相机已离开模式表，下一轮遍历无法再清理它。
            if (previousCamera != virtualCamera && previousCamera != null)
            {
                previousCamera.Priority = 0;
            }

            NotifyRigChanged();
        }

        /// <summary>按区分大小写的模式名查找第一条匹配记录，找不到相机时返回 null。</summary>
        public CinemachineVirtualCameraBase GetCamera(string modeId)
        {
            return ResolveCamera(modeId);
        }

        /// <summary>只有模式匹配且绑定的相机仍存在时才返回 true。</summary>
        public bool TryGetCamera(
            string modeId,
            out CinemachineVirtualCameraBase virtualCamera)
        {
            virtualCamera = ResolveCamera(modeId);
            return virtualCamera != null;
        }

        /// <summary>解除旧注册或等待，切换显式调度器。原已注册或符合自动注册条件时重新注册。</summary>
        public void SetCameraDirector(MonoBehaviour director)
        {
            bool wasRegistered = _isRegistered;
            if (wasRegistered)
            {
                UnregisterRig();
            }
            else
            {
                _directorWait?.Dispose();
                _directorWait = null;
            }

            cameraDirector = director;
            _director = null;

            if (wasRegistered || isActiveAndEnabled && registerOnEnable)
            {
                RegisterRig();
            }
        }

        /// <summary>优先解析已绑定的调度器。未指定组件且服务尚未就绪时等待服务，重复注册仅刷新。</summary>
        public void RegisterRig()
        {
            if (_isRegistered)
            {
                NotifyRigChanged();
                return;
            }

            var director = ResolveDirector();
            if (director == null)
            {
                WaitForDirector();
                return;
            }

            director.RegisterRig(this);
            _director = director;
            _isRegistered = true;
        }

        /// <summary>取消等待，向可用的调度器注销，并清零机位下所有相机的优先级。</summary>
        public void UnregisterRig()
        {
            _directorWait?.Dispose();
            _directorWait = null;

            var director = ResolveDirector();
            if (_isRegistered && director != null)
            {
                director.UnregisterRig(this);
            }

            ClearRuntimePriorities();
            _isRegistered = false;
        }

        #endregion

        #region Internal Logic

        internal void ApplyRuntimePriority()
        {
            ClearRuntimePriorities();
            var currentCamera = CurrentCamera;
            if (currentCamera != null)
            {
                currentCamera.Priority = priority;
            }
        }

        internal void ClearRuntimePriorities()
        {
            foreach (var entry in Cameras)
            {
                ClearCameraPriority(entry?.Camera);
            }
        }

        private void NotifyRigChanged()
        {
            // 首次注册会用当前配置参与选择，之前的设置无需单独刷新。
            if (!_isRegistered) return;

            var director = ResolveDirector();
            director?.RefreshRig(this);
        }

        private CinemachineVirtualCameraBase ResolveCamera(string modeId)
        {
            var entry = FindCameraEntry(modeId);
            return entry?.Camera;
        }

        private CameraRigCameraEntry FindCameraEntry(string modeId)
        {
            if (string.IsNullOrWhiteSpace(modeId)) return null;

            foreach (var entry in Cameras)
            {
                if (entry != null &&
                    string.Equals(entry.ModeId, modeId, StringComparison.Ordinal))
                {
                    return entry;
                }
            }

            return null;
        }

        private ICameraDirector ResolveDirector()
        {
            if (IsDirectorAvailable(_director)) return _director;

            _director = null;

            if (cameraDirector is ICameraDirector explicitDirector &&
                IsDirectorAvailable(explicitDirector))
            {
                _director = explicitDirector;
                return _director;
            }

            if (CoCoServices.TryGet(out ICameraDirector serviceDirector) &&
                IsDirectorAvailable(serviceDirector))
            {
                _director = serviceDirector;
            }

            return _director;
        }

        private void WaitForDirector()
        {
            // 只为没有显式组件的机位订阅一次，禁用或换绑时取消。
            if (cameraDirector != null || _directorWait != null) return;

            _directorWait = CoCoServices.WaitFor<ICameraDirector>(director =>
            {
                if (!IsDirectorAvailable(director)) return;

                _director = director;
                _directorWait = null;

                if (isActiveAndEnabled && !_isRegistered)
                {
                    RegisterRig();
                }
            });
        }

        private static void ClearCameraPriority(CinemachineVirtualCameraBase virtualCamera)
        {
            if (virtualCamera != null)
            {
                virtualCamera.Priority = 0;
            }
        }

        private static bool IsDirectorAvailable(ICameraDirector director)
        {
            if (director == null) return false;

            if (director is Behaviour behaviour)
            {
                return behaviour != null && behaviour.isActiveAndEnabled;
            }

            if (director is UnityEngine.Object unityObject)
            {
                return unityObject != null;
            }

            return true;
        }

        #endregion
    }
}
