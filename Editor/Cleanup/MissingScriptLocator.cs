using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Says WHERE a missing script is and WHICH script it was. Unity only reports "missing", but the scene/prefab
    /// file still holds the component with its old script GUID (and, in Unity 6, often the class name). The GUID
    /// is then looked up in package caches, migration backups and git history to recover the script's name.
    /// </summary>
    public static class MissingScriptLocator
    {
        /// <summary>One missing component as stored in a scene/prefab file.</summary>
        public sealed class MissingComponent
        {
            public string ScriptGuid;
            public long ScriptFileId;
            public string ClassIdentifier;
            public List<string> FieldNames = new List<string>();
        }

        private static readonly Regex DocumentHeader = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex GameObjectRef = new Regex(@"^\s*m_GameObject:\s*\{fileID:\s*(-?\d+)", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex ScriptRef = new Regex(@"^\s*m_Script:\s*\{fileID:\s*(-?\d+)(?:,\s*guid:\s*([0-9a-fA-F]{32}))?", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex ClassIdentifier = new Regex(@"^\s*m_EditorClassIdentifier:[ \t]*([^\r\n]*?)[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex FieldLine = new Regex(@"^  (\w+):", RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Dictionary<string, Dictionary<long, List<MissingComponent>>> FileCache = new Dictionary<string, Dictionary<long, List<MissingComponent>>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> NameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, string> _metaIndex;

        /// <summary>Clears the per-scan caches (file contents change between scans).</summary>
        public static void BeginScan()
        {
            FileCache.Clear();
            NameCache.Clear();
            _metaIndex = null;
        }

        #region Where

        /// <summary>"Root/Child/Leaf" for display.</summary>
        public static string HierarchyPath(GameObject go)
        {
            var names = new List<string>();
            for (var t = go.transform; t != null; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }

        /// <summary>Sibling indexes from the root ("rootIndex/child/child"): survives duplicate names.</summary>
        public static string IndexPath(GameObject go)
        {
            var indexes = new List<int>();
            var t = go.transform;
            while (t.parent != null)
            {
                indexes.Add(t.GetSiblingIndex());
                t = t.parent;
            }

            var roots = go.scene.IsValid() ? go.scene.GetRootGameObjects() : null;
            indexes.Add(roots != null ? Array.IndexOf(roots, t.gameObject) : 0);
            indexes.Reverse();
            return string.Join("/", indexes);
        }

        /// <summary>Opens the scene (or the prefab in Prefab Mode) and selects the GameObject at <paramref name="indexPath"/>.</summary>
        public static void Select(string assetPath, string indexPath, bool isScene)
        {
            GameObject target = null;
            if (isScene)
            {
                var scene = SceneManager.GetSceneByPath(assetPath);
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
                    scene = EditorSceneManager.OpenScene(assetPath, OpenSceneMode.Single);
                }

                target = Resolve(scene.GetRootGameObjects(), indexPath, true);
            }
            else
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
                if (prefab == null) return;
                AssetDatabase.OpenAsset(prefab);
                var stage = UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null && stage.assetPath == assetPath)
                    target = Resolve(new[] { stage.prefabContentsRoot }, indexPath, false);
            }

            if (target == null)
            {
                Debug.LogWarning($"[MissingScripts] Could not find the GameObject {indexPath} in {assetPath}; re-scan, the file may have changed.");
                CleanupAssetUtility.PingAsset(assetPath);
                return;
            }

            Selection.activeGameObject = target;
            EditorGUIUtility.PingObject(target);
            SceneView.FrameLastActiveSceneView();
        }

        private static GameObject Resolve(GameObject[] roots, string indexPath, bool firstIsRootIndex)
        {
            var parts = (indexPath ?? string.Empty).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
            if (parts.Count == 0 || roots == null || roots.Length == 0) return null;

            int rootIndex = firstIsRootIndex ? parts[0] : 0;
            if (rootIndex < 0 || rootIndex >= roots.Length) return null;

            var t = roots[rootIndex].transform;
            foreach (var index in parts.Skip(1))
            {
                if (index < 0 || index >= t.childCount) return null;
                t = t.GetChild(index);
            }

            return t.gameObject;
        }

        #endregion

        #region Which

        /// <summary>
        /// Names of the missing scripts on <paramref name="go"/>, read from the file that defines the object
        /// (the scene/prefab itself, and every prefab it comes from). Fewer names than missing components
        /// means some could not be traced.
        /// </summary>
        public static List<string> Describe(GameObject go, string containerPath, out string origin)
        {
            origin = null;
            var found = new List<MissingComponent>();

            // The object itself in its own file (scene object or prefab asset child).
            if (TryLocalId(go, containerPath, out long ownId))
                found.AddRange(MissingIn(containerPath, ownId));

            // Components that come from a prefab (instance in a scene, nested prefab, variant base).
            UnityEngine.Object source = go;
            for (int depth = 0; depth < 8; depth++)
            {
                source = PrefabUtility.GetCorrespondingObjectFromSource(source);
                if (source == null) break;

                var sourcePath = AssetDatabase.GetAssetPath(source);
                if (string.IsNullOrEmpty(sourcePath)) break;
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string _, out long sourceId)) break;

                var inSource = MissingIn(sourcePath, sourceId);
                if (inSource.Count > 0 && origin == null && !string.Equals(sourcePath, containerPath, StringComparison.OrdinalIgnoreCase))
                    origin = sourcePath;
                found.AddRange(inSource);
            }

            return found.Select(Name).Distinct().ToList();
        }

        private static bool TryLocalId(GameObject go, string containerPath, out long id)
        {
            id = 0;
            if (go.scene.IsValid() && !string.IsNullOrEmpty(go.scene.path))
            {
                var gid = GlobalObjectId.GetGlobalObjectIdSlow(go);
                if (gid.identifierType != 2) return false;
                // Prefab instance objects are stored "stripped" in the scene: fileID = instance ^ source.
                id = gid.targetPrefabId == 0
                    ? (long)gid.targetObjectId
                    : (long)((gid.targetObjectId ^ gid.targetPrefabId) & 0x7FFFFFFFFFFFFFFFUL);
                return true;
            }

            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(go, out string _, out id);
        }

        private static List<MissingComponent> MissingIn(string filePath, long gameObjectId)
        {
            if (!FileCache.TryGetValue(filePath, out var map))
            {
                map = ParseMissing(filePath);
                FileCache[filePath] = map;
            }

            return map.TryGetValue(gameObjectId, out var list) ? list : new List<MissingComponent>();
        }

        /// <summary>A MonoBehaviour document (component, ScriptableObject or sub-asset) whose script no longer resolves.</summary>
        public sealed class MissingDocument
        {
            /// <summary>Local fileID of the MonoBehaviour document itself.</summary>
            public long LocalId;

            /// <summary>fileID of the GameObject that owns it; 0 for a ScriptableObject or sub-asset.</summary>
            public long GameObjectId;

            /// <summary>True when this is the first object in the file (the asset's main object).</summary>
            public bool IsFirstDocument;

            public MissingComponent Component;
        }

        /// <summary>MonoBehaviour documents of a YAML file whose script no longer resolves, keyed by GameObject fileID.</summary>
        public static Dictionary<long, List<MissingComponent>> ParseMissing(string filePath)
        {
            var map = new Dictionary<long, List<MissingComponent>>();
            foreach (var missing in ParseMissingDocuments(filePath))
            {
                if (missing.GameObjectId == 0) continue;
                if (!map.TryGetValue(missing.GameObjectId, out var list)) map[missing.GameObjectId] = list = new List<MissingComponent>();
                list.Add(missing.Component);
            }

            return map;
        }

        /// <summary>
        /// Every MonoBehaviour document of a text-serialized file whose script no longer resolves, including the
        /// ones that live on no GameObject (ScriptableObjects, StateMachineBehaviours, Timeline clips...). Those
        /// are what Unity reports at runtime as "Behaviour (Game Object '&lt;null&gt;') is missing".
        /// </summary>
        public static List<MissingDocument> ParseMissingDocuments(string filePath)
        {
            var result = new List<MissingDocument>();
            string text;
            try
            {
                if (!File.Exists(filePath) || !IsTextSerialized(filePath)) return result;
                text = File.ReadAllText(filePath);
            }
            catch (Exception)
            {
                return result;
            }

            var headers = DocumentHeader.Matches(text);
            for (int i = 0; i < headers.Count; i++)
            {
                if (headers[i].Groups[1].Value != "114") continue;
                int start = headers[i].Index;
                int end = i + 1 < headers.Count ? headers[i + 1].Index : text.Length;
                var doc = text.Substring(start, end - start);

                var script = ScriptRef.Match(doc);
                if (!script.Success) continue;

                long scriptFileId = long.Parse(script.Groups[1].Value);
                string guid = script.Groups[2].Value;
                if (ScriptResolves(guid, scriptFileId)) continue;

                var classLine = ClassIdentifier.Match(doc);
                var component = new MissingComponent
                {
                    ScriptGuid = guid,
                    ScriptFileId = scriptFileId,
                    ClassIdentifier = classLine.Groups[1].Value.Trim()
                };

                if (classLine.Success)
                {
                    foreach (Match field in FieldLine.Matches(doc, classLine.Index + classLine.Length))
                    {
                        component.FieldNames.Add(field.Groups[1].Value);
                        if (component.FieldNames.Count >= 6) break;
                    }
                }

                var owner = GameObjectRef.Match(doc);
                result.Add(new MissingDocument
                {
                    LocalId = long.Parse(headers[i].Groups[2].Value),
                    GameObjectId = owner.Success ? long.Parse(owner.Groups[1].Value) : 0,
                    IsFirstDocument = i == 0,
                    Component = component
                });
            }

            return result;
        }

        /// <summary>True when the file starts with the YAML header (reads only the first bytes).</summary>
        private static bool IsTextSerialized(string filePath)
        {
            var buffer = new byte[5];
            using (var stream = File.OpenRead(filePath))
            {
                return stream.Read(buffer, 0, buffer.Length) == buffer.Length &&
                       Encoding.ASCII.GetString(buffer) == "%YAML";
            }
        }

        private static bool ScriptResolves(string guid, long fileId)
        {
            if (string.IsNullOrEmpty(guid)) return fileId != 0;   // built-in class: never "missing"
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path) && !path.StartsWith("Packages/", StringComparison.Ordinal)) return false;
            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return true;   // DLL script: trust Unity's count
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            return script != null && script.GetClass() != null;
        }

        /// <summary>Best name for a missing script, with where it was found.</summary>
        public static string Name(MissingComponent component)
        {
            string key = component.ScriptGuid + ":" + component.ScriptFileId + ":" + component.ClassIdentifier;
            if (NameCache.TryGetValue(key, out var cached)) return cached;

            string name = ResolveName(component);
            if (component.FieldNames.Count > 0 && name.StartsWith("unknown", StringComparison.Ordinal))
                name += $" — fields: {string.Join(", ", component.FieldNames)}";
            NameCache[key] = name;
            return name;
        }

        private static string ResolveName(MissingComponent component)
        {
            string guid = component.ScriptGuid;

            // Unity 6 stores "Assembly::Namespace.Class" next to the script reference.
            if (!string.IsNullOrEmpty(component.ClassIdentifier))
            {
                var cls = component.ClassIdentifier;
                int sep = cls.IndexOf("::", StringComparison.Ordinal);
                return (sep >= 0 ? cls.Substring(sep + 2) : cls) + (sep > 0 ? $" ({cls.Substring(0, sep)})" : string.Empty);
            }

            if (string.IsNullOrEmpty(guid)) return "unknown script";

            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                return path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    ? $"{Path.GetFileNameWithoutExtension(path)} (script exists at {path} but its class does not load: compile error, or class name ≠ file name)"
                    : $"class with fileID {component.ScriptFileId} in {path} (no longer in that DLL)";
            }

            if (MetaIndex().TryGetValue(guid, out var metaPath))
                return $"{Path.GetFileNameWithoutExtension(metaPath.Substring(0, metaPath.Length - 5))} (found in {metaPath.Replace('\\', '/')})";

            var fromGit = FromGitHistory(guid);
            if (fromGit != null)
                return $"{Path.GetFileNameWithoutExtension(fromGit)} (deleted; was {fromGit} in git)";

            return $"unknown script (GUID {guid})";
        }

        /// <summary>GUID → .cs.meta path in places where removed or relocated scripts live.</summary>
        private static Dictionary<string, string> MetaIndex()
        {
            if (_metaIndex != null) return _metaIndex;
            _metaIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var roots = new[]
            {
                "Library/PackageCache", "Packages", "temp_migration_backup", "Library/PackageHub/ConflictBackup",
                ProjectBloatAudit.BackupRoot, "I2MigrationBackup"
            };

            foreach (var root in roots.Where(Directory.Exists))
            {
                IEnumerable<string> metas;
                try { metas = Directory.EnumerateFiles(root, "*.cs.meta", SearchOption.AllDirectories); }
                catch (Exception) { continue; }

                foreach (var meta in metas)
                {
                    try
                    {
                        using (var reader = new StreamReader(meta))
                        {
                            for (int line = 0; line < 3; line++)
                            {
                                var text = reader.ReadLine();
                                if (text == null) break;
                                if (!text.StartsWith("guid:", StringComparison.Ordinal)) continue;
                                var guid = text.Substring(5).Trim();
                                if (!_metaIndex.ContainsKey(guid)) _metaIndex[guid] = meta;
                                break;
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // Unreadable meta: skipped.
                    }
                }
            }

            return _metaIndex;
        }

        /// <summary>Path of the deleted script whose .meta had this GUID, from git history (null without git).</summary>
        private static string FromGitHistory(string guid)
        {
            if (!Directory.Exists(".git") && !File.Exists(".git")) return null;

            try
            {
                var info = new ProcessStartInfo("git", $"log --all -n 1 --name-only --format= -S\"guid: {guid}\" -- \"*.cs.meta\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using (var process = Process.Start(info))
                {
                    if (process == null) return null;
                    var output = process.StandardOutput.ReadToEndAsync();
                    if (!process.WaitForExit(15000))
                    {
                        try { process.Kill(); } catch (Exception) { /* already gone */ }
                        return null;
                    }

                    var line = output.Result.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.EndsWith(".cs.meta", StringComparison.OrdinalIgnoreCase));
                    return line == null ? null : line.Substring(0, line.Length - ".meta".Length);
                }
            }
            catch (Exception)
            {
                return null;   // git not installed or not a repository
            }
        }

        #endregion
    }
}
