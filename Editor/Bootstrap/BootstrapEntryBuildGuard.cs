using System.Linq;
using System.Text;

using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Stops builds when <see cref="BootstrapSettings.RequireEntryScene"/> is on and the entry scene pattern is broken.
    /// The message lists every problem with its fix.
    /// </summary>
    internal sealed class BootstrapEntryBuildGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => -80;

        public void OnPreprocessBuild(BuildReport report)
        {
            var settings = BootstrapSceneTools.FindSettings();
            if (settings == null || !settings.RequireEntryScene)
                return;

            var problems = BootstrapChecker.RunDiagnostics(includeDeepSceneScan: false).Items
                .Where(i => i.Category == BootstrapEntryChecks.Category && i.Severity == DiagnosticSeverity.Error)
                .ToList();
            if (problems.Count == 0)
                return;

            var message = new StringBuilder("[UnityUtils] BUILD BLOCKED: the entry scene startup is not set up correctly.\n");
            foreach (var problem in problems)
                message.Append('\n').Append("[ERROR] ").AppendLine(problem.Title).Append("  ").AppendLine(problem.Description);

            message.Append("\nFix it with Tools > Wagenheimer > Unity Utils > Bootstrap > Run Diagnostic Checker. Rules: Packages/com.wagenheimer.unityutils/docs/ENTRY_SCENE.md");
            Debug.LogError(message.ToString());
            throw new BuildFailedException(message.ToString());
        }
    }

    /// <summary>
    /// Batch/CI: <c>Unity -batchmode -nographics -quit -projectPath ... -executeMethod Wagenheimer.UnityUtils.Editor.BootstrapCli.Check</c>.
    /// Prints every finding and exits with 1 when an Error remains.
    /// </summary>
    public static class BootstrapCli
    {
        public static void Check()
        {
            var report = BootstrapChecker.RunDiagnostics(includeDeepSceneScan: false);
            foreach (var item in report.Items)
                Debug.Log($"[Bootstrap] [{item.Severity.ToString().ToUpperInvariant()}] {item.Category}: {item.Title}\n  {item.Description}");

            var failed = report.ErrorCount > 0;
            Debug.Log("[Bootstrap] RESULT: " + (failed ? "FAIL" : "OK"));
            EditorApplication.Exit(failed ? 1 : 0);
        }
    }
}
