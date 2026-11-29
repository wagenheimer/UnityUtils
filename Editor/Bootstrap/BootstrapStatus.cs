using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Fast, read-only snapshot of the Bootstrap Scene Kit setup: settings asset, runtime loadability,
    /// bootstrap scene, Build Settings position and every persistent prefab. Never opens a scene
    /// (scene contents come from the AssetDatabase dependency graph), so the inspector and the
    /// dashboard can rebuild it on every change.
    /// </summary>
    public sealed class BootstrapStatus
    {
        /// <summary>Resources paths <see cref="BootstrapLoader"/> tries, in order.</summary>
        public static readonly string[] RuntimeResourcePaths = { "Wagenheimer/BootstrapSettings", "BootstrapSettings" };

        public const string DefaultSettingsPath = "Assets/Resources/Wagenheimer/BootstrapSettings.asset";

        public sealed class PrefabInfo
        {
            public int Index;
            public GameObject Prefab;
            public string Path;
            public bool IsNull => Prefab == null;
            public bool IsDuplicate;
            public bool IsPrefabAsset;
            public bool IsCanonical;
            public bool InBootstrapScene;
            public bool HasAudioListener;
            public bool HasCamera;
            public bool HasEventSystem;
            public bool HasCanvas;
            public int MissingScripts;
            public string[] Scripts = Array.Empty<string>();
        }

        public sealed class BuildScene
        {
            public int Index;
            public string Path;
            public bool Enabled;
            public bool IsBootstrap;
            public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        }

        public BootstrapSettings Settings;
        public string SettingsPath;
        public string[] AllSettingsPaths = Array.Empty<string>();
        /// <summary>The Resources path the loader finds this asset at, or null when it can't load it.</summary>
        public string RuntimeResourcePath;
        public bool IsRuntimeLoadable => RuntimeResourcePath != null;

        public string SceneName;
        public string ScenePath;
        public bool SceneExists;
        public string[] ScenesWithSameName = Array.Empty<string>();

        public List<BuildScene> BuildScenes = new List<BuildScene>();
        public int BuildIndex = -1;
        public bool BuildEnabled;
        public string StartupScenePath;
        public bool IsFirstEnabled;

        public List<PrefabInfo> Prefabs = new List<PrefabInfo>();
        /// <summary>Prefabs instantiated in the bootstrap scene that are not in the list.</summary>
        public List<string> ExtraScenePrefabs = new List<string>();

        public IEnumerable<PrefabInfo> ValidPrefabs => Prefabs.Where(p => !p.IsNull);
        public IEnumerable<PrefabInfo> MissingFromScene => ValidPrefabs.Where(p => !p.InBootstrapScene && !p.IsDuplicate);

        public static BootstrapStatus Capture(BootstrapSettings settings = null)
        {
            var status = new BootstrapStatus
            {
                AllSettingsPaths = AssetDatabase.FindAssets("t:BootstrapSettings").Select(AssetDatabase.GUIDToAssetPath).ToArray()
            };
            status.Settings = settings != null ? settings : BootstrapSceneTools.FindSettings();
            if (status.Settings == null) return status;

            status.SettingsPath = AssetDatabase.GetAssetPath(status.Settings);
            status.RuntimeResourcePath = RuntimePathOf(status.SettingsPath);
            status.SceneName = status.Settings.BootstrapSceneName;

            if (!string.IsNullOrWhiteSpace(status.SceneName))
            {
                status.ScenesWithSameName = AssetDatabase.FindAssets($"t:Scene {status.SceneName}")
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Where(p => string.Equals(System.IO.Path.GetFileNameWithoutExtension(p), status.SceneName, StringComparison.OrdinalIgnoreCase))
                    .Distinct()
                    .ToArray();
                status.ScenePath = BootstrapSceneTools.ScenePathFor(status.SceneName);
                status.SceneExists = File.Exists(status.ScenePath);
            }

            CaptureBuildSettings(status);
            CapturePrefabs(status);
            return status;
        }

        /// <summary>Resources-relative path without extension when it matches what the loader asks for.</summary>
        public static string RuntimePathOf(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            const string marker = "/Resources/";
            var i = assetPath.LastIndexOf(marker, StringComparison.Ordinal);
            if (i < 0) return null;
            var relative = assetPath.Substring(i + marker.Length);
            var dot = relative.LastIndexOf('.');
            if (dot >= 0) relative = relative.Substring(0, dot);
            return RuntimeResourcePaths.Contains(relative) ? relative : null;
        }

        private static void CaptureBuildSettings(BootstrapStatus status)
        {
            var scenes = EditorBuildSettings.scenes;
            for (var i = 0; i < scenes.Length; i++)
            {
                var isBootstrap = status.ScenePath != null && string.Equals(scenes[i].path, status.ScenePath, StringComparison.OrdinalIgnoreCase);
                status.BuildScenes.Add(new BuildScene { Index = i, Path = scenes[i].path, Enabled = scenes[i].enabled, IsBootstrap = isBootstrap });
                if (isBootstrap)
                {
                    status.BuildIndex = i;
                    status.BuildEnabled = scenes[i].enabled;
                }
            }

            var firstEnabled = status.BuildScenes.FirstOrDefault(s => s.Enabled);
            status.IsFirstEnabled = firstEnabled != null && firstEnabled.IsBootstrap;
            status.StartupScenePath = status.BuildScenes.FirstOrDefault(s => s.Enabled && !s.IsBootstrap)?.Path;
        }

        private static void CapturePrefabs(BootstrapStatus status)
        {
            var sceneDeps = status.SceneExists
                ? new HashSet<string>(AssetDatabase.GetDependencies(status.ScenePath, false), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>();

            var seen = new HashSet<string>();
            var listed = status.Settings.PersistentPrefabs ?? Array.Empty<GameObject>();
            for (var i = 0; i < listed.Length; i++)
            {
                var prefab = listed[i];
                var info = new PrefabInfo { Index = i, Prefab = prefab };
                status.Prefabs.Add(info);
                if (prefab == null) continue;

                info.Path = AssetDatabase.GetAssetPath(prefab);
                info.IsDuplicate = !seen.Add(info.Path);
                info.IsPrefabAsset = PrefabUtility.GetPrefabAssetType(prefab) is PrefabAssetType.Regular or PrefabAssetType.Variant;
                info.InBootstrapScene = sceneDeps.Contains(info.Path);
                info.HasAudioListener = prefab.GetComponentInChildren<AudioListener>(true) != null;
                info.HasCamera = prefab.GetComponentInChildren<Camera>(true) != null;
                info.HasEventSystem = prefab.GetComponentInChildren<EventSystem>(true) != null;
                info.HasCanvas = prefab.GetComponentInChildren<Canvas>(true) != null;
                info.MissingScripts = prefab.GetComponentsInChildren<Transform>(true)
                    .Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
                info.Scripts = prefab.GetComponents<MonoBehaviour>()
                    .Where(m => m != null)
                    .Select(m => m.GetType().Name)
                    .Distinct()
                    .ToArray();
            }

            // AudioListenerCleaner keeps the listener of the first entry and removes the others.
            var first = status.Prefabs.FirstOrDefault(p => !p.IsNull);
            if (first != null) first.IsCanonical = true;

            var listedPaths = new HashSet<string>(status.ValidPrefabs.Select(p => p.Path), StringComparer.OrdinalIgnoreCase);
            status.ExtraScenePrefabs = sceneDeps
                .Where(d => d.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && !listedPaths.Contains(d))
                .OrderBy(d => d)
                .ToList();
        }
    }
}
