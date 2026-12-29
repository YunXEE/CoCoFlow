using System;
using CoCoFlow.Runtime.Core;

// 只引用 Core，保证普通脚本无需访问模块实现或内部日志输出端。
namespace CoCoFlow.CI
{
    public static class CoreApi
    {
        #region Public API

        public static void CheckEvents(CoCoEventCallback<int> onReply)
        {
            var listener = new LengthListener();
            var agent = new CoCoEventAgent();
            CoCoEventAddress address = CoCoEventBus.Subscribe<string>(listener);
            try
            {
                CoCoEventAddress reply = agent.Subscribe(onReply);
                CoCoEventBus.Publish("request", to: address, replyTo: reply);
            }
            finally
            {
                CoCoEventBus.Unsubscribe(listener);
                agent.UnsubscribeAll();
            }
        }

        public interface IReadOnlyScore { int Value { get; } }

        public static T GetService<T>() where T : class => CoCoServices.Get<T>();

        public static int? CheckService(IReadOnlyScore service, Action<int> onReady)
        {
            using var wait = CoCoServices.WaitFor<IReadOnlyScore>(ready => onReady(ready.Value));
            if (GetService<IReadOnlyScore>() is { } existing) return existing.Value;

            try
            {
                CoCoServices.Register(service);
                return CoCoServices.TryGet<IReadOnlyScore>(out var current) ? current.Value : null;
            }
            finally
            {
                CoCoServices.Unregister(service);
            }
        }

        public static void CancelWait(Action<IReadOnlyScore> onReady) =>
            CoCoServices.WaitFor(onReady).Dispose();

        public static void ResetSession() => CoCoServices.ClearAll();

        public static void CheckDiagnostics(Action<CoCoDiagnostic> inspect)
        {
            const CoCoDiagnosticDomain domain = CoCoDiagnosticDomain.Pooling;
            inspect(CoCoDiagnostic.None);
            inspect(CoCoDiagnostic.Info(domain, CoCoDiagnosticCode.PoolScopeClosing, "Closing"));
            inspect(CoCoDiagnostic.Warning(domain, CoCoDiagnosticCode.PooledHandleAlreadyReturned, "Already returned"));
            inspect(CoCoDiagnostic.Error(domain, CoCoDiagnosticCode.PoolNotReady, "Not ready"));
        }

        public static bool IsClosingFailure(bool succeeded, CoCoDiagnostic diagnostic, Action<string> display)
        {
            if (succeeded) return false;
            display(diagnostic.Message);
            return diagnostic.Domain == CoCoDiagnosticDomain.Pooling &&
                   diagnostic.Code == CoCoDiagnosticCode.PoolScopeClosing &&
                   diagnostic.Severity == CoCoDiagnosticSeverity.Information;
        }

        public static void WriteLogs(string message)
        {
            CoCoLog.Log(message);
            CoCoLog.Warning(message);
            CoCoLog.Error(message);
        }

        public static void ObserveErrors(Action operation, Action<string> display)
        {
            var agent = new CoCoEventAgent();
            try
            {
                agent.Subscribe((in CoCoLogEvent entry) =>
                {
                    if (entry.Level == CoCoLogLevel.Error) display(entry.Message);
                });
                operation();
            }
            finally
            {
                agent.UnsubscribeAll();
            }
        }

        #endregion

        #region Internal Logic

        private sealed class LengthListener : ICoCoEventListener<string>
        {
            public void OnEvent(in string value)
            {
                if (CoCoEventBus.Sender is { } sender)
                    CoCoEventBus.Publish(value.Length, to: sender);
            }
        }

        #endregion
    }
}
