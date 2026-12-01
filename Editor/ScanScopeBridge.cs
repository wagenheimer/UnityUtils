using System;
using System.Reflection;

using UnityEditor;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Reaches Package Hub's shared <c>ProjectScanScope</c> (Project Settings → Wagenheimer → Scan Scope) by reflection,
    /// so this package keeps compiling with a Package Hub older than 1.7.0. Without it every script under
    /// <c>Assets</c> counts as the project's own, which is the behaviour before the scope existed.
    /// </summary>
    internal static class ScanScopeBridge
    {
        private const string ScopeTypeName = "Wagenheimer.PackageHub.Editor.ProjectScanScope, Wagenheimer.PackageHub.Editor";

        private static bool _resolved;
        private static MethodInfo _isOwned;
        private static MethodInfo _excludeFolder;
        private static MethodInfo _folderOf;
        private static MethodInfo _describe;
        private static MethodInfo _openSettings;

        /// <summary>True when the installed Package Hub provides the shared scope.</summary>
        public static bool IsAvailable
        {
            get
            {
                Resolve();
                return _isOwned != null;
            }
        }

        /// <summary>Whether <paramref name="assetPath"/> belongs to the project's own code (see the class summary for the fallback).</summary>
        public static bool IsOwned(string assetPath)
        {
            Resolve();
            if (_isOwned != null && TryInvoke(_isOwned, out bool owned, assetPath)) return owned;

            return !string.IsNullOrEmpty(assetPath) && assetPath.Replace('\\', '/').StartsWith("Assets/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The folder that holds <paramref name="assetPath"/>.</summary>
        public static string FolderOf(string assetPath)
        {
            Resolve();
            if (_folderOf != null && TryInvoke(_folderOf, out string folder, assetPath)) return folder;

            string path = (assetPath ?? string.Empty).Replace('\\', '/');
            int slash = path.LastIndexOf('/');
            return slash > 0 ? path.Substring(0, slash) : path;
        }

        /// <summary>Excludes <paramref name="folder"/> from every Wagenheimer code check. No-op without the shared scope.</summary>
        public static void ExcludeFolder(string folder)
        {
            Resolve();
            if (_excludeFolder != null) TryInvoke(_excludeFolder, out object _, folder);
        }

        /// <summary>Human-readable scope, e.g. <c>Assets/_Game</c>; plain <c>Assets</c> without the shared scope.</summary>
        public static string Describe()
        {
            Resolve();
            return _describe != null && TryInvoke(_describe, out string text) ? text : "Assets";
        }

        public static void OpenSettings()
        {
            Resolve();
            if (_openSettings != null) TryInvoke(_openSettings, out object _);
        }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;

            var type = Type.GetType(ScopeTypeName, throwOnError: false);
            if (type == null) return;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
            _isOwned = type.GetMethod("IsOwned", flags, null, new[] { typeof(string) }, null);
            _excludeFolder = type.GetMethod("ExcludeFolder", flags, null, new[] { typeof(string) }, null);
            _folderOf = type.GetMethod("FolderOf", flags, null, new[] { typeof(string) }, null);
            _describe = type.GetMethod("Describe", flags, null, Type.EmptyTypes, null);
            _openSettings = type.GetMethod("OpenSettings", flags, null, Type.EmptyTypes, null);
        }

        private static bool TryInvoke<T>(MethodInfo method, out T value, params object[] args)
        {
            try
            {
                object result = method.Invoke(null, args);
                value = result is T typed ? typed : default;
                return true;
            }
            catch (Exception e)
            {
                // A broken scope must never break (or silently empty) the audit: warn once and fall back for the session.
                UnityEngine.Debug.LogWarning($"[UnityUtils] Scan scope call {method.Name} failed ({e.GetBaseException().Message}); scanning all of Assets instead.");
                _isOwned = _excludeFolder = _folderOf = _describe = _openSettings = null;
                value = default;
                return false;
            }
        }

        // Domain reloads clear statics, so a Package Hub upgrade is picked up automatically.
        [InitializeOnLoadMethod]
        private static void ResetOnReload() => _resolved = false;
    }
}
