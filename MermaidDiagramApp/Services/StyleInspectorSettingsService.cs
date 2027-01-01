using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Remembers the Tool Drawer, Style Inspector and Smart Layout state (spec §3.2.8) in the
    /// key/value settings store: <c>ToolDrawer.Width</c> (double, 320, clamped 280–520),
    /// <c>ToolDrawer.LastTab</c> (<c>Style|Icons|Publish</c>, default <c>Style</c>),
    /// <c>ToolDrawer.IsOpen</c> (bool, false), <c>StyleInspector.RecentColors</c> (up to 8 validated
    /// hex colours joined by <c>;</c>, most recent first) and <c>Layout.LastPreset</c> (a preset id or
    /// empty). Lenient reads (numbers come back as <c>double</c>, wrong types read as the default);
    /// never throws.
    /// </summary>
    public sealed class StyleInspectorSettingsService
    {
        public const string WidthKey = "ToolDrawer.Width";
        public const string LastTabKey = "ToolDrawer.LastTab";
        public const string IsOpenKey = "ToolDrawer.IsOpen";
        public const string RecentColorsKey = "StyleInspector.RecentColors";
        public const string LastPresetKey = "Layout.LastPreset";

        public const double DefaultWidth = 320;
        public const double MinWidth = 280;
        public const double MaxWidth = 520;

        public const string StyleTab = "Style";
        public const string IconsTab = "Icons";
        public const string PublishTab = "Publish";
        public const string DefaultTab = StyleTab;

        public const int MaxRecentColors = 8;

        private static readonly string[] Tabs = { StyleTab, IconsTab, PublishTab };

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public StyleInspectorSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal StyleInspectorSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        #region Tool Drawer

        /// <summary>The drawer width, clamped to 280–520; 320 when missing or unreadable.</summary>
        public double LoadWidth()
        {
            var value = ReadDouble(WidthKey);
            return value == null ? DefaultWidth : System.Math.Clamp(value.Value, MinWidth, MaxWidth);
        }

        /// <summary>Saves the drawer width (clamped); NaN / infinity are ignored.</summary>
        public void SaveWidth(double width)
        {
            if (double.IsNaN(width) || double.IsInfinity(width)) return;
            Write(WidthKey, System.Math.Clamp(width, MinWidth, MaxWidth));
        }

        /// <summary>The last drawer tab (<c>Style</c>, <c>Icons</c> or <c>Publish</c>), case-insensitive on read.</summary>
        public string LoadLastTab()
        {
            if (Read(LastTabKey) is not string text) return DefaultTab;
            return Tabs.FirstOrDefault(t => string.Equals(t, text.Trim(), StringComparison.OrdinalIgnoreCase)) ?? DefaultTab;
        }

        /// <summary>Saves the last tab; unknown names are ignored.</summary>
        public void SaveLastTab(string? tab)
        {
            var known = Tabs.FirstOrDefault(t => string.Equals(t, tab?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (known != null) Write(LastTabKey, known);
        }

        /// <summary>Whether the drawer was open; false when missing or unreadable.</summary>
        public bool LoadIsOpen()
        {
            return Read(IsOpenKey) switch
            {
                bool b => b,
                string s when bool.TryParse(s.Trim(), out var parsed) => parsed,
                _ => false
            };
        }

        public void SaveIsOpen(bool isOpen) => Write(IsOpenKey, isOpen);

        #endregion

        #region Recent colours

        /// <summary>The recent colours (most recent first): valid hex values only, de-duplicated case-insensitively, at most 8.</summary>
        public IReadOnlyList<string> LoadRecentColors()
        {
            if (Read(RecentColorsKey) is not string text) return Array.Empty<string>();
            return Normalize(text.Split(';'));
        }

        /// <summary>Saves <paramref name="colors"/> (invalid values dropped, duplicates removed, at most 8).</summary>
        public void SaveRecentColors(IEnumerable<string?>? colors)
        {
            Write(RecentColorsKey, string.Join(";", Normalize(colors ?? Array.Empty<string?>())));
        }

        /// <summary>Moves <paramref name="color"/> to the front of the recent list; non-hex values are ignored.</summary>
        public IReadOnlyList<string> AddRecentColor(string? color)
        {
            var current = LoadRecentColors();
            if (!MermaidStyleValueValidator.IsHexColor(color?.Trim())) return current;
            var updated = Normalize(new[] { color }.Concat(current));
            Write(RecentColorsKey, string.Join(";", updated));
            return updated;
        }

        private static IReadOnlyList<string> Normalize(IEnumerable<string?> colors)
        {
            var result = new List<string>();
            foreach (var raw in colors)
            {
                var color = raw?.Trim();
                if (color == null || !MermaidStyleValueValidator.IsHexColor(color)) continue;
                if (result.Any(c => string.Equals(c, color, StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(color);
                if (result.Count == MaxRecentColors) break;
            }
            return result;
        }

        #endregion

        #region Layout

        /// <summary>The last applied layout preset id (canonical case); null when empty or unknown.</summary>
        public string? LoadLastPreset()
        {
            if (Read(LastPresetKey) is not string text) return null;
            return MermaidLayoutPresetService.Find(text)?.Id;
        }

        /// <summary>Saves a preset id (unknown ids are ignored); null or empty clears it.</summary>
        public void SaveLastPreset(string? presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId))
            {
                Write(LastPresetKey, string.Empty);
                return;
            }
            var preset = MermaidLayoutPresetService.Find(presetId);
            if (preset != null) Write(LastPresetKey, preset.Id);
        }

        #endregion

        #region Store

        private double? ReadDouble(string key)
        {
            var value = Read(key) switch
            {
                double d => d,
                float f => f,
                int i => i,
                long l => l,
                decimal m => (double)m,
                string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => (double?)null
            };
            return value == null || double.IsNaN(value.Value) || double.IsInfinity(value.Value) ? null : value;
        }

        private object? Read(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
                return null;
            }
        }

        private void Write(string key, object value)
        {
            if (_store == null) return;
            try
            {
                _store.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.Message}");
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
                System.Diagnostics.Debug.WriteLine($"Style inspector settings unavailable: {ex.Message}");
                return null;
            }
        }

        #endregion
    }
}
