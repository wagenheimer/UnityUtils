using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// "Will this survive the first scene load?" for everything in the bootstrap scene. A game that loads scenes with
    /// <c>LoadSceneMode.Single</c> unloads the bootstrap scene on its first load, so only DontDestroyOnLoad objects survive —
    /// and DontDestroyOnLoad only works on root objects (on a child Unity logs a warning and the child survives only through
    /// its root). Knows the self-persisting objects of MasterAudio and Rewired by type name, so it needs neither package.
    /// </summary>
    internal static partial class BootstrapPersistenceChecks
    {
        internal const string Category = "Persistence";

        private const string MasterAudioType = "DarkTonic.MasterAudio.MasterAudio";
        private const string PlaylistControllerType = "DarkTonic.MasterAudio.PlaylistController";
        private const string RewiredInputManagerType = "Rewired.InputManager";
        private const string EventSystemType = "UnityEngine.EventSystems.EventSystem";

        private static readonly Regex SceneLoadCall = new Regex(@"SceneManager\s*\.\s*LoadScene(Async)?\s*\(([^;]*)", RegexOptions.Compiled);
        private static readonly Dictionary<Type, bool> CallsDontDestroyCache = new Dictionary<Type, bool>();

        public static void Run(DiagnosticReport report, BootstrapStatus s, bool deep)
        {
            if (!s.SceneExists) return;

            var scene = SceneManager.GetSceneByPath(s.ScenePath);
            var openedHere = false;
            if (!scene.isLoaded)
            {
                if (!deep)
                {
                    BootstrapChecker.Add(report, "persistence-not-checked", Category, "Persistence not checked",
                        "Open the bootstrap scene or run the Full Scan to check that every object in it survives scene loads.",
                        DiagnosticSeverity.Info);
                    return;
                }

                try
                {
                    scene = EditorSceneManager.OpenScene(s.ScenePath, OpenSceneMode.Additive);
                    openedHere = true;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[UnityUtils] Could not open '{s.ScenePath}' to check persistence: {ex.Message}");
                    return;
                }
            }

            try
            {
                Inspect(report, s, scene, live: !openedHere);
            }
            finally
            {
                if (openedHere) EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void Inspect(DiagnosticReport report, BootstrapStatus s, Scene scene, bool live)
        {
            var singleLoads = FindSingleSceneLoads();
            var roots = scene.GetRootGameObjects();
            // A persisting MasterAudio calls DontDestroyOnLoad on every Playlist Controller it finds in Awake.
            var masterAudioPersists = Components(roots, MasterAudioType).Any(c => ReadBool(c, "persistBetweenScenes") == true);
            var persistingRoots = new HashSet<GameObject>(roots.Where(r =>
                Persists(r) || (masterAudioPersists && r.GetComponents<Component>().Any(c => c != null && c.GetType().FullName == PlaylistControllerType))));

            CheckRemovedScripts(report, s.ScenePath, roots);
            CheckRoots(report, roots, persistingRoots, singleLoads);
            CheckNestedSelfPersisting(report, s, roots, persistingRoots);
            CheckMasterAudio(report, s, roots, live);
            CheckPlaylistNames(report, s, roots);
            CheckRewired(report, s, roots, persistingRoots, live);
            CheckEventSystem(report, roots, persistingRoots, singleLoads);
        }

        // ---------- Roots ----------

        private static void CheckRoots(DiagnosticReport report, GameObject[] roots, HashSet<GameObject> persisting, List<string> singleLoads)
        {
            var lost = roots.Where(r => !persisting.Contains(r)).ToList();
            if (lost.Count == 0)
            {
                BootstrapChecker.Add(report, "persist-roots", Category, "Every bootstrap object survives scene loads",
                    $"All {roots.Length} root object(s) call DontDestroyOnLoad (or persist through a known plugin setting).", DiagnosticSeverity.Pass);
                return;
            }

            var details = lost.Select(r => r.name).ToList();
            if (singleLoads.Count > 0)
            {
                details.Add("Single-mode loads (unload the bootstrap scene):");
                details.AddRange(singleLoads.Take(6));
            }

            BootstrapChecker.Add(report, "persist-roots", Category,
                $"{lost.Count} bootstrap object(s) do not persist",
                singleLoads.Count > 0
                    ? "The game loads scenes in Single mode, which unloads the bootstrap scene: these roots (and everything under them) are destroyed on the first load. " +
                      "Give them a DontDestroyOnLoad singleton, or move them under a root that has one (e.g. Main)."
                    : "No Single-mode scene load was found, so they survive as long as the bootstrap scene stays loaded. " +
                      "Add DontDestroyOnLoad if the game ever loads a scene in Single mode.",
                singleLoads.Count > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info, details: details);
        }

        /// <summary>MasterAudio, its Playlist Controllers and Rewired's Input Manager call DontDestroyOnLoad on themselves: as children that call is ignored.</summary>
        private static void CheckNestedSelfPersisting(DiagnosticReport report, BootstrapStatus s, GameObject[] roots, HashSet<GameObject> persisting)
        {
            var nested = new List<(GameObject go, string kind, bool rootPersists)>();
            foreach (var root in roots)
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == root.transform) continue;
                var kind = SelfPersistingKind(t.gameObject);
                if (kind != null) nested.Add((t.gameObject, kind, persisting.Contains(root)));
            }

            // Rewired under a persisting root is a valid layout (it lives and dies with that root): only MasterAudio objects warn.
            var audio = nested.Where(n => n.kind != "Rewired Input Manager" || !n.rootPersists).ToList();
            if (audio.Count == 0)
            {
                BootstrapChecker.Add(report, "persist-nested", Category, "Self-persisting objects are roots",
                    "MasterAudio, Playlist Controllers and the Rewired Input Manager can call DontDestroyOnLoad on themselves.", DiagnosticSeverity.Pass);
                return;
            }

            var broken = audio.Any(n => !n.rootPersists);
            BootstrapChecker.Add(report, "persist-nested", Category,
                $"{audio.Count} self-persisting object(s) are children",
                "They call DontDestroyOnLoad on themselves, which only works on root objects: Unity logs \"DontDestroyOnLoad only works for root GameObjects\" " +
                (broken ? "and these are destroyed with their non-persisting root. " : "and they survive only because their root persists. ") +
                "Make each one a root object of the bootstrap scene (and remove it from inside other prefabs).",
                broken ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                () => MoveSelfPersistingToRoot(s.ScenePath), "Move to Root", confirm: true,
                ping: SourceAsset(audio[0].go),
                details: audio.Select(n => $"{HierarchyPath(n.go)}  ({n.kind}{InsidePrefabNote(n.go)})").ToList());
        }

        // ---------- MasterAudio ----------

        private static void CheckMasterAudio(DiagnosticReport report, BootstrapStatus s, GameObject[] roots, bool live)
        {
            var all = Components(roots, MasterAudioType);
            if (all.Count == 0) return;

            if (all.Count > 1)
                BootstrapChecker.Add(report, "ma-duplicates", Category, $"{all.Count} MasterAudio objects in the bootstrap scene",
                    "Only one survives: the newer one destroys itself in Awake. Keep a single MasterAudio at the root.",
                    DiagnosticSeverity.Warning, ping: SourceAsset(all[1].gameObject), details: all.Select(c => HierarchyPath(c.gameObject)).ToList());

            var ma = all[0];
            var persist = ReadBool(ma, "persistBetweenScenes");
            if (persist == false)
                BootstrapChecker.Add(report, "ma-persist", Category, "MasterAudio does not persist between scenes",
                    "Persist Across Scenes is off: MasterAudio (and every Playlist Controller) is destroyed on the first scene load, so music and sounds stop.",
                    DiagnosticSeverity.Error,
                    live ? () => WriteBool(ma, "persistBetweenScenes", true) : null, "Turn On", SourceAsset(ma.gameObject));
            else if (persist == true)
                BootstrapChecker.Add(report, "ma-persist", Category, "MasterAudio persists between scenes",
                    "Persist Across Scenes is on.", DiagnosticSeverity.Pass);

            if (ReadBool(ma, "shouldLogDestroys") == false)
                BootstrapChecker.Add(report, "ma-log-destroys", Category, "MasterAudio hides duplicate destroys",
                    "Log Destroys is off, so duplicate MasterAudio / Playlist Controller copies are deleted silently. Turn it on while checking the bootstrap setup.",
                    DiagnosticSeverity.Info, live ? () => WriteBool(ma, "shouldLogDestroys", true) : null, "Turn On", SourceAsset(ma.gameObject));
        }

        /// <summary>MasterAudio keys Playlist Controllers by name: same-named ones delete each other on Awake.</summary>
        private static void CheckPlaylistNames(DiagnosticReport report, BootstrapStatus s, GameObject[] roots)
        {
            var controllers = Components(roots, PlaylistControllerType);
            if (controllers.Count == 0) return;

            var dupes = controllers.GroupBy(c => c.gameObject.name).Where(g => g.Count() > 1).ToList();
            if (dupes.Count == 0)
            {
                BootstrapChecker.Add(report, "playlist-names", Category, "Playlist Controller names are unique",
                    $"{controllers.Count} Playlist Controller(s).", DiagnosticSeverity.Pass);
                return;
            }

            BootstrapChecker.Add(report, "playlist-names", Category,
                $"Duplicate Playlist Controllers: {string.Join(", ", dupes.Select(g => $"{g.Key} ×{g.Count()}"))}",
                "MasterAudio keeps one per name and deletes the others on Awake, so which copy (and which settings) survives depends on load order. " +
                "The fix keeps one as a root object of the bootstrap scene and removes the copies from inside other prefabs.",
                DiagnosticSeverity.Warning, () => KeepOneRootPlaylistController(s.ScenePath), "Keep One at Root",
                SourceAsset(dupes[0].First().gameObject),
                dupes.SelectMany(g => g).Select(c => $"{HierarchyPath(c.gameObject)}{InsidePrefabNote(c.gameObject)}").ToList(), confirm: true);
        }

        // ---------- Rewired ----------

        private static void CheckRewired(DiagnosticReport report, BootstrapStatus s, GameObject[] roots, HashSet<GameObject> persisting, bool live)
        {
            var managers = Components(roots, RewiredInputManagerType);
            if (managers.Count == 0) return;

            var im = managers[0];
            var ddol = ReadSerializedBool(im, "_dontDestroyOnLoad");
            var root = im.transform.root.gameObject;

            if (ddol == false)
            {
                BootstrapChecker.Add(report, "rewired-persist", Category, "Rewired Input Manager: Don't Destroy On Load is off",
                    persisting.Contains(root) && root != im.gameObject
                        ? $"It survives only because its root '{root.name}' persists; turn the option on so it does not depend on that."
                        : "Input stops working after the first scene load.",
                    persisting.Contains(root) && root != im.gameObject ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                    live ? () => WriteSerializedBool(im, "_dontDestroyOnLoad", true) : null, "Turn On", SourceAsset(im.gameObject));
                return;
            }

            BootstrapChecker.Add(report, "rewired-persist", Category, "Rewired Input Manager persists",
                root == im.gameObject
                    ? "Root object with Don't Destroy On Load on."
                    : $"Inside '{root.name}', which persists: it lives and dies with that object (fine as long as '{root.name}' is a singleton).",
                root == im.gameObject || persisting.Contains(root) ? DiagnosticSeverity.Pass : DiagnosticSeverity.Error,
                ping: SourceAsset(im.gameObject));

            if (managers.Count > 1)
                BootstrapChecker.Add(report, "rewired-duplicates", Category, $"{managers.Count} Rewired Input Managers in the bootstrap scene",
                    "Rewired keeps the first one and destroys the others. Keep one.", DiagnosticSeverity.Warning,
                    details: managers.Select(c => HierarchyPath(c.gameObject)).ToList());
        }

        private static void CheckEventSystem(DiagnosticReport report, GameObject[] roots, HashSet<GameObject> persisting, List<string> singleLoads)
        {
            var systems = Components(roots, EventSystemType);
            if (systems.Count == 0 || singleLoads.Count == 0) return;

            var lost = systems.Where(e => !persisting.Contains(e.transform.root.gameObject)).ToList();
            BootstrapChecker.Add(report, "eventsystem-persist", Category,
                lost.Count == 0 ? "Event System persists" : "Event System is destroyed on the first scene load",
                lost.Count == 0
                    ? "It sits under a persisting object."
                    : "An Event System does not persist by itself: put it under a DontDestroyOnLoad object (Main or the Rewired Input Manager), or menus stop reacting to input after the first load.",
                lost.Count == 0 ? DiagnosticSeverity.Pass : DiagnosticSeverity.Warning,
                details: lost.Select(e => HierarchyPath(e.gameObject)).ToList());
        }

        // ---------- Fix ----------

        /// <summary>
        /// Per duplicated name: keeps a root controller (or moves one added in the scene to the root), deletes the copies that
        /// live inside prefab assets and the remaining scene copies, then saves the prefabs and the scene.
        /// </summary>
        internal static void KeepOneRootPlaylistController(string scenePath)
        {
            var scene = SceneManager.GetSceneByPath(scenePath);
            var openedHere = false;
            if (!scene.isLoaded)
            {
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                openedHere = true;
            }

            try
            {
                var controllers = Components(scene.GetRootGameObjects(), PlaylistControllerType);
                var prefabEdits = new Dictionary<string, List<string>>();

                foreach (var group in controllers.GroupBy(c => c.gameObject.name).Where(g => g.Count() > 1))
                {
                    var keep = group.FirstOrDefault(c => c.transform.parent == null)
                               ?? group.FirstOrDefault(c => IsMovable(c.gameObject))
                               ?? group.First();

                    if (keep.transform.parent != null && IsMovable(keep.gameObject))
                        Undo.SetTransformParent(keep.transform, null, "Move Playlist Controller to root");

                    foreach (var copy in group.Where(c => c != keep))
                    {
                        if (IsMovable(copy.gameObject))
                        {
                            Undo.DestroyObjectImmediate(copy.gameObject);
                            continue;
                        }

                        var outer = PrefabUtility.GetOutermostPrefabInstanceRoot(copy.gameObject);
                        var assetPath = outer != null ? PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(outer) : null;
                        if (string.IsNullOrEmpty(assetPath)) continue;
                        if (!prefabEdits.TryGetValue(assetPath, out var paths)) prefabEdits[assetPath] = paths = new List<string>();
                        paths.Add(RelativePath(outer.transform, copy.transform));
                    }
                }

                foreach (var edit in prefabEdits)
                    RemoveFromPrefab(edit.Key, edit.Value);

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log($"[UnityUtils] Playlist Controllers: one per name kept at the root of '{scenePath}'" +
                          (prefabEdits.Count > 0 ? $"; copies removed from {string.Join(", ", prefabEdits.Keys)}." : "."));
            }
            finally
            {
                if (openedHere) EditorSceneManager.CloseScene(scene, true);
            }
        }

        /// <summary>Deletes children by their path from the prefab root ("Main/MusicPlayListController"); same-named siblings are removed one per entry.</summary>
        private static void RemoveFromPrefab(string assetPath, List<string> relativePaths)
        {
            var root = PrefabUtility.LoadPrefabContents(assetPath);
            try
            {
                foreach (var path in relativePaths)
                {
                    var target = FindByRelativePath(root.transform, path);
                    if (target != null) UnityEngine.Object.DestroyImmediate(target.gameObject);
                }
                PrefabUtility.SaveAsPrefabAsset(root, assetPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        // ---------- Helpers ----------

        /// <summary>A root survives a Single load when one of its components calls DontDestroyOnLoad or a known plugin setting says so.</summary>
        private static bool Persists(GameObject root)
        {
            foreach (var c in root.GetComponents<Component>())
            {
                if (c == null) continue;
                var type = c.GetType().FullName;
                if (type == MasterAudioType && ReadBool(c, "persistBetweenScenes") == true) return true;
                if (type == RewiredInputManagerType && ReadSerializedBool(c, "_dontDestroyOnLoad") == true) return true;
                if (c is MonoBehaviour mb && CallsDontDestroyOnLoad(mb)) return true;
            }
            return false;
        }

        /// <summary>
        /// Reads the compiled code (not the script text) of the component and its base classes, coroutines and lambdas
        /// included, looking for a call to DontDestroyOnLoad: comments don't count and inherited calls (Main : MainBase) do.
        /// </summary>
        private static bool CallsDontDestroyOnLoad(MonoBehaviour behaviour)
        {
            var type = behaviour.GetType();
            if (CallsDontDestroyCache.TryGetValue(type, out var cached)) return cached;

            var calls = false;
            for (var t = type; !calls && t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                calls = TypeCallsDontDestroyOnLoad(t);

            return CallsDontDestroyCache[type] = calls;
        }

        private static bool TypeCallsDontDestroyOnLoad(Type type)
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                     BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            return type.GetMethods(all).Any(MethodCallsDontDestroyOnLoad)
                   || type.GetNestedTypes(all).Any(TypeCallsDontDestroyOnLoad);
        }

        private static bool MethodCallsDontDestroyOnLoad(MethodInfo method)
        {
            const byte call = 0x28;
            byte[] il;
            try { il = method.GetMethodBody()?.GetILAsByteArray(); }
            catch (Exception) { return false; }
            if (il == null) return false;

            var typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;
            var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;

            for (var i = 0; i + 4 < il.Length; i++)
            {
                // 0x06 is the MethodDef table, 0x0A MemberRef: anything else is operand bytes that look like a call.
                if (il[i] != call || (il[i + 4] != 0x0A && il[i + 4] != 0x06)) continue;
                try
                {
                    var target = method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1), typeArgs, methodArgs);
                    if (target.Name == "DontDestroyOnLoad" && target.DeclaringType == typeof(UnityEngine.Object)) return true;
                }
                catch (Exception) { /* not a method token */ }
            }
            return false;
        }

        /// <summary>"Assets/…/Script.cs:42 LoadScene(...)" for every scene load that is not additive.</summary>
        private static List<string> FindSingleSceneLoads()
        {
            var hits = new List<string>();
            foreach (var path in Directory.GetFiles(Application.dataPath, "*.cs", SearchOption.AllDirectories))
            {
                // Third-party demos load scenes too; only the project's own code is ours to fix (shared scan scope).
                if (!ScanScopeBridge.IsOwned("Assets" + path.Substring(Application.dataPath.Length).Replace('\\', '/'))) continue;

                string[] lines;
                try { lines = File.ReadAllLines(path); }
                catch (IOException) { continue; }

                for (var i = 0; i < lines.Length; i++)
                {
                    var m = SceneLoadCall.Match(lines[i]);
                    if (!m.Success || lines[i].TrimStart().StartsWith("//") || m.Groups[2].Value.Contains("Additive")) continue;
                    hits.Add($"{"Assets" + path.Substring(Application.dataPath.Length).Replace('\\', '/')}:{i + 1}");
                }
            }
            return hits;
        }

        private static string SelfPersistingKind(GameObject go)
        {
            foreach (var c in go.GetComponents<Component>())
            {
                var type = c != null ? c.GetType().FullName : null;
                if (type == MasterAudioType) return "MasterAudio";
                if (type == PlaylistControllerType) return "Playlist Controller";
                if (type == RewiredInputManagerType) return "Rewired Input Manager";
            }
            return null;
        }

        private static List<Component> Components(IEnumerable<GameObject> roots, string typeName) =>
            roots.SelectMany(r => r.GetComponentsInChildren<Component>(true))
                .Where(c => c != null && c.GetType().FullName == typeName)
                .ToList();

        private static bool? ReadBool(Component c, string field)
        {
            var f = c.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return f != null && f.FieldType == typeof(bool) ? (bool)f.GetValue(c) : ReadSerializedBool(c, field);
        }

        private static bool? ReadSerializedBool(Component c, string property)
        {
            using var so = new SerializedObject(c);
            var p = so.FindProperty(property);
            return p != null && p.propertyType == SerializedPropertyType.Boolean ? p.boolValue : (bool?)null;
        }

        private static void WriteBool(Component c, string field, bool value) => WriteSerializedBool(c, field, value);

        private static void WriteSerializedBool(Component c, string property, bool value)
        {
            if (c == null) return;
            using var so = new SerializedObject(c);
            var p = so.FindProperty(property);
            if (p == null) return;
            p.boolValue = value;
            so.ApplyModifiedProperties();
            EditorSceneManager.MarkSceneDirty(c.gameObject.scene);
        }

        /// <summary>Scene objects and objects added on top of a prefab instance can be reparented; children that come from a prefab asset cannot.</summary>
        private static bool IsMovable(GameObject go) =>
            !PrefabUtility.IsPartOfPrefabInstance(go.transform.parent != null ? go.transform.parent.gameObject : go)
            || PrefabUtility.IsAddedGameObjectOverride(go)
            || (PrefabUtility.IsOutermostPrefabInstanceRoot(go) && go.transform.parent != null && !PrefabUtility.IsPartOfPrefabInstance(go.transform.parent.gameObject));

        private static string InsidePrefabNote(GameObject go)
        {
            if (IsMovable(go)) return string.Empty;
            var outer = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            var path = outer != null ? PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(outer) : null;
            return string.IsNullOrEmpty(path) ? string.Empty : $", inside {path}";
        }

        private static UnityEngine.Object SourceAsset(GameObject go)
        {
            var path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadMainAssetAtPath(path);
        }

        private static string HierarchyPath(GameObject go)
        {
            var names = new List<string>();
            for (var t = go.transform; t != null; t = t.parent) names.Insert(0, t.name);
            return string.Join("/", names);
        }

        private static string RelativePath(Transform root, Transform target)
        {
            var names = new List<string>();
            for (var t = target; t != null && t != root; t = t.parent) names.Insert(0, t.name);
            return string.Join("/", names);
        }

        private static Transform FindByRelativePath(Transform root, string path)
        {
            var current = root;
            foreach (var name in path.Split('/'))
            {
                Transform next = null;
                foreach (Transform child in current)
                    if (child.name == name) { next = child; break; }
                if (next == null) return null;
                current = next;
            }
            return current;
        }
    }
}
