using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils
{
    /// <summary>
    /// Additively loads the bootstrap scene named in your <see cref="BootstrapSettings"/> asset
    /// as the game starts. A build's first scene still runs its Awake before the bootstrap scene is
    /// loaded; in the Editor, pressing Play on any other build scene starts on the bootstrap scene and
    /// loads that scene afterwards, so its Awake can rely on the persistent objects. See the package README for the full rationale.
    /// </summary>
    public static class BootstrapLoader
    {
        private const string SettingsResourcePath = "Wagenheimer/BootstrapSettings";
        private const string FallbackSettingsResourcePath = "BootstrapSettings";

#if UNITY_EDITOR
        /// <summary>Editor only: path of the scene to load once the bootstrap scene is running.</summary>
        public const string PlayTargetSessionKey = "Wagenheimer.Bootstrap.PlayTarget";

        /// <summary>Editor only: set while Play Mode was redirected to the bootstrap scene.</summary>
        public const string RedirectedSessionKey = "Wagenheimer.Bootstrap.Redirected";
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void EnsureBootstrapLoaded()
        {
            var settings = Resources.Load<BootstrapSettings>(SettingsResourcePath)
                        ?? Resources.Load<BootstrapSettings>(FallbackSettingsResourcePath);
            if (settings == null || string.IsNullOrEmpty(settings.BootstrapSceneName))
                return;

            var activeScene = SceneManager.GetActiveScene();

            // The entry scene (build index 0) owns the whole startup: BootstrapEntry loads the bootstrap scene, waits for
            // the game to be ready and then loads the first content scene. Nothing to do here.
            if (!string.IsNullOrEmpty(settings.EntrySceneName) &&
                string.Equals(activeScene.name, settings.EntrySceneName, System.StringComparison.OrdinalIgnoreCase))
                return;

            // When launching directly from the bootstrap scene (in the Editor or standalone player),
            // automatically load the first non-bootstrap content scene additively so the game does
            // not remain stuck on an empty persistent-objects scene.
            if (string.Equals(activeScene.name, settings.BootstrapSceneName, System.StringComparison.OrdinalIgnoreCase))
            {
#if UNITY_EDITOR
                if (TryLoadPlayTarget())
                    return;
#endif
                LoadFirstContentSceneAdditively(settings.BootstrapSceneName);
                return;
            }

            if (SceneManager.GetSceneByName(settings.BootstrapSceneName).isLoaded)
                return;

            SceneManager.LoadScene(settings.BootstrapSceneName, LoadSceneMode.Additive);
        }

#if UNITY_EDITOR
        private static bool TryLoadPlayTarget()
        {
            var path = UnityEditor.SessionState.GetString(PlayTargetSessionKey, "");
            if (string.IsNullOrEmpty(path))
                return false;

            UnityEditor.SessionState.EraseString(PlayTargetSessionKey);
            UnityEditor.SessionState.SetString(RedirectedSessionKey, "1");

            var host = new GameObject("BootstrapPlayTargetLoader") { hideFlags = HideFlags.HideInHierarchy };
            Object.DontDestroyOnLoad(host);
            host.AddComponent<PlayTargetLoader>().ScenePath = path;
            return true;
        }

        private sealed class PlayTargetLoader : MonoBehaviour
        {
            public string ScenePath;

            private System.Collections.IEnumerator Start()
            {
                // One frame so the bootstrap objects have run Awake and Start (save data loaded).
                yield return null;

                yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                    ScenePath, new LoadSceneParameters(LoadSceneMode.Additive));

                var loaded = SceneManager.GetSceneByPath(ScenePath);
                if (loaded.IsValid())
                    SceneManager.SetActiveScene(loaded);

                Destroy(gameObject);
            }
        }
#endif

        private static void LoadFirstContentSceneAdditively(string bootstrapSceneName)
        {
            var sceneCount = SceneManager.sceneCountInBuildSettings;
            if (sceneCount <= 0)
            {
                Debug.LogWarning("[UnityUtils] Bootstrap scene played directly, but no scenes are configured in Build Settings.");
                return;
            }

            var targetIndex = -1;
            string targetName = null;

            for (var i = 0; i < sceneCount; i++)
            {
                var scenePath = SceneUtility.GetScenePathByBuildIndex(i);
                if (string.IsNullOrEmpty(scenePath)) continue;

                var sceneName = System.IO.Path.GetFileNameWithoutExtension(scenePath);
                if (!string.Equals(sceneName, bootstrapSceneName, System.StringComparison.OrdinalIgnoreCase))
                {
                    targetIndex = i;
                    targetName = sceneName;
                    break;
                }
            }

            if (targetIndex < 0)
            {
                Debug.LogWarning("[UnityUtils] Bootstrap scene played directly, but no non-bootstrap content scenes found in Build Settings.");
                return;
            }

            Debug.Log($"[UnityUtils] Bootstrap scene is active — auto-loading first content scene '{targetName}' (build index {targetIndex}) additively.");
            var operation = SceneManager.LoadSceneAsync(targetIndex, LoadSceneMode.Additive);
            if (operation == null) return;

            operation.completed += _ =>
            {
                var loadedScene = SceneManager.GetSceneByBuildIndex(targetIndex);
                if (loadedScene.IsValid())
                {
                    SceneManager.SetActiveScene(loadedScene);
                }
            };
        }
    }
}
