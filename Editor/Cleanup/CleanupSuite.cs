using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Runs the Cleanup checks without the window, for AI agents (Unity CLI commands in
    /// <c>Wagenheimer.UnityUtils.Editor.Cli</c>) and batch mode (<see cref="CleanupBatch"/>). Results go to
    /// <see cref="CleanupState"/> and the report files (<see cref="CleanupReportWriter"/>), exactly as from the tab.
    /// Tasks started here never open a dialog: they stop with a message instead (for example on unsaved scenes).
    /// </summary>
    [InitializeOnLoad]
    public static class CleanupSuite
    {
        private static CleanupProgress _unattendedTask;

        static CleanupSuite()
        {
            CleanupRunner.TaskStarted += OnTaskStarted;
            CleanupRunner.TaskFinished += OnTaskFinished;

            // A task that was running when the domain reloaded or Unity closed did not finish.
            EditorApplication.delayCall += () =>
            {
                var task = CleanupState.instance.Task;
                if (task.state != "running" || CleanupRunner.IsBusy) return;

                task.state = "interrupted";
                task.finishedUtc = CleanupState.Now();
                task.message = "The task stopped before finishing (domain reload, crash or Unity closed). Results show what was done; scan again.";
                CleanupState.instance.Persist(null);
            };
        }

        /// <summary>Starts a scan of the given checks (null/empty = all) and returns at once. Null + error when it cannot start.</summary>
        public static CleanupProgress StartScan(IList<string> ids, out string error)
        {
            if (!CanStart(out error)) return null;
            var engine = CleanupSuiteView.Engine;
            return StartUnattended("Cleanup scan: " + Describe(ids), p => engine.ScanChecksRoutine(p, ids));
        }

        /// <summary>
        /// Starts the fixes of the given checks (null/empty = every safe one). Checks never scanned, or whose scan data
        /// was lost in a reload, are scanned first; checks without issues are skipped. Opt-in fixes run only when
        /// <paramref name="includeOptIn"/> is true.
        /// </summary>
        public static CleanupProgress StartFix(IList<string> ids, bool includeOptIn, out string error)
        {
            if (!CanStart(out error)) return null;

            var selected = SelectFixes(ids, includeOptIn, out error);
            if (selected == null) return null;

            var engine = CleanupSuiteView.Engine;
            return StartUnattended("Cleanup fix: " + Describe(selected), p => engine.FixChecksRoutine(p, selected));
        }

        /// <summary>Blocking variants for batch mode. Return false when the task could not run or failed.</summary>
        public static bool RunScanBlocking(IList<string> ids)
        {
            var engine = CleanupSuiteView.Engine;
            return RunBlocking("Cleanup scan: " + Describe(ids), p => engine.ScanChecksRoutine(p, ids));
        }

        public static bool RunFixBlocking(IList<string> ids, bool includeOptIn, out string error)
        {
            var selected = SelectFixes(ids, includeOptIn, out error);
            if (selected == null) return false;

            var engine = CleanupSuiteView.Engine;
            return RunBlocking("Cleanup fix: " + Describe(selected), p => engine.FixChecksRoutine(p, selected));
        }

        /// <summary>Fixable ids among <paramref name="ids"/>; opt-in ones only with <paramref name="includeOptIn"/>.</summary>
        public static List<string> SelectFixes(IList<string> ids, bool includeOptIn, out string error)
        {
            error = null;
            var explicitList = ids != null && ids.Count > 0;
            var requested = explicitList ? ids : CleanupChecks.All.Select(c => c.Id).ToList();
            var selected = new List<string>();
            var skipped = new List<string>();

            foreach (var id in requested)
            {
                var info = CleanupChecks.Get(id);
                if (info == null || !info.Fixable) continue;
                if (info.OptIn && !includeOptIn)
                {
                    skipped.Add(info.Id);
                    continue;
                }

                selected.Add(info.Id);
            }

            if (selected.Count > 0) return selected;

            error = skipped.Count > 0
                ? $"Only opt-in fixes were requested ({string.Join(", ", skipped)}): pass include-opt-in to run them."
                : "None of the requested checks has an automatic fix.";
            return null;
        }

        /// <summary>Called by the Safe Area menu/open-project prompt so the tab and the AI report see its result.</summary>
        internal static void RecordSafeArea(SafeAreaMigration.Detection detection, SafeAreaMigration.Result result)
        {
            CleanupSuiteView.Engine.ApplySafeAreaResult(detection, result);
        }

        private static bool CanStart(out string error)
        {
            error = null;
            if (CleanupRunner.IsBusy)
                error = $"Another cleanup task is running ('{CleanupRunner.Current?.Title}'). Poll cleanup-status and try again when it ends.";
            else if (EditorApplication.isPlayingOrWillChangePlaymode)
                error = "Exit Play Mode first.";
            else if (EditorApplication.isCompiling)
                error = "Unity is compiling scripts. Try again when it finishes.";
            else if (EditorUtility.scriptCompilationFailed)
                error = "Scripts have compile errors: every component of a broken assembly would look like a missing script. Fix the errors first (unity command console get --level error).";
            return error == null;
        }

        private static CleanupProgress StartUnattended(string title, Func<CleanupProgress, IEnumerator> routine)
        {
            CleanupRunner.Interactive = false;
            CleanupProgress progress;
            try
            {
                progress = CleanupRunner.Start(title, routine, null);
            }
            catch
            {
                CleanupRunner.Interactive = true;
                throw;
            }

            if (progress == null)
            {
                CleanupRunner.Interactive = true;
                return null;
            }

            _unattendedTask = progress;
            Record(progress, "cli");
            return progress;
        }

        private static bool RunBlocking(string title, Func<CleanupProgress, IEnumerator> routine)
        {
            if (!CanStart(out var error))
            {
                Debug.LogError("[UnityUtils] " + error);
                return false;
            }

            var previous = CleanupRunner.Interactive;
            CleanupRunner.Interactive = false;
            try
            {
                var failed = false;
                Action<CleanupProgress> watch = p => failed = p.Failed || p.WasCancelled;
                CleanupRunner.TaskFinished += watch;
                try
                {
                    CleanupRunner.RunBlocking(title, routine, asTask: true);
                }
                finally
                {
                    CleanupRunner.TaskFinished -= watch;
                }

                var task = CleanupState.instance.Task;
                return !failed && task.state == "finished";
            }
            finally
            {
                CleanupRunner.Interactive = previous;
            }
        }

        private static void OnTaskStarted(CleanupProgress progress)
        {
            if (progress != _unattendedTask) Record(progress, Application.isBatchMode ? "batch" : "ui");
        }

        private static void Record(CleanupProgress progress, string origin)
        {
            // TaskStarted fires inside CleanupRunner.Start, before StartUnattended knows the task: it records
            // "ui" first and StartUnattended corrects the origin right after.
            var task = CleanupState.instance.Task;
            task.state = "running";
            task.title = progress.Title;
            task.origin = origin;
            task.startedUtc = CleanupState.Now();
            task.finishedUtc = null;
            task.seconds = 0;
            task.message = null;
            CleanupState.instance.Persist(null);
        }

        private static void OnTaskFinished(CleanupProgress progress)
        {
            var task = CleanupState.instance.Task;
            task.state = progress.Failed ? "failed" : progress.WasCancelled ? "cancelled" : "finished";
            task.finishedUtc = CleanupState.Now();
            task.seconds = Math.Round(progress.ElapsedSeconds, 1);
            task.message = progress.Failed
                ? "Failed with an exception: see the Console (unity command console get --level error)."
                : progress.WasCancelled
                    ? "Cancelled (or stopped because open scenes had unsaved changes). Anything already processed was kept."
                    : null;
            CleanupState.instance.Persist(null);

            if (progress == _unattendedTask)
            {
                _unattendedTask = null;
                CleanupRunner.Interactive = true;
            }
        }

        private static string Describe(IList<string> ids)
        {
            return ids == null || ids.Count == 0 ? "all checks" : string.Join(", ", ids);
        }
    }
}
