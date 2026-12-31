using System;
using System.Globalization;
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

    /// <summary>Smallest scale offered for high-DPI copies (Edit &gt; Copy Diagram Image options, v1.6).</summary>
    public const float MinCopyScale = 1.0f;

    /// <summary>Largest scale offered for high-DPI copies (v1.6).</summary>
    public const float MaxCopyScale = 4.0f;

    /// <summary>Longest edge of a high-DPI clipboard PNG; larger diagrams get a reduced scale.</summary>
    public const int MaxPixelEdge = 16384;

    /// <summary>Most pixels in a high-DPI clipboard PNG (64 MP, about 256 MB as RGBA); larger copies get a reduced scale.</summary>
    public const long MaxPixelCount = 64L * 1000 * 1000;

    /// <summary>Added to the status message when the requested scale had to be lowered.</summary>
    public const string ReducedScaleNote = "reduced to fit the size limit";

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

    /// <summary>Clamps a requested copy scale to <see cref="MinCopyScale"/>..<see cref="MaxCopyScale"/>; NaN/Infinity/≤0 give <see cref="PngCopyScale"/>.</summary>
    public static float ClampCopyScale(float scale)
    {
        if (!float.IsFinite(scale) || scale <= 0) return PngCopyScale;
        return System.Math.Clamp(scale, MinCopyScale, MaxCopyScale);
    }

    /// <summary>
    /// The scale actually used for a high-DPI copy of a <paramref name="width"/> × <paramref name="height"/>
    /// diagram: the clamped request, lowered when the PNG would exceed <see cref="MaxPixelEdge"/> on
    /// its longest edge or <see cref="MaxPixelCount"/> pixels in total. A lowered scale is rounded
    /// down to one decimal (so the status text "2.4x" is exact and still within the limits).
    /// Unknown / invalid sizes count as 1 × 1. Pure.
    /// </summary>
    public static float GetEffectiveCopyScale(double width, double height, float requestedScale)
    {
        if (!double.IsFinite(width) || width <= 0) width = 1;
        if (!double.IsFinite(height) || height <= 0) height = 1;
        double requested = ClampCopyScale(requestedScale);
        var scale = requested;

        var longest = System.Math.Max(width, height);
        if (longest * scale > MaxPixelEdge)
        {
            scale = MaxPixelEdge / longest;
        }

        if (width * height * scale * scale > MaxPixelCount)
        {
            scale = System.Math.Sqrt(MaxPixelCount / (width * height));
        }

        if (scale < requested)
        {
            var rounded = System.Math.Floor(scale * 10) / 10;
            scale = rounded > 0 ? rounded : scale;
        }
        return (float)scale;
    }

    /// <summary>
    /// <see cref="GetEffectiveCopyScale(double, double, float)"/> for <paramref name="svg"/>'s viewBox /
    /// width / height; the clamped request when the SVG declares no usable size.
    /// </summary>
    public static float GetEffectiveCopyScale(string? svg, float requestedScale) =>
        DocumentExportService.TryGetSvgSize(svg, out var width, out var height)
            ? GetEffectiveCopyScale(width, height, requestedScale)
            : ClampCopyScale(requestedScale);

    /// <summary>
    /// Status text after a high-DPI PNG copy: "Diagram copied as PNG (3x, transparent)", or with a
    /// lowered scale "Diagram copied as PNG (2.4x: reduced to fit the size limit)".
    /// </summary>
    public static string GetScaledStatusMessage(float requestedScale, float effectiveScale, bool transparent)
    {
        var requested = ClampCopyScale(requestedScale);
        var effective = float.IsFinite(effectiveScale) && effectiveScale > 0 ? effectiveScale : requested;
        var reduced = effective < requested - 0.001f;

        var detail = FormatScale(reduced ? effective : requested);
        if (reduced) detail += ": " + ReducedScaleNote;
        if (transparent) detail += ", transparent";
        return $"{PngCopiedMessage} ({detail})";
    }

    /// <summary>"2x", "2.4x" (invariant culture, at most one decimal).</summary>
    public static string FormatScale(float scale) =>
        System.Math.Round(scale, 1).ToString("0.#", CultureInfo.InvariantCulture) + "x";

    /// <summary>
    /// Rasterizes the diagram at <see cref="PngCopyScale"/> on a white background and places the
    /// PNG on the clipboard. Returns the status message to show; never throws.
    /// Same as <see cref="CopyPngAsync(string?, float, bool)"/> with 2x on white, keeping the v1.3
    /// status text ("Diagram copied as PNG").
    /// </summary>
    public Task<DiagramClipboardResult> CopyPngAsync(string? svg) =>
        CopyPngCoreAsync(svg, PngCopyScale, false, detailedMessage: false);

    /// <summary>
    /// High-DPI copy (v1.6): rasterizes at <paramref name="scale"/> (clamped to 1–4x and lowered for
    /// huge diagrams, see <see cref="GetEffectiveCopyScale(string?, float)"/>), on white or with a
    /// transparent background, and places the PNG on the clipboard. The result carries the
    /// effective scale and the <see cref="GetScaledStatusMessage"/> text; never throws.
    /// </summary>
    public Task<DiagramClipboardResult> CopyPngAsync(string? svg, float scale, bool transparentBackground) =>
        CopyPngCoreAsync(svg, scale, transparentBackground, detailedMessage: true);

    private async Task<DiagramClipboardResult> CopyPngCoreAsync(string? svg, float scale, bool transparentBackground, bool detailedMessage)
    {
        var clean = SanitizeSvg(svg);
        if (clean == null) return new DiagramClipboardResult(false, NoDiagramMessage);

        try
        {
            var requested = ClampCopyScale(scale);
            var effective = GetEffectiveCopyScale(clean, requested);
            var background = transparentBackground ? DiagramExportService.TransparentBackground : PngBackgroundColor;

            var png = await _rasterize(clean, effective, background).ConfigureAwait(true);
            if (png == null || png.Length == 0)
            {
                return new DiagramClipboardResult(false, PngFailedMessage);
            }

            var copied = await _clipboardService.CopyPngToClipboardAsync(png).ConfigureAwait(true);
            var message = copied && detailedMessage
                ? GetScaledStatusMessage(requested, effective, transparentBackground)
                : GetStatusMessage(DiagramClipboardFormat.Png, copied);
            return new DiagramClipboardResult(copied, message) { EffectiveScale = effective };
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
public sealed record DiagramClipboardResult(bool Success, string Message)
{
    /// <summary>Scale the PNG was rasterized at (null for SVG copies and early failures).</summary>
    public float? EffectiveScale { get; init; }
}
