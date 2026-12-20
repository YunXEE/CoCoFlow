using CoCoFlow.Runtime.Core;

// 仅引用 Core 编译外部项目的事件、服务与诊断调用。
namespace CoCoFlow.CI
{
    public static class CoreApi
    {
        #region Public API
        public static void CheckEvents(ICoCoEventListener<string> listener)
        {
            CoCoEventAddress address = CoCoEventBus.Subscribe<string>(listener);
            if (CoCoEventBus.Sender is { } sender) CoCoEventBus.Publish(7, to: sender);
            else CoCoEventBus.Publish(7, replyTo: address);
            CoCoEventBus.Unsubscribe<string>(listener);
        }

        public static T GetService<T>() where T : class => CoCoServices.Get<T>();

        public static CoCoDiagnostic CheckService(object service)
        {
            using (CoCoServices.WaitFor<object>(ready => CoCoServices.Unregister(ready)))
                CoCoServices.Register(service);
            CoCoServices.TryGet<object>(out _);
            CoCoServices.Unregister(service);
            return CoCoDiagnostic.Error(CoCoDiagnosticDomain.Registry,
                CoCoDiagnosticCode.ManifestConflict, "Missing service");
        }
        #endregion
    }
}
