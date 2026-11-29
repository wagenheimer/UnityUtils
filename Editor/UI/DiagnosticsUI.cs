using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Shared renderer for <see cref="DiagnosticReport"/>s, used by every dashboard tab and inspector:
    /// rows grouped by category, details list, Show (ping) and named fix buttons, confirmation for
    /// fixes that rewrite scenes/prefabs, and the "Fix Everything" runner (preview, then multi-pass).
    /// </summary>
    internal static class DiagnosticsUI
    {
        private const int MaxDetailLines = 12;

        public static void Render(VisualElement container, DiagnosticReport report, bool showPassed, Action afterFix,
            IReadOnlyList<string> categoryOrder = null)
        {
            container.Clear();
            var groups = report.Items
                .Where(i => showPassed || i.Severity != DiagnosticSeverity.Pass)
                .GroupBy(i => i.Category ?? "General")
                .OrderBy(g =>
                {
                    var idx = categoryOrder == null ? -1 : categoryOrder.ToList().IndexOf(g.Key);
                    return idx < 0 ? 99 : idx;
                })
                .ThenBy(g => g.Key);

            var any = false;
            foreach (var group in groups)
            {
                any = true;
                var issues = group.Count(i => i.Severity >= DiagnosticSeverity.Warning);
                var header = new Label(issues > 0 ? $"{group.Key.ToUpperInvariant()}  ·  {issues} issue(s)" : group.Key.ToUpperInvariant());
                header.AddToClassList("section-title");
                header.style.marginTop = 6;
                container.Add(header);
                foreach (var item in group.OrderByDescending(i => i.Severity))
                    container.Add(BuildRow(item, afterFix));
            }

            if (!any)
            {
                var ok = new Label(report.Items.Count == 0 ? "Not scanned yet." : "✓ Everything checks out.");
                ok.style.color = report.Items.Count == 0 ? BootstrapUI.Muted : BootstrapUI.Ok;
                ok.style.marginTop = 6;
                container.Add(ok);
            }
        }

        public static VisualElement BuildRow(DiagnosticItem item, Action afterFix)
        {
            var row = new VisualElement();
            row.AddToClassList("diag-row");

            var info = new VisualElement();
            info.AddToClassList("diag-info");
            var title = new Label(item.Title);
            title.AddToClassList("diag-title");
            var desc = new Label(item.Description);
            desc.AddToClassList("diag-desc");
            desc.style.whiteSpace = WhiteSpace.Normal;
            info.Add(title);
            info.Add(desc);
            if (item.Details != null && item.Details.Count > 0)
                info.Add(BuildDetails(item.Details));

            var actions = new VisualElement();
            actions.AddToClassList("diag-actions");
            actions.Add(UnityUtilsUIStyle.CreateBadge(item.Severity.ToString().ToUpperInvariant(), item.Severity switch
            {
                DiagnosticSeverity.Pass => "badge-pass",
                DiagnosticSeverity.Warning => "badge-warning",
                DiagnosticSeverity.Error => "badge-error",
                _ => "badge-info"
            }));
            if (item.PingTarget != null)
                actions.Add(BootstrapUI.SmallButton("Show", () => BootstrapUI.Ping(item.PingTarget)));
            if (item.CanFix && item.FixAction != null)
                actions.Add(BootstrapUI.SmallButton(item.FixLabel ?? "Fix", () =>
                {
                    if (item.RequiresConfirmation && !EditorUtility.DisplayDialog(item.Title,
                            $"{item.Description}\n\nApply '{item.FixLabel ?? "Fix"}'?", "Apply", "Cancel"))
                        return;
                    RunFix(item);
                    afterFix?.Invoke();
                }));

            row.Add(info);
            row.Add(actions);
            return row;
        }

        /// <summary>First lines inline; the rest behind a foldout. Lines that are asset paths get a ping on click.</summary>
        private static VisualElement BuildDetails(List<string> details)
        {
            var box = new VisualElement();
            box.style.marginLeft = 6;
            box.style.marginTop = 2;
            foreach (var line in details.Take(MaxDetailLines)) box.Add(DetailLine(line));
            if (details.Count <= MaxDetailLines) return box;

            var more = new Foldout { text = $"{details.Count - MaxDetailLines} more", value = false };
            more.style.fontSize = 11;
            more.RegisterValueChangedCallback(e =>
            {
                if (!e.newValue || more.contentContainer.childCount > 0) return;
                foreach (var line in details.Skip(MaxDetailLines).Take(500)) more.Add(DetailLine(line));
                if (details.Count > MaxDetailLines + 500) more.Add(BootstrapUI.Muted11($"… {details.Count - MaxDetailLines - 500} more (see Console)"));
            });
            box.Add(more);
            return box;
        }

        private static VisualElement DetailLine(string line)
        {
            var label = BootstrapUI.Muted11("• " + line);
            var path = AssetPathIn(line);
            if (path == null) return label;
            label.tooltip = "Click to select";
            label.RegisterCallback<MouseUpEvent>(_ => BootstrapUI.Ping(AssetDatabase.LoadMainAssetAtPath(path)));
            label.RegisterCallback<MouseEnterEvent>(_ => label.style.color = BootstrapUI.Neutral);
            label.RegisterCallback<MouseLeaveEvent>(_ => label.style.color = BootstrapUI.Muted);
            return label;
        }

        private static string AssetPathIn(string line)
        {
            if (!(line.StartsWith("Assets/") || line.StartsWith("Packages/"))) return null;
            // Paths may contain spaces: details put two spaces, a tab or ": " after the path.
            var path = line;
            foreach (var sep in new[] { "  ", "\t", ": " })
            {
                var end = path.IndexOf(sep, StringComparison.Ordinal);
                if (end > 0) path = path.Substring(0, end);
            }
            return string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)) ? null : path;
        }

        public static bool RunFix(DiagnosticItem item)
        {
            try
            {
                item.FixAction();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[UnityUtils] Fix '{item.Title}' failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Shows every pending fix, then applies them. With <paramref name="rescan"/> it runs in passes: one
        /// fix can unlock the next (a created scene still has to be added to Build Settings).
        /// <paramref name="safeOnly"/> decides which items "Safe only" keeps (default: no confirmation needed).
        /// </summary>
        public static void FixEverything(DiagnosticReport report, Func<DiagnosticReport> rescan, string title,
            int maxPasses = 4, Func<DiagnosticItem, bool> safeOnly = null)
        {
            safeOnly ??= i => !i.RequiresConfirmation;
            var fixable = report.Items.Where(i => i.CanFix && i.FixAction != null).ToList();
            if (fixable.Count == 0)
            {
                EditorUtility.DisplayDialog($"{title}: Fix Everything", "Nothing to fix.", "OK");
                return;
            }

            var lines = fixable.Take(20).Select(i => $"• {i.FixLabel ?? "Fix"}: {i.Title}{(safeOnly(i) ? string.Empty : "  ⚠ asks / risky")}").ToList();
            if (fixable.Count > 20) lines.Add($"… and {fixable.Count - 20} more");
            var choice = EditorUtility.DisplayDialogComplex($"{title}: Fix Everything",
                "Pending fixes:\n\n" + string.Join("\n", lines) +
                (rescan != null ? "\n\nFixes that become possible after these run too." : string.Empty),
                "Apply all", "Cancel", "Safe only");
            if (choice == 1) return;
            var allowRisky = choice == 0;

            var applied = new HashSet<string>();
            var current = report;
            for (var pass = 0; pass < Math.Max(1, maxPasses); pass++)
            {
                var batch = current.Items
                    .Where(i => i.CanFix && i.FixAction != null && !applied.Contains(i.Id) && (allowRisky || safeOnly(i)))
                    .ToList();
                if (batch.Count == 0) break;
                foreach (var item in batch)
                {
                    applied.Add(item.Id);
                    RunFix(item);
                }
                if (rescan == null) break;
                current = rescan();
            }
            Debug.Log($"[UnityUtils] {title} Fix Everything applied {applied.Count} fix(es): {string.Join(", ", applied)}.");
        }
    }
}
