using UnityEditor;
using UnityEngine;
using Wagenheimer.UnityUtils.Pooling;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Draws a pool icon on the right of every Hierarchy row that holds a <see cref="SpawnPool"/>.
    /// Pools with problems (entries without prefab, duplicated prefabs) get a warning icon and a
    /// red row tint; clicking the icon selects the pool and opens the Pool Checker.
    /// Tip: type "t:SpawnPool" in the Hierarchy search box to list every pool.
    /// </summary>
    [InitializeOnLoad]
    internal static class SpawnPoolHierarchyDecorator
    {
        private const string PrefKey = "Wagenheimer.UnityUtils.Pooling.HierarchyIcons";
        private const string MenuPath = "Tools/Wagenheimer/Unity Utils/Pooling/Show Pool Icons In Hierarchy";
        private const float IconSize = 16f;

        private static readonly Color IssueTint = new Color(0.95f, 0.30f, 0.30f, 0.16f);
        private static readonly Color PoolTint = new Color(0.30f, 0.65f, 0.95f, 0.07f);

        private static GUIContent _poolIcon;
        private static GUIContent _warnIcon;

        internal static bool Enabled
        {
            get => EditorPrefs.GetBool(PrefKey, true);
            set
            {
                EditorPrefs.SetBool(PrefKey, value);
                EditorApplication.RepaintHierarchyWindow();
            }
        }

        static SpawnPoolHierarchyDecorator()
        {
#if UNITY_6000_5_OR_NEWER
            EditorApplication.hierarchyWindowItemByEntityIdOnGUI += (id, rect) =>
                OnHierarchyItem(EditorUtility.EntityIdToObject(id) as GameObject, rect);
#else
#pragma warning disable CS0618 // Obsolete (warning only) before Unity 6000.5; the EntityId API does not exist there.
            EditorApplication.hierarchyWindowItemOnGUI += (id, rect) =>
                OnHierarchyItem(EditorUtility.InstanceIDToObject(id) as GameObject, rect);
#pragma warning restore CS0618
#endif
        }

        [MenuItem(MenuPath, priority = 178)]
        private static void Toggle() => Enabled = !Enabled;

        [MenuItem(MenuPath, true)]
        private static bool ToggleValidate()
        {
            Menu.SetChecked(MenuPath, Enabled);
            return true;
        }

        private static void OnHierarchyItem(GameObject go, Rect rowRect)
        {
            if (!Enabled || go == null) return;

            var pool = go.GetComponent<SpawnPool>();
            if (pool == null) return;

            EnsureIcons();

            var result = SpawnPoolAudit.Inspect(pool);
            var hasIssues = result.HasIssues;

            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(rowRect, hasIssues ? IssueTint : PoolTint);

            var iconRect = new Rect(rowRect.xMax - IconSize - 2f, rowRect.y + (rowRect.height - IconSize) * 0.5f, IconSize, IconSize);
            var content = new GUIContent(hasIssues ? _warnIcon.image : _poolIcon.image, BuildTooltip(pool, result));

            if (GUI.Button(iconRect, content, GUIStyle.none))
            {
                Selection.activeGameObject = go;
                EditorGUIUtility.PingObject(go);
                if (hasIssues)
                    SpawnPoolCheckerWindow.Open();
            }
        }

        private static string BuildTooltip(SpawnPool pool, SpawnPoolAudit.Result result)
        {
            var name = string.IsNullOrEmpty(pool.poolName) ? pool.gameObject.name : pool.poolName;
            var count = pool._perPrefabPoolOptions?.Count ?? 0;
            var header = $"SpawnPool '{name}' ({count} prefab pools)";

            return result.HasIssues
                ? header + "\n" + SpawnPoolAudit.Describe(pool, result) + "\nClick to open the Pool Checker."
                : header;
        }

        private static void EnsureIcons()
        {
            if (_poolIcon != null) return;

            _poolIcon = FirstIcon("d_Prefab Icon", "Prefab Icon");
            _warnIcon = FirstIcon("console.warnicon.sml", "d_console.warnicon.sml");
        }

        private static GUIContent FirstIcon(params string[] names)
        {
            foreach (var iconName in names)
            {
                var texture = EditorGUIUtility.FindTexture(iconName);
                if (texture != null) return new GUIContent(texture);
            }

            return new GUIContent();
        }
    }
}
