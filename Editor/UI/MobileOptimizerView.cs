using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Dashboard tab for <see cref="MobileAssetOptimizer"/>: scan options, per-item fixes, "Fix All Safe"
    /// (warnings and errors only — Info items change device reach and stay manual) and the best-practice guide.
    /// </summary>
    public class MobileOptimizerView : VisualElement
    {
        private static readonly int[] MaxSizes = { 1024, 2048, 4096 };
        // v2: the default moved from 1024 to 2048; the old key kept 1024 for everyone who had opened the tab.
        private const string MaxSizePref = "Wagenheimer.MobileOptimizer.MaxSize.v2";

        private static readonly string[] CategoryOrder = { "Textures", "Audio", "Project", "Summary" };

        /// <summary>Last scan of any Mobile Optimizer view in this editor session (read by the Overview tab).</summary>
        internal static DiagnosticReport LastReport { get; private set; }
        internal static DateTime LastScanTime { get; private set; }

        private readonly MobileAssetOptimizer.Options _options = new();
        private DiagnosticReport _report;
        private Label _errorMetric;
        private Label _warnMetric;
        private Label _infoMetric;
        private VisualElement _results;
        private Label _status;
        private Button _fixAllBtn;

        public MobileOptimizerView()
        {
            _options.MaxTextureSize = EditorPrefs.GetInt(MaxSizePref, 2048);
            if (Array.IndexOf(MaxSizes, _options.MaxTextureSize) < 0) _options.MaxTextureSize = 2048;
            BuildUI();
        }

        private void BuildUI()
        {
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;

            var metrics = new VisualElement();
            metrics.AddToClassList("metrics-row");
            metrics.Add(UnityUtilsUIStyle.CreateMetricCard("Errors", "-", out _errorMetric));
            metrics.Add(UnityUtilsUIStyle.CreateMetricCard("Warnings", "-", out _warnMetric));
            metrics.Add(UnityUtilsUIStyle.CreateMetricCard("Info", "-", out _infoMetric));
            scroll.Add(metrics);

            var card = UnityUtilsUIStyle.CreateCard("Mobile Asset Optimizer",
                "Checks the textures, audio and Android settings that actually ship in the build (Build Settings scenes + Resources).",
                out var body);
            body.Add(BuildOptionsRow());

            var toolbar = new VisualElement();
            toolbar.AddToClassList("action-toolbar");
            toolbar.style.marginTop = 8;
            toolbar.Add(UnityUtilsUIStyle.CreateButton("Scan Build Assets", "btn-primary", RunScan));
            _fixAllBtn = UnityUtilsUIStyle.CreateButton("Fix Everything…", "btn-success", FixAllSafe);
            _fixAllBtn.SetEnabled(false);
            toolbar.Add(_fixAllBtn);
            body.Add(toolbar);

            _results = new VisualElement();
            _results.style.marginTop = 8;
            body.Add(_results);
            scroll.Add(card);

            scroll.Add(BuildBestPracticesCard());

            _status = new Label("Click 'Scan Build Assets'. Scanning resolves the build dependency graph and can take a few seconds.");
            _status.AddToClassList("status-box");
            scroll.Add(_status);
            Add(scroll);
        }

        private VisualElement BuildOptionsRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexWrap = Wrap.Wrap;
            row.style.alignItems = Align.Center;

            var android = new Toggle("Android") { value = _options.Android };
            android.RegisterValueChangedCallback(e => _options.Android = e.newValue);
            var ios = new Toggle("iOS") { value = _options.IOS };
            ios.RegisterValueChangedCallback(e => _options.IOS = e.newValue);

            var choices = MaxSizes.Select(s => s.ToString()).ToList();
            var maxSize = new PopupField<string>("Max texture size", choices, _options.MaxTextureSize.ToString());
            maxSize.RegisterValueChangedCallback(e =>
            {
                _options.MaxTextureSize = int.Parse(e.newValue);
                EditorPrefs.SetInt(MaxSizePref, _options.MaxTextureSize);
            });

            foreach (var element in new VisualElement[] { android, ios, maxSize })
            {
                element.style.marginRight = 16;
                row.Add(element);
            }
            return row;
        }

        private void RunScan()
        {
            if (!_options.Android && !_options.IOS)
            {
                _status.text = "Select at least one platform.";
                return;
            }

            try
            {
                EditorUtility.DisplayProgressBar("Mobile Optimizer", "Resolving build dependencies…", 0.3f);
                _report = MobileAssetOptimizer.Scan(_options);
                LastReport = _report;
                LastScanTime = DateTime.Now;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            Render();
        }

        private void Render()
        {
            _results.Clear();
            _errorMetric.text = _report.ErrorCount.ToString();
            _warnMetric.text = _report.WarningCount.ToString();
            _infoMetric.text = _report.InfoCount.ToString();
            _errorMetric.style.color = _report.ErrorCount > 0 ? new StyleColor(new Color(1f, 0.35f, 0.35f)) : new StyleColor(Color.white);
            _warnMetric.style.color = _report.WarningCount > 0 ? new StyleColor(new Color(1f, 0.7f, 0.2f)) : new StyleColor(Color.white);

            DiagnosticsUI.Render(_results, _report, showPassed: true, afterFix: RunScan, CategoryOrder);
            _fixAllBtn.SetEnabled(_report.Items.Any(i => i.CanFix && i.FixAction != null));
            _status.text = $"Scan completed: {_report.ErrorCount} errors, {_report.WarningCount} warnings, {_report.InfoCount} info.";
        }

        private static bool IsSafeFix(DiagnosticItem item) =>
            item.CanFix && item.FixAction != null && item.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error;

        private void FixAllSafe()
        {
            if (_report == null) return;
            // One pass: a rescan resolves the whole build graph. Info items (device reach, Read/Write…) ask on their own.
            DiagnosticsUI.FixEverything(_report, rescan: null, "Mobile Optimizer", maxPasses: 1, safeOnly: IsSafeFix);
            RunScan();
        }

        private static VisualElement BuildBestPracticesCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Mobile Best Practices",
                "What the optimizer enforces, and why.", out var body);

            AddPractice(body, "No crunch on mobile",
                "Crunch shrinks the download but is decompressed on the CPU when a scene loads. ASTC without crunch loads much faster.");
            AddPractice(body, "ASTC with a per-platform override",
                "ASTC 4x4 for UI sprites up to 1024px (sharp edges), 6x6 for big sprites/backgrounds and colour/mask maps, 5x5 for normal maps. " +
                "Without an override the project default applies (often legacy ETC). Uncompressed only for pixel art.");
            AddPractice(body, "Cap texture size at 2048",
                "2048 covers full-screen art on current phones and tablets. 4096 textures from asset-store packs are built for PC: 4x the memory of 2048. " +
                "Pick 1024 for small 3D props or low-end targets. Textures an older, stricter pass shrank can be restored (Info item).");
            AddPractice(body, "Read/Write off",
                "Read/Write keeps a CPU copy of the pixels next to the GPU one: double memory. Only textures your code reads pixel by pixel need it.");
            AddPractice(body, "No mipmaps on sprites/UI",
                "Sprites are drawn at screen size; mipmaps only add ~33% memory. Keep mipmaps on 3D textures.");
            AddPractice(body, "Pack UI sprites in Sprite Atlases",
                "Atlases reduce draw calls. Do not atlas single large images (backgrounds) — they waste page area for no batching gain. " +
                "Import the packed textures with compression None: the atlas compresses its own pages.");
            AddPractice(body, "Audio: Vorbis, stream long clips",
                "Music, ambience and voice (>= 20 s) stream with Load In Background; SFX stay Compressed In Memory at 22 kHz; avoid Decompress On Load above ~1 MB.");
            AddPractice(body, "Android: ASTC + ETC2, not ETC1",
                "With min SDK 24+ every device supports ETC2. ETC1 adds a full extra texture import per build and looks worse.");
            AddPractice(body, "Android: IL2CPP",
                "Google Play requires 64-bit builds, which need IL2CPP; it is also faster at runtime than Mono.");
            AddPractice(body, "Android: consider arm64 only",
                "ARMv7 doubles IL2CPP compile time and package size for a shrinking share of devices — decide from your Play Console audience.");
            AddPractice(body, "Measure on a device",
                "Editor numbers are indicative. Compare scene load times and memory (Memory Profiler) on a real phone before and after.");
            return card;
        }

        private static void AddPractice(VisualElement container, string title, string description)
        {
            var item = new VisualElement();
            item.style.marginBottom = 8;

            var t = new Label($"• {title}");
            t.style.fontSize = 12;
            t.style.unityFontStyleAndWeight = FontStyle.Bold;

            var d = new Label(description);
            d.style.fontSize = 11;
            d.style.color = new StyleColor(new Color(0.6f, 0.6f, 0.65f));
            d.style.whiteSpace = WhiteSpace.Normal;
            d.style.marginLeft = 10;

            item.Add(t);
            item.Add(d);
            container.Add(item);
        }
    }
}
