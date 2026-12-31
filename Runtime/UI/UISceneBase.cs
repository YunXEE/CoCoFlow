using UnityEngine;
using CoCoFlow.Core;

// 场景 UI 为子控件提供独立于面板栈的宿主，在启用和停用时管理事件订阅。
namespace CoCoFlow.UI
{
    /// <summary>
    /// 世界 3D UI 容器基类（不参与 Stack 栈管理）。
    /// 通常挂载在 Canvas (World Space) 下。
    /// </summary>
    [RequireComponent(typeof(CanvasGroup))]
    public abstract class UISceneBase : MonoBehaviour
    {
        private CanvasGroup _canvasGroup;
        private readonly CoCoEventAgent _eventAgent = new CoCoEventAgent();

        public string SceneUIName => gameObject.name;
        public bool IsActive => gameObject.activeInHierarchy;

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
        }

        protected virtual void OnDestroy()
        {
            _eventAgent.UnsubscribeAll();
        }

        #region Internal Logic
        /// <summary>
        /// 绑定该 World UI 关心的事件，由子类实现
        /// </summary>
        protected abstract void BindEvents();
        #endregion
    }
}
