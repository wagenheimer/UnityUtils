using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Wagenheimer.UnityUtils.Pooling;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Lists every SpawnPool in the open scenes, the open prefab stage and (optionally) every prefab
    /// asset, flags entries without prefab or duplicated prefabs, and fixes them in one click.
    /// </summary>
    internal sealed class SpawnPoolCheckerWindow : EditorWindow
    {
        private sealed class Entry
        {
            public SpawnPool Pool;
            public string Location;
            public string Path;
            public bool IsAsset;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private Vector2 _scroll;
        private bool _includePrefabAssets;
        private bool _onlyIssues = true;
        private string _status = string.Empty;

        [MenuItem("Tools/Wagenheimer/Unity Utils/Pooling/Pool Checker...", priority = 177)]
        internal static void Open()
        {
            var window = GetWindow<SpawnPoolCheckerWindow>();
            window.titleContent = new GUIContent("Pool Checker", EditorGUIUtility.FindTexture("d_Prefab Icon"));
            window.minSize = new Vector2(460, 240);
            window.Show();
        }

        private void OnEnable()
        {
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            EditorSceneManager.activeSceneChangedInEditMode += OnSceneChanged;
            Scan();
        }

        private void OnDisable()
        {
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            EditorSceneManager.activeSceneChangedInEditMode -= OnSceneChanged;
        }

        private void OnHierarchyChanged() => Repaint();

        private void OnSceneChanged(Scene from, Scene to) => Scan();

        // Prefab-asset scans are slow; only the cheap scene scan refreshes on focus.
        private void OnFocus()
        {
            if (!_includePrefabAssets) Scan();
        }

        #region Scanning

        private void Scan()
        {
            _entries.Clear();

            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;

                foreach (var root in scene.GetRootGameObjects())
                    AddPools(root, "Scene: " + scene.name, false);
            }

            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.prefabContentsRoot != null)
                AddPools(stage.prefabContentsRoot, "Prefab Mode: " + stage.prefabContentsRoot.name, false);

            if (_includePrefabAssets)
                ScanPrefabAssets();

            var issues = 0;
            foreach (var entry in _entries)
                if (entry.Pool != null && SpawnPoolAudit.HasIssues(entry.Pool))
                    issues++;

            _status = $"{_entries.Count} pool(s) found, {issues} with problems.";
            Repaint();
        }

        private void ScanPrefabAssets()
        {
            var guids = AssetDatabase.FindAssets("t:Prefab");
            try
            {
                for (var i = 0; i < guids.Length; i++)
                {
                    var path = AssetDatabase.GUIDToAssetPath(guids[i]);
                    if (!path.StartsWith("Assets/")) continue;

                    if (i % 50 == 0 && EditorUtility.DisplayCancelableProgressBar(
                            "Pool Checker", "Scanning prefabs... " + path, (float)i / guids.Length))
                        break;

                    var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    if (asset != null)
                        AddPools(asset, "Prefab: " + path, true);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private void AddPools(GameObject root, string location, bool isAsset)
        {
            foreach (var pool in root.GetComponentsInChildren<SpawnPool>(true))
            {
                _entries.Add(new Entry
                {
                    Pool = pool,
                    Location = location,
                    Path = SpawnPoolAudit.GetHierarchyPath(pool.transform),
                    IsAsset = isAsset,
                });
            }
        }

        #endregion

        #region GUI

        private void OnGUI()
        {
            DrawToolbar();

            EditorGUILayout.HelpBox(
                "Pools with problems also get a warning icon and a red row in the Hierarchy. " +
                "Type \"t:SpawnPool\" in the Hierarchy search box to list every pool.",
                MessageType.Info);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            var shown = 0;
            foreach (var entry in _entries)
            {
                if (entry.Pool == null) continue;

                var result = SpawnPoolAudit.Inspect(entry.Pool);
                if (_onlyIssues && !result.HasIssues) continue;

                DrawEntry(entry, result);
                shown++;
            }

            if (shown == 0)
            {
                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField(
                    _entries.Count == 0 ? "No SpawnPool found." : "No problems found.",
                    EditorStyles.centeredGreyMiniLabel);
            }

            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField(_status, EditorStyles.miniLabel);
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("Rescan", EditorStyles.toolbarButton, GUILayout.Width(60)))
                    Scan();

                var includeAssets = GUILayout.Toggle(_includePrefabAssets, "Include prefab assets", EditorStyles.toolbarButton);
                if (includeAssets != _includePrefabAssets)
                {
                    _includePrefabAssets = includeAssets;
                    Scan();
                }

                _onlyIssues = GUILayout.Toggle(_onlyIssues, "Only problems", EditorStyles.toolbarButton);

                GUILayout.FlexibleSpace();

                if (GUILayout.Button("Fix All", EditorStyles.toolbarButton, GUILayout.Width(60)))
                    FixAll();
            }
        }

        private void DrawEntry(Entry entry, SpawnPoolAudit.Result result)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var icon = EditorGUIUtility.FindTexture(result.HasIssues ? "console.warnicon.sml" : "d_Prefab Icon");
                    var name = string.IsNullOrEmpty(entry.Pool.poolName) ? entry.Pool.gameObject.name : entry.Pool.poolName;
                    GUILayout.Label(new GUIContent(" " + name, icon), EditorStyles.boldLabel, GUILayout.Height(18));
                    GUILayout.FlexibleSpace();

                    if (GUILayout.Button("Select", EditorStyles.miniButton, GUILayout.Width(55)))
                        Select(entry);
                }

                EditorGUILayout.LabelField(entry.Location, EditorStyles.miniLabel);
                EditorGUILayout.LabelField(entry.Path, EditorStyles.miniLabel);

                if (!result.HasIssues) return;

                EditorGUILayout.HelpBox(SpawnPoolAudit.Describe(entry.Pool, result), MessageType.Warning);

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();

                    using (new EditorGUI.DisabledScope(result.EmptyIndices.Count == 0))
                    {
                        if (GUILayout.Button($"Remove {result.EmptyIndices.Count} empty", EditorStyles.miniButtonLeft))
                            Apply(entry, SpawnPoolAudit.RemoveEmptyEntries);
                    }

                    using (new EditorGUI.DisabledScope(result.DuplicateIndices.Count == 0))
                    {
                        if (GUILayout.Button($"Remove {result.DuplicateIndices.Count} duplicate", EditorStyles.miniButtonRight))
                            Apply(entry, SpawnPoolAudit.RemoveDuplicateEntries);
                    }
                }
            }
        }

        #endregion

        #region Actions

        private static void Select(Entry entry)
        {
            Selection.activeObject = entry.Pool.gameObject;
            EditorGUIUtility.PingObject(entry.IsAsset ? entry.Pool.transform.root.gameObject : entry.Pool.gameObject);
        }

        private void Apply(Entry entry, System.Func<SpawnPool, int> fix)
        {
            var removed = fix(entry.Pool);
            if (entry.IsAsset) AssetDatabase.SaveAssets();

            _status = $"Removed {removed} entr{(removed == 1 ? "y" : "ies")} from '{entry.Path}'. Save the scene to keep it.";
            EditorApplication.RepaintHierarchyWindow();
            Repaint();
        }

        private void FixAll()
        {
            var pools = 0;
            var removed = 0;
            var touchedAssets = false;

            foreach (var entry in _entries)
            {
                if (entry.Pool == null) continue;

                var count = SpawnPoolAudit.FixAll(entry.Pool);
                if (count == 0) continue;

                pools++;
                removed += count;
                touchedAssets |= entry.IsAsset;
            }

            if (touchedAssets) AssetDatabase.SaveAssets();

            _status = pools == 0
                ? "Nothing to fix."
                : $"Removed {removed} entr{(removed == 1 ? "y" : "ies")} from {pools} pool(s). Save the scene(s) to keep it.";
            EditorApplication.RepaintHierarchyWindow();
            Repaint();
        }

        #endregion
    }
}
