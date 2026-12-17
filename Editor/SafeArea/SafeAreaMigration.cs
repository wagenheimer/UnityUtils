using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Replaces old safe-area components with Unity's own <c>UnityEngine.UI.SafeArea</c> (uGUI 2.6, Unity 6.6+).
    ///
    /// Known components: NotchSolution <c>E7.NotchSolution.SafePadding</c> (abandoned asset), Lean GUI
    /// <c>Lean.Gui.LeanSafeArea</c> and the project script <c>PinToSafeArea</c>. Each one is converted only when the
    /// native component can do exactly the same thing; anything else (partial influence, a single "Balanced" edge, a
    /// parent that does not fill the screen, a layout component driving the same RectTransform, code that looks the
    /// old component up...) is left untouched and listed with the reason, for a person to decide.
    ///
    /// The native type is found by reflection, so this file compiles on projects whose uGUI is older than 2.6: there
    /// the scan still reports what is in use and says the project must move to Unity 6.6+ first.
    /// </summary>
    public static class SafeAreaMigration
    {
        public const string BackupRoot = "Library/UnityUtilsSafeAreaMigrationBackup";
        public const string NativeTypeName = "UnityEngine.UI.SafeArea, UnityEngine.UI";

        // Native SafeArea flags (uGUI 2.6+): SafeAreaMode Top=1, Right=2, Bottom=4, Left=8; AlignmentMode
        // CenterHorizontally=1, CenterVertically=2. Index order below is Top, Right, Bottom, Left (= bit index).
        private const int Top = 0, Right = 1, Bottom = 2, Left = 3;
        private const int CenterHorizontally = 1, CenterVertically = 2;

        // NotchSolution EdgeEvaluationMode
        private const int ModeOn = 0, ModeBalanced = 1, ModeOff = 2;

        public enum LegacyKind { NotchSolutionSafePadding, LeanSafeArea, PinToSafeArea }

        private static readonly Dictionary<string, LegacyKind> KnownTypes = new Dictionary<string, LegacyKind>
        {
            ["E7.NotchSolution.SafePadding"] = LegacyKind.NotchSolutionSafePadding,
            ["Lean.Gui.LeanSafeArea"] = LegacyKind.LeanSafeArea,
            ["PinToSafeArea"] = LegacyKind.PinToSafeArea
        };

        private static readonly Regex ExternalReference = new Regex(@"\{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled);

        private static readonly Regex CodeUsage = new Regex(@"\b(SafePadding|LeanSafeArea|PinToSafeArea)\b", RegexOptions.Compiled);

        #region Data

        public sealed class LegacyScript
        {
            public LegacyKind Kind;
            public string Guid;
            public string Path;
        }

        /// <summary>One old component found in a scene or prefab, with what the migration would do with it.</summary>
        public sealed class Usage
        {
            public string AssetPath;
            public string ObjectPath; // readable hierarchy path
            public string IndexPath;  // sibling indexes, for MissingScriptLocator.Select
            public LegacyKind Kind;
            public bool Convertible;
            public string Plan;    // what the native component gets, e.g. "Edges Top|Bottom, reference Portrait"
            public string Problem; // why it is left alone (Convertible == false)
        }

        public sealed class Detection
        {
            public bool NativeAvailable;
            public string UguiVersion;
            public readonly List<LegacyScript> Scripts = new List<LegacyScript>();
            public readonly Dictionary<string, int> ComponentsPerAsset = new Dictionary<string, int>();
            public readonly List<string> CodeReferences = new List<string>(); // scripts that use the old types
            public readonly List<string> ManualOnly = new List<string>();     // safe areas driven from code

            public int ComponentCount => ComponentsPerAsset.Values.Sum();
            public bool HasLegacy => ComponentCount > 0 || ManualOnly.Count > 0;

            public string Summary
            {
                get
                {
                    if (!HasLegacy) return "No old safe-area component found.";

                    var text = $"{ComponentCount} old safe-area component(s) in {ComponentsPerAsset.Count} scene(s)/prefab(s)";
                    var kinds = Scripts.Select(s => s.Kind.ToString()).Distinct().ToList();
                    if (kinds.Count > 0) text += " (" + string.Join(", ", kinds) + ")";
                    text += ".";
                    if (ManualOnly.Count > 0)
                        text += $" {ManualOnly.Count} safe area(s) driven from code need a manual change.";
                    if (!NativeAvailable)
                        text += $" Unity's own Safe Area needs uGUI 2.6+ (Unity 6.6+); this project has uGUI {UguiVersion ?? "older"}.";
                    return text;
                }
            }
        }

        public sealed class Result
        {
            public bool DryRun;
            public readonly List<Usage> Converted = new List<Usage>();
            public readonly List<Usage> Skipped = new List<Usage>();
            public readonly List<string> Errors = new List<string>();
            public readonly List<CleanupModificationRecord> Modifications = new List<CleanupModificationRecord>();
            public string BackupPath;

            public string Summary
            {
                get
                {
                    var verb = DryRun ? "would convert" : "converted";
                    var text = $"Safe Area: {verb} {Converted.Count} component(s); {Skipped.Count} left for manual review";
                    if (Errors.Count > 0) text += $"; {Errors.Count} error(s)";
                    if (!string.IsNullOrEmpty(BackupPath)) text += $". Backup: {BackupPath}";
                    return text + ".";
                }
            }
        }

        #endregion

        #region Detection

        public static Type NativeType => Type.GetType(NativeTypeName, false);

        public static bool NativeAvailable => NativeType != null;

        /// <summary>The old safe-area scripts present in the project (cheap: no scene or prefab is read).</summary>
        public static List<LegacyScript> FindLegacyScripts()
        {
            var found = new List<LegacyScript>();
            var guids = new[] { "SafePadding", "LeanSafeArea", "PinToSafeArea" }
                .SelectMany(name => AssetDatabase.FindAssets("t:MonoScript " + name))
                .Distinct();
            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                var type = script != null ? script.GetClass() : null;
                var name = type != null ? type.FullName : null;

                // GetClass() is null while scripts do not compile: fall back to the file name.
                if (name == null)
                {
                    var file = Path.GetFileNameWithoutExtension(path);
                    name = KnownTypes.Keys.FirstOrDefault(k => k == file || k.EndsWith("." + file, StringComparison.Ordinal));
                }

                if (name != null && KnownTypes.TryGetValue(name, out var kind))
                    found.Add(new LegacyScript { Kind = kind, Guid = guid, Path = path });
            }

            return found;
        }

        /// <summary>
        /// Finds every scene and prefab that uses an old safe-area component by reading their text (no scene is
        /// opened), plus scripts that use the old types and safe areas driven from code.
        /// </summary>
        public static Detection Detect()
        {
            var detection = new Detection { NativeAvailable = NativeAvailable, UguiVersion = ReadUguiVersion() };
            detection.Scripts.AddRange(FindLegacyScripts());

            if (detection.Scripts.Count > 0)
            {
                var needles = detection.Scripts.Select(s => "guid: " + s.Guid).ToList();
                var assets = CleanupAssetUtility.GetProjectScenePaths().Concat(CleanupAssetUtility.GetProjectPrefabPaths());
                foreach (var path in assets)
                {
                    var count = CountOccurrences(path, needles);
                    if (count > 0) detection.ComponentsPerAsset[path] = count;
                }
            }

            ScanCode(detection);
            return detection;
        }

        private static int CountOccurrences(string path, List<string> needles)
        {
            try
            {
                var text = File.ReadAllText(path);
                var count = 0;
                foreach (var needle in needles)
                {
                    var index = 0;
                    while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
                    {
                        // Only component script references count, not other fields that happen to hold the GUID.
                        var lineStart = text.LastIndexOf('\n', index) + 1;
                        if (text.IndexOf("m_Script:", lineStart, index - lineStart, StringComparison.Ordinal) >= 0)
                            count++;
                        index += needle.Length;
                    }
                }

                return count;
            }
            catch (IOException)
            {
                return 0;
            }
        }

        private static void ScanCode(Detection detection)
        {
            var ownFiles = new HashSet<string>(detection.Scripts.Select(s => s.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var guid in AssetDatabase.FindAssets("t:MonoScript", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || ownFiles.Contains(path)) continue;
                if (IsInsidePack(path)) continue;

                string text;
                try
                {
                    text = File.ReadAllText(path);
                }
                catch (IOException)
                {
                    continue;
                }

                if (text.IndexOf("class NotchSaveArea", StringComparison.Ordinal) >= 0)
                    detection.ManualOnly.Add(path + ": Watermelon NotchSaveArea is driven from code (UIController). " +
                                             "Replace it by putting Unity's Safe Area on each panel it registers; its banner offset (90 px) has no native equivalent.");
                else if (CodeUsage.IsMatch(text))
                    detection.CodeReferences.Add(path);
            }
        }

        // The packs reference their own types everywhere; only project code that uses them matters.
        private static bool IsInsidePack(string path)
        {
            return path.IndexOf("/NotchSolution/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   path.StartsWith("Assets/Lean/", StringComparison.OrdinalIgnoreCase);
        }

        private static string ReadUguiVersion()
        {
            try
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Canvas).Assembly)
                           ?? UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Graphic).Assembly);
                return info?.version;
            }
            catch (Exception)
            {
                return null;
            }
        }

        #endregion

        #region Migration

        /// <summary>
        /// Converts every old component that maps exactly to the native one. With <paramref name="dryRun"/> nothing is
        /// changed: the result says what would be converted and what would be left. Scenes and prefabs that change are
        /// copied under <see cref="BackupRoot"/> first. Open scenes with unsaved changes stop the migration (nothing is
        /// changed) unless <paramref name="interactive"/> lets Unity ask to save them.
        /// </summary>
        public static Result Migrate(Detection detection = null, bool dryRun = false, bool interactive = true)
        {
            detection = detection ?? Detect();
            var result = new Result { DryRun = dryRun };

            if (!detection.NativeAvailable)
            {
                result.Errors.Add("Unity's Safe Area (UnityEngine.UI.SafeArea) is not available: update to Unity 6.6+ (uGUI 2.6+) first.");
                return result;
            }

            if (detection.ComponentCount == 0)
                return result;

            if (!dryRun && !PrepareOpenScenes(interactive, result))
                return result;

            var context = new Context(detection, dryRun, result);
            try
            {
                foreach (var path in detection.ComponentsPerAsset.Keys.OrderBy(p => p.EndsWith(".unity") ? 1 : 0))
                {
                    try
                    {
                        if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                            MigratePrefab(path, context);
                        else
                            MigrateScene(path, context);
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add($"{path}: {ex.Message}");
                        Debug.LogException(ex);
                    }
                }
            }
            finally
            {
                if (!dryRun) AssetDatabase.SaveAssets();
            }

            result.BackupPath = context.BackupFolder;
            return result;
        }

        private static bool PrepareOpenScenes(bool interactive, Result result)
        {
            var dirty = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Any(s => s.isDirty);
            if (!dirty) return true;

            if (interactive && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return true;

            result.Errors.Add("Open scenes have unsaved changes: save them first. Nothing was changed.");
            return false;
        }

        private sealed class Context
        {
            public readonly Detection Detection;
            public readonly bool DryRun;
            public readonly Result Result;
            public readonly Dictionary<string, LegacyKind> KindByGuid;
            public readonly HashSet<LegacyKind> BlockedKinds = new HashSet<LegacyKind>();
            public readonly ScreenOrientation ProjectOrientation = ProjectReferenceOrientation();
            public readonly List<ScreenOrientation> Orientations = AllowedOrientations();
            public string BackupFolder;

            private HashSet<string> _externalRefs;

            /// <summary>
            /// "fileID|guid" of every object another scene or prefab points at: overrides of prefab variants and
            /// instances (m_Modifications targets) and object references. Converting such a component would drop them.
            /// </summary>
            public bool IsReferencedElsewhere(string assetPath, long localId)
            {
                if (_externalRefs == null) _externalRefs = IndexExternalReferences();
                var guid = AssetDatabase.AssetPathToGUID(assetPath);
                return _externalRefs.Contains(localId + "|" + guid);
            }

            private static HashSet<string> IndexExternalReferences()
            {
                var refs = new HashSet<string>();
                var paths = CleanupAssetUtility.GetProjectScenePaths().Concat(CleanupAssetUtility.GetProjectPrefabPaths());
                foreach (var path in paths)
                {
                    string text;
                    try { text = File.ReadAllText(path); }
                    catch (IOException) { continue; }

                    var ownGuid = AssetDatabase.AssetPathToGUID(path);
                    foreach (Match m in ExternalReference.Matches(text))
                        if (m.Groups[2].Value != ownGuid)
                            refs.Add(m.Groups[1].Value + "|" + m.Groups[2].Value);
                }

                return refs;
            }

            public Context(Detection detection, bool dryRun, Result result)
            {
                Detection = detection;
                DryRun = dryRun;
                Result = result;
                KindByGuid = detection.Scripts.ToDictionary(s => s.Guid, s => s.Kind);

                // Code that calls GetComponent<SafePadding>() and the like would silently get null afterwards.
                foreach (var path in detection.CodeReferences)
                {
                    string text;
                    try { text = File.ReadAllText(path); }
                    catch (IOException) { continue; }

                    foreach (Match m in CodeUsage.Matches(text))
                    {
                        if (m.Value == "SafePadding") BlockedKinds.Add(LegacyKind.NotchSolutionSafePadding);
                        else if (m.Value == "LeanSafeArea") BlockedKinds.Add(LegacyKind.LeanSafeArea);
                        else BlockedKinds.Add(LegacyKind.PinToSafeArea);
                    }
                }
            }

            public void Commit(List<Usage> converted)
            {
                foreach (var usage in converted)
                {
                    Result.Converted.Add(usage);
                    Result.Modifications.Add(new CleanupModificationRecord
                    {
                        AssetPath = usage.AssetPath,
                        ActionTaken = $"{usage.ObjectPath}: {usage.Kind} → Unity Safe Area ({usage.Plan})",
                        ItemsFixed = 1,
                        IsScene = usage.AssetPath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase),
                        IsPrefab = usage.AssetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                    });
                }
            }

            public void Backup(string assetPath)
            {
                if (DryRun) return;
                if (BackupFolder == null)
                    BackupFolder = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss")).Replace('\\', '/');

                var target = Path.Combine(BackupFolder, assetPath);
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? BackupFolder);
                File.Copy(assetPath, target, true);
            }
        }

        private static void MigratePrefab(string path, Context context)
        {
            var localIds = new Dictionary<string, long>();
            foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (obj is MonoBehaviour mb && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mb, out _, out long localId))
                    localIds[ComponentKey(mb)] = localId;
            }

            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var pending = ProcessHierarchy(path, new[] { root }, context, localIds);
                if (pending.Count > 0 && !context.DryRun)
                {
                    context.Backup(path);
                    PrefabUtility.SaveAsPrefabAsset(root, path, out var saved);
                    if (!saved) throw new InvalidOperationException("Unity could not save the prefab.");
                }

                context.Commit(pending);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static void MigrateScene(string path, Context context)
        {
            var scene = SceneManager.GetSceneByPath(path);
            var openedHere = !scene.IsValid() || !scene.isLoaded;
            if (openedHere)
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);

            // Every change goes into one Undo group: if a conversion fails half-way in a scene that was already
            // open, it is rolled back instead of leaving the scene edited in memory.
            Undo.IncrementCurrentGroup();
            var undoGroup = Undo.GetCurrentGroup();
            try
            {
                var pending = ProcessHierarchy(path, scene.GetRootGameObjects(), context, null);
                if (pending.Count > 0 && !context.DryRun)
                {
                    context.Backup(path);
                    EditorSceneManager.MarkSceneDirty(scene);
                    if (!EditorSceneManager.SaveScene(scene))
                        throw new InvalidOperationException("Unity could not save the scene.");
                }

                context.Commit(pending);
            }
            catch
            {
                if (!context.DryRun && !openedHere) Undo.RevertAllDownToGroup(undoGroup);
                throw;
            }
            finally
            {
                if (openedHere && SceneManager.sceneCount > 1)
                    EditorSceneManager.CloseScene(scene, true);
            }
        }

        /// <summary>The conversions done in memory (or, in a dry run, possible); recorded once the asset is saved.</summary>
        private static List<Usage> ProcessHierarchy(string assetPath, IEnumerable<GameObject> roots, Context context,
            Dictionary<string, long> prefabLocalIds)
        {
            var behaviours = roots.SelectMany(r => r.GetComponentsInChildren<MonoBehaviour>(true)).Where(b => b != null).ToList();
            var legacy = behaviours.Select(b => (behaviour: b, kind: KindOf(b, context))).Where(x => x.kind.HasValue).ToList();
            var pending = new List<Usage>();
            if (legacy.Count == 0) return pending;

            var referenced = FindReferencedObjects(behaviours);

            foreach (var (behaviour, kind) in legacy)
            {
                // Defined in another prefab (nested or base of a variant): it is converted there.
                if (PrefabUtility.IsPartOfPrefabInstance(behaviour) && !PrefabUtility.IsAddedComponentOverride(behaviour))
                    continue;

                var usage = Plan(assetPath, behaviour, kind.Value, context, referenced, out var plan);
                if (usage.Convertible && prefabLocalIds != null &&
                    prefabLocalIds.TryGetValue(ComponentKey(behaviour), out var localId) &&
                    context.IsReferencedElsewhere(assetPath, localId))
                {
                    usage.Convertible = false;
                    usage.Problem = "a prefab variant or a scene instance overrides (or references) this component; converting it would drop those overrides. Convert it by hand and copy the overrides.";
                }

                if (!usage.Convertible)
                {
                    context.Result.Skipped.Add(usage);
                    continue;
                }

                // Throws (aborting the whole asset, which is then not saved) rather than leave it half converted.
                if (!context.DryRun) Apply(behaviour, plan, usage);
                pending.Add(usage);
            }

            return pending;
        }

        private static LegacyKind? KindOf(MonoBehaviour behaviour, Context context)
        {
            var script = MonoScript.FromMonoBehaviour(behaviour);
            if (script == null) return null;
            var guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(script));
            return context.KindByGuid.TryGetValue(guid, out var kind) ? kind : (LegacyKind?)null;
        }

        private static HashSet<UnityEngine.Object> FindReferencedObjects(List<MonoBehaviour> behaviours)
        {
            var referenced = new HashSet<UnityEngine.Object>();
            foreach (var behaviour in behaviours)
            {
                var so = new SerializedObject(behaviour);
                var it = so.GetIterator();
                while (it.Next(true))
                {
                    if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue != null &&
                        it.objectReferenceValue != behaviour && it.name != "m_Script")
                        referenced.Add(it.objectReferenceValue);
                }
            }

            return referenced;
        }

        private struct NativePlan
        {
            public int Edges;
            public int Alignment;
            public ScreenOrientation Reference;
        }

        private static Usage Plan(string assetPath, MonoBehaviour behaviour, LegacyKind kind, Context context,
            HashSet<UnityEngine.Object> referenced, out NativePlan plan)
        {
            var usage = new Usage
            {
                AssetPath = assetPath,
                ObjectPath = PathOf(behaviour.transform),
                IndexPath = MissingScriptLocator.IndexPath(behaviour.gameObject),
                Kind = kind
            };
            plan = new NativePlan { Reference = context.ProjectOrientation };

            var problem = CommonProblem(behaviour, kind, context, referenced);
            if (problem == null)
            {
                // What the old component did on a portrait screen and on a landscape screen.
                NativePlan portrait = default, landscape = default;
                var so = new SerializedObject(behaviour);
                switch (kind)
                {
                    case LegacyKind.NotchSolutionSafePadding:
                        problem = PlanSafePadding(so, out portrait, out landscape);
                        break;
                    case LegacyKind.LeanSafeArea:
                        problem = PlanLean(so, (RectTransform)behaviour.transform, out portrait);
                        landscape = portrait;
                        break;
                    default:
                        problem = PlanPin((RectTransform)behaviour.transform, out portrait);
                        landscape = portrait;
                        break;
                }

                if (problem == null)
                    problem = FitOrientations(portrait, landscape, context, ref plan);
            }

            usage.Convertible = problem == null;
            usage.Problem = problem;
            usage.Plan = Describe(plan);
            return usage;
        }

        private static string CommonProblem(MonoBehaviour behaviour, LegacyKind kind, Context context, HashSet<UnityEngine.Object> referenced)
        {
            if (context.BlockedKinds.Contains(kind))
                return $"project code uses {kind} (see the code references); converting would make it find nothing.";

            if (referenced.Contains(behaviour))
                return "another component references this one in a field; converting would break that reference.";

            if (!(behaviour.transform is RectTransform rect))
                return "not on a RectTransform.";

            if (behaviour.GetComponent(NativeType) != null)
                return "the GameObject already has Unity's Safe Area: remove the old component by hand.";

            foreach (var other in behaviour.GetComponents<Component>())
            {
                if (other is UnityEngine.UI.LayoutGroup || other is ContentSizeFitter || other is AspectRatioFitter)
                    return $"{other.GetType().Name} also drives this RectTransform; Unity's Safe Area needs to be the only one.";
            }

            var parentProblem = ParentProblem(rect);
            return parentProblem;
        }

        // Unity's Safe Area sets anchors relative to the PARENT; the old components measured the whole canvas.
        // They only agree when every parent up to the root canvas fills its own parent.
        private static string ParentProblem(RectTransform rect)
        {
            for (var parent = rect.parent as RectTransform; parent != null; parent = parent.parent as RectTransform)
            {
                var canvas = parent.GetComponent<Canvas>();
                if (canvas != null && canvas.isRootCanvas) return null;

                var fills = parent.anchorMin == Vector2.zero && parent.anchorMax == Vector2.one &&
                            parent.offsetMin == Vector2.zero && parent.offsetMax == Vector2.zero;
                if (!fills)
                    return $"parent '{parent.name}' does not fill the screen; Unity's Safe Area would measure from it instead of the canvas.";
            }

            // A prefab without its own root canvas: what it measures from depends on where it is instantiated.
            return "no root Canvas above it in this asset (prefab placed under another UI at runtime); Unity's Safe Area measures from the parent it ends up under. Convert it by hand where it is instantiated.";
        }

        // Unity's Safe Area authors edges for ONE reference orientation and rotates them with the device; the old
        // components used the same screen edges (or a portrait/landscape pair) whatever the rotation. Pick a
        // reference for which every orientation the game allows ends up with the same screen edges as before.
        private static string FitOrientations(NativePlan portrait, NativePlan landscape, Context context, ref NativePlan plan)
        {
            var allowed = context.Orientations;
            var candidates = new List<ScreenOrientation> { context.ProjectOrientation };
            candidates.AddRange(allowed.Where(o => o != context.ProjectOrientation));

            foreach (var reference in candidates)
            {
                var authored = IsLandscape(reference) ? landscape : portrait;
                var fits = allowed.All(current =>
                {
                    var expected = IsLandscape(current) ? landscape : portrait;
                    var edges = RotateEdges(authored.Edges, LocalIndex(reference) - LocalIndex(current));
                    var alignment = IsLandscape(current) != IsLandscape(reference) ? SwapAlignment(authored.Alignment) : authored.Alignment;
                    return edges == expected.Edges && alignment == expected.Alignment;
                });

                if (!fits) continue;

                plan.Edges = authored.Edges;
                plan.Alignment = authored.Alignment;
                plan.Reference = reference;
                return null;
            }

            plan.Edges = portrait.Edges;
            plan.Alignment = portrait.Alignment;
            return "the game allows orientations (" + string.Join(", ", allowed) + ") where Unity's Safe Area would turn these edges " +
                   "with the screen while the old component kept them fixed; set the edges by hand and check each orientation.";
        }

        // Same order as UnityEngine.UI.SafeArea's own orientation enum (clockwise).
        private static int LocalIndex(ScreenOrientation orientation)
        {
            switch (orientation)
            {
                case ScreenOrientation.LandscapeLeft: return 1;
                case ScreenOrientation.PortraitUpsideDown: return 2;
                case ScreenOrientation.LandscapeRight: return 3;
                default: return 0;
            }
        }

        private static bool IsLandscape(ScreenOrientation orientation) =>
            orientation == ScreenOrientation.LandscapeLeft || orientation == ScreenOrientation.LandscapeRight;

        // Mirrors SafeArea.RotateFlag: a 4-bit circular shift of Top|Right|Bottom|Left.
        private static int RotateEdges(int edges, int shift)
        {
            var bits = edges & 0b1111;
            var n = (shift % 4 + 4) % 4;
            return ((bits << n) | (bits >> (4 - n))) & 0b1111;
        }

        private static int SwapAlignment(int alignment)
        {
            var swapped = 0;
            if ((alignment & CenterHorizontally) != 0) swapped |= CenterVertically;
            if ((alignment & CenterVertically) != 0) swapped |= CenterHorizontally;
            return swapped;
        }

        private static string PlanSafePadding(SerializedObject so, out NativePlan portraitPlan, out NativePlan landscapePlan)
        {
            portraitPlan = default;
            landscapePlan = default;

            var influence = so.FindProperty("influence");
            if (influence != null && influence.floatValue < 0.999f)
                return $"influence is {influence.floatValue:0.##} (partial padding); Unity's Safe Area always applies the whole inset.";

            var flip = so.FindProperty("flipPadding");
            if (flip != null && flip.boolValue)
                return "flip padding is on; Unity's Safe Area has no equivalent.";

            var portrait = ReadModes(so, "portraitOrDefaultPaddings");
            if (portrait == null)
                return "could not read its padding settings.";

            var problem = ModesToPlan(portrait, out portraitPlan);
            if (problem != null) return problem;

            var orientationType = so.FindProperty("orientationType");
            var dual = orientationType != null && orientationType.enumValueIndex == 1;
            if (!dual)
            {
                landscapePlan = portraitPlan;
                return null;
            }

            var landscape = ReadModes(so, "landscapePaddings");
            if (landscape == null)
                return "could not read its landscape padding settings.";

            return ModesToPlan(landscape, out landscapePlan);
        }

        private static int[] ReadModes(SerializedObject so, string field)
        {
            var root = so.FindProperty(field);
            if (root == null) return null;

            var top = root.FindPropertyRelative("top");
            var right = root.FindPropertyRelative("right");
            var bottom = root.FindPropertyRelative("bottom");
            var left = root.FindPropertyRelative("left");
            if (top == null || right == null || bottom == null || left == null) return null;

            return new[] { top.intValue, right.intValue, bottom.intValue, left.intValue };
        }

        private static string ModesToPlan(int[] modes, out NativePlan plan)
        {
            plan = default;
            if (!PairToPlan(modes[Left], modes[Right], Left, Right, CenterHorizontally, ref plan) ||
                !PairToPlan(modes[Top], modes[Bottom], Top, Bottom, CenterVertically, ref plan))
                return "\"Balanced\" is set on only one side of an axis; Unity's Safe Area can only center both sides together.";

            return null;
        }

        private static bool PairToPlan(int a, int b, int edgeA, int edgeB, int center, ref NativePlan plan)
        {
            var balancedA = a == ModeBalanced;
            var balancedB = b == ModeBalanced;
            if (balancedA != balancedB) return false;

            if (balancedA) plan.Alignment |= center;
            if (a == ModeOn || balancedA) plan.Edges |= 1 << edgeA;
            if (b == ModeOn || balancedB) plan.Edges |= 1 << edgeB;
            return true;
        }

        private static string PlanLean(SerializedObject so, RectTransform rect, out NativePlan plan)
        {
            plan = default;
            var hRange = so.FindProperty("horizontalRange");
            var vRange = so.FindProperty("verticalRange");
            if ((hRange != null && hRange.vector2Value != new Vector2(0f, 1f)) ||
                (vRange != null && vRange.vector2Value != new Vector2(0f, 1f)))
                return "it limits the safe area to a custom range; Unity's Safe Area has no ranges.";

            if (rect.offsetMin != Vector2.zero || rect.offsetMax != Vector2.zero)
                return "its RectTransform has offsets that Unity's Safe Area would reset to zero.";

            var horizontal = so.FindProperty("horizontal");
            var vertical = so.FindProperty("vertical");
            if (horizontal == null || horizontal.boolValue) plan.Edges |= (1 << Left) | (1 << Right);
            if (vertical == null || vertical.boolValue) plan.Edges |= (1 << Top) | (1 << Bottom);
            return null;
        }

        private static string PlanPin(RectTransform rect, out NativePlan plan)
        {
            plan = default;
            if (rect.anchorMin != Vector2.zero || rect.anchorMax != Vector2.one)
                return "its anchors do not stretch to the parent; PinToSafeArea only moved the edges, Unity's Safe Area moves the anchors.";

            if (rect.offsetMin != Vector2.zero || rect.offsetMax != Vector2.zero)
                return "its RectTransform has offsets that Unity's Safe Area would reset to zero.";

            plan.Edges = (1 << Top) | (1 << Right) | (1 << Bottom) | (1 << Left);
            return null;
        }

        private static void Apply(MonoBehaviour behaviour, NativePlan plan, Usage usage)
        {
            var go = behaviour.gameObject;
            var type = NativeType ?? throw new InvalidOperationException("UnityEngine.UI.SafeArea is not available in this uGUI version.");

            // Everything the replacement needs is checked BEFORE the old component goes away.
            var edges = type.GetProperty("Edges");
            var alignment = type.GetProperty("Alignment");
            var reference = type.GetProperty("ReferenceOrientation");
            if (edges == null || alignment == null || reference == null)
                throw new InvalidOperationException("UnityEngine.UI.SafeArea has no Edges/Alignment/ReferenceOrientation property in this uGUI version.");

            Undo.DestroyObjectImmediate(behaviour);
            var native = Undo.AddComponent(go, type);
            if (native == null)
                throw new InvalidOperationException($"Unity refused to add its Safe Area component on {usage.ObjectPath}.");

            reference.SetValue(native, plan.Reference);
            edges.SetValue(native, Enum.ToObject(edges.PropertyType, plan.Edges));
            alignment.SetValue(native, Enum.ToObject(alignment.PropertyType, plan.Alignment));

            // The serialized edges have no default: read them back so a silent no-op cannot slip through.
            if (Convert.ToInt32(edges.GetValue(native)) != plan.Edges)
                throw new InvalidOperationException($"Unity's Safe Area on {usage.ObjectPath} did not keep the edges {Describe(plan)}.");

            EditorUtility.SetDirty(native);
        }

        #endregion

        #region Helpers

        /// <summary>Portrait, or LandscapeLeft for a landscape-only game (from Player Settings).</summary>
        public static ScreenOrientation ProjectReferenceOrientation()
        {
            switch (PlayerSettings.defaultInterfaceOrientation)
            {
                case UIOrientation.LandscapeLeft:
                case UIOrientation.LandscapeRight:
                    return ScreenOrientation.LandscapeLeft;
                case UIOrientation.AutoRotation:
                    var portrait = PlayerSettings.allowedAutorotateToPortrait || PlayerSettings.allowedAutorotateToPortraitUpsideDown;
                    var landscape = PlayerSettings.allowedAutorotateToLandscapeLeft || PlayerSettings.allowedAutorotateToLandscapeRight;
                    return landscape && !portrait ? ScreenOrientation.LandscapeLeft : ScreenOrientation.Portrait;
                default:
                    return ScreenOrientation.Portrait;
            }
        }

        /// <summary>Every orientation the built game can show (from Player Settings).</summary>
        public static List<ScreenOrientation> AllowedOrientations()
        {
            switch (PlayerSettings.defaultInterfaceOrientation)
            {
                case UIOrientation.Portrait: return new List<ScreenOrientation> { ScreenOrientation.Portrait };
                case UIOrientation.PortraitUpsideDown: return new List<ScreenOrientation> { ScreenOrientation.PortraitUpsideDown };
                case UIOrientation.LandscapeLeft: return new List<ScreenOrientation> { ScreenOrientation.LandscapeLeft };
                case UIOrientation.LandscapeRight: return new List<ScreenOrientation> { ScreenOrientation.LandscapeRight };
            }

            var list = new List<ScreenOrientation>();
            if (PlayerSettings.allowedAutorotateToPortrait) list.Add(ScreenOrientation.Portrait);
            if (PlayerSettings.allowedAutorotateToLandscapeLeft) list.Add(ScreenOrientation.LandscapeLeft);
            if (PlayerSettings.allowedAutorotateToPortraitUpsideDown) list.Add(ScreenOrientation.PortraitUpsideDown);
            if (PlayerSettings.allowedAutorotateToLandscapeRight) list.Add(ScreenOrientation.LandscapeRight);
            if (list.Count == 0) list.Add(ScreenOrientation.Portrait);
            return list;
        }

        private static string Describe(NativePlan plan)
        {
            var names = new List<string>();
            if ((plan.Edges & (1 << Top)) != 0) names.Add("Top");
            if ((plan.Edges & (1 << Right)) != 0) names.Add("Right");
            if ((plan.Edges & (1 << Bottom)) != 0) names.Add("Bottom");
            if ((plan.Edges & (1 << Left)) != 0) names.Add("Left");

            var text = "Edges " + (names.Count == 0 ? "none" : string.Join("|", names));
            if ((plan.Alignment & CenterHorizontally) != 0) text += ", center horizontally";
            if ((plan.Alignment & CenterVertically) != 0) text += ", center vertically";
            return text + ", reference " + plan.Reference;
        }

        // Same key for a component of the prefab asset and its copy from LoadPrefabContents: where it sits in the
        // hierarchy, its type, and which one it is among components of that type on its GameObject.
        private static string ComponentKey(MonoBehaviour behaviour)
        {
            var type = behaviour.GetType();
            var index = Array.IndexOf(behaviour.GetComponents(type), behaviour);
            return MissingScriptLocator.IndexPath(behaviour.gameObject) + "|" + type.FullName + "|" + index;
        }

        private static string PathOf(Transform transform)
        {
            var names = new List<string>();
            for (var t = transform; t != null; t = t.parent)
                names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }

        #endregion
    }
}
