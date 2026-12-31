using System;
using System.Threading;
using CoCoFlow.Core;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;

// ContentRuntime 选中 Addressables 后端时，按地址加载资源或附加场景，并把对应句柄的释放操作交给运行时。
namespace CoCoFlow.Content
{
    #region Public API
    /// <summary>
    /// Optional Addressables adapter. Addressables operation handles remain owned by
    /// the backend resource's private release closure and never cross the Content API.
    /// </summary>
    [AddComponentMenu("CoCoFlow/Content/Addressables Content Backend")]
    [DisallowMultipleComponent]
    public sealed class AddressablesContentBackend : MonoBehaviour, IContentBackend
    {
        private static readonly ContentBackendId Id = CreateBackendId();

        public ContentBackendId BackendId => Id;

        public bool CanHandle(ContentReference reference) =>
            reference.IsValid && reference.SourceKind == ContentSourceKind.Addressables;

        public async UniTask<ContentBackendLoadResult> LoadAsync(
            ContentBackendRequest request,
            CancellationToken lifetimeCancellationToken)
        {
            // Addressables operations cannot be cancelled reliably. ContentRuntime owns
            // lifetime cancellation and reclaims a resource that completes after teardown.
            _ = lifetimeCancellationToken;

            if (!CanHandle(request.Reference))
            {
                return ContentBackendLoadResult.Failure(Error(
                    CoCoDiagnosticCode.InvalidContentReference,
                    "Addressables backend requires one valid Addressables ContentReference."));
            }

            try
            {
                switch (request.Reference.Kind)
                {
                    case ContentKind.Asset:
                    case ContentKind.PrefabSource:
                        return await LoadObjectAsync(request.Reference);
                    case ContentKind.AdditiveScene:
                        return await LoadSceneAsync(request.Reference);
                    default:
                        return ContentBackendLoadResult.Failure(Error(
                            CoCoDiagnosticCode.InvalidContentReference,
                            "Addressables backend does not support the requested Content kind."));
                }
            }
            catch (Exception exception)
            {
                return ContentBackendLoadResult.Failure(Error(
                    CoCoDiagnosticCode.ContentLoadFailed,
                    "Addressables load failed before a resource became owned: " +
                    exception.Message));
            }
        }

        private static async UniTask<ContentBackendLoadResult> LoadObjectAsync(
            ContentReference reference)
        {
            AsyncOperationHandle<UnityEngine.Object> handle = default;
            bool ownsHandle = false;
            try
            {
                handle = Addressables.LoadAssetAsync<UnityEngine.Object>(reference.Location);
                ownsHandle = true;
                AddressablesCompletion<UnityEngine.Object> completion =
                    await ObserveAsync(handle);
                if (!completion.Succeeded || completion.Result == null)
                {
                    string reason = completion.ErrorMessage;
                    return ContentBackendLoadResult.FailureWithCleanup(Error(
                        CoCoDiagnosticCode.ContentLoadFailed,
                        "Addressables could not load Content '" + reference.Id + "' from '" +
                        reference.Location + "'. " + reason),
                        () => ReleaseFailedLoadAsync(
                            reference.Id,
                            "Asset/Prefab Source",
                            handle));
                }

                UnityEngine.Object value = completion.Result;
                ContentBackendLoadResult result = ContentBackendLoadResult.Success(
                    value,
                    () => ReleaseObjectAsync(reference.Id, handle));
                ownsHandle = false;
                return result;
            }
            catch (Exception exception)
            {
                if (ownsHandle)
                {
                    return ContentBackendLoadResult.FailureWithCleanup(Error(
                            CoCoDiagnosticCode.ContentLoadFailed,
                            "Addressables could not load Content '" + reference.Id + "'. " +
                            exception.Message),
                        () => ReleaseFailedLoadAsync(
                            reference.Id,
                            "Asset/Prefab Source",
                            handle));
                }

                return ContentBackendLoadResult.Failure(Error(
                    CoCoDiagnosticCode.ContentLoadFailed,
                    "Addressables could not load Content '" + reference.Id + "'. " +
                    exception.Message));
            }
        }

