using System;
using System.Collections.Generic;
using System.Linq;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// The Cleanup checks, with the stable ids that AI agents and the CLI use (<c>--checks audio,scripts</c>),
    /// their group in the Cleanup tab, and whether their fix is safe to run unattended or needs an explicit opt-in.
    /// </summary>
    public static class CleanupChecks
    {
        public sealed class Info
        {
            public string Id;
            public string Title;
            public string Group;
            public string CleanText;

            /// <summary>False for informational checks (nothing to apply automatically).</summary>
            public bool Fixable = true;

            /// <summary>The fix deletes, moves or rewrites (packages, code, assets): agents must ask for it explicitly.</summary>
            public bool OptIn;
            public string OptInReason;

            /// <summary>Opens every scene and prefab: scanned together with the other sweeps in one pass.</summary>
            public bool SceneSweep;
        }

        public const string GroupReported = "Problems Unity Reported";
        public const string GroupScenes = "Scenes & Prefabs";
        public const string GroupUpgrade = "Unity Upgrade";
        public const string GroupWeight = "Project Weight";
        public const string GroupPacks = "Third-Party Packs";
        public const string GroupCode = "Source Code";

        public static readonly string[] Groups = { GroupReported, GroupScenes, GroupUpgrade, GroupWeight, GroupPacks, GroupCode };

        public static readonly IReadOnlyList<Info> All = new List<Info>
        {
            new Info { Id = "findings", Title = "Problems Unity Reported", Group = GroupReported, CleanText = "None captured" },

            new Info { Id = "audio", Title = "Audio Listeners", Group = GroupScenes, SceneSweep = true },
            new Info { Id = "scripts", Title = "Missing Scripts", Group = GroupScenes, SceneSweep = true },
            new Info { Id = "tmp", Title = "TextMesh Pro", Group = GroupScenes, SceneSweep = true },
            new Info { Id = "anim", Title = "Animator Transitions", Group = GroupScenes },
            new Info
            {
                Id = "safearea", Title = "Legacy Safe Area", Group = GroupScenes, CleanText = "Native or not used",
                OptIn = true, OptInReason = "replaces components in scenes and prefabs (backed up first); check the UI in the Device Simulator afterwards."
            },
            new Info { Id = "iap", Title = "Unused IAP Buttons", Group = GroupScenes, SceneSweep = true },

            new Info
            {
                Id = "upgrade", Title = "Unity Upgrade Warnings", Group = GroupUpgrade, CleanText = "Up to date",
                OptIn = true, OptInReason = "edits Packages/manifest.json and ProjectSettings (packages are replaced or removed)."
            },
            new Info { Id = "oldassets", Title = "Assets in an Old Format", Group = GroupUpgrade, CleanText = "All current" },
            new Info
            {
                Id = "materials", Title = "External Model Materials", Group = GroupUpgrade, CleanText = "None",
                OptIn = true, OptInReason = "changes the import settings of models (material location)."
            },
            new Info { Id = "legacy", Title = "Legacy Plugin Metadata", Group = GroupUpgrade },

            new Info
            {
                Id = "samples", Title = "Unused Sample/Demo Folders", Group = GroupWeight, CleanText = "None",
                OptIn = true, OptInReason = "moves folders out of Assets (to UnusedAssetsBackup, reversible)."
            },
            new Info
            {
                Id = "textures", Title = "Unused Textures", Group = GroupWeight, CleanText = "None",
                OptIn = true, OptInReason = "moves textures out of Assets (to UnusedAssetsBackup, reversible)."
            },
            new Info { Id = "size", Title = "Build Size", Group = GroupWeight, CleanText = "Nothing large", Fixable = false },

            new Info { Id = "urp", Title = "2DxFX Shaders for URP", Group = GroupPacks, CleanText = "URP-ready or not applicable" },
            new Info
            {
                Id = "pool", Title = "Legacy PoolManager", Group = GroupPacks, CleanText = "Migrated or not used",
                OptIn = true, OptInReason = "rewrites scripts, prefabs and scenes and deletes the old plugin (backed up first)."
            },
            new Info
            {
                Id = "slim", Title = "Third-Party Slim (2DxFX)", Group = GroupPacks, CleanText = "Slim or not installed",
                OptIn = true, OptInReason = "DELETES unused files of the 2DxFX pack."
            },

            new Info
            {
                Id = "code", Title = "Obsolete API Usage in Code", Group = GroupCode,
                OptIn = true, OptInReason = "rewrites C# files (review the diff in version control)."
            }
        };

        public static Info Get(string id)
        {
            return All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Parses "audio, scripts" into check ids. Empty or "all" = every check. Unknown ids are returned in
        /// <paramref name="unknown"/> so the caller can fail with a clear message.
        /// </summary>
        public static List<string> Parse(string csv, out List<string> unknown)
        {
            unknown = new List<string>();
            if (string.IsNullOrWhiteSpace(csv) || csv.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
                return All.Select(c => c.Id).ToList();

            var ids = new List<string>();
            foreach (var part in csv.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var info = Get(part.Trim());
                if (info == null) unknown.Add(part.Trim());
                else if (!ids.Contains(info.Id)) ids.Add(info.Id);
            }

            return ids;
        }
    }
}
