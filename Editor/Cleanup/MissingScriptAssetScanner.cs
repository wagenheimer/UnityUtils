using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Finds the missing scripts the GameObject scan cannot see: MonoBehaviour data that lives on no GameObject.
    /// A ScriptableObject whose class was deleted or renamed (typically an old SDK settings asset left in a
    /// Resources folder or in Player Settings &gt; Preloaded Assets), a StateMachineBehaviour of an Animator
    /// Controller or a Timeline clip. Unity reports these at runtime as
    /// "The referenced script on this Behaviour (Game Object '&lt;null&gt;') is missing!".
    /// </summary>
    public static class MissingScriptAssetScanner
    {
        private const string PreloadedAssetsLabel = "Player Settings > Preloaded Assets";
        private const string ProjectSettingsPath = "ProjectSettings/ProjectSettings.asset";
        private const int FilesPerFrame = 25;

        // Text-serialized asset types that can hold MonoBehaviour documents without a GameObject.
        private static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".asset", ".controller", ".overrideController", ".playable", ".mixer", ".preset", ".signal",
            ".prefab", ".unity", ".lighting", ".mask"
        };

        /// <summary>One file with missing-script objects that are not components of a GameObject.</summary>
        public sealed class Finding
        {
            public string AssetPath;
            public List<MissingScriptLocator.MissingDocument> Documents = new List<MissingScriptLocator.MissingDocument>();

            /// <summary>The asset itself is the broken object (a ScriptableObject whose class is gone).</summary>
            public bool MainObjectBroken;
            public bool InResources;
            public bool Preloaded;

            /// <summary>Only a ScriptableObject asset whose own class is gone is removed automatically.</summary>
            public bool CanAutoFix => MainObjectBroken && AssetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase);
        }

        public sealed class ScanResult
        {
            public readonly List<Finding> Findings = new List<Finding>();

            /// <summary>Null or broken entries in Player Settings &gt; Preloaded Assets.</summary>
            public int NullPreloadedEntries;

            public int MissingCount => Findings.Sum(f => f.Documents.Count) + NullPreloadedEntries;
        }

        public struct CleanResult
        {
            public int AssetsTrashed;
            public int PreloadedEntriesRemoved;
            public List<CleanupModificationRecord> Modifications;
        }

        #region Scan

        /// <summary>Time-sliced scan of every text-serialized asset under Assets/ and of the Preloaded Assets list.</summary>
        public static IEnumerator ScanRoutine(CleanupProgress progress, Action<ScanResult> done)
        {
            var result = new ScanResult();
            var files = CandidateFiles();
            var preloadedGuids = PreloadedGuids();

            progress.NextStage("Scanning assets for missing scripts", files.Count);
            for (int i = 0; i < files.Count; i++)
            {
                if (progress.CancelRequested) yield break;

                var finding = Inspect(files[i], preloadedGuids);
                if (finding != null) result.Findings.Add(finding);

                if ((i + 1) % FilesPerFrame == 0 || i == files.Count - 1)
                {
                    progress.AdvanceBy(i % FilesPerFrame + 1, files[i]);
                    yield return null;
                }
            }

            result.NullPreloadedEntries = PlayerSettings.GetPreloadedAssets().Count(o => o == null);
            done(result);
        }

        private static List<string> CandidateFiles()
        {
            var includeSamples = CleanupAssetUtility.IncludeSamples;
            return Directory.EnumerateFiles("Assets", "*", SearchOption.AllDirectories)
                .Where(path => Extensions.Contains(Path.GetExtension(path)))
                .Select(path => path.Replace('\\', '/'))
                // Samples are skipped like elsewhere, unless Resources makes them load at runtime anyway.
                .Where(path => includeSamples || !CleanupAssetUtility.IsSampleOrDemoPath(path) || IsInResources(path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static Finding Inspect(string path, HashSet<string> preloadedGuids)
        {
            // Components on GameObjects are found (and fixed) by the scene/prefab sweep.
            var orphans = MissingScriptLocator.ParseMissingDocuments(path).Where(d => d.GameObjectId == 0).ToList();
            if (orphans.Count == 0) return null;

            return new Finding
            {
                AssetPath = path,
                Documents = orphans,
                MainObjectBroken = IsMainObjectBroken(path, orphans),
                InResources = IsInResources(path),
                Preloaded = preloadedGuids.Contains(AssetDatabase.AssetPathToGUID(path))
            };
        }

        /// <summary>
        /// True when the asset's main object is one of the broken documents. Asks the AssetDatabase which object is
        /// the main one; only when it cannot load it does the first document of the file stand in for it.
        /// </summary>
        private static bool IsMainObjectBroken(string path, List<MissingScriptLocator.MissingDocument> orphans)
        {
            var main = AssetDatabase.LoadMainAssetAtPath(path);
            if (main != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(main, out string _, out long mainId))
                return orphans.Any(d => d.LocalId == mainId);
            return orphans.Any(d => d.IsFirstDocument);
        }

        private static bool IsInResources(string path) =>
            path.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>GUIDs listed under preloadedAssets in ProjectSettings.asset (also the broken ones Unity shows as null).</summary>
        private static HashSet<string> PreloadedGuids()
        {
            var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(ProjectSettingsPath)) return guids;
                bool inList = false;
                foreach (var line in File.ReadLines(ProjectSettingsPath))
                {
                    if (line.TrimStart().StartsWith("preloadedAssets:", StringComparison.Ordinal)) { inList = true; continue; }
                    if (!inList) continue;
                    var trimmed = line.TrimStart();
                    if (!trimmed.StartsWith("-", StringComparison.Ordinal)) break;
                    int at = trimmed.IndexOf("guid: ", StringComparison.Ordinal);
                    if (at >= 0 && trimmed.Length >= at + 6 + 32) guids.Add(trimmed.Substring(at + 6, 32));
                }
            }
            catch (Exception)
            {
                // Binary or unreadable ProjectSettings: the null-entry count still covers the list.
            }

            return guids;
        }

        #endregion

        #region Report

        /// <summary>Issue rows for the cleanup UI.</summary>
        public static IEnumerable<CleanupIssueItem> ToItems(ScanResult scan)
        {
            foreach (var finding in scan.Findings)
            {
                var names = finding.Documents.Select(d => MissingScriptLocator.Name(d.Component)).Distinct();
                string what = finding.MainObjectBroken
                    ? (finding.CanAutoFix ? "ScriptableObject asset whose class is gone" : "the asset's main object has no script")
                    : $"{finding.Documents.Count} sub-object(s) without script (e.g. StateMachineBehaviour, Timeline clip)";

                yield return new CleanupIssueItem
                {
                    AssetPath = finding.AssetPath,
                    TargetName = Path.GetFileName(finding.AssetPath),
                    Description = $"{what}: {string.Join("; ", names)} — {LoadedBy(finding)}" +
                                  (finding.CanAutoFix ? " Fix moves it to the trash." : " Not fixed automatically: open it and remove the entry by hand."),
                    Category = "MissingScript",
                    Count = finding.Documents.Count,
                    NeedsReview = !finding.CanAutoFix
                };
            }

            if (scan.NullPreloadedEntries > 0)
            {
                yield return new CleanupIssueItem
                {
                    AssetPath = ProjectSettingsPath,
                    TargetName = PreloadedAssetsLabel,
                    Description = $"{PreloadedAssetsLabel}: {scan.NullPreloadedEntries} empty or broken entr(y/ies), loaded at every startup. Fix removes them.",
                    Category = "MissingScript",
                    Count = scan.NullPreloadedEntries
                };
            }
        }

        private static string LoadedBy(Finding finding)
        {
            if (finding.Preloaded) return "loaded at every startup (Preloaded Assets).";
            if (finding.InResources) return "in a Resources folder: in every build, loaded by Resources.Load.";
            return "loaded whenever something that references it loads.";
        }

        public static string Describe(Finding finding)
        {
            return $"{finding.AssetPath}: {string.Join("; ", finding.Documents.Select(d => MissingScriptLocator.Name(d.Component)).Distinct())}";
        }

        #endregion

        #region Fix

        /// <summary>
        /// Moves every ScriptableObject asset whose class is gone to the OS trash (recoverable) and drops empty or
        /// trashed entries from Preloaded Assets. Sub-objects inside other assets are only reported.
        /// </summary>
        public static IEnumerator CleanRoutine(CleanupProgress progress, Action<CleanResult> done)
        {
            var result = new CleanResult { Modifications = new List<CleanupModificationRecord>() };
            var scan = default(ScanResult);
            yield return ScanRoutine(progress, r => scan = r);
            if (progress.CancelRequested || scan == null) { done(result); yield break; }

            var toTrash = scan.Findings.Where(f => f.CanAutoFix).ToList();

            // Nobody can confirm: trashing assets is left to a person (they stay listed in the report).
            if (!CleanupRunner.Interactive && toTrash.Count > 0)
            {
                Debug.LogWarning($"[UnityUtils] {toTrash.Count} ScriptableObject(s) without script were left in place: moving assets to the trash needs a person (run the fix from the Cleanup tab).");
                toTrash.Clear();
            }

            if (toTrash.Count == 0 && scan.NullPreloadedEntries == 0) { done(result); yield break; }

            if (CleanupRunner.Interactive && toTrash.Count > 0 && !EditorUtility.DisplayDialog(
                    "Remove ScriptableObjects without script",
                    "These assets point to a class that no longer exists. They will be moved to the trash (you can restore them from there or from git):\n\n" +
                    string.Join("\n", toTrash.Take(15).Select(Describe)) +
                    (toTrash.Count > 15 ? $"\n... and {toTrash.Count - 15} more" : string.Empty) +
                    "\n\nIf a script was only renamed or moved, cancel and restore the class instead: the data is kept.",
                    "Move to Trash", "Cancel"))
            {
                done(result);
                yield break;
            }

            var trashed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            progress.NextStage("Removing ScriptableObjects without script", toTrash.Count + 1);
            foreach (var finding in toTrash)
            {
                if (progress.CancelRequested) break;
                progress.Advance(finding.AssetPath);

                if (AssetDatabase.MoveAssetToTrash(finding.AssetPath))
                {
                    trashed.Add(finding.AssetPath);
                    result.AssetsTrashed++;
                    result.Modifications.Add(new CleanupModificationRecord
                    {
                        AssetPath = finding.AssetPath,
                        ActionTaken = "Moved to trash: ScriptableObject without script",
                        ItemsFixed = finding.Documents.Count
                    });
                    Debug.Log($"[MissingScripts] Moved to trash: {Describe(finding)}");
                }
                else
                {
                    Debug.LogWarning($"[MissingScripts] Could not move {finding.AssetPath} to the trash.");
                }

                yield return null;
            }

            progress.Advance(PreloadedAssetsLabel);
            result.PreloadedEntriesRemoved = CleanPreloadedAssets();
            if (result.PreloadedEntriesRemoved > 0)
            {
                result.Modifications.Add(new CleanupModificationRecord
                {
                    AssetPath = ProjectSettingsPath,
                    ActionTaken = $"Removed {result.PreloadedEntriesRemoved} empty or broken Preloaded Assets entr(y/ies)",
                    ItemsFixed = result.PreloadedEntriesRemoved
                });
            }

            AssetDatabase.SaveAssets();
            done(result);
        }

        /// <summary>Drops null entries (deleted or broken assets) from Preloaded Assets; returns how many.</summary>
        private static int CleanPreloadedAssets()
        {
            var current = PlayerSettings.GetPreloadedAssets();
            var kept = current.Where(o => o != null).ToArray();
            int removed = current.Length - kept.Length;
            if (removed > 0) PlayerSettings.SetPreloadedAssets(kept);
            return removed;
        }

        #endregion

        [MenuItem("Tools/Wagenheimer/Unity Utils/Cleanup/Missing Scripts/Remove ScriptableObjects Without Script (and Preloaded Assets)", priority = 55)]
        private static void RunFromMenu()
        {
            var result = default(CleanResult);
            CleanupRunner.RunBlocking("Missing scripts in assets", p => CleanRoutine(p, r => result = r));
            var msg = $"Moved {result.AssetsTrashed} asset(s) to the trash and removed {result.PreloadedEntriesRemoved} Preloaded Assets entr(y/ies).";
            Debug.Log($"[MissingScripts] {msg}");
            EditorUtility.DisplayDialog("Missing Scripts in Assets", msg, "OK");
        }
    }
}
