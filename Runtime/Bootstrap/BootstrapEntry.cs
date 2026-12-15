using System;
using System.Collections;

using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils
{
    /// <summary>
    /// Put this on an object of the clean entry scene (build index 0). It loads the bootstrap scene, waits until the game
    /// is ready (<see cref="BootstrapReady"/>), then loads the first content scene and unloads the entry scene. Content
    /// scenes therefore never run before the persistent objects exist. The Setup Checker (Tools &gt; Wagenheimer &gt;
    /// Unity Utils &gt; Bootstrap &gt; Run Diagnostic Checker) creates the scene and checks it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BootstrapEntry : MonoBehaviour
    {
        /// <summary>
        /// Optional: lets the game load the first scene its own way (for example through a loading screen with a fade).
        /// It receives the scene name and must load it; the entry waits for the enumerator to finish and does not unload
        /// anything itself afterwards.
        /// </summary>
        public static Func<string, IEnumerator> FirstSceneLoader { get; set; }

        private IEnumerator Start()
        {
            var settings = BootstrapSettings.Load();
            if (settings == null)
            {
                Debug.LogError("[Bootstrap] BootstrapEntry found no BootstrapSettings asset under Resources/Wagenheimer. Nothing was loaded.");
                yield break;
            }

            var started = Time.realtimeSinceStartup;
            yield return LoadBootstrap(settings);

            // One frame so the persistent objects run Awake and Start (save data loaded) before anything asks them.
            yield return null;

            var timeout = Mathf.Max(1f, settings.ReadyTimeoutSeconds);
            while (!BootstrapReady.AllReady && Time.realtimeSinceStartup - started < timeout)
                yield return null;

            var pending = BootstrapReady.Pending();
            if (pending.Count > 0)
            {
                Debug.LogError($"[Bootstrap] Not ready after {timeout:0}s, continuing anyway. Pending: {string.Join(", ", pending)}.");
            }

            var firstScene = ResolveFirstScene(settings);
            if (string.IsNullOrEmpty(firstScene))
            {
                Debug.LogError("[Bootstrap] No first scene to load. Set First Scene Name on the BootstrapSettings asset or add a content scene to Build Settings.");
                yield break;
            }

            Debug.Log($"[Bootstrap] Ready in {Time.realtimeSinceStartup - started:0.00}s, loading '{firstScene}'.");
            yield return LoadFirstScene(firstScene);
            BootstrapReady.MarkComplete();
        }

        private static IEnumerator LoadBootstrap(BootstrapSettings settings)
        {
            if (string.IsNullOrEmpty(settings.BootstrapSceneName) ||
                SceneManager.GetSceneByName(settings.BootstrapSceneName).isLoaded)
                yield break;

            var operation = SceneManager.LoadSceneAsync(settings.BootstrapSceneName, LoadSceneMode.Additive);
            if (operation == null)
            {
                Debug.LogError($"[Bootstrap] Scene '{settings.BootstrapSceneName}' is not in Build Settings.");
                yield break;
            }

            yield return operation;
        }

        private IEnumerator LoadFirstScene(string sceneName)
        {
            var entryScene = gameObject.scene;

#if UNITY_EDITOR
            var editorTarget = UnityEditor.SessionState.GetString(BootstrapLoader.PlayTargetSessionKey, "");
            if (!string.IsNullOrEmpty(editorTarget))
            {
                // Play was pressed on a content scene: run that one after the bootstrap, as the legacy flow does.
                UnityEditor.SessionState.EraseString(BootstrapLoader.PlayTargetSessionKey);
                UnityEditor.SessionState.SetString(BootstrapLoader.RedirectedSessionKey, "1");
                yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                    editorTarget, new LoadSceneParameters(LoadSceneMode.Additive));
                ActivateAndUnload(SceneManager.GetSceneByPath(editorTarget), entryScene);
                yield break;
            }
#endif

            if (FirstSceneLoader != null)
            {
                yield return FirstSceneLoader(sceneName);
                yield break;
            }

            var operation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Additive);
            if (operation == null)
            {
                Debug.LogError($"[Bootstrap] First scene '{sceneName}' is not in Build Settings.");
                yield break;
            }

            yield return operation;
            ActivateAndUnload(SceneManager.GetSceneByName(sceneName), entryScene);
        }

        private static void ActivateAndUnload(Scene loaded, Scene entryScene)
        {
            if (loaded.IsValid())
                SceneManager.SetActiveScene(loaded);

            if (entryScene.IsValid() && entryScene != loaded && entryScene.isLoaded)
                SceneManager.UnloadSceneAsync(entryScene);
        }

        private static string ResolveFirstScene(BootstrapSettings settings)
        {
            if (!string.IsNullOrEmpty(settings.FirstSceneName))
                return settings.FirstSceneName;

            for (var i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(SceneUtility.GetScenePathByBuildIndex(i));
                if (string.IsNullOrEmpty(name) ||
                    string.Equals(name, settings.BootstrapSceneName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, settings.EntrySceneName, StringComparison.OrdinalIgnoreCase))
                    continue;

                return name;
            }

            return null;
        }
    }
}
