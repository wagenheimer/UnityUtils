using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Finds and removes missing MonoBehaviour script components from GameObjects
    /// across active scenes, all scenes, and all prefabs in the project.
    ///
    /// Fixes "The referenced script on this Behaviour is missing!" and
    /// "Component at index X could not be loaded" console warnings.
    /// </summary>
    public static class MissingScriptCleaner
    {
        public struct ScanResult
        {
            public int MissingScriptCount;
            public int AffectedScenesCount;
            public int AffectedPrefabsCount;

            /// <summary>Assets with missing-script objects that live on no GameObject (ScriptableObjects, sub-assets, Preloaded Assets).</summary>
            public int AffectedAssetsCount;
            public List<string> Details;
            public List<CleanupIssueItem> Items;
        }

        public struct CleanResult
        {
            public int MissingScriptsRemoved;
            public int ScenesModified;
            public int PrefabsModified;
            public List<CleanupModificationRecord> Modifications;
        }

        #region Menu Items

        [MenuItem("Tools/Wagenheimer/Unity Utils/Cleanup/Missing Scripts/Remove Missing Scripts (Active Scene Only)", priority = 51)]
        public static void RunOnActiveScene()
        {
            var scene = EditorSceneManager.GetActiveScene();
            var removed = CleanScene(scene);

            if (removed > 0)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }

            var msg = $"Removed {removed} missing script(s) from '{scene.name}'.";
            Debug.Log($"[MissingScriptCleaner] {msg}");
            EditorUtility.DisplayDialog("Remove Missing Scripts", msg, "OK");
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Cleanup/Missing Scripts/Remove Missing Scripts (All Scenes)", priority = 52)]
        public static void RunOnAllScenes()
        {
            if (!EditorUtility.DisplayDialog("Remove Missing Scripts (All Scenes)",
                    "This opens every scene in the project and removes all missing MonoBehaviour scripts.\n\n" +
                    "Make sure your work is saved before proceeding.", "Proceed", "Cancel"))
                return;

            var result = CleanAllScenes();
            var msg = $"Removed {result.MissingScriptsRemoved} missing script(s) across {result.ScenesModified} scene(s).";
            Debug.Log($"[MissingScriptCleaner] {msg}");
            EditorUtility.DisplayDialog("Remove Missing Scripts", msg, "OK");
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Cleanup/Missing Scripts/Remove Missing Scripts (All Prefabs)", priority = 53)]
        public static void RunOnAllPrefabs()
        {
            if (!EditorUtility.DisplayDialog("Remove Missing Scripts (All Prefabs)",
                    "This scans every prefab in the project and removes all missing MonoBehaviour scripts.\n\n" +
                    "Make sure your work is saved before proceeding.", "Proceed", "Cancel"))
                return;

            var result = CleanAllPrefabs();
            var msg = $"Removed {result.MissingScriptsRemoved} missing script(s) across {result.PrefabsModified} prefab(s).";
            Debug.Log($"[MissingScriptCleaner] {msg}");
            EditorUtility.DisplayDialog("Remove Missing Scripts", msg, "OK");
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Cleanup/Missing Scripts/Remove Missing Scripts (All Scenes && Prefabs)", priority = 54)]
        public static void RunOnAllScenesAndPrefabs()
        {
            if (!EditorUtility.DisplayDialog("Remove Missing Scripts",
                    "This opens every scene and prefab in the project, removes all missing MonoBehaviour scripts, and saves modified assets.\n\n" +
                    "Make sure your work is saved before proceeding.", "Proceed", "Cancel"))
                return;

            var sceneRes = CleanAllScenes();
            var prefabRes = CleanAllPrefabs();

            var totalRemoved = sceneRes.MissingScriptsRemoved + prefabRes.MissingScriptsRemoved;
            var msg = $"Removed {totalRemoved} missing script(s) ({sceneRes.ScenesModified} scene(s), {prefabRes.PrefabsModified} prefab(s) cleaned).";
            Debug.Log($"[MissingScriptCleaner] {msg}");
            EditorUtility.DisplayDialog("Remove Missing Scripts", msg, "OK");
        }

        #endregion

        #region Core Scan & Clean Logic

        /// <summary>Synchronous scan for menu items and API callers (modal progress bar with Cancel).</summary>
        public static ScanResult ScanProject()
        {
            var scan = default(ScanResult);
            CleanupRunner.RunBlocking("Scanning missing scripts", p => ScanProjectRoutine(p, r => scan = r));
            return scan;
        }

        /// <summary>Time-sliced scan: run it with <see cref="CleanupRunner.Start"/>; yields after every asset.</summary>
        public static System.Collections.IEnumerator ScanProjectRoutine(CleanupProgress progress, System.Action<ScanResult> done)
        {
            var scan = new ScanResult
            {
                Details = new List<string>(),
                Items = new List<CleanupIssueItem>()
            };
            MissingScriptLocator.BeginScan();
            progress.EnsureStageCount(2);

            yield return ProjectSweep.Run(progress, "Scanning missing scripts",
                (scenePath, scene) =>
                {
                    int count = 0;
                    foreach (var root in scene.GetRootGameObjects())
                        count += Collect(root, scenePath, true, scan.Items);

                    if (count > 0)
                    {
                        scan.MissingScriptCount += count;
                        scan.AffectedScenesCount++;
                        scan.Details.Add($"[Scene] {scenePath}: {count} missing script(s)");
                    }

                    return false;
                },
                prefabPath =>
                {
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                    if (prefab == null) return;

                    var count = Collect(prefab, prefabPath, false, scan.Items);
                    if (count <= 0) return;

                    scan.MissingScriptCount += count;
                    scan.AffectedPrefabsCount++;
                    scan.Details.Add($"[Prefab] {prefabPath}: {count} missing script(s)");
                },
                saveScenes: false);
            if (progress.CancelRequested) yield break;

            // What the GameObject scan cannot see, and what Unity reports as "Game Object '<null>'" at runtime.
            var assetScan = default(MissingScriptAssetScanner.ScanResult);
            yield return MissingScriptAssetScanner.ScanRoutine(progress, r => assetScan = r);
            if (assetScan != null)
            {
                var assetItems = MissingScriptAssetScanner.ToItems(assetScan).ToList();
                scan.Items.AddRange(assetItems);
                scan.MissingScriptCount += assetScan.MissingCount;
                scan.AffectedAssetsCount = assetItems.Count;
                foreach (var item in assetItems)
                    scan.Details.Add($"[Asset] {item.AssetPath}: {item.Count} missing script(s)");
            }

            foreach (var item in scan.Items)
                scan.Details.Add($"  {item.AssetPath} → {item.TargetName}: {item.Description}");

            done(scan);
        }

        /// <summary>One item per GameObject with missing scripts: where it is and which scripts they were.</summary>
        private static int Collect(GameObject go, string containerPath, bool isScene, List<CleanupIssueItem> items)
        {
            int total = 0;
            var count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
            if (count > 0)
            {
                total += count;
                var names = MissingScriptLocator.Describe(go, containerPath, out string origin);
                string scripts = names.Count == 0
                    ? "script not identified"
                    : string.Join("; ", names) + (names.Count < count ? $"; +{count - names.Count} not identified" : string.Empty);

                items.Add(new CleanupIssueItem
                {
                    AssetPath = containerPath,
                    TargetName = MissingScriptLocator.HierarchyPath(go),
                    Description = $"{MissingScriptLocator.HierarchyPath(go)} — {count} missing: {scripts}" +
                                  (origin != null ? $" (comes from prefab {origin}: fix it there)" : string.Empty),
                    Category = "MissingScript",
                    IsScene = isScene,
                    IsPrefab = !isScene,
                    Count = count,
                    ObjectPath = MissingScriptLocator.IndexPath(go)
                });
            }

            for (int i = 0; i < go.transform.childCount; i++)
                total += Collect(go.transform.GetChild(i).gameObject, containerPath, isScene, items);
            return total;
        }

        public static CleanResult CleanAllScenes()
        {
            var result = default(CleanResult);
            CleanupRunner.RunBlocking("Removing missing scripts (scenes)", p => CleanAllScenesRoutine(p, r => result = r));
            return result;
        }

        public static System.Collections.IEnumerator CleanAllScenesRoutine(CleanupProgress progress, System.Action<CleanResult> done)
        {
            var result = new CleanResult { Modifications = new List<CleanupModificationRecord>() };

            yield return ProjectSweep.Run(progress, "Removing missing scripts (scenes)",
                (scenePath, scene) =>
                {
                    var removed = CleanScene(scene);
                    if (removed <= 0) return false;

                    result.MissingScriptsRemoved += removed;
                    result.ScenesModified++;
                    result.Modifications.Add(new CleanupModificationRecord
                    {
                        AssetPath = scenePath,
                        ActionTaken = $"Removed {removed} missing script(s)",
                        ItemsFixed = removed,
                        IsScene = true,
                        IsPrefab = false
                    });
                    return true;
                },
                onPrefab: null,
                saveScenes: true);

            done(result);
        }

        public static CleanResult CleanAllPrefabs()
        {
            var result = default(CleanResult);
            CleanupRunner.RunBlocking("Removing missing scripts (prefabs)", p => CleanAllPrefabsRoutine(p, r => result = r));
            return result;
        }

        public static System.Collections.IEnumerator CleanAllPrefabsRoutine(CleanupProgress progress, System.Action<CleanResult> done)
        {
            var result = new CleanResult { Modifications = new List<CleanupModificationRecord>() };

            yield return ProjectSweep.Run(progress, "Removing missing scripts (prefabs)",
                onScene: null,
                onPrefab: prefabPath =>
                {
                    var removed = CleanPrefab(prefabPath);
                    if (removed <= 0) return;

                    result.MissingScriptsRemoved += removed;
                    result.PrefabsModified++;
                    result.Modifications.Add(new CleanupModificationRecord
                    {
                        AssetPath = prefabPath,
                        ActionTaken = $"Removed {removed} missing script(s)",
                        ItemsFixed = removed,
                        IsScene = false,
                        IsPrefab = true
                    });
                },
                saveScenes: false);

            done(result);
        }

        public static int CleanScene(Scene scene)
        {
            var count = 0;
            var roots = scene.GetRootGameObjects();
            foreach (var root in roots)
            {
                count += CleanGameObjectRecursive(root);
            }
            return count;
        }

        public static int CleanPrefab(string prefabPath)
        {
            var root = CleanupAssetUtility.LoadPrefabContents(prefabPath);
            if (root == null) return 0;

            try
            {
                var count = CleanGameObjectRecursive(root);
                if (count > 0)
                {
                    if (!CleanupAssetUtility.TrySavePrefabContents(root, prefabPath))
                        return 0;
                }
                return count;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static int CleanGameObjectRecursive(GameObject go)
        {
            var count = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);

            for (int i = 0; i < go.transform.childCount; i++)
            {
                count += CleanGameObjectRecursive(go.transform.GetChild(i).gameObject);
            }

            return count;
        }

        private static int CountMissingInScene(Scene scene)
        {
            var count = 0;
            foreach (var root in scene.GetRootGameObjects())
            {
                count += CountMissingInHierarchy(root);
            }
            return count;
        }

        private static int CountMissingInHierarchy(GameObject go)
        {
            var count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
            for (int i = 0; i < go.transform.childCount; i++)
            {
                count += CountMissingInHierarchy(go.transform.GetChild(i).gameObject);
            }
            return count;
        }

        #endregion
    }
}
