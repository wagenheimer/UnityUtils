using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Mobile asset optimizer: audits the textures and audio clips that actually ship in the player build
    /// (Build Settings scenes + Resources folders, via the AssetDatabase dependency graph) against mobile best
    /// practices for Android and iOS, and fixes them through the importer API (SaveAndReimport) — never by
    /// editing .meta files.
    ///
    /// Rules distilled from real projects: crunch is decompressed on the CPU at load time (slow scene loads);
    /// textures without a mobile override fall back to the project default (often legacy ETC); textures
    /// above 2048 px rarely pay off on a phone screen; Read/Write doubles texture memory; long audio should stream;
    /// ETC1 is useless on min SDK 24+; Google Play needs 64-bit, so IL2CPP.
    /// </summary>
    public static class MobileAssetOptimizer
    {
        public const string AndroidPlatform = "Android";
        public const string IOSPlatform = "iPhone";

        public static readonly string[] MobilePlatforms = { AndroidPlatform, IOSPlatform };

        /// <summary>Clips at least this long stream from disk instead of living in memory.</summary>
        public const float StreamingThresholdSeconds = 20f;

        /// <summary>Decompress On Load above this PCM size wastes memory (unity-performance / optimize-audio guidance).</summary>
        public const long DecompressOnLoadMaxBytes = 1024 * 1024;

        /// <summary>Short sound effects do not need more than this on mobile.</summary>
        public const int MobileSfxSampleRate = 22050;

        public sealed class Options
        {
            /// <summary>2048: full-screen art on today's phones/tablets needs it; 4096 is PC territory (16 MB+ even compressed).</summary>
            public int MaxTextureSize = 2048;
            public bool Android = true;
            public bool IOS = true;

            public IEnumerable<string> Platforms()
            {
                if (Android) yield return AndroidPlatform;
                if (IOS) yield return IOSPlatform;
            }
        }

        // ---------- What ships ----------

        /// <summary>Every asset path the player build pulls in: enabled Build Settings scenes, Resources content and their dependencies.</summary>
        public static string[] CollectBuildAssetPaths()
        {
            var roots = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToList();
            foreach (var guid in AssetDatabase.FindAssets(string.Empty, new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.Contains("/Resources/") && !path.Contains("/Editor/") && !AssetDatabase.IsValidFolder(path))
                    roots.Add(path);
            }
            return AssetDatabase.GetDependencies(roots.ToArray(), true);
        }

        public static DiagnosticReport Scan(Options options)
        {
            var report = new DiagnosticReport();
            var paths = CollectBuildAssetPaths();
            var textures = paths.Select(p => (path: p, importer: AssetImporter.GetAtPath(p) as TextureImporter))
                .Where(t => t.importer != null && !IsHdr(t.path))
                .ToList();
            var audio = paths.Select(p => (path: p, importer: AssetImporter.GetAtPath(p) as AudioImporter))
                .Where(a => a.importer != null)
                .ToList();

            // Atlas sources must stay uncompressed (the atlas compresses its pages): keep them out of the ASTC rules.
            var atlasTextures = SpriteAtlasSourceRules.CollectAtlasTextures();
            SpriteAtlasSourceRules.AddChecks(report, atlasTextures);
            var compressible = textures.Where(t => !atlasTextures.ContainsKey(t.path)).ToList();

            foreach (var platform in options.Platforms())
            {
                MobileTextureRules.AddChecks(report, textures, compressible, platform, options);
                MobileAudioRules.AddChecks(report, audio, platform);
            }

            MobileProjectRules.AddChecks(report, options);

            if (!report.HasIssues)
            {
                report.Items.Add(new DiagnosticItem
                {
                    Id = "all-good",
                    Title = "Build assets follow the mobile best practices",
                    Description = $"{textures.Count} textures and {audio.Count} audio clips in the build were checked.",
                    Severity = DiagnosticSeverity.Pass,
                    Category = "Summary"
                });
            }
            return report;
        }

        // ---------- Shared helpers ----------

        internal static bool IsHdr(string path)
        {
            var lower = path.ToLowerInvariant();
            return lower.EndsWith(".exr") || lower.EndsWith(".hdr"); // probes / lightmaps: owned by Unity
        }

        internal static string PlatformLabel(string platform) => platform == IOSPlatform ? "iOS" : platform;

        /// <summary>"N assets — a.png, b.png, c.png …" for item descriptions.</summary>
        internal static string Summarize(IReadOnlyCollection<string> paths, string what)
        {
            var sample = string.Join(", ", paths.Take(4).Select(System.IO.Path.GetFileName));
            return $"{paths.Count} {what}: {sample}{(paths.Count > 4 ? " …" : string.Empty)}";
        }

        private const int MaxMeasuredAssets = 300;

        /// <summary>
        /// Detail lines for an item: every path, the heaviest first, with its size and editor memory, plus a
        /// total. Measures at most <see cref="MaxMeasuredAssets"/> assets (the rest are listed unmeasured).
        /// </summary>
        internal static List<string> DetailLines(IReadOnlyList<string> paths)
        {
            var measured = paths.Take(MaxMeasuredAssets).Select(p => (path: p, bytes: MemoryOf(p, out var info), info)).ToList();
            var total = measured.Sum(m => m.bytes);
            var lines = measured.OrderByDescending(m => m.bytes)
                .Select(m => $"{m.path}  ({m.info}{(m.bytes > 0 ? ", " + EditorUtility.FormatBytes(m.bytes) : string.Empty)})")
                .ToList();
            lines.AddRange(paths.Skip(MaxMeasuredAssets));
            if (total > 0)
                lines.Insert(0, $"Total ≈ {EditorUtility.FormatBytes(total)} in editor memory{(paths.Count > MaxMeasuredAssets ? $" (first {MaxMeasuredAssets})" : string.Empty)} — heaviest first, click a path to select it");
            return lines;
        }

        private static long MemoryOf(string path, out string info)
        {
            info = string.Empty;
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            switch (asset)
            {
                case Texture tex:
                    info = $"{tex.width}×{tex.height}";
                    break;
                case AudioClip clip:
                    info = $"{clip.length:0.0}s, {clip.channels}ch, {clip.frequency / 1000f:0.#} kHz";
                    break;
            }
            return asset == null ? 0 : UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(asset);
        }

        internal static UnityEngine.Object FirstAsset(IReadOnlyList<string> paths) =>
            paths.Count == 0 ? null : AssetDatabase.LoadMainAssetAtPath(paths[0]);

        /// <summary>Runs <paramref name="apply"/> for each path inside one asset-editing batch with a cancelable progress bar.</summary>
        internal static int ApplyBatch(string title, IReadOnlyList<string> paths, Func<string, bool> apply)
        {
            var changed = 0;
            AssetDatabase.StartAssetEditing();
            try
            {
                for (var i = 0; i < paths.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar(title, paths[i], (float)i / paths.Count)) break;
                    try
                    {
                        if (apply(paths[i])) changed++;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogError($"[MobileOptimizer] {title} failed for '{paths[i]}': {ex.Message}");
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                EditorUtility.ClearProgressBar();
            }
            Debug.Log($"[MobileOptimizer] {title}: {changed} asset(s) updated.");
            return changed;
        }
    }
}
