using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    public enum DiagnosticSeverity
    {
        Pass,
        Info,
        Warning,
        Error
    }

    public class DiagnosticItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public DiagnosticSeverity Severity { get; set; }
        public string Category { get; set; }
        public bool CanFix { get; set; }
        public Action FixAction { get; set; }
        /// <summary>Optional asset/object the row's "Show" button selects and pings.</summary>
        public UnityEngine.Object PingTarget { get; set; }
        /// <summary>Optional extra lines (paths, names) shown under the description.</summary>
        public List<string> Details { get; set; }
        /// <summary>Short verb for the fix button ("Move", "Add to scene"…). Defaults to "Fix".</summary>
        public string FixLabel { get; set; }
        /// <summary>The fix rewrites scenes or deletes objects: bulk fixes ask before running it.</summary>
        public bool RequiresConfirmation { get; set; }
    }

    public class DiagnosticReport
    {
        public List<DiagnosticItem> Items { get; } = new List<DiagnosticItem>();

        public int PassCount => Items.Count(i => i.Severity == DiagnosticSeverity.Pass);
        public int InfoCount => Items.Count(i => i.Severity == DiagnosticSeverity.Info);
        public int WarningCount => Items.Count(i => i.Severity == DiagnosticSeverity.Warning);
        public int ErrorCount => Items.Count(i => i.Severity == DiagnosticSeverity.Error);
        public bool HasIssues => WarningCount > 0 || ErrorCount > 0;
    }

    /// <summary>
    /// Diagnostic scanner for the Bootstrap Scene Kit. Fast checks run on a <see cref="BootstrapStatus"/>
    /// snapshot (no scene is opened): settings asset and runtime loadability, bootstrap scene, Build
    /// Settings order, persistent prefab list and bootstrap-scene sync. The deep check opens every
    /// scene to find persistent prefabs that leaked into content scenes.
    /// </summary>
    public static class BootstrapChecker
    {
        public static DiagnosticReport RunDiagnostics(bool includeDeepSceneScan = true) =>
            RunDiagnostics(BootstrapStatus.Capture(), includeDeepSceneScan);

        public static DiagnosticReport RunDiagnostics(BootstrapStatus status, bool includeDeepSceneScan)
        {
            var report = new DiagnosticReport();
            CheckSettingsAsset(report, status);
            if (status.Settings == null) return report;

            CheckBootstrapScene(report, status);
            CheckBuildSettings(report, status);
            BootstrapEntryChecks.Run(report, status);
            CheckPersistentPrefabs(report, status);
            CheckSceneSync(report, status);
            BootstrapPersistenceChecks.Run(report, status, includeDeepSceneScan);
            if (includeDeepSceneScan) CheckSceneLeaks(report, status);
            return report;
        }

        internal static DiagnosticItem Add(DiagnosticReport report, string id, string category, string title, string description,
            DiagnosticSeverity severity, Action fix = null, string fixLabel = null, UnityEngine.Object ping = null,
            List<string> details = null, bool confirm = false)
        {
            var item = new DiagnosticItem
            {
                Id = id,
                Category = category,
                Title = title,
                Description = description,
                Severity = severity,
                CanFix = fix != null,
                FixAction = fix,
                FixLabel = fixLabel,
                PingTarget = ping,
                Details = details,
                RequiresConfirmation = confirm
            };
            report.Items.Add(item);
            return item;
        }

        // ---------- Settings asset ----------

        private static void CheckSettingsAsset(DiagnosticReport report, BootstrapStatus s)
        {
            const string cat = "Settings";
            if (s.Settings == null)
            {
                Add(report, "bootstrap-settings-missing", cat, "BootstrapSettings asset missing",
                    "Without it BootstrapLoader does nothing: no bootstrap scene is loaded before your scenes' Awake.",
                    DiagnosticSeverity.Error, BootstrapSceneTools.CreateSettingsAsset, "Create");
                return;
            }

            if (s.AllSettingsPaths.Length > 1)
            {
                Add(report, "bootstrap-settings-duplicates", cat, $"{s.AllSettingsPaths.Length} BootstrapSettings assets",
                    $"Only one is used: '{s.SettingsPath}' (the one the runtime loader finds). Delete or merge the others so nobody edits the wrong one.",
                    DiagnosticSeverity.Warning, ping: s.Settings,
                    details: s.AllSettingsPaths.Select(p => p == s.SettingsPath ? $"{p}  ← used" : p).ToList());
            }

            if (!s.IsRuntimeLoadable)
            {
                var inResources = s.SettingsPath.Contains("/Resources/");
                var targetTaken = File.Exists(BootstrapStatus.DefaultSettingsPath) && s.SettingsPath != BootstrapStatus.DefaultSettingsPath;
                Add(report, "bootstrap-settings-not-loadable", cat, "Runtime loader cannot find the settings",
                    (inResources
                        ? $"'{s.SettingsPath}' is in a Resources folder, but under another path or name. "
                        : $"'{s.SettingsPath}' is not in a Resources folder. ") +
                    $"BootstrapLoader only calls Resources.Load(\"{string.Join("\") / (\"", BootstrapStatus.RuntimeResourcePaths)}\"), so in Play and builds nothing loads." +
                    (targetTaken ? $" '{BootstrapStatus.DefaultSettingsPath}' already exists: remove the duplicate first." : string.Empty),
                    DiagnosticSeverity.Error,
                    targetTaken ? null : () => MoveSettingsToResources(s.SettingsPath), "Move", s.Settings);
            }
            else
            {
                Add(report, "bootstrap-settings-ok", cat, "Settings found and loadable",
                    $"'{s.SettingsPath}' → Resources.Load(\"{s.RuntimeResourcePath}\").", DiagnosticSeverity.Pass, ping: s.Settings);
            }
        }

        // ---------- Bootstrap scene ----------

        private static void CheckBootstrapScene(DiagnosticReport report, BootstrapStatus s)
        {
            const string cat = "Scene";
            if (string.IsNullOrWhiteSpace(s.SceneName))
            {
                Add(report, "bootstrap-scene-name-empty", cat, "Bootstrap scene name is empty",
                    "Set Bootstrap Scene Name on the settings asset (or pick the scene in its inspector).",
                    DiagnosticSeverity.Error, ping: s.Settings);
                return;
            }

            if (!s.SceneExists)
            {
                var hasPrefabs = s.ValidPrefabs.Any();
                Add(report, "bootstrap-scene-file-missing", cat, $"Bootstrap scene '{s.SceneName}' not found",
                    $"No scene named '{s.SceneName}' in the project. Creating it saves '{s.ScenePath}' with every persistent prefab." +
                    (hasPrefabs ? string.Empty : " Add persistent prefabs first."),
                    DiagnosticSeverity.Error, hasPrefabs ? BootstrapSceneTools.CreateOrRebuildBootstrapScene : null, "Create scene", s.Settings);
                return;
            }

            var sceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(s.ScenePath);
            if (s.ScenesWithSameName.Length > 1)
            {
                Add(report, "bootstrap-scene-name-ambiguous", cat, $"{s.ScenesWithSameName.Length} scenes are named '{s.SceneName}'",
                    "SceneManager.LoadScene(name) loads the one in Build Settings and the editor tools use the first match: " +
                    "rename the extra scenes so both always mean the same file.",
                    DiagnosticSeverity.Warning, ping: sceneAsset, details: s.ScenesWithSameName.ToList());
            }

            Add(report, "bootstrap-scene-file-ok", cat, $"Bootstrap scene '{s.SceneName}' found", $"'{s.ScenePath}'.",
                DiagnosticSeverity.Pass, ping: sceneAsset);
        }

        // ---------- Build Settings ----------

        private static void CheckBuildSettings(DiagnosticReport report, BootstrapStatus s)
        {
            if (!s.SceneExists) return;
            const string cat = "Build Settings";
            var order = s.BuildScenes.Where(b => b.Enabled).Take(6)
                .Select(b => $"{b.Index}: {b.Name}{(b.IsBootstrap ? "  ← bootstrap" : string.Empty)}").ToList();

            if (s.BuildIndex < 0)
            {
                Add(report, "bootstrap-not-in-build-settings", cat, "Bootstrap scene not in Build Settings",
                    "Builds cannot load a scene by name unless it is in Build Settings: the player starts without your persistent objects.",
                    DiagnosticSeverity.Error, () =>
                    {
                        AddSceneToBuildSettings(s.ScenePath);
                        MoveBootstrapAfterFirstScene(s.ScenePath);
                    }, "Add", details: order);
                return;
            }

            if (!s.BuildEnabled)
            {
                Add(report, "bootstrap-scene-disabled-in-build", cat, "Bootstrap scene disabled in Build Settings",
                    $"It is at index {s.BuildIndex} but unchecked, so it is left out of builds.",
                    DiagnosticSeverity.Error, () =>
                    {
                        EnableSceneInBuildSettings(s.ScenePath);
                        MoveBootstrapAfterFirstScene(s.ScenePath);
                    }, "Enable", details: order);
                return;
            }

            if (!s.IsFirstEnabled)
            {
                Add(report, "bootstrap-build-settings-additive-ok", cat, $"In Build Settings (index {s.BuildIndex}), loaded additively",
                    $"Builds start on '{Path.GetFileNameWithoutExtension(s.StartupScenePath ?? "none")}' and BootstrapLoader adds the bootstrap before its Awake.",
                    DiagnosticSeverity.Pass, details: order);
                return;
            }

            var hasContent = s.StartupScenePath != null;
            Add(report, "bootstrap-build-settings-index-zero", cat, "Bootstrap is the first scene in the build",
                hasContent
                    ? $"Builds start on the bootstrap scene, which has no camera: a black screen while persistent objects initialize, then '{Path.GetFileNameWithoutExtension(s.StartupScenePath)}' streams in. " +
                      "Move it after your startup scene; BootstrapLoader still loads it first."
                    : "It is the only enabled scene. Add your startup scene before it.",
                DiagnosticSeverity.Error, hasContent ? () => MoveBootstrapAfterFirstScene(s.ScenePath) : null, "Reorder", details: order);
        }

        // ---------- Persistent prefabs ----------

        private static void CheckPersistentPrefabs(DiagnosticReport report, BootstrapStatus s)
        {
            const string cat = "Prefabs";
            var settings = s.Settings;
            if (s.Prefabs.Count == 0)
            {
                Add(report, "bootstrap-prefabs-empty", cat, "No persistent prefabs",
                    "Add the singletons that live for the whole session (game manager, audio, music, UI root…).",
                    DiagnosticSeverity.Warning, ping: settings);
                return;
            }

            var nulls = s.Prefabs.Count(p => p.IsNull);
            if (nulls > 0)
                Add(report, "bootstrap-prefabs-has-nulls", cat, $"{nulls} empty or missing prefab slot(s)",
                    "Missing references (deleted prefab or empty slot) are skipped by every tool.",
                    DiagnosticSeverity.Warning, () => CleanNullPrefabs(settings), "Remove slots", settings);

            var dupes = s.Prefabs.Where(p => p.IsDuplicate).ToList();
            if (dupes.Count > 0)
                Add(report, "bootstrap-prefabs-duplicates", cat, $"{dupes.Count} prefab(s) listed more than once",
                    "Rebuilding the scene would instantiate the same singleton twice.",
                    DiagnosticSeverity.Warning, () => RemoveDuplicatePrefabs(settings), "Remove duplicates", settings,
                    dupes.Select(p => $"#{p.Index} {p.Prefab.name}").ToList());

            var notPrefab = s.ValidPrefabs.Where(p => !p.IsPrefabAsset).ToList();
            if (notPrefab.Count > 0)
                Add(report, "bootstrap-prefabs-not-prefab", cat, $"{notPrefab.Count} entry(ies) are not prefab assets",
                    "Models or other GameObject assets cannot carry your singleton scripts. Use a prefab (or prefab variant).",
                    DiagnosticSeverity.Warning, ping: notPrefab[0].Prefab, details: notPrefab.Select(p => p.Path).ToList());

            var broken = s.ValidPrefabs.Where(p => p.MissingScripts > 0 && !p.IsDuplicate).ToList();
            if (broken.Count > 0)
                Add(report, "bootstrap-prefabs-missing-scripts", cat, $"{broken.Count} persistent prefab(s) with missing scripts",
                    "A missing script on a persistent object usually means a manager that never initializes. Restore the script, or remove the broken components.",
                    DiagnosticSeverity.Error, () => RemoveMissingScripts(broken.Select(p => p.Path).ToList()), "Remove broken", broken[0].Prefab,
                    broken.Select(p => $"{p.Prefab.name}: {p.MissingScripts} missing").ToList(), confirm: true);

            CheckListeners(report, s);

            var eventSystems = s.ValidPrefabs.Where(p => p.HasEventSystem && !p.IsDuplicate).ToList();
            if (eventSystems.Count > 1)
                Add(report, "bootstrap-prefabs-eventsystems", cat, $"{eventSystems.Count} persistent EventSystems",
                    "Unity logs 'There are 2 event systems in the scene' and only one receives input. Keep one.",
                    DiagnosticSeverity.Warning, ping: eventSystems[1].Prefab, details: eventSystems.Select(p => p.Prefab.name).ToList());

            var cameras = s.ValidPrefabs.Where(p => p.HasCamera && !p.IsDuplicate).ToList();
            if (cameras.Count > 0)
                Add(report, "bootstrap-prefabs-cameras", cat, $"{cameras.Count} persistent prefab(s) carry a Camera",
                    "The camera survives every scene load. Fine if intended (a UI camera); otherwise content scenes render twice.",
                    DiagnosticSeverity.Info, ping: cameras[0].Prefab, details: cameras.Select(p => p.Prefab.name).ToList());

            if (!report.Items.Any(i => i.Category == cat && i.Severity >= DiagnosticSeverity.Warning))
                Add(report, "bootstrap-prefabs-ok", cat, $"{s.ValidPrefabs.Count()} persistent prefab(s) configured",
                    string.Join(", ", s.ValidPrefabs.Select(p => p.Prefab.name)), DiagnosticSeverity.Pass, ping: settings);
        }

        private static void CheckListeners(DiagnosticReport report, BootstrapStatus s)
        {
            const string cat = "Prefabs";
            var listeners = s.ValidPrefabs.Where(p => p.HasAudioListener && !p.IsDuplicate).ToList();
            if (listeners.Count > 1)
            {
                Add(report, "bootstrap-prefabs-listeners", cat, $"{listeners.Count} persistent AudioListeners",
                    "Unity warns 'There are 2 audio listeners' every frame and only one hears. Keep the AudioListener on one persistent prefab.",
                    DiagnosticSeverity.Warning, ping: listeners[1].Prefab, details: listeners.Select(p => p.Prefab.name).ToList());
                return;
            }

            var first = s.ValidPrefabs.FirstOrDefault();
            if (listeners.Count == 1 && first != null && listeners[0] != first)
            {
                var owner = listeners[0];
                Add(report, "bootstrap-prefabs-listener-order", cat, $"AudioListener is on '{owner.Prefab.name}', not the first entry",
                    "AudioListenerCleaner keeps the listener of the first persistent prefab and removes the others. Move the listener's owner to the top of the list.",
                    DiagnosticSeverity.Info, () => MovePrefabToTop(s.Settings, owner.Index), "Move to top", owner.Prefab);
            }
        }

        // ---------- Bootstrap scene vs prefab list ----------

        private static void CheckSceneSync(DiagnosticReport report, BootstrapStatus s)
        {
            if (!s.SceneExists || !s.ValidPrefabs.Any()) return;
            const string cat = "Scene";
            var sceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(s.ScenePath);

            var missing = s.MissingFromScene.ToList();
            if (missing.Count > 0)
                Add(report, "bootstrap-scene-missing-prefabs", cat, $"{missing.Count} persistent prefab(s) not in the bootstrap scene",
                    "Listed in the settings but never instantiated, so they do not exist at runtime. Adding them keeps everything already in the scene.",
                    DiagnosticSeverity.Warning, BootstrapSceneTools.AddMissingPrefabsToBootstrapScene, "Add to scene", sceneAsset,
                    missing.Select(p => p.Prefab.name).ToList());

            if (s.ExtraScenePrefabs.Count > 0)
                Add(report, "bootstrap-scene-extra-prefabs", cat, $"{s.ExtraScenePrefabs.Count} prefab(s) in the bootstrap scene are not in the list",
                    "They load with the bootstrap but are invisible to the leak cleaner and to Rebuild. Add them to Persistent Prefabs if they are persistent; " +
                    "Rebuild Scene recreates it from the list only (removes them and any hand edits).",
                    DiagnosticSeverity.Info, BootstrapSceneTools.CreateOrRebuildBootstrapScene, "Rebuild scene", sceneAsset,
                    s.ExtraScenePrefabs, confirm: true);

            if (missing.Count == 0)
                Add(report, "bootstrap-scene-sync-ok", cat, "Bootstrap scene contains every persistent prefab",
                    $"{s.ValidPrefabs.Count(p => !p.IsDuplicate)} prefab(s) instantiated in '{s.SceneName}'.", DiagnosticSeverity.Pass, ping: sceneAsset);
        }

        // ---------- Deep: leaks into content scenes ----------

        private static void CheckSceneLeaks(DiagnosticReport report, BootstrapStatus s)
        {
            const string cat = "Scene Cleanliness";
            var targets = s.ValidPrefabs
                .GroupBy(p => AssetDatabase.AssetPathToGUID(p.Path))
                .Where(g => !string.IsNullOrEmpty(g.Key))
                .ToDictionary(g => g.Key, g => g.First().Prefab.name);
            if (targets.Count == 0) return;

            if (!CleanupAssetUtility.SaveCurrentScenesIfNeeded())
                return;

            var leaks = new List<(string path, List<string> names)>();
            var scenePaths = CleanupAssetUtility.GetProjectScenePaths();
            var setup = EditorSceneManager.GetSceneManagerSetup();
            try
            {
                for (var i = 0; i < scenePaths.Length; i++)
                {
                    var path = scenePaths[i];
                    if (string.Equals(path, s.ScenePath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (EditorUtility.DisplayCancelableProgressBar("Bootstrap leak scan", path, (float)i / scenePaths.Length)) break;
                    if (!CleanupAssetUtility.TryOpenScene(path, out var scene)) continue;

                    var names = new List<string>();
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        if (!PrefabUtility.IsPartOfAnyPrefab(root)) continue;
                        var source = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
                        if (!string.IsNullOrEmpty(source) && targets.TryGetValue(AssetDatabase.AssetPathToGUID(source), out var name))
                            names.Add(name);
                    }
                    if (names.Count > 0) leaks.Add((path, names));
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (setup != null && setup.Length > 0)
                    EditorSceneManager.RestoreSceneManagerSetup(setup);
            }

            if (leaks.Count > 0)
                Add(report, "bootstrap-prefab-leaks", cat, $"{leaks.Count} scene(s) contain persistent prefabs",
                    "These copies fight the bootstrap ones (duplicate singletons destroy themselves, or worse, the bootstrap copy). Persistent prefabs belong only in the bootstrap scene.",
                    DiagnosticSeverity.Warning, BootstrapSceneTools.RemoveFromOtherScenes, "Remove",
                    AssetDatabase.LoadAssetAtPath<SceneAsset>(leaks[0].path),
                    leaks.Select(l => $"{l.path}: {string.Join(", ", l.names)}").ToList(), confirm: true);
            else
                Add(report, "bootstrap-prefab-leaks-none", cat, "No persistent prefabs in other scenes",
                    $"{scenePaths.Length - 1} scene(s) checked.", DiagnosticSeverity.Pass);
        }

        #region Fix Helpers

        private static void MoveSettingsToResources(string currentPath)
        {
            var targetPath = BootstrapStatus.DefaultSettingsPath;
            BootstrapSceneTools.EnsureFolder(targetPath.Substring(0, targetPath.LastIndexOf('/')));
            var error = AssetDatabase.MoveAsset(currentPath, targetPath);
            if (!string.IsNullOrEmpty(error))
            {
                Debug.LogError($"[BootstrapChecker] Could not move BootstrapSettings to '{targetPath}': {error}");
                return;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[BootstrapChecker] Moved BootstrapSettings to '{targetPath}'.");
        }

        private static void AddSceneToBuildSettings(string scenePath)
        {
            var scenes = EditorBuildSettings.scenes.ToList();
            scenes.RemoveAll(s => string.Equals(s.path, scenePath, StringComparison.OrdinalIgnoreCase));
            scenes.Add(new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
            Debug.Log($"[BootstrapChecker] Added '{scenePath}' to Build Settings.");
        }

        private static void EnableSceneInBuildSettings(string scenePath)
        {
            var scenes = EditorBuildSettings.scenes;
            foreach (var scene in scenes)
            {
                if (string.Equals(scene.path, scenePath, StringComparison.OrdinalIgnoreCase))
                {
                    scene.enabled = true;
                    break;
                }
            }
            EditorBuildSettings.scenes = scenes;
            Debug.Log($"[BootstrapChecker] Enabled '{scenePath}' in Build Settings.");
        }

        /// <summary>
        /// Re-orders Build Settings so the bootstrap scene sits right after the first enabled content
        /// scene. No-op (with a warning) when there is no other enabled scene to put in front of it.
        /// </summary>
        internal static void MoveBootstrapAfterFirstScene(string scenePath)
        {
            var scenes = EditorBuildSettings.scenes.ToList();
            var bootstrapEntry = scenes.FirstOrDefault(s => string.Equals(s.path, scenePath, StringComparison.OrdinalIgnoreCase));
            if (bootstrapEntry == null)
                return;

            var firstContentIndex = scenes.FindIndex(s =>
                s.enabled && !string.Equals(s.path, scenePath, StringComparison.OrdinalIgnoreCase));
            if (firstContentIndex < 0)
            {
                Debug.LogWarning("[BootstrapChecker] No other enabled scene in Build Settings to place before the bootstrap scene.");
                return;
            }

            scenes.Remove(bootstrapEntry);
            var insertIndex = scenes.FindIndex(s =>
                s.enabled && !string.Equals(s.path, scenePath, StringComparison.OrdinalIgnoreCase)) + 1;
            scenes.Insert(insertIndex, bootstrapEntry);

            EditorBuildSettings.scenes = scenes.ToArray();
            Debug.Log($"[BootstrapChecker] Moved '{scenePath}' to Build Settings index {insertIndex} (after '{scenes[insertIndex - 1].path}').");
        }

        private static void RemoveDuplicatePrefabs(BootstrapSettings settings)
        {
            Undo.RecordObject(settings, "Remove duplicate persistent prefabs");
            var seen = new HashSet<GameObject>();
            settings.PersistentPrefabs = settings.PersistentPrefabs.Where(p => p == null || seen.Add(p)).ToArray();
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
        }

        private static void MovePrefabToTop(BootstrapSettings settings, int index)
        {
            if (index <= 0 || index >= settings.PersistentPrefabs.Length) return;
            Undo.RecordObject(settings, "Move persistent prefab to top");
            var list = settings.PersistentPrefabs.ToList();
            var item = list[index];
            list.RemoveAt(index);
            list.Insert(0, item);
            settings.PersistentPrefabs = list.ToArray();
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
        }

        private static void RemoveMissingScripts(List<string> prefabPaths)
        {
            var removed = 0;
            foreach (var path in prefabPaths)
            {
                var root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                        removed += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }
            Debug.Log($"[BootstrapChecker] Removed {removed} missing script component(s) from {prefabPaths.Count} persistent prefab(s).");
        }

        private static void CleanNullPrefabs(BootstrapSettings settings)
        {
            if (settings == null || settings.PersistentPrefabs == null) return;
            Undo.RecordObject(settings, "Remove empty persistent prefab slots");
            var cleaned = settings.PersistentPrefabs.Where(p => p != null).ToArray();
            settings.PersistentPrefabs = cleaned;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            Debug.Log("[BootstrapChecker] Cleaned null references from PersistentPrefabs array.");
        }

        #endregion
    }
}

