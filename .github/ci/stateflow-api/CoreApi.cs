using CoCoFlow.Runtime.Core;

namespace CoCoFlow.CI
{
    public sealed class ExternalListener : ICoCoEventListener<string>
    {
        public void OnEvent(in string value)
        {
            if (CoCoEventBus.Sender is { } sender) CoCoEventBus.Publish(value.Length, to: sender);
        }

        public void Send()
        {
            CoCoEventAddress address = CoCoEventBus.Subscribe<string>(this);
            CoCoEventBus.Publish(7, replyTo: address);
            CoCoEventBus.Unsubscribe<string>(this);
        }
    }

    public static class CoreApi
    {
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
    }
}
