using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    // Cleanup tab: console findings and result rendering (every result is also saved to CleanupState).
    public partial class CleanupSuiteView
    {
        #region Console findings

        private static int FixableFindingAssets()
        {
            var paths = new HashSet<string>();
            foreach (var finding in ConsoleFindings.All)
            {
                if (finding.FixableByResave && !string.IsNullOrEmpty(finding.AssetPath))
                    paths.Add(finding.AssetPath);
            }

            return paths.Count;
        }

        private void RefreshFindings()
        {
            var all = ConsoleFindings.All;
            SetIssues(_findings, all.Count);

            if (all.Count == 0)
            {
                RenderScanResults(_findings, 0, "Unity reported no problems while the cleanup tasks ran.",
                    null, null, null, null, null, null, new List<CleanupIssueItem>());
                return;
            }

            var summary = new System.Text.StringBuilder();
            foreach (var group in System.Linq.Enumerable.GroupBy(all, f => f.Kind))
            {
                summary.AppendLine($"• {System.Linq.Enumerable.Count(group)} x {ConsoleFindings.Title(group.Key)}");
                summary.AppendLine($"   {ConsoleFindings.Explanation(group.Key)}");
            }

            var fixable = FixableFindingAssets();
            var items = new List<CleanupIssueItem>();
            foreach (var finding in all)
            {
                var path = finding.AssetPath ?? string.Empty;
                items.Add(new CleanupIssueItem
                {
                    AssetPath = path,
                    TargetName = path,
                    Description = $"{ConsoleFindings.Title(finding.Kind)} - {finding.Message}",
                    Category = "Console",
                    IsScene = path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase),
                    IsPrefab = path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase),
                    Count = 1
                });
            }

            RenderScanResults(
                _findings,
                issueCount: all.Count,
                successMsg: "Nothing reported.",
                diagTitle: "Problems Reported by Unity While Scanning",
                diagDesc: summary.ToString().TrimEnd(),
                recDesc: fixable > 0
                    ? $"Recommendation: re-save the {fixable} affected asset(s). Only their serialization format changes; content stays the same."
                    : "These need manual attention; there is nothing to re-save.",
                fixBtnText: fixable > 0 ? "Re-save Affected Assets" : null,
                fixRoutine: null,
                fixTitle: null,
                items: items,
                customFix: fixable > 0 ? (Action)ConfirmAndFixFindings : null);
        }

        private void ConfirmAndFixFindings()
        {
            var fixable = FixableFindingAssets();
            if (fixable == 0)
            {
                SetStatus("Nothing to re-save: no fixable problems were captured yet. Run a scan first.");
                return;
            }

            if (!EditorUtility.DisplayDialog("Re-save Affected Assets",
                    $"This opens and re-saves {fixable} asset(s) that Unity reported as outdated. " +
                    "Only the file format is upgraded.\n\nMake sure your work is committed first. You can cancel while it runs.",
                    "Re-save", "Cancel"))
                return;

            StartTask("Re-saving assets reported by Unity", FindingsFixRoutine);
        }

        private IEnumerator FindingsFixRoutine(CleanupProgress p)
        {
            var before = ConsoleFindings.All.Count;
            var resaved = 0;

            yield return ConsoleFindings.FixRoutine(p, n => resaved = n);

            var remaining = ConsoleFindings.All.Count;
            SetIssues(_findings, remaining);
            _showFindingsFixResult = true;

            RenderDiffCard(
                _findings,
                title: "✓ Affected Assets Re-saved",
                beforeCount: before,
                afterCount: remaining,
                benefitDesc: $"Re-saved {resaved} asset(s). {remaining} problem(s) remain" +
                             (remaining > 0 ? " (these need manual attention)." : "; Unity should no longer warn about them."),
                modifications: null);

            SetStatus($"Re-saved {resaved} asset(s) that Unity reported as outdated.");
        }

        #endregion

        #region Result rendering

        private void SetIssues(Module module, int issues)
        {
            module.Issues = issues;
            DrawBadge(module);

            var report = ReportOf(module);
            report.issues = issues;
            report.status = issues < 0 ? "not-scanned" : issues == 0 ? "clean" : "issues";
            if (issues == 0) report.fixAvailable = false;
            CleanupState.instance.Persist(module.Id);

            RefreshHealth();
        }

        private static void DrawBadge(Module module)
        {
            var issues = module.Issues;
            string text;
            string style;
            if (issues < 0)
            {
                text = "Not scanned";
                style = "badge-info";
            }
            else if (issues == 0)
            {
                text = module.CleanText;
                style = "badge-pass";
            }
            else
            {
                text = $"{issues} issue(s)";
                style = "badge-warning";
            }

            module.Badge.text = text;
            module.Badge.RemoveFromClassList("badge-info");
            module.Badge.RemoveFromClassList("badge-pass");
            module.Badge.RemoveFromClassList("badge-warning");
            module.Badge.AddToClassList(style);
        }

        private void RefreshHealth()
        {
            if (_healthLabel == null) return;

            var modules = Modules;
            var scanned = 0;
            var withIssues = 0;
            var totalIssues = 0;

            foreach (var module in modules)
            {
                if (module.Issues < 0) continue;

                scanned++;
                if (module.Issues > 0)
                {
                    withIssues++;
                    totalIssues += module.Issues;
                }
            }

            RebuildSuggestions(modules);
            RefreshGroupTitles();

            _healthLabel.text = scanned == 0
                ? "Nothing scanned yet. Click 'Scan Everything' to check the whole project."
                : withIssues == 0
                    ? $"{scanned} module(s) scanned: no issues found."
                    : $"{scanned} module(s) scanned: {totalIssues} issue(s) in {withIssues} module(s).";
        }

        // "Scenes & Prefabs - 3 issue(s) in 2 check(s)" on each collapsible group.
        private void RefreshGroupTitles()
        {
            foreach (var pair in _groups)
            {
                var inGroup = Modules.Where(m => m.Info.Group == pair.Key && m.Badge != null).ToList();
                var issues = inGroup.Where(m => m.Issues > 0).Sum(m => m.Issues);
                var withIssues = inGroup.Count(m => m.Issues > 0);
                var unscanned = inGroup.Count(m => m.Issues < 0);

                var suffix = issues > 0 ? $"  -  {issues} issue(s) in {withIssues} check(s)"
                    : unscanned == inGroup.Count ? "  -  not scanned"
                    : unscanned > 0 ? $"  -  clean so far ({unscanned} not scanned)"
                    : "  -  all clean";
                pair.Value.text = pair.Key + suffix;
            }
        }

        // One line per module that has issues, with a button for its recommended fix.
        private void RebuildSuggestions(Module[] modules)
        {
            if (_suggestionsBox == null) return;

            _suggestionsBox.Clear();
            var any = false;

            foreach (var module in modules)
            {
                if (module.Issues <= 0) continue;

                string label = module.FixLabel;
                Action click;

                if (module == _findings)
                {
                    var fixable = FixableFindingAssets();
                    if (fixable == 0) continue;

                    label = $"Re-save {fixable} asset(s) Unity complained about";
                    click = ConfirmAndFixFindings;
                }
                else
                {
                    var report = CleanupState.instance.Find(module.Id);
                    if (report != null && !report.fixAvailable && module.LiveCustomFix == null && module.LiveFix == null) continue;

                    click = FixClick(module);
                    if (click == null) continue;
                }

                if (!any)
                {
                    var heading = new Label("Suggested next steps");
                    heading.AddToClassList("suggestion-heading");
                    _suggestionsBox.Add(heading);
                    any = true;
                }

                var row = new VisualElement();
                row.AddToClassList("suggestion-row");

                var text = new Label($"{module.Title}: {module.Issues} issue(s)  -  {label}");
                text.AddToClassList("suggestion-text");
                row.Add(text);

                row.Add(UnityUtilsUIStyle.CreateButton("Fix", "btn-primary", click));
                _suggestionsBox.Add(row);
            }

            _suggestionsBox.style.display = any ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static List<CleanupModificationRecord> Merge(List<CleanupModificationRecord> first, List<CleanupModificationRecord> second)
        {
            var all = new List<CleanupModificationRecord>();
            if (first != null) all.AddRange(first);
            if (second != null) all.AddRange(second);
            return all;
        }

        private void RenderScanResults(
            Module module,
            int issueCount,
            string successMsg,
            string diagTitle,
            string diagDesc,
            string recDesc,
            string fixBtnText,
            Func<CleanupProgress, IEnumerator> fixRoutine,
            string fixTitle,
            List<CleanupIssueItem> items,
            Action customFix = null)
        {
            var report = ReportOf(module);
            report.issues = issueCount;
            report.status = issueCount == 0 ? "clean" : "issues";
            report.successMessage = successMsg;
            report.diagnosis = diagTitle;
            report.details = diagDesc;
            report.recommendation = recDesc;
            report.scannedUtc = CleanupState.Now();
            report.fixLabel = fixBtnText;
            report.fixAvailable = issueCount > 0 && module.UnattendedFix != null && !string.IsNullOrEmpty(fixBtnText);
            report.optIn = module.Info.OptIn;
            report.optInReason = module.Info.OptInReason;
            report.items = items != null ? new List<CleanupIssueItem>(items) : new List<CleanupIssueItem>();
            report.hasFixResult = false;
            report.modifications = new List<CleanupModificationRecord>();
            CleanupState.instance.Persist(module.Id);

            module.ScannedThisSession = true;
            module.LiveFix = fixRoutine;
            module.LiveFixTitle = fixTitle;
            module.LiveCustomFix = customFix;

            DrawScanResults(module, report);
        }

        private void DrawScanResults(Module module, CheckReport report)
        {
            var panel = module.Results;
            panel.Clear();
            panel.style.display = DisplayStyle.Flex;

            if (report.issues == 0)
            {
                var successBox = new VisualElement();
                successBox.AddToClassList("clean-success-banner");

                var successLabel = UnityUtilsUIStyle.CreateIconLabel($"✓ {report.successMessage}");
                successLabel.AddToClassList("clean-success-text");
                successBox.Add(successLabel);

                panel.Add(successBox);
                return;
            }

            // Recommended solution
            var solutionBox = new VisualElement();
            solutionBox.AddToClassList("solution-banner");

            var solTitle = UnityUtilsUIStyle.CreateIconLabel($"💡 {report.diagnosis} ({report.issues} found)");
            solTitle.AddToClassList("solution-title");
            solutionBox.Add(solTitle);

            var solDesc = new Label($"{report.details}\n\n{report.recommendation}");
            solDesc.AddToClassList("solution-desc");
            solutionBox.Add(solDesc);

            if (report.fixAvailable || module.LiveCustomFix != null || module.LiveFix != null)
            {
                var click = FixClick(module);
                if (click != null && !string.IsNullOrEmpty(report.fixLabel))
                {
                    var actionRow = new VisualElement();
                    actionRow.AddToClassList("solution-action-row");

                    var fixBtn = UnityUtilsUIStyle.CreateButton(report.fixLabel, "btn-primary", click);
                    fixBtn.style.alignSelf = Align.FlexStart;
                    actionRow.Add(fixBtn);

                    solutionBox.Add(actionRow);
                }
            }

            panel.Add(solutionBox);

            // Affected assets, each with a button that selects it in the Project window
            var items = report.items;
            if (items == null || items.Count == 0) return;

            var listContainer = new ScrollView();
            listContainer.AddToClassList("items-list-container");

            foreach (var item in items)
            {
                var row = new VisualElement();
                row.AddToClassList("item-row");

                var content = new VisualElement();
                content.AddToClassList("item-content");

                var kind = item.IsScene ? "[Scene] " : item.IsPrefab ? "[Prefab] " : string.Empty;
                var pathLabel = new Label(kind + item.AssetPath);
                pathLabel.AddToClassList("item-path");

                var descLabel = new Label(item.Description);
                descLabel.AddToClassList("item-desc");
                if (item.NeedsReview) descLabel.style.color = new Color(0.95f, 0.75f, 0.3f);

                content.Add(pathLabel);
                content.Add(descLabel);
                row.Add(content);

                var assetPath = item.AssetPath;
                if (!string.IsNullOrEmpty(item.ObjectPath))
                {
                    var objectPath = item.ObjectPath;
                    var isScene = item.IsScene;
                    var selectBtn = new Button(() => MissingScriptLocator.Select(assetPath, objectPath, isScene)) { text = "Select GO" };
                    selectBtn.tooltip = "Open the " + (isScene ? "scene" : "prefab") + ", then select, ping and frame this GameObject.";
                    selectBtn.AddToClassList("btn-ping");
                    row.Add(selectBtn);
                }

                var pingBtn = new Button(() => CleanupAssetUtility.PingAsset(assetPath));
                pingBtn.text = "Show in Project";
                pingBtn.AddToClassList("btn-ping");
                row.Add(pingBtn);

                if (item.Category == "Unused texture")
                {
                    var deepBtn = new Button(() => DeepCheckTexture(assetPath)) { text = "Deep check" };
                    deepBtn.tooltip = "Slow, thorough search: reverse dependencies of every asset (packages too), the GUID in any text file, and the file name in scripts and data files.";
                    deepBtn.AddToClassList("btn-ping");
                    row.Add(deepBtn);
                }

                if (!string.IsNullOrEmpty(item.IgnoreScope))
                {
                    var scope = item.IgnoreScope;
                    var ignoreBtn = new Button(() => IgnorePath(module, scope, assetPath, false)) { text = "Ignore" };
                    ignoreBtn.tooltip = "Never list this again (saved in ProjectSettings/WagenheimerCleanupIgnore.txt).";
                    ignoreBtn.AddToClassList("btn-ping");
                    row.Add(ignoreBtn);

                    var folder = System.IO.Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
                    if (!string.IsNullOrEmpty(folder) && folder != "Assets")
                    {
                        var ignoreFolderBtn = new Button(() => IgnorePath(module, scope, folder, true)) { text = "Ignore folder" };
                        ignoreFolderBtn.tooltip = "Ignore every item under " + folder + " (for example a folder packed by a Sprite Atlas).";
                        ignoreFolderBtn.AddToClassList("btn-ping");
                        row.Add(ignoreFolderBtn);
                    }
                }

                listContainer.Add(row);
            }

            panel.Add(listContainer);
        }

        // The fix behind a result's button: what the live scan offered, or, for a result restored from an earlier
        // session, the check's registered fix (scanning again first when the fix needs the scan's data).
        private Action FixClick(Module module)
        {
            if (module.LiveCustomFix != null) return module.LiveCustomFix;
            if (module.LiveFix != null) return () => StartTask(module.LiveFixTitle ?? module.FixTitle ?? module.Title, module.LiveFix);

            if (module.FixNeedsScanData && !module.ScannedThisSession && module.ScanRoutine != null)
                return () =>
                {
                    SetStatus($"{module.Title}: scanning again first (Unity reloaded since the last scan). Click the fix again when it ends.");
                    StartTask("Checking " + module.Title + " again", module.ScanRoutine);
                };

            if (module.FixAction != null) return module.FixAction;
            if (module.FixRoutine != null) return () => StartTask(module.FixTitle ?? module.Title, module.FixRoutine);
            return null;
        }

        private static void DeepCheckTexture(string texturePath)
        {
            var found = ProjectBloatAudit.FindReferences(texturePath);
            if (found.Count == 0)
            {
                Debug.Log($"[Cleanup] Deep check: no reference to {texturePath} found anywhere.");
                EditorUtility.DisplayDialog("Deep check",
                    $"No reference to {System.IO.Path.GetFileName(texturePath)} was found in any asset, package, setting, script or data file.\n\n" +
                    "It is safe to move to the backup folder (it can still be restored from there).", "OK");
                return;
            }

            var report = string.Join("\n", found);
            Debug.Log($"[Cleanup] Deep check: {found.Count} reference(s) to {texturePath}:\n{report}");
            EditorUtility.DisplayDialog("Deep check",
                $"{found.Count} reference(s) to {System.IO.Path.GetFileName(texturePath)} found (full list in the Console):\n\n" +
                string.Join("\n", found.Take(12)) + (found.Count > 12 ? $"\n… +{found.Count - 12} more" : string.Empty) +
                "\n\nKeep this texture, or check whether those references are dead too.", "OK");
        }

        private void RenderDiffCard(
            Module module,
            string title,
            int beforeCount,
            int afterCount,
            string benefitDesc,
            List<CleanupModificationRecord> modifications)
        {
            var report = ReportOf(module);
            report.hasFixResult = true;
            report.fixTitle = title != null && title.StartsWith("✓ ", StringComparison.Ordinal) ? title.Substring(2) : title;
            report.fixBefore = beforeCount;
            report.fixAfter = afterCount;
            report.fixSummary = benefitDesc;
            report.fixedUtc = CleanupState.Now();
            report.modifications = modifications != null ? new List<CleanupModificationRecord>(modifications) : new List<CleanupModificationRecord>();
            report.status = "stale"; // the count above is an estimate: scan again to confirm
            CleanupState.instance.Persist(module.Id);

            DrawDiffCard(module, report);
        }

        private static void DrawDiffCard(Module module, CheckReport report)
        {
            var panel = module.Results;
            panel.Clear();
            panel.style.display = DisplayStyle.Flex;

            var diffCard = new VisualElement();
            diffCard.AddToClassList("diff-card");

            var header = new VisualElement();
            header.AddToClassList("diff-header");

            var titleLabel = new Label(report.fixTitle);
            titleLabel.AddToClassList("diff-title");

            var badge = new Label(report.fixBefore > 0 ? $"{report.fixBefore} -> {report.fixAfter} remaining" : "Fully optimized");
            badge.AddToClassList("diff-stat-badge");

            header.Add(titleLabel);
            header.Add(badge);
            diffCard.Add(header);

            var desc = new Label(report.fixSummary + "\nScan again to confirm the result.");
            desc.AddToClassList("diff-desc");
            diffCard.Add(desc);

            var modifications = report.modifications;
            if (modifications != null && modifications.Count > 0)
            {
                var list = new ScrollView();
                list.AddToClassList("diff-list");

                foreach (var mod in modifications)
                {
                    var item = new Label($"• {mod.AssetPath} -> {mod.ActionTaken}");
                    item.AddToClassList("diff-item");
                    list.Add(item);
                }

                diffCard.Add(list);
            }

            panel.Add(diffCard);
        }

        private void SetStatus(string message)
        {
            Debug.Log($"[CleanupSuite] {message}");

            if (_statusLabel != null)
                _statusLabel.text = message;
        }

        #endregion
    }
}
