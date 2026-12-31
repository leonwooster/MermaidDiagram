using System;
using System.Collections.Generic;
using System.Globalization;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Remembers the last export format (what the toolbar Export button repeats) and the last PNG
/// scale (<c>Export.LastFormat</c>, <c>Export.PngScale</c> in <c>Data\settings.json</c>).
/// </summary>
public sealed class ExportSettingsService
{
    public const string LastFormatKey = "Export.LastFormat";
    public const string PngScaleKey = "Export.PngScale";

    private readonly IKeyValueStore? _store;

    public ExportSettingsService()
        : this(TryGetDefaultStore())
    {
    }

    internal ExportSettingsService(IKeyValueStore? store)
    {
        _store = store;
    }

    /// <summary>Last used format; PDF on first use.</summary>
    public ExportFormat LoadLastFormat()
    {
        try
        {
            if (_store != null && _store.TryGetValue(LastFormatKey, out var value)
                && ExportFormats.TryParse(value as string, out var format))
            {
                return format;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read last export format: {ex.Message}");
        }
        return ExportFormat.Pdf;
    }

    /// <summary>Last PNG scale (clamped); 2x on first use.</summary>
    public float LoadPngScale()
    {
        try
        {
            if (_store != null && _store.TryGetValue(PngScaleKey, out var value) && value != null)
            {
                double raw = value switch
                {
                    double d => d,
                    float f => f,
                    long or int => Convert.ToDouble(value, CultureInfo.InvariantCulture),
                    string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
                    _ => double.NaN
                };
                if (double.IsFinite(raw) && raw > 0) return DocumentExportService.ClampPngScale((float)raw);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read PNG scale: {ex.Message}");
        }
        return DocumentExportService.DefaultPngScale;
    }

    public void Save(ExportFormat format, float? pngScale = null)
    {
        if (_store == null) return;
        try
        {
            var values = new List<KeyValuePair<string, object>>
            {
                new(LastFormatKey, ExportFormats.ToStoredValue(format))
            };
            if (pngScale.HasValue)
            {
                values.Add(new(PngScaleKey, (double)DocumentExportService.ClampPngScale(pngScale.Value)));
            }
            _store.SetMany(values);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save export settings: {ex.Message}");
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
            System.Diagnostics.Debug.WriteLine($"Export settings unavailable: {ex.Message}");
            return null;
        }
    }
}
