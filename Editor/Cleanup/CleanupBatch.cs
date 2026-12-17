using System;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Batch-mode entry points, for CI or an agent without Unity Pipeline:
    /// <code>
    /// Unity -batchmode -projectPath &lt;project&gt; -executeMethod Wagenheimer.UnityUtils.Editor.CleanupBatch.Scan [-cleanupChecks audio,scripts] -quit
    /// Unity -batchmode -projectPath &lt;project&gt; -executeMethod Wagenheimer.UnityUtils.Editor.CleanupBatch.Fix [-cleanupChecks ...] [-cleanupIncludeOptIn] -quit
    /// </code>
    /// Results: Library/UnityUtils/CleanupReport.json and .md. Exit code 0 = ran (read the report for issues),
    /// 1 = could not run or failed, 2 = bad arguments.
    /// </summary>
    public static class CleanupBatch
    {
        public static void Scan()
        {
            if (!TryReadChecks(out var ids)) return;
            Exit(CleanupSuite.RunScanBlocking(ids) ? 0 : 1, "scan");
        }

        public static void Fix()
        {
            if (!TryReadChecks(out var ids)) return;

            var includeOptIn = HasArg("-cleanupIncludeOptIn");
            var ok = CleanupSuite.RunFixBlocking(ids.Count > 0 ? ids : null, includeOptIn, out var error);
            if (error != null) Debug.LogError("[CleanupBatch] " + error);
            Exit(ok ? 0 : 1, "fix");
        }

        private static bool TryReadChecks(out System.Collections.Generic.List<string> ids)
        {
            var csv = ArgValue("-cleanupChecks");
            ids = CleanupChecks.Parse(csv, out var unknown);
            if (unknown.Count == 0) return true;

            Debug.LogError($"[CleanupBatch] Unknown check id(s): {string.Join(", ", unknown)}. Known: " +
                           string.Join(", ", System.Linq.Enumerable.Select(CleanupChecks.All, c => c.Id)));
            Exit(2, "arguments");
            return false;
        }

        private static void Exit(int code, string what)
        {
            Debug.Log($"[CleanupBatch] {what} ended with exit code {code}. Report: {CleanupReportWriter.MarkdownPath}");
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }

        private static string ArgValue(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            return null;
        }

        private static bool HasArg(string name)
        {
            foreach (var arg in Environment.GetCommandLineArgs())
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}
