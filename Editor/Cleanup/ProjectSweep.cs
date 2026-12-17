using System;
using System.Collections;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>Totals collected by <see cref="ProjectSweep.Scan"/>.</summary>
    internal sealed class SweepScan
    {
        public int Total;
        public int Scenes;
        public int Prefabs;
        public readonly List<string> Details = new List<string>();
        public readonly List<CleanupIssueItem> Items = new List<CleanupIssueItem>();
    }

    /// <summary>Totals collected by <see cref="ProjectSweep.Fix"/>.</summary>
    internal sealed class SweepFix
    {
        public int Fixed;
        public int Scenes;
        public int Prefabs;
        public readonly List<CleanupModificationRecord> Modifications = new List<CleanupModificationRecord>();
    }

    /// <summary>What one cleaner wants done to each scene and prefab of a sweep.</summary>
    internal sealed class SweepVisit
    {
        public readonly Func<string, Scene, bool> OnScene;
        public readonly Action<string> OnPrefab;
        public readonly bool SaveScenes;
        public readonly Func<string, bool> SkipScene;

        public SweepVisit(Func<string, Scene, bool> onScene, Action<string> onPrefab, bool saveScenes,
            Func<string, bool> skipScene)
        {
            OnScene = onScene;
            OnPrefab = onPrefab;
            SaveScenes = saveScenes;
            SkipScene = skipScene;
        }
    }

    /// <summary>The visits recorded by <see cref="ProjectSweep.RunGrouped"/>, swept together in one pass.</summary>
    internal sealed class SweepGroup
    {
        /// <summary>The group being recorded: sweeps started while it is set join it instead of running.</summary>
        public static SweepGroup Recording;

        private readonly List<SweepVisit> _visits = new List<SweepVisit>();

        public int Count => _visits.Count;
        public bool Done;

        /// <summary>Records a visit and returns an iterator that waits until the shared pass has run.</summary>
        public IEnumerator Register(CleanupProgress progress, SweepVisit visit)
        {
            _visits.Add(visit);
            return WaitUntilDone(progress);
        }

        private IEnumerator WaitUntilDone(CleanupProgress progress)
        {
            while (!Done && !progress.CancelRequested)
                yield return null;
        }

        public IEnumerator Sweep(CleanupProgress progress, string label)
        {
            var anyScene = _visits.Exists(v => v.OnScene != null);
            var anyPrefab = _visits.Exists(v => v.OnPrefab != null);
            var scenePaths = anyScene ? CleanupAssetUtility.GetProjectScenePaths() : Array.Empty<string>();
            var prefabPaths = anyPrefab ? CleanupAssetUtility.GetProjectPrefabPaths() : Array.Empty<string>();

            if (scenePaths.Length > 0 && !CleanupAssetUtility.SaveCurrentScenesIfNeeded())
            {
                progress.RequestCancel(); // The user declined to save: nothing was touched.
                yield break;
            }

            progress.NextStage(label, scenePaths.Length + prefabPaths.Length);

            if (scenePaths.Length > 0)
            {
                var originalSetup = EditorSceneManager.GetSceneManagerSetup();
                try
                {
                    foreach (var path in scenePaths)
                    {
                        if (progress.CancelRequested) yield break;

                        progress.Advance(path);
                        VisitScene(path);
                        yield return null;
                    }
                }
                finally
                {
                    if (originalSetup != null && originalSetup.Length > 0)
                        EditorSceneManager.RestoreSceneManagerSetup(originalSetup);
                }
            }

            foreach (var path in prefabPaths)
            {
                if (progress.CancelRequested) yield break;

                progress.Advance(path);
                foreach (var visit in _visits)
                {
                    if (visit.OnPrefab == null) continue;
                    try
                    {
                        visit.OnPrefab(path);
                    }
                    catch (Exception ex)
                    {
                        _errors.Add($"prefab '{path}': {ex.Message}");
                        UnityEngine.Debug.LogException(ex);
                    }
                }

                yield return null;
            }

            // The other checks finished their work, but the task must not look like a clean run.
            if (_errors.Count > 0)
            {
                progress.Failed = true;
                UnityEngine.Debug.LogError($"[Cleanup] {_errors.Count} check(s) failed during the shared pass:\n" + string.Join("\n", _errors));
            }
        }

        private readonly List<string> _errors = new List<string>();

        private void VisitScene(string path)
        {
            var wanted = _visits.FindAll(v => v.OnScene != null && (v.SkipScene == null || !v.SkipScene(path)));
            if (wanted.Count == 0 || !CleanupAssetUtility.TryOpenScene(path, out var scene)) return;

            var save = false;
            var failed = false;
            foreach (var visit in wanted)
            {
                try
                {
                    if (visit.OnScene(path, scene) && visit.SaveScenes) save = true;
                }
                catch (Exception ex)
                {
                    failed = true;
                    _errors.Add($"scene '{path}': {ex.Message}");
                    UnityEngine.Debug.LogException(ex);
                }
            }

            // A check that threw may have left a half-made edit: never save it (the scene is reloaded from disk).
            if (failed && save)
                _errors.Add($"scene '{path}': not saved because a check failed on it; its other fixes were not applied.");
            if (!save || failed) return;

            try
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"[Cleanup] Could not save scene '{path}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// The scenes-then-prefabs loop shared by the cleaners, written as an iterator that yields after every
    /// asset so <see cref="CleanupRunner"/> can keep the editor responsive. It owns the boring parts that
    /// each cleaner used to repeat: asking to save open scenes, restoring the scene setup afterwards (even
    /// when cancelled), saving modified scenes, progress reporting and cancellation.
    /// </summary>
    internal static class ProjectSweep
    {
        /// <summary>
        /// Visits every project scene (when <paramref name="onScene"/> is set) and prefab (when
        /// <paramref name="onPrefab"/> is set). <paramref name="onScene"/> returns true when it modified the
        /// scene and, with <paramref name="saveScenes"/>, the scene is saved.
        /// </summary>
        public static IEnumerator Run(CleanupProgress progress, string label,
            Func<string, Scene, bool> onScene, Action<string> onPrefab, bool saveScenes,
            Func<string, bool> skipScene = null)
        {
            // Inside RunGrouped the visit is only recorded here: one shared pass opens each scene once for everyone.
            var group = SweepGroup.Recording;
            return group != null
                ? group.Register(progress, new SweepVisit(onScene, onPrefab, saveScenes, skipScene))
                : RunAlone(progress, label, onScene, onPrefab, saveScenes, skipScene);
        }

        /// <summary>
        /// Runs several cleaner routines that each sweep the project (scans or fixes) with ONE pass over the scenes
        /// and prefabs: every scene is opened once and handed to all of them, instead of once per cleaner. Each
        /// routine still gets its own results, exactly as when it runs alone. A second sweep a routine starts after
        /// its first one (for example prefabs after scenes) runs on its own.
        /// </summary>
        public static IEnumerator RunGrouped(CleanupProgress progress, string label,
            IList<Func<CleanupProgress, IEnumerator>> routines)
        {
            // Inside another RunGrouped (for example the TMP scan, two sweeps, inside the full scan): join its pass.
            var outer = SweepGroup.Recording;
            var group = outer ?? new SweepGroup();
            var runners = new List<CleanupRunner.NestedRoutine>();
            var running = new List<bool>();

            try
            {
                // 1. Advance every routine up to its first sweep, which registers its visit and waits. Only routines
                // that start sweeping right away belong here: anything that waits first would be stepped forever.
                SweepGroup.Recording = group;
                try
                {
                    foreach (var factory in routines)
                    {
                        var runner = new CleanupRunner.NestedRoutine(factory(progress));
                        runners.Add(runner);
                        var before = group.Count;
                        var alive = true;
                        while (group.Count == before && alive)
                            alive = runner.MoveNext();
                        running.Add(alive);
                    }
                }
                finally
                {
                    SweepGroup.Recording = outer;
                }

                // 2. One shared pass (the outer group runs it when nested).
                if (outer != null)
                {
                    while (!group.Done && !progress.CancelRequested)
                        yield return null;
                }
                else
                {
                    if (group.Count > 0)
                        yield return group.Sweep(progress, label);
                    group.Done = true;
                }

                // 3. Let every routine read its results and finish (later sweeps run on their own).
                for (var i = 0; i < runners.Count; i++)
                {
                    if (!running[i]) continue;
                    while (runners[i].MoveNext())
                        yield return null;
                }
            }
            finally
            {
                if (outer == null) group.Done = true;
                foreach (var runner in runners)
                    runner.Dispose();
            }
        }

        private static IEnumerator RunAlone(CleanupProgress progress, string label,
            Func<string, Scene, bool> onScene, Action<string> onPrefab, bool saveScenes,
            Func<string, bool> skipScene)
        {
            var scenePaths = onScene != null ? CleanupAssetUtility.GetProjectScenePaths() : Array.Empty<string>();
            var prefabPaths = onPrefab != null ? CleanupAssetUtility.GetProjectPrefabPaths() : Array.Empty<string>();

            if (scenePaths.Length > 0 && !CleanupAssetUtility.SaveCurrentScenesIfNeeded())
            {
                progress.RequestCancel(); // The user declined to save: nothing was touched.
                yield break;
            }

            progress.NextStage(label, scenePaths.Length + prefabPaths.Length);

            if (scenePaths.Length > 0)
            {
                var originalSetup = EditorSceneManager.GetSceneManagerSetup();
                try
                {
                    foreach (var path in scenePaths)
                    {
                        if (progress.CancelRequested) yield break;

                        progress.Advance(path);

                        if (skipScene != null && skipScene(path))
                        {
                            yield return null;
                            continue;
                        }

                        if (CleanupAssetUtility.TryOpenScene(path, out var scene))
                        {
                            var modified = onScene(path, scene);
                            if (modified && saveScenes)
                            {
                                try
                                {
                                    EditorSceneManager.MarkSceneDirty(scene);
                                    EditorSceneManager.SaveScene(scene);
                                }
                                catch (Exception ex)
                                {
                                    UnityEngine.Debug.LogWarning($"[Cleanup] Could not save scene '{path}': {ex.Message}");
                                }
                            }
                        }

                        yield return null;
                    }
                }
                finally
                {
                    if (originalSetup != null && originalSetup.Length > 0)
                        EditorSceneManager.RestoreSceneManagerSetup(originalSetup);
                }
            }

            foreach (var path in prefabPaths)
            {
                if (progress.CancelRequested) yield break;

                progress.Advance(path);
                onPrefab(path);
                yield return null;
            }
        }

        /// <summary>Counts issues per scene and prefab without changing anything.</summary>
        public static IEnumerator Scan(CleanupProgress progress, string label, SweepScan output,
            Func<int> countInScene, Func<string, int> countInPrefab,
            string category, string detailNoun, Func<int, string> describe)
        {
            return Run(progress, label,
                (path, scene) =>
                {
                    var count = countInScene();
                    if (count > 0)
                    {
                        output.Total += count;
                        output.Scenes++;
                        output.Details.Add($"[Scene] {path}: {count} {detailNoun}");
                        output.Items.Add(new CleanupIssueItem
                        {
                            AssetPath = path,
                            TargetName = scene.name,
                            Description = describe(count),
                            Category = category,
                            IsScene = true,
                            IsPrefab = false,
                            Count = count
                        });
                    }

                    return false;
                },
                path =>
                {
                    var count = countInPrefab(path);
                    if (count <= 0) return;

                    output.Total += count;
                    output.Prefabs++;
                    output.Details.Add($"[Prefab] {path}: {count} {detailNoun}");
                    output.Items.Add(new CleanupIssueItem
                    {
                        AssetPath = path,
                        TargetName = System.IO.Path.GetFileNameWithoutExtension(path),
                        Description = describe(count),
                        Category = category,
                        IsScene = false,
                        IsPrefab = true,
                        Count = count
                    });
                },
                saveScenes: false);
        }

        /// <summary>
        /// Fixes issues per scene and prefab. <paramref name="countInPrefab"/> (optional) lets the sweep skip
        /// prefabs that have nothing to fix, so their contents are never loaded for editing.
        /// </summary>
        public static IEnumerator Fix(CleanupProgress progress, string label, SweepFix output,
            Func<int> fixInScene, Func<string, int> countInPrefab, Func<string, int> fixInPrefab, string actionNoun)
        {
            return Run(progress, label,
                (path, scene) =>
                {
                    var fixedCount = fixInScene();
                    if (fixedCount <= 0) return false;

                    output.Fixed += fixedCount;
                    output.Scenes++;
                    output.Modifications.Add(new CleanupModificationRecord
                    {
                        AssetPath = path,
                        ActionTaken = $"Removed {fixedCount} {actionNoun}",
                        ItemsFixed = fixedCount,
                        IsScene = true,
                        IsPrefab = false
                    });
                    return true;
                },
                path =>
                {
                    if (countInPrefab != null && countInPrefab(path) == 0) return;

                    var fixedCount = fixInPrefab(path);
                    if (fixedCount <= 0) return;

                    output.Fixed += fixedCount;
                    output.Prefabs++;
                    output.Modifications.Add(new CleanupModificationRecord
                    {
                        AssetPath = path,
                        ActionTaken = $"Removed {fixedCount} {actionNoun}",
                        ItemsFixed = fixedCount,
                        IsScene = false,
                        IsPrefab = true
                    });
                },
                saveScenes: true);
        }
    }
}
