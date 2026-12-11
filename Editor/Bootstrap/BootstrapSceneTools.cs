using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// One-time setup and maintenance menu commands for the Bootstrap Scene Kit. Everything here is
    /// driven by a <see cref="BootstrapSettings"/> asset you create in your own project — see
    /// <c>Tools &gt; Unity Utils &gt; Bootstrap &gt; Create Settings Asset</c>.
    /// </summary>
    public static class BootstrapSceneTools
    {
        private const string DefaultSettingsPath = "Assets/Resources/Wagenheimer/BootstrapSettings.asset";

        [MenuItem("Tools/Wagenheimer/Unity Utils/Bootstrap/Run Diagnostic Checker...", priority = 151)]
        public static void RunDiagnosticChecker()
        {
            UnityUtilsHubWindow.Open(UnityUtilsHubWindow.Tab.Bootstrap);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Bootstrap/Create Settings Asset", priority = 152)]
        public static void CreateSettingsAsset()
        {
            var existing = FindSettings();
            if (existing != null)
            {
                Selection.activeObject = existing;
                EditorUtility.DisplayDialog("Bootstrap Settings",
                    $"A BootstrapSettings asset already exists at:\n{AssetDatabase.GetAssetPath(existing)}",
                    "OK");
                return;
            }

            var directory = AssetDirectoryOf(DefaultSettingsPath);
            if (!AssetDatabase.IsValidFolder(directory))
                CreateFolderRecursive(directory);

            var settings = ScriptableObject.CreateInstance<BootstrapSettings>();
            AssetDatabase.CreateAsset(settings, DefaultSettingsPath);
            AssetDatabase.SaveAssets();

            Selection.activeObject = settings;
            EditorUtility.DisplayDialog("Bootstrap Settings",
                "Created a BootstrapSettings asset. Set the bootstrap scene name and drag in your " +
                "persistent prefabs (Main/Audio/Music/...), then run 'Create/Rebuild Bootstrap Scene'.",
                "OK");
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Bootstrap/Create or Rebuild Bootstrap Scene", priority = 153)]
        public static void CreateOrRebuildBootstrapScene()
        {
            var settings = RequireSettings();
            if (settings == null)
                return;

            if (settings.PersistentPrefabs == null || settings.PersistentPrefabs.Length == 0)
            {
                EditorUtility.DisplayDialog("Bootstrap Settings",
                    "Add at least one prefab to Persistent Prefabs on the BootstrapSettings asset first.",
                    "OK");
                return;
            }

            var scenePath = ScenePathFor(settings.BootstrapSceneName);
            if (File.Exists(scenePath) && !EditorUtility.DisplayDialog("Rebuild Bootstrap Scene",
                    $"'{scenePath}' already exists. Rebuilding recreates it from Persistent Prefabs only: objects added by hand and " +
                    "prefab overrides made in that scene are lost.\n\nTo only add the prefabs it is missing, use 'Add Missing Prefabs' instead.",
                    "Rebuild", "Cancel"))
                return;

            var setup = EditorSceneManager.GetSceneManagerSetup();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            foreach (var prefab in settings.PersistentPrefabs)
            {
                if (prefab == null)
                    continue;

                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                if (instance != null)
                    EditorSceneManager.MoveGameObjectToScene(instance, scene);
            }

            var directory = AssetDirectoryOf(scenePath);
            if (!AssetDatabase.IsValidFolder(directory))
                CreateFolderRecursive(directory);

            EditorSceneManager.SaveScene(scene, scenePath);
            EnsureSceneInBuildSettings(scenePath);

            if (setup != null && setup.Length > 0)
                EditorSceneManager.RestoreSceneManagerSetup(setup);

            EditorUtility.DisplayDialog("Bootstrap Scene",
                $"Created/updated {scenePath} with {settings.PersistentPrefabs.Count(p => p != null)} prefab(s) and added it to Build Settings.",
                "OK");
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Bootstrap/Remove Persistent Prefabs From Active Scene", priority = 155)]
        public static void RemoveFromActiveScene()
        {
            var settings = RequireSettings();
            if (settings == null)
                return;

            var targetGuids = TargetGuidsFor(settings);
            if (targetGuids == null)
                return;

            var scene = EditorSceneManager.GetActiveScene();
            var bootstrapScenePath = ScenePathFor(settings.BootstrapSceneName);
            if (scene.path == bootstrapScenePath)
            {
                EditorUtility.DisplayDialog("Remove Persistent Prefabs",
                    "The active scene is the bootstrap scene itself — nothing to remove.", "OK");
                return;
            }

            if (!EditorUtility.DisplayDialog("Remove Persistent Prefabs",
                    $"Remove the persistent prefab instances from '{scene.name}' and save the scene?", "Remove and Save", "Cancel"))
                return;

            var removedAny = RemoveFromScene(scene, targetGuids);
            if (removedAny)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }

            EditorUtility.DisplayDialog("Remove Persistent Prefabs",
                removedAny
                    ? $"Removed persistent prefab instances from '{scene.name}'."
                    : $"'{scene.name}' had no persistent prefab instances.",
                "OK");
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Bootstrap/Remove Persistent Prefabs From Other Scenes", priority = 154)]
        public static void RemoveFromOtherScenes()
        {
            var settings = RequireSettings();
            if (settings == null)
                return;

            var targetGuids = TargetGuidsFor(settings);
            if (targetGuids == null)
                return;

            if (!CleanupAssetUtility.SaveCurrentScenesIfNeeded())
                return;

            var bootstrapScenePath = ScenePathFor(settings.BootstrapSceneName);
            var setup = EditorSceneManager.GetSceneManagerSetup();

            var scenePaths = CleanupAssetUtility.GetProjectScenePaths();
            var changedScenes = 0;

            if (!EditorUtility.DisplayDialog("Remove Persistent Prefabs",
                    $"Open {scenePaths.Length} project scene(s), remove the persistent prefab instances and save them?\nThis cannot be undone from the Editor.",
                    "Remove and Save", "Cancel"))
                return;

            try
            {
                for (var i = 0; i < scenePaths.Length; i++)
                {
                    var scenePath = scenePaths[i];
                    if (scenePath == bootstrapScenePath)
                        continue;

                    if (EditorUtility.DisplayCancelableProgressBar("Removing Persistent Prefabs",
                            scenePath, (float)i / scenePaths.Length))
                        break;

                    if (!CleanupAssetUtility.TryOpenScene(scenePath, out var scene))
                        continue;

                    if (!RemoveFromScene(scene, targetGuids))
                        continue;

                    EditorSceneManager.MarkSceneDirty(scene);
                    EditorSceneManager.SaveScene(scene);
                    changedScenes++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (setup != null && setup.Length > 0)
                    EditorSceneManager.RestoreSceneManagerSetup(setup);
            }

            EditorUtility.DisplayDialog("Remove Persistent Prefabs",
                $"Removed persistent prefab instances from {changedScenes} scene(s).", "OK");
        }

        private static System.Collections.Generic.HashSet<string> TargetGuidsFor(BootstrapSettings settings)
        {
            var targetGuids = (settings.PersistentPrefabs ?? System.Array.Empty<GameObject>())
                .Where(p => p != null)
                .Select(p => AssetDatabase.GetAssetPath(p))
                .Select(AssetDatabase.AssetPathToGUID)
                .ToHashSet();

            if (targetGuids.Count != 0)
                return targetGuids;

            EditorUtility.DisplayDialog("Bootstrap Settings",
                "Add at least one prefab to Persistent Prefabs on the BootstrapSettings asset first.",
                "OK");
            return null;
        }

        private static bool RemoveFromScene(Scene scene, System.Collections.Generic.HashSet<string> targetGuids)
        {
            var removedAny = false;

            foreach (var root in scene.GetRootGameObjects())
            {
                if (!PrefabUtility.IsPartOfAnyPrefab(root))
                    continue;

                var sourcePath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
                if (string.IsNullOrEmpty(sourcePath))
                    continue;

                if (!targetGuids.Contains(AssetDatabase.AssetPathToGUID(sourcePath)))
                    continue;

                Object.DestroyImmediate(root);
                removedAny = true;
            }

            return removedAny;
        }

        /// <summary>
        /// The settings asset the runtime loader would use: one at a Resources path BootstrapLoader asks
        /// for (in its order) when there is one, otherwise the first asset found.
        /// </summary>
        internal static BootstrapSettings FindSettings()
        {
            var paths = AssetDatabase.FindAssets("t:BootstrapSettings").Select(AssetDatabase.GUIDToAssetPath).ToArray();
            if (paths.Length == 0)
                return null;

            var chosen = BootstrapStatus.RuntimeResourcePaths
                .Select(runtime => paths.FirstOrDefault(p => BootstrapStatus.RuntimePathOf(p) == runtime))
                .FirstOrDefault(p => p != null) ?? paths[0];
            return AssetDatabase.LoadAssetAtPath<BootstrapSettings>(chosen);
        }

        /// <summary>
        /// Instantiates the persistent prefabs the bootstrap scene does not contain yet, keeping
        /// everything already in it (unlike Create/Rebuild, which recreates the scene from the list).
        /// </summary>
        public static void AddMissingPrefabsToBootstrapScene()
        {
            var status = BootstrapStatus.Capture();
            if (!status.SceneExists)
            {
                CreateOrRebuildBootstrapScene();
                return;
            }

            var missing = status.MissingFromScene.ToList();
            if (missing.Count == 0) return;

            var scene = SceneManager.GetSceneByPath(status.ScenePath);
            var wasOpen = scene.IsValid() && scene.isLoaded;
            if (!wasOpen)
                scene = EditorSceneManager.OpenScene(status.ScenePath, OpenSceneMode.Additive);

            foreach (var info in missing)
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(info.Prefab, scene);
                if (instance != null) Undo.RegisterCreatedObjectUndo(instance, "Add persistent prefab");
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            if (!wasOpen)
                EditorSceneManager.CloseScene(scene, true);
            Debug.Log($"[BootstrapSceneTools] Added {missing.Count} persistent prefab(s) to '{status.ScenePath}': {string.Join(", ", missing.Select(m => m.Prefab.name))}.");
        }

        internal static void EnsureFolder(string path)
        {
            if (!AssetDatabase.IsValidFolder(path))
                CreateFolderRecursive(path);
        }

        private static BootstrapSettings RequireSettings()
        {
            var settings = FindSettings();
            if (settings == null)
            {
                EditorUtility.DisplayDialog("Bootstrap Settings",
                    "No BootstrapSettings asset found. Run '1. Create Settings Asset' first.", "OK");
            }

            return settings;
        }

        internal static string ScenePathFor(string sceneName)
        {
            var existing = AssetDatabase.FindAssets($"t:Scene {sceneName}")
                .Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == sceneName);

            return existing ?? $"Assets/Scenes/{sceneName}.unity";
        }

        internal static void EnsureSceneInBuildSettings(string scenePath)
        {
            var scenes = EditorBuildSettings.scenes.ToList();
            if (scenes.Any(s => s.path == scenePath))
                return;

            scenes.Add(new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        /// <summary>
        /// Unlike <see cref="Path.GetDirectoryName(string)"/> — which normalizes '/' to '\' on
        /// Windows, breaking any subsequent '/'-based splitting of a Unity asset path — this stays
        /// on plain forward slashes throughout, matching what AssetDatabase always expects.
        /// </summary>
        private static string AssetDirectoryOf(string assetPath)
        {
            var lastSlash = assetPath.LastIndexOf('/');
            return lastSlash < 0 ? string.Empty : assetPath[..lastSlash];
        }

        private static void CreateFolderRecursive(string path)
        {
            var parts = path.Split('/');
            var current = parts[0];

            for (var i = 1; i < parts.Length; i++)
            {
                var next = $"{current}/{parts[i]}";
                if (!AssetDatabase.IsValidFolder(next))
                {
                    var createdGuid = AssetDatabase.CreateFolder(current, parts[i]);
                    if (string.IsNullOrEmpty(createdGuid))
                        Debug.LogError($"[BootstrapSceneTools] Failed to create folder '{next}'.");
                }

                current = next;
            }
        }
    }
}

