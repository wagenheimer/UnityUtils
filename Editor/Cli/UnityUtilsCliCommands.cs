using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Pipeline.Commands;
using UnityEditor;

namespace Wagenheimer.UnityUtils.Editor.Cli
{
    /// <summary>
    /// Project Cleanup for agents, through the Unity CLI (com.unity.pipeline):
    /// <c>unity command unityutils cleanup-scan --checks audio,scripts</c>, then poll <c>cleanup-status</c> until the
    /// task is no longer "running", then read <c>cleanup-report</c> (or Library/UnityUtils/CleanupReport.md).
    /// Scans and fixes run as Editor tasks (they open scenes over many frames), so these commands start them and
    /// return at once. No dialog is ever shown for a task started here.
    /// </summary>
    internal static class UnityUtilsCliCommands
    {
        private const string Group = "unityutils";

        [CliGroupCommand(Group, "List every Project Cleanup check: id, title, group, whether it can be fixed, and whether its fix is opt-in (deletes, moves or rewrites).",
            Name = "cleanup-list", Effect = CommandEffect.ReadOnly)]
        internal static ExitCode List(CommandContext cmd)
        {
            cmd.Result.Write(CleanupChecks.All.Select(c => new
            {
                id = c.Id,
                title = c.Title,
                group = c.Group,
                fixable = c.Fixable,
                optIn = c.OptIn,
                optInReason = c.OptInReason
            }).ToList());
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Start a scan of the given checks (comma-separated ids from cleanup-list; empty = all). Returns at once: poll cleanup-status until task.state is not 'running', then read cleanup-report.",
            Name = "cleanup-scan", Effect = CommandEffect.Idempotent)]
        internal static ExitCode Scan(CommandContext cmd,
            [CliArg("checks", "Comma-separated check ids (see cleanup-list). Empty or 'all' scans everything.")] string checks = "")
        {
            if (!ParseChecks(cmd, checks, out var ids)) return ExitCode.InvalidUsage;

            if (CleanupSuite.StartScan(ids, out var error) == null)
            {
                cmd.Log.Error(error);
                return ExitCode.Failed;
            }

            cmd.Result.Write(Status("scan started"));
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Start the fixes of the given checks without dialogs (scans first when needed; checks with no issue are skipped). Opt-in fixes (they delete, move or rewrite files) run only with include-opt-in=true. Commit first. Returns at once: poll cleanup-status.",
            Name = "cleanup-fix", Effect = CommandEffect.Destructive)]
        internal static ExitCode Fix(CommandContext cmd,
            [CliArg("checks", "Comma-separated check ids (see cleanup-list). Empty or 'all' = every check with issues.")] string checks = "",
            [CliArg("include-opt-in", "Also run opt-in fixes (move unused assets out, delete pack files, migrate code...).")] bool includeOptIn = false)
        {
            if (!ParseChecks(cmd, checks, out var ids)) return ExitCode.InvalidUsage;

            if (CleanupSuite.StartFix(ids, includeOptIn, out var error) == null)
            {
                cmd.Log.Error(error);
                return ExitCode.Failed;
            }

            cmd.Result.Write(Status("fix started"));
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "State of the running or last cleanup task, the issue count of every check, and where the full report is.",
            Name = "cleanup-status", Effect = CommandEffect.ReadOnly)]
        internal static ExitCode StatusCommand(CommandContext cmd)
        {
            cmd.Result.Write(Status(null));
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "The full cleanup report as Markdown (every check: diagnosis, affected assets, fix, last fix result, next steps). The JSON version is at Library/UnityUtils/CleanupReport.json.",
            Name = "cleanup-report", Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Report(CommandContext cmd,
            [CliArg("format", "md (default) or json.")] string format = "md")
        {
            CleanupReportWriter.Write(CleanupState.instance);
            var path = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
                ? CleanupReportWriter.JsonPath
                : CleanupReportWriter.MarkdownPath;

            if (!File.Exists(path))
            {
                cmd.Log.Error("No report yet: run cleanup-scan first.");
                return ExitCode.Failed;
            }

            cmd.Result.Write(File.ReadAllText(path));
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Dry run of the switch from old safe-area components (Notch Solution SafePadding, LeanSafeArea, PinToSafeArea) to Unity's Safe Area. Same as cleanup-scan --checks safearea.",
            Name = "safearea-scan", Effect = CommandEffect.Idempotent)]
        internal static ExitCode SafeAreaScan(CommandContext cmd) => Scan(cmd, "safearea");

        [CliGroupCommand(Group, "Switch the old safe-area components that map exactly to Unity's Safe Area (scenes and prefabs are backed up to Library first; the rest stays and is listed). Commit first and check the UI in the Device Simulator afterwards.",
            Name = "safearea-migrate", Effect = CommandEffect.Destructive)]
        internal static ExitCode SafeAreaMigrate(CommandContext cmd) => Fix(cmd, "safearea", true);

        private static bool ParseChecks(CommandContext cmd, string checks, out List<string> ids)
        {
            ids = CleanupChecks.Parse(checks, out var unknown);
            if (unknown.Count == 0) return true;

            cmd.Log.Error($"Unknown check id(s): {string.Join(", ", unknown)}. Valid: {string.Join(", ", CleanupChecks.All.Select(c => c.Id))}.");
            return false;
        }

        private static object Status(string message)
        {
            var state = CleanupState.instance;
            var task = state.Task;
            return new
            {
                message,
                busy = CleanupRunner.IsBusy,
                compiling = EditorApplication.isCompiling,
                task = new { task.state, task.title, task.origin, task.startedUtc, task.finishedUtc, task.seconds, task.message },
                checks = CleanupChecks.All.Select(c =>
                {
                    var r = state.Find(c.Id);
                    return new
                    {
                        id = c.Id,
                        title = c.Title,
                        issues = r?.issues ?? -1,
                        status = r?.status ?? "not-scanned",
                        fixAvailable = r?.fixAvailable ?? false,
                        optIn = c.OptIn,
                        scannedUtc = r?.scannedUtc
                    };
                }).ToList(),
                reportMarkdown = CleanupReportWriter.MarkdownPath,
                reportJson = CleanupReportWriter.JsonPath
            };
        }
    }
}
