using System;
using System.Collections;
using UnityEngine;
#if UNITY_6000_5_OR_NEWER
using System.IO;
using Unity.Jobs;
using UnityEngine.Rendering;
#endif

namespace Wagenheimer.UnityUtils
{
    /// <summary>
    /// Compiles shaders before they are first drawn, a few per frame, to avoid hitches and ANRs.
    /// A loading screen can wait on <see cref="IsDone"/>. Does nothing without <see cref="ShaderWarmupSettings"/>.
    /// </summary>
    public static class ShaderWarmup
    {
        public static bool IsDone { get; private set; }
        public static event Action Completed;

        private static ShaderWarmupRunner s_Runner;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            IsDone = false;
            Completed = null;
            s_Runner = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoStart()
        {
            var settings = Resources.Load<ShaderWarmupSettings>(ShaderWarmupSettings.ResourceName);
            if (settings != null && settings.autoWarmUp) Begin(settings);
        }

        /// <summary>Starts the warmup. Later calls are ignored.</summary>
        public static void Begin(ShaderWarmupSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (s_Runner != null) return;

            var go = new GameObject(nameof(ShaderWarmup)) { hideFlags = HideFlags.HideInHierarchy };
            UnityEngine.Object.DontDestroyOnLoad(go);
            s_Runner = go.AddComponent<ShaderWarmupRunner>();
            s_Runner.Run(settings);
        }

        internal static void Finish()
        {
            IsDone = true;
            Completed?.Invoke();
        }
    }

    internal sealed class ShaderWarmupRunner : MonoBehaviour
    {
#if UNITY_6000_5_OR_NEWER
        private GraphicsStateCollection _trace;
#endif

        public void Run(ShaderWarmupSettings settings)
        {
#if UNITY_6000_5_OR_NEWER
            if (settings.traceInDevelopmentBuilds && Debug.isDebugBuild)
            {
                _trace = new GraphicsStateCollection();
                _trace.BeginTrace();
            }
#endif
            StartCoroutine(WarmUp(settings));
        }

        private IEnumerator WarmUp(ShaderWarmupSettings settings)
        {
            var perFrame = Mathf.Max(1, settings.variantsPerFrame);
            var start = Time.realtimeSinceStartup;

#if UNITY_6000_5_OR_NEWER
            foreach (var collection in settings.stateCollections)
            {
                if (collection == null
                    || collection.runtimePlatform != Application.platform
                    || collection.graphicsDeviceType != SystemInfo.graphicsDeviceType) continue;

                while (!collection.isWarmedUp)
                {
                    var before = collection.completedWarmupCount;
                    JobHandle job = collection.WarmUpProgressively(perFrame, default(JobHandle));
                    while (!job.IsCompleted) yield return null;
                    job.Complete();
                    // No progress means the rest cannot be compiled on this device.
                    if (collection.completedWarmupCount == before) break;
                    yield return null;
                }
            }
#endif

            foreach (var collection in settings.variantCollections)
            {
                if (collection == null) continue;
                while (!collection.isWarmedUp && !collection.WarmUpProgressively(perFrame))
                    yield return null;
            }

            Debug.Log($"[ShaderWarmup] done in {Time.realtimeSinceStartup - start:0.00}s");
            ShaderWarmup.Finish();
        }

#if UNITY_6000_5_OR_NEWER
        private void OnApplicationPause(bool paused)
        {
            if (_trace == null) return;
            if (paused) SaveTrace();
            else if (!_trace.isTracing) _trace.BeginTrace();
        }

        private void OnApplicationQuit() => SaveTrace();

        private void SaveTrace()
        {
            if (_trace == null || !_trace.isTracing) return;
            _trace.EndTrace();

            var name = $"{Application.platform}_{SystemInfo.graphicsDeviceType}";
            var path = Path.Combine(Application.persistentDataPath, name + ".graphicsstate");
            _trace.SaveToFile(path);
            // Reaches the Editor only when a profiler/player connection is open.
            if (!Application.isEditor) _trace.SendToEditor(name);
            Debug.Log($"[ShaderWarmup] trace with {_trace.totalGraphicsStateCount} states saved to {path}");
        }
#endif
    }
}
