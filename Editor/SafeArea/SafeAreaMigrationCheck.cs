using System;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// When the project opens on Unity 6.6+ (uGUI 2.6+) and still uses an old safe-area component, warns in the
    /// Console and offers to switch to Unity's own Safe Area: "Migrate now", "Later", or "Don't ask for this project".
    /// Nothing is changed without that answer. Same actions from the menu and from the Cleanup tab ("Legacy Safe Area").
    /// </summary>
    [InitializeOnLoad]
    public static class SafeAreaMigrationCheck
    {
        private const string MenuRoot = "Tools/Wagenheimer/Unity Utils/UI/";
        private const string LogPrefix = "[UnityUtils/SafeArea] ";
        private const string SessionKey = "Wagenheimer.UnityUtils.SafeAreaCheck.Shown";

        // Stable per project (string.GetHashCode is randomized per process on newer runtimes).
        private static string SkipPrefKey => "Wagenheimer.UnityUtils.SafeAreaCheck.Skip." + Hash128.Compute(Application.dataPath);

        /// <summary>
        /// True when nobody may be in front of the Editor: batch mode, -nographics, a CI environment, or
        /// UNITYUTILS_NO_DIALOGS=1 (set it when agents drive a normal Editor through the Unity CLI). A modal
        /// dialog would then block every command.
        /// </summary>
        internal static bool Unattended =>
            Application.isBatchMode ||
            Environment.GetCommandLineArgs().Any(a => string.Equals(a, "-nographics", StringComparison.OrdinalIgnoreCase)) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) ||
            Environment.GetEnvironmentVariable("UNITYUTILS_NO_DIALOGS") == "1";

        static SafeAreaMigrationCheck()
        {
            if (Unattended) return;
            EditorApplication.delayCall += CheckOnLoad;
        }

        private static void CheckOnLoad()
        {
            if (SessionState.GetBool(SessionKey, false)) return;
            SessionState.SetBool(SessionKey, true);

            // Cheap gate first: no old script, or no native component to move to, means nothing to read.
            if (!SafeAreaMigration.NativeAvailable || SafeAreaMigration.FindLegacyScripts().Count == 0) return;

            var detection = SafeDetect();
            if (detection == null || detection.ComponentCount == 0) return;

            Debug.LogWarning(LogPrefix + detection.Summary + $" Switch with {MenuRoot}Migrate to Unity Safe Area, " +
                             "or the Cleanup tab (Legacy Safe Area).");

            if (EditorPrefs.GetBool(SkipPrefKey, false) || CleanupRunner.IsBusy || !CleanupRunner.Interactive) return;

            var choice = EditorUtility.DisplayDialogComplex("Unity Safe Area",
                detection.Summary + "\n\nUnity now has its own Safe Area component. Migrate now? Only components that map " +
                "exactly are converted; the rest are listed in the Console. Scenes and prefabs are backed up first.",
                "Migrate now", "Later", "Don't ask for this project");

            if (choice == 0) Run(detection, dryRun: false);
            else if (choice == 2) EditorPrefs.SetBool(SkipPrefKey, true);
        }

        [MenuItem(MenuRoot + "Migrate to Unity Safe Area", priority = 150)]
        public static void MigrateMenu()
        {
            var detection = SafeDetect();
            if (detection == null) return;

            if (!detection.NativeAvailable || detection.ComponentCount == 0)
            {
                EditorUtility.DisplayDialog("Unity Safe Area", detection.Summary, "OK");
                return;
            }

            var preview = SafeAreaMigration.Migrate(detection, dryRun: true);
            if (!EditorUtility.DisplayDialog("Unity Safe Area",
                    $"{detection.Summary}\n\n{preview.Summary}\n\nMigrate now? Scenes and prefabs are backed up to " +
                    SafeAreaMigration.BackupRoot + " first.", "Migrate", "Cancel"))
                return;

            Run(detection, dryRun: false);
        }

        [MenuItem(MenuRoot + "Check Safe Area (dry run)", priority = 151)]
        public static void DryRunMenu()
        {
            var detection = SafeDetect();
            if (detection != null) Run(detection, dryRun: true);
        }

        private static void Run(SafeAreaMigration.Detection detection, bool dryRun)
        {
            var result = SafeAreaMigration.Migrate(detection, dryRun, interactive: true);
            var log = Describe(detection, result);
            if (result.Errors.Count > 0 || result.Skipped.Count > 0) Debug.LogWarning(LogPrefix + log);
            else Debug.Log(LogPrefix + log);

            CleanupSuite.RecordSafeArea(detection, result);
        }

        /// <summary>Full text of a migration (or dry run): every converted and skipped component, with reasons.</summary>
        public static string Describe(SafeAreaMigration.Detection detection, SafeAreaMigration.Result result)
        {
            var text = new StringBuilder(result.Summary);
            foreach (var usage in result.Converted)
                text.Append("\n  ✓ ").Append(usage.AssetPath).Append(" > ").Append(usage.ObjectPath).Append(": ").Append(usage.Plan);
            foreach (var usage in result.Skipped)
                text.Append("\n  ✗ ").Append(usage.AssetPath).Append(" > ").Append(usage.ObjectPath).Append(": ").Append(usage.Problem);
            foreach (var error in result.Errors)
                text.Append("\n  ERROR ").Append(error);
            foreach (var manual in detection.ManualOnly)
                text.Append("\n  MANUAL ").Append(manual);
            if (detection.CodeReferences.Count > 0)
                text.Append("\n  Code that uses the old types: ").Append(string.Join(", ", detection.CodeReferences.Take(10)));
            return text.ToString();
        }

        private static SafeAreaMigration.Detection SafeDetect()
        {
            try
            {
                return SafeAreaMigration.Detect();
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogPrefix + "Could not scan for old safe-area components: " + ex.Message);
                return null;
            }
        }
    }
}
