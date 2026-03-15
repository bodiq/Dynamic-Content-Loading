using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SharedAssets.Scripts.Runtime.DynamicContent
{
    [Serializable]
    public class RemoteContentManifest
    {
        public string catalogPathTemplate = "Addressables/{BuildTarget}/catalog_{PlayerVersion}.json";
        public string contentRootName = "RemoteContentRuntimeRoot";
        public string terminalSceneName = "TerminalScene";
        public RemoteContentEntry[] items = Array.Empty<RemoteContentEntry>();
    }

    [Serializable]
    public class RemoteContentEntry
    {
        public string id;
        public string title;
        [TextArea] public string description;
        public string type = "scene";
        public string address;
        public string sceneLoadMode = "Single";

        public RemoteContentType GetContentType()
        {
            return string.Equals(type, "prefab", StringComparison.OrdinalIgnoreCase)
                ? RemoteContentType.Prefab
                : RemoteContentType.Scene;
        }

        public string GetDisplayName()
        {
            return string.IsNullOrWhiteSpace(title) ? id : title;
        }

        public LoadSceneMode GetSceneLoadMode()
        {
            return string.Equals(sceneLoadMode, "Additive", StringComparison.OrdinalIgnoreCase)
                ? LoadSceneMode.Additive
                : LoadSceneMode.Single;
        }
    }

    public enum RemoteContentType
    {
        Scene,
        Prefab
    }
}
