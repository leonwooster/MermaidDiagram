using System.Threading.Tasks;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Handles exporting individual diagram SVGs to PNG files.
/// </summary>
public interface IDiagramExportService
{
    /// <summary>
    /// Rasterizes SVG content to PNG bytes at the given scale.
    /// </summary>
    /// <param name="svgContent">The SVG markup to rasterize.</param>
    /// <param name="scale">The scale factor (e.g., 2.0 for 2x size).</param>
    /// <returns>PNG image bytes, or an empty array if the SVG is invalid.</returns>
    Task<byte[]> RasterizeSvgToPngAsync(string svgContent, float scale = 2.0f);

    /// <summary>
    /// Rasterizes SVG content to PNG bytes at the given scale on a <paramref name="backgroundColor"/>
    /// background (vector-scaled, so 2x/3x output stays crisp). Output size is the SVG size
    /// times the scale, limited by <c>DocumentExportService.MaxPngDimension</c>.
    /// Pass <see cref="DiagramExportService.TransparentBackground"/> (<c>"transparent"</c>) for a PNG
    /// with an alpha channel: no background is painted and the root SVG background style is removed.
    /// </summary>
    Task<byte[]> RasterizeSvgToPngAsync(string svgContent, float scale, string backgroundColor);
}
