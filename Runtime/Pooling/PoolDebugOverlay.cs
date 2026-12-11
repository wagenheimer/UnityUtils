using UnityEngine;
#if WAGENHEIMER_DEBUGKIT
using System;
using UnityEngine.UIElements;
using Wagenheimer.DebugKit;
#endif

namespace Wagenheimer.UnityUtils.Pooling
{
#if WAGENHEIMER_DEBUGKIT
    /// <summary>
    /// Page of the shared DebugKit window with live pool counters and one-click recovery actions.
    /// Auto-created in the Editor and Development Builds (configurable in
    /// <see cref="SpawnManagerSettings"/>), or add it manually to a scene.
    /// </summary>
    [AddComponentMenu("Wagenheimer/Unity Utils/Pooling/Pool Debug Overlay")]
    [DisallowMultipleComponent]
    public class PoolDebugOverlay : DebugModule
    {
        #region Settings

        [Tooltip("Use the key configured in SpawnManagerSettings instead of the toggle key field.")]
        public bool useSettingsToggleKey = true;

        [Tooltip("Seconds between automatic refreshes while the page is open.")]
        [Min(0.05f)] public float refreshInterval = 0.25f;

        public PoolDebugOverlay()
        {
            toggleKey = KeyCode.F8;
        }

        public override string Title => "Pools";
        public override string Hint => "Live pool counters, despawn and trim";
        public override int Order => 90;
        public override float PreferredWidth => 700f;
        public override float RefreshInterval => Mathf.Max(0.05f, refreshInterval);
        public override Color BadgeColor => DebugUi.PrimaryColor;

        public override string Badge
        {
            get
            {
                var pools = SpawnManager.Pools.Count;
                if (pools == 0) return null;

                var spawned = 0;
                foreach (var pool in SpawnManager.Pools.Values)
                {
                    if (pool != null)
                        spawned += pool.SpawnedCount;
                }

                return $"{pools} pool{(pools == 1 ? "" : "s")}  {spawned}";
            }
        }

        #endregion

        #region State

        private static readonly Color DespawnedColor = new Color(0.35f, 0.85f, 0.55f);

        private VisualElement _list;
        private Label _countsLabel;
        private Label _totalsLabel;
        private TextField _search;

        #endregion

        #region Lifecycle

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoInitialize()
        {
            if (DebugKit.DebugKit.IsStripped) return;
            var settings = SpawnManager.Settings;
            if (!settings.enableRuntimeDebugOverlay) return;
            if (!Debug.isDebugBuild && !Application.isEditor && !settings.debugOverlayInReleaseBuilds) return;

            CreateOverlay();
        }

        protected override void Awake()
        {
            var settings = SpawnManager.Settings;
            if (settings.debugOverlayInReleaseBuilds)
                enableInReleaseBuilds = true;

            base.Awake();
            if (!enabled) return;

            if (useSettingsToggleKey)
                toggleKey = settings.debugOverlayToggleKey;
        }

        #endregion

        #region Content

        protected override void BuildContent(VisualElement content)
        {
            var actions = DebugUi.ButtonRow(content);
            DebugUi.Button(actions, "Despawn All", () =>
            {
                SpawnManager.DespawnAll();
                RefreshContent();
            }, DebugButtonStyle.Mini);
            DebugUi.Button(actions, "Copy", CopyReport, DebugButtonStyle.Mini);

            _search = new TextField();
            _search.style.flexGrow = 1;
            _search.style.minWidth = 140;
            _search.style.fontSize = 11;
            _search.tooltip = "Filter by pool or prefab name.";
            _search.RegisterValueChangedCallback(_ => RefreshContent());
            actions.Add(_search);

            _countsLabel = DebugUi.Label(content, string.Empty, 11);
            _totalsLabel = DebugUi.Label(content, string.Empty, 10, DebugUi.Muted);
            _totalsLabel.style.marginBottom = 8;

            _list = new VisualElement();
            content.Add(_list);
        }

        protected override void RefreshContent()
        {
            if (_list == null) return;

            _list.Clear();

            var report = SpawnManager.GetReport();
            _countsLabel.text = $"{report.PoolCount} pool{(report.PoolCount == 1 ? "" : "s")}  " +
                                $"{report.Spawned} spawned  {report.Despawned} despawned";
            _totalsLabel.text = $"total {report.Total}   inst {report.Instantiated}   reuse {report.Reused}   " +
                                $"limit {report.LimitHits}   culled {report.Culled}   avg {report.AverageSpawnMilliseconds:0.000} ms";

            var filter = _search.value;
            if (!string.IsNullOrWhiteSpace(filter))
                filter = filter.Trim();

            var shown = 0;
            for (var i = 0; i < report.Pools.Count; i++)
            {
                var pool = report.Pools[i];
                if (!Matches(filter, pool.PoolName) && !AnyPrefabMatches(filter, pool))
                    continue;

                BuildPoolCard(pool, filter);
                shown++;
            }

            if (shown == 0)
            {
                DebugUi.Label(_list, report.PoolCount == 0
                    ? "No pools registered yet. Spawn something or add a SpawnPool component."
                    : "No pool matches the current filter.", 11, DebugUi.Muted);
            }
        }

