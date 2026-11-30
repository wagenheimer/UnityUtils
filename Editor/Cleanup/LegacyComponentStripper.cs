using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Removes built-in components that Unity no longer has (GUI Layer, GUI Texture, GUI Text) from a
    /// text-serialized scene or prefab. Unity warns "Component GUI Layer ... is no longer available. It will
    /// be removed after you edit this GameObject and save the Scene", but marking the scene dirty and saving
    /// it does not remove it: Unity keeps the data of objects it cannot load, so the warning comes back on
    /// every open. Editing the YAML is the only reliable way to drop them.
    /// </summary>
    internal static class LegacyComponentStripper
    {
        // YAML class IDs: 92 GUILayer, 131 GUITexture, 132 GUIText.
        private static readonly HashSet<int> RemovedClassIds = new HashSet<int> { 92, 131, 132 };

        private static readonly Regex DocumentHeader = new Regex(
            @"^--- !u!(?<cls>\d+) &(?<id>-?\d+)",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        /// <summary>
        /// Strips the removed components from the asset file and re-imports it. Returns how many were removed;
        /// 0 when the file is missing, outside Assets/, binary-serialized or has none. The asset must not be
        /// loaded (an open scene would be saved back over the fix).
        /// </summary>
        public static int Strip(string assetPath)
        {
            if (!CleanupAssetUtility.IsEditableProjectAsset(assetPath)) return 0;

            var fullPath = Path.GetFullPath(assetPath);
            if (!File.Exists(fullPath)) return 0;

            try
            {
                var text = File.ReadAllText(fullPath);
                if (!text.StartsWith("%YAML", StringComparison.Ordinal)) return 0;

                var stripped = StripText(text, out var removed);
                if (removed == 0) return 0;

                File.WriteAllText(fullPath, stripped, new UTF8Encoding(false));
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
                return removed;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Cleanup] Could not remove legacy components from '{assetPath}': {ex.Message}");
                return 0;
            }
        }

        /// <summary>
        /// Drops every document of a removed class, its entry in the owning GameObject's component list,
        /// and turns any other local reference to it into a null reference.
        /// </summary>
        internal static string StripText(string text, out int removed)
        {
            var headers = DocumentHeader.Matches(text);
            var removedIds = new List<string>();
            var output = new StringBuilder(text.Length);
            var copiedUpTo = 0;

            for (var i = 0; i < headers.Count; i++)
            {
                if (!int.TryParse(headers[i].Groups["cls"].Value, out var classId) || !RemovedClassIds.Contains(classId))
                    continue;

                var start = headers[i].Index;
                var end = i + 1 < headers.Count ? headers[i + 1].Index : text.Length;
                output.Append(text, copiedUpTo, start - copiedUpTo);
                copiedUpTo = end;
                removedIds.Add(headers[i].Groups["id"].Value);
            }

            removed = removedIds.Count;
            if (removed == 0) return text;

            output.Append(text, copiedUpTo, text.Length - copiedUpTo);
            var result = output.ToString();

            foreach (var id in removedIds)
            {
                // "- component: {fileID: N}" (current format) or "- 92: {fileID: N}" (pre-5.5 format).
                result = Regex.Replace(result,
                    @"^[ \t]*- (?:component|\d+): \{fileID: " + id + @"\}[ \t]*\r?\n",
                    string.Empty, RegexOptions.Multiline | RegexOptions.CultureInvariant);
                result = result.Replace("{fileID: " + id + "}", "{fileID: 0}");
            }

            return result;
        }
    }
}
