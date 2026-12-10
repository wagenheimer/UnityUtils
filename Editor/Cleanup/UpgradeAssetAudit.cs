using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// What a Unity version upgrade leaves behind in <c>Assets/</c>: files saved in a format below the minimum the
    /// running Editor supports, and models still set to the removed external material location. Old files are found
    /// both in the Editor log and on disk, because Unity only warns when a file is imported: after a restart the log
    /// says nothing about files that are still old.
    /// </summary>
    public static class UpgradeAssetAudit
    {
        public sealed class OldAsset
        {
            public string Path;
            public string Type;     // "Material", "Mesh"..., or empty for the pre-2019.1 file format
            public int Version;
            public int Minimum;
        }

        public struct MigrationResult
        {
            public int Migrated;
            public List<string> LeftUnchanged; // switching would change what they show: settings restored
        }

        // Lowest object version each type may have, as Unity 6.7 reports it.
        private static readonly Dictionary<string, int> Minimums = new Dictionary<string, int>
        {
#if UNITY_6000_7_OR_NEWER
            { "Material", 6 }, { "Mesh", 10 }, { "RenderTexture", 3 }, { "AnimatorController", 5 }
#endif
        };

        private static readonly string[] ScannedExtensions = { ".mat", ".asset", ".controller", ".rendertexture" };

        private static readonly Regex OutdatedRegex = new Regex(
            "Serialized file \"(?<path>Assets/[^\"]+)\" contains an? (?<type>\\w+) object at version (?<v>\\d+), below the supported minimum \\((?<min>\\d+)\\)",
            RegexOptions.Compiled);

        private static readonly Regex OldFileFormatRegex = new Regex(
            "Serialized files \\[version \\d+\\] before 2019\\.1 are deprecated\\. Open and re-save the file: \"(?<path>Assets/[^\"]+)\"",
            RegexOptions.Compiled);

        private const string ResavedKey = "Wagenheimer.UpgradeAssetAudit.Resaved";

        /// <summary>Files reported by the log, without checking whether they are still old.</summary>
        public static List<OldAsset> ParseLog(string log)
        {
            var found = new Dictionary<string, OldAsset>(StringComparer.OrdinalIgnoreCase);

            foreach (Match m in OutdatedRegex.Matches(log))
            {
                found[m.Groups["path"].Value] = new OldAsset
                {
                    Path = m.Groups["path"].Value,
                    Type = m.Groups["type"].Value,
                    Version = int.Parse(m.Groups["v"].Value),
                    Minimum = int.Parse(m.Groups["min"].Value)
                };
            }

            foreach (Match m in OldFileFormatRegex.Matches(log))
            {
                var path = m.Groups["path"].Value;
                if (!found.ContainsKey(path)) found[path] = new OldAsset { Path = path, Type = string.Empty };
            }

            return found.Values.ToList();
        }

        /// <summary>
        /// The <c>serializedVersion</c> of the first <paramref name="type"/> object in a text asset (1 when the object
        /// has none, which is how Unity writes version 1), or -1 when the file does not hold that type or is binary.
        /// </summary>
        public static int ReadObjectVersion(IEnumerable<string> lines, string type)
        {
            var header = type + ":";
            var inside = false;
            foreach (var line in lines)
            {
                if (!inside)
                {
                    inside = line == header;
                    continue;
                }

                if (line.StartsWith("--- ", StringComparison.Ordinal)) break;
                if (line.StartsWith("  serializedVersion: ", StringComparison.Ordinal))
                    return int.TryParse(line.Substring("  serializedVersion: ".Length).Trim(), out var v) ? v : -1;
            }

            return inside ? 1 : -1;
        }

        public static List<OldAsset> ScanOldAssets(out int skippedSamples)
        {
            var found = new Dictionary<string, OldAsset>(StringComparer.OrdinalIgnoreCase);
            var resaved = new HashSet<string>(SessionState.GetString(ResavedKey, string.Empty).Split('\n'),
                StringComparer.OrdinalIgnoreCase);

            foreach (var asset in ParseLog(ProjectUpgradeAudit.ReadEditorLog(out _)))
            {
                if (!File.Exists(asset.Path)) continue;

                // The log may predate a re-save: trust the version on disk when the file can be read.
                var current = asset.Type.Length > 0 ? ReadVersion(asset.Path, asset.Type) : -1;
                if (current >= asset.Minimum && current >= 0) continue;
                if (current < 0 && resaved.Contains(asset.Path)) continue;

                found[asset.Path] = asset;
            }

            foreach (var file in Directory.EnumerateFiles("Assets", "*.*", SearchOption.AllDirectories))
            {
                var path = file.Replace('\\', '/');
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (Minimums.Count == 0 || Array.IndexOf(ScannedExtensions, extension) < 0 || found.ContainsKey(path) ||
                    IsHidden(path)) continue;

                foreach (var pair in Minimums)
                {
                    var version = ReadVersion(path, pair.Key);
                    if (version < 0 || version >= pair.Value) continue;

                    found[path] = new OldAsset { Path = path, Type = pair.Key, Version = version, Minimum = pair.Value };
                    break;
                }
            }

            var includeSamples = CleanupAssetUtility.IncludeSamples;
            var all = found.Values.OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var kept = all.Where(a => includeSamples || !CleanupAssetUtility.IsSampleOrDemoPath(a.Path)).ToList();
            skippedSamples = all.Count - kept.Count;
            return kept;
        }

        /// <summary>Re-saves the files in small batches. Reports how many were sent to Unity.</summary>
        public static IEnumerator ReserializeRoutine(CleanupProgress progress, IList<string> paths, Action<int> done)
        {
            const int batchSize = 10;
            var resaved = new List<string>();
            progress.NextStage("Re-saving assets in the old format", paths.Count);

            for (var i = 0; i < paths.Count && !progress.CancelRequested; i += batchSize)
            {
                var batch = paths.Skip(i).Take(batchSize).ToArray();
                progress.AdvanceBy(batch.Length, batch[0]);
                // Unity reports importer settings by their .meta path, but only takes the asset path to re-save them.
                AssetDatabase.ForceReserializeAssets(batch.Select(p =>
                    p.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) ? p.Substring(0, p.Length - 5) : p));
                resaved.AddRange(batch);
                yield return null;
            }

            AssetDatabase.SaveAssets();
            SessionState.SetString(ResavedKey,
                SessionState.GetString(ResavedKey, string.Empty) + "\n" + string.Join("\n", resaved));
            done(resaved.Count);
        }

        /// <summary>Models whose material location is still External (value 0 of the obsolete enum).</summary>
        public static List<string> ScanExternalMaterialModels(out int skippedSamples)
        {
            var includeSamples = CleanupAssetUtility.IncludeSamples;
            var all = AssetDatabase.FindAssets("t:Model", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Distinct()
                .Where(path => AssetImporter.GetAtPath(path) is ModelImporter importer && (int)importer.materialLocation == 0)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var kept = all.Where(path => includeSamples || !CleanupAssetUtility.IsSampleOrDemoPath(path)).ToList();
            skippedSamples = all.Count - kept.Count;
            return kept;
        }

        /// <summary>
        /// Switches each model to In Prefab and keeps every renderer slot showing the project material it showed
        /// before. Unity's own search by name is not used: with materials named after textures it merges different
        /// materials into one. A model that cannot keep its look gets its import settings back and is reported.
        /// </summary>
        public static IEnumerator MigrateMaterialsRoutine(CleanupProgress progress, IList<string> paths,
            Action<MigrationResult> done)
        {
            var result = new MigrationResult { LeftUnchanged = new List<string>() };
            progress.NextStage("Moving models to the In Prefab material location", paths.Count);

            foreach (var path in paths)
            {
                if (progress.CancelRequested) break;
                progress.Advance(path);

                if (!(AssetImporter.GetAtPath(path) is ModelImporter importer)) continue;

                var metaPath = path + ".meta";
                byte[] meta = null;
                var preserved = false;
                try
                {
                    meta = File.ReadAllBytes(metaPath);
                    var before = ReadSlots(path);
                    importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
                    importer.SaveAndReimport(); // the slots now hold what In Prefab gives on its own

                    RemapSlots(importer, path, before);

                    var after = ReadSlots(path);
                    preserved = before.Count == after.Count &&
                                before.All(slot => after.TryGetValue(slot.Key, out var now) && now == slot.Value);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Cleanup] Could not migrate the materials of '{path}': {ex.Message}");
                }

                if (preserved) result.Migrated++;
                else
                {
                    if (meta != null)
                    {
                        File.WriteAllBytes(metaPath, meta);
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    }

                    result.LeftUnchanged.Add(path);
                }

                yield return null;
            }

            done(result);
        }

        // Points each source material of the model back at the material its slot showed before. A slot holds either
        // the material embedded in the model or one an older remap (ignored while External) already chose.
        private static void RemapSlots(ModelImporter importer, string path, Dictionary<string, Material> before)
        {
            var map = importer.GetExternalObjectMap();
            var remapped = new HashSet<string>();

            foreach (var slot in ReadSlots(path))
            {
                var current = slot.Value;
                if (current == null || !before.TryGetValue(slot.Key, out var old) || old == null || old == current)
                    continue;

                var source = AssetDatabase.GetAssetPath(current) == path
                    ? current.name
                    : map.Where(p => p.Value == current).Select(p => p.Key.name).FirstOrDefault();
                if (source == null || !remapped.Add(source)) continue;

                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), source), old);
            }

            if (remapped.Count > 0) importer.SaveAndReimport();
        }

        // Material of every renderer slot of a model, keyed by hierarchy position and slot number.
        private static Dictionary<string, Material> ReadSlots(string path)
        {
            var slots = new Dictionary<string, Material>();
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (root == null) return slots;

            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (var r = 0; r < renderers.Length; r++)
            {
                var materials = renderers[r].sharedMaterials;
                for (var i = 0; i < materials.Length; i++)
                    slots[r + ":" + renderers[r].name + ":" + i] = materials[i];
            }

            return slots;
        }

        private static int ReadVersion(string path, string type)
        {
            try
            {
                var lines = File.ReadLines(path);
                // A controller keeps its AnimatorController object anywhere in the file; the others lead with it.
                if (!path.EndsWith(".controller", StringComparison.OrdinalIgnoreCase)) lines = lines.Take(60);
                return ReadObjectVersion(lines, type);
            }
            catch (IOException)
            {
                return -1;
            }
        }

        private static bool IsHidden(string path) =>
            path.Split('/').Any(part => part.StartsWith(".", StringComparison.Ordinal) || part.EndsWith("~", StringComparison.Ordinal));
    }
}
