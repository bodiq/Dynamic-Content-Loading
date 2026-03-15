using System;
using StarterAssets;
using SharedAssets.Scripts.Runtime.DynamicContent;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Scenes.Terminal.Scripts.Runtime
{
    public class AddressablesRemoteContentTerminalPanel : MonoBehaviour
    {
        private const float RefreshInterval = 0.2f;
        private static AddressablesRemoteContentTerminalPanel _instance;

        private Canvas _canvas;
        private GameObject _panelRoot;
        private GameObject _logOverlayRoot;
        private GameObject _returnButtonRoot;
        private GameObject _toastRoot;
        private Text _logOverlayText;
        private Text _logOverlayTitle;
        private Text _statusText;
        private Text _loadingLabel;
        private Text _primaryActionLabel;
        private Text _toastText;
        private Image _toastBackground;
        private Image _loadingFill;
        private Button _primaryActionButton;
        private Button _returnButton;
        private Font _font;
        private float _nextRefreshTime;
        private string _lastLogSnapshot;
        private string _lastSnapshot;
        private string _lastToastSnapshot;
        private bool _cursorStateCaptured;
        private bool _cursorWasLocked;
        private bool _cursorInputForLookWasEnabled;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null || FindFirstObjectByType<AddressablesRemoteContentTerminalPanel>() != null)
            {
                return;
            }

            GameObject go = new GameObject("Addressables Remote Content Terminal Panel");
            DontDestroyOnLoad(go);
            go.AddComponent<AddressablesRemoteContentTerminalPanel>();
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

            EnsureEventSystem();
            BuildUi();
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
        }

        private void Update()
        {
            AddressablesRemoteContentManager manager = AddressablesRemoteContentManager.Instance;
            bool showTerminalPanel = ShouldShowPanel(manager);
            if (_panelRoot != null && _panelRoot.activeSelf != showTerminalPanel)
            {
                _panelRoot.SetActive(showTerminalPanel);
            }

            bool showReturnButton = manager != null && !showTerminalPanel;
            if (_returnButtonRoot != null && _returnButtonRoot.activeSelf != showReturnButton)
            {
                _returnButtonRoot.SetActive(showReturnButton);
            }

            if (_logOverlayRoot != null)
            {
                _logOverlayRoot.SetActive(manager != null);
            }

            UpdateCursorState(showTerminalPanel || showReturnButton);

            if (manager == null)
            {
                return;
            }

            if (_returnButton != null)
            {
                _returnButton.interactable = !manager.IsBusy;
            }

            if (Time.unscaledTime < _nextRefreshTime)
            {
                return;
            }

            _nextRefreshTime = Time.unscaledTime + RefreshInterval;
            RefreshLogOverlay(manager);
            RefreshToastOverlay(manager);
            RefreshUi(manager, showTerminalPanel);
        }

        private bool ShouldShowPanel(AddressablesRemoteContentManager manager)
        {
            if (manager == null)
            {
                return false;
            }

            if (manager.IsTerminalSceneActive)
            {
                return true;
            }

            if (SceneTransitionManager.IsAvailable())
            {
                return SceneTransitionManager.IsInTerminal();
            }

            return string.Equals(SceneManager.GetActiveScene().name, manager.TerminalSceneName, StringComparison.OrdinalIgnoreCase);
        }

        private void RefreshUi(AddressablesRemoteContentManager manager, bool showTerminalPanel)
        {
            UpdateLoadingOverlay(manager);
            if (!showTerminalPanel)
            {
                return;
            }

            string snapshot = BuildSnapshot(manager);
            if (string.Equals(snapshot, _lastSnapshot, StringComparison.Ordinal))
            {
                return;
            }

            _lastSnapshot = snapshot;

            _statusText.text = BuildStatusMessage(manager);

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_panelRoot.GetComponent<RectTransform>());

            UpdatePrimaryAction(manager);
        }

        private void RefreshLogOverlay(AddressablesRemoteContentManager manager)
        {
            if (_logOverlayText == null || manager == null)
            {
                return;
            }

            string snapshot = BuildLogSnapshot(manager);
            if (string.Equals(snapshot, _lastLogSnapshot, StringComparison.Ordinal))
            {
                return;
            }

            _lastLogSnapshot = snapshot;

            int percent = Mathf.RoundToInt(Mathf.Clamp01(Mathf.Max(0f, manager.CurrentOperationProgress)) * 100f);

            string stateColor = GetColorHex(manager.IsBusy ? AddressablesRemoteContentManager.StatusSeverity.Info : manager.CurrentStatusSeverity);
            string stateLabel = manager.IsBusy ? "LOADING" : manager.CurrentStatusSeverity.ToString().ToUpperInvariant();
            string stateDetail = manager.IsBusy
                ? $"{EscapeRichText(manager.CurrentOperationLabel)}  {percent}%"
                : EscapeRichText(manager.Status);

            string header = $"<color={stateColor}><b>{stateLabel}</b></color>  {stateDetail}";

            string history = manager.StatusLogEntries.Count == 0
                ? "<color=#888888>No activity yet.</color>"
                : BuildLogHistory(manager);

            _logOverlayText.text = $"{header}\n\n{history}";

            if (_logOverlayTitle != null)
            {
                bool hasLoaded = manager.LoadedSceneCount > 0 || manager.LoadedPrefabCount > 0;
                _logOverlayTitle.text = hasLoaded
                    ? $"<color=#60F29B>Addressables</color>  scenes: {manager.LoadedSceneCount}  prefabs: {manager.LoadedPrefabCount}"
                    : "Addressables Log";
            }
        }

        private void RefreshToastOverlay(AddressablesRemoteContentManager manager)
        {
            if (_toastRoot == null || _toastText == null || _toastBackground == null || manager == null)
            {
                return;
            }

            bool hasToast = !string.IsNullOrWhiteSpace(manager.CurrentToastMessage);
            if (_toastRoot.activeSelf != hasToast)
            {
                _toastRoot.SetActive(hasToast);
            }

            if (!hasToast)
            {
                _lastToastSnapshot = string.Empty;
                return;
            }

            string snapshot = string.Join("|",
                manager.ToastVersion,
                manager.CurrentToastSeverity,
                manager.CurrentToastMessage,
                Mathf.CeilToInt(manager.CurrentToastTimeRemaining * 10f));
            if (string.Equals(snapshot, _lastToastSnapshot, StringComparison.Ordinal))
            {
                return;
            }

            _lastToastSnapshot = snapshot;
            string severityLabel = manager.CurrentToastSeverity.ToString().ToUpperInvariant();
            string severityColor = GetColorHex(manager.CurrentToastSeverity);
            _toastText.text = $"<color={severityColor}><b>{severityLabel}</b></color>\n{EscapeRichText(manager.CurrentToastMessage)}";
            _toastBackground.color = GetToastBackgroundColor(manager.CurrentToastSeverity);
        }

        private void UpdateLoadingOverlay(AddressablesRemoteContentManager manager)
        {
            bool hasOperation = manager.IsBusy;
            if (_loadingLabel != null)
            {
                if (!hasOperation)
                {
                    _loadingLabel.text = "Ready";
                }
                else
                {
                    int percent = Mathf.RoundToInt(Mathf.Clamp01(Mathf.Max(0f, manager.CurrentOperationProgress)) * 100f);
                    _loadingLabel.text = $"{manager.CurrentOperationLabel}  {percent}%";
                }
            }

            if (_loadingFill != null)
            {
                _loadingFill.fillAmount = hasOperation
                    ? Mathf.Clamp01(Mathf.Max(0f, manager.CurrentOperationProgress))
                    : 0f;
            }
        }

        private string BuildSnapshot(AddressablesRemoteContentManager manager)
        {
            RemoteContentEntry primaryEntry = GetPrimaryEntry(manager);
            return string.Join("|",
                manager.Status,
                manager.IsBusy,
                manager.CurrentOperationLabel,
                manager.CurrentOperationProgress,
                manager.IsTerminalSceneActive,
                manager.Entries.Count,
                primaryEntry?.id ?? string.Empty,
                primaryEntry?.title ?? string.Empty,
                primaryEntry != null && manager.IsContentLoaded(primaryEntry.id));
        }

        private string BuildLogSnapshot(AddressablesRemoteContentManager manager)
        {
            return string.Join("|",
                manager.Status,
                manager.IsBusy,
                manager.CurrentOperationLabel,
                Mathf.RoundToInt(Mathf.Clamp01(Mathf.Max(0f, manager.CurrentOperationProgress)) * 100f),
                manager.StatusLogVersion,
                manager.LoadedSceneCount,
                manager.LoadedPrefabCount);
        }

        private string BuildLogHistory(AddressablesRemoteContentManager manager)
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            for (int i = 0; i < manager.StatusLogEntries.Count; i++)
            {
                AddressablesRemoteContentManager.StatusLogEntry entry = manager.StatusLogEntries[i];
                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append("<color=");
                builder.Append(GetColorHex(entry.Severity));
                builder.Append('>');
                builder.Append('[');
                builder.Append(entry.Timestamp);
                builder.Append("] ");
                builder.Append(EscapeRichText(entry.Message));
                builder.Append("</color>");
            }

            return builder.ToString();
        }

        private static string EscapeRichText(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private static string GetColorHex(AddressablesRemoteContentManager.StatusSeverity severity)
        {
            switch (severity)
            {
                case AddressablesRemoteContentManager.StatusSeverity.Success:
                    return "#60F29B";
                case AddressablesRemoteContentManager.StatusSeverity.Warning:
                    return "#FFD166";
                case AddressablesRemoteContentManager.StatusSeverity.Error:
                    return "#FF6B6B";
                default:
                    return "#7CC7FF";
            }
        }

        private static Color GetToastBackgroundColor(AddressablesRemoteContentManager.StatusSeverity severity)
        {
            switch (severity)
            {
                case AddressablesRemoteContentManager.StatusSeverity.Success:
                    return new Color(0.07f, 0.28f, 0.16f, 0.94f);
                case AddressablesRemoteContentManager.StatusSeverity.Warning:
                    return new Color(0.34f, 0.24f, 0.06f, 0.94f);
                case AddressablesRemoteContentManager.StatusSeverity.Error:
                    return new Color(0.34f, 0.1f, 0.1f, 0.94f);
                default:
                    return new Color(0.08f, 0.16f, 0.28f, 0.94f);
            }
        }

        private void UpdatePrimaryAction(AddressablesRemoteContentManager manager)
        {
            if (_primaryActionButton == null || _primaryActionLabel == null)
            {
                return;
            }

            RemoteContentEntry entry = GetPrimaryEntry(manager);
            bool hasEntry = entry != null;
            bool isLoaded = hasEntry && manager.IsContentLoaded(entry.id);
            bool isLoadingThisEntry = hasEntry
                && manager.IsBusy
                && string.Equals(manager.CurrentOperationEntryId, entry.id, StringComparison.OrdinalIgnoreCase);

            if (!hasEntry)
            {
                _primaryActionLabel.text = "Load";
                _primaryActionButton.interactable = false;
                return;
            }

            _primaryActionLabel.text = isLoadingThisEntry
                ? "Loading..."
                : isLoaded ? "Loaded ✓" : "Load";
            _primaryActionButton.interactable = !manager.IsBusy && !isLoaded;
        }

        private string BuildStatusMessage(AddressablesRemoteContentManager manager)
        {
            RemoteContentEntry entry = GetPrimaryEntry(manager);
            if (entry == null || manager.IsBusy)
            {
                return $"Status: {manager.Status}";
            }

            return manager.IsContentLoaded(entry.id)
                ? $"<color=#60F29B>✓ Loaded:</color> {entry.GetDisplayName()}"
                : $"Ready to load: {entry.GetDisplayName()}";
        }

        private static RemoteContentEntry GetPrimaryEntry(AddressablesRemoteContentManager manager)
        {
            if (manager == null || manager.Entries == null || manager.Entries.Count == 0)
            {
                return null;
            }

            return manager.Entries[0];
        }

        private void BuildUi()
        {
            _canvas = CreateUiObject("Canvas", transform).AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 1000;

            CanvasScaler scaler = _canvas.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            _canvas.gameObject.AddComponent<GraphicRaycaster>();

            CreateReturnButton();
            CreateToastOverlay();
            CreateLogOverlay();
            CreateTerminalPanel();
        }

        private void CreateToastOverlay()
        {
            _toastRoot = CreateUiObject("ToastOverlay", _canvas.transform);
            RectTransform rect = _toastRoot.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.28f, 0.84f);
            rect.anchorMax = new Vector2(0.72f, 0.96f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            _toastBackground = _toastRoot.AddComponent<Image>();
            _toastBackground.color = GetToastBackgroundColor(AddressablesRemoteContentManager.StatusSeverity.Info);

            VerticalLayoutGroup layout = _toastRoot.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(24, 24, 16, 16);
            layout.spacing = 6;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            _toastText = CreateText("ToastText", _toastRoot.transform, 26, FontStyle.Bold, TextAnchor.MiddleCenter);
            _toastText.color = Color.white;
            _toastText.resizeTextForBestFit = true;
            _toastText.resizeTextMinSize = 18;
            _toastText.resizeTextMaxSize = 26;
            _toastText.verticalOverflow = VerticalWrapMode.Overflow;
            LayoutElement toastLayout = _toastText.GetComponent<LayoutElement>();
            toastLayout.minHeight = 60f;
            toastLayout.preferredHeight = 90f;
            _toastText.text = string.Empty;

            _toastRoot.SetActive(false);
        }

        private void CreateLogOverlay()
        {
            _logOverlayRoot = CreateUiObject("LogOverlay", _canvas.transform);
            RectTransform rect = _logOverlayRoot.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.01f, 0.01f);
            rect.anchorMax = new Vector2(0.42f, 0.34f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            Image background = _logOverlayRoot.AddComponent<Image>();
            background.color = new Color(0.02f, 0.04f, 0.07f, 0.92f);

            VerticalLayoutGroup layout = _logOverlayRoot.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(18, 18, 14, 14);
            layout.spacing = 8;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            _logOverlayTitle = CreateText("LogOverlayTitle", _logOverlayRoot.transform, 20, FontStyle.Bold, TextAnchor.MiddleLeft);
            _logOverlayTitle.text = "Addressables Log";
            _logOverlayTitle.color = Color.white;

            GameObject divider = CreateUiObject("Divider", _logOverlayRoot.transform);
            Image dividerImage = divider.AddComponent<Image>();
            dividerImage.color = new Color(0.3f, 0.5f, 0.8f, 0.4f);
            LayoutElement dividerLayout = divider.AddComponent<LayoutElement>();
            dividerLayout.preferredHeight = 2f;
            dividerLayout.minHeight = 2f;

            _logOverlayText = CreateText("LogOverlayText", _logOverlayRoot.transform, 17, FontStyle.Normal, TextAnchor.UpperLeft);
            _logOverlayText.color = new Color(0.9f, 0.96f, 1f, 1f);
            _logOverlayText.verticalOverflow = VerticalWrapMode.Overflow;
            LayoutElement textLayout = _logOverlayText.GetComponent<LayoutElement>();
            textLayout.minHeight = 160f;
            textLayout.preferredHeight = 210f;
            _logOverlayText.text = "Waiting for Addressables manager...";

            _logOverlayRoot.SetActive(false);
        }

        private void CreateReturnButton()
        {
            _returnButtonRoot = CreateUiObject("ReturnButtonRoot", _canvas.transform);
            RectTransform rect = _returnButtonRoot.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.02f, 0.91f);
            rect.anchorMax = new Vector2(0.02f, 0.91f);
            rect.sizeDelta = new Vector2(160f, 44f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            _returnButton = CreateButton(_returnButtonRoot.transform, "Back", new Color(0.16f, 0.55f, 0.45f, 0.96f));
            RectTransform buttonRect = _returnButton.GetComponent<RectTransform>();
            buttonRect.anchorMin = Vector2.zero;
            buttonRect.anchorMax = Vector2.one;
            buttonRect.offsetMin = Vector2.zero;
            buttonRect.offsetMax = Vector2.zero;
            _returnButton.onClick.AddListener(() => AddressablesRemoteContentManager.Instance?.LoadTerminalScene());
            _returnButtonRoot.SetActive(false);
        }

        private void CreateTerminalPanel()
        {
            _panelRoot = CreateUiObject("TerminalPanel", _canvas.transform);
            RectTransform panelRect = _panelRoot.GetComponent<RectTransform>();
            panelRect.anchorMin = new Vector2(0.64f, 0.56f);
            panelRect.anchorMax = new Vector2(0.98f, 0.94f);
            panelRect.offsetMin = Vector2.zero;
            panelRect.offsetMax = Vector2.zero;

            Image panelImage = _panelRoot.AddComponent<Image>();
            panelImage.color = new Color(0.03f, 0.05f, 0.08f, 0.92f);

            VerticalLayoutGroup panelLayout = _panelRoot.AddComponent<VerticalLayoutGroup>();
            panelLayout.padding = new RectOffset(18, 18, 18, 18);
            panelLayout.spacing = 10;
            panelLayout.childControlWidth = true;
            panelLayout.childControlHeight = true;
            panelLayout.childForceExpandWidth = true;
            panelLayout.childForceExpandHeight = false;

            LayoutElement titleSpacer = _panelRoot.AddComponent<LayoutElement>();
            titleSpacer.minWidth = 360;

            Text title = CreateText("Title", _panelRoot.transform, 28, FontStyle.Bold, TextAnchor.MiddleLeft);
            title.text = "Remote Content Library";
            title.color = Color.white;

            Text subtitle = CreateText("Subtitle", _panelRoot.transform, 16, FontStyle.Normal, TextAnchor.MiddleLeft);
            subtitle.text = "Load your remote Addressables content via localhost.";
            subtitle.color = new Color(0.68f, 0.8f, 0.92f, 1f);

            _loadingLabel = CreateText("LoadingLabel", _panelRoot.transform, 15, FontStyle.Bold, TextAnchor.MiddleLeft);
            _loadingLabel.color = new Color(0.9f, 0.95f, 1f, 1f);
            _loadingLabel.text = "Ready";

            GameObject loadingBarRoot = CreateUiObject("LoadingBarRoot", _panelRoot.transform);
            Image loadingBarBackground = loadingBarRoot.AddComponent<Image>();
            loadingBarBackground.color = new Color(0.11f, 0.16f, 0.22f, 0.95f);
            LayoutElement loadingLayout = loadingBarRoot.AddComponent<LayoutElement>();
            loadingLayout.preferredHeight = 18f;

            GameObject loadingFill = CreateUiObject("LoadingFill", loadingBarRoot.transform);
            RectTransform fillRect = loadingFill.GetComponent<RectTransform>();
            fillRect.anchorMin = new Vector2(0, 0);
            fillRect.anchorMax = new Vector2(1, 1);
            fillRect.offsetMin = Vector2.zero;
            fillRect.offsetMax = Vector2.zero;
            _loadingFill = loadingFill.AddComponent<Image>();
            _loadingFill.type = Image.Type.Filled;
            _loadingFill.fillMethod = Image.FillMethod.Horizontal;
            _loadingFill.color = new Color(0.27f, 0.68f, 1f, 1f);
            _loadingFill.fillAmount = 0f;

            _primaryActionButton = CreateButton(_panelRoot.transform, "Load", new Color(0.19f, 0.52f, 0.85f, 1f));
            _primaryActionLabel = _primaryActionButton.GetComponentInChildren<Text>();
            _primaryActionButton.onClick.AddListener(() =>
            {
                AddressablesRemoteContentManager currentManager = AddressablesRemoteContentManager.Instance;
                RemoteContentEntry entry = GetPrimaryEntry(currentManager);
                if (currentManager == null || currentManager.IsBusy || entry == null || currentManager.IsContentLoaded(entry.id))
                {
                    return;
                }

                currentManager.LoadContent(entry.id);
            });

            _statusText = CreateText("Status", _panelRoot.transform, 16, FontStyle.Normal, TextAnchor.UpperLeft);
            _statusText.color = new Color(0.96f, 0.95f, 0.85f, 1f);
            _statusText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _statusText.verticalOverflow = VerticalWrapMode.Overflow;
            LayoutElement statusLayout = _statusText.GetComponent<LayoutElement>();
            statusLayout.minHeight = 40f;
            statusLayout.preferredHeight = 48f;

            _panelRoot.SetActive(false);
        }

        private void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null)
            {
                return;
            }

            GameObject eventSystemObject = new GameObject("DynamicContentEventSystem");
            DontDestroyOnLoad(eventSystemObject);
            eventSystemObject.AddComponent<EventSystem>();
            InputSystemUIInputModule inputModule = eventSystemObject.AddComponent<InputSystemUIInputModule>();
            inputModule.AssignDefaultActions();
        }

        private void UpdateCursorState(bool shouldUnlockCursor)
        {
            StarterAssetsInputs playerInputs = FindFirstObjectByType<StarterAssetsInputs>();

            if (shouldUnlockCursor)
            {
                if (!_cursorStateCaptured)
                {
                    _cursorWasLocked = playerInputs == null || playerInputs.cursorLocked;
                    _cursorInputForLookWasEnabled = playerInputs == null || playerInputs.cursorInputForLook;
                    _cursorStateCaptured = true;
                }

                if (playerInputs != null)
                {
                    playerInputs.cursorLocked = false;
                    playerInputs.cursorInputForLook = false;
                    playerInputs.LookInput(Vector2.zero);
                }

                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                return;
            }

            if (!_cursorStateCaptured)
            {
                return;
            }

            if (playerInputs != null)
            {
                playerInputs.cursorLocked = _cursorWasLocked;
                playerInputs.cursorInputForLook = _cursorInputForLookWasEnabled;
                playerInputs.LookInput(Vector2.zero);
            }

            Cursor.lockState = _cursorWasLocked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !_cursorWasLocked;
            _cursorStateCaptured = false;
        }

        private Button CreateButton(Transform parent, string label, Color color, float width = -1f)
        {
            GameObject buttonObject = CreateUiObject(label.Replace(" ", string.Empty) + "Button", parent);
            Image image = buttonObject.AddComponent<Image>();
            image.color = color;
            Button button = buttonObject.AddComponent<Button>();
            button.targetGraphic = image;
            ColorBlock colors = button.colors;
            colors.normalColor = color;
            colors.highlightedColor = color * 1.08f;
            colors.pressedColor = color * 0.92f;
            colors.selectedColor = color * 1.08f;
            colors.disabledColor = new Color(0.3f, 0.3f, 0.3f, 0.7f);
            button.colors = colors;

            LayoutElement layout = buttonObject.AddComponent<LayoutElement>();
            layout.preferredHeight = 42f;
            if (width > 0)
            {
                layout.preferredWidth = width;
            }
            else
            {
                layout.flexibleWidth = 1f;
            }

            Text text = CreateText("Label", buttonObject.transform, 16, FontStyle.Bold, TextAnchor.MiddleCenter);
            text.text = label;
            text.color = Color.white;

            RectTransform textRect = text.rectTransform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;

            return button;
        }

        private Text CreateText(string elementName, Transform parent, int fontSize, FontStyle fontStyle, TextAnchor alignment)
        {
            GameObject textObject = CreateUiObject(elementName, parent);
            Text text = textObject.AddComponent<Text>();
            text.font = GetFont();
            text.fontSize = fontSize;
            text.fontStyle = fontStyle;
            text.alignment = alignment;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.supportRichText = true;

            LayoutElement layout = textObject.AddComponent<LayoutElement>();
            layout.minHeight = fontSize + 8;
            layout.preferredHeight = fontSize + 12;

            return text;
        }

        private Font GetFont()
        {
            if (_font != null)
            {
                return _font;
            }

            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_font == null)
            {
                _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }

            return _font;
        }

        private static GameObject CreateUiObject(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            return go;
        }
    }
}

