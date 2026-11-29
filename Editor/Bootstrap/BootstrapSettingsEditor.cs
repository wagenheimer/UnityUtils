using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Inspector for <see cref="BootstrapSettings"/>: health summary, runtime-loading status, a scene
    /// picker that writes the scene name, Build Settings position, the persistent prefab list with
    /// per-prefab status, and the quick-check issues with their fixes. Refreshes on every edit and
    /// whenever the project changes; never opens scenes (the leak scan lives in the dashboard).
    /// </summary>
    [CustomEditor(typeof(BootstrapSettings))]
    public class BootstrapSettingsEditor : UnityEditor.Editor
    {
        private BootstrapSettings _settings;
        private Label _health;
        private VisualElement _banner;
        private VisualElement _sceneInfo;
        private VisualElement _prefabInfo;
        private VisualElement _issues;
        private ObjectField _scenePicker;
        private Button _fixAll;
        private DiagnosticReport _report;
        private bool _refreshQueued;

        public override VisualElement CreateInspectorGUI()
        {
            _settings = (BootstrapSettings)target;
            var root = new VisualElement();
            root.style.paddingLeft = root.style.paddingRight = 2;
            BootstrapUI.LoadStyles(root);

            root.Add(BuildHeader());
            root.Add(BuildSceneCard());
            root.Add(BuildPrefabCard());
            root.Add(BuildIssuesCard());

            root.RegisterCallback<SerializedPropertyChangeEvent>(_ => QueueRefresh(root));
            root.RegisterCallback<AttachToPanelEvent>(_ => EditorApplication.projectChanged += OnProjectChanged);
            root.RegisterCallback<DetachFromPanelEvent>(_ => EditorApplication.projectChanged -= OnProjectChanged);
            Refresh();
            return root;

            void OnProjectChanged() => QueueRefresh(root);
        }

        private void QueueRefresh(VisualElement root)
        {
            if (_refreshQueued) return;
            _refreshQueued = true;
            root.schedule.Execute(() =>
            {
                _refreshQueued = false;
                serializedObject.ApplyModifiedProperties();
                Refresh();
            }).StartingIn(150);
        }

        private VisualElement BuildHeader()
        {
            var box = new VisualElement();
            box.style.marginBottom = 6;
            var title = new Label("Bootstrap Settings");
            title.style.fontSize = 14;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            box.Add(title);
            box.Add(BootstrapUI.Muted11("Loads the bootstrap scene additively before any scene's Awake (BootstrapLoader), " +
                                        "so the persistent prefabs below exist in every scene you press Play on."));
            _health = new Label();
            _health.style.marginTop = 6;
            _health.style.unityFontStyleAndWeight = FontStyle.Bold;
            _health.style.whiteSpace = WhiteSpace.Normal;
            box.Add(_health);
            _banner = new VisualElement();
            box.Add(_banner);
            return box;
        }

        private VisualElement BuildSceneCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Bootstrap Scene", out var body);
            _scenePicker = new ObjectField("Scene") { objectType = typeof(SceneAsset), allowSceneObjects = false };
            _scenePicker.tooltip = "Pick the scene; its name is written to Bootstrap Scene Name.";
            _scenePicker.RegisterValueChangedCallback(e =>
            {
                if (e.newValue == null || e.newValue.name == _settings.BootstrapSceneName) return;
                serializedObject.Update();
                serializedObject.FindProperty(nameof(BootstrapSettings.BootstrapSceneName)).stringValue = e.newValue.name;
                serializedObject.ApplyModifiedProperties();
                Refresh();
            });
            body.Add(_scenePicker);
            body.Add(new PropertyField(serializedObject.FindProperty(nameof(BootstrapSettings.BootstrapSceneName)), "Scene Name"));

            _sceneInfo = new VisualElement();
            _sceneInfo.style.marginTop = 6;
            body.Add(_sceneInfo);

            var actions = BootstrapUI.Row();
            actions.style.marginTop = 4;
            actions.Add(BootstrapUI.SmallButton("Add Missing Prefabs", () => { BootstrapSceneTools.AddMissingPrefabsToBootstrapScene(); Refresh(); },
                "Instantiate the listed prefabs the scene does not contain yet; keeps everything else."));
            actions.Add(BootstrapUI.SmallButton("Rebuild Scene", () => { BootstrapSceneTools.CreateOrRebuildBootstrapScene(); Refresh(); },
                "Recreate the scene from the list (asks first if it exists)."));
            body.Add(actions);
            return card;
        }

        private VisualElement BuildPrefabCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Persistent Prefabs",
                "Session-long singletons. The first entry owns the AudioListener the cleaner keeps.", out var body);
            body.Add(new PropertyField(serializedObject.FindProperty(nameof(BootstrapSettings.PersistentPrefabs)), "Prefabs"));
            _prefabInfo = new VisualElement();
            _prefabInfo.style.marginTop = 6;
            body.Add(_prefabInfo);
            return card;
        }

        private VisualElement BuildIssuesCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Checks", "Quick check (no scene is opened). The dashboard's Full Scan also finds leaks in other scenes.", out var body);
            var toolbar = BootstrapUI.Row();
            _fixAll = UnityUtilsUIStyle.CreateButton("Fix Everything…", "btn-success", () =>
            {
                if (_report == null) return;
                BootstrapUI.FixEverything(_report);
                Refresh();
            });
            toolbar.Add(_fixAll);
            toolbar.Add(BootstrapUI.SmallButton("Refresh", Refresh));
            toolbar.Add(BootstrapUI.SmallButton("Open Dashboard", () => UnityUtilsHubWindow.Open(UnityUtilsHubWindow.Tab.Bootstrap)));
            body.Add(toolbar);
            _issues = new VisualElement();
            body.Add(_issues);
            return card;
        }

        private void Refresh()
        {
            if (_settings == null || _health == null) return;
            var status = BootstrapStatus.Capture(_settings);
            _report = BootstrapChecker.RunDiagnostics(status, includeDeepSceneScan: false);

            _health.text = _report.ErrorCount > 0 ? $"✗ {_report.ErrorCount} error(s), {_report.WarningCount} warning(s)"
                : _report.WarningCount > 0 ? $"⚠ {_report.WarningCount} warning(s)"
                : "✓ Ready";
            _health.style.color = _report.ErrorCount > 0 ? BootstrapUI.Bad : _report.WarningCount > 0 ? BootstrapUI.Warn : BootstrapUI.Ok;

            _banner.Clear();
            var used = BootstrapSceneTools.FindSettings();
            if (used != null && used != _settings)
                _banner.Add(Banner($"This is not the settings asset in use. Runtime and tools use '{AssetDatabase.GetAssetPath(used)}'.",
                    BootstrapUI.SmallButton("Select it", () => BootstrapUI.Ping(used))));

            _scenePicker.SetValueWithoutNotify(status.SceneExists ? AssetDatabase.LoadAssetAtPath<SceneAsset>(status.ScenePath) : null);
            _sceneInfo.Clear();
            _sceneInfo.Add(BootstrapUI.BuildOverview(status, Refresh, showSettingsRow: false));

            _prefabInfo.Clear();
            _prefabInfo.Add(BootstrapUI.BuildPrefabList(status));

            _fixAll.SetEnabled(_report.Items.Any(i => i.CanFix && i.FixAction != null));
            BootstrapUI.RenderDiagnostics(_issues, _report, showPassed: false, afterFix: Refresh);
        }

        private static VisualElement Banner(string text, Button action)
        {
            var row = BootstrapUI.Row();
            row.style.flexWrap = Wrap.NoWrap;
            row.style.marginTop = 4;
            row.style.paddingLeft = row.style.paddingRight = 6;
            row.style.paddingTop = row.style.paddingBottom = 4;
            row.style.backgroundColor = new Color(BootstrapUI.Warn.r, BootstrapUI.Warn.g, BootstrapUI.Warn.b, 0.15f);
            var label = new Label(text);
            label.style.flexGrow = 1;
            label.style.flexShrink = 1;
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.color = BootstrapUI.Warn;
            row.Add(label);
            row.Add(action);
            return row;
        }
    }
}
