using System;
using System.Collections.Generic;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>Preview zoom factor and editor font size restored on the next launch.</summary>
    public sealed record EditorViewSettings(double PreviewZoom, double EditorFontSize)
    {
        public static EditorViewSettings Default { get; } =
            new(EditorViewSettingsService.DefaultPreviewZoom, EditorViewSettingsService.DefaultEditorFontSize);
    }

    /// <summary>
    /// Saves and restores the preview zoom (<c>View.PreviewZoom</c>) and editor font size
    /// (<c>View.EditorFontSize</c>) in <c>Data\settings.json</c>, plus the zoom step helpers used by
    /// Ctrl+= / Ctrl+- / Ctrl+0 and Ctrl+wheel. Same pattern as <see cref="ViewLayoutSettingsService"/>:
    /// never throws, each value is validated on its own, ints read back as double are fine.
    /// </summary>
    public sealed class EditorViewSettingsService
    {
        public const string PreviewZoomKey = "View.PreviewZoom";
        public const string EditorFontSizeKey = "View.EditorFontSize";

        public const double DefaultPreviewZoom = 1.0;
        public const double MinPreviewZoom = 0.5;
        public const double MaxPreviewZoom = 3.0;
        public const double PreviewZoomStep = 0.1;

        public const double DefaultEditorFontSize = 14;
        public const double MinEditorFontSize = 8;
        public const double MaxEditorFontSize = 36;
        public const double EditorFontSizeStep = 1;

        private readonly IKeyValueStore? _store;

        public EditorViewSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        internal EditorViewSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public EditorViewSettings Load()
        {
            if (_store == null) return EditorViewSettings.Default;
            return new EditorViewSettings(
                TryReadDouble(PreviewZoomKey, out var zoom) ? ClampPreviewZoom(zoom) : DefaultPreviewZoom,
                TryReadDouble(EditorFontSizeKey, out var size) ? ClampEditorFontSize(size) : DefaultEditorFontSize);
        }

        /// <summary>Writes both values in one store write (unchanged values are not rewritten by the store).</summary>
        public void Save(EditorViewSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (_store == null) return;
            try
            {
                _store.SetMany(new[]
                {
                    new KeyValuePair<string, object>(PreviewZoomKey, ClampPreviewZoom(settings.PreviewZoom)),
                    new KeyValuePair<string, object>(EditorFontSizeKey, ClampEditorFontSize(settings.EditorFontSize))
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save editor view settings: {ex.Message}");
            }
        }

        /// <summary>Clamps to 0.5–3.0 and rounds to 2 decimals; NaN/Infinity become 1.0.</summary>
        public static double ClampPreviewZoom(double zoom)
        {
            if (!double.IsFinite(zoom) || zoom <= 0) return DefaultPreviewZoom;
            return System.Math.Round(System.Math.Clamp(zoom, MinPreviewZoom, MaxPreviewZoom), 2);
        }

        /// <summary>Clamps to 8–36 and rounds to 1 decimal; NaN/Infinity become 14.</summary>
        public static double ClampEditorFontSize(double size)
        {
            if (!double.IsFinite(size) || size <= 0) return DefaultEditorFontSize;
            return System.Math.Round(System.Math.Clamp(size, MinEditorFontSize, MaxEditorFontSize), 1);
        }

        /// <summary>Next preview zoom for a step direction (+1 in, -1 out, 0 reset), snapped to the 0.1 grid.</summary>
        public static double StepPreviewZoom(double current, int direction)
        {
            if (direction == 0) return DefaultPreviewZoom;
            var snapped = System.Math.Round(ClampPreviewZoom(current) / PreviewZoomStep) * PreviewZoomStep;
            return ClampPreviewZoom(snapped + System.Math.Sign(direction) * PreviewZoomStep);
        }

        /// <summary>Next editor font size for a step direction (+1 bigger, -1 smaller, 0 reset).</summary>
        public static double StepEditorFontSize(double current, int direction)
        {
            if (direction == 0) return DefaultEditorFontSize;
            var rounded = System.Math.Round(ClampEditorFontSize(current));
            return ClampEditorFontSize(rounded + System.Math.Sign(direction) * EditorFontSizeStep);
        }

        /// <summary>
        /// The editor is zoomed through TextControlBox.ZoomFactor (percent of the base font size),
        /// so Ctrl+wheel inside the editor and our shortcuts share one value.
        /// </summary>
        public static int FontSizeToZoomPercent(double fontSize, double baseFontSize = DefaultEditorFontSize)
        {
            if (!double.IsFinite(baseFontSize) || baseFontSize <= 0) baseFontSize = DefaultEditorFontSize;
            return (int)System.Math.Round(ClampEditorFontSize(fontSize) / baseFontSize * 100);
        }

        public static double ZoomPercentToFontSize(double zoomPercent, double baseFontSize = DefaultEditorFontSize)
        {
            if (!double.IsFinite(baseFontSize) || baseFontSize <= 0) baseFontSize = DefaultEditorFontSize;
            if (!double.IsFinite(zoomPercent) || zoomPercent <= 0) return DefaultEditorFontSize;
            return ClampEditorFontSize(baseFontSize * zoomPercent / 100.0);
        }

        /// <summary>Status text such as "Preview zoom 120%".</summary>
        public static string FormatPercent(double factor) =>
            string.Create(CultureInfo.InvariantCulture, $"{System.Math.Round(factor * 100):0}%");

        private bool TryReadDouble(string key, out double result)
        {
            result = 0;
            try
            {
                if (!_store!.TryGetValue(key, out var value) || value == null) return false;
                switch (value)
                {
                    case double d: result = d; break;
                    case float f: result = f; break;
                    case long or int or short or decimal: result = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
                    case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed): result = parsed; break;
                    default: return false;
                }
                return double.IsFinite(result) && result > 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read setting {key}: {ex.Message}");
                return false;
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
                System.Diagnostics.Debug.WriteLine($"Editor view settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
