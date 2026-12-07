using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Bootstrap tab of the Unity Utils dashboard: health metrics, a setup overview (settings asset,
    /// runtime loading, scene, Build Settings order), the persistent prefab table, grouped diagnostics
    /// with per-item Show/Fix, "Fix Everything", and the scene operations.
    /// </summary>
    public class BootstrapCheckerView : VisualElement
    {
        private const string ShowPassedPref = "Wagenheimer.Bootstrap.ShowPassed";

        private BootstrapStatus _status;
        private DiagnosticReport _report;
        private bool _deepScanned;
        private Label _errorMetric;
        private Label _warnMetric;
        private Label _infoMetric;
        private Label _passMetric;
        private Label _health;
        private VisualElement _overview;
        private VisualElement _prefabs;
        private VisualElement _layout;
        private VisualElement _results;
        private Label _statusLabel;
        private Button _fixAllBtn;
        private bool _showPassed;

        public BootstrapCheckerView()
        {
            _showPassed = EditorPrefs.GetBool(ShowPassedPref, false);
            BuildUI();
            RunCheck(includeDeepScan: false);
        }

        private void BuildUI()
        {
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;

            var metrics = new VisualElement();
            metrics.AddToClassList("metrics-row");
            metrics.Add(UnityUtilsUIStyle.CreateMetricCard("Errors", "0", out _errorMetric));
            metrics.Add(UnityUtilsUIStyle.CreateMetricCard("Warnings", "0", out _warnMetric));
            metrics.Add(UnityUtilsUIStyle.CreateMetricCard("Info", "0", out _infoMetric));
            metrics.Add(UnityUtilsUIStyle.CreateMetricCard("Passed", "0", out _passMetric));
            scroll.Add(metrics);

            _health = new Label();
            _health.style.unityFontStyleAndWeight = FontStyle.Bold;
            _health.style.marginBottom = 8;
            _health.style.whiteSpace = WhiteSpace.Normal;
            scroll.Add(_health);

            scroll.Add(UnityUtilsUIStyle.CreateCard("Setup",
                "What BootstrapLoader will do at runtime, and where everything lives.", out _overview));
            scroll.Add(UnityUtilsUIStyle.CreateCard("Persistent Prefabs",
                "Each prefab is instantiated once in the bootstrap scene and lives for the whole session.", out _prefabs));
            scroll.Add(UnityUtilsUIStyle.CreateCard("Scene Layout",
                "The correct layout: MasterAudio, each Playlist Controller and the managers are separate ROOT objects of the bootstrap scene, " +
                "never children of one another. Sound Groups stay inside MasterAudio.", out _layout));
            scroll.Add(BuildDiagnosticsCard());
            scroll.Add(BuildOperationsCard());

            _statusLabel = new Label();
            _statusLabel.AddToClassList("status-box");
            scroll.Add(_statusLabel);
            Add(scroll);
        }

        private VisualElement BuildDiagnosticsCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Diagnostics",
                "Quick Check reads the project without opening scenes. Full Scan also opens every scene to find leaked persistent prefabs.",
                out var body);

            var toolbar = new VisualElement();
            toolbar.AddToClassList("action-toolbar");
            toolbar.style.marginTop = 0;
            toolbar.style.borderTopWidth = 0;
            toolbar.Add(UnityUtilsUIStyle.CreateButton("Quick Check", "btn-secondary", () => RunCheck(false)));
            toolbar.Add(UnityUtilsUIStyle.CreateButton("Full Scan", "btn-primary", () => RunCheck(true)));
            _fixAllBtn = UnityUtilsUIStyle.CreateButton("Fix Everything…", "btn-success", FixEverything);
            toolbar.Add(_fixAllBtn);

            var showPassed = new Toggle("Show passed") { value = _showPassed };
            showPassed.style.marginLeft = 12;
            showPassed.RegisterValueChangedCallback(e =>
            {
                _showPassed = e.newValue;
                EditorPrefs.SetBool(ShowPassedPref, _showPassed);
                RenderResults();
            });
            toolbar.Add(showPassed);
            body.Add(toolbar);

            _results = new VisualElement();
            _results.style.marginTop = 4;
            body.Add(_results);
            return card;
        }

        private VisualElement BuildOperationsCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Operations", "Manual tools. Destructive ones ask first.", out var body);
            body.Add(OpsGroup("Scene",
                UnityUtilsUIStyle.CreateButton("Add Missing Prefabs", "btn-primary", () => { BootstrapSceneTools.AddMissingPrefabsToBootstrapScene(); RunCheck(false); }),
                UnityUtilsUIStyle.CreateButton("Rebuild Scene From List", "btn-secondary", () => { BootstrapSceneTools.CreateOrRebuildBootstrapScene(); RunCheck(false); }),
                UnityUtilsUIStyle.CreateButton("Open Bootstrap Scene", "btn-secondary", () => { if (_status?.SceneExists == true) BootstrapUI.OpenScene(_status.ScenePath); })));
            body.Add(OpsGroup("Leaks",
                UnityUtilsUIStyle.CreateButton("Remove From Other Scenes", "btn-danger", () => { BootstrapSceneTools.RemoveFromOtherScenes(); RunCheck(true); }),
                UnityUtilsUIStyle.CreateButton("Remove From Active Scene", "btn-secondary", () => { BootstrapSceneTools.RemoveFromActiveScene(); RunCheck(false); })));
            body.Add(OpsGroup("Settings",
                UnityUtilsUIStyle.CreateButton("Select Settings Asset", "btn-secondary", () =>
                {
                    if (_status?.Settings != null) BootstrapUI.Ping(_status.Settings);
                    else { BootstrapSceneTools.CreateSettingsAsset(); RunCheck(false); }
                })));
            return card;
        }

        private static VisualElement OpsGroup(string label, params Button[] buttons)
        {
            var row = BootstrapUI.Row();
            row.style.marginBottom = 6;
            var l = new Label(label);
            l.style.width = 70;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.fontSize = 11;
            row.Add(l);
            foreach (var b in buttons)
            {
                b.AddToClassList("ops-btn");
                row.Add(b);
            }
            return row;
        }

        public void RunCheck(bool includeDeepScan = true)
        {
            _status = BootstrapStatus.Capture();
            _report = BootstrapChecker.RunDiagnostics(_status, includeDeepScan);
            _deepScanned = includeDeepScan;
            // Full Scan re-captures: scenes were opened and restored.
            if (includeDeepScan) _status = BootstrapStatus.Capture();

            _overview.Clear();
            _overview.Add(BootstrapUI.BuildOverview(_status, () => RunCheck(false)));
            _prefabs.Clear();
            _prefabs.Add(BootstrapUI.BuildPrefabList(_status));
            _layout.Clear();
            _layout.Add(BootstrapUI.BuildSceneLayout(_status, () => RunCheck(false)));
            RenderResults();
        }

        private void RenderResults()
        {
            if (_report == null) return;
            _errorMetric.text = _report.ErrorCount.ToString();
            _warnMetric.text = _report.WarningCount.ToString();
            _infoMetric.text = _report.InfoCount.ToString();
            _passMetric.text = _report.PassCount.ToString();
            _errorMetric.style.color = _report.ErrorCount > 0 ? BootstrapUI.Bad : Color.white;
            _warnMetric.style.color = _report.WarningCount > 0 ? BootstrapUI.Warn : Color.white;
            _passMetric.style.color = BootstrapUI.Ok;

            _health.text = _report.ErrorCount > 0 ? $"✗ Bootstrap will not work correctly: {_report.ErrorCount} error(s) to fix."
                : _report.WarningCount > 0 ? $"⚠ Works, with {_report.WarningCount} warning(s)."
                : "✓ Bootstrap is set up correctly." + (_deepScanned ? string.Empty : " Run Full Scan to also check other scenes for leaks.");
            _health.style.color = _report.ErrorCount > 0 ? BootstrapUI.Bad : _report.WarningCount > 0 ? BootstrapUI.Warn : BootstrapUI.Ok;

            _fixAllBtn.SetEnabled(_report.Items.Any(i => i.CanFix && i.FixAction != null));
            BootstrapUI.RenderDiagnostics(_results, _report, _showPassed, () => RunCheck(false));
            _statusLabel.text = $"{(_deepScanned ? "Full scan" : "Quick check")}: {_report.ErrorCount} errors, {_report.WarningCount} warnings, " +
                                $"{_report.InfoCount} info, {_report.PassCount} passed.";
        }

        private void FixEverything()
        {
            if (_report == null) return;
            BootstrapUI.FixEverything(_report);
            RunCheck(_deepScanned);
        }
    }
}
