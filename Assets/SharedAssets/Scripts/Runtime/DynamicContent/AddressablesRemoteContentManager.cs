using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.InputSystem;
using UnityEngine.Networking;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;

namespace SharedAssets.Scripts.Runtime.DynamicContent
{
    public class AddressablesRemoteContentManager : MonoBehaviour
    {
        public enum StatusSeverity
        {
            Info,
            Success,
            Warning,
            Error
        }

        public readonly struct StatusLogEntry
        {
            public StatusLogEntry(string timestamp, string message, StatusSeverity severity)
            {
                Timestamp = timestamp;
                Message = message;
                Severity = severity;
            }

            public string Timestamp { get; }
            public string Message { get; }
            public StatusSeverity Severity { get; }
        }

        private const string DefaultManifestUrl = "http://localhost:8080/manifest.json";
        private const string DefaultTerminalSceneName = "TerminalScene";
        private const string ManifestUrlPlayerPrefsKey = "DynamicContent.ManifestUrl";
        private const int MaxStatusLogEntries = 6;
        private const float DefaultToastDuration = 3.25f;
        private const Key RefreshManifestKey = Key.F5;

        private static AddressablesRemoteContentManager _instance;

        private readonly Dictionary<string, GameObject> _loadedPrefabs = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, AsyncOperationHandle<SceneInstance>> _loadedScenes = new Dictionary<string, AsyncOperationHandle<SceneInstance>>();

        private AsyncOperationHandle<IResourceLocator> _catalogHandle;
        private bool _catalogHandleValid;
        private bool _isBusy;
        private string _status = "Bootstrapping remote content system...";
        private string _manifestUrl = DefaultManifestUrl;
        private string _loadedCatalogUrl = string.Empty;
        private string _currentOperationLabel = string.Empty;
        private string _currentOperationEntryId = string.Empty;
        private float _currentOperationProgress = -1f;
        private string _toastMessage = string.Empty;
        private float _toastExpiresAt = -1f;
        private StatusSeverity _currentStatusSeverity = StatusSeverity.Info;
        private StatusSeverity _toastSeverity = StatusSeverity.Info;
        private int _statusLogVersion;
        private int _toastVersion;
        private Vector2 _scrollPosition;
        private RemoteContentManifest _manifest = new RemoteContentManifest();
        private GameObject _runtimeContentRoot;
        private readonly List<StatusLogEntry> _statusLog = new List<StatusLogEntry>();

        public static AddressablesRemoteContentManager Instance => _instance;
        public IReadOnlyList<RemoteContentEntry> Entries => _manifest?.items ?? Array.Empty<RemoteContentEntry>();
        public bool IsBusy => _isBusy;
        public string ManifestUrl => _manifestUrl;
        public string Status => _status;
        public string LoadedCatalogUrl => _loadedCatalogUrl;
        public int LoadedSceneCount => _loadedScenes.Count;
        public int LoadedPrefabCount => _loadedPrefabs.Count;
        public string CurrentOperationLabel => _currentOperationLabel;
        public string CurrentOperationEntryId => _currentOperationEntryId;
        public float CurrentOperationProgress => _currentOperationProgress;
        public string CurrentToastMessage => Time.unscaledTime <= _toastExpiresAt ? _toastMessage : string.Empty;
        public float CurrentToastTimeRemaining => Mathf.Max(0f, _toastExpiresAt - Time.unscaledTime);
        public StatusSeverity CurrentStatusSeverity => _currentStatusSeverity;
        public StatusSeverity CurrentToastSeverity => _toastSeverity;
        public IReadOnlyList<StatusLogEntry> StatusLogEntries => _statusLog;
        public int StatusLogVersion => _statusLogVersion;
        public int ToastVersion => _toastVersion;
        public string TerminalSceneName => string.IsNullOrWhiteSpace(_manifest?.terminalSceneName)
            ? DefaultTerminalSceneName
            : _manifest.terminalSceneName;
        public bool IsTerminalSceneActive => string.Equals(SceneManager.GetActiveScene().name, TerminalSceneName, StringComparison.OrdinalIgnoreCase);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null || FindFirstObjectByType<AddressablesRemoteContentManager>() != null)
            {
                return;
            }

