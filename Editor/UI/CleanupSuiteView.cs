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
    public partial class CleanupSuiteView : VisualElement
    {
        /// <summary>UI state of one cleaner card. Its results are also kept in <see cref="CleanupState"/> under <see cref="Id"/>.</summary>
        private sealed class Module
        {
            public readonly string Id;
            public readonly CleanupChecks.Info Info;
            public string Title;
            public Label Badge;
            public VisualElement Results;
            public int Issues = -1; // -1 = not scanned yet
            public string CleanText = "Clean";

            public Module(string id)
            {
                Id = id;
                Info = CleanupChecks.Get(id) ?? throw new ArgumentException("Unknown cleanup check " + id);
                Title = Info.Title;
                if (!string.IsNullOrEmpty(Info.CleanText)) CleanText = Info.CleanText;
            }

            /// <summary>Scans this check alone (null when it does not apply to this project, e.g. IAP without Purchasing).</summary>
            public Func<CleanupProgress, IEnumerator> ScanRoutine;

            /// <summary>The fix without its confirmation dialog: used by Fix All and by agents (CleanupSuite).</summary>
            public Func<CleanupProgress, IEnumerator> UnattendedFix;

            /// <summary>The fix needs what this session's scan found (not only the count): scan again after a reload.</summary>
            public bool FixNeedsScanData;

            /// <summary>Scanned since the last domain reload, so in-memory scan data (detections, paths) is there.</summary>
            public bool ScannedThisSession;

            // Fix buttons of the last live render; after a restore the module's registered fix is used instead.
            public Func<CleanupProgress, IEnumerator> LiveFix;
            public string LiveFixTitle;
            public Action LiveCustomFix;

            // The recommended fix, used by the suggestions list at the top of the tab.
            public string FixLabel;
            public string FixTitle;
            public Func<CleanupProgress, IEnumerator> FixRoutine;
            public Action FixAction; // used instead of FixRoutine when the fix needs a confirmation first
        }

        private readonly Module _audio = new Module("audio");
        private readonly Module _scripts = new Module("scripts");
        private readonly Module _tmp = new Module("tmp");
        private readonly Module _anim = new Module("anim");
        private readonly Module _legacy = new Module("legacy");
        private readonly Module _iap = new Module("iap");
        private readonly Module _findings = new Module("findings");
        private readonly Module _code = new Module("code");
        private readonly Module _slim = new Module("slim");
        private ThirdPartySlimAudit.Result _slimAudit;
        private readonly Module _pool = new Module("pool");
        private LegacyPoolMigrator.Detection _poolDetection;
        private readonly Module _urp = new Module("urp");
        private readonly Module _samples = new Module("samples");
        private readonly Module _textures = new Module("textures");
        private readonly Module _size = new Module("size");
        private readonly Module _upgrade = new Module("upgrade");
        private ProjectUpgradeAudit.Result _upgradeResult;
        private readonly Module _oldAssets = new Module("oldassets");
        private readonly Module _materials = new Module("materials");
        private ProjectBloatAudit.Result _samplesResult;
        private readonly Module _safeArea = new Module("safearea");
        private SafeAreaMigration.Detection _safeAreaDetection;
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

        private static CleanupSuiteView _engine;

        /// <summary>
        /// The one Cleanup view of this domain. The Hub shows it (so switching tabs keeps every result and the
        /// progress of a running task) and <see cref="CleanupSuite"/> runs checks through it for agents, even
        /// while no window is open.
        /// </summary>
        internal static CleanupSuiteView Engine => _engine ?? (_engine = new CleanupSuiteView());

        public CleanupSuiteView()
        {
            BuildUI();
            RestoreFromState();

            RegisterCallback<AttachToPanelEvent>(_ => OnAttached());
            RegisterCallback<DetachFromPanelEvent>(_ => OnDetached());

            // Findings captured earlier (for example by a menu-item scan) are shown right away.
            if (ConsoleFindings.All.Count > 0)
                RefreshFindings();
        }

        private void OnAttached()
        {
            CleanupRunner.TaskStarted += BindProgress;
            CleanupRunner.TaskFinished += OnTaskFinished;

            // A task started before this window was (re)opened, or by an agent, keeps showing its progress here.
            if (CleanupRunner.IsBusy)
            {
                BindProgress(CleanupRunner.Current);
                return;
            }

            if (_boundProgress == null)
            {
                _progressPanel.style.display = DisplayStyle.None;
                SetInteractive(true);
            }

            if (EditorPrefs.GetBool(AutoScanPref, false) && !SessionState.GetBool(AutoScanSession, false))
            {
                SessionState.SetBool(AutoScanSession, true);
                EditorApplication.delayCall += () =>
                {
                    if (!CleanupRunner.IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode)
                        StartFullScan();
                };
            }
        }

        private void OnDetached()
        {
            CleanupRunner.TaskStarted -= BindProgress;
            CleanupRunner.TaskFinished -= OnTaskFinished;
            UnbindProgress();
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
            var reportButton = UnityUtilsUIStyle.CreateButton("Open Report", "btn-secondary", OpenReport);
            reportButton.tooltip = "Library/UnityUtils/CleanupReport.md: every result, item and the command that fixes it (also read by AI agents).";
            _actionRow.Add(reportButton);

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

            BuildCard(_findings,
                "While scanning, the console fills with warnings about old assets. They are collected here, explained, and fixed by re-saving the affected files.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Re-save Affected Assets", "btn-primary", ConfirmAndFixFindings));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Clear List", "btn-secondary", () =>
                    {
                        ConsoleFindings.Clear();
                        RefreshFindings();
                    }));
                });

            BuildCard(_audio,
                "Finds scenes and prefabs that contain more than one AudioListener.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning AudioListeners", AudioScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Remove Duplicates", "btn-primary", () => StartTask("Removing duplicate AudioListeners", AudioFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Advanced: Keep Only Bootstrap Listener", "btn-danger", () => StartTask("Removing non-bootstrap AudioListeners", AudioRemoveNonBootstrapRoutine)));
                });
            BuildCard(_scripts,
                "Finds and removes MonoBehaviour components whose script is missing.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning missing scripts", ScriptsScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Remove Missing Scripts", "btn-primary", () => StartTask("Removing missing scripts", ScriptsFixRoutine)));
                });

            BuildCard(_tmp,
                "Removes redundant CanvasRenderers on world-space text and obsolete TextContainers.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning TextMesh Pro", TmpScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: CanvasRenderers", "btn-primary", () => StartTask("Removing redundant CanvasRenderers", TmpCanvasFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: TextContainers", "btn-primary", () => StartTask("Removing obsolete TextContainers", TmpContainerFixRoutine)));
                });
            BuildCard(_anim,
                "Audits Animator transitions that have neither a condition nor an exit time.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing Animator transitions", AnimScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Enable Exit Time", "btn-primary", () => StartTask("Enabling Exit Time", p => AnimFixRoutine(p, AnimatorTransitionCleaner.FixMode.EnableExitTime))));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Advanced: Remove Invalid Transitions", "btn-danger", () => StartTask("Removing invalid transitions", p => AnimFixRoutine(p, AnimatorTransitionCleaner.FixMode.Remove))));
                });

            BuildCard(_legacy,
                "Upgrades legacy plugin .meta files (PluginImporter version 1) so Unity 6 stops warning about them.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning plugin metadata", LegacyScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Upgrade Plugin Metadata", "btn-primary", () => StartTask("Upgrading plugin metadata", LegacyPluginFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Advanced: Resave Entire Project", "btn-danger", ConfirmAndModernizeProject));
                });
            BuildCard(_upgrade,
                "Reads the warnings Unity prints when the project opens: ProjectSettings saved in an old format, deprecated packages " +
                "(replaced or removed when nothing still needs them, together with old copies under Assets) and the deprecated Input Manager.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Reading Unity upgrade warnings", UpgradeScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Apply Upgrades", "btn-primary", ConfirmAndUpgrade));
                });

            BuildCard(_oldAssets,
                "Materials, meshes, controllers and other files saved below the minimum version this Unity supports, " +
                "found on disk and in the Editor log. Re-saving upgrades them.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning assets in an old format", OldAssetsScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Re-save Them", "btn-primary", ConfirmAndReserialize));
                });
            BuildCard(_materials,
                "Models still set to the External material location, which Unity no longer supports. The fix switches them " +
                "to In Prefab and remaps the materials already in the project.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning model materials", MaterialsScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Move to In Prefab", "btn-primary", ConfirmAndMigrateMaterials));
                });

            BuildCard(_samples,
                "Sample, Demo and Documentation folders of third-party packs that no scene, prefab, material or script outside them uses. They are MOVED to UnusedAssetsBackup (outside Assets), not deleted.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning sample folders", SamplesScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Move Out of Assets", "btn-primary", () => ConfirmAndMove(_samples, _samplesResult, "sample/demo folder(s)", "Moving sample folders", SamplesFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Ignore list...", "btn-secondary", CleanupIgnoreList.OpenFile));
                });
            BuildCard(_textures,
                "Textures no scene, prefab, material, animation, shader default or script string references. Resources, StreamingAssets, Editor and Plugins are never touched. They are MOVED to UnusedAssetsBackup, not deleted.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning unused textures", TexturesScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Move Out of Assets", "btn-primary", () => ConfirmAndMove(_textures, _texturesResult, "texture(s)", "Moving unused textures", TexturesFixRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Ignore list...", "btn-secondary", CleanupIgnoreList.OpenFile));
                });
            BuildCard(_size,
                "Resources folders above 10 MB (everything in them ships in the build) and the biggest assets of the last build report. Informational: decide what to shrink or move to Addressables.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing build size", SizeScanRoutine)));
                });

            BuildCard(_urp,
                "Used 2DxFX shaders that are not URP-compatible yet. Conversion backs the originals up first.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing the 2DxFX pack", SlimScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Convert to URP", "btn-primary", () => StartTask("Converting 2DxFX shaders to URP", UrpFixRoutine)));
                });
            BuildCard(_pool,
                "Detects the old Path-o-logical PoolManager (plugin folder, SpawnPool components, 'using PathologicalGames' in scripts) and migrates it to the UnityUtils pooling. Every changed file is backed up first.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning legacy PoolManager", PoolScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Migrate PoolManager", "btn-primary", ConfirmAndMigratePool));
                });
            BuildCard(_slim,
                "Keeps only what the project really uses from the 2DxFX pack: unused scripts, shaders, resources and the Examples, Doc and ExtraShaders folders are deleted, and editor-only resources are moved out of the build. Already-slim packs report nothing.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Auditing the 2DxFX pack", SlimScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Slim Now", "btn-primary", ConfirmAndSlim));
                });

            BuildCard(_code,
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
                });

            BuildCard(_iap,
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
                });

            BuildCard(_safeArea,
                "Old safe-area components (NotchSolution SafePadding, Lean GUI LeanSafeArea, PinToSafeArea) that Unity's own " +
                "Safe Area (uGUI 2.6, Unity 6.6+) replaces. Only exact matches are converted; scenes and prefabs are backed up " +
                "first and everything else is listed for a manual change. Check the result in the Device Simulator.",
                bar =>
                {
                    bar.Add(UnityUtilsUIStyle.CreateButton("Scan", "btn-secondary", () => StartTask("Scanning safe-area components", SafeAreaScanRoutine)));
                    bar.Add(UnityUtilsUIStyle.CreateButton("Fix: Switch to Unity Safe Area", "btn-primary", ConfirmAndMigrateSafeArea));
                });

            foreach (var group in CleanupChecks.Groups)
                if (_groups.TryGetValue(group, out var foldout))
                    scroll.Add(foldout);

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
            _upgrade.FixLabel = "Apply the Unity upgrades (manifest, ProjectSettings, deprecated packages)";
            _upgrade.FixAction = ConfirmAndUpgrade;
            _oldAssets.FixLabel = "Re-save assets saved in an old format";
            _oldAssets.FixAction = ConfirmAndReserialize;
            _materials.FixLabel = "Move External model materials to In Prefab";
            _materials.FixAction = ConfirmAndMigrateMaterials;
            _safeArea.FixLabel = "Switch old safe-area components to Unity's Safe Area (backed up first)";
            _safeArea.FixAction = ConfirmAndMigrateSafeArea;
            _findings.FixLabel = "Re-save the assets Unity complained about";
            _findings.FixAction = ConfirmAndFixFindings;
