using System;
using UnityEngine;
#if WAGENHEIMER_DEBUGKIT
using System.Collections.Generic;
using System.Text;
using UnityEngine.UIElements;
using Wagenheimer.DebugKit;
#endif

namespace Wagenheimer.UnityUtils
{
#if WAGENHEIMER_DEBUGKIT
    /// <summary>
    /// In-game debug console that captures everything logged through Unity's debug logging
    /// (<see cref="Debug.Log"/>/<see cref="Debug.LogWarning"/>/<see cref="Debug.LogError"/>/exceptions) and
    /// shows it as a filterable, collapsible list in the shared DebugKit window. It auto-initializes in the
    /// Editor and Development Builds, and can also be added manually to a scene. Logs are captured from
    /// startup, whether or not the page is open. Toggle with the hotkey or the DEBUG button.
    /// </summary>
    [AddComponentMenu("Wagenheimer/Unity Utils/Debug Console Overlay")]
    [DisallowMultipleComponent]
    public class DebugConsoleOverlay : DebugModule
    {
        #region Settings

        [Tooltip("Maximum number of log entries kept in memory (oldest are dropped).")]
        public int maxEntries = 500;

        [Tooltip("When on, new entries scroll the view to the bottom automatically.")]
        public bool tail = true;

        public DebugConsoleOverlay()
        {
            toggleKey = KeyCode.F9;
        }

        public override string Title => "Console";
        public override string Hint => "Unity logs, warnings and errors";
        public override int Order => 10;
        public override float PreferredWidth => 620f;
        public override float RefreshInterval => 0.2f;
        public override string Badge => _errorCount > 0 ? $"{_errorCount}!" : _warnCount > 0 ? $"{_warnCount}" : null;
        public override Color BadgeColor => _errorCount > 0 ? DebugUi.Red : DebugUi.Amber;

        #endregion

        #region State

        private sealed class LogEntry
        {
            public LogType Level;
            public string Message;
            public string Stack;
            public DateTime Time;
        }

        private readonly List<LogEntry> _entries = new List<LogEntry>();

        private VisualElement _list;
        private Label _countsLabel;

        private int _logCount, _warnCount, _errorCount;
        private bool _dirty;
        private bool _showLog = true, _showWarn = true, _showError = true;

        #endregion

        #region Lifecycle

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoInitialize()
        {
            if (DebugKit.DebugKit.IsStripped) return;
            if (!Debug.isDebugBuild && !Application.isEditor) return;
            CreateOverlay();
        }

        protected override void Awake()
        {
            base.Awake();
            if (!enabled) return;

            Application.logMessageReceived += HandleLog;
        }

        private void OnDestroy()
        {
            Application.logMessageReceived -= HandleLog;
        }

        #endregion

        #region Log Capture

        private void HandleLog(string condition, string stackTrace, LogType type)
        {
            while (_entries.Count >= Mathf.Max(1, maxEntries))
            {
                Count(_entries[0].Level, -1);
                _entries.RemoveAt(0);
            }

            _entries.Add(new LogEntry { Level = type, Message = condition, Stack = stackTrace, Time = DateTime.Now });
            Count(type, 1);
            _dirty = true;
        }

        private void Count(LogType level, int delta)
        {
            switch (level)
            {
                case LogType.Log: _logCount += delta; break;
                case LogType.Warning: _warnCount += delta; break;
                default: _errorCount += delta; break; // Error, Assert, Exception
            }
        }

        private bool PassesFilter(LogType level) => level switch
        {
            LogType.Log => _showLog,
            LogType.Warning => _showWarn,
            _ => _showError
        };

        private static Color ColorFor(LogType level) => level switch
        {
            LogType.Log => DebugUi.Text,
            LogType.Warning => DebugUi.Amber,
            _ => DebugUi.Red
        };

        #endregion

        #region Content

        protected override void BuildContent(VisualElement content)
        {
            // Column-reverse puts the toolbar on top while drawing it above the list when it sticks.
            content.style.flexDirection = FlexDirection.ColumnReverse;
            _list = DebugUi.LogBox(content);

            var toolbar = new VisualElement();
            toolbar.style.backgroundColor = DebugUi.WindowColor;
            toolbar.style.paddingBottom = 4;
            content.Add(toolbar);
            BuildToolbar(toolbar);
            KeepOnTop(content, toolbar);
        }

        private void BuildToolbar(VisualElement toolbar)
        {
            _countsLabel = DebugUi.Label(toolbar, string.Empty, 10.5f, DebugUi.Muted);

            var row = DebugUi.ButtonRow(toolbar);
            AddToggle(row, "Log", DebugUi.Text, () => _showLog, on => _showLog = on);
            AddToggle(row, "Warning", DebugUi.Amber, () => _showWarn, on => _showWarn = on);
            AddToggle(row, "Error", DebugUi.Red, () => _showError, on => _showError = on);

            row.Add(new VisualElement { style = { flexGrow = 1 } });

            AddToggle(row, "Tail", DebugUi.Cyan, () => tail, on => tail = on).tooltip =
                "Scroll to the end on every new log.";
            DebugUi.Button(row, "Clear", Clear, DebugButtonStyle.Mini);
            DebugUi.Button(row, "Copy", CopyAll, DebugButtonStyle.Mini);
        }

