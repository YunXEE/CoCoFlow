using CoCoFlow.Runtime.Modules.Input;
using UnityEngine;
using UnityEngine.InputSystem;

// CameraAimCoupler 从 InputReader 读取 Look 动作，累积水平转角并限制俯仰角。
// 联动目标通常跟随完整的瞄准方向。目标是祖先节点时，只同步水平转角，再恢复瞄准节点的世界朝向。
namespace CoCoFlow.Runtime.Camera
{
    public sealed class CameraAimCoupler : MonoBehaviour
    {
        [Header("Input")]
        [SerializeField] private InputReader inputReader;
        [SerializeField] private InputActionReference lookAction;
        [SerializeField] private Vector2 lookSensitivity = new Vector2(180f, 120f);
        [SerializeField] private Vector2 pitchRange = new Vector2(-70f, 70f);

        [Header("Sync")]
        [SerializeField] private Transform syncTarget;
        [SerializeField] private bool coupled;

        private float _yaw;
        private float _pitch;

        public bool Coupled => coupled;
        public Transform SyncTarget => syncTarget;
        public Vector2 LookSensitivity => lookSensitivity;
        public Vector2 PitchRange => pitchRange;

        private void Update()
        {
            SampleInput(Time.deltaTime);
        }

        private void OnValidate()
        {
            if (pitchRange.x > pitchRange.y)
            {
                (pitchRange.x, pitchRange.y) = (pitchRange.y, pitchRange.x);
            }

            _pitch = ClampPitch(_pitch);
        }

        #region Public API

        /// <summary>控制后续瞄准变化是否同步到目标，关闭后仍可独立瞄准。</summary>
        public void SetCoupled(bool value)
        {
            coupled = value;
        }

        /// <summary>设置同步目标。祖先只跟随水平转向，其他目标接收完整世界旋转。</summary>
        public void SetSyncTarget(Transform target)
        {
            syncTarget = target;
        }

        /// <summary>指定读取 Look 动作的输入源。未绑定时跳过逐帧输入。</summary>
        public void SetInputReader(InputReader reader)
        {
            inputReader = reader;
        }

        /// <summary>指定由 InputReader 读取的二维动作，读取失败时保持当前瞄准角。</summary>
        public void SetLookAction(InputActionReference actionReference)
        {
            lookAction = actionReference;
        }

        /// <summary>按度设置本地水平角与俯仰角，限制俯仰后立即应用并按需同步。</summary>
        public void SetLookAngles(float yaw, float pitch)
        {
            _yaw = yaw;
            _pitch = ClampPitch(pitch);
            ApplyAimRotation();
        }

        #endregion

        #region Internal Logic

        private void SampleInput(float deltaTime)
        {
            if (inputReader == null ||
                !inputReader.TryReadValue(lookAction, out Vector2 look))
            {
                return;
            }

            _yaw += look.x * lookSensitivity.x * deltaTime;
            _pitch = ClampPitch(_pitch - look.y * lookSensitivity.y * deltaTime);

            ApplyAimRotation();
        }

        private void ApplyAimRotation()
        {
            transform.localRotation = Quaternion.Euler(_pitch, _yaw, 0f);
            if (!coupled || syncTarget == null) return;

            if (IsAncestor(syncTarget, transform))
            {
                SyncAncestorRotation();
            }
            else
            {
                syncTarget.rotation = transform.rotation;
            }
        }

        private void SyncAncestorRotation()
        {
            var aimWorldRotation = transform.rotation;
            float yawDelta = GetHorizontalYawDelta(syncTarget, aimWorldRotation);
            if (!Mathf.Approximately(yawDelta, 0f))
            {
                syncTarget.rotation =
                    Quaternion.AngleAxis(yawDelta, syncTarget.up) * syncTarget.rotation;
            }

            transform.rotation = aimWorldRotation;
            CacheLookAnglesFromLocalRotation();
        }

        private float ClampPitch(float value)
        {
            return Mathf.Clamp(value, pitchRange.x, pitchRange.y);
        }

        private void CacheLookAnglesFromLocalRotation()
        {
            var euler = transform.localRotation.eulerAngles;
            _yaw = NormalizeAngle(euler.y);
            _pitch = ClampPitch(NormalizeAngle(euler.x));
        }

        private static float GetHorizontalYawDelta(
            Transform target,
            Quaternion aimWorldRotation)
        {
            var up = target.up;
            var currentForward = Vector3.ProjectOnPlane(target.forward, up);
            var aimForward = Vector3.ProjectOnPlane(aimWorldRotation * Vector3.forward, up);
            if (currentForward.sqrMagnitude <= Mathf.Epsilon ||
                aimForward.sqrMagnitude <= Mathf.Epsilon)
            {
                return 0f;
            }

            return Vector3.SignedAngle(currentForward, aimForward, up);
        }

        private static bool IsAncestor(Transform candidate, Transform child)
        {
            var parent = child.parent;
            while (parent != null)
            {
                if (parent == candidate) return true;

                parent = parent.parent;
            }

            return false;
        }

        private static float NormalizeAngle(float value)
        {
            while (value > 180f)
            {
                value -= 360f;
            }

            while (value < -180f)
            {
                value += 360f;
            }

            return value;
        }

        #endregion
    }
}
