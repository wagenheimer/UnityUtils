using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Handles the upgrade warnings Unity prints when a project opens: ProjectSettings files saved in an old format,
    /// deprecated packages and the deprecated Input Manager. Those messages come before any tool runs, so they are
    /// read back from the Editor log. Each finding says whether it can be fixed automatically and, when it cannot,
    /// what is in the way (for example another package that still depends on a deprecated one).
    /// </summary>
    public static class ProjectUpgradeAudit
    {
        public enum Kind { OutdatedSettings, ReplacePackage, RemovePackage, DeprecatedPackage, LegacyInput, StaleAssetsCopy, ContentProblem }

        public sealed class Finding
        {
            public Kind Kind;
            public string Target;       // settings path, package id or folder
            public string Description;
            public string Replacement;  // package id@version for ReplacePackage
            public bool Fixable;
            public bool KeepTarget;     // ReplacePackage: add the replacement but leave the old entry (still required)
        }

        public sealed class Result
        {
            public readonly List<Finding> Findings = new List<Finding>();
            public readonly List<CleanupIssueItem> Items = new List<CleanupIssueItem>();
            public string Note;

            public int Count => Findings.Count;
            public int FixableCount => Findings.Count(f => f.Fixable);
        }

        private const string ManifestPath = "Packages/manifest.json";
        private const string LockPath = "Packages/packages-lock.json";

        private static readonly Regex OutdatedRegex = new Regex(
            "Serialized file \"(?<path>ProjectSettings/[^\"]+)\" contains an? (?<type>\\w+) object at version (?<v>\\d+), below the supported minimum \\((?<min>\\d+)\\)",
            RegexOptions.Compiled);

        private static readonly Regex DeprecatedRegex = new Regex(
            "\\[Package Manager\\] (?<id>[a-z0-9][a-z0-9._-]*)(?:@\\S+)? is deprecated",
            RegexOptions.Compiled);

        private static readonly Regex SerializedVersionRegex = new Regex("serializedVersion: (\\d+)", RegexOptions.Compiled);

        /// <summary>What to do with a deprecated package: replace it, or remove it once no code uses it.</summary>
        private sealed class PackageRule
        {
            public string ReplaceWith;     // "id@version", or null to remove
            public string CodePattern;     // usage that blocks removal, or null
            public string[] AssetFolders;  // old .unitypackage copies under Assets that must go too
        }

        private static readonly Dictionary<string, PackageRule> Rules = new Dictionary<string, PackageRule>
        {
            ["com.google.external-dependency-manager"] = new PackageRule
            {
                ReplaceWith = "com.unity.external-dependency-manager@2.2.0",
                AssetFolders = new[] { "Assets/ExternalDependencyManager", "Assets/PlayServicesResolver" }
            },
            ["com.unity.analytics"] = new PackageRule
            {
                CodePattern = @"UnityEngine\.Analytics|\bAnalyticsEvent\.|\bAnalytics\.(CustomEvent|Transaction|FlushEvents|SetUserId)"
            },
            ["com.unity.services.cloud-diagnostics"] = new PackageRule
            {
                CodePattern = @"Unity\.Services\.CloudDiagnostics|\bCloudDiagnostics\b"
            }
        };

        public static Result Scan()
        {
            var result = new Result();
            var log = ReadEditorLog(out var logNote);
            var manifest = File.Exists(ManifestPath) ? File.ReadAllText(ManifestPath) : string.Empty;
            var lockText = File.Exists(LockPath) ? File.ReadAllText(LockPath) : string.Empty;

            ScanSettings(log, result);
            ScanPackages(log, manifest, lockText, result);
            var edm = FindGoogleEdmMigration(manifest, lockText);
            if (edm != null) result.Findings.Add(edm);
            ScanStaleEdmCopy(manifest, result);
            ScanInput(result);
            ScanContentProblems(log, result);

            foreach (var f in result.Findings)
            {
                result.Items.Add(new CleanupIssueItem
                {
                    AssetPath = f.Target,
                    TargetName = f.Target,
                    Description = (f.Fixable ? "[auto] " : "[manual] ") + f.Description,
                    Category = f.Kind.ToString(),
                    Count = 1
                });
            }

            result.Note = logNote ?? DescribeNoise(log);
            return result;
        }

        private static readonly Regex LegacyClipRegex = new Regex(
            "The legacy Animation Clip \"(?<clip>[^\"]+)\" cannot be used in the State \"(?<state>[^\"]+)\"",
            RegexOptions.Compiled);

        private static readonly Regex MissingTreeRegex = new Regex("Tree prefab at index (?<i>\\d+) is missing",
            RegexOptions.Compiled);

        // Warnings about the project's own content that no automatic fix can decide: listed for manual work.
        private static void ScanContentProblems(string log, Result result)
        {
            var seen = new HashSet<string>();
            foreach (Match m in LegacyClipRegex.Matches(log))
            {
                var clip = m.Groups["clip"].Value;
                if (!seen.Add("clip " + clip)) continue;
                result.Findings.Add(new Finding
                {
                    Kind = Kind.ContentProblem, Target = clip,
                    Description = $"Legacy animation clip used by the Animator state '{m.Groups["state"].Value}': reimport its model as Generic or Humanoid."
                });
            }

            foreach (Match m in MissingTreeRegex.Matches(log))
            {
                var index = m.Groups["i"].Value;
                if (!seen.Add("tree " + index)) continue;
                result.Findings.Add(new Finding
                {
                    Kind = Kind.ContentProblem, Target = "Terrain tree " + index,
                    Description = "A terrain tree prototype has no prefab: assign or remove it in the Terrain's Paint Trees tool."
                });
            }
        }

        // Leak messages from import workers are not caused by project code: say so instead of listing them.
        private static string DescribeNoise(string log)
        {
            var leaks = Regex.Matches(log, "remaining Allocations on the JobTempAlloc").Count;
            return leaks == 0 ? null
                : $"{leaks} JobTempAlloc leak message(s) in the log: not project code. If they come from the asset import after the upgrade, they stop once it is done.";
        }

        private static void ScanSettings(string log, Result result)
        {
            var seen = new HashSet<string>();
            foreach (Match m in OutdatedRegex.Matches(log))
            {
                var path = m.Groups["path"].Value;
                if (!seen.Add(path) || !File.Exists(path)) continue;

                // The log may predate a re-save: only report files that are still below the minimum.
                var min = int.Parse(m.Groups["min"].Value);
                var current = SerializedVersionRegex.Match(File.ReadAllText(path));
                if (current.Success && int.Parse(current.Groups[1].Value) >= min) continue;

                result.Findings.Add(new Finding
                {
                    Kind = Kind.OutdatedSettings,
                    Target = path,
                    Fixable = true,
                    Description = $"{m.Groups["type"].Value} saved at version {m.Groups["v"].Value} (minimum {min}). Re-saving upgrades it."
                });
            }
        }

        private static void ScanPackages(string log, string manifest, string lockText, Result result)
        {
            var seen = new HashSet<string>();
            foreach (Match m in DeprecatedRegex.Matches(log))
            {
                var id = m.Groups["id"].Value;
                if (!seen.Add(id) || !IsInManifest(manifest, id)) continue;
                if (id == GoogleEdmId) continue; // read from the manifest by FindGoogleEdmMigration, not from the log

                var dependents = DependentsOf(lockText, id);
                Rules.TryGetValue(id, out var rule);

                if (rule == null)
                {
                    result.Findings.Add(new Finding
                    {
                        Kind = Kind.DeprecatedPackage, Target = id,
                        Description = "Deprecated, with no known automatic replacement. Check the Package Manager message for the successor."
                    });
                    continue;
                }

                var users = rule.CodePattern != null ? FindCodeUsage(rule.CodePattern) : new List<string>();
                var blockers = new List<string>();
                if (dependents.Count > 0) blockers.Add("required by " + string.Join(", ", dependents));
                if (users.Count > 0) blockers.Add("used by " + string.Join(", ", users.Take(5)) + (users.Count > 5 ? "…" : string.Empty));

                var replacing = rule.ReplaceWith != null;
                result.Findings.Add(new Finding
                {
                    Kind = replacing ? Kind.ReplacePackage : Kind.RemovePackage,
                    Target = id,
                    Replacement = rule.ReplaceWith,
                    Fixable = blockers.Count == 0,
                    Description = (replacing ? $"Deprecated: replace with {rule.ReplaceWith}." : "Deprecated: remove it.") +
                                  (blockers.Count == 0 ? string.Empty : " Blocked: " + string.Join("; ", blockers) + ".")
                });
            }
        }

        public const string GoogleEdmId = "com.google.external-dependency-manager";
        public const string UnityEdmId = "com.unity.external-dependency-manager";

        /// <summary>
        /// Google's External Dependency Manager (EDM4U, deprecated by Google on 2026-10-26) listed in the manifest
        /// without Unity's own package next to it. Read from the manifest, not the Editor log: Unity prints no
        /// deprecation message for a git or OpenUPM install, so the log never mentions it.
        /// Other packages that still depend on EDM4U (com.google.play.core and similar) do not block the switch:
        /// they keep pulling it in, and Unity's package coexists with it and asks which one resolves.
        /// </summary>
        public static Finding FindGoogleEdmMigration()
        {
            var manifest = File.Exists(ManifestPath) ? File.ReadAllText(ManifestPath) : string.Empty;
            var lockText = File.Exists(LockPath) ? File.ReadAllText(LockPath) : string.Empty;
            return FindGoogleEdmMigration(manifest, lockText);
        }

        private static Finding FindGoogleEdmMigration(string manifest, string lockText)
        {
            if (!IsInManifest(manifest, GoogleEdmId) || IsInManifest(manifest, UnityEdmId)) return null;

            var dependents = DependentsOf(lockText, GoogleEdmId);
            return new Finding
            {
                Kind = Kind.ReplacePackage,
                Target = GoogleEdmId,
                Replacement = Rules[GoogleEdmId].ReplaceWith,
                Fixable = true,
                // A dependent asks for EDM4U by version (e.g. 1.2.185), which no registry serves: the manifest entry
                // (git URL) is what satisfies it, so it must stay until those packages drop the dependency.
                KeepTarget = dependents.Count > 0,
                Description = dependents.Count == 0
                    ? $"Google's External Dependency Manager is deprecated: replace it with Unity's {Rules[GoogleEdmId].ReplaceWith}."
                    : $"Google's External Dependency Manager is deprecated: add Unity's {Rules[GoogleEdmId].ReplaceWith} and enable it. " +
                      $"EDM4U stays in the manifest because {string.Join(", ", dependents)} still require it; Unity asks which one to use (Assets > External Dependency Manager)."
            };
        }

        // An EDM copy imported from a .unitypackage, next to (or instead of) the UPM package, conflicts with it.
        private static void ScanStaleEdmCopy(string manifest, Result result)
        {
            var hasUpm = IsInManifest(manifest, "com.google.external-dependency-manager") ||
                         IsInManifest(manifest, "com.unity.external-dependency-manager");
            if (!hasUpm) return;

            foreach (var folder in Rules["com.google.external-dependency-manager"].AssetFolders.Where(AssetDatabase.IsValidFolder))
            {
                result.Findings.Add(new Finding
                {
                    Kind = Kind.StaleAssetsCopy, Target = folder, Fixable = true,
                    Description = "Old External Dependency Manager copy under Assets, duplicated by the package. Deleting it removes the conflict."
                });
            }
        }

        private static void ScanInput(Result result)
        {
            var handler = ReadActiveInputHandler();
            if (handler != 0) return; // 1 = Input System only, 2 = both

            result.Findings.Add(new Finding
            {
                Kind = Kind.LegacyInput, Target = "ProjectSettings/ProjectSettings.asset",
                Description = "Active Input Handling is the deprecated Input Manager. Move input to Rewired or the Input System " +
                              "(the RewiredHelper audit lists the legacy Input calls), then switch Player Settings → Active Input Handling."
            });
        }

        /// <summary>Applies every fixable finding. Returns a one-line summary.</summary>
        public static string Fix(Result scan)
        {
            var fixable = scan.Findings.Where(f => f.Fixable).ToList();
            var done = new List<string>();

            var settings = fixable.Where(f => f.Kind == Kind.OutdatedSettings).Select(f => f.Target).ToList();
            if (settings.Count > 0)
            {
                foreach (var path in settings)
                    foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o != null))
                        EditorUtility.SetDirty(obj);
                AssetDatabase.SaveAssets();
                done.Add($"{settings.Count} settings file(s) re-saved");
            }

            var folders = fixable.Where(f => f.Kind == Kind.StaleAssetsCopy).Select(f => f.Target).ToList();
            foreach (var folder in folders)
                if (AssetDatabase.DeleteAsset(folder)) done.Add("deleted " + folder);

            var packages = fixable.Where(f => f.Kind == Kind.ReplacePackage || f.Kind == Kind.RemovePackage).ToList();
            if (packages.Count > 0 && File.Exists(ManifestPath))
            {
                var manifest = File.ReadAllText(ManifestPath);
                var lockText = File.Exists(LockPath) ? File.ReadAllText(LockPath) : string.Empty;
                foreach (var f in packages)
                {
                    if (f.KeepTarget)
                    {
                        var keepParts = f.Replacement.Split('@');
                        if (!IsInManifest(manifest, keepParts[0]))
                            manifest = AddDependency(manifest, keepParts[0], keepParts[1]);
                        done.Add($"added {f.Replacement} (kept {f.Target}, still required)");
                        continue;
                    }

                    manifest = RemoveDependency(manifest, f.Target);

                    // What the removed package pulled in (for example com.unity.analytics brings
                    // com.unity.services.analytics) may be used by code or by other packages' version defines:
                    // keep it, at the version that was resolved, so only the deprecated wrapper goes away.
                    foreach (var dep in ResolvedDependenciesOf(lockText, f.Target))
                    {
                        if (dep.Key.StartsWith("com.unity.modules.", StringComparison.Ordinal) || IsInManifest(manifest, dep.Key))
                            continue;
                        manifest = AddDependency(manifest, dep.Key, dep.Value);
                        done.Add($"kept {dep.Key}@{dep.Value}");
                    }

                    if (f.Replacement != null)
                    {
                        var parts = f.Replacement.Split('@');
                        if (!IsInManifest(manifest, parts[0]))
                            manifest = AddDependency(manifest, parts[0], parts[1]);
                    }
                    done.Add((f.Replacement != null ? "replaced " : "removed ") + f.Target);
                }

                File.WriteAllText(ManifestPath, manifest);
                UnityEditor.PackageManager.Client.Resolve();
            }

            return done.Count == 0 ? "Nothing fixable." : string.Join(", ", done) + ".";
        }

        #region Helpers

        internal static string ReadEditorLog(out string note)
        {
            note = null;
            var path = Application.consoleLogPath;
            try
            {
                // The Editor keeps the log open for writing: share the handle.
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                note = $"Could not read the Editor log ({path}): {ex.Message}. Only the Input setting was checked.";
                return string.Empty;
            }
        }

        private static bool IsInManifest(string manifest, string id) =>
            Regex.IsMatch(manifest, "\"" + Regex.Escape(id) + "\"\\s*:");

        // Packages whose own dependency list names the id (lock entries "id": "version", not "id": { ... }).
        private static List<string> DependentsOf(string lockText, string id)
        {
            var dependents = new List<string>();
            var owner = new Regex("^    \"(?<owner>[^\"]+)\": \\{", RegexOptions.Multiline);
            foreach (Match dep in Regex.Matches(lockText, "\"" + Regex.Escape(id) + "\"\\s*:\\s*\""))
            {
                var before = owner.Matches(lockText.Substring(0, dep.Index)).Cast<Match>().LastOrDefault();
                if (before != null && before.Groups["owner"].Value != id) dependents.Add(before.Groups["owner"].Value);
            }

            return dependents.Distinct().ToList();
        }

        /// <summary>Direct dependencies of a package in the lock file, each with the version the lock resolved for it.</summary>
        internal static Dictionary<string, string> ResolvedDependenciesOf(string lockText, string id)
        {
            var result = new Dictionary<string, string>();
            var entry = EntryOf(lockText, id);
            if (entry == null) return result;

            var deps = Regex.Match(entry, "\"dependencies\"\\s*:\\s*\\{(?<body>[^}]*)\\}");
            if (!deps.Success) return result;

            foreach (Match dep in Regex.Matches(deps.Groups["body"].Value, "\"(?<id>[^\"]+)\"\\s*:\\s*\"(?<v>[^\"]+)\""))
            {
                var depId = dep.Groups["id"].Value;
                var resolved = EntryOf(lockText, depId);
                var version = resolved != null ? Regex.Match(resolved, "\"version\"\\s*:\\s*\"(?<v>[^\"]+)\"") : Match.Empty;
                result[depId] = version.Success ? version.Groups["v"].Value : dep.Groups["v"].Value;
            }

            return result;
        }

        // The text of one top-level lock entry: from `    "id": {` to the next top-level key.
        private static string EntryOf(string lockText, string id)
        {
            var start = Regex.Match(lockText, "^    \"" + Regex.Escape(id) + "\": \\{", RegexOptions.Multiline);
            if (!start.Success) return null;

            var next = Regex.Match(lockText.Substring(start.Index + start.Length), "^    \"", RegexOptions.Multiline);
            return next.Success
                ? lockText.Substring(start.Index, start.Length + next.Index)
                : lockText.Substring(start.Index);
        }

        private static List<string> FindCodeUsage(string pattern)
        {
            var regex = new Regex(pattern);
            return Directory.EnumerateFiles("Assets", "*.cs", SearchOption.AllDirectories)
                .Where(file => regex.IsMatch(File.ReadAllText(file)))
                .Select(file => file.Replace('\\', '/'))
                .ToList();
        }

        private static int ReadActiveInputHandler()
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (assets == null || assets.Length == 0) return -1;
            var prop = new SerializedObject(assets[0]).FindProperty("activeInputHandler");
            return prop != null ? prop.intValue : -1;
        }

        internal static string RemoveDependency(string manifest, string id)
        {
            var line = new Regex("^[ \\t]*\"" + Regex.Escape(id) + "\"\\s*:\\s*\"[^\"]*\"\\s*,?[ \\t]*\\r?\\n", RegexOptions.Multiline);
            var result = line.Replace(manifest, string.Empty, 1);
            // Removing the last entry leaves a trailing comma before the closing brace.
            return Regex.Replace(result, ",(\\s*\\})", "$1");
        }

        internal static string AddDependency(string manifest, string id, string version)
        {
            var open = new Regex("(\"dependencies\"\\s*:\\s*\\{[ \\t]*\\r?\\n)");
            return open.Replace(manifest, "$1    \"" + id + "\": \"" + version + "\",\n", 1);
        }

        #endregion
    }
}
