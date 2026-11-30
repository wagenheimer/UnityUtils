using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Landing tab of the dashboard: one tile per module with its current state (Bootstrap quick check,
    /// last Mobile scan, last build, log settings) and a button to open it. Only cheap checks run here;
    /// slow scans stay in their own tab.
    /// </summary>
    public class OverviewView : VisualElement
    {
        private readonly Action<UnityUtilsHubWindow.Tab> _open;
        private readonly VisualElement _grid;

        public OverviewView(Action<UnityUtilsHubWindow.Tab> open)
        {
            _open = open;
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;

            var intro = BootstrapUI.Row();
            intro.style.marginBottom = 8;
            var text = BootstrapUI.Muted11("Project health at a glance. Tiles show cheap checks only; open a module for its full scan and fixes.");
            text.style.flexGrow = 1;
            intro.Add(text);
            intro.Add(BootstrapUI.SmallButton("Refresh", Render));
            scroll.Add(intro);

            _grid = BootstrapUI.Row();
            _grid.style.alignItems = Align.Stretch;
            scroll.Add(_grid);
            Add(scroll);
            Render();
        }

        private void Render()
        {
            _grid.Clear();

            var bootstrap = BootstrapChecker.RunDiagnostics(includeDeepSceneScan: false);
            _grid.Add(Tile("Bootstrap", UnityUtilsHubWindow.Tab.Bootstrap,
                HealthText(bootstrap, "Set up correctly"), HealthColor(bootstrap),
                "Persistent scene loaded before every scene's Awake."));

            var mobile = MobileOptimizerView.LastReport;
            _grid.Add(Tile("Mobile Optimizer", UnityUtilsHubWindow.Tab.MobileOptimizer,
                mobile == null ? "Not scanned in this session" : $"{HealthText(mobile, "Follows the mobile rules")} · scanned {MobileOptimizerView.LastScanTime:t}",
                mobile == null ? BootstrapUI.Muted : HealthColor(mobile),
                "Textures, audio and player settings of what ships in the build."));

            var build = BuildReportView.LastBuildSummary(out var succeeded);
            _grid.Add(Tile("Build Report", UnityUtilsHubWindow.Tab.BuildReport,
                build ?? "No build yet", build == null ? BootstrapUI.Muted : succeeded ? BootstrapUI.Ok : BootstrapUI.Bad,
                "Size by type and heaviest assets of the last player build."));

            _grid.Add(Tile("Debug Log", UnityUtilsHubWindow.Tab.DebugLog,
                DebugLogView.Status(out var logColor), logColor,
                "Device log file, upload to the Forge, memory guard."));

            AddRewiredHelperTile();

            _grid.Add(Tile("Project Cleanup", UnityUtilsHubWindow.Tab.Cleanup, "Run a scan in the tab", BootstrapUI.Muted,
                "Missing scripts, duplicate AudioListeners, TMP leftovers, unused textures, legacy serialization."));
            _grid.Add(Tile("Third-Party Slim", UnityUtilsHubWindow.Tab.ThirdPartySlimmer, "Run an audit in the tab", BootstrapUI.Muted,
                "How much of each vendor pack the project really uses; extract only what is used."));
            _grid.Add(Tile("Find References", UnityUtilsHubWindow.Tab.FindReferences, "Right-click any asset ▸ Find References", BootstrapUI.Muted,
                "Everything that points at an asset: dependencies, GUID and name."));
            _grid.Add(Tile("Pooling", UnityUtilsHubWindow.Tab.Pooling, "Open for pools and legacy migration", BootstrapUI.Muted,
                "PoolManager replacement, live counters, migration from the legacy API."));
        }

        private const string RewiredAuditType = "Wagenheimer.RewiredHelper.Editor.RewiredHelperAudit, Wagenheimer.RewiredHelper.Editor";
        private const string RewiredAuditSessionKey = "Wagenheimer.RewiredHelper.LastAudit";
        private const string RewiredDashboardMenu = "Tools/Wagenheimer/Rewired Helper/Dashboard...";

        /// <summary>
        /// Rewired Helper writes "fails|warnings|info|passed|HH:mm|scene" to SessionState after each audit, so its state shows
        /// here without UnityUtils referencing that package. Hidden when the package is not installed.
        /// </summary>
        private void AddRewiredHelperTile()
        {
            if (Type.GetType(RewiredAuditType) == null) return;

            var parts = SessionState.GetString(RewiredAuditSessionKey, string.Empty).Split('|');
            string status;
            Color color;
            if (parts.Length >= 6 && int.TryParse(parts[0], out var fails) && int.TryParse(parts[1], out var warnings))
            {
                status = (fails > 0 ? $"✗ {fails} failure(s), {warnings} warning(s)" : warnings > 0 ? $"⚠ {warnings} warning(s)" : "✓ Setup audit passes") +
                         $" · {parts[5]} at {parts[4]}";
                color = fails > 0 ? BootstrapUI.Bad : warnings > 0 ? BootstrapUI.Warn : BootstrapUI.Ok;
            }
            else
            {
                status = "Not audited in this session";
                color = BootstrapUI.Muted;
            }

            _grid.Add(Tile("Rewired Helper", () => EditorApplication.ExecuteMenuItem(RewiredDashboardMenu), status, color,
                "Input Manager, Event System, cursor, Escape routing and pause policy (opens its own dashboard)."));
        }

        private static string HealthText(DiagnosticReport report, string ok) =>
            report.ErrorCount > 0 ? $"✗ {report.ErrorCount} error(s), {report.WarningCount} warning(s)"
            : report.WarningCount > 0 ? $"⚠ {report.WarningCount} warning(s)"
            : $"✓ {ok}";

        private static Color HealthColor(DiagnosticReport report) =>
            report.ErrorCount > 0 ? BootstrapUI.Bad : report.WarningCount > 0 ? BootstrapUI.Warn : BootstrapUI.Ok;

        private VisualElement Tile(string title, UnityUtilsHubWindow.Tab tab, string status, Color statusColor, string description) =>
            Tile(title, () => _open(tab), status, statusColor, description);

        private VisualElement Tile(string title, Action open, string status, Color statusColor, string description)
        {
            var card = UnityUtilsUIStyle.CreateCard(title, out var body);
            card.style.width = 300;
            card.style.flexGrow = 1;
            card.style.marginRight = 8;

            var s = new Label(status);
            s.style.color = statusColor;
            s.style.unityFontStyleAndWeight = FontStyle.Bold;
            s.style.whiteSpace = WhiteSpace.Normal;
            s.style.marginBottom = 4;
            body.Add(s);
            body.Add(BootstrapUI.Muted11(description));

            var openButton = UnityUtilsUIStyle.CreateButton("Open", "btn-secondary", open);
            openButton.style.marginTop = 6;
            openButton.style.alignSelf = Align.FlexStart;
            body.Add(openButton);
            return card;
        }
    }
}
