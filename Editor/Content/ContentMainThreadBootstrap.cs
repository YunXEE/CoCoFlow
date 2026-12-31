using CoCoFlow.Content;
using UnityEditor;

// 编辑器加载时为内容模块登记当前线程，供编辑模式下的主线程检查使用。
namespace CoCoFlow.Editor.Content
{
    #region Internal Logic
    [InitializeOnLoad]
    internal static class ContentMainThreadBootstrap
    {
        static ContentMainThreadBootstrap()
        {
            ContentMainThreadGuard.CaptureCurrentThread();
        }
    }
    #endregion
}
