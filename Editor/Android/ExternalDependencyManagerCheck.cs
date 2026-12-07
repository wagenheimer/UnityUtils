using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Watches the External Dependency Manager on project open.
    ///
    /// Google's EDM4U (<c>com.google.external-dependency-manager</c>) was deprecated on 2026-10-26 in favour of Unity's
    /// own <c>com.unity.external-dependency-manager</c>. Installed from git or OpenUPM it prints no deprecation
    /// message, so nothing else flags it: this check reads the manifest, warns in the Console and offers the switch
    /// once per Editor session (or never again for this project, if asked).
    ///
    /// It also adds a synchronous Android resolve. EDM's own Force Resolve menu queues its work on Editor updates,
    /// which do not run while the Editor window is in the background, so from a script or the Unity CLI it can
    /// silently do nothing; the synchronous call finishes before it returns and works with any active platform.
    /// </summary>
    [InitializeOnLoad]
    public static class ExternalDependencyManagerCheck
    {
        const string MenuRoot = "Tools/Wagenheimer/Unity Utils/Android/External Dependency Manager/";
        const string LogPrefix = "[UnityUtils/EDM] ";
        const string SessionKey = "Wagenheimer.UnityUtils.EdmCheck.Shown";

        static string SkipPrefKey => "Wagenheimer.UnityUtils.EdmCheck.Skip." + Application.dataPath.GetHashCode();

        static ExternalDependencyManagerCheck()
        {
            if (Application.isBatchMode) return;
            EditorApplication.delayCall += CheckOnLoad;
        }

        static void CheckOnLoad()
        {
            if (SessionState.GetBool(SessionKey, false)) return;
            SessionState.SetBool(SessionKey, true);

            var finding = SafeFind();
            if (finding == null) return;

            Debug.LogWarning(LogPrefix + finding.Description +
                             $" Fix it from {MenuRoot.TrimEnd('/')}/Migrate to Unity's EDM.");

            if (EditorPrefs.GetBool(SkipPrefKey, false)) return;

            var choice = EditorUtility.DisplayDialogComplex(
                "External Dependency Manager",
                finding.Description + "\n\nMigrate now? The manifest is updated and the Package Manager resolves again.",
                "Migrate now", "Later", "Don't ask for this project");

            if (choice == 0) Migrate(finding);
            else if (choice == 2) EditorPrefs.SetBool(SkipPrefKey, true);
        }

        [MenuItem(MenuRoot + "Migrate to Unity's EDM", priority = 170)]
        public static void MigrateMenu()
        {
            var finding = SafeFind();
            if (finding == null)
            {
                EditorUtility.DisplayDialog("External Dependency Manager",
                    "Nothing to migrate: Google's EDM is not in the manifest, or Unity's EDM is already there.", "OK");
                return;
            }

            if (EditorUtility.DisplayDialog("External Dependency Manager", finding.Description + "\n\nMigrate now?",
                    "Migrate", "Cancel"))
                Migrate(finding);
        }

        [MenuItem(MenuRoot + "Resolve Android Dependencies Now", priority = 171)]
        public static void ResolveAndroidNowMenu()
        {
            var ok = ResolveAndroidNow(out var message);
            if (ok) Debug.Log(LogPrefix + message);
            else Debug.LogError(LogPrefix + message);
        }

        /// <summary>
        /// Runs EDM's Android resolution synchronously (forced). Returns false, with the reason, when no EDM is
        /// installed or the resolution fails. Safe to call from scripts and the Unity CLI.
        /// </summary>
        public static bool ResolveAndroidNow(out string message)
        {
            var resolver = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("GooglePlayServices.PlayServicesResolver", false))
                .FirstOrDefault(t => t != null);
            var resolveSync = resolver?.GetMethod("ResolveSync", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(bool) }, null);
            if (resolveSync == null)
            {
                message = "No External Dependency Manager with an Android resolver is installed.";
                return false;
            }

            try
            {
                var ok = (bool)resolveSync.Invoke(null, new object[] { true });
                AssetDatabase.Refresh();
                message = ok
                    ? "Android dependencies resolved (mainTemplate.gradle and the other templates are up to date)."
                    : "Android resolution failed: see the Console for the resolver's errors.";
                return ok;
            }
            catch (TargetInvocationException ex)
            {
                message = "Android resolution threw: " + (ex.InnerException ?? ex).Message;
                return false;
            }
        }

        static void Migrate(ProjectUpgradeAudit.Finding finding)
        {
            var scan = new ProjectUpgradeAudit.Result();
            scan.Findings.Add(finding);
            var summary = ProjectUpgradeAudit.Fix(scan);
            Debug.Log(LogPrefix + "Migration: " + summary +
                      " After the Package Manager finishes, run " + MenuRoot.TrimEnd('/') + "/Resolve Android Dependencies Now.");
        }

        static ProjectUpgradeAudit.Finding SafeFind()
        {
            try
            {
                return ProjectUpgradeAudit.FindGoogleEdmMigration();
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogPrefix + "Could not read the package manifest: " + ex.Message);
                return null;
            }
        }
    }
}
