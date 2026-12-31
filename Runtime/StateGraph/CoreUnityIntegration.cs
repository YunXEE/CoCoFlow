using CoCoFlow.Core;
using UnityEngine;

// Unity 注册子系统时清空上一轮服务和等待队列，再为 Core 安装日志输出和监听者销毁判定。
namespace CoCoFlow.StateGraph
{
    #region Internal Logic
    /// <summary>在 Unity 初始化时安装日志输出和已销毁监听器的判定。</summary>
    internal static class CoreUnityIntegration
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void InitializePlaySession()
        {
            CoCoServices.ClearAll();
            Install();
        }

        internal static void Install()
        {
            CoCoLog.WarningSink = Debug.LogWarning;
            CoCoLog.ErrorSink = Debug.LogError;
            CoCoEventBus.IsDestroyedListener = listener =>
                listener is Object unityObject && unityObject == null;
        }
    }
    #endregion
}
