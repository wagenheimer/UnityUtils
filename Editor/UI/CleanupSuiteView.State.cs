using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    // Cleanup tab: saved results (CleanupState), scanning / fixing a list of checks (shared by the buttons,
    // Fix All and agents through CleanupSuite), and the Legacy Safe Area check.
    public partial class CleanupSuiteView
    {
        private Module[] _modules;

        /// <summary>Every check, in catalog order.</summary>
        private Module[] Modules => _modules ?? (_modules = new[]
        {
            _findings, _audio, _scripts, _tmp, _anim, _safeArea, _iap, _upgrade, _oldAssets, _materials, _legacy,
            _samples, _textures, _size, _urp, _pool, _slim, _code
        }.OrderBy(m => IndexOf(m.Id)).ToArray());

        private static int IndexOf(string id)
        {
            for (var i = 0; i < CleanupChecks.All.Count; i++)
                if (CleanupChecks.All[i].Id == id)
                    return i;
            return int.MaxValue;
        }

        private Module ModuleOf(string id) => Modules.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

        private static CheckReport ReportOf(Module module)
        {
            return CleanupState.instance.GetOrAdd(module.Id, module.Title, module.Info.Group);
        }

        #region Restore

        // Shows the results saved before the window was rebuilt, a domain reload, or an Editor restart. Fixes that
        // need the scan's data scan again first (see FixClick / FixChecksRoutine).
        private void RestoreFromState()
        {
            var state = CleanupState.instance;
            foreach (var module in Modules)
            {
                var report = state.Find(module.Id);
                if (report == null || report.issues < 0) continue;

                module.Issues = report.issues;
                DrawBadge(module);

                if (report.hasFixResult) DrawDiffCard(module, report);
                else DrawScanResults(module, report);
            }

            // Groups with problems (or never scanned) open; clean ones stay collapsed.
            foreach (var pair in _groups)
            {
                var inGroup = Modules.Where(m => m.Info.Group == pair.Key && m.Badge != null).ToList();
                pair.Value.value = inGroup.Count == 0 || inGroup.Any(m => m.Issues != 0);
            }

            RefreshHealth();
        }

        #endregion

        #region Scan / fix a list of checks

        /// <summary>
        /// Scans the given checks (null or empty = all). The checks that open every scene and prefab share ONE pass,
        /// so each scene is opened once instead of once per check.
        /// </summary>
        internal IEnumerator ScanChecksRoutine(CleanupProgress p, IList<string> ids)
        {
            var selected = Select(ids).Where(m => m.ScanRoutine != null).ToList();

            // Two checks can share one scan (2DxFX URP + Slim): run it once.
            var routines = new List<KeyValuePair<Module, Func<CleanupProgress, IEnumerator>>>();
            foreach (var module in selected)
                if (routines.All(r => !r.Value.Equals(module.ScanRoutine)))
                    routines.Add(new KeyValuePair<Module, Func<CleanupProgress, IEnumerator>>(module, module.ScanRoutine));

            var sweeps = routines.Where(r => r.Key.Info.SceneSweep).ToList();
            var others = routines.Where(r => !r.Key.Info.SceneSweep).ToList();

            // One stage per check, one for the shared pass, one for the assets the missing-script scan reads.
            p.EnsureStageCount(others.Count + (sweeps.Count > 0 ? 1 : 0) + (sweeps.Any(r => r.Key == _scripts) ? 1 : 0));

            var sweepsDone = false;
            foreach (var entry in routines)
            {
                if (p.CancelRequested) yield break;

                if (!entry.Key.Info.SceneSweep)
                {
                    yield return entry.Value(p);
                    continue;
                }

                if (sweepsDone) continue;
                sweepsDone = true;

                if (sweeps.Count == 1)
                    yield return sweeps[0].Value(p);
                else
                    yield return ProjectSweep.RunGrouped(p, "Checking scenes and prefabs (" +
                                                            string.Join(", ", sweeps.Select(s => s.Key.Title)) + ")",
                        sweeps.Select(s => s.Value).ToList());
            }

            if (!p.CancelRequested && (ids == null || ids.Count == 0 || ids.Contains(_findings.Id)))
                RefreshFindings();
        }

        /// <summary>
        /// Applies the fixes of the given checks, without confirmation dialogs (the caller asked once). A check never
        /// scanned, or whose scan data was lost in a reload, is scanned first; a check without issues is skipped.
        /// The fixes that sweep scenes share one pass; code and package changes run last (they recompile).
        /// </summary>
        internal IEnumerator FixChecksRoutine(CleanupProgress p, IList<string> ids)
        {
            var plan = BuildFixPlan(ids, includeOptIn: true);
            p.EnsureStageCount(Math.Max(1, plan.Count * 2));

            var grouped = plan.Where(m => m.Info.SceneSweep && m.Issues > 0).ToList();
            if (grouped.Count > 1)
            {
                yield return ProjectSweep.RunGrouped(p, "Fixing scenes and prefabs (" + string.Join(", ", grouped.Select(m => m.Title)) + ")",
                    grouped.Select(m => (Func<CleanupProgress, IEnumerator>)m.UnattendedFix).ToList());
                if (p.CancelRequested) yield break;
            }
            else
            {
                grouped.Clear();
            }

            foreach (var module in plan)
            {
                if (p.CancelRequested) yield break;
                if (grouped.Contains(module)) continue;
                yield return FixOne(p, module);
            }

            if (!p.CancelRequested)
                SetStatus($"Fixes applied: {string.Join(", ", plan.Select(m => m.Title))}. Scan again to confirm.");
        }

        private IEnumerator FixOne(CleanupProgress p, Module module)
        {
            // Unattended opt-in fixes move, delete or rewrite files: always decide from a scan made right now.
            var needsScan = module.Issues < 0 || (module.FixNeedsScanData && !module.ScannedThisSession) ||
                            (!CleanupRunner.Interactive && module.Info.OptIn);
            if (needsScan && module.ScanRoutine != null)
            {
                yield return module.ScanRoutine(p);
                if (p.CancelRequested) yield break;
            }

            if (module == _findings)
            {
                if (FixableFindingAssets() == 0) yield break;
            }
            else if (module.Issues <= 0)
            {
                yield break;
            }

            // This session's scan said there is nothing it can apply (manual items only, blocked migration...).
            var report = CleanupState.instance.Find(module.Id);
            if (module != _findings && module.ScannedThisSession && report != null && !report.fixAvailable)
            {
                SetStatus($"{module.Title}: nothing can be fixed automatically (see the report).");
                yield break;
            }

            yield return module.UnattendedFix(p);
        }

        /// <summary>Checks among <paramref name="ids"/> that have a fix and are not known to be clean, in run order.</summary>
        private List<Module> BuildFixPlan(IEnumerable<string> ids, bool includeOptIn)
        {
            var wanted = ids?.ToList();
            return Modules
                .Where(m => wanted == null || wanted.Count == 0 || wanted.Contains(m.Id, StringComparer.OrdinalIgnoreCase))
                .Where(m => m.UnattendedFix != null && m.Info.Fixable && (includeOptIn || !m.Info.OptIn))
                .Where(m => m.Issues != 0 || (m == _findings && FixableFindingAssets() > 0))
                .OrderBy(FixOrder)
                .ToList();
        }

        // Code rewrites, the pool migration and package changes recompile or re-resolve: last, so the other fixes
        // are not interrupted by the reload that follows the task.
        private int FixOrder(Module module)
        {
            if (module == _upgrade) return 3;
            if (module == _code || module == _pool) return 2;
            return 1;
        }

        private IEnumerable<Module> Select(IList<string> ids)
        {
            if (ids == null || ids.Count == 0) return Modules;
            return Modules.Where(m => ids.Contains(m.Id, StringComparer.OrdinalIgnoreCase));
        }

        #endregion

        #region Legacy Safe Area

        private IEnumerator SafeAreaScanRoutine(CleanupProgress p)
        {
            p.NextStage("Looking for old safe-area components", 1);
            p.SetDetail("Reading scenes, prefabs and scripts...");
            yield return null;

            var detection = SafeAreaMigration.Detect();
            p.Advance("Done");

            // The dry run says, component by component, what would be converted and what needs a person.
            var preview = detection.NativeAvailable && detection.ComponentCount > 0
                ? SafeAreaMigration.Migrate(detection, dryRun: true, interactive: false)
                : null;

            ApplySafeAreaResult(detection, preview);
        }

        private void ConfirmAndMigrateSafeArea()
        {
            if (_safeAreaDetection == null)
            {
                StartTask("Scanning safe-area components", SafeAreaScanRoutine);
                SetStatus("Legacy Safe Area: scanning first; click the fix again when it ends.");
                return;
            }

            if (!_safeAreaDetection.NativeAvailable || _safeAreaDetection.ComponentCount == 0)
            {
                SetStatus("Legacy Safe Area: " + _safeAreaDetection.Summary);
                return;
            }

            var preview = SafeAreaMigration.Migrate(_safeAreaDetection, dryRun: true, interactive: false);
            if (!EditorUtility.DisplayDialog("Switch to Unity Safe Area",
                    $"{_safeAreaDetection.Summary}\n\n{preview.Summary}\n\nScenes and prefabs that change are copied to " +
                    $"{SafeAreaMigration.BackupRoot} first. Components that do not map exactly stay as they are and are listed. " +
                    "Commit first, and check the UI in the Device Simulator afterwards.",
                    "Switch", "Cancel"))
                return;

            StartTask("Switching to Unity Safe Area", SafeAreaFixRoutine);
        }

        private IEnumerator SafeAreaFixRoutine(CleanupProgress p)
        {
            p.NextStage("Switching to Unity Safe Area", 1);
            p.SetDetail("Converting components (scenes and prefabs are backed up first)...");
            yield return null;

            // Always a fresh detection: files (and code using the old types) may have changed since the scan.
            var detection = SafeAreaMigration.Detect();
            var result = SafeAreaMigration.Migrate(detection, dryRun: false, interactive: CleanupRunner.Interactive);
            p.Advance("Done");

            ApplySafeAreaResult(detection, result);
            SetStatus(result.Summary);

            if (result.Errors.Count > 0)
            {
                // The task (and a CLI/batch run) must end as failed, not as a fix that worked.
                p.Failed = true;
                UnityEngine.Debug.LogError("[UnityUtils/SafeArea] Migration errors:\n" + string.Join("\n", result.Errors));
            }
        }

        /// <summary>Shows a Safe Area scan (dry run, or no result) or migration, and saves it for the report.</summary>
        internal void ApplySafeAreaResult(SafeAreaMigration.Detection detection, SafeAreaMigration.Result result)
        {
            if (result != null && !result.DryRun && result.Converted.Count == 0 && result.Errors.Count > 0)
            {
                // Nothing changed (unsaved scenes, uGUI without Safe Area, an asset that failed): keep the scan's
                // count and show the errors instead of a result card.
                _safeAreaDetection = detection;
                var unchanged = detection.ComponentCount + detection.ManualOnly.Count;
                SetIssues(_safeArea, unchanged);
                RenderScanResults(_safeArea, unchanged, string.Empty, "Safe Area Migration Failed",
                    "Nothing was converted: " + string.Join(" ", result.Errors),
                    "Fix the error above and run the switch again.",
                    "Switch to Unity Safe Area", null, null, SafeAreaItems(detection, null), ConfirmAndMigrateSafeArea);
                return;
            }

            if (result != null && !result.DryRun)
            {
                var before = detection.ComponentCount + detection.ManualOnly.Count;
                var after = result.Skipped.Count + detection.ManualOnly.Count + result.Errors.Count;
                _safeAreaDetection = null; // the scene/prefab files changed: scan again before another fix
                SetIssues(_safeArea, after);
                RenderDiffCard(_safeArea, result.Errors.Count == 0 ? "Switched to Unity Safe Area" : "Safe Area Migration Needs Attention",
                    before, after,
                    result.Summary + " Check every converted screen in the Device Simulator (notch, both orientations)." +
                    (after > 0 ? " Left as they were: " + string.Join("; ", result.Skipped.Select(u => $"{u.AssetPath} > {u.ObjectPath}: {u.Problem}")
                        .Concat(result.Errors).Concat(detection.ManualOnly).Take(20)) : string.Empty),
                    result.Modifications);
                return;
            }

            _safeAreaDetection = detection;
            var items = SafeAreaItems(detection, result);
            var convertible = result?.Converted.Count ?? 0;
            var issues = detection.ComponentCount + detection.ManualOnly.Count;

            SetIssues(_safeArea, issues);
            RenderScanResults(_safeArea, issues,
                "No old safe-area component: the project already uses Unity's Safe Area, or none at all.",
                "Old Safe-Area Components",
                detection.Summary +
                (result != null ? $" {convertible} convert exactly to Unity's Safe Area; {result.Skipped.Count} need a manual change (see each item)." : string.Empty) +
                (detection.CodeReferences.Count > 0 ? $" Scripts that use the old types: {string.Join(", ", detection.CodeReferences.Take(8))}." : string.Empty),
                detection.NativeAvailable
                    ? "Recommendation: switch the exact matches now (scenes and prefabs are backed up to " + SafeAreaMigration.BackupRoot +
                      "), then fix the listed ones by hand and check the UI in the Device Simulator. The old packs can be deleted once nothing uses them."
                    : "Update the project to Unity 6.6+ (uGUI 2.6+) first: Unity's Safe Area does not exist before that.",
                detection.NativeAvailable && convertible > 0 ? "Switch to Unity Safe Area" : null,
                null, null, items,
                detection.NativeAvailable && convertible > 0 ? (Action)ConfirmAndMigrateSafeArea : null);
        }

        private static List<CleanupIssueItem> SafeAreaItems(SafeAreaMigration.Detection detection, SafeAreaMigration.Result result)
        {
            var items = new List<CleanupIssueItem>();
            if (result != null)
            {
                foreach (var usage in result.Converted)
                    items.Add(SafeAreaItem(usage, "Converts to Unity's Safe Area: " + usage.Plan, false));
                foreach (var usage in result.Skipped)
                    items.Add(SafeAreaItem(usage, "Manual: " + usage.Problem, true));
                foreach (var error in result.Errors)
                    items.Add(new CleanupIssueItem { AssetPath = error, Description = "Error", Category = "Safe Area", NeedsReview = true, Count = 1 });
            }
            else
            {
                foreach (var pair in detection.ComponentsPerAsset)
                    items.Add(new CleanupIssueItem
                    {
                        AssetPath = pair.Key,
                        TargetName = System.IO.Path.GetFileName(pair.Key),
                        Description = $"{pair.Value} old safe-area component(s)",
                        Category = "Safe Area",
                        IsScene = pair.Key.EndsWith(".unity", StringComparison.OrdinalIgnoreCase),
                        IsPrefab = pair.Key.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase),
                        Count = pair.Value
                    });
            }

            foreach (var manual in detection.ManualOnly)
                items.Add(new CleanupIssueItem { AssetPath = manual.Split(':')[0], Description = manual, Category = "Safe Area", NeedsReview = true, Count = 1 });
            return items;
        }

        private static CleanupIssueItem SafeAreaItem(SafeAreaMigration.Usage usage, string description, bool review)
        {
            var isScene = usage.AssetPath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
            return new CleanupIssueItem
            {
                AssetPath = usage.AssetPath,
                TargetName = usage.ObjectPath,
                ObjectPath = usage.IndexPath, // what "Select GO" (MissingScriptLocator) understands
                Description = $"{usage.ObjectPath} ({usage.Kind}): {description}",
                Category = "Safe Area",
                IsScene = isScene,
                IsPrefab = !isScene,
                NeedsReview = review,
                Count = 1
            };
        }

        #endregion
    }
}