            GameObject go = new GameObject("Addressables Remote Content Manager");
            DontDestroyOnLoad(go);
            go.AddComponent<AddressablesRemoteContentManager>();
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);
            _manifestUrl = PlayerPrefs.GetString(ManifestUrlPlayerPrefsKey, DefaultManifestUrl);
            SetLoggedStatus("Remote content system initialized.", StatusSeverity.Info);
        }

        private void Start()
        {
            RefreshManifest();
        }

        private void Update()
        {
            PruneUnloadedContent();

            if (WasHotkeyPressed(RefreshManifestKey))
            {
                RefreshManifest();
            }
        }

        private static bool WasHotkeyPressed(Key key)
        {
            Keyboard keyboard = Keyboard.current;
            return keyboard != null && keyboard[key].wasPressedThisFrame;
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }

            ReleaseAllRuntimeContent();

            if (_catalogHandleValid)
            {
                Addressables.Release(_catalogHandle);
                _catalogHandleValid = false;
            }
        }

        public void RefreshManifest()
        {
            if (!isActiveAndEnabled)
            {
                return;
            }

            RefreshManifestAsync(_manifestUrl).Forget();
        }

        public void SetManifestUrl(string manifestUrl)
        {
            _manifestUrl = string.IsNullOrWhiteSpace(manifestUrl) ? DefaultManifestUrl : manifestUrl.Trim();
            PlayerPrefs.SetString(ManifestUrlPlayerPrefsKey, _manifestUrl);
            PlayerPrefs.Save();
        }

        public void LoadContent(string entryId)
        {
            if (!isActiveAndEnabled)
            {
                return;
            }

            LoadContentAsync(entryId).Forget();
        }

        public void UnloadContent(string entryId)
        {
            if (!isActiveAndEnabled)
            {
                return;
            }

            UnloadContentAsync(entryId).Forget();
        }

        public void UnloadAllContent()
        {
            if (!isActiveAndEnabled)
            {
                return;
            }

            UnloadAllContentAsync().Forget();
        }

        public void LoadTerminalScene()
        {
            if (!isActiveAndEnabled)
            {
                return;
            }

            LoadTerminalSceneAsync().Forget();
        }

        public bool IsContentLoaded(string entryId)
        {
            if (string.IsNullOrWhiteSpace(entryId))
            {
                return false;
            }

            PruneUnloadedContent();
            return _loadedScenes.ContainsKey(entryId) || _loadedPrefabs.ContainsKey(entryId);
        }

        public RemoteContentEntry GetEntry(string entryId)
        {
            return FindEntry(entryId);
        }

        private async UniTask RefreshManifestAsync(string manifestUrl)
        {
            if (_isBusy)
            {
                return;
            }

            CancellationToken cancellationToken = this.GetCancellationTokenOnDestroy();
            BeginOperation($"Downloading manifest: {manifestUrl}");

            try
            {
                using UnityWebRequest request = UnityWebRequest.Get(manifestUrl);
                await SendRequestWithProgressAsync(request, _status, cancellationToken);

                if (request.result != UnityWebRequest.Result.Success)
                {
                    SetLoggedStatus($"Manifest download failed: {request.error}", StatusSeverity.Error, true);
                    return;
                }

                RemoteContentManifest manifest;
                try
                {
                    manifest = JsonUtility.FromJson<RemoteContentManifest>(request.downloadHandler.text);
                }
                catch (Exception ex)
                {
                    SetLoggedStatus($"Manifest JSON parse failed: {ex.Message}", StatusSeverity.Error, true);
                    return;
                }

                if (manifest == null)
                {
                    SetLoggedStatus("Manifest JSON was empty or invalid.", StatusSeverity.Error, true);
                    return;
                }

                _manifest = manifest;

                string catalogUrl = ResolveContentUrl(_manifest.catalogPathTemplate);
                if (string.IsNullOrWhiteSpace(catalogUrl))
                {
                    SetLoggedStatus("Manifest loaded, but catalogPathTemplate is empty.", StatusSeverity.Error, true);
                    return;
                }

                bool catalogLoaded = await LoadCatalogAsync(catalogUrl, cancellationToken);
                if (!catalogLoaded)
                {
                    return;
                }

                SetLoggedStatus(
                    Entries.Count == 0
                        ? "Manifest ready. Add items to LocalHostContent/manifest.json to show content cards."
                        : $"Manifest ready. Found {Entries.Count} item(s).",
                    StatusSeverity.Success,
                    true);
            }
            catch (OperationCanceledException)
            {
                SetLoggedStatus("Manifest refresh cancelled.", StatusSeverity.Warning, true);
            }
            finally
            {
                EndOperation();
            }
        }

        private async UniTask<bool> LoadCatalogAsync(string catalogUrl, CancellationToken cancellationToken)
        {
            if (string.Equals(_loadedCatalogUrl, catalogUrl, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (_catalogHandleValid)
            {
                Addressables.Release(_catalogHandle);
                _catalogHandleValid = false;
                _loadedCatalogUrl = string.Empty;
            }

            Exception lastException = null;
            foreach (string candidateUrl in GetCatalogCandidateUrls(catalogUrl))
            {
                try
                {
                    SetOperationStatus($"Loading content catalog: {candidateUrl}");
                    AsyncOperationHandle<IResourceLocator> handle = Addressables.LoadContentCatalogAsync(candidateUrl, false);
                    await AwaitHandleWithProgressAsync(handle, $"Loading content catalog: {candidateUrl}", cancellationToken);

                    if (handle.Status != AsyncOperationStatus.Succeeded)
                    {
                        lastException = handle.OperationException ?? new Exception($"Catalog load failed: {candidateUrl}");
                        if (handle.IsValid())
                        {
                            Addressables.Release(handle);
                        }
                        continue;
                    }

                    _catalogHandle = handle;
                    _catalogHandleValid = true;
                    _loadedCatalogUrl = candidateUrl;
                    SetLoggedStatus($"Content catalog loaded: {candidateUrl}", StatusSeverity.Success);
                    return true;
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    lastException = ex;
                }
            }

            SetLoggedStatus(
                lastException == null
                    ? $"Catalog load failed: {catalogUrl}"
                    : $"Catalog load failed: {lastException.Message}",
                StatusSeverity.Error,
                true);
            return false;
        }

        private IEnumerable<string> GetCatalogCandidateUrls(string catalogUrl)
        {
            yield return catalogUrl;

            if (catalogUrl.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                yield return catalogUrl.Substring(0, catalogUrl.Length - 5) + ".bin";
            }
            else if (catalogUrl.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                yield return catalogUrl.Substring(0, catalogUrl.Length - 4) + ".json";
            }
        }

        private async UniTask LoadContentAsync(string entryId)
        {
            if (_isBusy)
            {
                return;
            }

            CancellationToken cancellationToken = this.GetCancellationTokenOnDestroy();
            RemoteContentEntry entry = FindEntry(entryId);
            if (entry == null)
            {
                SetLoggedStatus($"Entry not found: {entryId}", StatusSeverity.Error, true);
                return;
            }

            if (string.IsNullOrWhiteSpace(entry.address))
            {
                SetLoggedStatus($"Entry '{entry.GetDisplayName()}' has an empty Addressables address.", StatusSeverity.Error, true);
                return;
            }

            BeginOperation($"Loading {entry.GetDisplayName()}...", entry.id);

            try
            {
                if (entry.GetContentType() == RemoteContentType.Scene)
                {
                    if (_loadedScenes.ContainsKey(entry.id))
                    {
                        SetLoggedStatus($"Scene already loaded: {entry.GetDisplayName()}", StatusSeverity.Warning, true);
                        return;
                    }

                    LoadSceneMode loadMode = entry.GetSceneLoadMode();

                    AsyncOperationHandle<SceneInstance> sceneHandle = Addressables.LoadSceneAsync(entry.address, loadMode);
                    await AwaitHandleWithProgressAsync(sceneHandle, $"Loading scene {entry.GetDisplayName()}...", cancellationToken);

                    if (sceneHandle.Status != AsyncOperationStatus.Succeeded)
                    {
                        SetLoggedStatus($"Failed to load scene: {entry.GetDisplayName()}", StatusSeverity.Error, true);
                        return;
                    }

                    if (loadMode == LoadSceneMode.Single)
                    {
                        ReleaseStaleSceneHandles(true);
                        _loadedScenes.Clear();
                    }

                    _loadedScenes[entry.id] = sceneHandle;
                    if (sceneHandle.Result.Scene.IsValid())
                    {
                        SceneManager.SetActiveScene(sceneHandle.Result.Scene);
                    }

                    SetLoggedStatus($"Loaded scene: {entry.GetDisplayName()}", StatusSeverity.Success, true);
                    return;
                }

                if (_loadedPrefabs.ContainsKey(entry.id))
                {
                    SetLoggedStatus($"Prefab already loaded: {entry.GetDisplayName()}", StatusSeverity.Warning, true);
                    return;
                }

                AsyncOperationHandle<GameObject> prefabHandle = Addressables.InstantiateAsync(entry.address, GetRuntimeContentRoot().transform);
                await AwaitHandleWithProgressAsync(prefabHandle, $"Loading prefab {entry.GetDisplayName()}...", cancellationToken);

                if (prefabHandle.Status != AsyncOperationStatus.Succeeded)
                {
                    SetLoggedStatus($"Failed to load prefab: {entry.GetDisplayName()}", StatusSeverity.Error, true);
                    return;
                }

                _loadedPrefabs[entry.id] = prefabHandle.Result;
                SetLoggedStatus($"Loaded prefab: {entry.GetDisplayName()}", StatusSeverity.Success, true);
            }
            catch (OperationCanceledException)
            {
                SetLoggedStatus($"Loading cancelled: {entry.GetDisplayName()}", StatusSeverity.Warning, true);
            }
            finally
            {
                EndOperation();
            }
        }

        private async UniTask UnloadContentAsync(string entryId)
        {
            if (_isBusy)
            {
                return;
            }

            CancellationToken cancellationToken = this.GetCancellationTokenOnDestroy();
            RemoteContentEntry entry = FindEntry(entryId);
            if (entry == null)
            {
                SetLoggedStatus($"Entry not found: {entryId}", StatusSeverity.Error, true);
                return;
            }

            BeginOperation($"Unloading {entry.GetDisplayName()}...", entry.id);

            try
            {
                if (_loadedScenes.TryGetValue(entry.id, out AsyncOperationHandle<SceneInstance> sceneHandle))
                {
                    AsyncOperationHandle<SceneInstance> unloadSceneHandle = Addressables.UnloadSceneAsync(sceneHandle);
                    await AwaitHandleWithProgressAsync(unloadSceneHandle, $"Unloading scene {entry.GetDisplayName()}...", cancellationToken);
                    _loadedScenes.Remove(entry.id);
                    SetLoggedStatus($"Unloaded scene: {entry.GetDisplayName()}", StatusSeverity.Success, true);
                    return;
                }

                if (_loadedPrefabs.TryGetValue(entry.id, out GameObject prefabInstance))
                {
                    Addressables.ReleaseInstance(prefabInstance);
                    _loadedPrefabs.Remove(entry.id);
                    SetLoggedStatus($"Unloaded prefab: {entry.GetDisplayName()}", StatusSeverity.Success, true);
                    return;
                }

                SetLoggedStatus($"Nothing to unload for: {entry.GetDisplayName()}", StatusSeverity.Warning, true);
            }
            catch (OperationCanceledException)
            {
                SetLoggedStatus($"Unloading cancelled: {entry.GetDisplayName()}", StatusSeverity.Warning, true);
            }
            finally
            {
                EndOperation();
            }
        }

        private async UniTask UnloadAllContentAsync()
        {
            if (_isBusy)
            {
                return;
            }

            CancellationToken cancellationToken = this.GetCancellationTokenOnDestroy();
            BeginOperation("Unloading all remote content...");

            try
            {
                List<string> loadedSceneIds = new List<string>(_loadedScenes.Keys);
                foreach (string sceneId in loadedSceneIds)
                {
                    AsyncOperationHandle<SceneInstance> unloadSceneHandle = Addressables.UnloadSceneAsync(_loadedScenes[sceneId]);
                    await AwaitHandleWithProgressAsync(unloadSceneHandle, $"Unloading scene {sceneId}...", cancellationToken);
                    _loadedScenes.Remove(sceneId);
                }

                List<string> loadedPrefabIds = new List<string>(_loadedPrefabs.Keys);
                foreach (string prefabId in loadedPrefabIds)
                {
                    Addressables.ReleaseInstance(_loadedPrefabs[prefabId]);
                    _loadedPrefabs.Remove(prefabId);
                }

                SetLoggedStatus("All remote content unloaded.", StatusSeverity.Success, true);
            }
            catch (OperationCanceledException)
            {
                SetLoggedStatus("Unload all cancelled.", StatusSeverity.Warning, true);
            }
            finally
            {
                EndOperation();
            }
        }

        private async UniTask LoadTerminalSceneAsync()
        {
            if (_isBusy)
            {
                return;
            }

            CancellationToken cancellationToken = this.GetCancellationTokenOnDestroy();
            BeginOperation($"Loading {TerminalSceneName}...");

            try
            {
                await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);

                AsyncOperation operation = SceneManager.LoadSceneAsync(TerminalSceneName, LoadSceneMode.Single);
                if (operation == null)
                {
                    SetLoggedStatus($"Failed to start loading {TerminalSceneName}.", StatusSeverity.Error, true);
                    return;
                }

                await AwaitAsyncOperationWithProgress(operation, $"Loading {TerminalSceneName}...", cancellationToken);
                ReleaseStaleSceneHandles(true);
                _loadedScenes.Clear();
                SceneTransitionManager.ResetToTerminalView();
                SetLoggedStatus($"Loaded {TerminalSceneName}.", StatusSeverity.Success, true);
            }
            catch (OperationCanceledException)
            {
                SetLoggedStatus($"Loading {TerminalSceneName} cancelled.", StatusSeverity.Warning, true);
            }
            finally
            {
                EndOperation();
            }
        }

        private GameObject GetRuntimeContentRoot()
        {
            if (_runtimeContentRoot != null)
            {
                return _runtimeContentRoot;
            }

            RemoteContentManifest manifest = _manifest;
            string rootName = "RemoteContentRuntimeRoot";
            if (manifest != null && !string.IsNullOrWhiteSpace(manifest.contentRootName))
            {
                rootName = manifest.contentRootName;
            }

            _runtimeContentRoot = new GameObject(rootName);
            DontDestroyOnLoad(_runtimeContentRoot);
            return _runtimeContentRoot;
        }

        private RemoteContentEntry FindEntry(string entryId)
        {
            if (_manifest?.items == null)
            {
                return null;
            }

            for (int i = 0; i < _manifest.items.Length; i++)
            {
                if (string.Equals(_manifest.items[i].id, entryId, StringComparison.OrdinalIgnoreCase))
                {
                    return _manifest.items[i];
                }
            }

            return null;
        }

        private string ResolveContentUrl(string pathOrUrl)
        {
            if (string.IsNullOrWhiteSpace(pathOrUrl))
            {
                return string.Empty;
            }

            string replaced = pathOrUrl
                .Replace("{BuildTarget}", GetRuntimeBuildTargetName())
                .Replace("{PlayerVersion}", Application.version);
            if (Uri.TryCreate(replaced, UriKind.Absolute, out Uri absoluteUri))
            {
                return absoluteUri.AbsoluteUri;
            }

            if (!Uri.TryCreate(_manifestUrl, UriKind.Absolute, out Uri manifestUri))
            {
                return replaced;
            }

            return new Uri(manifestUri, replaced).AbsoluteUri;
        }

        private static string GetRuntimeBuildTargetName()
        {
            return Application.platform switch
            {
                RuntimePlatform.WindowsEditor => "StandaloneWindows64",
                RuntimePlatform.WindowsPlayer => "StandaloneWindows64",
                RuntimePlatform.OSXEditor => "StandaloneOSX",
                RuntimePlatform.OSXPlayer => "StandaloneOSX",
                RuntimePlatform.LinuxEditor => "StandaloneLinux64",
                RuntimePlatform.LinuxPlayer => "StandaloneLinux64",
                RuntimePlatform.Android => "Android",
                RuntimePlatform.IPhonePlayer => "iOS",
                RuntimePlatform.WebGLPlayer => "WebGL",
                _ => Application.platform.ToString()
            };
        }

        private void ReleaseAllRuntimeContent()
        {
            ReleaseStaleSceneHandles(true);

            foreach (GameObject instance in _loadedPrefabs.Values)
            {
                if (instance != null)
                {
                    Addressables.ReleaseInstance(instance);
                }
            }
            _loadedPrefabs.Clear();

            foreach (AsyncOperationHandle<SceneInstance> sceneHandle in _loadedScenes.Values)
            {
                if (sceneHandle.IsValid())
                {
                    Addressables.UnloadSceneAsync(sceneHandle);
                }
            }
            _loadedScenes.Clear();

            if (_runtimeContentRoot != null)
            {
                Destroy(_runtimeContentRoot);
            }
        }

        private void BeginOperation(string label, string entryId = "")
        {
            _isBusy = true;
            _currentOperationLabel = label;
            _currentOperationEntryId = entryId ?? string.Empty;
            _currentOperationProgress = 0f;
            _status = label;
            _currentStatusSeverity = StatusSeverity.Info;
            AppendStatusLog(label, StatusSeverity.Info);
        }

        private void SetLoggedStatus(string message, StatusSeverity severity, bool showToast = false)
        {
            _status = message;
            _currentStatusSeverity = severity;
            AppendStatusLog(message, severity, showToast);
        }

        private void AppendStatusLog(string message, StatusSeverity severity, bool showToast = false)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            string timestamp = DateTime.Now.ToString("HH:mm:ss");
            _statusLog.Add(new StatusLogEntry(timestamp, message, severity));
            if (_statusLog.Count > MaxStatusLogEntries)
            {
                _statusLog.RemoveAt(0);
            }

            if (showToast)
            {
                ShowToast(message, severity);
            }

            _statusLogVersion++;
            Debug.Log($"[DynamicContent] {message}");
        }

        private void SetOperationStatus(string label, float progress = -1f)
        {
            _currentOperationLabel = label;
            _status = label;
            _currentStatusSeverity = StatusSeverity.Info;
            if (progress >= 0f)
            {
                _currentOperationProgress = Mathf.Clamp01(progress);
            }
        }

        private void ShowToast(string message, StatusSeverity severity, float duration = DefaultToastDuration)
        {
            _toastMessage = message ?? string.Empty;
            _toastSeverity = severity;
            _toastExpiresAt = Time.unscaledTime + Mathf.Max(0.5f, duration);
            _toastVersion++;
        }

        private void EndOperation()
        {
            _isBusy = false;
            _currentOperationLabel = string.Empty;
            _currentOperationEntryId = string.Empty;
            _currentOperationProgress = -1f;
        }

        private async UniTask SendRequestWithProgressAsync(UnityWebRequest request, string label, CancellationToken cancellationToken)
        {
            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                SetOperationStatus(label, operation.progress);
                await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
            }

            SetOperationStatus(label, 1f);
        }

        private async UniTask AwaitAsyncOperationWithProgress(AsyncOperation operation, string label, CancellationToken cancellationToken)
        {
            while (!operation.isDone)
            {
                SetOperationStatus(label, operation.progress);
                await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
            }

            SetOperationStatus(label, 1f);
        }

        private async UniTask AwaitHandleWithProgressAsync<T>(AsyncOperationHandle<T> handle, string label, CancellationToken cancellationToken)
        {
            while (!handle.IsDone)
            {
                SetOperationStatus(label, handle.PercentComplete);
                await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
            }

            await handle.Task.AsUniTask().AttachExternalCancellation(cancellationToken);
            SetOperationStatus(label, 1f);
        }

        private void PruneUnloadedContent()
        {
            ReleaseStaleSceneHandles(false);

            List<string> prefabIdsToRemove = null;
            foreach (KeyValuePair<string, GameObject> pair in _loadedPrefabs)
            {
                if (pair.Value != null)
                {
                    continue;
                }

                prefabIdsToRemove ??= new List<string>();
                prefabIdsToRemove.Add(pair.Key);
            }

            if (prefabIdsToRemove == null)
            {
                return;
            }

            foreach (string prefabId in prefabIdsToRemove)
            {
                _loadedPrefabs.Remove(prefabId);
            }
        }

        private void ReleaseStaleSceneHandles(bool releaseAll)
        {
            List<string> sceneIdsToRemove = null;
            foreach (KeyValuePair<string, AsyncOperationHandle<SceneInstance>> pair in _loadedScenes)
            {
                bool remove = releaseAll;
                if (!remove)
                {
                    AsyncOperationHandle<SceneInstance> handle = pair.Value;
                    remove = !handle.IsValid() || !handle.Result.Scene.IsValid() || !handle.Result.Scene.isLoaded;
                }

                if (!remove)
                {
                    continue;
                }

                sceneIdsToRemove ??= new List<string>();
                sceneIdsToRemove.Add(pair.Key);
            }

            if (sceneIdsToRemove == null)
            {
                return;
            }

            foreach (string sceneId in sceneIdsToRemove)
            {
                AsyncOperationHandle<SceneInstance> handle = _loadedScenes[sceneId];
                if (handle.IsValid())
                {
                    Addressables.Release(handle);
                }

                _loadedScenes.Remove(sceneId);
            }
        }
    }
}

