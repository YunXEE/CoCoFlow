using CoCoFlow.Pooling;
using UnityEditor;

// 编辑器加载时为对象池模块登记主线程，供编辑模式下的池操作检查调用线程。
namespace CoCoFlow.Editor.Pooling
{
    #region Internal Logic
    [InitializeOnLoad]
    internal static class PoolingMainThreadBootstrap
    {
        static PoolingMainThreadBootstrap()
        {
            PoolingMainThreadGuard.CaptureCurrentThread();
        }
    }
    #endregion
}
