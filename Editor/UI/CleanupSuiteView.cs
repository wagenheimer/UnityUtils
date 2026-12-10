using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Project Cleanup tab. Layout, top to bottom:
    /// 1. an action bar (scan everything / apply every recommended fix) with a one-line health summary,
    /// 2. a live progress panel (stage, current asset, elapsed / remaining time, Cancel) shown while a
    ///    task runs; work is time-sliced by <see cref="CleanupRunner"/> so the editor stays responsive,
    /// 3. the cleaners grouped by topic. Every card has the same shape: title and status badge, what it
    ///    does, a Scan button, the recommended fix, optional advanced actions, and its results.
    /// </summary>
    public class CleanupSuiteView : VisualElement
    {
        /// <summary>UI state of one cleaner card.</summary>
        private sealed class Module
        {
            public string Title;
            public Label Badge;
            public VisualElement Results;
            public int Issues = -1; // -1 = not scanned yet
            public string CleanText = "✓ Clean";

            // The recommended fix, used by the suggestions list at the top of the tab.
            public string FixLabel;
            public string FixTitle;
            public Func<CleanupProgress, IEnumerator> FixRoutine;
            public Action FixAction; // used instead of FixRoutine when the fix needs a confirmation first
        }

        private readonly Module _audio = new Module { Title = "Audio Listeners" };
        private readonly Module _scripts = new Module { Title = "Missing Scripts" };
        private readonly Module _tmp = new Module { Title = "TextMesh Pro" };
        private readonly Module _anim = new Module { Title = "Animator Transitions" };
        private readonly Module _legacy = new Module { Title = "Legacy Plugin Metadata" };
        private readonly Module _iap = new Module { Title = "Unused IAP Buttons" };
        private readonly Module _findings = new Module { Title = "Problems Unity Reported", CleanText = "None captured" };
        private readonly Module _code = new Module { Title = "Obsolete API Usage in Code" };
        private readonly Module _slim = new Module { Title = "Third-Party Slim (2DxFX)", CleanText = "Slim or not installed" };
        private ThirdPartySlimAudit.Result _slimAudit;
        private readonly Module _pool = new Module { Title = "Legacy PoolManager", CleanText = "Migrated or not used" };
        private LegacyPoolMigrator.Detection _poolDetection;
        private readonly Module _urp = new Module { Title = "2DxFX Shaders for URP", CleanText = "URP-ready or not applicable" };
        private readonly Module _samples = new Module { Title = "Unused Sample/Demo Folders", CleanText = "None" };
        private readonly Module _textures = new Module { Title = "Unused Textures", CleanText = "None" };
        private readonly Module _size = new Module { Title = "Build Size", CleanText = "Nothing large" };
        private readonly Module _upgrade = new Module { Title = "Unity Upgrade Warnings", CleanText = "Up to date" };
        private ProjectUpgradeAudit.Result _upgradeResult;
        private readonly Module _oldAssets = new Module { Title = "Assets in an Old Format", CleanText = "All current" };
        private readonly Module _materials = new Module { Title = "External Model Materials", CleanText = "None" };
        private ProjectBloatAudit.Result _samplesResult;
        private ProjectBloatAudit.Result _texturesResult;
        private const string AutoScanPref = "WagenheimerUnityUtils.Cleanup.AutoScan";
        private const string AutoScanSession = "WagenheimerUnityUtils.Cleanup.AutoScanned";

        private VisualElement _suggestionsBox;
        private bool _showFindingsFixResult;

        private VisualElement _actionRow;
        private VisualElement _content;
        private Label _healthLabel;
        private Label _statusLabel;

        // Progress panel
        private VisualElement _progressPanel;
        private Label _progressTitle;
        private Label _progressStage;
        private Label _progressDetail;
        private Label _progressTime;
        private ProgressBar _progressBar;
        private Button _cancelButton;
        private CleanupProgress _boundProgress;

        public CleanupSuiteView()
        {
            BuildUI();

            RegisterCallback<DetachFromPanelEvent>(_ => UnbindProgress());

            // Findings captured earlier (for example by a menu-item scan) are shown right away.
            if (ConsoleFindings.All.Count > 0)
                RefreshFindings();

            // A task started before this window was (re)opened keeps showing its progress here.
            if (CleanupRunner.IsBusy)
                BindProgress(CleanupRunner.Current);
            else if (EditorPrefs.GetBool(AutoScanPref, false) && !SessionState.GetBool(AutoScanSession, false))
            {
                SessionState.SetBool(AutoScanSession, true);
                EditorApplication.delayCall += () =>
                {
                    if (!CleanupRunner.IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode)
                        StartFullScan();
                };
            }
        }

        #region Layout

        private void BuildUI()
        {
            style.flexGrow = 1;

            // ---- 1. Action bar ----
            var topBar = new VisualElement();
            topBar.AddToClassList("cleanup-topbar");

            _actionRow = new VisualElement();
            _actionRow.AddToClassList("cleanup-action-row");
            _actionRow.Add(UnityUtilsUIStyle.CreateButton("Scan Everything", "btn-primary", StartFullScan));
            _actionRow.Add(UnityUtilsUIStyle.CreateButton("Fix All Recommended", "btn-secondary", StartFixAllRecommended));

            _healthLabel = new Label("Nothing scanned yet. Click 'Scan Everything' to check the whole project.");
            _healthLabel.AddToClassList("cleanup-health");
            _actionRow.Add(_healthLabel);
            topBar.Add(_actionRow);

            var includeSamples = new Toggle("Include third-party samples and demos (slower, noisier)")
            {
                value = CleanupAssetUtility.IncludeSamples,
                tooltip = "Off by default: folders named Examples, Samples, Demo, etc. are skipped, because opening old sample scenes floods the console with warnings."
            };
            includeSamples.AddToClassList("cleanup-option");
            includeSamples.RegisterValueChangedCallback(evt => CleanupAssetUtility.IncludeSamples = evt.newValue);
            topBar.Add(includeSamples);

            var autoScan = new Toggle("Scan automatically when this tab opens (once per Unity session)")
            {
                value = EditorPrefs.GetBool(AutoScanPref, false),
                tooltip = "Runs 'Scan Everything' for you and fills the suggestions. The scan opens every scene, so Unity asks to save open scenes first."
            };
            autoScan.AddToClassList("cleanup-option");
            autoScan.RegisterValueChangedCallback(evt => EditorPrefs.SetBool(AutoScanPref, evt.newValue));
            topBar.Add(autoScan);

            _suggestionsBox = new VisualElement();
            _suggestionsBox.AddToClassList("cleanup-suggestions");
            _suggestionsBox.style.display = DisplayStyle.None;
            topBar.Add(_suggestionsBox);

            // ---- 2. Progress panel (hidden until a task runs) ----
            BuildProgressPanel();
            topBar.Add(_progressPanel);
            Add(topBar);

            // ---- 3. Cleaners grouped by topic ----
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;
            _content = scroll;

            AddSection(scroll, "Problems Unity Reported");
            scroll.Add(BuildCard(_findings,
                "While scanning, the console fills with warnings about old assets. They are collected here, explained, and fixed by re-saving the affected files.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Re-save Affected Assets", "btn-primary", ConfirmAndFixFindings));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Clear List", "btn-secondary", () =>
                    {
                        ConsoleFindings.Clear();
                        RefreshFindings();
                    }));
                }));

            AddSection(scroll, "Scenes & Prefabs");
            scroll.Add(BuildCard(_audio,
                "Finds scenes and prefabs that contain more than one AudioListener.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning AudioListeners", AudioScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Remove Duplicates", "btn-primary", () => StartTask("Removing duplicate AudioListeners", AudioFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Advanced: Keep Only Bootstrap Listener", "btn-danger", () => StartTask("Removing non-bootstrap AudioListeners", AudioRemoveNonBootstrapRoutine)));
                }));
            scroll.Add(BuildCard(_scripts,
                "Finds and removes MonoBehaviour components whose script is missing.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning missing scripts", ScriptsScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Remove Missing Scripts", "btn-primary", () => StartTask("Removing missing scripts", ScriptsFixRoutine)));
                }));

            AddSection(scroll, "Text & Animation");
            scroll.Add(BuildCard(_tmp,
                "Removes redundant CanvasRenderers on world-space text and obsolete TextContainers.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning TextMesh Pro", TmpScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: CanvasRenderers", "btn-primary", () => StartTask("Removing redundant CanvasRenderers", TmpCanvasFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: TextContainers", "btn-primary", () => StartTask("Removing obsolete TextContainers", TmpContainerFixRoutine)));
                }));
            scroll.Add(BuildCard(_anim,
                "Audits Animator transitions that have neither a condition nor an exit time.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing Animator transitions", AnimScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Enable Exit Time", "btn-primary", () => StartTask("Enabling Exit Time", p => AnimFixRoutine(p, AnimatorTransitionCleaner.FixMode.EnableExitTime))));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Advanced: Remove Invalid Transitions", "btn-danger", () => StartTask("Removing invalid transitions", p => AnimFixRoutine(p, AnimatorTransitionCleaner.FixMode.Remove))));
                }));

            AddSection(scroll, "Project Modernization");
            scroll.Add(BuildCard(_legacy,
                "Upgrades legacy plugin .meta files (PluginImporter version 1) so Unity 6 stops warning about them.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning plugin metadata", LegacyScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Upgrade Plugin Metadata", "btn-primary", () => StartTask("Upgrading plugin metadata", LegacyPluginFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Advanced: Resave Entire Project", "btn-danger", ConfirmAndModernizeProject));
                }));
            scroll.Add(BuildCard(_upgrade,
                "Reads the warnings Unity prints when the project opens: ProjectSettings saved in an old format, deprecated packages " +
                "(replaced or removed when nothing still needs them, together with old copies under Assets) and the deprecated Input Manager.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Reading Unity upgrade warnings", UpgradeScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Apply Upgrades", "btn-primary", ConfirmAndUpgrade));
                }));

            scroll.Add(BuildCard(_oldAssets,
                "Materials, meshes, controllers and other files saved below the minimum version this Unity supports, " +
                "found on disk and in the Editor log. Re-saving upgrades them.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning assets in an old format", OldAssetsScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Re-save Them", "btn-primary", ConfirmAndReserialize));
                }));
            scroll.Add(BuildCard(_materials,
                "Models still set to the External material location, which Unity no longer supports. The fix switches them " +
                "to In Prefab and remaps the materials already in the project.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning model materials", MaterialsScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Move to In Prefab", "btn-primary", ConfirmAndMigrateMaterials));
                }));

            AddSection(scroll, "Project Weight");
            scroll.Add(BuildCard(_samples,
                "Sample, Demo and Documentation folders of third-party packs that no scene, prefab, material or script outside them uses. They are MOVED to UnusedAssetsBackup (outside Assets), not deleted.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning sample folders", SamplesScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Move Out of Assets", "btn-primary", () => ConfirmAndMove(_samples, _samplesResult, "sample/demo folder(s)", "Moving sample folders", SamplesFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Ignore list...", "btn-secondary", CleanupIgnoreList.OpenFile));
                }));
            scroll.Add(BuildCard(_textures,
                "Textures no scene, prefab, material, animation, shader default or script string references. Resources, StreamingAssets, Editor and Plugins are never touched. They are MOVED to UnusedAssetsBackup, not deleted.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning unused textures", TexturesScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Move Out of Assets", "btn-primary", () => ConfirmAndMove(_textures, _texturesResult, "texture(s)", "Moving unused textures", TexturesFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Ignore list...", "btn-secondary", CleanupIgnoreList.OpenFile));
                }));
            scroll.Add(BuildCard(_size,
                "Resources folders above 10 MB (everything in them ships in the build) and the biggest assets of the last build report. Informational: decide what to shrink or move to Addressables.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing build size", SizeScanRoutine)));
                }));

            scroll.Add(BuildCard(_urp,
                "Used 2DxFX shaders that are not URP-compatible yet. Conversion backs the originals up first.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing the 2DxFX pack", SlimScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Convert to URP", "btn-primary", () => StartTask("Converting 2DxFX shaders to URP", UrpFixRoutine)));
                }));
            scroll.Add(BuildCard(_pool,
                "Detects the old Path-o-logical PoolManager (plugin folder, SpawnPool components, 'using PathologicalGames' in scripts) and migrates it to the UnityUtils pooling. Every changed file is backed up first.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning legacy PoolManager", PoolScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Migrate PoolManager", "btn-primary", ConfirmAndMigratePool));
                }));
            scroll.Add(BuildCard(_slim,
                "Keeps only what the project really uses from the 2DxFX pack: unused scripts, shaders, resources and the Examples, Doc and ExtraShaders folders are deleted, and editor-only resources are moved out of the build. Already-slim packs report nothing.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing the 2DxFX pack", SlimScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Slim Now", "btn-primary", ConfirmAndSlim));
                }));

            AddSection(scroll, "Source Code");
            scroll.Add(BuildCard(_code,
                "Rewrites code that triggers compiler warnings: obsolete FindObjectOfType / FindObjectsOfType calls and DOTween fields that Unity cannot serialize ([System.NonSerialized]). Only the folder below is touched.",
                bar =>
                {
                    var folder = new TextField("Folder") { value = CodeModernizer.ScopeFolder };
                    folder.AddToClassList("cleanup-folder-field");
                    folder.tooltip = "Only scripts under this folder are scanned and edited. Leave it empty to use the shared scan scope " +
                                     $"({ScanScopeBridge.Describe()}, Project Settings → Wagenheimer → Scan Scope). Third-party code outside it is never touched.";
                    folder.RegisterValueChangedCallback(evt => CodeModernizer.ScopeFolder = evt.newValue);
                    bar.Add(folder);

                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning source code", CodeScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Rewrite Code", "btn-primary", ConfirmAndFixCode));
                }));

            AddSection(scroll, "Purchasing");
            scroll.Add(BuildCard(_iap,
                "Finds Codeless IAP buttons that have no events wired up.",
                bar =>
                {
#if WAGENHEIMER_UNITYUTILS_IAP
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning IAP buttons", IapScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Remove Unused Buttons", "btn-primary", () => StartTask("Removing unused IAP buttons", IapFixRoutine)));
#else
                    var notice = new Label("IAP support is not enabled in this project (com.unity.purchasing not present).");
                    notice.AddToClassList("card-subtitle");
                    bar.Add(notice);
#endif
                }));

            RegisterFixers();
            Add(scroll);

            // ---- 4. Status footer ----
            _statusLabel = new Label("Ready.");
            _statusLabel.AddToClassList("status-box");
            Add(_statusLabel);
        }

        private void RegisterFixers()
        {
            Register(_audio, "Remove duplicate AudioListeners", "Removing duplicate AudioListeners", AudioFixRoutine);
            Register(_scripts, "Remove missing scripts", "Removing missing scripts", ScriptsFixRoutine);
            Register(_tmp, "Fix TextMesh Pro redundancies", "Fixing TextMesh Pro redundancies", TmpFixAllRoutine);
            Register(_anim, "Enable Exit Time on transitions", "Enabling Exit Time",
                p => AnimFixRoutine(p, AnimatorTransitionCleaner.FixMode.EnableExitTime));
            Register(_legacy, "Upgrade legacy plugin metadata", "Upgrading plugin metadata", LegacyPluginFixRoutine);
            Register(_urp, "Convert the used 2DxFX shaders to URP (originals backed up)", "Converting 2DxFX shaders to URP", UrpFixRoutine);
            _samples.FixLabel = "Move unused sample/demo folders out of Assets (reversible)";
            _samples.FixAction = () => ConfirmAndMove(_samples, _samplesResult, "sample/demo folder(s)", "Moving sample folders", SamplesFixRoutine);
            _textures.FixLabel = "Move unused textures out of Assets (reversible)";
            _textures.FixAction = () => ConfirmAndMove(_textures, _texturesResult, "texture(s)", "Moving unused textures", TexturesFixRoutine);
            _pool.FixLabel = "Migrate the legacy PoolManager to UnityUtils pooling (backed up first)";
            _pool.FixAction = ConfirmAndMigratePool;
            _slim.FixLabel = "Delete everything unused from the 2DxFX pack";
            _slim.FixAction = ConfirmAndSlim;
            _code.FixLabel = "Rewrite obsolete code (review the diff in version control)";
            _code.FixAction = ConfirmAndFixCode;
#if WAGENHEIMER_UNITYUTILS_IAP
            Register(_iap, "Remove unused IAP buttons", "Removing unused IAP buttons", IapFixRoutine);
#endif
        }

        private static void Register(Module module, string label, string title, Func<CleanupProgress, IEnumerator> routine)
        {
            module.FixLabel = label;
            module.FixTitle = title;
            module.FixRoutine = routine;
        }

        private void BuildProgressPanel()
        {
            _progressPanel = new VisualElement();
            _progressPanel.AddToClassList("progress-panel");
            _progressPanel.style.display = DisplayStyle.None;

            var headerRow = new VisualElement();
            headerRow.AddToClassList("progress-header");

            _progressTitle = new Label();
            _progressTitle.AddToClassList("progress-title");
            headerRow.Add(_progressTitle);

            _cancelButton = UnityUtilsUIStyle.CreateButton("Cancel", "btn-danger", () =>
            {
                CleanupRunner.Current?.RequestCancel();
                _cancelButton.SetEnabled(false);
                _progressStage.text = "Cancelling after the current asset...";
            });
            headerRow.Add(_cancelButton);
            _progressPanel.Add(headerRow);

            _progressStage = new Label();
            _progressStage.AddToClassList("progress-stage");
            _progressPanel.Add(_progressStage);

            _progressBar = new ProgressBar { lowValue = 0f, highValue = 100f };
            _progressBar.AddToClassList("progress-bar");
            _progressPanel.Add(_progressBar);

            _progressDetail = new Label();
            _progressDetail.AddToClassList("progress-detail");
            _progressPanel.Add(_progressDetail);

            _progressTime = new Label();
            _progressTime.AddToClassList("progress-time");
            _progressPanel.Add(_progressTime);
        }

        private static void AddSection(VisualElement parent, string title)
        {
            var label = new Label(title);
            label.AddToClassList("section-title");
            parent.Add(label);
        }

        private VisualElement BuildCard(Module module, string description, Action<VisualElement> addButtons)
        {
            var card = new VisualElement();
            card.AddToClassList("card");

            var header = new VisualElement();
            header.AddToClassList("card-header");

            var title = new Label(module.Title);
            title.AddToClassList("card-title");
            header.Add(title);

            module.Badge = UnityUtilsUIStyle.CreateBadge("Not scanned", "badge-info");
            header.Add(module.Badge);
            card.Add(header);

            var subtitle = new Label(description);
            subtitle.AddToClassList("card-subtitle");
            subtitle.style.whiteSpace = WhiteSpace.Normal;
            subtitle.style.marginBottom = 8;
            card.Add(subtitle);

            var bar = new VisualElement();
            bar.AddToClassList("action-toolbar");
            bar.style.marginTop = 0;
            bar.style.borderTopWidth = 0;
            addButtons(bar);
            card.Add(bar);

            module.Results = new VisualElement();
            module.Results.AddToClassList("scan-result-panel");
            module.Results.style.display = DisplayStyle.None;
            card.Add(module.Results);

            return card;
        }

        #endregion

        #region Task orchestration

        private void StartTask(string title, Func<CleanupProgress, IEnumerator> routine)
        {
            if (CleanupRunner.IsBusy)
            {
                SetStatus("Another cleanup task is still running. Wait for it to finish or cancel it.");
                return;
            }

            var progress = CleanupRunner.Start(title, routine, OnTaskFinished);
            if (progress != null)
                BindProgress(progress);
        }

        private void BindProgress(CleanupProgress progress)
        {
            UnbindProgress();
            if (progress == null) return;

            _boundProgress = progress;
            _boundProgress.Changed += RefreshProgressPanel;

            _progressPanel.style.display = DisplayStyle.Flex;
            _cancelButton.SetEnabled(true);
            SetInteractive(false);
            RefreshProgressPanel();
        }

        private void UnbindProgress()
        {
            if (_boundProgress != null)
                _boundProgress.Changed -= RefreshProgressPanel;

            _boundProgress = null;
        }

        private void RefreshProgressPanel()
        {
            var progress = _boundProgress;
            if (progress == null) return;

            _progressTitle.text = progress.Title;

            _progressStage.text = progress.StageCount > 1
                ? $"Step {progress.StageIndex + 1} of {progress.StageCount}  -  {progress.Stage}"
                : progress.Stage;

            _progressBar.value = progress.Fraction * 100f;
            _progressBar.title = progress.ItemsTotal > 0
                ? $"{progress.ItemsDone} / {progress.ItemsTotal}"
                : string.Empty;

            _progressDetail.text = progress.Detail;

            var eta = progress.EtaSeconds;
            _progressTime.text = eta.HasValue
                ? $"Elapsed {CleanupProgress.FormatDuration(progress.ElapsedSeconds)}  -  about {CleanupProgress.FormatDuration(eta.Value)} left"
                : $"Elapsed {CleanupProgress.FormatDuration(progress.ElapsedSeconds)}";
        }

        private void OnTaskFinished(CleanupProgress progress)
        {
            UnbindProgress();
            _progressPanel.style.display = DisplayStyle.None;
            SetInteractive(true);

            if (_showFindingsFixResult)
                _showFindingsFixResult = false; // Keep the "re-saved" result card visible.
            else
                RefreshFindings();

            RefreshHealth();

            if (progress.Failed)
                SetStatus($"'{progress.Title}' failed. See the Console for details.");
            else if (progress.WasCancelled)
                SetStatus($"'{progress.Title}' was cancelled. Anything already processed was kept; results show what was done so far.");
        }

        private void SetInteractive(bool enabled)
        {
            _actionRow.SetEnabled(enabled);
            _content.SetEnabled(enabled);
        }

        #endregion

        #region Scan tasks

        private void StartFullScan()
        {
            StartTask("Scanning the whole project", FullScanRoutine);
        }

        private IEnumerator FullScanRoutine(CleanupProgress p)
        {
#if WAGENHEIMER_UNITYUTILS_IAP
            p.SetStageCount(16);
#else
            p.SetStageCount(15);
#endif
            yield return UpgradeScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return OldAssetsScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return MaterialsScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return AudioScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return ScriptsScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return TmpScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return AnimScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return LegacyScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return CodeScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return SlimScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return PoolScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return SamplesScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return TexturesScanRoutine(p);
            if (p.CancelRequested) yield break;

            yield return SizeScanRoutine(p);
#if WAGENHEIMER_UNITYUTILS_IAP
            if (p.CancelRequested) yield break;

            yield return IapScanRoutine(p);
#endif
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

            yield return TMPCanvasRendererCleaner.ScanProjectRoutine(p, r => rScan = r);
            if (p.CancelRequested) yield break;

            yield return TMPTextContainerCleaner.ScanProjectRoutine(p, r => cScan = r);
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
                SetIssues(_slim, 0);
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

            var summary = ProjectUpgradeAudit.Fix(_upgradeResult);
            _upgradeResult = ProjectUpgradeAudit.Scan();
            SetIssues(_upgrade, _upgradeResult.Count);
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
            var steps = new List<KeyValuePair<string, Func<CleanupProgress, IEnumerator>>>();
            var summary = new List<string>();
            var stageParts = new List<int>();
            var stages = 0;

            if (_audio.Issues > 0)
            {
                steps.Add(Step("Removing duplicate AudioListeners", AudioFixRoutine));
                summary.Add($"- {_audio.Issues} duplicate AudioListener(s)");
                stages += 2; stageParts.Add(2);
            }

            if (_scripts.Issues > 0)
            {
                steps.Add(Step("Removing missing scripts", ScriptsFixRoutine));
                summary.Add($"- {_scripts.Issues} missing script(s)");
                stages += 2; stageParts.Add(2);
            }

            if (_tmp.Issues > 0)
            {
                steps.Add(Step("Fixing TextMesh Pro redundancies", TmpFixAllRoutine));
                summary.Add($"- {_tmp.Issues} TextMesh Pro redundancy(ies)");
                stages += 2; stageParts.Add(2);
            }

            if (_anim.Issues > 0)
            {
                steps.Add(Step("Enabling Exit Time", p => AnimFixRoutine(p, AnimatorTransitionCleaner.FixMode.EnableExitTime)));
                summary.Add($"- {_anim.Issues} Animator transition(s) (Exit Time will be enabled)");
                stages += 1; stageParts.Add(1);
            }

            if (_findings.Issues > 0 && FixableFindingAssets() > 0)
            {
                steps.Add(Step("Re-saving assets reported by Unity", FindingsFixRoutine));
                summary.Add($"- {FixableFindingAssets()} asset(s) Unity reported as outdated (will be re-saved)");
                stages += 2; stageParts.Add(2);
            }

            if (_legacy.Issues > 0)
            {
                steps.Add(Step("Upgrading plugin metadata", LegacyPluginFixRoutine));
                summary.Add($"- {_legacy.Issues} legacy plugin meta file(s)");
                stages += 1; stageParts.Add(1);
            }

            if (_pool.Issues > 0 && _poolDetection != null && _poolDetection.CanRun)
            {
                steps.Add(Step("Migrating the legacy PoolManager", PoolFixRoutine));
                summary.Add($"- Legacy PoolManager ({_pool.Issues} item(s); backed up under Library/UnityUtilsPoolMigrationBackup)");
                stages += 1; stageParts.Add(1);
            }

            if (_samples.Issues > 0 && _samplesResult != null && _samplesResult.MovablePaths.Count > 0)
            {
                steps.Add(Step("Moving sample folders", SamplesFixRoutine));
                summary.Add($"- {_samples.Issues} unused sample/demo folder(s) (moved to {ProjectBloatAudit.BackupRoot}/)");
                stages += 1; stageParts.Add(1);
            }

            if (_textures.Issues > 0 && _texturesResult != null && _texturesResult.MovablePaths.Count > 0)
            {
                steps.Add(Step("Moving unused textures", TexturesFixRoutine));
                summary.Add($"- {_textures.Issues} unused texture(s) (moved to {ProjectBloatAudit.BackupRoot}/)");
                stages += 1; stageParts.Add(1);
            }

            if (_slim.Issues > 0)
            {
                steps.Add(Step("Slimming the 2DxFX pack", SlimFixRoutine));
                summary.Add($"- {_slim.Issues} unused 2DxFX item(s) (will be DELETED, ~{ThirdPartySlimResult.FormatBytes(_slimAudit != null ? _slimAudit.PendingBytes : 0)})");
                stages += 1; stageParts.Add(1);
            }

            if (_urp.Issues > 0)
            {
                steps.Add(Step("Converting 2DxFX shaders to URP", UrpFixRoutine));
                summary.Add($"- {_urp.Issues} 2DxFX shader(s) to convert to URP (originals backed up)");
                stages += 1; stageParts.Add(1);
            }

#if WAGENHEIMER_UNITYUTILS_IAP
            if (_iap.Issues > 0)
            {
                steps.Add(Step("Removing unused IAP buttons", IapFixRoutine));
                summary.Add($"- {_iap.Issues} unused IAP button(s)");
                stages += 1; stageParts.Add(1);
            }
#endif

            if (steps.Count == 0)
            {
                EditorUtility.DisplayDialog("Fix All Recommended",
                    "There is nothing to fix yet. Click 'Scan Everything' first; modules with issues will then be fixed here.",
                    "OK");
                return;
            }

            // Let the user pick which fixes to apply.
            CleanupFixPickerWindow.Open("Fix All Recommended", summary, chosen =>
            {
                if (chosen.Count == 0) return;

                var chosenSteps = new List<KeyValuePair<string, Func<CleanupProgress, IEnumerator>>>();
                var chosenStages = 0;
                foreach (var index in chosen)
                {
                    chosenSteps.Add(steps[index]);
                    chosenStages += stageParts[index];
                }

                StartTask("Applying selected fixes", p => RunStepsRoutine(p, chosenSteps, chosenStages));
            });
        }

        private static KeyValuePair<string, Func<CleanupProgress, IEnumerator>> Step(string name, Func<CleanupProgress, IEnumerator> routine)
        {
            return new KeyValuePair<string, Func<CleanupProgress, IEnumerator>>(name, routine);
        }

        private IEnumerator RunStepsRoutine(CleanupProgress p,
            List<KeyValuePair<string, Func<CleanupProgress, IEnumerator>>> steps, int stages)
        {
            p.SetStageCount(stages);

            foreach (var step in steps)
            {
                if (p.CancelRequested) yield break;

                yield return step.Value(p);
            }

            SetStatus("All recommended fixes were applied.");
        }

        #endregion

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
                _findings.Results.Clear();
                _findings.Results.style.display = DisplayStyle.None;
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

            RefreshHealth();
        }

        private void RefreshHealth()
        {
            if (_healthLabel == null) return;

            var modules = new[] { _audio, _scripts, _tmp, _anim, _legacy, _pool, _slim, _urp, _samples, _textures, _size, _iap, _findings, _code, _upgrade, _oldAssets, _materials };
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

            _healthLabel.text = scanned == 0
                ? "Nothing scanned yet. Click 'Scan Everything' to check the whole project."
                : withIssues == 0
                    ? $"{scanned} module(s) scanned: no issues found."
                    : $"{scanned} module(s) scanned: {totalIssues} issue(s) in {withIssues} module(s).";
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

                Func<CleanupProgress, IEnumerator> routine = module.FixRoutine;
                string title = module.FixTitle;
                string label = module.FixLabel;
                Action click = null;

                if (module == _findings)
                {
                    var fixable = FixableFindingAssets();
                    if (fixable == 0) continue;

                    label = $"Re-save {fixable} asset(s) Unity complained about";
                    click = ConfirmAndFixFindings;
                }
                else if (module.FixAction != null)
                {
                    click = module.FixAction;
                }
                else if (routine == null)
                {
                    continue;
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

                row.Add(UnityUtilsUIStyle.CreateButton("Fix", "btn-primary", click ?? (() => StartTask(title, routine))));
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
            var panel = module.Results;
            panel.Clear();
            panel.style.display = DisplayStyle.Flex;

            if (issueCount == 0)
            {
                var successBox = new VisualElement();
                successBox.AddToClassList("clean-success-banner");

                var successLabel = new Label($"✓ {successMsg}");
                successLabel.AddToClassList("clean-success-text");
                successBox.Add(successLabel);

                panel.Add(successBox);
                return;
            }

            // Recommended solution
            var solutionBox = new VisualElement();
            solutionBox.AddToClassList("solution-banner");

            var solTitle = new Label($"💡 {diagTitle} ({issueCount} found)");
            solTitle.AddToClassList("solution-title");
            solutionBox.Add(solTitle);

            var solDesc = new Label($"{diagDesc}\n\n{recDesc}");
            solDesc.AddToClassList("solution-desc");
            solutionBox.Add(solDesc);

            if ((fixRoutine != null || customFix != null) && !string.IsNullOrEmpty(fixBtnText))
            {
                var actionRow = new VisualElement();
                actionRow.AddToClassList("solution-action-row");

                var fixBtn = UnityUtilsUIStyle.CreateButton(fixBtnText, "btn-primary",
                    customFix ?? (() => StartTask(fixTitle, fixRoutine)));
                fixBtn.style.alignSelf = Align.FlexStart;
                actionRow.Add(fixBtn);

                solutionBox.Add(actionRow);
            }

            panel.Add(solutionBox);

            // Affected assets, each with a button that selects it in the Project window
            if (items == null || items.Count == 0) return;

            var listContainer = new ScrollView();
            listContainer.AddToClassList("items-list-container");

            foreach (var item in items)
            {
                var row = new VisualElement();
                row.AddToClassList("item-row");

                var content = new VisualElement();
                content.AddToClassList("item-content");

                var pathLabel = new Label($"{(item.IsScene ? "🎬 [Scene] " : item.IsPrefab ? "📦 [Prefab] " : "📄 ")}{item.AssetPath}");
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
            var panel = module.Results;
            panel.Clear();
            panel.style.display = DisplayStyle.Flex;

            var diffCard = new VisualElement();
            diffCard.AddToClassList("diff-card");

            var header = new VisualElement();
            header.AddToClassList("diff-header");

            var titleLabel = new Label(title);
            titleLabel.AddToClassList("diff-title");

            var badge = new Label(beforeCount > 0 ? $"{beforeCount} ➔ {afterCount} remaining" : "✓ Fully optimized");
            badge.AddToClassList("diff-stat-badge");

            header.Add(titleLabel);
            header.Add(badge);
            diffCard.Add(header);

            var desc = new Label(benefitDesc);
            desc.AddToClassList("diff-desc");
            diffCard.Add(desc);

            if (modifications != null && modifications.Count > 0)
            {
                var list = new ScrollView();
                list.AddToClassList("diff-list");

                foreach (var mod in modifications)
                {
                    var item = new Label($"• {mod.AssetPath} ➔ {mod.ActionTaken}");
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
