using CoCoFlow.StateGraph;
using UnityEditor;

// 编辑器加载时调用 CoreUnityIntegration 安装日志输出和监听者销毁判定。
namespace CoCoFlow.Editor.StateGraph
{
    #region Internal Logic
    internal static class CoreEditorIntegration
    {
        [InitializeOnLoadMethod]
        private static void Initialize() => CoreUnityIntegration.Install();
    }
    #endregion
}
