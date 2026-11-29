using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Debug Log tab: AppLogSettings status and inline editor (upload to the Forge, debug button, release
    /// builds), the log files the game writes, and AppMemoryGuard's live memory line.
    /// </summary>
    public class DebugLogView : VisualElement
    {
        private const string SettingsAssetPath = "Assets/Resources/" + AppLogSettings.ResourcePath + ".asset";
        private const string LogFolder = "logs";
        private const string CurrentLog = "game-log.txt";
        private const string PreviousLog = "game-log-prev.txt";

        private readonly VisualElement _content;

        public DebugLogView()
        {
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;
            _content = new VisualElement();
            scroll.Add(_content);
            Add(scroll);
            Render();
        }

        /// <summary>One-line status for the Overview tab.</summary>
        internal static string Status(out Color color)
        {
            var settings = AssetDatabase.LoadAssetAtPath<AppLogSettings>(SettingsAssetPath);
            if (settings == null) { color = BootstrapUI.Muted; return "No AppLogSettings: logs are written, upload is off."; }
            if (settings.allowInReleaseBuilds) { color = BootstrapUI.Warn; return "Debug button and upload are on in release builds."; }
            color = settings.IsUsable ? BootstrapUI.Ok : BootstrapUI.Muted;
            return settings.IsUsable ? "Upload configured (development builds)." : "Upload off (no server URL or key).";
        }

        private void Render()
        {
            _content.Clear();
            _content.Add(BuildSettingsCard());
            _content.Add(BuildFilesCard());
            _content.Add(BuildMemoryCard());
        }

        private VisualElement BuildSettingsCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Device Log Settings",
                "AppFileLog writes every Unity log line to a file on the device and can send it to the AppDeployHub Forge.", out var body);
            var settings = AssetDatabase.LoadAssetAtPath<AppLogSettings>(SettingsAssetPath);
            if (settings == null)
            {
                body.Add(BootstrapUI.Muted11($"No settings asset at {SettingsAssetPath}. The log file is still written; the DEBUG button and the upload need it."));
                body.Add(UnityUtilsUIStyle.CreateButton("Create Settings Asset", "btn-primary", () => { AppLogSettingsMenu.CreateSettings(); Render(); }));
                return card;
            }

            body.Add(BootstrapUI.KeyValue("Asset", SettingsAssetPath, null, BootstrapUI.SmallButton("Select", () => BootstrapUI.Ping(settings))));
            body.Add(BootstrapUI.KeyValue("Upload", settings.IsUsable ? "✓ Configured" : "Off — set a server URL and an upload key",
                settings.IsUsable ? BootstrapUI.Ok : BootstrapUI.Muted));
            body.Add(BootstrapUI.KeyValue("Release builds", settings.allowInReleaseBuilds
                    ? "⚠ DEBUG button and upload ship in store builds"
                    : "✓ Development builds only", settings.allowInReleaseBuilds ? BootstrapUI.Warn : BootstrapUI.Ok));
            if (!string.IsNullOrWhiteSpace(settings.uploadKey))
                body.Add(BootstrapUI.Muted11("The upload key lives in a Resources asset, so it ships inside every build and can be extracted. " +
                                             "Treat it as public: the Forge should only accept log uploads with it and rate-limit them."));

            var editor = new InspectorElement(settings);
            editor.style.marginTop = 6;
            editor.RegisterCallback<SerializedPropertyChangeEvent>(_ => schedule.Execute(Render).StartingIn(300));
            body.Add(editor);
            return card;
        }

        private static VisualElement BuildFilesCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Log Files",
                "Written under persistentDataPath/logs. Play Mode uses this machine's folder; on a device use the DEBUG panel or the upload.", out var body);
            var folder = Path.Combine(Application.persistentDataPath, LogFolder);
            body.Add(BootstrapUI.KeyValue("Folder", folder, null,
                Directory.Exists(folder) ? BootstrapUI.SmallButton("Reveal", () => EditorUtility.RevealInFinder(folder)) : null));
            foreach (var (label, file) in new[] { ("Current run", CurrentLog), ("Previous run", PreviousLog) })
            {
                var path = Path.Combine(folder, file);
                var exists = File.Exists(path);
                body.Add(BootstrapUI.KeyValue(label, exists ? $"{file}  ({EditorUtility.FormatBytes(new FileInfo(path).Length)}, {File.GetLastWriteTime(path):g})" : $"{file} — not written yet",
                    exists ? (Color?)null : BootstrapUI.Muted,
                    exists ? BootstrapUI.SmallButton("Open", () => EditorUtility.OpenWithDefaultApp(path)) : null));
            }
            return card;
        }

        private static VisualElement BuildMemoryCard()
        {
            var card = UnityUtilsUIStyle.CreateCard("Memory Guard",
                "AppMemoryGuard starts by itself: on the OS low-memory warning it logs the numbers, unloads unused assets and collects garbage; " +
                "development builds log a memory line every 30 s.", out var body);
            var line = new Label(AppMemoryGuard.Describe());
            line.style.fontSize = 11;
            line.style.whiteSpace = WhiteSpace.Normal;
            body.Add(line);
            body.Add(UnityUtilsUIStyle.CreateButton("Refresh (Editor process)", "btn-secondary", () => line.text = AppMemoryGuard.Describe()));
            return card;
        }
    }
}
