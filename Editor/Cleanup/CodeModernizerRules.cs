using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Rewrite rules for obsolete Unity APIs (CS0618). Each rule only runs when reflection shows the old API is
    /// obsolete in the running Unity version and its replacement exists, so the same package works on older
    /// editors without producing code that does not compile there.
    /// </summary>
    public static partial class CodeModernizer
    {
        private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.Static;
        private const BindingFlags AnyMember = AnyStatic | BindingFlags.Instance;

        // ------------------------------------------------------------------ feature detection

        private static readonly Assembly EditorAssembly = typeof(AssetDatabase).Assembly;

        // Own lookup: static initialization order across partial class files is not defined.
        private static readonly MethodInfo[] ObjectStaticMethods = typeof(UnityEngine.Object).GetMethods(AnyStatic);

        private static readonly bool HasFindAny = ObjectStaticMethods.Any(m => m.Name == "FindAnyObjectByType");

        // Unity 6.6 deprecated FindFirstObjectByType (it relies on instance ID ordering) in favor of FindAnyObjectByType.
        private static readonly bool FindFirstIsObsolete = ObjectStaticMethods
            .Where(m => m.Name == "FindFirstObjectByType")
            .Any(m => m.IsDefined(typeof(ObsoleteAttribute), false));

        /// <summary>The single-object replacement for FindObjectOfType in this Unity version.</summary>
        private static string FindOneMethod => FindFirstIsObsolete && HasFindAny ? "FindAnyObjectByType" : "FindFirstObjectByType";

        private static readonly bool ImageEffectsIsObsolete = IsObsolete(typeof(SystemInfo), "supportsImageEffects");

        private static readonly bool WebRequestFlagsAreObsolete = IsObsolete(
            Type.GetType("UnityEngine.Networking.UnityWebRequest, UnityEngine.UnityWebRequestModule", false), "isNetworkError");

        private static readonly bool Rigidbody2DKinematicIsObsolete = IsObsolete(
            Type.GetType("UnityEngine.Rigidbody2D, UnityEngine.Physics2DModule", false), "isKinematic");

        private static readonly bool CanUseAssetPackageImport =
            IsObsolete(typeof(AssetDatabase), "ImportPackage") &&
            EditorAssembly.GetType("UnityEditor.AssetPackage.Package", false)?
                .GetMethods(AnyStatic).Any(m => m.Name == "Import" && m.GetParameters().Length == 2) == true;

        private static readonly bool PlayModeEventIsObsolete =
            IsObsolete(typeof(EditorApplication), "playmodeStateChanged") &&
            typeof(EditorApplication).GetEvent("playModeStateChanged", AnyStatic) != null;

        private static readonly bool ParticleStartSpeedIsObsolete = IsObsolete(
            Type.GetType("UnityEngine.ParticleSystem, UnityEngine.ParticleSystemModule", false), "startSpeed");

        /// <summary>PlayerSettings methods whose BuildTargetGroup overload is obsolete and that have a NamedBuildTarget one.</summary>
        private static readonly HashSet<string> NamedBuildTargetMethods = FindNamedBuildTargetMethods();

        private static bool IsObsolete(Type type, string member) =>
            type != null && type.GetMember(member, AnyMember).Any(m => m.IsDefined(typeof(ObsoleteAttribute), false));

        private static HashSet<string> FindNamedBuildTargetMethods()
        {
            var named = EditorAssembly.GetType("UnityEditor.Build.NamedBuildTarget", false);
            var result = new HashSet<string>();
            if (named == null) return result;

            var methods = typeof(PlayerSettings).GetMethods(AnyStatic);
            foreach (var group in methods.GroupBy(m => m.Name))
            {
                bool FirstParam(MethodInfo m, Type t) => m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == t;

                var oldIsObsolete = group.Any(m => FirstParam(m, typeof(BuildTargetGroup)) && m.IsDefined(typeof(ObsoleteAttribute), false));
                var hasNamed = group.Any(m => FirstParam(m, named) && !m.IsDefined(typeof(ObsoleteAttribute), false));
                if (oldIsObsolete && hasNamed) result.Add(group.Key);
            }

            return result;
        }

        // ------------------------------------------------------------------ patterns

        private static readonly Regex FindFirstCall = new Regex(@"\bFindFirstObjectByType\b", RegexOptions.CultureInvariant);

        // if (!SystemInfo.supportsImageEffects) { ... }  -- always false now, the whole statement goes.
        private static readonly Regex ImageEffectsGuard = new Regex(
            @"^[ \t]*if\s*\(\s*!\s*(?:UnityEngine\.)?SystemInfo\.supportsImageEffects\s*\)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private static readonly Regex ImageEffectsUse = new Regex(
            @"(?<![\w.])(?:UnityEngine\.)?SystemInfo\.supportsImageEffects\b", RegexOptions.CultureInvariant);

        private static readonly Regex WebRequestFlag = new Regex(
            @"(?<![\w.])(?<obj>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\.(?<flag>isNetworkError|isHttpError)\b", RegexOptions.CultureInvariant);

        private static readonly Regex Rigidbody2DDeclaration = new Regex(
            @"\bRigidbody2D\s+(?<name>[A-Za-z_]\w*)\s*[;=,){]", RegexOptions.CultureInvariant);

        private static readonly Regex ImportPackageCall = new Regex(
            @"(?<![\w.])(?:UnityEditor\.)?AssetDatabase\.ImportPackage\s*\(", RegexOptions.CultureInvariant);

        private static readonly Regex PlayerSettingsGroupCall = new Regex(
            @"(?<![\w.])(?:UnityEditor\.)?PlayerSettings\.(?<method>\w+)\s*\(\s*(?<group>(?:UnityEditor\.)?BuildTargetGroup\.\w+)(?=\s*[,)])",
            RegexOptions.CultureInvariant);

        // Get/SetScriptingDefineSymbolsForGroup(group[, defines]) -> Get/SetScriptingDefineSymbols(NamedBuildTarget, ...).
        // Any first argument is wrapped: these methods only ever took a BuildTargetGroup.
        private static readonly Regex DefineSymbolsForGroupCall = new Regex(
            @"(?<![\w.])(?<head>(?:UnityEditor\.)?PlayerSettings\.)(?<verb>Get|Set)ScriptingDefineSymbolsForGroup\s*\(\s*(?<arg>[^,()]+(?:\([^()]*\))?[^,()]*?)\s*(?=[,)])",
            RegexOptions.CultureInvariant);

        private static readonly bool CanUseNamedDefineSymbols =
            IsObsolete(typeof(PlayerSettings), "GetScriptingDefineSymbolsForGroup") &&
            typeof(PlayerSettings).GetMethods(AnyStatic).Any(m => m.Name == "GetScriptingDefineSymbols" &&
                m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "NamedBuildTarget");

        private static readonly Regex PlayModeSubscription = new Regex(
            @"(?<![\w.])(?:UnityEditor\.)?EditorApplication\.(?<event>playmodeStateChanged)\s*[+-]=\s*(?<handler>[A-Za-z_]\w*)\s*;",
            RegexOptions.CultureInvariant);

        // ------------------------------------------------------------------ rules

        private static void AddObsoleteApiEdits(string text, List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip)
        {
            if (FindFirstIsObsolete && HasFindAny)
            {
                foreach (Match m in FindFirstCall.Matches(text))
                    AddReplace(edits, lineStarts, shouldSkip, m, "FindAnyObjectByType");
            }

            if (ImageEffectsIsObsolete) AddImageEffectsEdits(text, edits, lineStarts, shouldSkip);
            if (WebRequestFlagsAreObsolete) AddWebRequestEdits(text, edits, lineStarts, shouldSkip);
            if (Rigidbody2DKinematicIsObsolete) AddRigidbody2DEdits(text, edits, lineStarts, shouldSkip);

            if (CanUseAssetPackageImport)
            {
                foreach (Match m in ImportPackageCall.Matches(text))
                    AddReplace(edits, lineStarts, shouldSkip, m, "UnityEditor.AssetPackage.Package.Import(");
            }

            if (NamedBuildTargetMethods.Count > 0) AddNamedBuildTargetEdits(text, edits, lineStarts, shouldSkip);

            if (CanUseNamedDefineSymbols)
            {
                foreach (Match m in DefineSymbolsForGroupCall.Matches(text))
                    AddReplace(edits, lineStarts, shouldSkip, m,
                        $"{m.Groups["head"].Value}{m.Groups["verb"].Value}ScriptingDefineSymbols(" +
                        $"UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup({m.Groups["arg"].Value.Trim()})");
            }

            if (PlayModeEventIsObsolete) AddPlayModeEventEdits(text, edits, lineStarts, shouldSkip);
            if (ParticleStartSpeedIsObsolete) AddParticleSystemEdits(text, edits, lineStarts, shouldSkip);
        }

        // ParticleSystem's old shortcut properties. The modules are structs, so a write needs a local copy.
        private static readonly Dictionary<string, (string Module, string Property)> ParticleProperties =
            new Dictionary<string, (string, string)>
            {
                { "startSpeed", ("main", "startSpeedMultiplier") },
                { "startSize", ("main", "startSizeMultiplier") },
                { "startLifetime", ("main", "startLifetimeMultiplier") },
                { "emissionRate", ("emission", "rateOverTimeMultiplier") }
            };

        private static readonly Regex ParticleDeclaration = new Regex(
            @"\bParticleSystem\s+(?<name>[A-Za-z_]\w*)\s*[;=,){]", RegexOptions.CultureInvariant);

        private static void AddParticleSystemEdits(string text, List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip)
        {
            if (!text.Contains("ParticleSystem")) return;

            // Only expressions known to be a ParticleSystem: GetComponent<ParticleSystem>() and names declared here.
            var targets = new List<string>
            {
                @"(?:[A-Za-z_]\w*\s*\.\s*)*GetComponent\s*<\s*ParticleSystem\s*>\s*\(\s*\)"
            };
            targets.AddRange(ParticleDeclaration.Matches(text).Cast<Match>()
                .Select(m => @"(?:this\.)?" + Regex.Escape(m.Groups["name"].Value)).Distinct());

            var access = @"(?<![\w.])(?<obj>" + string.Join("|", targets) + @")\s*\.\s*(?<prop>" +
                         string.Join("|", ParticleProperties.Keys) + @")\b";
            var read = new Regex(access + @"(?!\s*(?:(?:[-+*/])?=(?!=)|\+\+|--))");
            var write = new Regex(access + @"\s*(?<op>[-+*/]?=)(?!=)\s*(?<value>[^;{}]+);");

            string ReadReplacement(Match m)
            {
                var property = ParticleProperties[m.Groups["prop"].Value];
                return $"{m.Groups["obj"].Value}.{property.Module}.{property.Property}";
            }

            var written = new List<Match>();
            foreach (Match m in write.Matches(text))
            {
                if (!StartsStatement(text, m.Index)) continue;

                written.Add(m);
                var property = ParticleProperties[m.Groups["prop"].Value];
                var local = property.Module == "main" ? "particleMain" : "particleEmission";
                var value = read.Replace(m.Groups["value"].Value.Trim(), ReadReplacement);
                AddReplace(edits, lineStarts, shouldSkip, m,
                    $"{{ var {local} = {m.Groups["obj"].Value}.{property.Module}; " +
                    $"{local}.{property.Property} {m.Groups["op"].Value} {value}; }}");
            }

            foreach (Match m in read.Matches(text))
            {
                if (written.Any(w => m.Index >= w.Index && m.Index < w.Index + w.Length)) continue;
                AddReplace(edits, lineStarts, shouldSkip, m, ReadReplacement(m));
            }
        }

        // A write can only become a block where a statement begins (not in "a = b.startSize = 1").
        private static bool StartsStatement(string text, int index)
        {
            var i = index - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
            if (i < 0 || text[i] == ';' || text[i] == '{' || text[i] == '}' || text[i] == ')') return true;
            return i >= 3 && string.CompareOrdinal(text, i - 3, "else", 0, 4) == 0;
        }

        private static void AddImageEffectsEdits(string text, List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip)
        {
            foreach (Match m in ImageEffectsGuard.Matches(text))
            {
                var end = StatementEnd(text, m.Index + m.Length);
                if (end < 0 || FollowedByElse(text, end)) continue; // Removing it would orphan the else: fall back to "true".

                end = ConsumeLineBreak(text, end);
                AddSpan(edits, lineStarts, shouldSkip, m.Index, end - m.Index, string.Empty,
                    m.Value.Trim() + " {...}", "(removed: image effects are always supported)");
            }

            foreach (Match m in ImageEffectsUse.Matches(text))
                AddReplace(edits, lineStarts, shouldSkip, m, "true");
        }

        private static void AddWebRequestEdits(string text, List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip)
        {
            foreach (Match m in WebRequestFlag.Matches(text))
            {
                var result = m.Groups["flag"].Value == "isNetworkError" ? "ConnectionError" : "ProtocolError";
                AddReplace(edits, lineStarts, shouldSkip, m,
                    $"({m.Groups["obj"].Value}.result == UnityEngine.Networking.UnityWebRequest.Result.{result})");
            }
        }

        // Names declared as Rigidbody2D anywhere in the scanned scripts (a field is often declared in a base class
        // and used in a subclass file). A name also declared as a 3D Rigidbody is left out: that one keeps isKinematic.
        private static HashSet<string> _rigidbody2DNames = new HashSet<string>();

        private static readonly Regex Rigidbody3DDeclaration = new Regex(
            @"\bRigidbody\s+(?<name>[A-Za-z_]\w*)\s*[;=,){]", RegexOptions.CultureInvariant);

        private static void CollectProjectDeclarations(IEnumerable<string> files)
        {
            var names2D = new HashSet<string>();
            var names3D = new HashSet<string>();
            if (Rigidbody2DKinematicIsObsolete)
            {
                foreach (var path in files)
                {
                    if (!TryRead(path, out var text, out _) || !text.Contains("Rigidbody")) continue;
                    foreach (Match m in Rigidbody2DDeclaration.Matches(text)) names2D.Add(m.Groups["name"].Value);
                    foreach (Match m in Rigidbody3DDeclaration.Matches(text)) names3D.Add(m.Groups["name"].Value);
                }
            }

            names2D.ExceptWith(names3D);
            _rigidbody2DNames = names2D;
        }

        private static void AddRigidbody2DEdits(string text, List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip)
        {
            if (!text.Contains("isKinematic")) return;

            var targets = _rigidbody2DNames.Select(Regex.Escape).ToList();
            targets.Add(@"GetComponent\s*<\s*Rigidbody2D\s*>\s*\(\s*\)");

            foreach (var target in targets)
            {
                var obj = @"(?<![\w.])(?<obj>(?:this\.)?" + target + ")";

                foreach (Match m in Regex.Matches(text, obj + @"\.isKinematic\s*=(?!=)\s*(?<value>[^;]+);"))
                {
                    var value = m.Groups["value"].Value.Trim();
                    var bodyType = value == "true" ? "UnityEngine.RigidbodyType2D.Kinematic"
                        : value == "false" ? "UnityEngine.RigidbodyType2D.Dynamic"
                        : $"({value}) ? UnityEngine.RigidbodyType2D.Kinematic : UnityEngine.RigidbodyType2D.Dynamic";
                    AddReplace(edits, lineStarts, shouldSkip, m, $"{m.Groups["obj"].Value}.bodyType = {bodyType};");
                }

                foreach (Match m in Regex.Matches(text, obj + @"\.isKinematic\b(?!\s*=(?!=))"))
                    AddReplace(edits, lineStarts, shouldSkip, m,
                        $"({m.Groups["obj"].Value}.bodyType == UnityEngine.RigidbodyType2D.Kinematic)");
            }
        }

        private static void AddNamedBuildTargetEdits(string text, List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip)
        {
            foreach (Match m in PlayerSettingsGroupCall.Matches(text))
            {
                if (!NamedBuildTargetMethods.Contains(m.Groups["method"].Value)) continue;

                var group = m.Groups["group"];
                AddSpan(edits, lineStarts, shouldSkip, group.Index, group.Length,
                    $"UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup({group.Value})", group.Value, null);
            }
        }

        // EditorApplication.playmodeStateChanged += Handler;  ->  playModeStateChanged, and Handler() gains the
        // PlayModeStateChange parameter. Only when the handler is used for nothing else (no direct calls).
        private static void AddPlayModeEventEdits(string text, List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip)
        {
            var subscriptions = PlayModeSubscription.Matches(text).Cast<Match>().ToList();

            foreach (var handlerGroup in subscriptions.GroupBy(m => m.Groups["handler"].Value))
            {
                var handler = Regex.Escape(handlerGroup.Key);
                var declarations = Regex.Matches(text, @"\bvoid\s+" + handler + @"\s*\(\s*\)");
                var mentions = Regex.Matches(text, @"(?<![\w.])" + handler + @"\b").Count;
                if (declarations.Count != 1 || mentions != handlerGroup.Count() + 1) continue;

                foreach (var m in handlerGroup)
                {
                    var name = m.Groups["event"];
                    AddSpan(edits, lineStarts, shouldSkip, name.Index, name.Length, "playModeStateChanged", name.Value, null);
                }

                var declaration = declarations[0];
                var open = text.IndexOf('(', declaration.Index);
                var close = text.IndexOf(')', open);
                AddSpan(edits, lineStarts, shouldSkip, open, close - open + 1, "(UnityEditor.PlayModeStateChange state)",
                    declaration.Value, null);
            }
        }

        // ------------------------------------------------------------------ helpers

        private static void AddSpan(List<Edit> edits, List<int> lineStarts, Func<int, bool> shouldSkip,
            int index, int length, string replacement, string before, string after)
        {
            if (shouldSkip(index)) return;

            edits.Add(new Edit
            {
                Index = index,
                Length = length,
                Replacement = replacement,
                Line = LineOf(lineStarts, index) + 1,
                Before = before,
                After = after ?? replacement
            });
        }

        /// <summary>End (exclusive) of the statement starting at <paramref name="from"/>: a braced block or up to ';'.</summary>
        private static int StatementEnd(string text, int from)
        {
            var i = from;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return -1;

            if (text[i] != '{')
            {
                var semicolon = text.IndexOf(';', i);
                return semicolon < 0 ? -1 : semicolon + 1;
            }

            var depth = 0;
            for (; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) return i + 1;
            }

            return -1;
        }

        private static bool FollowedByElse(string text, int index)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            return string.CompareOrdinal(text, index, "else", 0, 4) == 0 &&
                   (index + 4 >= text.Length || !char.IsLetterOrDigit(text[index + 4]));
        }

        private static int ConsumeLineBreak(string text, int index)
        {
            while (index < text.Length && (text[index] == ' ' || text[index] == '\t')) index++;
            if (index < text.Length && text[index] == '\r') index++;
            if (index < text.Length && text[index] == '\n') index++;
            return index;
        }
    }
}
