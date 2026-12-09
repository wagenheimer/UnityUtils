using UnityEngine;
#if UNITY_6000_5_OR_NEWER
using UnityEngine.Rendering;
#endif

namespace Wagenheimer.UnityUtils
{
    /// <summary>
    /// Collections warmed up by <see cref="ShaderWarmup"/>. Must live in a Resources folder with the name
    /// <see cref="ResourceName"/>; create it from Tools/Wagenheimer/Unity Utils/Shaders.
    /// </summary>
    public sealed class ShaderWarmupSettings : ScriptableObject
    {
        public const string ResourceName = "ShaderWarmupSettings";

        [Tooltip("Start warming up by itself after the first scene loads.")]
        public bool autoWarmUp = true;

        [Tooltip("Variants compiled per frame. Lower = smoother loading screen, longer warmup.")]
        [Min(1)] public int variantsPerFrame = 4;

        [Tooltip("Legacy collections. Used on every platform.")]
        public ShaderVariantCollection[] variantCollections = new ShaderVariantCollection[0];

#if UNITY_6000_5_OR_NEWER
        [Tooltip("PSO collections. Only the ones recorded on the running platform and graphics API are used.")]
        public GraphicsStateCollection[] stateCollections = new GraphicsStateCollection[0];

        [Tooltip("Development builds and the Editor record the states they use, to build the collections.")]
        public bool traceInDevelopmentBuilds;
#endif
    }
}
