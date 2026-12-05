using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Texture checks for one mobile platform. The main fix is a platform override with ASTC, crunch off and the
    /// size capped at the chosen maximum (2048 by default: full-screen art on modern phones needs it; 4096 is PC
    /// territory). Block size follows the content: 4x4 for small UI sprites (sharp edges), 6x6 for big sprites and
    /// colour/mask maps, 5x5 for normal maps. Sizes are only lowered by the safe fixes; textures that an earlier,
    /// stricter pass shrank below the current cap get their own (manual) "restore" item.
    /// </summary>
    internal static class MobileTextureRules
    {
        /// <summary>Sprites up to this size keep ASTC 4x4 (UI icons, text-like edges); larger ones use 6x6.</summary>
        private const int SmallSpriteMaxSize = 1024;

        private static readonly TextureImporterFormat[] UncompressedFormats =
        {
            TextureImporterFormat.RGBA32, TextureImporterFormat.ARGB32, TextureImporterFormat.RGB24,
            TextureImporterFormat.RGBA16, TextureImporterFormat.RGB16, TextureImporterFormat.ARGB16,
            TextureImporterFormat.RGBAHalf, TextureImporterFormat.RGBAFloat
        };

        /// <param name="textures">Every texture in the build (mipmap and Read/Write checks).</param>
        /// <param name="compressible">The textures the ASTC rules may change: the build textures minus Sprite Atlas sources,
        /// which must stay uncompressed (see <see cref="SpriteAtlasSourceRules"/>).</param>
        public static void AddChecks(DiagnosticReport report, List<(string path, TextureImporter importer)> textures,
            List<(string path, TextureImporter importer)> compressible, string platform, MobileAssetOptimizer.Options options)
        {
            var label = MobileAssetOptimizer.PlatformLabel(platform);
            var maxSize = options.MaxTextureSize;
            var targets = compressible.Where(t => IsTarget(t.importer)).ToList();

            AddTextureItem(report, $"tex-crunch-{platform}", $"{label}: crunched textures",
                "Crunch is decompressed on the CPU when a scene loads — the biggest cause of slow loading on mobile. " +
                "ASTC without crunch costs a little disk size and loads much faster.",
                DiagnosticSeverity.Error,
                targets.Where(t => EffectiveSettings(t.importer, platform).crunchedCompression).Select(t => t.path).ToList(),
                platform, maxSize);

            AddTextureItem(report, $"tex-override-{platform}", $"{label}: textures without a {label} override",
                "They use the project default format (often legacy ETC on Android) instead of ASTC.",
                DiagnosticSeverity.Warning,
                targets.Where(t => !t.importer.GetPlatformTextureSettings(platform).overridden).Select(t => t.path).ToList(),
                platform, maxSize);

            AddTextureItem(report, $"tex-uncompressed-{platform}", $"{label}: uncompressed texture overrides",
                "RGBA32/RGB24 take 4-8x the memory of ASTC. Keep them uncompressed only for pixel art or textures read pixel by pixel.",
                DiagnosticSeverity.Warning,
                targets.Where(t =>
                {
                    var s = t.importer.GetPlatformTextureSettings(platform);
                    return s.overridden && UncompressedFormats.Contains(s.format) && t.importer.filterMode != UnityEngine.FilterMode.Point;
                }).Select(t => t.path).ToList(),
                platform, maxSize);

            AddTextureItem(report, $"tex-size-{platform}", $"{label}: textures above {maxSize}px",
                $"Above {maxSize}px a texture costs 4x the memory of the next size down for detail a phone screen barely shows.",
                DiagnosticSeverity.Warning,
                targets.Where(t => EffectiveSettings(t.importer, platform).maxTextureSize > maxSize
                                   && SourceSize(t.importer) > maxSize).Select(t => t.path).ToList(),
                platform, maxSize);

            AddRestoreSizeItem(report, targets, platform, maxSize);

            if (platform == MobileAssetOptimizer.AndroidPlatform)
            {
                AddSpriteMipmapItem(report, textures);
                AddReadWriteItem(report, textures);
            }
        }

        private static bool IsTarget(TextureImporter importer) =>
            importer.textureType is TextureImporterType.Default or TextureImporterType.NormalMap or TextureImporterType.Sprite;

        private static TextureImporterPlatformSettings EffectiveSettings(TextureImporter importer, string platform)
        {
            var settings = importer.GetPlatformTextureSettings(platform);
            return settings.overridden ? settings : importer.GetDefaultPlatformTextureSettings();
        }

        private static int SourceSize(TextureImporter importer)
        {
            importer.GetSourceTextureWidthAndHeight(out var width, out var height);
            return System.Math.Max(width, height);
        }

        public static TextureImporterFormat RecommendedFormat(TextureImporter importer, int size) => importer.textureType switch
        {
            TextureImporterType.Sprite => size <= SmallSpriteMaxSize ? TextureImporterFormat.ASTC_4x4 : TextureImporterFormat.ASTC_6x6,
            TextureImporterType.NormalMap => TextureImporterFormat.ASTC_5x5,
            _ => TextureImporterFormat.ASTC_6x6
        };

        /// <summary>Platform override with ASTC, no crunch and the size capped (never raised). Returns false when nothing changed.</summary>
        public static bool ApplyMobileSettings(string path, string platform, int maxSize)
        {
            if (AssetImporter.GetAtPath(path) is not TextureImporter importer) return false;

            var current = EffectiveSettings(importer, platform);
            var settings = importer.GetPlatformTextureSettings(platform);
            var target = System.Math.Min(maxSize, current.maxTextureSize);
            var format = RecommendedFormat(importer, System.Math.Min(target, SourceSize(importer)));
            if (settings.overridden && !settings.crunchedCompression && settings.format == format && settings.maxTextureSize == target)
                return false;

            settings.overridden = true;
            settings.format = format;
            settings.crunchedCompression = false;
            settings.maxTextureSize = target;
            settings.compressionQuality = 50;
            importer.SetPlatformTextureSettings(settings);
            importer.SaveAndReimport();
            return true;
        }

        /// <summary>Raises the platform override back to min(source, default, cap). Returns false when nothing changed.</summary>
        public static bool RestoreSize(string path, string platform, int maxSize)
        {
            if (AssetImporter.GetAtPath(path) is not TextureImporter importer) return false;
            var settings = importer.GetPlatformTextureSettings(platform);
            if (!settings.overridden) return false;

            var target = RestoreTarget(importer, maxSize);
            if (settings.maxTextureSize >= target) return false;

            settings.maxTextureSize = target;
            settings.format = settings.format.ToString().StartsWith("ASTC") ? RecommendedFormat(importer, target) : settings.format;
            importer.SetPlatformTextureSettings(settings);
            importer.SaveAndReimport();
            return true;
        }

        /// <summary>Largest import size that still makes sense: the source rounded up to a valid size, the default setting and the cap.</summary>
        private static int RestoreTarget(TextureImporter importer, int maxSize)
        {
            var source = SourceSize(importer);
            var pow = 32;
            while (pow < source && pow < 16384) pow *= 2;
            return System.Math.Min(System.Math.Min(pow, maxSize), importer.GetDefaultPlatformTextureSettings().maxTextureSize);
        }

        private static void AddTextureItem(DiagnosticReport report, string id, string title, string why,
            DiagnosticSeverity severity, List<string> paths, string platform, int maxSize)
        {
            if (paths.Count == 0) return;
            report.Items.Add(new DiagnosticItem
            {
                Id = id,
                Title = title,
                Details = MobileAssetOptimizer.DetailLines(paths),
                PingTarget = MobileAssetOptimizer.FirstAsset(paths),
                Description = $"{MobileAssetOptimizer.Summarize(paths, "texture(s)")}\n{why}",
                Severity = severity,
                Category = "Textures",
                CanFix = true,
                FixAction = () => MobileAssetOptimizer.ApplyBatch(title, paths,
                    path => ApplyMobileSettings(path, platform, maxSize))
            });
        }

        /// <summary>Overrides capped below both the source and the current maximum (usually an older 1024 pass): blurry for no reason.</summary>
        private static void AddRestoreSizeItem(DiagnosticReport report, List<(string path, TextureImporter importer)> targets,
            string platform, int maxSize)
        {
            var paths = targets.Where(t =>
            {
                var s = t.importer.GetPlatformTextureSettings(platform);
                return s.overridden && s.maxTextureSize < RestoreTarget(t.importer, maxSize);
            }).Select(t => t.path).ToList();
            if (paths.Count == 0) return;

            var label = MobileAssetOptimizer.PlatformLabel(platform);
            var title = $"{label}: textures imported below their size (cap is {maxSize}px)";
            report.Items.Add(new DiagnosticItem
            {
                Id = $"tex-restore-{platform}",
                Title = title,
                Details = MobileAssetOptimizer.DetailLines(paths),
                PingTarget = MobileAssetOptimizer.FirstAsset(paths),
                Description = $"{MobileAssetOptimizer.Summarize(paths, "texture(s)")}\n" +
                              $"Their {label} override is smaller than the source and the {maxSize}px cap — often left by an older, stricter pass. " +
                              "Restoring brings back sharpness (and memory: 4x per size step). Manual: not part of Fix All.",
                Severity = DiagnosticSeverity.Info,
                Category = "Textures",
                CanFix = true,
                FixAction = () =>
                {
                    if (!EditorUtility.DisplayDialog("Restore texture size",
                            $"Raise {paths.Count} {label} override(s) up to {maxSize}px (never above the source or the default size)?",
                            "Restore", "Cancel"))
                        return;
                    MobileAssetOptimizer.ApplyBatch(title, paths, path => RestoreSize(path, platform, maxSize));
                }
            });
        }

        private static void AddSpriteMipmapItem(DiagnosticReport report, List<(string path, TextureImporter importer)> textures)
        {
            var paths = textures.Where(t => t.importer.textureType == TextureImporterType.Sprite && t.importer.mipmapEnabled)
                .Select(t => t.path).ToList();
            if (paths.Count == 0) return;

            report.Items.Add(new DiagnosticItem
            {
                Id = "tex-sprite-mipmaps",
                Title = "Sprites with mipmaps enabled",
                Details = MobileAssetOptimizer.DetailLines(paths),
                PingTarget = MobileAssetOptimizer.FirstAsset(paths),
                Description = $"{MobileAssetOptimizer.Summarize(paths, "sprite(s)")}\nUI/2D sprites are drawn at screen size: mipmaps only add ~33% memory. " +
                              "Keep them only on sprites shown strongly scaled down (zoomed-out world art).",
                Severity = DiagnosticSeverity.Warning,
                Category = "Textures",
                CanFix = true,
                FixAction = () => MobileAssetOptimizer.ApplyBatch("Disable sprite mipmaps", paths, path =>
                {
                    if (AssetImporter.GetAtPath(path) is not TextureImporter importer || !importer.mipmapEnabled) return false;
                    importer.mipmapEnabled = false;
                    importer.SaveAndReimport();
                    return true;
                })
            });
        }

        /// <summary>Read/Write keeps a CPU copy of the pixels next to the GPU one: double memory (platform-independent, reported once).</summary>
        private static void AddReadWriteItem(DiagnosticReport report, List<(string path, TextureImporter importer)> textures)
        {
            var paths = textures.Where(t => t.importer.isReadable).Select(t => t.path).ToList();
            if (paths.Count == 0) return;

            report.Items.Add(new DiagnosticItem
            {
                Id = "tex-readwrite",
                Title = "Textures with Read/Write enabled",
                Details = MobileAssetOptimizer.DetailLines(paths),
                PingTarget = MobileAssetOptimizer.FirstAsset(paths),
                Description = $"{MobileAssetOptimizer.Summarize(paths, "texture(s)")}\nRead/Write keeps a second, CPU-side copy of every pixel: " +
                              "double memory. Only code calling GetPixel(s)/SetPixels or Texture2D.Apply on them needs it — " +
                              "check before fixing (manual: not part of Fix All).",
                Severity = DiagnosticSeverity.Info,
                Category = "Textures",
                CanFix = true,
                FixAction = () =>
                {
                    if (!EditorUtility.DisplayDialog("Disable Read/Write",
                            $"Disable Read/Write on {paths.Count} texture(s)? Code that reads their pixels at runtime will throw.",
                            "Disable", "Cancel"))
                        return;
                    MobileAssetOptimizer.ApplyBatch("Disable texture Read/Write", paths, path =>
                    {
                        if (AssetImporter.GetAtPath(path) is not TextureImporter importer || !importer.isReadable) return false;
                        importer.isReadable = false;
                        importer.SaveAndReimport();
                        return true;
                    });
                }
            });
        }
    }
}
