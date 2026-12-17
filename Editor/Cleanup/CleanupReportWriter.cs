using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Writes the Cleanup results for AI agents (and people): <c>Library/UnityUtils/CleanupReport.json</c> (every
    /// check, every affected asset, the last task) and <c>CleanupReport.md</c> (the same, readable, with the exact
    /// command that fixes each check). Rewritten every time a result changes.
    /// </summary>
    public static class CleanupReportWriter
    {
        public const string Folder = "Library/UnityUtils";
        public const string JsonPath = Folder + "/CleanupReport.json";
        public const string MarkdownPath = Folder + "/CleanupReport.md";

        private const int MaxItemsInMarkdown = 150;

        [Serializable]
        private sealed class ReportFile
        {
            public string format = "wagenheimer-cleanup-report/v1";
            public string generatedUtc;
            public string project;
            public string unityVersion;
            public CleanupTaskRecord task;
            public string[] howTo;
            public List<CheckReport> checks;
        }

        public static void Write(CleanupState state)
        {
            Directory.CreateDirectory(Folder);

            var checks = Ordered(state);
            var file = new ReportFile
            {
                generatedUtc = CleanupState.Now(),
                project = Path.GetDirectoryName(Application.dataPath)?.Replace('\\', '/'),
                unityVersion = Application.unityVersion,
                task = state.Task,
                howTo = HowTo,
                checks = checks
            };

            WriteIfChanged(JsonPath, JsonUtility.ToJson(file, true));
            WriteIfChanged(MarkdownPath, Markdown(file));
        }

        private static readonly string[] HowTo =
        {
            "List checks: unity command unityutils cleanup-list",
            "Scan: unity command unityutils cleanup-scan [--checks id1,id2] (empty = all). Returns at once; poll cleanup-status until task.state is not 'running'.",
            "Fix: unity command unityutils cleanup-fix --checks id1,id2 (empty = every safe fix). Opt-in fixes also need --include-opt-in true. Unscanned checks are scanned first.",
            "Status: unity command unityutils cleanup-status. Full report: this file (Library/UnityUtils/CleanupReport.json / .md).",
            "Without Unity Pipeline: Unity -batchmode -projectPath <p> -executeMethod Wagenheimer.UnityUtils.Editor.CleanupBatch.Scan|Fix [-cleanupChecks a,b] [-cleanupIncludeOptIn] -quit",
            "Open scenes with unsaved changes stop a scan/fix started by an agent (nothing changes): save them first.",
            "After a fix, status is 'stale': scan that check again to confirm the real count."
        };

        private static List<CheckReport> Ordered(CleanupState state)
        {
            var order = CleanupChecks.All.Select(c => c.Id).ToList();
            return state.Reports
                .Where(r => r != null)
                .OrderBy(r => { var i = order.IndexOf(r.id); return i < 0 ? int.MaxValue : i; })
                .ToList();
        }

        private static string Markdown(ReportFile file)
        {
            var md = new StringBuilder();
            md.AppendLine("# Cleanup report");
            md.AppendLine();
            md.AppendLine($"- Project: `{file.project}`");
            md.AppendLine($"- Unity: {file.unityVersion}");
            md.AppendLine($"- Generated: {file.generatedUtc}");
            var task = file.task;
            if (task != null && !string.IsNullOrEmpty(task.title))
                md.AppendLine($"- Last task: **{task.title}** ({task.origin}) - {task.state}" +
                              (string.IsNullOrEmpty(task.message) ? string.Empty : $": {task.message}"));
            md.AppendLine();

            var withIssues = file.checks.Where(c => c.issues > 0).ToList();
            md.AppendLine("## Summary");
            md.AppendLine();
            md.AppendLine("| Check | Id | Status | Issues | Fix |");
            md.AppendLine("|---|---|---|---|---|");
            foreach (var info in CleanupChecks.All)
            {
                var c = file.checks.FirstOrDefault(r => r.id == info.Id);
                var status = c?.status ?? "not-scanned";
                var issues = c == null || c.issues < 0 ? "-" : c.issues.ToString();
                var fix = !info.Fixable ? "report only" : info.OptIn ? "opt-in" : "safe";
                md.AppendLine($"| {info.Title} | `{info.Id}` | {status} | {issues} | {fix} |");
            }

            md.AppendLine();
            if (withIssues.Count > 0)
            {
                var safe = withIssues.Where(c => c.fixAvailable && !c.optIn).Select(c => c.id).ToList();
                var optIn = withIssues.Where(c => c.fixAvailable && c.optIn).Select(c => c.id).ToList();
                md.AppendLine("## Next steps");
                md.AppendLine();
                if (safe.Count > 0)
                    md.AppendLine($"1. Safe fixes: `unity command unityutils cleanup-fix --checks {string.Join(",", safe)}`");
                if (optIn.Count > 0)
                    md.AppendLine($"2. Opt-in fixes (read each section first, commit before): `unity command unityutils cleanup-fix --checks {string.Join(",", optIn)} --include-opt-in true`");
                md.AppendLine("3. Then scan again: `unity command unityutils cleanup-scan` and read this report.");
                md.AppendLine();
            }

            foreach (var c in file.checks)
                AppendCheck(md, c);

            md.AppendLine("## How to drive this");
            md.AppendLine();
            foreach (var line in file.howTo)
                md.AppendLine("- " + line);
            return md.ToString();
        }

        private static void AppendCheck(StringBuilder md, CheckReport c)
        {
            md.AppendLine($"## {c.title} (`{c.id}`)");
            md.AppendLine();
            md.AppendLine($"Group: {c.group}. Status: **{c.status}**" + (c.issues >= 0 ? $", {c.issues} issue(s)" : string.Empty) +
                          (string.IsNullOrEmpty(c.scannedUtc) ? string.Empty : $", scanned {c.scannedUtc}") + ".");
            md.AppendLine();

            if (c.issues == 0 && !string.IsNullOrEmpty(c.successMessage))
                md.AppendLine(c.successMessage).AppendLine();

            if (c.issues > 0)
            {
                if (!string.IsNullOrEmpty(c.diagnosis)) md.AppendLine($"**{c.diagnosis}**").AppendLine();
                if (!string.IsNullOrEmpty(c.details)) md.AppendLine(c.details).AppendLine();
                if (!string.IsNullOrEmpty(c.recommendation)) md.AppendLine(c.recommendation).AppendLine();

                if (c.fixAvailable)
                {
                    var flag = c.optIn ? " --include-opt-in true" : string.Empty;
                    md.AppendLine($"Fix: `unity command unityutils cleanup-fix --checks {c.id}{flag}`" +
                                  (string.IsNullOrEmpty(c.fixLabel) ? string.Empty : $" ({c.fixLabel})") + ".");
                    if (c.optIn) md.AppendLine($"Opt-in: {c.optInReason}");
                    md.AppendLine();
                }
                else
                {
                    md.AppendLine("No automatic fix: change it by hand (see the items).").AppendLine();
                }
            }

            if (c.items != null && c.items.Count > 0)
            {
                md.AppendLine("Items:");
                md.AppendLine();
                foreach (var item in c.items.Take(MaxItemsInMarkdown))
                {
                    var where = string.IsNullOrEmpty(item.ObjectPath) ? string.Empty : $" > `{item.ObjectPath}`";
                    var review = item.NeedsReview ? " (review)" : string.Empty;
                    md.AppendLine($"- `{item.AssetPath}`{where}: {item.Description}{review}");
                }

                if (c.items.Count > MaxItemsInMarkdown)
                    md.AppendLine($"- ... {c.items.Count - MaxItemsInMarkdown} more in CleanupReport.json");
                md.AppendLine();
            }

            if (c.hasFixResult)
            {
                md.AppendLine($"Last fix ({c.fixedUtc}): **{c.fixTitle}**, {c.fixBefore} -> {c.fixAfter}. {c.fixSummary}");
                if (c.modifications != null)
                    foreach (var mod in c.modifications.Take(MaxItemsInMarkdown))
                        md.AppendLine($"- `{mod.AssetPath}`: {mod.ActionTaken}");
                md.AppendLine();
            }
        }

        private static void WriteIfChanged(string path, string text)
        {
            if (File.Exists(path) && File.ReadAllText(path) == text) return;
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
    }
}
