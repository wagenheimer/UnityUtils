using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Textures packed into a Sprite Atlas (V1 .spriteatlas or V2 .spriteatlasv2) must be imported with compression None:
    /// the atlas compresses its own pages, so a compressed source is compressed twice (blurry edges, colour banding)
    /// and Unity warns about it. Packables can be folders (expanded recursively), textures or single sprites.
    /// The fix sets compression None on the default platform and on every overridden platform, in one asset-editing batch.
    /// </summary>
    internal static class SpriteAtlasSourceRules
    {
        public const string DefaultPlatformLabel = "Default";
        private const string DefaultPlatformName = "DefaultTexturePlatform";
        private const string FixTitle = "Uncompress Sprite Atlas sources";

        private static readonly string[] AtlasExtensions = { ".spriteatlas", ".spriteatlasv2" };
        private static readonly string[] CompressedFormatMarkers = { "DXT", "BC", "ETC", "EAC", "ASTC", "PVRTC" };
        private static readonly Regex PackableGuid = new(@"guid:\s*([0-9a-fA-F]{32})", RegexOptions.Compiled);

        /// <summary>A texture packed by at least one atlas, with the platforms on which it is still compressed.</summary>
        public sealed class Finding
        {
            public string Path;
            public List<string> Atlases;
            public List<string> CompressedPlatforms;
        }

        // ---------- Atlases and what they pack ----------

        /// <summary>Every Sprite Atlas asset under Assets/ (V1 and V2).</summary>
        public static List<string> FindAtlasPaths()
        {
            if (!Directory.Exists("Assets")) return new List<string>();
            return Directory.EnumerateFiles("Assets", "*.spriteatlas*", SearchOption.AllDirectories)
                .Where(p => AtlasExtensions.Contains(Path.GetExtension(p).ToLowerInvariant()))
                .Select(p => p.Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// GUIDs listed under "packables:" in a text-serialized atlas (same layout in .spriteatlas and .spriteatlasv2).
        /// A variant atlas has no packables of its own: its master's sources are reported through the master.
        /// </summary>
        public static List<string> ParsePackableGuids(string yaml)
        {
            var guids = new List<string>();
            if (string.IsNullOrEmpty(yaml)) return guids;

            var lines = yaml.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                var trimmed = line.TrimStart();
                if (!trimmed.StartsWith("packables:")) continue;

                // Inline empty list: "packables: []".
                if (trimmed.Contains("[")) continue;

                var indent = line.Length - trimmed.Length;
                for (var j = i + 1; j < lines.Length; j++)
                {
                    var item = lines[j].TrimEnd('\r');
                    var itemTrimmed = item.TrimStart();
                    var itemIndent = item.Length - itemTrimmed.Length;
                    // List items sit at the same indent as the key (Unity style) or deeper; anything else ends the list.
                    if (!itemTrimmed.StartsWith("- ") || itemIndent < indent) break;
                    var match = PackableGuid.Match(itemTrimmed);
                    if (match.Success && match.Groups[1].Value != "00000000000000000000000000000000")
                        guids.Add(match.Groups[1].Value.ToLowerInvariant());
                }
            }
            return guids.Distinct().ToList();
        }

        /// <summary>Asset paths an atlas packs (folders, textures or sprites), before folder expansion.</summary>
        private static IEnumerable<string> PackablePaths(string atlasPath)
        {
            string text;
            try
            {
                text = File.ReadAllText(atlasPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SpriteAtlasCheck] Could not read '{atlasPath}': {ex.Message}");
                yield break;
            }

            if (text.StartsWith("%YAML"))
            {
                foreach (var guid in ParsePackableGuids(text))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(path)) yield return path;
                }
                yield break;
            }

            // Binary serialization: fall back to the V1 API (V2 atlases are always text).
            var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(atlasPath);
            if (atlas == null) yield break;
            foreach (var packable in atlas.GetPackables())
            {
                if (packable == null) continue;
                var path = AssetDatabase.GetAssetPath(packable);
                if (!string.IsNullOrEmpty(path)) yield return path;
            }
        }

        /// <summary>Texture paths behind one packable: a folder's textures (recursively) or the texture that owns a sprite.</summary>
        private static IEnumerable<string> ExpandPackable(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
            {
                foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { path }))
                    yield return AssetDatabase.GUIDToAssetPath(guid);
                yield break;
            }
            yield return path; // a texture, or the texture file a packed sprite lives in
        }

        /// <summary>Every texture packed by an atlas under Assets/, with the names of the atlases that pack it.</summary>
        public static Dictionary<string, List<string>> CollectAtlasTextures()
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var atlasPath in FindAtlasPaths())
            {
                var atlasName = Path.GetFileNameWithoutExtension(atlasPath);
                foreach (var texturePath in PackablePaths(atlasPath).SelectMany(ExpandPackable).Distinct())
                {
                    if (AssetImporter.GetAtPath(texturePath) is not TextureImporter) continue;
                    if (!result.TryGetValue(texturePath, out var atlases)) result[texturePath] = atlases = new List<string>();
                    if (!atlases.Contains(atlasName)) atlases.Add(atlasName);
                }
            }
            return result;
        }

        // ---------- Compression ----------

        /// <summary>True for block-compressed formats (DXT/BC, ETC/EAC, ASTC, PVRTC, crunched); false for RGBA32, Alpha8, half/float…</summary>
        public static bool IsCompressedFormat(TextureImporterFormat format)
        {
            var name = format.ToString();
            return name.EndsWith("Crunched", StringComparison.Ordinal)
                   || CompressedFormatMarkers.Any(m => name.StartsWith(m, StringComparison.Ordinal));
        }

        /// <summary>A platform override is compressed when its explicit format is, or when it is Automatic with a compression other than None.</summary>
        public static bool IsCompressed(TextureImporterPlatformSettings settings) =>
            settings.format == TextureImporterFormat.Automatic
                ? settings.textureCompression != TextureImporterCompression.Uncompressed
                : IsCompressedFormat(settings.format);

        /// <summary>Build targets that have a platform section in the importer (overridden or not), read from the serialized importer.</summary>
        private static List<string> PlatformNames(TextureImporter importer)
        {
            var names = new List<string>();
            var list = new SerializedObject(importer).FindProperty("m_PlatformSettings");
            if (list == null || !list.isArray) return names;
            for (var i = 0; i < list.arraySize; i++)
            {
                var name = list.GetArrayElementAtIndex(i).FindPropertyRelative("m_BuildTarget")?.stringValue;
                if (!string.IsNullOrEmpty(name) && name != DefaultPlatformName && !names.Contains(name)) names.Add(name);
            }
            return names;
        }

        /// <summary>"Default" and/or the overridden platforms on which the texture is still compressed.</summary>
        public static List<string> CompressedPlatforms(TextureImporter importer)
        {
            var platforms = new List<string>();
            if (importer.textureCompression != TextureImporterCompression.Uncompressed) platforms.Add(DefaultPlatformLabel);
            foreach (var name in PlatformNames(importer))
            {
                var settings = importer.GetPlatformTextureSettings(name);
                if (settings.overridden && IsCompressed(settings)) platforms.Add(name);
            }
            return platforms;
        }

        /// <summary>Compression None on the default platform and every compressed override (format back to Automatic). False when nothing changed.</summary>
        public static bool MakeUncompressed(string path)
        {
            if (AssetImporter.GetAtPath(path) is not TextureImporter importer) return false;
            var changed = false;

            if (importer.textureCompression != TextureImporterCompression.Uncompressed || importer.crunchedCompression)
            {
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.crunchedCompression = false;
                changed = true;
            }

            foreach (var name in PlatformNames(importer))
            {
                var settings = importer.GetPlatformTextureSettings(name);
                if (!settings.overridden || !IsCompressed(settings)) continue;
                settings.format = TextureImporterFormat.Automatic;
                settings.textureCompression = TextureImporterCompression.Uncompressed;
                settings.crunchedCompression = false;
                importer.SetPlatformTextureSettings(settings);
                changed = true;
            }

            if (changed) importer.SaveAndReimport();
            return changed;
        }

        // ---------- Report ----------

        public static List<Finding> Scan(Dictionary<string, List<string>> atlasTextures) =>
            atlasTextures
                .Select(kv => (kv, importer: AssetImporter.GetAtPath(kv.Key) as TextureImporter))
                .Where(t => t.importer != null)
                .Select(t => new Finding { Path = t.kv.Key, Atlases = t.kv.Value, CompressedPlatforms = CompressedPlatforms(t.importer) })
                .Where(f => f.CompressedPlatforms.Count > 0)
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>Adds one item: a warning with a batch fix when some atlas sources are compressed, otherwise a pass.</summary>
        public static void AddChecks(DiagnosticReport report, Dictionary<string, List<string>> atlasTextures)
        {
            if (atlasTextures.Count == 0) return;

            var findings = Scan(atlasTextures);
            if (findings.Count == 0)
            {
                report.Items.Add(new DiagnosticItem
                {
                    Id = "tex-atlas-source-ok",
                    Title = "Sprite Atlas sources are uncompressed",
                    Description = $"{atlasTextures.Count} texture(s) packed into Sprite Atlases all use compression None.",
                    Severity = DiagnosticSeverity.Pass,
                    Category = "Textures"
                });
                return;
            }

            var paths = findings.Select(f => f.Path).ToList();
            report.Items.Add(new DiagnosticItem
            {
                Id = "tex-atlas-source-compressed",
                Title = "Compressed textures packed into a Sprite Atlas",
                Description = $"{MobileAssetOptimizer.Summarize(paths, "texture(s)")}\n" +
                              "The atlas compresses its own pages, so a compressed source is compressed twice (blurry edges, banding) " +
                              "and Unity warns about it. The fix sets compression None on the default platform and on every overridden " +
                              "platform; the atlas settings still decide the final format. A texture also used outside the atlas " +
                              "(RawImage, material) will then ship uncompressed there.",
                Details = findings.Select(f => $"{f.Path}  ({string.Join(", ", f.CompressedPlatforms)}) ← {string.Join(", ", f.Atlases)}").ToList(),
                PingTarget = MobileAssetOptimizer.FirstAsset(paths),
                Severity = DiagnosticSeverity.Warning,
                Category = "Textures",
                CanFix = true,
                FixLabel = "Uncompress",
                FixAction = () => MobileAssetOptimizer.ApplyBatch(FixTitle, paths, MakeUncompressed)
            });
        }
    }
}
