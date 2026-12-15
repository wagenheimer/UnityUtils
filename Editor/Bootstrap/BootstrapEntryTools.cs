using System.IO;
using System.Linq;

using UnityEditor;
using UnityEditor.SceneManagement;

using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>Creates and repairs the entry scene (see <see cref="BootstrapEntry"/>).</summary>
    internal static class BootstrapEntryTools
    {
        private const string DefaultEntryName = "entry";

        [MenuItem("Tools/Wagenheimer/Unity Utils/Bootstrap/Set Up Entry Scene", priority = 156)]
        public static void SetUpEntryScene()
        {
            var settings = BootstrapSceneTools.FindSettings();
            if (settings == null)
            {
                EditorUtility.DisplayDialog("Entry scene", "Create the BootstrapSettings asset first (Bootstrap > Create Settings Asset).", "OK");
                return;
            }

            if (string.IsNullOrEmpty(settings.EntrySceneName))
                settings.EntrySceneName = DefaultEntryName;

            // The scene that is first today becomes the first content scene the entry loads.
            var current = EditorBuildSettings.scenes.FirstOrDefault(s => s.enabled);
            if (string.IsNullOrEmpty(settings.FirstSceneName) && current != null)
            {
                var name = Path.GetFileNameWithoutExtension(current.path);
                if (name != settings.EntrySceneName && name != settings.BootstrapSceneName)
                    settings.FirstSceneName = name;
            }

            var path = BootstrapSceneTools.ScenePathFor(settings.EntrySceneName);
            if (!File.Exists(path))
                CreateScene(path);
            else
                AddEntryComponent(path);

            settings.RequireEntryScene = true;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            MoveEntryToFront(path);
        }

        internal static void CreateScene(string path)
        {
            var directory = path[..path.LastIndexOf('/')];
            BootstrapSceneTools.EnsureFolder(directory);

            var setup = EditorSceneManager.GetSceneManagerSetup();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var cameraObject = new GameObject("Camera") { tag = "MainCamera" };
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            cameraObject.AddComponent<AudioListener>();

            new GameObject("BootstrapEntry").AddComponent<BootstrapEntry>();

            EditorSceneManager.SaveScene(scene, path);
            if (setup != null && setup.Length > 0)
                EditorSceneManager.RestoreSceneManagerSetup(setup);
        }

        internal static void AddEntryComponent(string path)
        {
            var setup = EditorSceneManager.GetSceneManagerSetup();
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            if (Object.FindAnyObjectByType<BootstrapEntry>() == null)
            {
                new GameObject("BootstrapEntry").AddComponent<BootstrapEntry>();
                EditorSceneManager.SaveScene(scene);
            }

            if (setup != null && setup.Length > 0)
                EditorSceneManager.RestoreSceneManagerSetup(setup);
        }

        internal static void MoveEntryToFront(string path)
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.path != path).ToList();
            scenes.Insert(0, new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
