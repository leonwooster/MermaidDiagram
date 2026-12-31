using System;
using System.IO;
using System.Threading.Tasks;
using MermaidDiagramApp.Services.Logging;
using SkiaSharp;
using Svg.Skia;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Rasterizes SVG content to PNG bytes using Svg.Skia / SkiaSharp.
/// Composes <see cref="IExportService.AddBackgroundToSvg"/> for background insertion.
/// </summary>
public class DiagramExportService : IDiagramExportService
{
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
                    canvas.Clear(ParseColor(backgroundColor));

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

    private static SKColor ParseColor(string color)
    {
        return SKColor.TryParse(color, out var parsed) ? parsed : SKColor.Parse(ExportService.DefaultBackgroundColor);
    }
}