        // Independent on/off chip (DebugUi.Filters only offers exclusive choices).
        private Button AddToggle(VisualElement row, string text, Color color, Func<bool> get, Action<bool> set)
        {
            Button button = null;

            void Paint()
            {
                var on = get();
                button.style.color = on ? color : DebugUi.Muted;
                button.style.backgroundColor = on ? new Color(color.r, color.g, color.b, 0.22f) : DebugUi.CardColor;
            }

            button = DebugUi.Button(row, text, () =>
            {
                set(!get());
                Paint();
                RebuildList();
            }, DebugButtonStyle.Mini);
            Paint();
            return button;
        }

        // The window has one shared scroll view: keep the toolbar visible while it scrolls.
        private static void KeepOnTop(VisualElement content, VisualElement toolbar)
        {
            var scroll = content.GetFirstAncestorOfType<ScrollView>();
            if (scroll == null) return;

            scroll.verticalScroller.valueChanged += value =>
                toolbar.style.translate = new Translate(0, Mathf.Max(0, value));
        }

        protected override void OnOpened() => _dirty = true;

        protected override void RefreshContent()
        {
            _countsLabel.text = $"{_logCount} log  {_warnCount} warn  {_errorCount} err";
            if (_dirty) RebuildList();
        }

        private void RebuildList()
        {
            _dirty = false;
            if (_list == null) return;

            _list.Clear();
            VisualElement lastRow = null;
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (!PassesFilter(entry.Level)) continue;
                lastRow = BuildRow(entry);
                _list.Add(lastRow);
            }

            if (lastRow == null)
            {
                DebugUi.LogLine(_list, "(no entries for the current filter)", DebugUi.Muted);
                return;
            }

            if (!tail) return;

            var scroll = _list.GetFirstAncestorOfType<ScrollView>();
            var row = lastRow;
            scroll?.schedule.Execute(() => { if (row.panel != null) scroll.ScrollTo(row); });
        }

        private static VisualElement BuildRow(LogEntry entry)
        {
            var row = new VisualElement();
            row.style.marginBottom = 2;
            row.style.paddingLeft = 6;
            row.style.paddingTop = row.style.paddingBottom = 1;
            row.style.borderLeftWidth = 3;
            row.style.borderLeftColor = ColorFor(entry.Level);

            var head = new VisualElement();
            head.style.flexDirection = FlexDirection.Row;
            head.style.alignItems = Align.FlexStart;
            row.Add(head);

            DebugUi.Label(head, entry.Time.ToString("HH:mm:ss.fff"), 9, DebugUi.Muted).style.minWidth = 72;

            var message = DebugUi.Label(head, entry.Message, 10.5f, ColorFor(entry.Level));
            message.style.flexGrow = 1;
            message.style.flexShrink = 1;

            if (string.IsNullOrEmpty(entry.Stack)) return row;

            var stack = DebugUi.Label(row, entry.Stack.Trim(), 9, DebugUi.Muted);
            stack.style.marginTop = 2;
            stack.style.display = DisplayStyle.None;
            row.tooltip = "Click to show/hide the stack trace.";
            row.RegisterCallback<ClickEvent>(_ =>
                stack.style.display = stack.style.display == DisplayStyle.None ? DisplayStyle.Flex : DisplayStyle.None);
            return row;
        }

        #endregion

        #region Actions

        private void Clear()
        {
            _entries.Clear();
            _logCount = _warnCount = _errorCount = 0;
            RefreshContent();
            RebuildList();
        }

        private void CopyAll()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (!PassesFilter(e.Level)) continue;
                sb.Append('[').Append(e.Time.ToString("HH:mm:ss.fff")).Append("] ").Append(e.Level).Append(": ").AppendLine(e.Message);
            }
            try { GUIUtility.systemCopyBuffer = sb.ToString(); } catch { /* platform without clipboard */ }
        }

        /// <summary>Programmatically instantiates the console if one does not exist.</summary>
        public static DebugConsoleOverlay CreateOverlay()
        {
#if UNITY_2023_1_OR_NEWER
            var existing = FindAnyObjectByType<DebugConsoleOverlay>();
#else
            var existing = FindObjectOfType<DebugConsoleOverlay>();
#endif
            if (existing != null) return existing;
            var go = new GameObject("DebugConsoleOverlay", typeof(DebugConsoleOverlay));
            return go.GetComponent<DebugConsoleOverlay>();
        }

        #endregion
    }
#else
    /// <summary>
    /// Placeholder used when com.wagenheimer.debugkit is not installed: it compiles and does nothing.
    /// </summary>
    [AddComponentMenu("Wagenheimer/Unity Utils/Debug Console Overlay")]
    [DisallowMultipleComponent]
    public class DebugConsoleOverlay : MonoBehaviour
    {
        public KeyCode toggleKey = KeyCode.F9;
        public bool enableInReleaseBuilds;
        public int maxEntries = 500;
        public bool tail = true;

        public void SetOpen(bool open) { }

        public static DebugConsoleOverlay CreateOverlay() => null;
    }
#endif
}
