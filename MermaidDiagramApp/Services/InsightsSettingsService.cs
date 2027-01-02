using System;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 Insights Dock, lint hotspot and history choices in the key/value settings store (spec §7.2, C27:
    /// not session.json): <c>Insights.DockOpen</c> (false), <c>Insights.DockHeight</c> (260, 140–2000),
    /// <c>Insights.Tab</c> (<c>Problems</c> | <c>Links</c> | <c>Changes</c>), <c>Lint.ShowHotspots</c> (true),
    /// <c>History.DiffMode</c> (<c>side</c> | <c>overlay</c>) and <c>History.LocalVersionsEnabled</c> (true).
    /// Lenient reads (numbers come back as double), never throws.
    /// </summary>
    public sealed class InsightsSettingsService
    {
        public const string DockOpenKey = "Insights.DockOpen";
        public const string DockHeightKey = "Insights.DockHeight";
        public const string TabKey = "Insights.Tab";
        public const string ShowHotspotsKey = "Lint.ShowHotspots";
        public const string DiffModeKey = "History.DiffMode";
        public const string LocalVersionsEnabledKey = "History.LocalVersionsEnabled";

        public const double DefaultDockHeight = 260;
        public const double MinDockHeight = 140;
        public const double MaxDockHeight = 2000;
        public const string DefaultTab = "Problems";
        public const string DefaultDiffMode = "side";

        public static readonly string[] Tabs = { "Problems", "Links", "Changes" };
        public static readonly string[] DiffModes = { "side", "overlay" };

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public InsightsSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal InsightsSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public bool LoadDockOpen() => Read(DockOpenKey) is bool b && b;

        public void SaveDockOpen(bool open) => Write(DockOpenKey, open);

        /// <summary>The dock height in DIPs, clamped to 140–2000; default 260.</summary>
        public double LoadDockHeight()
        {
            double number;
            switch (Read(DockHeightKey))
            {
                case double d: number = d; break;
                case int i: number = i; break;
                case long l: number = l; break;
                case float f: number = f; break;
                case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed): number = parsed; break;
                default: return DefaultDockHeight;
            }

            if (double.IsNaN(number) || double.IsInfinity(number)) return DefaultDockHeight;
            return ClampHeight(number);
        }

        public void SaveDockHeight(double height)
        {
            if (double.IsNaN(height) || double.IsInfinity(height)) return;
            Write(DockHeightKey, ClampHeight(height));
        }

        public static double ClampHeight(double height) => System.Math.Round(System.Math.Min(MaxDockHeight, System.Math.Max(MinDockHeight, height)), 1);

        public string LoadTab() => Known(Read(TabKey) as string, Tabs) ?? DefaultTab;

        public void SaveTab(string? tab)
        {
            var known = Known(tab, Tabs);
            if (known != null) Write(TabKey, known);
        }

        public bool LoadShowHotspots() => Read(ShowHotspotsKey) is bool b ? b : true;

        public void SaveShowHotspots(bool show) => Write(ShowHotspotsKey, show);

        public string LoadDiffMode() => Known(Read(DiffModeKey) as string, DiffModes) ?? DefaultDiffMode;

        public void SaveDiffMode(string? mode)
        {
            var known = Known(mode, DiffModes);
            if (known != null) Write(DiffModeKey, known);
        }

        public bool LoadLocalVersionsEnabled() => Read(LocalVersionsEnabledKey) is bool b ? b : true;

        public void SaveLocalVersionsEnabled(bool enabled) => Write(LocalVersionsEnabledKey, enabled);

        private static string? Known(string? value, string[] allowed)
        {
            var text = value?.Trim();
            foreach (var candidate in allowed)
            {
                if (string.Equals(candidate, text, StringComparison.OrdinalIgnoreCase)) return candidate;
            }

            return null;
        }

        private object? Read(string key)
        {
            try
            {
                return _store != null && _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Settings read failed: {ex.Message}");
                return null;
            }
        }

        private void Write(string key, object value)
        {
            try
            {
                _store?.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Settings write failed: {ex.Message}");
            }
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Settings store unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
