using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    // Cleanup tab: the fix routine of every check and their confirmations.
    public partial class CleanupSuiteView
    {
        #region Fix tasks

        private void ConfirmAndFixCode()
        {
            if (!EditorUtility.DisplayDialog("Rewrite Code",
                    $"This rewrites scripts under '{CodeModernizer.ScopeDescription}': obsolete Unity API calls are " +
                    "migrated to their replacements, unserializable DOTween fields get [System.NonSerialized] and Analytics.CustomEvent statements move to " +
                    "GameAnalytics.Track (Unity Analytics, when com.wagenheimer.tracking is installed). Code inside UNITY_* conditional " +
                    "blocks is not changed.\n\nMake sure your work is committed first so you can review the diff. " +
                    "Unity will recompile afterwards.",
                    "Rewrite", "Cancel"))
                return;

            StartTask("Rewriting source code", CodeFixRoutine);
        }

        private IEnumerator CodeFixRoutine(CleanupProgress p)
        {
            var before = _code.Issues;
            var res = default(CodeModernizer.CleanResult);
            yield return CodeModernizer.FixRoutine(p, r => res = r);

            SetIssues(_code, Math.Max(0, before - res.ChangesApplied));

            RenderDiffCard(
                _code,
                title: "✓ Source Code Rewritten",
                beforeCount: before > 0 ? before : res.ChangesApplied,
                afterCount: Math.Max(0, before - res.ChangesApplied),
                benefitDesc: $"Applied {res.ChangesApplied} change(s) in {res.FilesChanged} script(s)." +
                             (res.FilesSkipped > 0 ? $" {res.FilesSkipped} file(s) were skipped (not valid UTF-8)." : string.Empty) +
                             " Unity is recompiling; review the diff in version control.",
                modifications: res.Modifications);

            SetStatus($"Rewrote {res.ChangesApplied} change(s) in {res.FilesChanged} script(s).");
        }

        private IEnumerator AudioFixRoutine(CleanupProgress p)
        {
            var before = _audio.Issues;
            var sceneRes = default(AudioListenerCleaner.CleanResult);
            var prefabRes = default(AudioListenerCleaner.CleanResult);

            p.EnsureStageCount(2);
            yield return AudioListenerCleaner.CleanAllScenesRoutine(p, removeAllNonPersistent: false, bootstrapSceneNameToSkip: null, r => sceneRes = r);
            if (!p.CancelRequested)
                yield return AudioListenerCleaner.CleanAllPrefabsRoutine(p, removeAllNonPersistent: false, r => prefabRes = r);

            var total = sceneRes.DuplicatesRemoved + prefabRes.DuplicatesRemoved;
            SetIssues(_audio, Math.Max(0, before - total));

            RenderDiffCard(
                _audio,
                title: "✓ Duplicate AudioListeners Removed",
                beforeCount: before > 0 ? before : total,
                afterCount: Math.Max(0, before - total),
                benefitDesc: $"Removed {total} duplicate AudioListener(s) in {sceneRes.ScenesModified} scene(s) and {prefabRes.PrefabsModified} prefab(s). Audio conflicts eliminated.",
                modifications: Merge(sceneRes.Modifications, prefabRes.Modifications));

            SetStatus($"Removed {total} duplicate AudioListener(s) ({sceneRes.ScenesModified} scene(s), {prefabRes.PrefabsModified} prefab(s)).");
        }

        private IEnumerator AudioRemoveNonBootstrapRoutine(CleanupProgress p)
        {
            var before = _audio.Issues;

            p.NextStage("Removing AudioListeners outside the bootstrap scene", 1);
            p.SetDetail("Working through scenes and prefabs...");
            yield return null;

            AudioListenerCleaner.RemoveAllNonBootstrapListeners();
            p.Advance("Done");

            SetIssues(_audio, 0);

            RenderDiffCard(
                _audio,
                title: "✓ Non-Bootstrap Listeners Removed",
                beforeCount: Math.Max(0, before),
                afterCount: 0,
                benefitDesc: "All AudioListeners outside the bootstrap scene were removed successfully. Audio is centralized in the bootstrap scene.",
                modifications: null);

            SetStatus("Removed all AudioListeners that do not belong to the bootstrap scene.");
        }

        private IEnumerator ScriptsFixRoutine(CleanupProgress p)
        {
            var before = _scripts.Issues;
            var sceneRes = default(MissingScriptCleaner.CleanResult);
            var prefabRes = default(MissingScriptCleaner.CleanResult);
            var assetRes = default(MissingScriptAssetScanner.CleanResult);

            p.EnsureStageCount(4);
            yield return MissingScriptCleaner.CleanAllScenesRoutine(p, r => sceneRes = r);
            if (!p.CancelRequested)
                yield return MissingScriptCleaner.CleanAllPrefabsRoutine(p, r => prefabRes = r);
            if (!p.CancelRequested)
                yield return MissingScriptAssetScanner.CleanRoutine(p, r => assetRes = r);

            var assetsFixed = assetRes.Modifications?.Sum(m => m.ItemsFixed) ?? 0;
            var total = sceneRes.MissingScriptsRemoved + prefabRes.MissingScriptsRemoved + assetsFixed;
            SetIssues(_scripts, Math.Max(0, before - total));

            RenderDiffCard(
                _scripts,
                title: "✓ Missing Scripts Removed Successfully",
                beforeCount: before > 0 ? before : total,
                afterCount: Math.Max(0, before - total),
                benefitDesc: $"Removed {total} missing script(s): components in {sceneRes.ScenesModified} scene(s) and {prefabRes.PrefabsModified} prefab(s), " +
                             $"{assetRes.AssetsTrashed} ScriptableObject asset(s) moved to the trash and {assetRes.PreloadedEntriesRemoved} Preloaded Assets entr(y/ies) removed. " +
                             "Missing scripts inside Animator Controllers or Timelines are listed for manual review and are not changed.",
                modifications: Merge(Merge(sceneRes.Modifications, prefabRes.Modifications), assetRes.Modifications));

            SetStatus($"Removed {total} missing script(s) ({sceneRes.ScenesModified} scene(s), {prefabRes.PrefabsModified} prefab(s), {assetRes.AssetsTrashed} asset(s), {assetRes.PreloadedEntriesRemoved} preloaded entr(y/ies)).");
        }

        private IEnumerator TmpFixAllRoutine(CleanupProgress p)
        {
            p.EnsureStageCount(3);
            yield return TmpCanvasFixRoutine(p);
            if (p.CancelRequested) yield break;

            yield return TmpContainerFixRoutine(p);
            if (p.CancelRequested) yield break;

            yield return TmpRequiredComponentsFixRoutine(p);
        }

        private IEnumerator TmpRequiredComponentsFixRoutine(CleanupProgress p)
        {
            Func<ConsoleFinding, bool> isMissing = f => f.Kind == ConsoleFindingKind.MissingComponentCreated;
            if (!System.Linq.Enumerable.Any(ConsoleFindings.All, isMissing))
                yield break;

            var resaved = 0;
            yield return ConsoleFindings.FixRoutine(p, n => resaved = n, isMissing);

            SetIssues(_tmp, Math.Max(0, _tmp.Issues - resaved));
            RefreshFindings();
            SetStatus($"Re-saved {resaved} asset(s) so their required components (for example CanvasGroup on Dialog) are stored.");
        }

        private IEnumerator TmpCanvasFixRoutine(CleanupProgress p)
        {
            var before = _tmp.Issues;
            var res = default(TMPCanvasRendererCleaner.CleanResult);
            yield return TMPCanvasRendererCleaner.CleanAllRoutine(p, r => res = r);

            SetIssues(_tmp, Math.Max(0, before - res.ObjectsFixed));

            RenderDiffCard(
                _tmp,
                title: "✓ Redundant CanvasRenderers Removed",
                beforeCount: before > 0 ? before : res.ObjectsFixed,
                afterCount: Math.Max(0, before - res.ObjectsFixed),
                benefitDesc: $"Removed {res.ObjectsFixed} redundant CanvasRenderer(s) on 3D texts ({res.ScenesChanged} scene(s), {res.PrefabsChanged} prefab(s)). 'Please remove the CanvasRenderer' warnings suppressed.",
                modifications: res.Modifications);

            SetStatus($"Fixed {res.ObjectsFixed} redundant CanvasRenderer(s) on 3D TextMeshPro.");
        }

        private IEnumerator TmpContainerFixRoutine(CleanupProgress p)
        {
            var before = _tmp.Issues;
            var res = default(TMPTextContainerCleaner.CleanResult);
            yield return TMPTextContainerCleaner.CleanAllRoutine(p, r => res = r);

            SetIssues(_tmp, Math.Max(0, before - res.ObjectsFixed));

            RenderDiffCard(
                _tmp,
                title: "✓ Obsolete TextContainers Removed",
                beforeCount: before > 0 ? before : res.ObjectsFixed,
                afterCount: Math.Max(0, before - res.ObjectsFixed),
                benefitDesc: $"Removed {res.ObjectsFixed} obsolete TextContainer(s) ({res.ScenesChanged} scene(s), {res.PrefabsChanged} prefab(s)).",
                modifications: res.Modifications);

            SetStatus($"Fixed {res.ObjectsFixed} obsolete TextContainer(s).");
        }

        private IEnumerator AnimFixRoutine(CleanupProgress p, AnimatorTransitionCleaner.FixMode mode)
        {
            var before = _anim.Issues;

            p.NextStage("Repairing Animator transitions", 1);
            p.SetDetail("Editing Animator controllers...");
            yield return null;

            var res = AnimatorTransitionCleaner.CleanAll(mode);
            p.Advance("Done");

            SetIssues(_anim, Math.Max(0, before - res.TransitionsFixed));

            RenderDiffCard(
                _anim,
                title: mode == AnimatorTransitionCleaner.FixMode.EnableExitTime ? "✓ Exit Time Enabled on Transitions" : "✓ Invalid Transitions Removed",
                beforeCount: before > 0 ? before : res.TransitionsFixed,
                afterCount: Math.Max(0, before - res.TransitionsFixed),
                benefitDesc: $"Fixed {res.TransitionsFixed} transition(s) in {res.ControllersModified} Animator Controller(s). 'doesn't have an Exit Time' warnings suppressed.",
                modifications: res.Modifications);

            SetStatus($"Fixed {res.TransitionsFixed} Animator transition(s).");
        }

        private IEnumerator LegacyPluginFixRoutine(CleanupProgress p)
        {
            var before = _legacy.Issues;
            var res = default(LegacyComponentCleaner.CleanResult);
            yield return LegacyComponentCleaner.ResaveLegacyPluginImportersRoutine(p, r => res = r);

            SetIssues(_legacy, Math.Max(0, before - res.PluginsUpdated));

            RenderDiffCard(
                _legacy,
                title: "✓ Plugin Metadata Upgraded to Version 2",
                beforeCount: before > 0 ? before : res.PluginsUpdated,
                afterCount: Math.Max(0, before - res.PluginsUpdated),
                benefitDesc: $"Re-saved and upgraded {res.PluginsUpdated} legacy plugin .meta file(s). The Unity 6 'contains a PluginImporter object at version 1' warning is gone.",
                modifications: res.Modifications);

            SetStatus($"Re-saved {res.PluginsUpdated} legacy plugin importer(s).");
        }

        private void ConfirmAndModernizeProject()
        {
            if (!EditorUtility.DisplayDialog("Resave Entire Project",
                    "This opens and resaves every scene and prefab, upgrades legacy plugin metadata and reserializes " +
                    "all ScriptableObjects. It can take a long time and touches many files.\n\n" +
                    "Make sure your work is committed first. You can cancel while it runs.",
                    "Proceed", "Cancel"))
                return;

            StartTask("Resaving the entire project", ModernizeProjectRoutine);
        }

        private IEnumerator ModernizeProjectRoutine(CleanupProgress p)
        {
            var before = _legacy.Issues;
            var res = default(LegacyComponentCleaner.CleanResult);
            yield return LegacyComponentCleaner.ModernizeProjectRoutine(p, r => res = r);

            SetIssues(_legacy, 0);

            RenderDiffCard(
                _legacy,
                title: "✓ Project Fully Modernized and Reserialized",
                beforeCount: Math.Max(0, before),
                afterCount: 0,
                benefitDesc: $"Resaved {res.ScenesUpdated} scene(s) and {res.PrefabsUpdated} prefab(s), upgraded {res.PluginsUpdated} plugin importer(s) and reserialized the remaining assets to the current Unity format.",
                modifications: res.Modifications);

            SetStatus("All scenes, prefabs and plugin metadata were re-saved and modernized.");
        }

#if WAGENHEIMER_UNITYUTILS_IAP
        private IEnumerator IapFixRoutine(CleanupProgress p)
        {
            var before = _iap.Issues;
            var res = default(UnusedIAPButtonCleaner.CleanResult);
            yield return UnusedIAPButtonCleaner.CleanAllRoutine(p, r => res = r);

            SetIssues(_iap, Math.Max(0, before - res.ObjectsFixed));

            RenderDiffCard(
                _iap,
                title: "✓ Codeless IAP Buttons Cleaned",
                beforeCount: before > 0 ? before : res.ObjectsFixed,
                afterCount: Math.Max(0, before - res.ObjectsFixed),
                benefitDesc: $"Removed {res.ObjectsFixed} inactive IAP button(s) with no bound events ({res.ScenesChanged} scene(s), {res.PrefabsChanged} prefab(s)).",
                modifications: res.Modifications);

            SetStatus($"Removed {res.ObjectsFixed} inactive IAPButton component(s).");
        }
#endif

        // "Fix All Recommended": every safe fix for the modules a scan found issues in, as one cancellable task.
        private void StartFixAllRecommended()
        {
            var plan = BuildFixPlan(Modules.Where(m => m.Issues > 0).Select(m => m.Id), includeOptIn: true);
            if (plan.Count == 0)
            {
                EditorUtility.DisplayDialog("Fix All Recommended",
                    "There is nothing to fix yet. Click 'Scan Everything' first; modules with issues will then be fixed here.",
                    "OK");
                return;
            }

            // Every fix is listed; the ones that delete, move or rewrite (opt-in) start unticked.
            var labels = plan.Select(m => $"{m.Title}: {m.Issues} issue(s) - {m.FixLabel ?? m.FixTitle}" +
                                          (m.Info.OptIn ? $"  [opt-in: {m.Info.OptInReason}]" : string.Empty)).ToList();
            var preselected = plan.Select(m => !m.Info.OptIn).ToList();

            CleanupFixPickerWindow.Open("Fix All Recommended", labels, chosen =>
            {
                if (chosen.Count == 0) return;

                var ids = chosen.Select(i => plan[i].Id).ToList();
                StartTask("Applying selected fixes", p => FixChecksRoutine(p, ids));
            }, preselected);
        }

        #endregion
    }
}
