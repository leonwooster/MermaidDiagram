using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Copies a single rendered diagram to the clipboard, either as a crisp 2x PNG (rasterized from
/// the vector SVG) or as SVG markup. Validation, sanitization, the raster size and the status
/// messages are pure so they can be tested without WinUI / WebView2; the clipboard and the
/// rasterizer are injected.
/// </summary>
public sealed class DiagramClipboardHelper
{
    /// <summary>PNG copies are rendered at twice the diagram's CSS size (sharp on high-DPI screens and in documents).</summary>
    public const float PngCopyScale = 2.0f;

    /// <summary>Clipboard PNGs get an opaque white background so they paste cleanly into documents and chats.</summary>
    public const string PngBackgroundColor = "#ffffff";

    /// <summary>SVG markup larger than this is refused (it would only freeze the clipboard / target app).</summary>
    public const int MaxSvgLength = 20 * 1024 * 1024;

    public const string PngCopiedMessage = "Diagram copied as PNG";
    public const string SvgCopiedMessage = "Diagram copied as SVG";
    public const string PngFailedMessage = "Failed to copy the diagram as PNG";
    public const string SvgFailedMessage = "Failed to copy the diagram as SVG";
    public const string NoDiagramMessage = "No rendered diagram to copy";

    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    private static readonly Regex SvgRootTag = new(@"<svg\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ScriptElement = new(@"<script\b[^>]*>[\s\S]*?</script\s*>|<script\b[^>]*/>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EventHandlerAttribute = new(@"\s+on[a-z]+\s*=\s*(""[^""]*""|'[^']*')", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IClipboardService _clipboardService;
    private readonly Func<string, float, string, Task<byte[]>> _rasterize;
    private readonly ILogger? _logger;

    /// <param name="clipboardService">Windows clipboard access.</param>
    /// <param name="rasterize">Vector rasterizer (svg, scale, background colour) → PNG bytes, e.g. <see cref="IDiagramExportService.RasterizeSvgToPngAsync(string, float, string)"/>.</param>
    /// <param name="logger">Optional logger for failures.</param>
    public DiagramClipboardHelper(IClipboardService clipboardService, Func<string, float, string, Task<byte[]>> rasterize, ILogger? logger = null)
    {
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _rasterize = rasterize ?? throw new ArgumentNullException(nameof(rasterize));
        _logger = logger;
    }

    /// <summary>
    /// True when <paramref name="svg"/> looks like a complete SVG document: an &lt;svg&gt; root
    /// (optionally after an XML declaration / comments / doctype), a closing &lt;/svg&gt;, and
    /// within <see cref="MaxSvgLength"/>.
    /// </summary>
    public static bool IsValidSvg(string? svg)
    {
        if (string.IsNullOrWhiteSpace(svg) || svg.Length > MaxSvgLength) return false;

        var trimmed = svg.Trim();
        var rootStart = trimmed.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (rootStart < 0) return false;

        // Only a prolog (declaration, comments, doctype, whitespace) may precede the root
        var prolog = trimmed.Substring(0, rootStart);
        var strippedProlog = Regex.Replace(prolog, @"<\?xml[\s\S]*?\?>|<!--[\s\S]*?-->|<!DOCTYPE[^>]*>", string.Empty, RegexOptions.IgnoreCase);
        if (strippedProlog.Trim().Length > 0) return false;

        // "<svg" must be the tag name itself, not e.g. "<svgfoo"
        var afterName = rootStart + 4;
        if (afterName >= trimmed.Length) return false;
        var next = trimmed[afterName];
        if (!(char.IsWhiteSpace(next) || next == '>' || next == '/')) return false;

        return trimmed.EndsWith("</svg>", StringComparison.OrdinalIgnoreCase)
               || trimmed.EndsWith("/>", StringComparison.Ordinal) && trimmed.IndexOf('>', rootStart) == trimmed.Length - 1;
    }

    /// <summary>
    /// Returns clipboard-safe SVG markup: trimmed, without &lt;script&gt; elements or inline
    /// event handlers, and with the SVG namespace on the root so the markup opens on its own
    /// (browsers, Inkscape, Figma, Office). Returns null when the input is not a valid SVG.
    /// </summary>
    public static string? SanitizeSvg(string? svg)
    {
        if (!IsValidSvg(svg)) return null;

        var result = svg!.Trim();
        result = ScriptElement.Replace(result, string.Empty);
        result = EventHandlerAttribute.Replace(result, string.Empty);

        var root = SvgRootTag.Match(result);
        if (root.Success && root.Value.IndexOf("xmlns=", StringComparison.Ordinal) < 0)
        {
            var insertAt = root.Index + 4; // after "<svg"
            result = result.Insert(insertAt, $" xmlns=\"{SvgNamespace}\"");
        }

        return IsValidSvg(result) ? result : null;
    }

    /// <summary>
    /// Pixel size of the clipboard PNG for an SVG of the given CSS size at <paramref name="scale"/>
    /// (2x by default), rounded up and limited to the export maximum. The scale actually used is
    /// returned too (it drops below the requested one only for huge diagrams).
    /// </summary>
    public static (int Width, int Height, float EffectiveScale) CalculatePngSize(double width, double height, float scale = PngCopyScale) =>
        DocumentExportService.GetPngPixelSize(width, height, scale);

    /// <summary>
    /// Pixel size of the clipboard PNG for <paramref name="svg"/> from its viewBox / width / height;
    /// null when the SVG declares no usable size (the rasterizer then measures the drawing itself).
    /// </summary>
    public static (int Width, int Height, float EffectiveScale)? CalculatePngSize(string? svg, float scale = PngCopyScale)
    {
        if (!DocumentExportService.TryGetSvgSize(svg, out var width, out var height)) return null;
        return CalculatePngSize(width, height, scale);
    }

    /// <summary>Status bar text after a copy (format is "PNG" or "SVG").</summary>
    public static string GetStatusMessage(DiagramClipboardFormat format, bool success) => format switch
    {
        DiagramClipboardFormat.Png => success ? PngCopiedMessage : PngFailedMessage,
        _ => success ? SvgCopiedMessage : SvgFailedMessage
    };

    /// <summary>
    /// Rasterizes the diagram at <see cref="PngCopyScale"/> on a white background and places the
    /// PNG on the clipboard. Returns the status message to show; never throws.
    /// </summary>
    public async Task<DiagramClipboardResult> CopyPngAsync(string? svg)
    {
        var clean = SanitizeSvg(svg);
        if (clean == null) return new DiagramClipboardResult(false, NoDiagramMessage);

        try
        {
            var png = await _rasterize(clean, PngCopyScale, PngBackgroundColor).ConfigureAwait(true);
            if (png == null || png.Length == 0)
            {
                return new DiagramClipboardResult(false, PngFailedMessage);
            }

            var copied = await _clipboardService.CopyPngToClipboardAsync(png).ConfigureAwait(true);
            return new DiagramClipboardResult(copied, GetStatusMessage(DiagramClipboardFormat.Png, copied));
        }
        catch (Exception ex)
        {
            _logger?.LogError($"Copy diagram as PNG failed: {ex.Message}", ex);
            return new DiagramClipboardResult(false, PngFailedMessage);
        }
    }

    /// <summary>
    /// Places the sanitized SVG markup on the clipboard as text. Returns the status message to
    /// show; never throws.
    /// </summary>
    public async Task<DiagramClipboardResult> CopySvgAsync(string? svg)
    {
        var clean = SanitizeSvg(svg);
        if (clean == null) return new DiagramClipboardResult(false, NoDiagramMessage);

        try
        {
            var copied = await _clipboardService.CopyTextToClipboardAsync(clean).ConfigureAwait(true);
            return new DiagramClipboardResult(copied, GetStatusMessage(DiagramClipboardFormat.Svg, copied));
        }
        catch (Exception ex)
        {
            _logger?.LogError($"Copy diagram as SVG failed: {ex.Message}", ex);
            return new DiagramClipboardResult(false, SvgFailedMessage);
        }
    }
}

/// <summary>Clipboard formats offered by the diagram hover toolbar and the Edit menu.</summary>
public enum DiagramClipboardFormat
{
    Png,
    Svg
}

/// <summary>Outcome of a diagram copy: whether the clipboard was set, and the status text to show.</summary>
public sealed record DiagramClipboardResult(bool Success, string Message);
