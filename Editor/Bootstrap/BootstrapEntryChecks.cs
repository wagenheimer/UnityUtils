using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using UnityEditor;
using UnityEditor.SceneManagement;

using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Checks the entry-scene startup pattern: a clean scene at build index 0 that loads the bootstrap scene, waits for the
    /// game (<see cref="BootstrapReady"/>) and then loads the first content scene. Every finding says what is wrong, why it
    /// matters and the exact fix, so a person or an AI agent can repair the project without reading the package.
    /// Severity is Warning until <see cref="BootstrapSettings.RequireEntryScene"/> is on, then Error (and the build is blocked).
    /// </summary>
    internal static class BootstrapEntryChecks
    {
        internal const string Category = "Entry scene";
        private const string Rules = "Packages/com.wagenheimer.unityutils/docs/ENTRY_SCENE.md";
        private const int HeavySceneObjects = 30;

        public static void Run(DiagnosticReport report, BootstrapStatus status)
        {
            var settings = status.Settings;
            var severity = settings.RequireEntryScene ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
            var entryName = settings.EntrySceneName;

            if (string.IsNullOrWhiteSpace(entryName))
            {
                BootstrapChecker.Add(report, "entry-not-configured", Category, "No entry scene configured",
                    "Without an entry scene the first content scene runs its Awake before the persistent objects exist, so every game " +
                    "needs its own 'wait for Main' workarounds. The standard is: a clean scene at build index 0 (camera + BootstrapEntry) " +
                    "that loads the bootstrap, waits until the game is ready, then loads the first content scene. " +
                    "HOW TO FIX: press 'Create entry scene' (or Tools > Wagenheimer > Unity Utils > Bootstrap > Set Up Entry Scene). " +
                    "Then register what the game needs with BootstrapReady.Require(...) and delete the game's own wait loops. Rules: " + Rules + ".",
                    severity, BootstrapEntryTools.SetUpEntryScene, "Create entry scene", settings);
                return;
            }

            var entryPath = BootstrapSceneTools.ScenePathFor(entryName);
            if (!File.Exists(entryPath))
            {
                BootstrapChecker.Add(report, "entry-scene-missing", Category, $"Entry scene '{entryName}' not found",
                    $"The settings name '{entryName}' but no such scene exists. HOW TO FIX: press 'Create entry scene', or set Entry Scene Name " +
                    "to an existing clean scene. Rules: " + Rules + ".",
                    severity, BootstrapEntryTools.SetUpEntryScene, "Create entry scene", settings);
                return;
            }

            CheckBuildOrder(report, status, entryName, entryPath, severity);
            CheckSceneContent(report, settings, entryName, entryPath, severity);
            CheckFirstScene(report, status, settings, entryName, severity);
            CheckReadyHooks(report, severity);

            if (!settings.RequireEntryScene)
            {
                BootstrapChecker.Add(report, "entry-not-enforced", Category, "Entry scene is not enforced yet",
                    "The entry scene is configured but builds are not blocked when it breaks. Turn on Require Entry Scene once the game " +
                    "starts correctly through it, so a regression stops the build.",
                    DiagnosticSeverity.Info, () =>
                    {
                        settings.RequireEntryScene = true;
                        EditorUtility.SetDirty(settings);
                        AssetDatabase.SaveAssets();
                    }, "Require it", settings);
            }
        }

        private static void CheckBuildOrder(DiagnosticReport report, BootstrapStatus status, string entryName, string entryPath, DiagnosticSeverity severity)
        {
            var scenes = EditorBuildSettings.scenes;
            var index = Array.FindIndex(scenes, s => s.path == entryPath);
            var details = scenes.Where(s => s.enabled).Take(5).Select((s, i) => $"{i}: {Path.GetFileNameWithoutExtension(s.path)}").ToList();

            if (index < 0 || !scenes[index].enabled)
            {
                BootstrapChecker.Add(report, "entry-not-in-build", Category, $"Entry scene '{entryName}' is not an enabled Build Settings scene",
                    "A build cannot start on a scene that is not in Build Settings. HOW TO FIX: add it and put it first.",
                    severity, () => BootstrapEntryTools.MoveEntryToFront(entryPath), "Add as first", details: details);
                return;
            }

            var firstEnabled = scenes.FirstOrDefault(s => s.enabled);
            if (firstEnabled == null || firstEnabled.path != entryPath)
            {
                BootstrapChecker.Add(report, "entry-not-first", Category, $"Entry scene '{entryName}' is not the first scene",
                    "The first enabled scene is what the player opens. If it is not the entry, that scene runs before the bootstrap. " +
                    "HOW TO FIX: move the entry scene to build index 0.",
                    severity, () => BootstrapEntryTools.MoveEntryToFront(entryPath), "Move to index 0", details: details);
                return;
            }

            BootstrapChecker.Add(report, "entry-first", Category, $"'{entryName}' is the first scene in the build",
                "Builds open on the entry scene.", DiagnosticSeverity.Pass, details: details);
        }

        private static void CheckSceneContent(DiagnosticReport report, BootstrapSettings settings, string entryName, string entryPath, DiagnosticSeverity severity)
        {
            string yaml;
            try { yaml = File.ReadAllText(entryPath); }
            catch (IOException) { return; }

            var componentGuid = ScriptGuid("BootstrapEntry");
            var hasComponent = !string.IsNullOrEmpty(componentGuid) && yaml.Contains("guid: " + componentGuid);
            if (!hasComponent)
            {
                BootstrapChecker.Add(report, "entry-no-component", Category, $"'{entryName}' has no BootstrapEntry component",
                    "Without it nothing loads the bootstrap scene or the first content scene: the game stays on this scene. " +
                    "HOW TO FIX: add the BootstrapEntry component to an object of the scene (the 'Add component' button does it). " +
                    "If the scene has its own loader script (for example a PreLoading class that waits for Main and loads the menu), " +
                    "replace it with BootstrapEntry, move its 'wait until ready' conditions to BootstrapReady.Require(...) and, if it loads " +
                    "the menu through a loading screen with a fade, set BootstrapEntry.FirstSceneLoader to that loader.",
                    severity, () => BootstrapEntryTools.AddEntryComponent(entryPath), "Add component", AssetDatabase.LoadAssetAtPath<SceneAsset>(entryPath));
            }

            var objects = Regex.Matches(yaml, @"^--- !u!1 ", RegexOptions.Multiline).Count;
            if (objects > HeavySceneObjects)
            {
                BootstrapChecker.Add(report, "entry-heavy", Category, $"Entry scene has {objects} objects",
                    $"The entry scene must open fast and hold nothing the game depends on. More than {HeavySceneObjects} objects usually means " +
                    "gameplay, UI or services ended up here. HOW TO FIX: keep only camera, a background/logo and BootstrapEntry; move " +
                    "persistent singletons to the bootstrap scene (Persistent Prefabs) and everything else to the first content scene.",
                    DiagnosticSeverity.Warning, ping: AssetDatabase.LoadAssetAtPath<SceneAsset>(entryPath));
            }

            var leaked = new List<string>();
            foreach (var prefab in settings.PersistentPrefabs ?? Array.Empty<GameObject>())
            {
                if (prefab == null)
                    continue;

                var guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(prefab));
                if (!string.IsNullOrEmpty(guid) && yaml.Contains("guid: " + guid))
                    leaked.Add(prefab.name);
            }

            if (leaked.Count > 0)
            {
                BootstrapChecker.Add(report, "entry-has-persistent", Category, "Persistent prefabs are inside the entry scene",
                    "These prefabs belong to the bootstrap scene. Left here they are created twice (the persistent singleton destroys the " +
                    "duplicate, or worse, the other way round). HOW TO FIX: remove them from the entry scene.",
                    DiagnosticSeverity.Error, details: leaked.Select(n => "prefab: " + n).ToList(), ping: AssetDatabase.LoadAssetAtPath<SceneAsset>(entryPath));
            }

            if (hasComponent && leaked.Count == 0 && objects <= HeavySceneObjects)
            {
                BootstrapChecker.Add(report, "entry-clean", Category, $"Entry scene '{entryName}' is clean",
                    $"{objects} object(s), has BootstrapEntry, no persistent prefabs.", DiagnosticSeverity.Pass,
                    ping: AssetDatabase.LoadAssetAtPath<SceneAsset>(entryPath));
            }
        }

        private static void CheckFirstScene(DiagnosticReport report, BootstrapStatus status, BootstrapSettings settings, string entryName, DiagnosticSeverity severity)
        {
            var content = EditorBuildSettings.scenes
                .Where(s => s.enabled)
                .Select(s => Path.GetFileNameWithoutExtension(s.path))
                .Where(n => !string.Equals(n, entryName, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(n, settings.BootstrapSceneName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var first = string.IsNullOrEmpty(settings.FirstSceneName) ? content.FirstOrDefault() : settings.FirstSceneName;
            if (string.IsNullOrEmpty(first) || !content.Contains(first))
            {
                BootstrapChecker.Add(report, "entry-first-scene-invalid", Category, "The scene the entry loads is missing from the build",
                    $"First Scene Name is '{(string.IsNullOrEmpty(settings.FirstSceneName) ? "(empty)" : settings.FirstSceneName)}'. " +
                    "HOW TO FIX: set First Scene Name on the BootstrapSettings asset to an enabled Build Settings scene (usually the main menu).",
                    severity, content.Count > 0 ? () =>
                    {
                        settings.FirstSceneName = content[0];
                        EditorUtility.SetDirty(settings);
                        AssetDatabase.SaveAssets();
                    } : null, content.Count > 0 ? $"Use '{content[0]}'" : null, settings,
                    content.Select(c => "build scene: " + c).ToList());
                return;
            }

            BootstrapChecker.Add(report, "entry-first-scene-ok", Category, $"The entry loads '{first}'",
                string.IsNullOrEmpty(settings.FirstSceneName) ? "First Scene Name is empty: the first content scene of the build is used." : "First Scene Name is set.",
                DiagnosticSeverity.Pass);
        }

        private static void CheckReadyHooks(DiagnosticReport report, DiagnosticSeverity severity)
        {
            var found = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    if (File.ReadAllText(path).Contains("BootstrapReady.Require("))
                        found.Add(path);
                }
                catch (IOException) { }
            }

            if (found.Count > 0)
            {
                BootstrapChecker.Add(report, "entry-ready-hooks", Category, "The game tells the entry when it is ready",
                    "Found BootstrapReady.Require calls.", DiagnosticSeverity.Pass, details: found.Select(f => "uses: " + f).ToList());
                return;
            }

            BootstrapChecker.Add(report, "entry-ready-hooks-missing", Category, "The game never tells the entry when it is ready",
                "Without BootstrapReady.Require the entry continues as soon as the bootstrap scene has run Awake and Start. That is enough " +
                "when nothing in the first scene needs async initialization. HOW TO CHECK: search the game for wait loops such as " +
                "'WaitUntil(() => Main.main != null)', 'WaitForStarted' or 'while (Instance == null)'. Each one is a readiness condition: " +
                "register it once with BootstrapReady.Require(\"name\", () => condition) from a [RuntimeInitializeOnLoadMethod(BeforeSceneLoad)] " +
                "method, then delete the wait from the scenes.",
                DiagnosticSeverity.Info);
        }

        private static string ScriptGuid(string typeName)
        {
            foreach (var guid in AssetDatabase.FindAssets(typeName + " t:MonoScript"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) == typeName)
                    return guid;
            }

            return null;
        }
    }
}
