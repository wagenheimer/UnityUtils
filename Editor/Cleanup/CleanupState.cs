using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Result of one Cleanup check, as last scanned (and fixed). Kept in <see cref="CleanupState"/> so it survives
    /// tab switches, domain reloads and Editor restarts, and written to the AI report
    /// (<see cref="CleanupReportWriter"/>). Field names are the JSON keys of the report.
    /// </summary>
    [Serializable]
    public sealed class CheckReport
    {
        public string id;
        public string title;
        public string group;

        /// <summary>-1 = never scanned, 0 = clean, otherwise how many problems the last scan found.</summary>
        public int issues = -1;

        /// <summary>not-scanned, clean, issues, fixed or stale (a fix ran since: scan again for the real count).</summary>
        public string status = "not-scanned";

        public string diagnosis;
        public string details;
        public string recommendation;
        public string successMessage;
        public string scannedUtc;

        public string fixLabel;
        public bool fixAvailable;

        /// <summary>True when the fix deletes, moves or rewrites things (packages, code, assets): never in a default fix.</summary>
        public bool optIn;
        public string optInReason;

        public List<CleanupIssueItem> items = new List<CleanupIssueItem>();

        public bool hasFixResult;
        public string fixTitle;
        public int fixBefore;
        public int fixAfter;
        public string fixSummary;
        public string fixedUtc;
        public List<CleanupModificationRecord> modifications = new List<CleanupModificationRecord>();
    }

    /// <summary>The last (or running) Cleanup task, so an agent polling the status can tell idle from interrupted.</summary>
    [Serializable]
    public sealed class CleanupTaskRecord
    {
        /// <summary>idle, running, finished, cancelled, failed or interrupted (a reload or crash killed it).</summary>
        public string state = "idle";

        public string title;
        public string origin; // ui, cli or batch
        public string startedUtc;
        public string finishedUtc;
        public double seconds;
        public string message;
    }

    /// <summary>
    /// Every Cleanup check result, saved under Library/UnityUtils so nothing is lost when the window is rebuilt, a
    /// fix recompiles scripts, or Unity restarts. The Cleanup tab renders from it and the AI report is written from it.
    /// </summary>
    [FilePath("Library/UnityUtils/CleanupState.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class CleanupState : ScriptableSingleton<CleanupState>
    {
        [SerializeField] private List<CheckReport> reports = new List<CheckReport>();
        [SerializeField] private CleanupTaskRecord task = new CleanupTaskRecord();

        /// <summary>Raised after any change was saved, with the check id (null when the task record changed).</summary>
        public static event Action<string> Changed;

        public IReadOnlyList<CheckReport> Reports => reports;

        public CleanupTaskRecord Task => task ?? (task = new CleanupTaskRecord());

        public CheckReport Find(string id)
        {
            foreach (var report in reports)
                if (report != null && report.id == id)
                    return report;
            return null;
        }

        public CheckReport GetOrAdd(string id, string title, string group)
        {
            var report = Find(id);
            if (report == null)
            {
                report = new CheckReport { id = id };
                reports.Add(report);
            }

            report.title = title;
            report.group = group;
            return report;
        }

        /// <summary>Forgets every result (the tab shows "Not scanned" again).</summary>
        public void ClearResults()
        {
            reports.Clear();
            Persist(null);
        }

        /// <summary>Saves to disk, rewrites the AI report and tells open views.</summary>
        public void Persist(string checkId)
        {
            try
            {
                Save(true);
                CleanupReportWriter.Write(this);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Cleanup] Could not save the cleanup state/report: " + ex.Message);
            }

            Changed?.Invoke(checkId);
        }

        internal static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
    }
}
