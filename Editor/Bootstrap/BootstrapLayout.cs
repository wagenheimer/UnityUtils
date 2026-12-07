using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>Row-by-row view of the bootstrap scene hierarchy and the "Move to Root" fix.</summary>
    internal static partial class BootstrapPersistenceChecks
    {
        internal sealed class LayoutRow
        {
            public string Name;
            public string Role;
            public string Verdict;
            public bool Ok;
            public bool IsChild;
        }

        /// <summary>Every root, plus the self-persisting objects nested under it. Opens the scene additively when needed.</summary>
        internal static List<LayoutRow> DescribeLayout(string scenePath)
        {
            var rows = new List<LayoutRow>();
            var scene = SceneManager.GetSceneByPath(scenePath);
            var openedHere = !scene.isLoaded;
            if (openedHere) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);

            try
            {
                var roots = scene.GetRootGameObjects();
                var masterAudioPersists = Components(roots, MasterAudioType).Any(c => ReadBool(c, "persistBetweenScenes") == true);

                foreach (var root in roots)
                {
                    var kind = SelfPersistingKind(root);
                    var persists = Persists(root) || (kind == "Playlist Controller" && masterAudioPersists);
                    rows.Add(new LayoutRow
                    {
                        Name = root.name,
                        Role = kind ?? "Root object",
                        Ok = persists && RemovedScripts(root).Count == 0,
                        Verdict = RemovedScripts(root).Count > 0 ? $"{RemovedScripts(root).Count} prefab script(s) REMOVED in this scene"
                            : persists ? "root, survives scene loads" : "root, but nothing calls DontDestroyOnLoad on it"
                    });

                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    {
                        var childKind = t == root.transform ? null : SelfPersistingKind(t.gameObject);
                        if (childKind == null) continue;
                        // Rewired may live inside a persisting object; MasterAudio objects must be roots.
                        var fine = childKind == "Rewired Input Manager" && persists;
                        rows.Add(new LayoutRow
                        {
                            Name = HierarchyPath(t.gameObject),
                            Role = childKind,
                            Ok = fine,
                            IsChild = true,
                            Verdict = fine ? "child of a persisting object (allowed)" : "must be a ROOT object"
                        });
                    }
                }
            }
            finally
            {
                if (openedHere) EditorSceneManager.CloseScene(scene, true);
            }

            return rows;
        }

        /// <summary>Scripts the prefab has but this scene instance deleted (a "Removed Component" override).</summary>
        private static List<UnityEditor.SceneManagement.RemovedComponent> RemovedScripts(GameObject root) =>
            PrefabUtility.IsOutermostPrefabInstanceRoot(root)
                ? PrefabUtility.GetRemovedComponents(root).Where(r => r.assetComponent is MonoBehaviour).ToList()
                : new List<UnityEditor.SceneManagement.RemovedComponent>();

        private static void CheckRemovedScripts(DiagnosticReport report, string scenePath, GameObject[] roots)
        {
            var details = roots.SelectMany(root => RemovedScripts(root)
                    .Select(r => $"{root.name}: {r.assetComponent.GetType().Name} (on {r.assetComponent.name})"))
                .ToList();
            if (details.Count == 0) return;

            BootstrapChecker.Add(report, "persist-removed-scripts", Category,
                $"{details.Count} prefab script(s) removed in the bootstrap scene",
                "The prefab has these scripts, but the instance in the bootstrap scene deleted them, so they never run " +
                "(and the object may not persist). Restore them unless the removal was on purpose.",
                DiagnosticSeverity.Error, () => RestoreRemovedScripts(scenePath), "Restore Scripts",
                details: details, confirm: true);
        }

        internal static void RestoreRemovedScripts(string scenePath)
        {
            var scene = SceneManager.GetSceneByPath(scenePath);
            var openedHere = !scene.isLoaded;
            if (openedHere) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);

            try
            {
                // Repeat: a script required by another one can only be restored first.
                for (var pass = 0; pass < 3; pass++)
                    foreach (var removed in scene.GetRootGameObjects().SelectMany(RemovedScripts))
                        removed.Revert();

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
            finally
            {
                if (openedHere) EditorSceneManager.CloseScene(scene, true);
            }
        }

        /// <summary>
        /// Moves nested MasterAudio, Playlist Controllers and (non-persisting) Rewired managers to the scene root. A child
        /// that comes from a prefab asset is saved as its own prefab, removed from the parent prefab, instantiated at the
        /// root and added to Persistent Prefabs.
        /// </summary>
        internal static void MoveSelfPersistingToRoot(string scenePath)
        {
            var scene = SceneManager.GetSceneByPath(scenePath);
            var openedHere = !scene.isLoaded;
            if (openedHere) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);

            try
            {
                var nested = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Transform>(true)
                        .Where(t => t != root.transform)
                        .Select(t => t.gameObject)
                        .Where(go =>
                        {
                            var kind = SelfPersistingKind(go);
                            return kind != null && (kind != "Rewired Input Manager" || !Persists(root));
                        }))
                    .ToList();

                foreach (var go in nested)
                {
                    if (go == null) continue;
                    if (IsMovable(go))
                        Undo.SetTransformParent(go.transform, null, "Move to scene root");
                    else
                        ExtractFromPrefab(scene, go);
                }

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
            finally
            {
                if (openedHere) EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void ExtractFromPrefab(Scene scene, GameObject go)
        {
            var outer = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            var parentPath = outer != null ? PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(outer) : null;
            if (string.IsNullOrEmpty(parentPath))
            {
                Debug.LogWarning($"[UnityUtils] Could not find the prefab that holds '{HierarchyPath(go)}'; move it by hand.");
                return;
            }

            var relative = RelativePath(outer.transform, go.transform);
            var newPath = AssetDatabase.GenerateUniqueAssetPath($"{Path.GetDirectoryName(parentPath)?.Replace('\\', '/')}/{go.name}.prefab");
            GameObject asset = null;

            var contents = PrefabUtility.LoadPrefabContents(parentPath);
            try
            {
                var target = FindByRelativePath(contents.transform, relative);
                if (target != null) asset = PrefabUtility.SaveAsPrefabAsset(target.gameObject, newPath);
                if (asset != null)
                {
                    Object.DestroyImmediate(target.gameObject);
                    PrefabUtility.SaveAsPrefabAsset(contents, parentPath);
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            if (asset == null)
            {
                Debug.LogWarning($"[UnityUtils] Could not extract '{relative}' from '{parentPath}'; move it by hand.");
                return;
            }

            PrefabUtility.InstantiatePrefab(asset, scene);

            var settings = BootstrapStatus.Capture().Settings;
            if (settings != null)
            {
                Undo.RecordObject(settings, "Add persistent prefab");
                settings.PersistentPrefabs = (settings.PersistentPrefabs ?? new GameObject[0]).Append(asset).ToArray();
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssets();
            }

            Debug.Log($"[UnityUtils] '{relative}' moved out of '{parentPath}' into '{newPath}'. Check references that pointed to it.");
        }
    }
}
