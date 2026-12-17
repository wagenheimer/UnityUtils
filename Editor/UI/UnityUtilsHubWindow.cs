using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Wagenheimer.PackageHub.Editor;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Master UI Toolkit Hub window for UnityUtils: aggregates Bootstrap Diagnostics,
    /// Scene Operations, Project Cleanup Suite, Android tools, and Package updates.
    /// </summary>
    public class UnityUtilsHubWindow : EditorWindow
    {
        public enum Tab
        {
            Bootstrap = 0,
            Cleanup = 1,
            ThirdPartySlimmer = 2,
            MobileOptimizer = 3,
            AndroidTools = 4,
            Pooling = 5,
            About = 6,
            Overview = 7,
            DebugLog = 8,
            BuildReport = 9,
            FindReferences = 10
        }

        /// <summary>Sidebar layout: section title, then (label, tab) entries. Enum values stay stable for callers.</summary>
        private static readonly (string section, (string label, Tab tab)[] items)[] Navigation =
        {
            ("", new[] { ("Overview", Tab.Overview) }),
            ("SETUP", new[] { ("Bootstrap", Tab.Bootstrap), ("Pooling", Tab.Pooling), ("Debug Log", Tab.DebugLog) }),
            ("CLEAN", new[] { ("Project Cleanup", Tab.Cleanup), ("Third-Party Slim", Tab.ThirdPartySlimmer) }),
            ("OPTIMIZE", new[] { ("Mobile Optimizer", Tab.MobileOptimizer), ("Build Report", Tab.BuildReport), ("Android", Tab.AndroidTools) }),
            ("TOOLS", new[] { ("Find References", Tab.FindReferences), ("About & Updates", Tab.About) })
        };

        private const string LastTabPref = "Wagenheimer.UnityUtils.Hub.LastTab";

        private const string PackageJsonPath = "Packages/com.wagenheimer.unityutils/package.json";
        private const string RepoUrl = "https://github.com/wagenheimer/UnityUtils";
        private const string IssuesUrl = "https://github.com/wagenheimer/UnityUtils/issues";

        private string _version = "1.9.0";
        private Tab _currentTab = Tab.Overview;
        private VisualElement _contentContainer;
        private readonly System.Collections.Generic.Dictionary<Tab, Button> _tabButtons = new System.Collections.Generic.Dictionary<Tab, Button>();

        [MenuItem("Tools/Wagenheimer/Unity Utils/Dashboard...", priority = 31)]
        public static void OpenDashboard()
        {
            var last = EditorPrefs.GetInt(LastTabPref, (int)Tab.Overview);
            Open(System.Enum.IsDefined(typeof(Tab), last) ? (Tab)last : Tab.Overview);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Debug Log/Open Debug Log...", priority = 164)]
        public static void OpenDebugLog()
        {
            Open(Tab.DebugLog);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Optimization/Open Build Report...", priority = 182)]
        public static void OpenBuildReport()
        {
            Open(Tab.BuildReport);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Find References...", priority = 186)]
        public static void OpenFindReferences()
        {
            Open(Tab.FindReferences);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Cleanup/Open Project Cleanup...", priority = 171)]
        public static void OpenCleanup()
        {
            Open(Tab.Cleanup);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Third-Party/Open Third-Party Slimmer...", priority = 177)]
        public static void OpenThirdPartySlimmer()
        {
            Open(Tab.ThirdPartySlimmer);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Optimization/Open Mobile Optimizer...", priority = 181)]
        public static void OpenMobileOptimizer()
        {
            Open(Tab.MobileOptimizer);
        }

        [MenuItem("Tools/Wagenheimer/Unity Utils/Pooling/Open Pooling Dashboard...", priority = 176)]
        public static void OpenPooling()
        {
            Open(Tab.Pooling);
        }

        public static UnityUtilsHubWindow Open(Tab tab = Tab.Bootstrap)
        {
            var window = GetWindow<UnityUtilsHubWindow>("Unity Utils");
            window.minSize = new Vector2(680, 540);
            window.SwitchTab(tab);
            window.Show();
            return window;
        }

        private void OnEnable()
        {
            LoadPackageVersion();
        }

        private void CreateGUI()
        {
            rootVisualElement.Clear();

            // Load USS
            var stylesheet = AssetDatabase.LoadAssetAtPath<StyleSheet>("Packages/com.wagenheimer.unityutils/Editor/UI/UnityUtilsCommon.uss");
            if (stylesheet == null)
            {
                // Fallback for development inside local assets or worktree
                var guids = AssetDatabase.FindAssets("UnityUtilsCommon t:StyleSheet");
                if (guids.Length > 0)
                {
                    stylesheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(AssetDatabase.GUIDToAssetPath(guids[0]));
                }
            }

            if (stylesheet != null)
            {
                rootVisualElement.styleSheets.Add(stylesheet);
            }

            var root = new VisualElement();
            root.AddToClassList("root-container");

            // Header Banner
            var header = UnityUtilsUIStyle.CreateHeader(
                "Unity Utils",
                "Setup, cleanup and optimization tools for Unity projects",
                _version);
            root.Add(header);

            // Sidebar + content
            var body = new VisualElement();
            body.style.flexDirection = FlexDirection.Row;
            body.style.flexGrow = 1;
            body.Add(BuildSidebar());

            _contentContainer = new VisualElement();
            _contentContainer.AddToClassList("tab-content");
            _contentContainer.style.flexGrow = 1;
            _contentContainer.style.flexShrink = 1;
            body.Add(_contentContainer);
            root.Add(body);

            rootVisualElement.Add(root);

            RenderActiveTab();
        }

        private VisualElement BuildSidebar()
        {
            var sidebar = new ScrollView();
            sidebar.style.width = 168;
            sidebar.style.flexShrink = 0;
            sidebar.style.paddingRight = 8;
            sidebar.style.marginRight = 8;
            sidebar.style.borderRightWidth = 1;
            sidebar.style.borderRightColor = new Color(1, 1, 1, 0.08f);
            _tabButtons.Clear();

            foreach (var (section, items) in Navigation)
            {
                if (!string.IsNullOrEmpty(section))
                {
                    var header = new Label(section);
                    header.style.fontSize = 10;
                    header.style.color = new Color(0.55f, 0.57f, 0.63f);
                    header.style.unityFontStyleAndWeight = FontStyle.Bold;
                    header.style.marginTop = 10;
                    header.style.marginBottom = 2;
                    header.style.paddingLeft = 6;
                    sidebar.Add(header);
                }

                foreach (var (label, tab) in items)
                {
                    var btn = new Button(() => SwitchTab(tab)) { text = label };
                    btn.AddToClassList("tab-button");
                    btn.style.unityTextAlign = TextAnchor.MiddleLeft;
                    btn.style.marginLeft = btn.style.marginRight = 0;
                    btn.style.marginBottom = 2;
                    btn.style.flexGrow = 0;
                    btn.style.paddingTop = btn.style.paddingBottom = 6;
                    _tabButtons[tab] = btn;
                    sidebar.Add(btn);
                }
            }
            return sidebar;
        }

        public void SwitchTab(Tab tab)
        {
            _currentTab = tab;
            EditorPrefs.SetInt(LastTabPref, (int)tab);
            RenderActiveTab();
        }

        private void RenderActiveTab()
        {
            if (_contentContainer == null)
                return;

            _contentContainer.Clear();

            // Update Tab Button active classes
            foreach (var pair in _tabButtons)
            {
                if (pair.Key == _currentTab)
                    pair.Value.AddToClassList("tab-button-active");
                else
                    pair.Value.RemoveFromClassList("tab-button-active");
            }

            switch (_currentTab)
            {
                case Tab.Bootstrap:
                    _contentContainer.Add(new BootstrapCheckerView());
                    break;
                case Tab.Cleanup:
                    _contentContainer.Add(CleanupSuiteView.Engine);
                    break;
                case Tab.ThirdPartySlimmer:
                    _contentContainer.Add(new ThirdPartySlimmerView());
                    break;
                case Tab.MobileOptimizer:
                    _contentContainer.Add(new MobileOptimizerView());
                    break;
                case Tab.AndroidTools:
                    _contentContainer.Add(BuildAndroidToolsView());
                    break;
                case Tab.Pooling:
                    _contentContainer.Add(new PoolingHubView());
                    break;
                case Tab.About:
                    _contentContainer.Add(BuildAboutView());
                    break;
                case Tab.Overview:
                    _contentContainer.Add(new OverviewView(SwitchTab));
                    break;
                case Tab.DebugLog:
                    _contentContainer.Add(new DebugLogView());
                    break;
                case Tab.BuildReport:
                    _contentContainer.Add(new BuildReportView());
                    break;
                case Tab.FindReferences:
                    _contentContainer.Add(new FindReferencesView());
                    break;
            }
        }

        private VisualElement BuildAndroidToolsView()
        {
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;

            // 1. Android AAB Size Warning Card
            var aabCard = UnityUtilsUIStyle.CreateCard(
                "Android App Bundle Size Warning",
                "Controls Unity's built-in 200MB threshold warning for Android AAB builds.",
                out var aabBody);

            var aabStatus = AabSizeWarningTool.IsEnabled() ?? true;
            var aabThreshold = AabSizeWarningTool.GetThreshold() ?? 200;

            var aabStatusRow = new VisualElement();
            aabStatusRow.style.flexDirection = FlexDirection.Row;
            aabStatusRow.style.alignItems = Align.Center;
            aabStatusRow.style.marginBottom = 8;

            var aabStatusLabel = new Label($"Status: {(aabStatus ? "ENABLED" : "DISABLED")} (Threshold: {aabThreshold} MB)");
            aabStatusLabel.style.flexGrow = 1;
            var aabBadge = UnityUtilsUIStyle.CreateBadge(aabStatus ? "ENABLED" : "DISABLED", aabStatus ? "badge-pass" : "badge-warning");
            aabStatusRow.Add(aabStatusLabel);
            aabStatusRow.Add(aabBadge);
            aabBody.Add(aabStatusRow);

            var aabToolbar = new VisualElement();
            aabToolbar.AddToClassList("action-toolbar");
            aabToolbar.style.marginTop = 0;
            aabToolbar.style.borderTopWidth = 0;

            aabToolbar.Add(UnityUtilsUIStyle.CreateButton("Enable Warning", "btn-secondary", () =>
            {
                AabSizeWarningTool.Enable();
                RenderActiveTab();
            }));

            aabToolbar.Add(UnityUtilsUIStyle.CreateButton("Disable Warning", "btn-secondary", () =>
            {
                AabSizeWarningTool.Disable();
                RenderActiveTab();
            }));

            aabToolbar.Add(UnityUtilsUIStyle.CreateButton("Toggle", "btn-primary", () =>
            {
                AabSizeWarningTool.Toggle();
                RenderActiveTab();
            }));

            aabBody.Add(aabToolbar);
            scroll.Add(aabCard);

            // 2. SingleAudioListener Card
            var audioCard = UnityUtilsUIStyle.CreateCard(
                "SingleAudioListener Runtime Component",
                "Runtime guard that automatically enforces a single active AudioListener across all scenes.",
                out var audioBody);

            var audioDesc = new Label(
                "Add 'SingleAudioListener' to your main camera or persistent audio GameObject. " +
                "Whenever new scenes are loaded additively, any competing AudioListeners are safely muted or disabled without console spam.");
            audioDesc.AddToClassList("card-subtitle");
            audioDesc.style.whiteSpace = WhiteSpace.Normal;
            audioBody.Add(audioDesc);

            scroll.Add(audioCard);

            // 3. Fast LZF Compression
            var lzfCard = UnityUtilsUIStyle.CreateCard(
                "Fast Compression Utilities (CLZF2)",
                "Optimized C# port of the LZF compression algorithm for save games and network buffers.",
                out var lzfBody);

            var lzfDesc = new Label(
                "CLZF2 provides ultra-fast byte array compression and decompression with zero external native dependencies. " +
                "Use 'CLZF2.Compress(bytes)' and 'CLZF2.Decompress(bytes)' in runtime scripts.");
            lzfDesc.AddToClassList("card-subtitle");
            lzfDesc.style.whiteSpace = WhiteSpace.Normal;
            lzfBody.Add(lzfDesc);

            scroll.Add(lzfCard);

            return scroll;
        }

        private VisualElement BuildAboutView()
        {
            var scroll = new ScrollView();
            scroll.style.flexGrow = 1;

            var infoCard = UnityUtilsUIStyle.CreateCard(
                "Package Information",
                "Open-source Unity Editor productivity tools by Cezar Wagenheimer.",
                out var infoBody);

            AddInfoRow(infoBody, "Package Name", "com.wagenheimer.unityutils");
            AddInfoRow(infoBody, "Installed Version", _version);
            AddInfoRow(infoBody, "Author", "Cezar Wagenheimer");
            AddInfoRow(infoBody, "License", "MIT");

            var infoToolbar = new VisualElement();
            infoToolbar.AddToClassList("action-toolbar");
            infoToolbar.style.marginTop = 12;

            infoToolbar.Add(UnityUtilsUIStyle.CreateButton("Check for Updates", "btn-primary", () =>
            {
                PackageHubWindow.OpenToPackage("com.wagenheimer.unityutils");
            }));

            infoToolbar.Add(UnityUtilsUIStyle.CreateButton("GitHub Repository", "btn-secondary", () =>
            {
                Application.OpenURL(RepoUrl);
            }));

            infoToolbar.Add(UnityUtilsUIStyle.CreateButton("Report Issue", "btn-secondary", () =>
            {
                Application.OpenURL(IssuesUrl);
            }));

            infoBody.Add(infoToolbar);
            scroll.Add(infoCard);

            // Key Modules Overview
            var modulesCard = UnityUtilsUIStyle.CreateCard(
                "Included Modules",
                "Overview of integrated toolkits and cleaners.",
                out var modulesBody);

            AddModuleItem(modulesBody, "Bootstrap Scene Kit", "Manages additive persistent singletons, automatic startup scene ordering, and clean play mode transitions.");
            AddModuleItem(modulesBody, "Bootstrap Diagnostic Checker", "Automated verification of build settings, scene paths, settings asset location, and prefab leak detection.");
            AddModuleItem(modulesBody, "Project Cleanup Suite", "Comprehensive scanners and cleaners for AudioListeners, missing scripts, TMP CanvasRenderers, and obsolete components.");
            AddModuleItem(modulesBody, "Third-Party Asset Slimmer", "GUID-based usage audit of vendor packs, in-place slimming, extract-used-only relocation, and Built-in to URP shader porting.");
            AddModuleItem(modulesBody, "Mobile Optimizer", "Audits build textures, audio and Android settings against mobile best practices (crunch, ASTC overrides, size caps, audio streaming, ETC1/ARMv7) with one-click fixes.");
            AddModuleItem(modulesBody, "Pooling System", "Modern, source-compatible PoolManager replacement with O(1) lookups, allocation-free scheduling, UI Toolkit inspector, runtime overlay and automatic legacy migration with backups.");
            AddModuleItem(modulesBody, "Android Tools", "Quick inspection and toggling of the AAB 200MB size threshold warning.");
            AddModuleItem(modulesBody, "Build Report", "Size by type, heaviest assets and slowest steps of the last player build.");
            AddModuleItem(modulesBody, "Find References", "Where an asset is used: dependencies, GUID in any text file and name in code/data. Also on the Project window's right-click menu.");
            AddModuleItem(modulesBody, "Debug Log", "Device log file with upload to the Forge, DEBUG panel and low-memory guard.");

            scroll.Add(modulesCard);

            return scroll;
        }

        private static void AddInfoRow(VisualElement container, string label, string value)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.justifyContent = Justify.SpaceBetween;
            row.style.paddingTop = 3;
            row.style.paddingBottom = 3;

            var labelElem = new Label(label);
            labelElem.style.color = new StyleColor(new Color(0.65f, 0.65f, 0.7f));
            labelElem.style.fontSize = 11;

            var valElem = new Label(value);
            valElem.style.fontSize = 11;
            valElem.style.unityFontStyleAndWeight = FontStyle.Bold;

            row.Add(labelElem);
            row.Add(valElem);
            container.Add(row);
        }

        private static void AddModuleItem(VisualElement container, string title, string description)
        {
            var item = new VisualElement();
            item.style.marginBottom = 8;

            var t = new Label($"• {title}");
            t.style.fontSize = 12;
            t.style.unityFontStyleAndWeight = FontStyle.Bold;

            var d = new Label(description);
            d.style.fontSize = 11;
            d.style.color = new StyleColor(new Color(0.6f, 0.6f, 0.65f));
            d.style.whiteSpace = WhiteSpace.Normal;
            d.style.marginLeft = 10;

            item.Add(t);
            item.Add(d);
            container.Add(item);
        }

        private void LoadPackageVersion()
        {
            try
            {
                if (File.Exists(PackageJsonPath))
                {
                    var json = File.ReadAllText(PackageJsonPath);
                    var match = Regex.Match(json, "\"version\"\\s*:\\s*\"([^\"]+)\"");
                    if (match.Success)
                    {
                        _version = match.Groups[1].Value;
                        return;
                    }
                }
            }
            catch
            {
                // Ignore, use fallback version
            }
            _version = "1.14.0";
        }
    }
}

