using System;
using System.Collections.Generic;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>High-DPI copy options (Edit &gt; Copy Diagram Image, <c>Ctrl+Shift+C</c>).</summary>
    /// <param name="Scale">PNG scale, 1–4 (<see cref="DiagramClipboardHelper.MinCopyScale"/>..<see cref="DiagramClipboardHelper.MaxCopyScale"/>).</param>
    /// <param name="Transparent">PNG without a background.</param>
    /// <param name="Format">PNG image or SVG markup.</param>
    public sealed record DiagramCopySettings(float Scale, bool Transparent, DiagramClipboardFormat Format)
    {
        public static DiagramCopySettings Default { get; } = new(
            DiagramCopySettingsService.DefaultScale,
            DiagramCopySettingsService.DefaultTransparent,
            DiagramCopySettingsService.DefaultFormat);
    }

    /// <summary>
    /// Remembers the high-DPI copy options (<c>Copy.Scale</c>, <c>Copy.Transparent</c>,
    /// <c>Copy.Format</c>) in the key/value settings store. Same pattern as
    /// <see cref="InspectorSettingsService"/>: readers are lenient (numbers as double/long/int or
    /// numeric text, clamped; formats by name), wrong types give the default, nothing throws.
    /// </summary>
    public sealed class DiagramCopySettingsService
    {
        public const string ScaleKey = "Copy.Scale";
        public const string TransparentKey = "Copy.Transparent";
        public const string FormatKey = "Copy.Format";

        public const float DefaultScale = DiagramClipboardHelper.PngCopyScale;
        public const bool DefaultTransparent = false;
        public const DiagramClipboardFormat DefaultFormat = DiagramClipboardFormat.Png;

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public DiagramCopySettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal DiagramCopySettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        public DiagramCopySettings Load()
        {
            if (_store == null) return DiagramCopySettings.Default;
            return new DiagramCopySettings(
                ReadScale(TryRead(ScaleKey)),
                ReadStrictBool(TryRead(TransparentKey), DefaultTransparent),
                ReadFormat(TryRead(FormatKey)));
        }

        public void Save(DiagramCopySettings settings)
        {
            if (_store == null || settings == null) return;
            try
            {
                _store.SetMany(new[]
                {
                    new KeyValuePair<string, object>(ScaleKey, (double)DiagramClipboardHelper.ClampCopyScale(settings.Scale)),
                    new KeyValuePair<string, object>(TransparentKey, settings.Transparent),
                    new KeyValuePair<string, object>(FormatKey, settings.Format == DiagramClipboardFormat.Svg ? "Svg" : "Png")
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save copy settings: {ex.Message}");
            }
        }

        /// <summary>
        /// double/float/long/int or numeric text (invariant), clamped to 1–4; anything else (bool,
        /// junk text, NaN, ≤ 0) gives <see cref="DefaultScale"/>.
        /// </summary>
        internal static float ReadScale(object? value)
        {
            double number;
            switch (value)
            {
                case double d: number = d; break;
                case float f: number = f; break;
                case long or int or short or decimal: number = Convert.ToDouble(value, CultureInfo.InvariantCulture); break;
                case string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed): number = parsed; break;
                default: return DefaultScale;
            }
            if (!double.IsFinite(number) || number <= 0) return DefaultScale;
            return DiagramClipboardHelper.ClampCopyScale((float)number);
        }

        /// <summary>"Png" / "Svg" (any case); anything else gives <see cref="DefaultFormat"/>.</summary>
        internal static DiagramClipboardFormat ReadFormat(object? value) => value is string s
            && string.Equals(s.Trim(), "Svg", StringComparison.OrdinalIgnoreCase)
                ? DiagramClipboardFormat.Svg
                : DefaultFormat;

        /// <summary>bool or "true"/"false" text (any case); anything else (numbers, junk) gives <paramref name="fallback"/>.</summary>
        internal static bool ReadStrictBool(object? value, bool fallback) => value switch
        {
            bool b => b,
            string s when bool.TryParse(s.Trim(), out var parsed) => parsed,
            _ => fallback
        };

        private object? TryRead(string key)
        {
            try
            {
                return _store != null && _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
                return null;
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
                System.Diagnostics.Debug.WriteLine($"Copy settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
