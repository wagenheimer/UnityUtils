using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// "Where is this used?" for any asset: reverse dependencies of every asset (packages included), its GUID
    /// in any text file and its name in scripts/data files (<see cref="ProjectBloatAudit.FindReferences"/>).
    /// Also reachable from the Project window: right-click ▸ Find References (Unity Utils).
    /// </summary>
    public class FindReferencesView : VisualElement
    {
        private static Object _pending;

        private readonly ObjectField _target;
        private readonly VisualElement _results;
        private readonly Label _summary;
        private List<string> _found = new List<string>();

        [MenuItem("Assets/Find References (Unity Utils)", false, 30)]
        private static void FindFromProjectWindow()
        {
            _pending = Selection.activeObject;
            UnityUtilsHubWindow.Open(UnityUtilsHubWindow.Tab.FindReferences);
        }

        [MenuItem("Assets/Find References (Unity Utils)", true)]
        private static bool CanFindFromProjectWindow() =>
            Selection.activeObject != null && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(Selection.activeObject))
                                           && !AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(Selection.activeObject));

        public FindReferencesView()
        {
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;

            var card = UnityUtilsUIStyle.CreateCard("Find References",
                "Every asset, script or data file that points at an asset: dependencies (scenes, prefabs, materials, packages), " +
                "its GUID in any text file (.meta, ProjectSettings, USS…) and its name in code or data files (Resources.Load(\"name\"), atlases, JSON).",
                out var body);

            _target = new ObjectField("Asset") { objectType = typeof(Object), allowSceneObjects = false };
            body.Add(_target);

            var toolbar = BootstrapUI.Row();
            toolbar.style.marginTop = 6;
            toolbar.Add(UnityUtilsUIStyle.CreateButton("Use Selection", "btn-secondary", () => _target.value = Selection.activeObject));
            toolbar.Add(UnityUtilsUIStyle.CreateButton("Find", "btn-primary", Find));
            toolbar.Add(UnityUtilsUIStyle.CreateButton("Copy List", "btn-secondary", () =>
            {
                EditorGUIUtility.systemCopyBuffer = string.Join("\n", _found);
            }));
            body.Add(toolbar);

            _summary = new Label("Pick an asset and click Find. The search reads the whole project and can take a while on big projects.");
            _summary.style.marginTop = 8;
            _summary.style.whiteSpace = WhiteSpace.Normal;
            body.Add(_summary);

            _results = new VisualElement();
            _results.style.marginTop = 4;
            body.Add(_results);
            scroll.Add(card);
            Add(scroll);

            if (_pending != null)
            {
                _target.value = _pending;
                _pending = null;
                schedule.Execute(Find);
            }
        }

        private void Find()
        {
            var path = _target.value != null ? AssetDatabase.GetAssetPath(_target.value) : null;
            if (string.IsNullOrEmpty(path))
            {
                _summary.text = "Pick an asset from the Project window first.";
                return;
            }

            // The asset's own file (a script naming its class, a JSON naming itself) is not a reference.
            _found = ProjectBloatAudit.FindReferences(path).Where(e => Parse(e).file != path).ToList();
            Render(path);
        }

        private void Render(string path)
        {
            _results.Clear();
            if (_found.Count == 0)
            {
                _summary.text = $"✓ Nothing references '{path}'. It is only loaded if code builds its path at runtime " +
                                "(string concatenation, Addressables address) — check that before deleting.";
                _summary.style.color = BootstrapUI.Ok;
                return;
            }

            _summary.style.color = StyleKeyword.Null;
            var groups = _found.Select(Parse).GroupBy(f => f.kind).OrderBy(g => KindOrder(g.Key)).ToList();
            _summary.text = $"{_found.Count} reference(s) to '{path}': " + string.Join(", ", groups.Select(g => $"{g.Count()} {g.Key}"));

            foreach (var group in groups)
            {
                var header = new Label($"{group.Key.ToUpperInvariant()}  ·  {group.Count()}");
                header.AddToClassList("section-title");
                header.style.marginTop = 6;
                _results.Add(header);
                if (group.Key.StartsWith("name"))
                    _results.Add(BootstrapUI.Muted11("Name matches are text hits: confirm the code really loads this asset."));
                foreach (var (_, file) in group.OrderBy(g => g.file))
                    _results.Add(Row(file));
            }
        }

        private static (string kind, string file) Parse(string entry)
        {
            var close = entry.IndexOf(']');
            return close > 0 ? (entry.Substring(1, close - 1), entry.Substring(close + 1).Trim()) : ("other", entry);
        }

        private static int KindOrder(string kind) => kind == "dependency" ? 0 : kind == "guid" ? 1 : 2;

        private static VisualElement Row(string file)
        {
            var row = BootstrapUI.Row();
            row.AddToClassList("item-row");
            row.style.flexWrap = Wrap.NoWrap;
            var label = new Label(file);
            label.style.flexGrow = 1;
            label.style.flexShrink = 1;
            label.style.fontSize = 11;
            label.style.whiteSpace = WhiteSpace.Normal;
            row.Add(label);
            var asset = AssetDatabase.LoadMainAssetAtPath(file);
            if (asset != null)
            {
                row.Add(BootstrapUI.SmallButton("Ping", () => BootstrapUI.Ping(asset)));
                row.Add(BootstrapUI.SmallButton("Open", () => AssetDatabase.OpenAsset(asset)));
            }
            return row;
        }
    }
}
