using System.Collections.Generic;
using CoCoFlow.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

// 场景组件通过 ContentHost 初始化内容后端、创建作用域，并在宿主销毁时关闭运行时。
namespace CoCoFlow.Content
{
    #region Public API
    [DisallowMultipleComponent]
    [MovedFrom(true, sourceClassName: "CoCoContentHost")]
    public sealed class ContentHost : MonoBehaviour
    {
        [SerializeField] private MonoBehaviour[] backendComponents =
            System.Array.Empty<MonoBehaviour>();
        [SerializeField, Min(1)] private int diagnosticCapacity = 256;
        [SerializeField] private bool captureLeaseStacks = true;
        [SerializeField] private bool captureLeaseStacksInRelease;

        public ContentRuntime Runtime { get; private set; }
        public CoCoDiagnostic LastDiagnostic { get; private set; }
        public bool IsInitialized => Runtime != null && !Runtime.IsDisposed;

        private void Awake()
        {
            if (TryInitialize(out CoCoDiagnostic diagnostic)) return;

            Debug.LogError(
                "ContentHost initialization failed: " + diagnostic.Message,
                this);
        }

        public bool TryInitialize(out CoCoDiagnostic diagnostic)
        {
            if (Runtime != null)
            {
                diagnostic = Runtime.IsDisposed
                    ? ContentErrors.RuntimeDisposed()
                    : CoCoDiagnostic.None;
                LastDiagnostic = diagnostic;
                return !Runtime.IsDisposed;
            }

            var additionalBackends = new List<IContentBackend>(backendComponents.Length);
            foreach (MonoBehaviour component in backendComponents)
            {
                if (component == null) continue;
                if (!(component is IContentBackend backend))
                {
                    diagnostic = ContentErrors.InvalidReference(
                        "Every ContentHost backend component must implement IContentBackend.");
                    LastDiagnostic = diagnostic;
                    return false;
                }

                additionalBackends.Add(backend);
            }

            bool enableStacks = captureLeaseStacks &&
                                (Debug.isDebugBuild || captureLeaseStacksInRelease);
            if (!ContentRuntime.TryCreate(
                    additionalBackends,
                    diagnosticCapacity,
                    enableStacks,
                    out ContentRuntime runtime,
                    out diagnostic))
            {
                LastDiagnostic = diagnostic;
                return false;
            }

            Runtime = runtime;
            LastDiagnostic = CoCoDiagnostic.None;
            return true;
        }

        public bool TryCreateScope(
            ContentOwnerId ownerId,
            out ContentScope scope,
            out CoCoDiagnostic diagnostic)
        {
            if (Runtime == null && !TryInitialize(out diagnostic))
            {
                scope = null;
                return false;
            }

            bool succeeded = Runtime.TryCreateScope(ownerId, out scope, out diagnostic);
            LastDiagnostic = diagnostic;
            return succeeded;
        }

        public async UniTask<CoCoDiagnostic> ShutdownAsync()
        {
            if (Runtime == null) return CoCoDiagnostic.None;

            LastDiagnostic = await Runtime.ShutdownAsync();
            return LastDiagnostic;
        }

        private void OnDestroy()
        {
            ShutdownAsync().Forget();
        }

        private void OnValidate()
        {
            if (diagnosticCapacity < 1) diagnosticCapacity = 1;
        }
    }
    #endregion
}