#if WAGENHEIMER_UNITYUTILS_IAP
            Register(_iap, "Remove unused IAP buttons", "Removing unused IAP buttons", IapFixRoutine);
#endif

            // Scan of each check alone, and its fix without the confirmation (Fix All and agents ask once, up front).
            Wire(_findings, null, FindingsFixRoutine);
            Wire(_audio, AudioScanRoutine, AudioFixRoutine);
            Wire(_scripts, ScriptsScanRoutine, ScriptsFixRoutine);
            Wire(_tmp, TmpScanRoutine, TmpFixAllRoutine);
            Wire(_anim, AnimScanRoutine, p => AnimFixRoutine(p, AnimatorTransitionCleaner.FixMode.EnableExitTime));
            Wire(_safeArea, SafeAreaScanRoutine, SafeAreaFixRoutine, needsScanData: true);
#if WAGENHEIMER_UNITYUTILS_IAP
            Wire(_iap, IapScanRoutine, IapFixRoutine);
#endif
            Wire(_upgrade, UpgradeScanRoutine, UpgradeFixRoutine, needsScanData: true);
            Wire(_oldAssets, OldAssetsScanRoutine, OldAssetsFixRoutine, needsScanData: true);
            Wire(_materials, MaterialsScanRoutine, MaterialsFixRoutine, needsScanData: true);
            Wire(_legacy, LegacyScanRoutine, LegacyPluginFixRoutine);
            Wire(_samples, SamplesScanRoutine, SamplesFixRoutine, needsScanData: true);
            Wire(_textures, TexturesScanRoutine, TexturesFixRoutine, needsScanData: true);
            Wire(_size, SizeScanRoutine, null);
            Wire(_urp, SlimScanRoutine, UrpFixRoutine);
            Wire(_pool, PoolScanRoutine, PoolFixRoutine, needsScanData: true);
            Wire(_slim, SlimScanRoutine, SlimFixRoutine, needsScanData: true);
            Wire(_code, CodeScanRoutine, CodeFixRoutine);
        }

        private static void Wire(Module module, Func<CleanupProgress, IEnumerator> scan, Func<CleanupProgress, IEnumerator> fix,
            bool needsScanData = false)
        {
            module.ScanRoutine = scan;
            module.UnattendedFix = fix;
            module.FixNeedsScanData = needsScanData;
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

        // Collapsible group per topic; the title shows how many issues it holds (see RefreshHealth).
        private readonly Dictionary<string, Foldout> _groups = new Dictionary<string, Foldout>();

        private Foldout GroupFor(string group)
        {
            if (_groups.TryGetValue(group, out var foldout)) return foldout;

            foldout = new Foldout { text = group, value = true };
            foldout.AddToClassList("cleanup-group");
            foldout.Q<Toggle>()?.AddToClassList("section-title");
            _groups[group] = foldout;
            return foldout;
        }

        private static void OpenReport()
        {
            if (!System.IO.File.Exists(CleanupReportWriter.MarkdownPath))
                CleanupReportWriter.Write(CleanupState.instance);
            EditorUtility.OpenWithDefaultApp(System.IO.Path.GetFullPath(CleanupReportWriter.MarkdownPath));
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

            GroupFor(module.Info.Group).Add(card);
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

            // Progress and completion come through CleanupRunner.TaskStarted / TaskFinished (see OnAttached),
            // the same way as for tasks an agent starts.
            if (CleanupRunner.Start(title, routine, null) == null)
                SetStatus("Could not start the task. See the Console.");
        }

        private void BindProgress(CleanupProgress progress)
        {
            if (progress != null && progress == _boundProgress) return;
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
            else if (ConsoleFindings.All.Count > 0)
                RefreshFindings(); // Only new findings: an empty list (after a reload) must not erase the saved ones.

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

    }
}
