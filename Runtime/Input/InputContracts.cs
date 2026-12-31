using System;
using UnityEngine.InputSystem;

// InputReader 用动作和阶段通知输入订阅者，并通过存储接口读写按键覆盖的 JSON。
namespace CoCoFlow.Input
{
    #region Public API
    public readonly struct InputActionEvent
    {
        public InputActionEvent(InputAction action, InputActionPhase phase)
        {
            Action = action;
            Phase = phase;
        }

        public InputAction Action { get; }
        public InputActionPhase Phase { get; }
        public bool IsValid => Action != null &&
                               (Phase == InputActionPhase.Performed ||
                                Phase == InputActionPhase.Canceled);
    }

    public interface IInputBindingOverrideStore
    {
        bool TryLoad(string storageKey, out string overrideJson);

        bool TrySave(string storageKey, string overrideJson);
    }
    #endregion
}
