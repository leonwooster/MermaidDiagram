using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MermaidDiagramApp.Services.Logging;
using SkiaSharp;
using Svg.Skia;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Rasterizes SVG content to PNG bytes using Svg.Skia / SkiaSharp.
/// Composes <see cref="IExportService.AddBackgroundToSvg"/> for background insertion; the
/// <see cref="TransparentBackground"/> colour keeps the PNG's alpha instead (v1.6).
/// </summary>
public class DiagramExportService : IDiagramExportService
{
    /// <summary>
    /// Pass as the background colour to get a PNG with a transparent background: no background
    /// rect is added, the root <c>&lt;svg style&gt;</c> background is removed and the canvas is cleared
    /// to transparent.
    /// </summary>
    public const string TransparentBackground = "transparent";

    private static readonly Regex SvgRootTag = new(@"<svg\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StyleAttribute = new(@"(\sstyle\s*=\s*)(""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BackgroundDeclaration = new(@"(^|;)\s*background(-color)?\s*:[^;]*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IExportService _exportService;
    private readonly ILogger _logger;

    public DiagramExportService(IExportService exportService, ILogger logger)
    {
        _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task<byte[]> RasterizeSvgToPngAsync(string svgContent, float scale = 2.0f) =>
        RasterizeCoreAsync(svgContent, scale, ExportService.DefaultBackgroundColor, svg => _exportService.AddBackgroundToSvg(svg));

    /// <inheritdoc />
    public Task<byte[]> RasterizeSvgToPngAsync(string svgContent, float scale, string backgroundColor)
    {
        if (IsTransparent(backgroundColor))
        {
            return RasterizeCoreAsync(svgContent, scale, TransparentBackground, StripRootBackgroundStyle);
        }

        var color = string.IsNullOrWhiteSpace(backgroundColor) ? ExportService.DefaultBackgroundColor : backgroundColor;
        return RasterizeCoreAsync(svgContent, scale, color, svg => _exportService.AddBackgroundToSvg(svg, color));
    }

    private Task<byte[]> RasterizeCoreAsync(string svgContent, float scale, string backgroundColor, Func<string, string> addBackground)
    {
        if (string.IsNullOrEmpty(svgContent))
        {
            return Task.FromResult(Array.Empty<byte>());
        }

        return Task.Run(() =>
        {
            try
            {
                var svgWithBackground = addBackground(svgContent);

                using var svg = new SKSvg();
                using var svgStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svgWithBackground));

                if (svg.Load(svgStream) is { } picture)
                {
                    // Vector scaling: the picture is drawn at the target resolution, not upscaled
                    var (width, height, effectiveScale) = Export.DocumentExportService.GetPngPixelSize(
                        picture.CullRect.Width, picture.CullRect.Height, scale);

                    using var bitmap = new SKBitmap(new SKImageInfo(width, height));
                    using var canvas = new SKCanvas(bitmap);
                    canvas.Clear(IsTransparent(backgroundColor) ? SKColors.Transparent : ParseColor(backgroundColor));

                    var matrix = SKMatrix.CreateScale(effectiveScale, effectiveScale);
                    if (picture.CullRect.Left != 0 || picture.CullRect.Top != 0)
                    {
                        matrix = matrix.PreConcat(SKMatrix.CreateTranslation(-picture.CullRect.Left, -picture.CullRect.Top));
                    }
                    canvas.DrawPicture(picture, ref matrix);
                    canvas.Flush();

                    using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                    return data.ToArray();
                }

                _logger.Log(LogLevel.Warning, "SVG could not be loaded for rasterization");
                return Array.Empty<byte>();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to rasterize SVG to PNG: {ex.Message}", ex);
                return Array.Empty<byte>();
            }
        });
    }

    /// <summary>True for <see cref="TransparentBackground"/> (any case, surrounding spaces ignored).</summary>
    public static bool IsTransparent(string? backgroundColor) =>
        string.Equals(backgroundColor?.Trim(), TransparentBackground, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Removes <c>background</c> / <c>background-color</c> declarations from the <c>style</c>
    /// attribute of the root <c>&lt;svg&gt;</c> tag only (Mermaid writes the theme background there).
    /// Nested elements are untouched; an emptied style attribute is dropped. Pure; null-safe.
    /// </summary>
    public static string StripRootBackgroundStyle(string svg)
    {
        if (string.IsNullOrEmpty(svg)) return svg ?? string.Empty;

        var root = SvgRootTag.Match(svg);
        if (!root.Success) return svg;

        var newTag = StyleAttribute.Replace(root.Value, match =>
        {
            var quote = match.Groups[3].Success ? '"' : '\'';
            var value = match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
            var cleaned = BackgroundDeclaration.Replace(value, string.Empty).Trim().Trim(';').Trim();
            return cleaned.Length == 0 ? string.Empty : $"{match.Groups[1].Value}{quote}{cleaned}{quote}";
        }, 1);

        return newTag == root.Value ? svg : svg.Substring(0, root.Index) + newTag + svg.Substring(root.Index + root.Length);
    }

    private static SKColor ParseColor(string color)
    {
        return SKColor.TryParse(color, out var parsed) ? parsed : SKColor.Parse(ExportService.DefaultBackgroundColor);
    }
}
