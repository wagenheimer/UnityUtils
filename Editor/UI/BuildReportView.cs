using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Reads Unity's report of the last player build (Library/LastBuild.buildreport): summary, size by asset
    /// type, the heaviest assets (filterable, with ping) and the slowest build steps.
    /// </summary>
    public class BuildReportView : VisualElement
    {
        private const string ReportPath = "Library/LastBuild.buildreport";
        private static readonly int[] TopCounts = { 50, 100, 250, 1000 };

        private readonly VisualElement _content;
        private List<(string path, string type, ulong size)> _assets = new List<(string, string, ulong)>();
        private string _filter = string.Empty;
        private int _top = 50;
        private VisualElement _assetList;

        public BuildReportView()
        {
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;
            _content = new VisualElement();
            scroll.Add(_content);
            Add(scroll);
            Reload();
        }

        /// <summary>Summary of the last build for the Overview tab, or null when there is no report.</summary>
        internal static string LastBuildSummary(out bool succeeded)
        {
            succeeded = false;
            var report = Load();
            if (report == null) return null;
            var s = report.summary;
            succeeded = s.result == BuildResult.Succeeded;
            return $"{s.platform} · {s.result} · {EditorUtility.FormatBytes((long)s.totalSize)} · {Ago(s.buildEndedAt)}";
        }

        internal static BuildReport Load()
        {
            if (!File.Exists(ReportPath)) return null;
            try
            {
                return InternalEditorUtility.LoadSerializedFileAndForget(ReportPath).OfType<BuildReport>().FirstOrDefault();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[UnityUtils] Could not read {ReportPath}: {ex.Message}");
                return null;
            }
        }

        private void Reload()
        {
            _content.Clear();
            var report = Load();
            if (report == null)
            {
                var card = UnityUtilsUIStyle.CreateCard("Build Report", out var body);
                body.Add(BootstrapUI.Muted11("No build report yet. Make a player build (any platform); Unity writes " +
                                             $"{ReportPath} and this tab reads it."));
                body.Add(UnityUtilsUIStyle.CreateButton("Reload", "btn-secondary", Reload));
                _content.Add(card);
                return;
            }

            _assets = report.packedAssets
                .SelectMany(p => p.contents)
                .Where(c => !string.IsNullOrEmpty(c.sourceAssetPath))
                .GroupBy(c => c.sourceAssetPath)
                .Select(g => (g.Key, g.First().type?.Name ?? "Unknown", (ulong)g.Sum(c => (long)c.packedSize)))
                .OrderByDescending(a => a.Item3)
                .ToList();

            _content.Add(BuildSummary(report));
            _content.Add(BuildByType());
            _content.Add(BuildLargest());
            _content.Add(BuildSteps(report));
        }

        private VisualElement BuildSummary(BuildReport report)
        {
            var s = report.summary;
            var card = UnityUtilsUIStyle.CreateCard("Last Build", $"Read from {ReportPath}.", out var body);
            var ok = s.result == BuildResult.Succeeded;
            body.Add(BootstrapUI.KeyValue("Result", $"{s.result}  ({s.totalErrors} errors, {s.totalWarnings} warnings)", ok ? BootstrapUI.Ok : BootstrapUI.Bad));
            body.Add(BootstrapUI.KeyValue("Platform", s.platform.ToString(), null));
            body.Add(BootstrapUI.KeyValue("Output size", EditorUtility.FormatBytes((long)s.totalSize), null));
            body.Add(BootstrapUI.KeyValue("Duration", $"{s.totalTime:hh\\:mm\\:ss}", null));
            body.Add(BootstrapUI.KeyValue("Finished", $"{s.buildEndedAt.ToLocalTime():g} ({Ago(s.buildEndedAt)})", null));
            body.Add(BootstrapUI.KeyValue("Output", s.outputPath, null,
                File.Exists(s.outputPath) || Directory.Exists(s.outputPath) ? BootstrapUI.SmallButton("Reveal", () => EditorUtility.RevealInFinder(s.outputPath)) : null,
                BootstrapUI.SmallButton("Reload", Reload)));
            body.Add(BootstrapUI.Muted11("Asset sizes below are their packed size inside the build, before the APK/AAB/IPA compression."));
            return card;
        }

        private VisualElement BuildByType()
        {
            var card = UnityUtilsUIStyle.CreateCard("Size by Type", out var body);
            var total = _assets.Aggregate(0UL, (sum, a) => sum + a.size);
            if (total == 0)
            {
                body.Add(BootstrapUI.Muted11("This build reported no packed assets."));
                return card;
            }

            foreach (var group in _assets.GroupBy(a => a.type).Select(g => (type: g.Key, size: g.Aggregate(0UL, (s, a) => s + a.size), count: g.Count()))
                         .OrderByDescending(g => g.size).Take(12))
            {
                var share = (float)group.size / total;
                var row = BootstrapUI.Row();
                row.style.flexWrap = Wrap.NoWrap;
                row.style.marginBottom = 3;
                var name = new Label($"{group.type} ({group.count})");
                name.style.width = 190;
                name.style.fontSize = 11;
                row.Add(name);
                var barBack = new VisualElement();
                barBack.style.flexGrow = 1;
                barBack.style.height = 8;
                barBack.style.backgroundColor = new Color(1, 1, 1, 0.06f);
                var bar = new VisualElement();
                bar.style.width = Length.Percent(share * 100f);
                bar.style.height = 8;
                bar.style.backgroundColor = BootstrapUI.Neutral;
                barBack.Add(bar);
                row.Add(barBack);
                var size = new Label($"{EditorUtility.FormatBytes((long)group.size)}  {share:P0}");
                size.style.width = 110;
                size.style.fontSize = 11;
                size.style.unityTextAlign = TextAnchor.MiddleRight;
                row.Add(size);
                body.Add(row);
            }
            return card;
        }

        private VisualElement BuildLargest()
        {
            var card = UnityUtilsUIStyle.CreateCard("Heaviest Assets", "Filter by path or type; Ping selects the asset.", out var body);
            var toolbar = BootstrapUI.Row();
            var filter = new TextField("Filter") { value = _filter };
            filter.style.flexGrow = 1;
            filter.RegisterValueChangedCallback(e => { _filter = e.newValue ?? string.Empty; RenderAssets(); });
            toolbar.Add(filter);
            var top = new PopupField<string>("Show", TopCounts.Select(t => t.ToString()).ToList(), _top.ToString());
            top.style.width = 160;
            top.RegisterValueChangedCallback(e => { _top = int.Parse(e.newValue); RenderAssets(); });
            toolbar.Add(top);
            body.Add(toolbar);
            _assetList = new VisualElement();
            body.Add(_assetList);
            RenderAssets();
            return card;
        }

        private void RenderAssets()
        {
            if (_assetList == null) return;
            _assetList.Clear();
            var matches = _assets.Where(a => _filter.Length == 0
                                             || a.path.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0
                                             || a.type.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            foreach (var (path, type, size) in matches.Take(_top))
            {
                var row = BootstrapUI.Row();
                row.AddToClassList("item-row");
                row.style.flexWrap = Wrap.NoWrap;
                var s = new Label(EditorUtility.FormatBytes((long)size));
                s.style.width = 80;
                s.style.fontSize = 11;
                s.style.unityFontStyleAndWeight = FontStyle.Bold;
                row.Add(s);
                var t = new Label(type);
                t.style.width = 110;
                t.style.fontSize = 11;
                t.style.color = BootstrapUI.Muted;
                row.Add(t);
                var p = new Label(path);
                p.style.flexGrow = 1;
                p.style.flexShrink = 1;
                p.style.fontSize = 11;
                p.style.whiteSpace = WhiteSpace.Normal;
                row.Add(p);
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset != null) row.Add(BootstrapUI.SmallButton("Ping", () => BootstrapUI.Ping(asset)));
                _assetList.Add(row);
            }
            if (matches.Count > _top)
                _assetList.Add(BootstrapUI.Muted11($"… {matches.Count - _top} more"));
            if (matches.Count == 0)
                _assetList.Add(BootstrapUI.Muted11("No asset matches the filter."));
        }

        private static VisualElement BuildSteps(BuildReport report)
        {
            var card = UnityUtilsUIStyle.CreateCard("Slowest Build Steps", out var body);
            foreach (var step in report.steps.Where(st => st.depth <= 1).OrderByDescending(st => st.duration).Take(10))
                body.Add(BootstrapUI.KeyValue($"{step.duration:mm\\:ss}", step.name, null));
            return card;
        }

        private static string Ago(DateTime utc)
        {
            var span = DateTime.UtcNow - utc;
            return span.TotalMinutes < 1 ? "just now"
                : span.TotalHours < 1 ? $"{span.TotalMinutes:0} min ago"
                : span.TotalDays < 1 ? $"{span.TotalHours:0} h ago"
                : $"{span.TotalDays:0} day(s) ago";
        }
    }
}
