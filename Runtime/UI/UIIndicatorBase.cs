using UnityEngine;
using CoCoFlow.Core;

// 独立指示器在启用时绑定事件，停用时清理订阅，编辑器可查看最近收到的数据。
namespace CoCoFlow.UI
{
    /// <summary>
    /// 指示器基类：用于场景血条、体力条、交互提示词等不参与栈管理的独立 UI
    /// </summary>
    [RequireComponent(typeof(CanvasGroup))]
    public abstract class UIIndicatorBase : MonoBehaviour
    {
        private CanvasGroup _canvasGroup;
        private readonly CoCoEventAgent _eventAgent = new CoCoEventAgent();

        public string LastReceivedDataLog { get; private set; } = "None";

        protected virtual void Awake()
        {
            _canvasGroup = GetComponent<CanvasGroup>();
        }

        protected virtual void OnEnable()
        {
            BindEvents();
        }

        protected virtual void OnDisable()
        {
            _eventAgent.UnsubscribeAll();
            LastReceivedDataLog = "Disabled";
        }

        protected virtual void OnDestroy()
        {
            _eventAgent.UnsubscribeAll();
        }

        #region Internal Logic
        /// <summary>
        /// 子类必须实现此方法来订阅自己关心的事件
        /// </summary>
        protected abstract void BindEvents();

        protected void LogEventData(string dataStr)
        {
#if UNITY_EDITOR
            LastReceivedDataLog = $"[{System.DateTime.Now:HH:mm:ss}] {dataStr}";
#endif
        }
        #endregion
    }
}