        private static async UniTask<ContentBackendLoadResult> LoadSceneAsync(
            ContentReference reference)
        {
            AsyncOperationHandle<SceneInstance> handle = default;
            bool ownsHandle = false;
            try
            {
                handle = Addressables.LoadSceneAsync(
                    reference.Location,
                    LoadSceneMode.Additive,
                    true);
                ownsHandle = true;
                AddressablesCompletion<SceneInstance> completion = await ObserveAsync(handle);
                if (!completion.Succeeded)
                {
                    string reason = completion.ErrorMessage;
                    return ContentBackendLoadResult.FailureWithCleanup(Error(
                        CoCoDiagnosticCode.ContentLoadFailed,
                        "Addressables could not load additive Scene Content '" +
                        reference.Id + "' from '" + reference.Location + "'. " + reason),
                        () => ReleaseFailedLoadAsync(
                            reference.Id,
                            "additive Scene",
                            handle));
                }

                Scene scene = completion.Result.Scene;
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    return ContentBackendLoadResult.FailureWithCleanup(Error(
                        CoCoDiagnosticCode.ContentLoadFailed,
                        "Addressables returned an invalid or unloaded Scene for Content '" +
                        reference.Id + "' from '" + reference.Location + "'."),
                        () => ReleaseFailedLoadAsync(
                            reference.Id,
                            "additive Scene",
                            handle));
                }

                ContentBackendLoadResult result = ContentBackendLoadResult.Success(
                    scene,
                    () => ReleaseSceneAsync(reference.Id, handle));
                ownsHandle = false;
                return result;
            }
            catch (Exception exception)
            {
                if (ownsHandle)
                {
                    return ContentBackendLoadResult.FailureWithCleanup(Error(
                            CoCoDiagnosticCode.ContentLoadFailed,
                            "Addressables could not load additive Scene Content '" +
                            reference.Id + "'. " + exception.Message),
                        () => ReleaseFailedLoadAsync(
                            reference.Id,
                            "additive Scene",
                            handle));
                }

                return ContentBackendLoadResult.Failure(Error(
                    CoCoDiagnosticCode.ContentLoadFailed,
                    "Addressables could not load additive Scene Content '" +
                    reference.Id + "'. " + exception.Message));
            }
        }

        private static UniTask<CoCoDiagnostic> ReleaseObjectAsync(
            ContentId contentId,
            AsyncOperationHandle<UnityEngine.Object> handle)
        {
            try
            {
                if (!handle.IsValid())
                {
                    return UniTask.FromResult(Error(
                        CoCoDiagnosticCode.ContentReleaseFailed,
                        "Addressables Asset/Prefab Source handle for Content '" + contentId +
                        "' was invalid before release."));
                }

                Addressables.Release(handle);
                return UniTask.FromResult(CoCoDiagnostic.None);
            }
            catch (Exception exception)
            {
                return UniTask.FromResult(Error(
                    CoCoDiagnosticCode.ContentReleaseFailed,
                    "Addressables could not release Asset/Prefab Source Content '" + contentId +
                    "'. " + exception.Message));
            }
        }

        private static async UniTask<CoCoDiagnostic> ReleaseSceneAsync(
            ContentId contentId,
            AsyncOperationHandle<SceneInstance> handle)
        {
            if (!handle.IsValid())
            {
                return Error(
                    CoCoDiagnosticCode.ContentReleaseFailed,
                    "Addressables Scene handle for Content '" + contentId +
                    "' was invalid before unload.");
            }

            AsyncOperationHandle<SceneInstance> unloadHandle = default;
            CoCoDiagnostic diagnostic;
            try
            {
                // Keep the unload-operation handle valid until ObserveAsync has
                // captured completion, then release that operation explicitly.
                unloadHandle = Addressables.UnloadSceneAsync(handle, false);
                AddressablesCompletion<SceneInstance> completion =
                    await ObserveAsync(unloadHandle);
                diagnostic = completion.Succeeded
                    ? CoCoDiagnostic.None
                    : Error(
                        CoCoDiagnosticCode.ContentReleaseFailed,
                        "Addressables could not unload Scene Content '" + contentId +
                        "'. " + completion.ErrorMessage);
            }
            catch (Exception exception)
            {
                diagnostic = Error(
                    CoCoDiagnosticCode.ContentReleaseFailed,
                    "Addressables could not unload Scene Content '" + contentId +
                    "'. " + exception.Message);
            }

            if (!unloadHandle.IsValid())
            {
                return diagnostic.IsNone
                    ? Error(
                        CoCoDiagnosticCode.ContentReleaseFailed,
                        "Addressables unload-operation handle for Scene Content '" +
                        contentId + "' became invalid before release.")
                    : diagnostic;
            }

            try
            {
                Addressables.Release(unloadHandle);
            }
            catch (Exception exception)
            {
                return Error(
                    CoCoDiagnosticCode.ContentReleaseFailed,
                    "Addressables could not release the unload operation for Scene Content '" +
                    contentId + "'. " + exception.Message);
            }

            return diagnostic;
        }