        private static bool Matches(string filter, string value)
        {
            return string.IsNullOrEmpty(filter) ||
                   (!string.IsNullOrEmpty(value) && value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool AnyPrefabMatches(string filter, PoolSnapshot pool)
        {
            if (string.IsNullOrEmpty(filter)) return true;

            for (var i = 0; i < pool.Prefabs.Count; i++)
            {
                if (Matches(filter, pool.Prefabs[i].PrefabName))
                    return true;
            }

            return false;
        }

        private void BuildPoolCard(PoolSnapshot snapshot, string filter)
        {
            var card = DebugUi.Card(_list);

            var head = DebugUi.ButtonRow(card);
            var name = DebugUi.Label(head, snapshot.PoolName, 12);
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.flexGrow = 1;

            DebugUi.Label(head, $"spawned {snapshot.Spawned}   despawned {snapshot.Despawned}   " +
                                $"total {snapshot.Total}   peak {snapshot.PeakSpawned}", 10, DebugUi.Muted);

            DebugUi.Button(head, "Despawn", () =>
            {
                SpawnManager.GetPool(snapshot.PoolName)?.DespawnAll();
                RefreshContent();
            }, DebugButtonStyle.Mini);

            DebugUi.Button(head, "Trim", () =>
            {
                SpawnManager.GetPool(snapshot.PoolName)?.Trim(0);
                RefreshContent();
            }, DebugButtonStyle.Mini);

            BuildUsageBar(card, snapshot);

            for (var i = 0; i < snapshot.Prefabs.Count; i++)
            {
                var prefab = snapshot.Prefabs[i];
                if (!Matches(filter, snapshot.PoolName) && !Matches(filter, prefab.PrefabName))
                    continue;

                BuildPrefabRow(card, prefab);
            }
        }

        private static void BuildUsageBar(VisualElement card, PoolSnapshot snapshot)
        {
            var bar = new VisualElement();
            bar.style.height = 4;
            bar.style.marginBottom = 6;
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.backgroundColor = new Color(0.04f, 0.05f, 0.08f);
            card.Add(bar);

            var total = Mathf.Max(1, snapshot.Total);
            AddSegment(bar, 100f * snapshot.Spawned / total, DebugUi.Cyan);
            AddSegment(bar, 100f * snapshot.Despawned / total, DespawnedColor);
        }

        private static void AddSegment(VisualElement bar, float percent, Color color)
        {
            var segment = new VisualElement();
            segment.style.width = Length.Percent(percent);
            segment.style.backgroundColor = color;
            bar.Add(segment);
        }

        private static void BuildPrefabRow(VisualElement card, PrefabPoolSnapshot prefab)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 8;
            row.style.paddingTop = row.style.paddingBottom = 2;
            card.Add(row);

            var name = DebugUi.Label(row, prefab.PrefabName, 10.5f);
            name.style.flexGrow = 1;
            name.style.flexShrink = 1;
            name.style.minWidth = 100;

            var counts = DebugUi.Label(row, $"spawned {prefab.Spawned}  despawned {prefab.Despawned}  total {prefab.Total}  " +
                                            $"inst {prefab.Instantiated}  reuse {prefab.Reused}", 9.5f, DebugUi.Muted);
            counts.style.flexGrow = 2;
            counts.style.flexShrink = 1;

            var warning = prefab.LimitHits > 0 ? $"limit {prefab.LimitHits}" : prefab.Culled > 0 ? $"culled {prefab.Culled}" : "";
            var warningLabel = DebugUi.Label(row, warning, 9.5f, DebugUi.Amber);
            warningLabel.style.minWidth = 60;
            warningLabel.style.unityTextAlign = TextAnchor.MiddleRight;
        }

        #endregion

        #region Actions

        private void CopyReport()
        {
            try
            {
                GUIUtility.systemCopyBuffer = SpawnManager.GetReport().ToText();
            }
            catch
            {
                // Some platforms have no clipboard access; ignore.
            }
        }

        /// <summary>Programmatically creates the overlay if one does not exist.</summary>
        public static PoolDebugOverlay CreateOverlay()
        {
#if UNITY_2023_1_OR_NEWER
            var existing = FindAnyObjectByType<PoolDebugOverlay>();
#else
            var existing = FindObjectOfType<PoolDebugOverlay>();
#endif
            if (existing != null) return existing;

            var go = new GameObject("PoolDebugOverlay", typeof(PoolDebugOverlay));
            return go.GetComponent<PoolDebugOverlay>();
        }

        #endregion
    }
#else
    /// <summary>
    /// Placeholder used when com.wagenheimer.debugkit is not installed: it compiles and does nothing.
    /// </summary>
    [AddComponentMenu("Wagenheimer/Unity Utils/Pooling/Pool Debug Overlay")]
    [DisallowMultipleComponent]
    public class PoolDebugOverlay : MonoBehaviour
    {
        public KeyCode toggleKey = KeyCode.F8;
        public bool useSettingsToggleKey = true;
        public bool enableInReleaseBuilds;
        [Min(0.05f)] public float refreshInterval = 0.25f;

        public void SetOpen(bool open) { }

        public static PoolDebugOverlay CreateOverlay() => null;
    }
#endif
}
