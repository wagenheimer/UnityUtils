using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
#if UNITY_6000_5_OR_NEWER
using UnityEngine.Rendering;
#endif

namespace Wagenheimer.UnityUtils.Editor
{
    internal static class ShaderWarmupMenu
    {
        private const string AssetPath = "Assets/Resources/" + ShaderWarmupSettings.ResourceName + ".asset";

        [MenuItem("Tools/Wagenheimer/Unity Utils/Shaders/Create or Refresh Warmup Settings")]
        private static void CreateOrRefresh()
        {
            var settings = Resources.Load<ShaderWarmupSettings>(ShaderWarmupSettings.ResourceName);
            if (settings == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AssetPath));
                settings = ScriptableObject.CreateInstance<ShaderWarmupSettings>();
                AssetDatabase.CreateAsset(settings, AssetPath);
            }

            settings.variantCollections = FindAll<ShaderVariantCollection>("t:ShaderVariantCollection");
            var count = settings.variantCollections.Length;
#if UNITY_6000_5_OR_NEWER
            settings.stateCollections = FindAll<GraphicsStateCollection>("t:GraphicsStateCollection");
            count += settings.stateCollections.Length;
#endif
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            Selection.activeObject = settings;
            Debug.Log($"[ShaderWarmup] {count} collection(s) listed in {AssetDatabase.GetAssetPath(settings)}.", settings);
        }

        private static T[] FindAll<T>(string filter) where T : Object =>
            AssetDatabase.FindAssets(filter, new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(AssetDatabase.LoadAssetAtPath<T>)
                .Where(asset => asset != null)
                .ToArray();
    }
}
