using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Wagenheimer.UnityUtils.Pooling;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Finds and fixes SpawnPool configuration problems (entries without a prefab, duplicated prefabs).
    /// Shared by the Hierarchy decorator, the Pool Checker window and the SpawnPool inspector.
    /// </summary>
    internal static class SpawnPoolAudit
    {
        private const string ListField = nameof(SpawnPool._perPrefabPoolOptions);

        internal readonly struct Result
        {
            public readonly List<int> EmptyIndices;
            public readonly List<int> DuplicateIndices;

            public Result(List<int> empty, List<int> duplicates)
            {
                EmptyIndices = empty;
                DuplicateIndices = duplicates;
            }

            public int IssueCount => EmptyIndices.Count + DuplicateIndices.Count;
            public bool HasIssues => IssueCount > 0;
        }

        /// <summary>Checks one pool. Indices are 0-based positions in the Per-Prefab Pools list.</summary>
        internal static Result Inspect(SpawnPool pool)
        {
            var empty = new List<int>();
            var duplicates = new List<int>();
            if (pool == null || pool._perPrefabPoolOptions == null)
                return new Result(empty, duplicates);

            var seen = new HashSet<Transform>();
            var options = pool._perPrefabPoolOptions;
            for (var i = 0; i < options.Count; i++)
            {
                var prefab = options[i]?.prefab;
                if (prefab == null)
                    empty.Add(i);
                else if (!seen.Add(prefab))
                    duplicates.Add(i);
            }

            return new Result(empty, duplicates);
        }

        /// <summary>Quick check used on every Hierarchy repaint.</summary>
        internal static bool HasIssues(SpawnPool pool) => Inspect(pool).HasIssues;

        internal static string Describe(SpawnPool pool, Result result)
        {
            var sb = new StringBuilder();
            if (result.EmptyIndices.Count > 0)
                sb.Append("Entries without prefab: ").Append(FormatEntries(result.EmptyIndices));

            if (result.DuplicateIndices.Count > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("Duplicated prefab entries: ").Append(FormatEntries(result.DuplicateIndices, pool));
            }

            return sb.ToString();
        }

        /// <summary>"#26 (index 25), #30 (index 29)" — the inspector shows entries 1-based.</summary>
        internal static string FormatEntries(List<int> indices, SpawnPool pool = null)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < indices.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var index = indices[i];
                sb.Append('#').Append(index + 1).Append(" (index ").Append(index).Append(')');

                var prefab = pool != null ? pool._perPrefabPoolOptions[index]?.prefab : null;
                if (prefab != null) sb.Append(" '").Append(prefab.name).Append('\'');
            }

            return sb.ToString();
        }

        /// <summary>Removes entries with no prefab. Undoable; marks the scene/prefab dirty.</summary>
        internal static int RemoveEmptyEntries(SpawnPool pool) =>
            RemoveIndices(pool, Inspect(pool).EmptyIndices, "Remove Empty Prefab Pools");

        /// <summary>Removes the second and later copies of a prefab (the first one is kept).</summary>
        internal static int RemoveDuplicateEntries(SpawnPool pool) =>
            RemoveIndices(pool, Inspect(pool).DuplicateIndices, "Remove Duplicate Prefab Pools");

        internal static int FixAll(SpawnPool pool)
        {
            var result = Inspect(pool);
            var all = new List<int>(result.EmptyIndices);
            all.AddRange(result.DuplicateIndices);
            return RemoveIndices(pool, all, "Fix Spawn Pool");
        }

        private static int RemoveIndices(SpawnPool pool, List<int> indices, string undoName)
        {
            if (pool == null || indices.Count == 0) return 0;

            indices.Sort();
            var so = new SerializedObject(pool);
            var list = so.FindProperty(ListField);
            if (list == null) return 0;

            Undo.RecordObject(pool, undoName);
            for (var i = indices.Count - 1; i >= 0; i--)
            {
                var index = indices[i];
                if (index >= 0 && index < list.arraySize)
                    list.DeleteArrayElementAtIndex(index);
            }

            so.ApplyModifiedProperties();
            MarkDirty(pool);
            return indices.Count;
        }

        private static void MarkDirty(SpawnPool pool)
        {
            EditorUtility.SetDirty(pool);

            if (PrefabUtility.IsPartOfPrefabInstance(pool))
                PrefabUtility.RecordPrefabInstancePropertyModifications(pool);

            var scene = pool.gameObject.scene;
            if (scene.IsValid() && !Application.isPlaying)
                EditorSceneManager.MarkSceneDirty(scene);
        }

        internal static string GetHierarchyPath(Transform t)
        {
            if (t == null) return string.Empty;

            var sb = new StringBuilder(t.name);
            for (var parent = t.parent; parent != null; parent = parent.parent)
                sb.Insert(0, parent.name + "/");

            return sb.ToString();
        }
    }
}
