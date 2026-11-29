using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Player/Time settings audit for mobile builds: incremental GC, multithreaded rendering, engine-code
    /// stripping, managed stripping level, frame pacing, physics timestep and collision-mesh baking.
    /// Settings whose change can break a game (stripping, timestep) are Info with their own confirmation.
    /// </summary>
    internal static class MobileProjectSettingsRules
    {
        /// <summary>Physics faster than this (60 Hz) usually costs more CPU on a phone than it gains.</summary>
        private const float MinFixedTimestep = 1f / 60f - 0.0001f;

        public static void AddChecks(DiagnosticReport report, MobileAssetOptimizer.Options options)
        {
            AddIncrementalGc(report);
            foreach (var platform in options.Platforms())
                AddPlatformChecks(report, platform);
            AddFixedTimestep(report);
            AddBakeCollisionMeshes(report);
        }

        private static NamedBuildTarget Target(string platform) =>
            platform == MobileAssetOptimizer.IOSPlatform ? NamedBuildTarget.iOS : NamedBuildTarget.Android;

        private static void Add(DiagnosticReport report, string id, string title, string why, DiagnosticSeverity severity,
            System.Action fix, string fixLabel)
        {
            report.Items.Add(new DiagnosticItem
            {
                Id = id,
                Title = title,
                Description = why,
                Severity = severity,
                Category = "Project",
                CanFix = fix != null,
                FixAction = fix,
                FixLabel = fixLabel
            });
        }

        private static void AddIncrementalGc(DiagnosticReport report)
        {
            if (PlayerSettings.gcIncremental) return;
            Add(report, "project-gc-incremental", "Incremental GC is off",
                "A full garbage collection stops the game for several milliseconds at once — a visible hitch on phones. " +
                "Incremental GC spreads it over frames.",
                DiagnosticSeverity.Warning, () =>
                {
                    PlayerSettings.gcIncremental = true;
                    AssetDatabase.SaveAssets();
                }, "Enable");
        }

        private static void AddPlatformChecks(DiagnosticReport report, string platform)
        {
            var label = MobileAssetOptimizer.PlatformLabel(platform);
            var target = Target(platform);

            if (!PlayerSettings.GetMobileMTRendering(target))
                Add(report, $"project-mt-rendering-{platform}", $"{label}: multithreaded rendering is off",
                    "Rendering commands run on the main thread together with game code, so the CPU frame time is higher than it needs to be.",
                    DiagnosticSeverity.Warning, () =>
                    {
                        PlayerSettings.SetMobileMTRendering(target, true);
                        AssetDatabase.SaveAssets();
                    }, "Enable");

            if (PlayerSettings.GetScriptingBackend(target) != ScriptingImplementation.IL2CPP) return;

            if (!PlayerSettings.stripEngineCode)
                Add(report, "project-strip-engine-code", "Strip Engine Code is off",
                    "IL2CPP builds then ship every engine module, used or not: a larger download and longer build.",
                    DiagnosticSeverity.Info, () =>
                    {
                        PlayerSettings.stripEngineCode = true;
                        AssetDatabase.SaveAssets();
                    }, "Enable");

            if (PlayerSettings.GetManagedStrippingLevel(target) == ManagedStrippingLevel.Disabled)
                Add(report, $"project-managed-stripping-{platform}", $"{label}: managed code stripping disabled",
                    "Every managed assembly ships whole. 'Low' only removes code nothing can reach and is safe for most projects; " +
                    "code used only through reflection may need a link.xml.",
                    DiagnosticSeverity.Info, () =>
                    {
                        if (!EditorUtility.DisplayDialog("Managed stripping", $"Set {label} managed stripping to Low? Test the build: " +
                                "code reached only through reflection may need a link.xml entry.", "Set Low", "Cancel"))
                            return;
                        PlayerSettings.SetManagedStrippingLevel(target, ManagedStrippingLevel.Low);
                        AssetDatabase.SaveAssets();
                    }, "Set Low");

            if (platform == MobileAssetOptimizer.AndroidPlatform && !PlayerSettings.Android.optimizedFramePacing)
                Add(report, "project-android-frame-pacing", "Android: Optimized Frame Pacing is off",
                    "Without Android's Frame Pacing library, frames are presented unevenly and the game stutters even at a stable frame rate.",
                    DiagnosticSeverity.Info, () =>
                    {
                        PlayerSettings.Android.optimizedFramePacing = true;
                        AssetDatabase.SaveAssets();
                    }, "Enable");
        }

        private static void AddFixedTimestep(DiagnosticReport report)
        {
            var step = Time.fixedDeltaTime;
            if (step >= MinFixedTimestep) return;
            Add(report, "project-fixed-timestep", $"Physics runs {1f / step:0} times per second",
                $"Fixed Timestep is {step:0.####}s. FixedUpdate and physics run that often, several times per rendered frame on a 30-60 fps phone. " +
                "0.02 (50 Hz) is Unity's default; games without fast physics can go lower.",
                DiagnosticSeverity.Info, () =>
                {
                    if (!EditorUtility.DisplayDialog("Fixed Timestep", "Set Fixed Timestep to 0.02 (50 Hz)? Fast physics may feel different.", "Set 0.02", "Cancel"))
                        return;
                    Time.fixedDeltaTime = 0.02f;
                    AssetDatabase.SaveAssets();
                }, "Set 0.02");
        }

        private static void AddBakeCollisionMeshes(DiagnosticReport report)
        {
            if (PlayerSettings.bakeCollisionMeshes) return;
            Add(report, "project-bake-collision", "Prebake Collision Meshes is off",
                "Mesh colliders are cooked on the device when a scene loads. Baking them at build time shortens loading.",
                DiagnosticSeverity.Info, () =>
                {
                    PlayerSettings.bakeCollisionMeshes = true;
                    AssetDatabase.SaveAssets();
                }, "Enable");
        }
    }
}
