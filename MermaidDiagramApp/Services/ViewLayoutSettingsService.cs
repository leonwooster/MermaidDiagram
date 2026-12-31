using System;
using System.Collections.Generic;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The view layout restored on the next launch: whether the outline rail is open, which
    /// panels are shown (Split / Editor Only / Preview Only), and the editor's share of the width
    /// in Split view, and whether the editor and preview scroll together.
    /// </summary>
    public sealed record ViewLayoutSettings(
        bool IsOutlineOpen,
        PanelLayoutMode PanelMode,
        double SplitEditorRatio,
        bool IsSyncScrollEnabled = true)
    {
        /// <summary>Editor share of the split width, matching the 3*/7* columns in MainWindow.xaml.</summary>
        public const double DefaultSplitEditorRatio = 0.3;

        /// <summary>First-launch layout: outline closed, Split view, 30/70 split, synchronized scrolling on.</summary>
        public static ViewLayoutSettings Default { get; } =
            new(false, PanelLayoutMode.Split, DefaultSplitEditorRatio);
    }

    /// <summary>
    /// Saves and restores the Outline toggle and the editor/preview panel layout toggle
    /// (plus the Split view ratio and the synchronized scrolling toggle) in the app's key/value settings store
    /// (<c>settings.json</c> under <see cref="AppEnvironment.LocalDataPath"/>).
    /// Never throws: missing, invalid or unreadable values fall back to
    /// <see cref="ViewLayoutSettings.Default"/> one setting at a time.
    /// </summary>
    public sealed class ViewLayoutSettingsService
    {
        public const string OutlineOpenKey = "ViewLayout.OutlineOpen";
        public const string PanelModeKey = "ViewLayout.PanelMode";
        public const string SplitEditorRatioKey = "ViewLayout.SplitEditorRatio";
        public const string SyncScrollEnabledKey = "ViewLayout.SyncScrollEnabled";

        /// <summary>Saved ratios are clamped so neither panel can be restored (nearly) invisible.</summary>
        public const double MinSplitEditorRatio = 0.1;
        public const double MaxSplitEditorRatio = 0.9;

        /// <summary>Star total used when turning a ratio back into column widths (0.3 → 3* / 7*).</summary>
        private const double SplitStarTotal = 10;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public ViewLayoutSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>
        /// Uses an explicit store (tests pass an isolated one so the real settings file is never
        /// touched). A null store keeps everything in memory only.
        /// </summary>
        internal ViewLayoutSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        /// <summary>
        /// Reads the saved layout. Each value is validated on its own, so one bad value does not
        /// reset the others.
        /// </summary>
        public ViewLayoutSettings Load()
        {
            var defaults = ViewLayoutSettings.Default;
            if (_store == null) return defaults;

            return new ViewLayoutSettings(
                TryRead(OutlineOpenKey, out var outline) && TryParseBool(outline, out var isOpen)
                    ? isOpen
                    : defaults.IsOutlineOpen,
                TryRead(PanelModeKey, out var mode) && TryParseMode(mode, out var panelMode)
                    ? panelMode
                    : defaults.PanelMode,
                TryRead(SplitEditorRatioKey, out var ratio) && TryParseRatio(ratio, out var splitRatio)
                    ? splitRatio
                    : defaults.SplitEditorRatio,
                TryRead(SyncScrollEnabledKey, out var syncScroll) && TryParseBool(syncScroll, out var isSyncScroll)
                    ? isSyncScroll
                    : defaults.IsSyncScrollEnabled);
        }

        /// <summary>
        /// Persists the outline toggle, panel mode and split ratio in one write. Values that did not
        /// change are not rewritten. <see cref="ViewLayoutSettings.IsSyncScrollEnabled"/> is not
        /// written here (it is saved as soon as it is toggled, by <see cref="SaveSyncScrollEnabled"/>),
        /// so a layout snapshot taken on close can never overwrite it.
        /// </summary>
        public void Save(ViewLayoutSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (_store == null) return;

            try
            {
                _store.SetMany(new[]
                {
                    new KeyValuePair<string, object>(OutlineOpenKey, settings.IsOutlineOpen),
                    new KeyValuePair<string, object>(PanelModeKey, ToStoredMode(settings.PanelMode)),
                    new KeyValuePair<string, object>(SplitEditorRatioKey, NormalizeRatio(settings.SplitEditorRatio))
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save view layout: {ex.Message}");
            }
        }

        /// <summary>Persists the synchronized scrolling toggle on its own.</summary>
        public void SaveSyncScrollEnabled(bool enabled)
        {
            if (_store == null) return;

            try
            {
                _store.Set(SyncScrollEnabledKey, enabled);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save synchronized scrolling setting: {ex.Message}");
            }
        }

        /// <summary>Snapshot of the current outline toggle and panel layout state.</summary>
        public static ViewLayoutSettings Capture(bool isOutlineOpen, PanelLayoutState panelLayout, bool isSyncScrollEnabled = true)
        {
            if (panelLayout == null) throw new ArgumentNullException(nameof(panelLayout));

            var ratio = GetEditorRatio(panelLayout.SplitEditorWidth, panelLayout.SplitPreviewWidth)
                ?? ViewLayoutSettings.DefaultSplitEditorRatio;
            return new ViewLayoutSettings(isOutlineOpen, panelLayout.Mode, ratio, isSyncScrollEnabled);
        }

        /// <summary>Applies the saved panel mode and split ratio to <paramref name="panelLayout"/>.</summary>
        public static void ApplyTo(ViewLayoutSettings settings, PanelLayoutState panelLayout)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (panelLayout == null) throw new ArgumentNullException(nameof(panelLayout));

            var (editor, preview) = GetSplitWidths(settings.SplitEditorRatio);
            panelLayout.Restore(settings.PanelMode, editor, preview);
        }

        /// <summary>
        /// Editor share of the total width, or null when the two widths can't be compared
        /// (Auto, mixed units, collapsed).
        /// </summary>
        public static double? GetEditorRatio(PanelWidth editorWidth, PanelWidth previewWidth)
        {
            if (editorWidth.Unit != previewWidth.Unit || editorWidth.Unit == PanelWidthUnit.Auto) return null;
            if (editorWidth.IsCollapsed || previewWidth.IsCollapsed) return null;

            var total = editorWidth.Value + previewWidth.Value;
            if (!double.IsFinite(total) || total <= 0) return null;

            return NormalizeRatio(editorWidth.Value / total);
        }

        /// <summary>Star column widths for a saved ratio, e.g. 0.3 → (3*, 7*).</summary>
        public static (PanelWidth Editor, PanelWidth Preview) GetSplitWidths(double editorRatio)
        {
            var ratio = NormalizeRatio(editorRatio);
            var editor = System.Math.Round(ratio * SplitStarTotal, 4);
            return (PanelWidth.Star(editor), PanelWidth.Star(System.Math.Round(SplitStarTotal - editor, 4)));
        }

        /// <summary>Clamps to the allowed range and rounds; NaN/Infinity become the default.</summary>
        public static double NormalizeRatio(double ratio)
        {
            if (!double.IsFinite(ratio)) return ViewLayoutSettings.DefaultSplitEditorRatio;
            return System.Math.Round(System.Math.Clamp(ratio, MinSplitEditorRatio, MaxSplitEditorRatio), 4);
        }

        private static string ToStoredMode(PanelLayoutMode mode) =>
            Enum.IsDefined(mode) ? mode.ToString() : PanelLayoutMode.Split.ToString();

        private bool TryRead(string key, out object? value)
        {
            try
            {
                return _store!.TryGetValue(key, out value) && value != null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read view layout setting {key}: {ex.Message}");
                value = null;
                return false;
            }
        }

        private static bool TryParseBool(object? value, out bool result)
        {
            switch (value)
            {
                case bool b:
                    result = b;
                    return true;
                case string s when bool.TryParse(s.Trim(), out var parsed):
                    result = parsed;
                    return true;
                default:
                    result = false;
                    return false;
            }
        }

        private static bool TryParseMode(object? value, out PanelLayoutMode mode)
        {
            // Only names are accepted: numeric strings ("1") would parse but are not what we write
            if (value is string s
                && !string.IsNullOrWhiteSpace(s)
                && !char.IsDigit(s.Trim()[0])
                && Enum.TryParse(s.Trim(), ignoreCase: true, out mode)
                && Enum.IsDefined(mode))
            {
                return true;
            }

            mode = PanelLayoutMode.Split;
            return false;
        }

        private static bool TryParseRatio(object? value, out double ratio)
        {
            double raw;
            switch (value)
            {
                case double d:
                    raw = d;
                    break;
                case float f:
                    raw = f;
                    break;
                case long or int:
                    raw = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    break;
                case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                    raw = parsed;
                    break;
                default:
                    ratio = ViewLayoutSettings.DefaultSplitEditorRatio;
                    return false;
            }

            if (!double.IsFinite(raw) || raw <= 0 || raw >= 1)
            {
                ratio = ViewLayoutSettings.DefaultSplitEditorRatio;
                return false;
            }

            ratio = NormalizeRatio(raw);
            return true;
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"View layout settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