        private static UniTask<AddressablesCompletion<T>> ObserveAsync<T>(
            AsyncOperationHandle<T> handle)
        {
            if (handle.IsDone)
            {
                return UniTask.FromResult(AddressablesCompletion<T>.Capture(handle));
            }

            return ObserveIncompleteAsync(handle);
        }

        private static async UniTask<AddressablesCompletion<T>> ObserveIncompleteAsync<T>(
            AsyncOperationHandle<T> handle)
        {
            var completionSource =
                new UniTaskCompletionSource<AddressablesCompletion<T>>();
            Action<AsyncOperationHandle<T>> onCompleted = completed =>
                completionSource.TrySetResult(AddressablesCompletion<T>.Capture(completed));
            handle.Completed += onCompleted;
            try
            {
                // Close the small race between the caller's IsDone check and event
                // subscription without depending on UniTask.Addressables adapters.
                if (handle.IsDone)
                {
                    completionSource.TrySetResult(
                        AddressablesCompletion<T>.Capture(handle));
                }

                return await completionSource.Task;
            }
            finally
            {
                handle.Completed -= onCompleted;
            }
        }

        private static UniTask<CoCoDiagnostic> ReleaseFailedLoadAsync<T>(
            ContentId contentId,
            string contentKind,
            AsyncOperationHandle<T> handle)
        {
            if (!handle.IsValid())
            {
                return UniTask.FromResult(Error(
                    CoCoDiagnosticCode.ContentReleaseFailed,
                    "Addressables " + contentKind + " handle for failed Content '" +
                    contentId + "' was invalid before reclamation."));
            }

            try
            {
                Addressables.Release(handle);
                return UniTask.FromResult(CoCoDiagnostic.None);
            }
            catch (Exception exception)
            {
                return UniTask.FromResult(Error(
                    CoCoDiagnosticCode.ContentReleaseFailed,
                    "Addressables could not reclaim the failed " + contentKind +
                    " handle for Content '" + contentId + "'. " + exception.Message));
            }
        }

        private static CoCoDiagnostic Error(CoCoDiagnosticCode code, string message) =>
            CoCoDiagnostic.Error(CoCoDiagnosticDomain.Content, code, message);

        private static ContentBackendId CreateBackendId()
        {
            if (ContentBackendId.TryCreate("addressables", out ContentBackendId id))
            {
                return id;
            }

            throw new InvalidOperationException(
                "The frozen Addressables Content backend ID is invalid.");
        }

        private readonly struct AddressablesCompletion<T>
        {
            private AddressablesCompletion(
                bool succeeded,
                T result,
                string errorMessage)
            {
                Succeeded = succeeded;
                Result = result;
                ErrorMessage = errorMessage;
            }

            public bool Succeeded { get; }
            public T Result { get; }
            public string ErrorMessage { get; }

            public static AddressablesCompletion<T> Capture(
                AsyncOperationHandle<T> handle)
            {
                bool succeeded = handle.Status == AsyncOperationStatus.Succeeded;
                string message = handle.OperationException == null
                    ? string.Empty
                    : handle.OperationException.Message;
                return new AddressablesCompletion<T>(
                    succeeded,
                    succeeded ? handle.Result : default,
                    message);
            }
        }
    }
    #endregion
}
