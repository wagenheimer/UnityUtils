using UnityEngine;

namespace Wagenheimer.UnityUtils
{
    /// <summary>
    /// Project-specific configuration for the Bootstrap Scene Kit. Lives in your own project
    /// (create one via <c>Tools &gt; Unity Utils &gt; Bootstrap &gt; Create Settings Asset</c>), not in
    /// the package itself, since it references your project's own prefabs.
    ///
    /// Must be placed under a <c>Resources</c> folder (the creation menu command does this for you)
    /// so <see cref="BootstrapLoader"/> can load it at runtime with <see cref="Resources.Load"/>.
    /// </summary>
    [CreateAssetMenu(fileName = "BootstrapSettings", menuName = "Wagenheimer/Unity Utils/Bootstrap Settings")]
    public class BootstrapSettings : ScriptableObject
    {
        [Tooltip("Name of the scene that holds your persistent objects (Main/Audio/Music/etc). " +
                 "Must be added to Build Settings for SceneManager.LoadScene to find it by name in a build.")]
        public string BootstrapSceneName = "bootstrap";

        [Tooltip("Prefabs to instantiate into the bootstrap scene by Tools > Unity Utils > Bootstrap > " +
                 "Create/Rebuild Bootstrap Scene, and to remove wherever else they're found by " +
                 "Remove Persistent Prefabs From Other Scenes. Each should already be a self-persisting " +
                 "DontDestroyOnLoad singleton that destroys itself if a duplicate already exists.\n\n" +
                 "The first entry is also treated as the \"canonical\" object for " +
                 "AudioListenerCleaner — if it (or one of its children) has an AudioListener, that's " +
                 "the one every other scene's duplicate gets removed in favor of.")]
        public GameObject[] PersistentPrefabs = System.Array.Empty<GameObject>();

        [Header("Entry scene (recommended for every game)")]
        [Tooltip("A clean, tiny scene that is build index 0: camera, background and a BootstrapEntry component, nothing else. " +
                 "It loads the bootstrap scene, waits until the game says it is ready (BootstrapReady), then loads the first " +
                 "content scene. Content scenes then never run before the persistent objects exist. " +
                 "Leave empty to keep the legacy flow (first content scene + additive bootstrap).")]
        public string EntrySceneName = "";

        [Tooltip("Scene the entry loads when the bootstrap is ready. Empty = the first enabled Build Settings scene that is " +
                 "neither the entry nor the bootstrap.")]
        public string FirstSceneName = "";

        [Tooltip("Seconds the entry waits for BootstrapReady requirements before it logs an error and continues anyway.")]
        [Min(1f)]
        public float ReadyTimeoutSeconds = 20f;

        [Tooltip("When on, Android/iOS builds fail unless the entry scene is set up correctly (Setup Checker, section Entry scene).")]
        public bool RequireEntryScene;

        private const string ResourcePath = "Wagenheimer/BootstrapSettings";
        private const string FallbackResourcePath = "BootstrapSettings";

        /// <summary>Loads the settings asset the same way <see cref="BootstrapLoader"/> does.</summary>
        public static BootstrapSettings Load() =>
            Resources.Load<BootstrapSettings>(ResourcePath) ?? Resources.Load<BootstrapSettings>(FallbackResourcePath);
    }
}
