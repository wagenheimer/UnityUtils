using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    // Cleanup tab: the scan routine of every check (results go through SetIssues / RenderScanResults).
    public partial class CleanupSuiteView
    {
        #region Scan tasks

        private void StartFullScan()
        {
            StartTask("Scanning the whole project", FullScanRoutine);
        }

        private IEnumerator FullScanRoutine(CleanupProgress p)
        {
            yield return ScanChecksRoutine(p, null);
            if (!p.CancelRequested)
                SetStatus("Full project audit complete. Review the badge on each card, then use its fix button.");
        }

        private IEnumerator AudioScanRoutine(CleanupProgress p)
        {
            var scan = default(AudioListenerCleaner.ScanResult);
            yield return AudioListenerCleaner.ScanProjectRoutine(p, r => scan = r);
            if (p.CancelRequested) yield break;

            SetIssues(_audio, scan.DuplicateCount);

            RenderScanResults(
                _audio,
                issueCount: scan.DuplicateCount,
                successMsg: "No duplicate AudioListeners found. Your scenes and prefabs have clean audio!",
                diagTitle: "Multiple AudioListeners Detected",
                diagDesc: $"Found {scan.DuplicateCount} duplicate AudioListener(s) in {scan.AffectedScenesCount} scene(s) and {scan.AffectedPrefabsCount} prefab(s). Having more than one listener in a scene causes recurring console warnings and splits audio spatialization.",
                recDesc: "Recommendation: Keep only the main AudioListener (in the bootstrap scene / main camera) and remove the duplicates from the other scenes and prefabs.",
                fixBtnText: "Fix Now (Remove Duplicates)",
                fixRoutine: AudioFixRoutine,
                fixTitle: "Removing duplicate AudioListeners",
                items: scan.Items);

            SetStatus($"Audio scan: {scan.DuplicateCount} duplicate AudioListener(s) in {scan.AffectedScenesCount} scene(s) and {scan.AffectedPrefabsCount} prefab(s).");
        }

        private IEnumerator ScriptsScanRoutine(CleanupProgress p)
        {
            var scan = default(MissingScriptCleaner.ScanResult);
            yield return MissingScriptCleaner.ScanProjectRoutine(p, r => scan = r);
            if (p.CancelRequested) yield break;

            SetIssues(_scripts, scan.MissingScriptCount);

            RenderScanResults(
                _scripts,
                issueCount: scan.MissingScriptCount,
                successMsg: "No missing scripts found. All MonoBehaviour components are intact!",
                diagTitle: "Components With Missing Scripts Detected",
                diagDesc: $"Found {scan.MissingScriptCount} missing script(s) in {scan.AffectedScenesCount} scene(s), {scan.AffectedPrefabsCount} prefab(s) and {scan.AffectedAssetsCount} other asset(s) (ScriptableObjects, Animator/Timeline sub-assets, Preloaded Assets). Missing scripts break references, slow down deserialization and produce persistent 'The referenced script on this Behaviour is missing!' warnings; the ones on assets show up at runtime as \"Game Object '<null>'\".",
                recDesc: "Recommendation: Remove the orphaned entries of corrupted or uninstalled MonoBehaviours to clean up serialization.",
                fixBtnText: "Remove All Missing Scripts",
                fixRoutine: ScriptsFixRoutine,
                fixTitle: "Removing missing scripts",
                items: scan.Items);

            SetStatus($"Missing scripts scan: {scan.MissingScriptCount} missing script(s) in {scan.AffectedScenesCount} scene(s), {scan.AffectedPrefabsCount} prefab(s) and {scan.AffectedAssetsCount} other asset(s).");
        }

        private IEnumerator TmpScanRoutine(CleanupProgress p)
        {
            var rScan = default(TMPCanvasRendererCleaner.ScanResult);
            var cScan = default(TMPTextContainerCleaner.ScanResult);

            // Both sweeps share one pass over the scenes and prefabs.
            yield return ProjectSweep.RunGrouped(p, "Scanning TextMesh Pro components", new Func<CleanupProgress, IEnumerator>[]
            {
                pr => TMPCanvasRendererCleaner.ScanProjectRoutine(pr, r => rScan = r),
                pr => TMPTextContainerCleaner.ScanProjectRoutine(pr, r => cScan = r)
            });
            if (p.CancelRequested) yield break;

            // Unity re-creates components a script requires (RequireComponent) every time it loads an object
            // that lacks them: the warnings were captured while scanning, so they count here too.
            var missingRequired = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(ConsoleFindings.All,
                f => f.Kind == ConsoleFindingKind.MissingComponentCreated && !string.IsNullOrEmpty(f.AssetPath)));

            var total = rScan.RedundantRendererCount + cScan.ObsoleteContainerCount + missingRequired.Count;
            SetIssues(_tmp, total);

            var combinedItems = new List<CleanupIssueItem>();
            if (rScan.Items != null) combinedItems.AddRange(rScan.Items);
            if (cScan.Items != null) combinedItems.AddRange(cScan.Items);
            foreach (var finding in missingRequired)
            {
                combinedItems.Add(new CleanupIssueItem
                {
                    AssetPath = finding.AssetPath,
                    TargetName = System.IO.Path.GetFileNameWithoutExtension(finding.AssetPath),
                    Description = finding.Message,
                    Category = "Missing required component",
                    IsScene = finding.AssetPath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase),
                    IsPrefab = finding.AssetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase),
                    Count = 1
                });
            }

            RenderScanResults(
                _tmp,
                issueCount: total,
                successMsg: "No redundant TextMeshPro components found. Your 3D and UI texts are clean!",
                diagTitle: "Redundant / Obsolete TextMeshPro Components",
                diagDesc: $"Detected {rScan.RedundantRendererCount} unnecessary CanvasRenderer(s) on world-space texts and {cScan.ObsoleteContainerCount} legacy TextContainer(s) and {missingRequired.Count} asset(s) with a required component Unity re-creates on every load (for example CanvasGroup on Dialog). World-space TextMeshPro does not need a CanvasRenderer (it logs runtime warnings) and TextContainer is obsolete in current versions.",
                recDesc: "Recommendation: Safely remove the redundant CanvasRenderers and legacy TextContainers, and re-save assets so missing required components are stored.",
                fixBtnText: "Fix All TMP Redundancies",
                fixRoutine: TmpFixAllRoutine,
                fixTitle: "Fixing TextMesh Pro redundancies",
                items: combinedItems);

            SetStatus($"TMP scan: {rScan.RedundantRendererCount} redundant CanvasRenderer(s), {cScan.ObsoleteContainerCount} obsolete TextContainer(s), {missingRequired.Count} asset(s) missing a required component.");
        }

        private IEnumerator AnimScanRoutine(CleanupProgress p)
        {
            p.NextStage("Reading Animator controllers", 1);
            p.SetDetail("Looking through all Animator controllers...");
            yield return null; // Let the progress panel paint before the (synchronous) scan starts.

            var scan = AnimatorTransitionCleaner.ScanProject();
            p.Advance("Done");
            SetIssues(_anim, scan.InvalidTransitionCount);

            RenderScanResults(
                _anim,
                issueCount: scan.InvalidTransitionCount,
                successMsg: "All Animator Controller transitions are valid and healthy!",
                diagTitle: "Animator Transitions Without Condition or Exit Time",
                diagDesc: $"Found {scan.InvalidTransitionCount} invalid Animator transition(s) in {scan.AffectedControllersCount} controller(s). AnyState transitions with no Exit Time and no condition are never fired by the animation engine and spam the console with warnings.",
                recDesc: "Recommendation: Enable 'Has Exit Time' with exitTime = 1.0 so the transition plays normally after the animation ends.",
                fixBtnText: "Enable Exit Time (Recommended)",
                fixRoutine: pr => AnimFixRoutine(pr, AnimatorTransitionCleaner.FixMode.EnableExitTime),
                fixTitle: "Enabling Exit Time",
                items: scan.Items);

            SetStatus($"Animator scan: {scan.InvalidTransitionCount} invalid transition(s) in {scan.AffectedControllersCount} controller(s).");
        }

        private IEnumerator LegacyScanRoutine(CleanupProgress p)
        {
            p.NextStage("Reading plugin metadata", 1);
            p.SetDetail("Checking the .meta file of every plugin...");
            yield return null;

            var scan = LegacyComponentCleaner.ScanProject();
            p.Advance("Done");
            SetIssues(_legacy, scan.LegacyPluginCount);

            RenderScanResults(
                _legacy,
                issueCount: scan.LegacyPluginCount,
                successMsg: "All plugin metadata is on version 2 (modern) and the project is up to date!",
                diagTitle: "Plugin Metadata on Legacy Version (Version 1)",
                diagDesc: $"Found {scan.LegacyPluginCount} legacy plugin .meta file(s) where PluginImporter is on version 1. Unity 6 requires version 2 and warns on every compile: 'contains a PluginImporter object at version 1, below the supported minimum (2)'.",
                recDesc: "Recommendation: Re-save the legacy plugin importers to raise serialization to version 2 without touching the binaries.",
                fixBtnText: "Re-save Legacy Plugin Metadata",
                fixRoutine: LegacyPluginFixRoutine,
                fixTitle: "Upgrading plugin metadata",
                items: scan.Items);

            SetStatus($"Legacy scan: {scan.LegacyPluginCount} legacy plugin meta file(s) found in the project.");
        }

        private IEnumerator PoolScanRoutine(CleanupProgress p)
        {
            p.NextStage("Looking for the legacy PoolManager", 1);
            p.SetDetail("Checking the plugin folder, scenes, prefabs and scripts...");
            yield return null; // Let the progress panel paint before the (synchronous) detection starts.

            var detection = LegacyPoolMigrator.Detect();
            p.Advance("Done");

            if (detection.Cancelled)
                yield break;

            _poolDetection = detection;
            var count = detection.HasLegacy
                ? Math.Max(1, detection.AssetPaths.Count + detection.ScriptPaths.Count + (detection.LegacyPluginPresent ? 1 : 0))
                : 0;
            SetIssues(_pool, count);

            var items = new List<CleanupIssueItem>();
            foreach (var path in detection.AssetPaths)
                items.Add(new CleanupIssueItem { AssetPath = path, TargetName = System.IO.Path.GetFileName(path), Description = "Uses the legacy SpawnPool / PreRuntimePoolItem components", Category = "PoolManager", Count = 1 });
            foreach (var path in detection.ScriptPaths)
                items.Add(new CleanupIssueItem { AssetPath = path, TargetName = System.IO.Path.GetFileName(path), Description = "Uses the legacy PathologicalGames API", Category = "PoolManager", Count = 1 });

            RenderScanResults(
                _pool,
                issueCount: count,
                successMsg: "No legacy PoolManager left: pooling already runs on UnityUtils (or the project does not pool).",
                diagTitle: "Legacy Path-o-logical PoolManager Detected",
                diagDesc: detection.Summary,
                recDesc: detection.CanRun
                    ? "Recommendation: migrate now. Components keep their serialized data, scripts switch namespace, the old plugin is removed, and every changed file is backed up under Library/UnityUtilsPoolMigrationBackup."
                    : "The new pooling scripts were not found yet: wait for the compile to finish, then scan again.",
                fixBtnText: detection.CanRun ? "Migrate PoolManager" : null,
                fixRoutine: null,
                fixTitle: null,
                items: items,
                customFix: detection.CanRun ? (Action)ConfirmAndMigratePool : null);

            SetStatus($"PoolManager scan: {count} legacy item(s).");
        }

        private void ConfirmAndMigratePool()
        {
            if (_poolDetection == null || !_poolDetection.HasLegacy || !_poolDetection.CanRun)
            {
                SetStatus("Nothing to migrate: scan first, or the legacy PoolManager is already gone.");
                return;
            }

            if (!EditorUtility.DisplayDialog("Migrate PoolManager",
                    _poolDetection.Summary + "\n\nSpawnPool components are re-pointed (data preserved), scripts switch to " +
                    "'Wagenheimer.UnityUtils.Pooling', and the legacy plugin folder is removed. Every changed file is backed up " +
                    "to Library/UnityUtilsPoolMigrationBackup first.\n\nSave your work first. Continue?",
                    "Migrate", "Cancel"))
                return;

            StartTask("Migrating PoolManager", PoolFixRoutine);
        }

        private IEnumerator PoolFixRoutine(CleanupProgress p)
        {
            p.NextStage("Migrating the legacy PoolManager", 1);
            p.SetDetail("Backing up and converting assets and scripts...");
            yield return null;

            var before = _pool.Issues;
            var result = LegacyPoolMigrator.Migrate(_poolDetection, removeLegacyPlugin: true);
            p.Advance("Done");

            if (result.Cancelled)
            {
                SetStatus("PoolManager migration cancelled.");
                yield break;
            }

            _poolDetection = null;
            SetIssues(_pool, result.Success ? 0 : Math.Max(1, result.Errors.Count));

            RenderDiffCard(
                _pool,
                title: result.Success ? "✓ PoolManager Migrated" : "PoolManager Migration Needs Attention",
                beforeCount: before,
                afterCount: _pool.Issues,
                benefitDesc: result.Summary + (result.Success ? string.Empty : " See the console for the failing files.") +
                             (string.IsNullOrEmpty(result.BackupPath) ? string.Empty : " Backup: " + result.BackupPath),
                modifications: null);

            SetStatus("PoolManager: " + result.Summary);
        }

        private IEnumerator SlimScanRoutine(CleanupProgress p)
        {
            p.NextStage("Auditing the 2DxFX pack", 1);
            p.SetDetail("Resolving which pack scripts, shaders and resources the project uses...");
            yield return null; // Let the progress panel paint before the (synchronous) audit starts.

            var audit = ThirdPartySlimAudit.Run();
            p.Advance("Done");
            _slimAudit = audit;

            SetIssues(_urp, audit.PackFound ? audit.NonUrpShaders.Count : 0);
            RenderUrp(audit);

            if (!audit.PackFound)
            {
                SetIssues(_slim, 0);
                RenderScanResults(_slim, 0, "The 2DxFX pack is not installed in this project. Nothing to slim.",
                    null, null, null, null, null, null, null);
                SetStatus("Slim scan: 2DxFX is not installed.");
                yield break;
            }

            if (!string.IsNullOrEmpty(audit.Error))
            {
                // Unknown, not clean: an agent must not read a failed audit as "nothing to slim".
                SetIssues(_slim, -1);
                p.Failed = true;
                UnityEngine.Debug.LogError("[UnityUtils] 2DxFX audit failed: " + audit.Error);
                SetStatus("Slim scan failed: " + audit.Error);
                yield break;
            }

            var items = new List<CleanupIssueItem>();
            foreach (var finding in audit.Findings)
            {
                items.Add(new CleanupIssueItem
                {
                    AssetPath = finding.Path,
                    TargetName = System.IO.Path.GetFileName(finding.Path),
                    Description = $"{finding.Kind} ({ThirdPartySlimResult.FormatBytes(finding.SizeBytes)})",
                    Category = "2DxFX slim",
                    Count = 1
                });
            }

            SetIssues(_slim, audit.PendingCount);

            RenderScanResults(
                _slim,
                issueCount: audit.PendingCount,
                successMsg: $"The 2DxFX pack at {audit.Profile.RootFolder} is already slim: only what the project uses is left.",
                diagTitle: "2DxFX Pack Still Carries Unused Content",
                diagDesc: $"{audit.PendingCount} item(s) (~{ThirdPartySlimResult.FormatBytes(audit.PendingBytes)}) in {audit.Profile.RootFolder} are not used by any scene, prefab or material: " +
                          $"{audit.Scan.UnusedScriptCount} script(s), {audit.Scan.UnusedShaderCount} shader(s), {audit.Scan.UnusedResourceCount} resource(s), " +
                          $"{audit.Scan.RemovableFolderPaths.Count} sample/doc folder(s) and {audit.Scan.EditorOnlyResourceCount} editor-only resource(s) shipped in the build. " +
                          "They bloat import time, the shader list and the build.",
                recDesc: "Recommendation: delete everything unused (commit first; usage is resolved by GUID in scenes, prefabs and materials).",
                fixBtnText: "Slim Now (Delete Unused)",
                fixRoutine: null,
                fixTitle: null,
                items: items,
                customFix: ConfirmAndSlim);

            SetStatus($"Slim scan: {audit.PendingCount} removable item(s) in the 2DxFX pack.");
        }

        private void RenderUrp(ThirdPartySlimAudit.Result audit)
        {
            var items = new List<CleanupIssueItem>();
            foreach (var path in audit.NonUrpShaders)
                items.Add(new CleanupIssueItem { AssetPath = path, TargetName = System.IO.Path.GetFileName(path), Description = "Used shader that is not URP-compatible", Category = "URP shader", Count = 1 });

            RenderScanResults(
                _urp,
                issueCount: audit.NonUrpShaders.Count,
                successMsg: audit.PackFound ? "Every used 2DxFX shader is URP-compatible (or this is not a URP project)." : "The 2DxFX pack is not installed.",
                diagTitle: "2DxFX Shaders Not Ready for URP",
                diagDesc: $"{audit.NonUrpShaders.Count} used shader(s) still target the Built-in pipeline and render pink or wrong under URP. Surface shaders may need a manual review after conversion.",
                recDesc: "Recommendation: convert them now; the originals are backed up next to the pack.",
                fixBtnText: "Convert to URP",
                fixRoutine: UrpFixRoutine,
                fixTitle: "Converting 2DxFX shaders to URP",
                items: items);
        }

        private IEnumerator UrpFixRoutine(CleanupProgress p)
        {
            p.NextStage("Converting 2DxFX shaders to URP", 1);
            p.SetDetail("Converting used shaders (originals are backed up)...");
            yield return null;

            var audit = _slimAudit != null && _slimAudit.PackFound ? _slimAudit : ThirdPartySlimAudit.Run();
            var before = audit.NonUrpShaders.Count;
            var result = ThirdPartySlimAudit.ConvertUrp(audit);
            p.Advance("Done");

            _slimAudit = ThirdPartySlimAudit.Run();
            SetIssues(_urp, _slimAudit.PackFound ? _slimAudit.NonUrpShaders.Count : 0);

            RenderDiffCard(_urp, "✓ 2DxFX Shaders Converted to URP", before, _urp.Issues,
                result.Summary + (result.NeedsReview > 0 ? " Check the shaders flagged for review." : string.Empty), null);
            SetStatus("URP conversion: " + result.Summary);
        }

        private IEnumerator SamplesScanRoutine(CleanupProgress p)
        {
            yield return BloatScan(p, _samples, "Looking for unused sample/demo folders", () => ProjectBloatAudit.ScanSampleFolders(),
                r => _samplesResult = r, "No unused sample or demo folder found.", "Unused Sample/Demo Folders",
                "Move them out of Assets (reversible: they go to UnusedAssetsBackup).", "Move Out of Assets",
                () => ConfirmAndMove(_samples, _samplesResult, "sample/demo folder(s)", "Moving sample folders", SamplesFixRoutine));
        }

        private IEnumerator TexturesScanRoutine(CleanupProgress p)
        {
            yield return BloatScan(p, _textures, "Looking for unused textures", () => ProjectBloatAudit.ScanUnusedTextures(),
                r => _texturesResult = r, "Every texture is referenced by something.", "Unused Textures",
                "Move them out of Assets (reversible: they go to UnusedAssetsBackup). Review the list first if you load textures by computed names.", "Move Out of Assets",
                () => ConfirmAndMove(_textures, _texturesResult, "texture(s)", "Moving unused textures", TexturesFixRoutine));
        }

        private IEnumerator SizeScanRoutine(CleanupProgress p)
        {
            yield return BloatScan(p, _size, "Auditing build size", () => ProjectBloatAudit.ScanBuildSize(),
                null, "No oversized Resources folder or build asset found.", "Large Assets in the Build",
                "Shrink or compress them, or move rarely used content to Addressables.", null, null);
        }

        private IEnumerator UpgradeScanRoutine(CleanupProgress p)
        {
            p.NextStage("Reading Unity upgrade warnings", 1);
            p.SetDetail("Reading the Editor log and the package manifest...");
            yield return null;

            _upgradeResult = ProjectUpgradeAudit.Scan();
            p.Advance("Done");

            var r = _upgradeResult;
            SetIssues(_upgrade, r.Count);
            RenderScanResults(_upgrade, r.Count, "No outdated settings, deprecated packages or legacy input found.",
                "Unity Upgrade Warnings",
                $"{r.Count} item(s), {r.FixableCount} fixable automatically ([auto]). [manual] items say what blocks them." +
                (string.IsNullOrEmpty(r.Note) ? string.Empty : "\n" + r.Note),
                "Commit first: the fix edits Packages/manifest.json, re-saves ProjectSettings and deletes old EDM copies.",
                r.FixableCount > 0 ? "Apply Upgrades" : null, null, null, r.Items, r.FixableCount > 0 ? (Action)ConfirmAndUpgrade : null);
            SetStatus($"{_upgrade.Title}: {r.Count} item(s), {r.FixableCount} fixable.");
        }

        private void ConfirmAndUpgrade()
        {
            if (_upgradeResult == null) _upgradeResult = ProjectUpgradeAudit.Scan();
            if (_upgradeResult.FixableCount == 0)
            {
                SetStatus("Unity upgrade warnings: nothing can be fixed automatically. Scan to see what blocks each item.");
                return;
            }

            var list = string.Join("\n", _upgradeResult.Findings.Where(f => f.Fixable).Select(f => "• " + f.Target));
            if (!EditorUtility.DisplayDialog("Apply Unity upgrades",
                    $"This changes:\n{list}\n\nPackages are re-resolved afterwards. Make sure your work is committed first.",
                    "Apply", "Cancel"))
                return;

            StartTask("Applying Unity upgrades", UpgradeFixRoutine);
        }

        private IEnumerator UpgradeFixRoutine(CleanupProgress p)
        {
            p.NextStage("Applying Unity upgrades", 1);
            p.SetDetail("Editing the package manifest and ProjectSettings...");
            yield return null;

            if (_upgradeResult == null) _upgradeResult = ProjectUpgradeAudit.Scan();
            var before = _upgradeResult.Count;
            var summary = _upgradeResult.FixableCount > 0 ? ProjectUpgradeAudit.Fix(_upgradeResult) : "Nothing to fix automatically.";
            p.Advance("Done");

            _upgradeResult = ProjectUpgradeAudit.Scan();
            SetIssues(_upgrade, _upgradeResult.Count);
            RenderDiffCard(_upgrade, "Unity Upgrades Applied", before, _upgradeResult.Count,
                summary + " Packages re-resolve after the task; scan again once Unity has finished importing.", null);
            SetStatus("Unity upgrades: " + summary);
        }

        private List<string> _oldAssetPaths = new List<string>();
        private List<string> _externalMaterialModels = new List<string>();

        private IEnumerator OldAssetsScanRoutine(CleanupProgress p)
        {
            p.NextStage("Scanning assets in an old format", 1);
            p.SetDetail("Reading asset headers and the Editor log...");
            yield return null;

            var found = UpgradeAssetAudit.ScanOldAssets(out var skipped);
            p.Advance("Done");
            _oldAssetPaths = found.Select(a => a.Path).ToList();

            var items = found.Select(a => new CleanupIssueItem
            {
                AssetPath = a.Path,
                TargetName = System.IO.Path.GetFileName(a.Path),
                Description = a.Type.Length > 0
                    ? $"{a.Type} at version {a.Version} (minimum {a.Minimum})"
                    : "File format from before Unity 2019.1",
                Category = a.Type.Length > 0 ? a.Type : "Old file",
                Count = 1
            }).ToList();

            SetIssues(_oldAssets, found.Count);
            RenderScanResults(_oldAssets, found.Count, "No asset below the supported version." + SkippedNote(skipped),
                "Assets in an Old Format", $"{found.Count} file(s) Unity warns about." + SkippedNote(skipped),
                "Commit first, then re-save: the files change on disk but keep their GUIDs.",
                found.Count > 0 ? "Re-save Them" : null, null, null, items, found.Count > 0 ? (Action)ConfirmAndReserialize : null);
            SetStatus($"{_oldAssets.Title}: {found.Count} file(s).");
        }

        private static string SkippedNote(int skipped) => skipped == 0 ? string.Empty
            : $" {skipped} more in sample/demo folders (enable 'Include third-party samples and demos').";

        private void ConfirmAndReserialize()
        {
            if (_oldAssetPaths.Count == 0)
            {
                SetStatus("Assets in an old format: nothing listed. Scan first.");
                return;
            }

            if (!EditorUtility.DisplayDialog("Re-save old assets",
                    $"Re-saves {_oldAssetPaths.Count} file(s) in the current format. Make sure your work is committed first.",
                    "Re-save", "Cancel"))
                return;

            StartTask("Re-saving old assets", OldAssetsFixRoutine);
        }

        private IEnumerator OldAssetsFixRoutine(CleanupProgress p)
        {
            var sent = 0;
            yield return UpgradeAssetAudit.ReserializeRoutine(p, _oldAssetPaths, n => sent = n);
            yield return OldAssetsScanRoutine(p);
            SetStatus($"Re-saved {sent} file(s); {_oldAssetPaths.Count} still old.");
        }

        private IEnumerator MaterialsScanRoutine(CleanupProgress p)
        {
            p.NextStage("Scanning model materials", 1);
            p.SetDetail("Reading model import settings...");
            yield return null;

            _externalMaterialModels = UpgradeAssetAudit.ScanExternalMaterialModels(out var skipped);
            p.Advance("Done");

            var count = _externalMaterialModels.Count;
            var items = _externalMaterialModels.Select(path => new CleanupIssueItem
            {
                AssetPath = path,
                TargetName = System.IO.Path.GetFileName(path),
                Description = "Material location is External",
                Category = "Model",
                Count = 1
            }).ToList();

            SetIssues(_materials, count);
            RenderScanResults(_materials, count, "No model uses the External material location." + SkippedNote(skipped),
                "External Model Materials", $"{count} model(s)." + SkippedNote(skipped),
                "Commit first: every model is reimported. Afterwards, check how they look in your scenes.",
                count > 0 ? "Move to In Prefab" : null, null, null, items, count > 0 ? (Action)ConfirmAndMigrateMaterials : null);
            SetStatus($"{_materials.Title}: {count} model(s).");
        }

        private void ConfirmAndMigrateMaterials()
        {
            if (_externalMaterialModels.Count == 0)
            {
                SetStatus("External model materials: nothing listed. Scan first.");
                return;
            }

            if (!EditorUtility.DisplayDialog("Move materials to In Prefab",
                    $"Changes the import settings of {_externalMaterialModels.Count} model(s) and reimports them. " +
                    "Make sure your work is committed first, and check the models afterwards.",
                    "Migrate", "Cancel"))
                return;

            StartTask("Migrating model materials", MaterialsFixRoutine);
        }

        private IEnumerator MaterialsFixRoutine(CleanupProgress p)
        {
            var result = default(UpgradeAssetAudit.MigrationResult);
            yield return UpgradeAssetAudit.MigrateMaterialsRoutine(p, _externalMaterialModels, r => result = r);
            yield return MaterialsScanRoutine(p);

            var unmatched = result.LeftUnchanged;
            if (unmatched != null && unmatched.Count > 0)
                Debug.LogWarning("[Cleanup] Left unchanged, In Prefab would change their materials:\n" +
                                 string.Join("\n", unmatched));

            SetStatus($"Migrated {result.Migrated} model(s)" +
                      (unmatched != null && unmatched.Count > 0 ? $"; {unmatched.Count} left unchanged to keep their look (see Console)." : "."));
        }

        private IEnumerator BloatScan(CleanupProgress p, Module module, string stage, Func<ProjectBloatAudit.Result> scan,
            Action<ProjectBloatAudit.Result> store, string okMsg, string diagTitle, string rec, string fixText, Action fix)
        {
            p.NextStage(stage, 1);
            p.SetDetail("Reading project assets...");
            yield return null; // Let the progress panel paint before the (synchronous) scan starts.

            var result = scan();
            p.Advance("Done");
            if (store != null) store(result);

            SetIssues(module, result.Count);
            Action render = () => RenderScanResults(module, result.Count, okMsg, diagTitle,
                $"{result.Count} item(s)" + (result.Bytes > 0 ? $", ~{ProjectBloatAudit.FormatBytes(result.Bytes)}." : ".") +
                (string.IsNullOrEmpty(result.Note) ? string.Empty : "\n" + result.Note.TrimEnd()),
                rec, fixText, null, null, result.Items, fix);
            _rerender[module] = render;
            render();
            SetStatus($"{module.Title}: {result.Count} item(s).");
        }

        private readonly Dictionary<Module, Action> _rerender = new Dictionary<Module, Action>();

        private ProjectBloatAudit.Result BloatResultOf(Module module)
        {
            return module == _samples ? _samplesResult : module == _textures ? _texturesResult : null;
        }

        private void IgnorePath(Module module, string scope, string path, bool isFolder)
        {
            CleanupIgnoreList.Add(scope, path);

            var result = BloatResultOf(module);
            if (result == null) return;

            Func<string, bool> covered = p => p.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                                              (isFolder && p.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));

            result.MovablePaths.RemoveAll(p => covered(p));
            result.Items.RemoveAll(i => covered(i.AssetPath));

            SetIssues(module, result.Count);
            if (_rerender.TryGetValue(module, out var render)) render();
            SetStatus($"Ignored {path}. Edit the list with 'Ignore list...'.");
        }

        private void ConfirmAndMove(Module module, ProjectBloatAudit.Result result, string noun, string title, Func<CleanupProgress, IEnumerator> routine)
        {
            if (result == null || result.MovablePaths.Count == 0)
            {
                SetStatus($"Nothing to move: scan first, or no {noun} were found.");
                return;
            }

            if (!EditorUtility.DisplayDialog("Move " + noun,
                    $"This moves {result.MovablePaths.Count} {noun} (~{ProjectBloatAudit.FormatBytes(result.Bytes)}) out of Assets into " +
                    $"{ProjectBloatAudit.BackupRoot}/. Nothing is deleted; move them back to restore.\n\nMake sure your work is committed first.",
                    "Move", "Cancel"))
                return;

            StartTask(title, routine);
        }

        private IEnumerator SamplesFixRoutine(CleanupProgress p)
        {
            return MoveFix(p, _samples, _samplesResult, "Moving sample folders", "Sample/Demo Folders Moved");
        }

        private IEnumerator TexturesFixRoutine(CleanupProgress p)
        {
            return MoveFix(p, _textures, _texturesResult, "Moving unused textures", "Unused Textures Moved");
        }

        private IEnumerator MoveFix(CleanupProgress p, Module module, ProjectBloatAudit.Result result, string stage, string doneTitle)
        {
            p.NextStage(stage, 1);
            p.SetDetail("Moving files out of Assets...");
            yield return null;

            if (result == null)
                yield break;

            var before = result.Count;
            var moved = ProjectBloatAudit.MoveToBackup(result.MovablePaths, out var backup);
            p.Advance("Done");

            SetIssues(module, Math.Max(0, before - moved));
            result.MovablePaths.Clear();
            result.Items.Clear();

            RenderDiffCard(module, "✓ " + doneTitle, before, module.Issues,
                $"Moved {moved} item(s) to {backup}. Nothing was deleted; move them back into Assets to restore.", null);
            SetStatus($"{doneTitle}: {moved} item(s) in {backup}.");
        }

        private void ConfirmAndSlim()
        {
            if (_slimAudit == null || !_slimAudit.PackFound || _slimAudit.PendingCount == 0)
            {
                SetStatus("Nothing to slim: scan first, or the 2DxFX pack is already slim / not installed.");
                return;
            }

            if (!EditorUtility.DisplayDialog("Slim the 2DxFX pack",
                    $"This permanently deletes {_slimAudit.PendingCount} unused item(s) (~{ThirdPartySlimResult.FormatBytes(_slimAudit.PendingBytes)}) " +
                    $"from {_slimAudit.Profile.RootFolder}: unused scripts, shaders, resources and the Examples/Doc/ExtraShaders folders.\n\n" +
                    "Only content no scene, prefab or material references is removed. Make sure your work is committed first.",
                    "Slim", "Cancel"))
                return;

            StartTask("Slimming the 2DxFX pack", SlimFixRoutine);
        }

        private IEnumerator SlimFixRoutine(CleanupProgress p)
        {
            p.NextStage("Slimming the 2DxFX pack", 1);
            p.SetDetail("Deleting unused content...");
            yield return null;

            var audit = _slimAudit;
            if (audit == null || !audit.PackFound)
                audit = ThirdPartySlimAudit.Run();

            var before = audit.PendingCount;
            var result = ThirdPartySlimAudit.Apply(audit);
            p.Advance("Done");

            // Re-audit: whatever is still pending could not be removed.
            _slimAudit = ThirdPartySlimAudit.Run();
            SetIssues(_slim, _slimAudit.PackFound ? _slimAudit.PendingCount : 0);

            RenderDiffCard(
                _slim,
                title: "✓ 2DxFX Pack Slimmed",
                beforeCount: before,
                afterCount: _slim.Issues,
                benefitDesc: result.Summary,
                modifications: null);

            SetStatus("Slim: " + result.Summary);
        }

