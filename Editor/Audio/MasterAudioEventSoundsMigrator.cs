using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Fixes Master Audio "Event Sounds" components saved with a spawn mode that the installed Master Audio no longer has.
    ///
    /// Old versions had a third mode, "Master Audio Location" (value 2). Current versions only have Caller Location (0) and
    /// Attach To Caller (1), and <c>EventSounds</c> plays nothing for any other value: every click, enable and mouse sound
    /// configured on those components is silent, with no warning. The scenes and prefabs are rewritten as text (nothing is
    /// loaded), so the scan is fast and the change is one number per component.
    /// </summary>
    public static class MasterAudioEventSoundsMigrator
    {
        private const string EnumTypeName = "DarkTonic.MasterAudio.MasterAudio+SoundSpawnLocationMode";
        private const string SessionKey = "Wagenheimer.UnityUtils.EventSoundsChecked";
        private static readonly Regex SpawnMode = new Regex(@"^(?<head>\s*soundSpawnMode: )(?<value>-?\d+)\s*$", RegexOptions.Multiline);

        /// <summary>The mode the old "Master Audio Location" becomes: the one Master Audio gives new components.</summary>
        private const string ReplacementName = "AttachToCaller";

        public struct Finding
        {
            public string Path;
            public int Components;
        }

        public struct Report
        {
            public bool MasterAudioFound;
            public int Components;
            public List<Finding> Files;
        }

        [InitializeOnLoadMethod]
        private static void CheckOncePerSession()
        {
            if (SessionState.GetBool(SessionKey, false)) return;
            SessionState.SetBool(SessionKey, true);

            EditorApplication.delayCall += () =>
            {
                var report = Scan();
                if (report.Components == 0) return;
                Debug.LogWarning($"[MasterAudio] {report.Components} Event Sounds component(s) in {report.Files.Count} scene(s)/prefab(s) use a " +
                                 "spawn mode that no longer exists, so they play no sound. Fix: Tools > Wagenheimer > Unity Utils > Audio > " +
                                 "Migrate Master Audio Event Sounds.");
            };
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Audio/Migrate Master Audio Event Sounds", priority = 60)]
        public static void MigrateMenu()
        {
            var report = Scan();
            if (!report.MasterAudioFound)
            {
                EditorUtility.DisplayDialog("Master Audio Event Sounds", "Master Audio is not in this project.", "OK");
                return;
            }

            if (report.Components == 0)
            {
                EditorUtility.DisplayDialog("Master Audio Event Sounds", "Nothing to migrate: every Event Sounds component has a valid spawn mode.", "OK");
                return;
            }

            if (!EditorUtility.DisplayDialog("Master Audio Event Sounds",
                    $"{report.Components} component(s) in {report.Files.Count} scene(s)/prefab(s) use a removed spawn mode and play no sound.\n\n" +
                    $"They will be set to {ReplacementName}. Commit your work first so the change is easy to review.", "Migrate", "Cancel"))
                return;

            var done = Migrate();
            EditorUtility.DisplayDialog("Master Audio Event Sounds", $"Migrated {done.Components} component(s) in {done.Files.Count} file(s).", "OK");
        }

        /// <summary>Counts the components that need the fix, without changing anything.</summary>
        public static Report Scan() => Run(write: false);

        /// <summary>Rewrites every scene and prefab that needs the fix and refreshes the asset database.</summary>
        public static Report Migrate()
        {
            var report = Run(write: true);
            if (report.Components > 0) AssetDatabase.Refresh();
            return report;
        }

        private static Report Run(bool write)
        {
            var report = new Report { Files = new List<Finding>() };
            var enumType = FindEnum();
            var scriptGuid = FindEventSoundsGuid();
            if (enumType == null || scriptGuid == null) return report;

            report.MasterAudioFound = true;
            var valid = new HashSet<int>(Enum.GetValues(enumType).Cast<object>().Select(Convert.ToInt32));
            var replacement = Convert.ToInt32(Enum.Parse(enumType, ReplacementName));

            var paths = AssetDatabase.FindAssets("t:Scene t:Prefab", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath).Distinct();
            foreach (var path in paths)
            {
                var text = File.ReadAllText(path);
                if (!text.StartsWith("%YAML", StringComparison.Ordinal) || !text.Contains(scriptGuid)) continue;

                var count = 0;
                var fixedText = ReplaceInComponents(text, scriptGuid, valid, replacement, ref count);
                if (count == 0) continue;

                report.Components += count;
                report.Files.Add(new Finding { Path = path, Components = count });
                if (write) File.WriteAllText(path, fixedText, new UTF8Encoding(false));
            }

            return report;
        }

        /// <summary>Changes the number inside each Event Sounds component only, whatever else uses the same field name.</summary>
        private static string ReplaceInComponents(string text, string scriptGuid, HashSet<int> valid, int replacement, ref int count)
        {
            var blocks = Regex.Split(text, @"(?=^--- !u!)", RegexOptions.Multiline);
            var changed = 0;
            for (var i = 0; i < blocks.Length; i++)
            {
                if (!blocks[i].Contains(scriptGuid)) continue;

                blocks[i] = SpawnMode.Replace(blocks[i], match =>
                {
                    if (!int.TryParse(match.Groups["value"].Value, out var value) || valid.Contains(value)) return match.Value;
                    changed++;
                    return match.Groups["head"].Value + replacement + (match.Value.EndsWith("\r") ? "\r" : "");
                });
            }

            count += changed;
            return string.Concat(blocks);
        }

        private static Type FindEnum()
        {
            return AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType(EnumTypeName, false))
                .FirstOrDefault(type => type != null);
        }

        private static string FindEventSoundsGuid()
        {
            foreach (var guid in AssetDatabase.FindAssets("EventSounds t:MonoScript"))
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
                if (script && script.GetClass() != null && script.GetClass().FullName == "DarkTonic.MasterAudio.EventSounds") return guid;
            }

            return null;
        }
    }
}
