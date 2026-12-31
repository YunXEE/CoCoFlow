using System;
using System.Threading;
using UnityEngine;

// Unity 初始化时记录主线程编号，供区域运行时和需求作用域检查调用线程。
namespace CoCoFlow.Map
{
    #region Internal Logic
    internal static class RegionMainThreadGuard
    {
        private static int mainThreadId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureRuntimeMainThread()
        {
            Volatile.Write(
                ref mainThreadId,
                Environment.CurrentManagedThreadId);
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
                    "The Map Region Unity main-thread guard was initialized from another thread.");
            }
        }
    }
    #endregion
}