#if WAGENHEIMER_UNITYUTILS_IAP
        private IEnumerator IapScanRoutine(CleanupProgress p)
        {
            var scan = default(UnusedIAPButtonCleaner.ScanResult);
            yield return UnusedIAPButtonCleaner.ScanProjectRoutine(p, r => scan = r);
            if (p.CancelRequested) yield break;

            SetIssues(_iap, scan.UnusedComponentCount);

            RenderScanResults(
                _iap,
                issueCount: scan.UnusedComponentCount,
                successMsg: "No unused IAP buttons found!",
                diagTitle: "Codeless IAP Buttons Without Configured Events",
                diagDesc: $"Found {scan.UnusedComponentCount} inactive/unused IAPButton component(s). IAPButton components without events fire automatic background listeners that pollute logs and consume check cycles.",
                recDesc: "Recommendation: Remove empty or unconfigured IAPButton components.",
                fixBtnText: "Remove Unused IAP Buttons",
                fixRoutine: IapFixRoutine,
                fixTitle: "Removing unused IAP buttons",
                items: scan.Items);

            SetStatus($"IAP scan: {scan.UnusedComponentCount} unused IAP button(s) detected.");
        }
#endif

        private IEnumerator CodeScanRoutine(CleanupProgress p)
        {
            var scan = default(CodeModernizer.ScanResult);
            yield return CodeModernizer.ScanRoutine(p, r => scan = r);
            if (p.CancelRequested) yield break;

            SetIssues(_code, scan.EditCount + scan.AdvisoryCount);

            // Thousands of rows would make the list unusable; the full list is one Fix away anyway.
            const int maxRows = 200;
            var shown = scan.Items;
            var truncated = shown != null && shown.Count > maxRows;
            if (truncated)
                shown = shown.GetRange(0, maxRows);

            RenderScanResults(
                _code,
                issueCount: scan.EditCount + scan.AdvisoryCount,
                successMsg: $"No obsolete API usage found under {CodeModernizer.ScopeDescription}.",
                diagTitle: "Obsolete API Usage Found in Code",
                diagDesc: $"Found {scan.EditCount} change(s) in {scan.AffectedFiles} script(s): obsolete Unity APIs (Find*Object*, supportsImageEffects, UnityWebRequest error flags, Rigidbody2D.isKinematic, ImportPackage, PlayerSettings BuildTargetGroup overloads, playmodeStateChanged) and DOTween fields Unity cannot serialize (they get [System.NonSerialized], which matches what Unity already does)." +
                          (scan.LegacyAnalyticsCalls > 0 ? $" Also {scan.LegacyAnalyticsCalls} call(s) to the deprecated Analytics.CustomEvent (com.unity.analytics): they migrate to GameAnalytics.Track from com.wagenheimer.tracking (Unity Analytics)." : string.Empty) +
                          (truncated ? $" Showing the first {maxRows}." : string.Empty) +
                          (scan.SkippedFiles > 0 ? $" {scan.SkippedFiles} file(s) were skipped (not valid UTF-8)." : string.Empty),
                recDesc: "Recommendation: apply the rewrite, let Unity recompile, then review the diff in version control. Code inside UNITY_* conditional blocks is never changed.",
                fixBtnText: "Rewrite Code",
                fixRoutine: null,
                fixTitle: null,
                items: shown,
                customFix: ConfirmAndFixCode);

            SetStatus($"Code scan: {scan.EditCount} change(s) available in {scan.AffectedFiles} script(s) under {CodeModernizer.ScopeDescription}" + (scan.AdvisoryCount > 0 ? $", plus {scan.AdvisoryCount} manual step(s)." : "."));
        }

        #endregion
    }
}
