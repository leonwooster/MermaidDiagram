using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MermaidDiagramApp.Services.Logging;
using SkiaSharp;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Provides SVG background insertion, PNG scaling, and file-saving operations
/// for diagram export, extracted from MainWindow event handlers.
/// </summary>
public class ExportService : IExportService
{
    private readonly ILogger _logger;

    public ExportService(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Background used by <see cref="AddBackgroundToSvg(string)"/> (the dark preview colour).</summary>
    public const string DefaultBackgroundColor = "#222222";

    /// <inheritdoc />
    public string AddBackgroundToSvg(string svgContent) => AddBackgroundToSvg(svgContent, DefaultBackgroundColor);

    /// <inheritdoc />
    public string AddBackgroundToSvg(string svgContent, string backgroundColor)
    {
        if (string.IsNullOrWhiteSpace(backgroundColor) || backgroundColor.IndexOfAny(new[] { '"', '<', '>', '&' }) >= 0)
        {
            backgroundColor = DefaultBackgroundColor;
        }

        if (string.IsNullOrEmpty(svgContent))
        {
            return svgContent ?? string.Empty;
        }

        try
        {
            // Insert a background rectangle right after the opening <svg> tag
            var svgTagEndIndex = svgContent.IndexOf('>');
            if (svgTagEndIndex > 0)
            {
                // Extract width and height if available, otherwise use large default values
                var widthMatch = Regex.Match(svgContent, @"width=""([^""]+)""");
                var heightMatch = Regex.Match(svgContent, @"height=""([^""]+)""");

                string width = widthMatch.Success ? widthMatch.Groups[1].Value.Replace("px", "") : "1200";
                string height = heightMatch.Success ? heightMatch.Groups[1].Value.Replace("px", "") : "800";

                // Mermaid SVGs use width="100%" plus a viewBox that may start at negative
                // coordinates: cover exactly the viewBox when there is one
                string x = "0", y = "0";
                var viewBoxMatch = Regex.Match(svgContent.Substring(0, svgTagEndIndex), @"viewBox=""\s*([-\d.eE]+)[\s,]+([-\d.eE]+)[\s,]+([\d.eE]+)[\s,]+([\d.eE]+)\s*""");
                if (viewBoxMatch.Success)
                {
                    x = viewBoxMatch.Groups[1].Value;
                    y = viewBoxMatch.Groups[2].Value;
                    width = viewBoxMatch.Groups[3].Value;
                    height = viewBoxMatch.Groups[4].Value;
                }

                // Create a background rectangle
                var backgroundRect = $"<rect x=\"{x}\" y=\"{y}\" width=\"{width}\" height=\"{height}\" fill=\"{backgroundColor}\"/>";

                // Insert the background right after the opening <svg> tag
                return svgContent.Insert(svgTagEndIndex + 1, backgroundRect);
            }

            return svgContent;
        }
        catch (Exception ex)
        {
            _logger.LogError($"Failed to add background to SVG: {ex.Message}", ex);
            return svgContent;
        }
    }


    /// <inheritdoc />
    public Task<byte[]> ScaleImageAsync(byte[] pngData, float scale)
    {
        if (pngData == null || pngData.Length == 0)
        {
            return Task.FromResult(Array.Empty<byte>());
        }

        if (System.Math.Abs(scale - 1.0f) < 0.01f)
        {
            // No scaling needed
            return Task.FromResult(pngData);
        }

        return Task.Run(() =>
        {
            try
            {
                using var originalBitmap = SKBitmap.Decode(pngData);
                if (originalBitmap == null)
                {
                    _logger.LogError("Failed to decode PNG data for scaling");
                    return pngData;
                }

                var newWidth = (int)(originalBitmap.Width * scale);
                var newHeight = (int)(originalBitmap.Height * scale);

                using var scaledBitmap = originalBitmap.Resize(new SKImageInfo(newWidth, newHeight), SKFilterQuality.High);
                if (scaledBitmap == null)
                {
                    _logger.LogError("Failed to resize bitmap");
                    return pngData;
                }

                using var data = scaledBitmap.Encode(SKEncodedImageFormat.Png, 100);
                return data.ToArray();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to scale image: {ex.Message}", ex);
                return pngData;
            }
        });
    }

    /// <inheritdoc />
    public async Task SaveSvgAsync(string filePath, string svgContent)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            throw new ArgumentException("File path cannot be null or empty", nameof(filePath));
        }

        await File.WriteAllTextAsync(filePath, svgContent ?? string.Empty);
        _logger.Log(LogLevel.Information, $"SVG saved to {filePath}");
    }

    /// <inheritdoc />
    public async Task SavePngAsync(string filePath, byte[] pngData)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            throw new ArgumentException("File path cannot be null or empty", nameof(filePath));
        }

        await File.WriteAllBytesAsync(filePath, pngData ?? Array.Empty<byte>());
        _logger.Log(LogLevel.Information, $"PNG saved to {filePath}");
    }
}
