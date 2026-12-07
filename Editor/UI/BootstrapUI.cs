using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// UI Toolkit building blocks shared by the Bootstrap dashboard tab and the
    /// <see cref="BootstrapSettings"/> inspector: chips, the setup overview, prefab rows,
    /// diagnostic rows grouped by category, and the multi-pass "Fix Everything" runner.
    /// </summary>
    internal static partial class BootstrapUI
    {
        public static readonly Color Ok = new Color(0.30f, 0.80f, 0.50f);
        public static readonly Color Warn = new Color(0.95f, 0.70f, 0.20f);
        public static readonly Color Bad = new Color(0.95f, 0.38f, 0.38f);
        public static readonly Color Neutral = new Color(0.45f, 0.62f, 0.95f);
        public static readonly Color Muted = new Color(0.62f, 0.64f, 0.70f);

        private static readonly string[] CategoryOrder = { "Settings", "Scene", "Build Settings", "Prefabs", "Persistence", "Scene Cleanliness" };

        /// <summary>Adds the dashboard stylesheet so cards, rows and badges look the same in an inspector.</summary>
        public static void LoadStyles(VisualElement root)
        {
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>("Packages/com.wagenheimer.unityutils/Editor/UI/UnityUtilsCommon.uss");
            if (sheet == null)
            {
                var guid = AssetDatabase.FindAssets("UnityUtilsCommon t:StyleSheet").FirstOrDefault();
                if (guid != null) sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(guid));
            }
            if (sheet != null) root.styleSheets.Add(sheet);
        }

        // ---------- Small pieces ----------

        public static Label Chip(string text, Color color, string tooltip = null)
        {
            var chip = new Label(text) { tooltip = tooltip };
            chip.style.fontSize = 10;
            chip.style.color = color;
            chip.style.backgroundColor = new Color(color.r, color.g, color.b, 0.14f);
            chip.style.borderTopLeftRadius = chip.style.borderTopRightRadius =
                chip.style.borderBottomLeftRadius = chip.style.borderBottomRightRadius = 3;
            chip.style.paddingLeft = chip.style.paddingRight = 5;
            chip.style.paddingTop = chip.style.paddingBottom = 1;
            chip.style.marginRight = 4;
            chip.style.marginBottom = 2;
            return chip;
        }

        public static Button SmallButton(string text, Action onClick, string tooltip = null)
        {
            var btn = UnityUtilsUIStyle.CreateButton(text, "btn-secondary", onClick);
            btn.tooltip = tooltip;
            btn.style.marginLeft = 4;
            btn.style.paddingLeft = btn.style.paddingRight = 6;
            return btn;
        }

        public static Label Muted11(string text)
        {
            var label = new Label(text);
            label.style.fontSize = 11;
            label.style.color = Muted;
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        public static VisualElement Row()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.flexWrap = Wrap.Wrap;
            return row;
        }

        public static void Ping(UnityEngine.Object target)
        {
            if (target == null) return;
            Selection.activeObject = target;
            EditorGUIUtility.PingObject(target);
        }

        /// <summary>Key/value line: bold key, value text with a status colour, trailing buttons.</summary>
        public static VisualElement KeyValue(string key, string value, Color? color, params Button[] buttons)
        {
            var row = Row();
            row.style.marginBottom = 4;
            row.style.flexWrap = Wrap.NoWrap;

            var k = new Label(key);
            k.style.width = 120;
            k.style.flexShrink = 0;
            k.style.unityFontStyleAndWeight = FontStyle.Bold;
            k.style.fontSize = 11;
            row.Add(k);

            var v = new Label(value);
            v.style.flexGrow = 1;
            v.style.flexShrink = 1;
            v.style.whiteSpace = WhiteSpace.Normal;
            v.style.fontSize = 11;
            if (color.HasValue) v.style.color = color.Value;
            row.Add(v);

            foreach (var b in buttons.Where(b => b != null)) row.Add(b);
            return row;
        }

        // ---------- Overview ----------

        public static VisualElement BuildOverview(BootstrapStatus s, Action refresh, bool showSettingsRow = true)
        {
            var root = new VisualElement();
            if (s.Settings == null)
            {
                root.Add(KeyValue("Settings", "No BootstrapSettings asset — nothing is loaded before your scenes.", Bad,
                    SmallButton("Create", () => { BootstrapSceneTools.CreateSettingsAsset(); refresh(); })));
                return root;
            }

            if (showSettingsRow)
                root.Add(KeyValue("Settings", s.SettingsPath + (s.AllSettingsPaths.Length > 1 ? $"  (+{s.AllSettingsPaths.Length - 1} other)" : string.Empty),
                    s.AllSettingsPaths.Length > 1 ? Warn : (Color?)null, SmallButton("Select", () => Ping(s.Settings))));

            root.Add(KeyValue("Runtime load", s.IsRuntimeLoadable
                    ? $"✓ Resources.Load(\"{s.RuntimeResourcePath}\") before the first scene's Awake"
                    : "✗ Not under a Resources path the loader asks for — nothing loads in Play or builds", s.IsRuntimeLoadable ? Ok : Bad));

            var sceneAsset = s.SceneExists ? AssetDatabase.LoadAssetAtPath<SceneAsset>(s.ScenePath) : null;
            root.Add(KeyValue("Bootstrap scene",
                string.IsNullOrWhiteSpace(s.SceneName) ? "✗ No scene name set"
                : s.SceneExists ? s.ScenePath + (s.ScenesWithSameName.Length > 1 ? $"  ({s.ScenesWithSameName.Length} scenes share this name)" : string.Empty)
                : $"✗ '{s.SceneName}' not found (would be created at {s.ScenePath})",
                !s.SceneExists ? Bad : s.ScenesWithSameName.Length > 1 ? Warn : (Color?)null,
                s.SceneExists ? SmallButton("Open", () => OpenScene(s.ScenePath)) : null,
                s.SceneExists ? SmallButton("Ping", () => Ping(sceneAsset)) : null));

            root.Add(KeyValue("Build Settings", BuildText(s, out var buildColor), buildColor,
                SmallButton("Build Profiles", OpenBuildSettings)));

            if (s.SceneExists && s.BuildEnabled)
                root.Add(Muted11($"Flow: Play any scene → BootstrapLoader adds '{s.SceneName}' additively → {s.ValidPrefabs.Count(p => !p.IsDuplicate)} persistent object(s) exist before your scene's Awake."));

            root.Add(BuildOrderList(s));
            return root;
        }

        private static string BuildText(BootstrapStatus s, out Color? color)
        {
            color = Bad;
            if (!s.SceneExists) return "—";
            if (s.BuildIndex < 0) return "✗ Not in Build Settings: builds start without persistent objects";
            if (!s.BuildEnabled) return $"✗ Index {s.BuildIndex} but disabled";
            if (s.IsFirstEnabled) return "✗ First scene: black screen at startup, move it after your startup scene";
            color = Ok;
            return $"✓ Index {s.BuildIndex}, loaded additively — builds start on '{Path.GetFileNameWithoutExtension(s.StartupScenePath)}'";
        }

        private static VisualElement BuildOrderList(BootstrapStatus s)
        {
            var box = Row();
            box.style.marginLeft = 120;
            box.style.marginBottom = 6;
            foreach (var b in s.BuildScenes.Where(b => b.Enabled).Take(10))
                box.Add(Chip($"{b.Index} {b.Name}", b.IsBootstrap ? Neutral : Muted, b.Path));
            var more = s.BuildScenes.Count(b => b.Enabled) - 10;
            if (more > 0) box.Add(Chip($"+{more}", Muted));
            return box;
        }

        public static void OpenScene(string path)
        {
            if (File.Exists(path) && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
        }

        private static void OpenBuildSettings()
        {
            if (!EditorApplication.ExecuteMenuItem("File/Build Profiles"))
                EditorApplication.ExecuteMenuItem("File/Build Settings...");
        }

        // ---------- Prefabs ----------

        public static VisualElement BuildPrefabList(BootstrapStatus s)
        {
            var root = new VisualElement();
            if (s.Settings == null) return root;
            if (s.Prefabs.Count == 0)
            {
                root.Add(Muted11("No persistent prefabs yet. Drag your session-long singletons (game manager, audio, music, UI root…) into Persistent Prefabs."));
                return root;
            }

            foreach (var p in s.Prefabs) root.Add(BuildPrefabRow(s, p));

            if (s.ExtraScenePrefabs.Count > 0)
            {
                var extra = Muted11($"Also in the bootstrap scene, not listed: {string.Join(", ", s.ExtraScenePrefabs.Select(Path.GetFileNameWithoutExtension))}");
                extra.style.color = Warn;
                extra.style.marginTop = 4;
                root.Add(extra);
            }
            return root;
        }

        private static VisualElement BuildPrefabRow(BootstrapStatus s, BootstrapStatus.PrefabInfo p)
        {
            var row = new VisualElement();
            row.AddToClassList("diag-row");
            row.style.paddingTop = row.style.paddingBottom = 4;

            var info = new VisualElement();
            info.style.flexGrow = 1;
            info.style.flexShrink = 1;

            var title = new Label(p.IsNull ? $"#{p.Index}  (empty slot)" : $"#{p.Index}  {p.Prefab.name}");
            title.AddToClassList("diag-title");
            if (p.IsNull) title.style.color = Bad;
            info.Add(title);

            if (!p.IsNull)
            {
                var chips = Row();
                if (p.IsCanonical) chips.Add(Chip("first", Neutral, "AudioListenerCleaner keeps this entry's AudioListener."));
                if (p.IsDuplicate) chips.Add(Chip("duplicate", Warn));
                else if (s.SceneExists) chips.Add(p.InBootstrapScene ? Chip("✓ in scene", Ok) : Chip("not in scene", Warn, "Listed but not instantiated in the bootstrap scene."));
                if (!p.IsPrefabAsset) chips.Add(Chip("not a prefab", Warn));
                if (p.MissingScripts > 0) chips.Add(Chip($"{p.MissingScripts} missing script(s)", Bad));
                if (p.HasAudioListener) chips.Add(Chip("AudioListener", Muted));
                if (p.HasCamera) chips.Add(Chip("Camera", Muted));
                if (p.HasEventSystem) chips.Add(Chip("EventSystem", Muted));
                if (p.HasCanvas) chips.Add(Chip("Canvas", Muted));
                info.Add(chips);
                info.Add(Muted11(p.Scripts.Length > 0 ? $"{p.Path}  ·  {string.Join(", ", p.Scripts)}" : p.Path));
            }
            row.Add(info);

            if (!p.IsNull)
            {
                var actions = new VisualElement();
                actions.style.flexDirection = FlexDirection.Row;
                actions.style.flexShrink = 0;
                actions.Add(SmallButton("Ping", () => Ping(p.Prefab)));
                actions.Add(SmallButton("Edit", () => AssetDatabase.OpenAsset(p.Prefab), "Open in Prefab Mode"));
                row.Add(actions);
            }
            return row;
        }

        // ---------- Diagnostics (shared renderer, Bootstrap category order) ----------

        public static void RenderDiagnostics(VisualElement container, DiagnosticReport report, bool showPassed, Action afterFix) =>
            DiagnosticsUI.Render(container, report, showPassed, afterFix, CategoryOrder);

        public static void FixEverything(DiagnosticReport report) =>
            DiagnosticsUI.FixEverything(report, () => BootstrapChecker.RunDiagnostics(includeDeepSceneScan: false), "Bootstrap");
    }
}
