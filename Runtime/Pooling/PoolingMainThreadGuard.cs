using System;
using System.Threading;
using UnityEngine;

// Unity 初始化时记录主线程编号，供池运行时和作用域在操作实例前检查。
namespace CoCoFlow.Pooling
{
    #region Internal Logic
    internal static class PoolingMainThreadGuard
    {
        private static int mainThreadId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureRuntimeMainThread()
        {
            Volatile.Write(ref mainThreadId, Environment.CurrentManagedThreadId);
        }

        internal static int MainThreadId => Volatile.Read(ref mainThreadId);

        internal static bool IsMainThread =>
            MainThreadId != 0 &&
            Environment.CurrentManagedThreadId == MainThreadId;

        internal static void CaptureCurrentThread()
        {
            int currentThreadId = Environment.CurrentManagedThreadId;
            int capturedThreadId = Interlocked.CompareExchange(
                ref mainThreadId,
                currentThreadId,
                0);
            if (capturedThreadId != 0 && capturedThreadId != currentThreadId)
            {
                throw new InvalidOperationException(
                    "The Pooling Unity main-thread guard was initialized from another thread.");
            }
        }
    }
    #endregion
}
