using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// When Play is pressed on a content scene, starts Play Mode on the bootstrap scene instead and
    /// lets <see cref="BootstrapLoader"/> load the open scene afterwards. Without this, the open scene
    /// runs its Awake before the additively loaded bootstrap scene exists.
    /// </summary>
    [InitializeOnLoad]
    internal static class BootstrapPlayModeStarter
    {
        static BootstrapPlayModeStarter()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode)
                RedirectToBootstrap();
            else if (state == PlayModeStateChange.EnteredEditMode)
                Restore();
        }

        private static void RedirectToBootstrap()
        {
            // Leave alone: a start scene set by someone else, and multi-scene setups.
            if (EditorSceneManager.playModeStartScene != null || SceneManager.sceneCount != 1)
                return;

            var settings = UnityEngine.Resources.Load<BootstrapSettings>("Wagenheimer/BootstrapSettings")
                        ?? UnityEngine.Resources.Load<BootstrapSettings>("BootstrapSettings");
            if (settings == null || string.IsNullOrEmpty(settings.BootstrapSceneName))
                return;

            // With an entry scene, Play starts there (it loads the bootstrap, waits for the game, then the target scene).
            var startName = string.IsNullOrEmpty(settings.EntrySceneName) ? settings.BootstrapSceneName : settings.EntrySceneName;

            // Only scenes of the build: this skips unsaved scenes and the Test Runner's temporary one.
            var openScene = SceneManager.GetActiveScene();
            if (openScene.buildIndex < 0 ||
                string.Equals(openScene.name, settings.BootstrapSceneName, System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(openScene.name, startName, System.StringComparison.OrdinalIgnoreCase))
                return;

            foreach (var buildScene in EditorBuildSettings.scenes)
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(buildScene.path);
                if (!buildScene.enabled ||
                    !string.Equals(name, startName, System.StringComparison.OrdinalIgnoreCase))
                    continue;

                if (openScene.isDirty)
                    UnityEngine.Debug.LogWarning($"[UnityUtils] '{openScene.name}' has unsaved changes. Play Mode loads it from disk, so save it to test them.");

                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(buildScene.path);
                SessionState.SetString(BootstrapLoader.PlayTargetSessionKey, openScene.path);
                return;
            }
        }

        private static void Restore()
        {
            if (string.IsNullOrEmpty(SessionState.GetString(BootstrapLoader.RedirectedSessionKey, "")) &&
                string.IsNullOrEmpty(SessionState.GetString(BootstrapLoader.PlayTargetSessionKey, "")))
                return;

            EditorSceneManager.playModeStartScene = null;
            SessionState.EraseString(BootstrapLoader.PlayTargetSessionKey);
            SessionState.EraseString(BootstrapLoader.RedirectedSessionKey);
        }
    }
}
