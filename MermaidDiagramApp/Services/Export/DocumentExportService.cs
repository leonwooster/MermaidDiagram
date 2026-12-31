using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Pure helpers behind the unified Export feature: suggested file names, print CSS and PDF page
/// size for WebView2 PrintToPdfAsync, PNG output dimensions, and building a self-contained HTML
/// file from the rendered preview (inline CSS, inline Mermaid SVGs with unique id prefixes,
/// local images embedded as data: URIs, no scripts). No WinUI/WebView types, so all of it is unit tested.
/// </summary>
public static class DocumentExportService
{
    /// <summary>PNG scale presets offered in File &gt; Export &gt; Diagram as PNG.</summary>
    public static IReadOnlyList<float> PngScalePresets { get; } = new[] { 1f, 2f, 3f };

    public const float DefaultPngScale = 2f;
    public const float MinPngScale = 0.5f;
    public const float MaxPngScale = 10f;

    /// <summary>Largest PNG edge we produce; Skia and most viewers struggle beyond this.</summary>
    public const int MaxPngDimension = 16384;

    /// <summary>
    /// Print stylesheet injected for PDF export: light palette regardless of the app theme,
    /// diagrams/tables/code blocks kept on one page where possible, no hover toolbars or debug
    /// panel, page margins from @page. Backgrounds are kept (PrintToPdf ShouldPrintBackgrounds).
    /// </summary>
    public const string PrintCss = @"@page { margin: 16mm; }
@media print {
  html, body { background: #ffffff !important; color: #24292f !important; zoom: 1 !important; }
  body { padding: 0 !important; margin: 0 !important; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
  #content-container { overflow: visible !important; max-width: 100% !important; min-height: 0 !important; }
  #content-container.markdown-mode { max-width: 100% !important; }
  .diagram-hover-toolbar, #debug-info, #loading-placeholder, .mermaid-pending { display: none !important; }
  .diagram-wrapper, .mermaid, pre, table, blockquote, img, svg, .katex-display { break-inside: avoid; page-break-inside: avoid; }
  .diagram-wrapper > svg { max-width: 100% !important; height: auto !important; }
  h1, h2, h3, h4, h5, h6 { break-after: avoid; page-break-after: avoid; }
  thead { display: table-header-group; }
  tr { break-inside: avoid; page-break-inside: avoid; }
  pre, code { white-space: pre-wrap !important; word-wrap: break-word; }
  a { color: #0969da !important; text-decoration: none; }
}";

    /// <summary>Base rules appended to standalone HTML so it reads well without the app's page around it.</summary>
    public const string StandaloneBaseCss = @"html { -webkit-text-size-adjust: 100%; }
body { margin: 0; padding: 32px 20px; }
#content-container { overflow: visible; }
.diagram-wrapper { margin: 16px 0; }
.diagram-wrapper > svg { max-width: 100%; height: auto; }
@media print { body { padding: 0; } .diagram-wrapper, pre, table, img { break-inside: avoid; } }";

    #region File names

    /// <summary>
    /// Suggested file name (without extension; FileSavePicker adds it) for exporting the tab at
    /// <paramref name="tabFilePath"/>: the document's own name, else "Diagram" for diagram exports
    /// and Mermaid documents, else "Document".
    /// </summary>
    public static string GetSuggestedFileName(string? tabFilePath, ExportFormat format, ContentType contentType = ContentType.Unknown)
    {
        var name = string.IsNullOrWhiteSpace(tabFilePath) ? null : SafeFileNameWithoutExtension(tabFilePath);
        if (!string.IsNullOrWhiteSpace(name)) return name;

        return ExportFormats.IsDiagramFormat(format) || contentType == ContentType.Mermaid ? "Diagram" : "Document";
    }

    /// <summary>The document's folder, used as the picker start location hint; null for Untitled.</summary>
    public static string? GetSuggestedFolder(string? tabFilePath)
    {
        if (string.IsNullOrWhiteSpace(tabFilePath)) return null;
        try
        {
            return Path.GetDirectoryName(tabFilePath);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string? SafeFileNameWithoutExtension(string path)
    {
        try
        {
            var name = Path.GetFileNameWithoutExtension(path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name)) return null;
            var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();
            var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            return cleaned.Length == 0 ? null : cleaned;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    #endregion

    #region PDF

    /// <summary>Countries that use US Letter by default; everyone else gets A4.</summary>
    private static readonly HashSet<string> LetterRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        "US", "CA", "MX", "PH", "CL", "CO", "VE", "CR", "GT", "SV", "DO", "PA", "PR", "NI", "BZ"
    };

    /// <summary>PDF page size in inches (width, height) for a two-letter region code: Letter or A4.</summary>
    public static (double Width, double Height) GetPdfPageSize(string? regionCode)
    {
        return regionCode != null && LetterRegions.Contains(regionCode.Trim())
            ? (8.5, 11.0)
            : (8.27, 11.69);
    }

    /// <summary>Page size for the current user's region.</summary>
    public static (double Width, double Height) GetPdfPageSizeForCurrentRegion()
    {
        try
        {
            return GetPdfPageSize(RegionInfo.CurrentRegion.TwoLetterISORegionName);
        }
        catch (ArgumentException)
        {
            return GetPdfPageSize(null);
        }
    }

    #endregion

    #region PNG

    /// <summary>Clamps a requested PNG scale to the supported range; NaN/Infinity become the default.</summary>
    public static float ClampPngScale(float scale)
    {
        if (!float.IsFinite(scale) || scale <= 0) return DefaultPngScale;
        return System.Math.Clamp(scale, MinPngScale, MaxPngScale);
    }

    /// <summary>
    /// Output pixel size for an SVG of <paramref name="width"/> × <paramref name="height"/> user
    /// units at <paramref name="scale"/> (rounded up, at least 1 px). If the result would exceed
    /// <see cref="MaxPngDimension"/> the scale is reduced proportionally.
    /// </summary>
    public static (int Width, int Height, float EffectiveScale) GetPngPixelSize(double width, double height, float scale)
    {
        if (!double.IsFinite(width) || width <= 0) width = 1;
        if (!double.IsFinite(height) || height <= 0) height = 1;
        double effective = ClampPngScale(scale);

        var largest = System.Math.Max(width, height) * effective;
        if (largest > MaxPngDimension)
        {
            effective = MaxPngDimension / System.Math.Max(width, height);
        }

        var pixelWidth = (int)System.Math.Clamp(System.Math.Ceiling(width * effective - 1e-6), 1, MaxPngDimension);
        var pixelHeight = (int)System.Math.Clamp(System.Math.Ceiling(height * effective - 1e-6), 1, MaxPngDimension);
        return (pixelWidth, pixelHeight, (float)effective);
    }

    private static readonly Regex SvgOpenTag = new(@"<svg\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Intrinsic size of an SVG from its root viewBox (preferred) or absolute width/height
    /// attributes. Percentages and missing values yield false.
    /// </summary>
    public static bool TryGetSvgSize(string? svg, out double width, out double height)
    {
        width = height = 0;
        if (string.IsNullOrEmpty(svg)) return false;
        var tag = SvgOpenTag.Match(svg);
        if (!tag.Success) return false;

        var viewBox = GetAttribute(tag.Value, "viewBox");
        if (viewBox != null)
        {
            var parts = viewBox.Split(new[] { ' ', ',', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var vbWidth)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var vbHeight)
                && vbWidth > 0 && vbHeight > 0)
            {
                width = vbWidth;
                height = vbHeight;
                return true;
            }
        }

        if (TryParseLength(GetAttribute(tag.Value, "width"), out var w) && TryParseLength(GetAttribute(tag.Value, "height"), out var h))
        {
            width = w;
            height = h;
            return true;
        }
        return false;
    }

    private static string? GetAttribute(string tag, string name)
    {
        var match = Regex.Match(tag, @"\s" + Regex.Escape(name) + @"\s*=\s*(""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        return match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
    }

    private static bool TryParseLength(string? value, out double length)
    {
        length = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        if (trimmed.EndsWith("%", StringComparison.Ordinal)) return false;
        if (trimmed.EndsWith("px", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[..^2];
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out length) && length > 0 && double.IsFinite(length);
    }

    #endregion

    #region Standalone HTML

    private static readonly Regex SvgBlock = new(@"<svg\b.*?</svg>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex IdAttribute = new(@"(?<![\w\-:])id\s*=\s*(""([^""]+)""|'([^']+)')", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ScriptBlock = new(@"<script\b[^>]*>.*?</script\s*>|<script\b[^>]*/>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex EventHandlerAttribute = new(@"\s+on[a-z]+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex JavaScriptUrl = new(@"(href|src)\s*=\s*([""'])\s*javascript:[^""']*\2", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ImgSrc = new(@"(<img\b[^>]*?\bsrc\s*=\s*)([""'])([^""']+)\2", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FontFaceBlock = new(@"@font-face\s*\{[^}]*\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ImportRule = new(@"@import\s+[^;]+;", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Builds a complete, self-contained HTML document: escaped title, all CSS inline, the
    /// rendered body with scripts and inline event handlers removed, each inline SVG's ids
    /// prefixed uniquely (d1-, d2-, ...) so diagrams don't restyle each other, and local images
    /// embedded through <paramref name="loadLocalImage"/> (null keeps the original src).
    /// </summary>
    /// <param name="title">Document title (usually the file name).</param>
    /// <param name="bodyHtml">innerHTML of the preview's content container after rendering.</param>
    /// <param name="css">Renderer stylesheet text collected from the page.</param>
    /// <param name="isMermaidOnly">True for a pure Mermaid document (centred diagram layout).</param>
    /// <param name="loadLocalImage">Returns the bytes of a local image path, or null if unavailable.</param>
    public static string BuildStandaloneHtml(
        string? title,
        string? bodyHtml,
        string? css,
        bool isMermaidOnly = false,
        Func<string, byte[]?>? loadLocalImage = null)
    {
        var body = StripScripts(bodyHtml ?? string.Empty);
        body = PrefixAllSvgIds(body);
        if (loadLocalImage != null)
        {
            body = EmbedLocalImages(body, loadLocalImage);
        }

        var builder = new StringBuilder();
        builder.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n");
        builder.Append("<meta charset=\"utf-8\">\n");
        builder.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        builder.Append("<meta name=\"generator\" content=\"Mermaid Diagram App\">\n");
        builder.Append("<title>").Append(WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(title) ? "Document" : title)).Append("</title>\n");
        builder.Append("<style>\n").Append(SanitizeCss(css ?? string.Empty)).Append('\n').Append(StandaloneBaseCss).Append("\n</style>\n");
        builder.Append("</head>\n<body class=\"light-theme\">\n");
        builder.Append("<div id=\"content-container\" class=\"").Append(isMermaidOnly ? "mermaid-mode" : "markdown-mode").Append("\">\n");
        builder.Append(body);
        builder.Append("\n</div>\n</body>\n</html>\n");
        return builder.ToString();
    }

    /// <summary>Removes &lt;script&gt; elements, inline on* handlers and javascript: URLs.</summary>
    public static string StripScripts(string html)
    {
        if (string.IsNullOrEmpty(html)) return string.Empty;
        var result = ScriptBlock.Replace(html, string.Empty);
        result = EventHandlerAttribute.Replace(result, string.Empty);
        result = JavaScriptUrl.Replace(result, "$1=$2#$2");
        return result;
    }

    /// <summary>Drops @font-face blocks (fonts are not embedded) and @import rules (no external dependencies).</summary>
    public static string SanitizeCss(string css)
    {
        if (string.IsNullOrEmpty(css)) return string.Empty;
        var result = FontFaceBlock.Replace(css, string.Empty);
        result = ImportRule.Replace(result, string.Empty);
        return result.Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Prefixes the ids of every inline SVG in <paramref name="html"/>: the first gets "d1-", the second "d2-", ...</summary>
    public static string PrefixAllSvgIds(string html)
    {
        if (string.IsNullOrEmpty(html)) return string.Empty;
        var index = 0;
        return SvgBlock.Replace(html, match => PrefixSvgIds(match.Value, $"d{++index}-"));
    }

    /// <summary>
    /// Prefixes every id defined in <paramref name="svg"/> and rewrites the references to it
    /// (url(#id), href="#id", xlink:href="#id", aria-*="id" lists, and #id selectors inside
    /// &lt;style&gt;), so several Mermaid diagrams (which reuse ids like "mermaid-1" and marker ids)
    /// can live in one HTML file without restyling each other.
    /// </summary>
    public static string PrefixSvgIds(string svg, string prefix)
    {
        if (string.IsNullOrEmpty(svg) || string.IsNullOrEmpty(prefix)) return svg ?? string.Empty;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in IdAttribute.Matches(svg))
        {
            var id = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
            if (!string.IsNullOrWhiteSpace(id)) ids.Add(id);
        }
        if (ids.Count == 0) return svg;

        // Longest first so "mermaid-10" is not rewritten through "mermaid-1"
        var alternation = string.Join("|", ids.OrderByDescending(id => id.Length).Select(Regex.Escape));
        var idChar = @"[A-Za-z0-9_\-\u00A0-\uFFFF]";

        // id="x"
        var result = IdAttribute.Replace(svg, match =>
        {
            var id = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
            var quote = match.Groups[2].Success ? "\"" : "'";
            return $"id={quote}{prefix}{id}{quote}";
        });

        // url(#x), url('#x'), href="#x", xlink:href="#x"
        result = Regex.Replace(result, @"url\(\s*(['""]?)#(" + alternation + @")\1\s*\)", m => $"url({m.Groups[1].Value}#{prefix}{m.Groups[2].Value}{m.Groups[1].Value})");
        result = Regex.Replace(result, @"((?:xlink:)?href\s*=\s*)([""'])#(" + alternation + @")\2", m => $"{m.Groups[1].Value}{m.Groups[2].Value}#{prefix}{m.Groups[3].Value}{m.Groups[2].Value}");

        // aria-labelledby / aria-describedby id lists
        result = Regex.Replace(result, @"(aria-(?:labelledby|describedby)\s*=\s*)([""'])([^""']*)\2", m =>
        {
            var list = m.Groups[3].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(token => ids.Contains(token) ? prefix + token : token);
            return $"{m.Groups[1].Value}{m.Groups[2].Value}{string.Join(" ", list)}{m.Groups[2].Value}";
        });

        // #x selectors inside <style> blocks
        result = Regex.Replace(result, @"(<style\b[^>]*>)(.*?)(</style>)", m =>
        {
            var styleText = Regex.Replace(m.Groups[2].Value, @"#(" + alternation + @")(?!" + idChar + ")", s => $"#{prefix}{s.Groups[1].Value}");
            return m.Groups[1].Value + styleText + m.Groups[3].Value;
        }, RegexOptions.Singleline | RegexOptions.IgnoreCase);

        return result;
    }

    /// <summary>
    /// Replaces &lt;img src&gt; values that point at local files (file:/// URLs or absolute paths)
    /// with data: URIs. Images the loader can't read keep their original src.
    /// </summary>
    public static string EmbedLocalImages(string html, Func<string, byte[]?> loadLocalImage)
    {
        if (string.IsNullOrEmpty(html) || loadLocalImage == null) return html ?? string.Empty;

        return ImgSrc.Replace(html, match =>
        {
            var src = WebUtility.HtmlDecode(match.Groups[3].Value);
            var localPath = TryGetLocalPath(src);
            if (localPath == null) return match.Value;

            var mime = GetImageMimeType(localPath);
            if (mime == null) return match.Value;

            byte[]? data;
            try { data = loadLocalImage(localPath); }
            catch { data = null; }
            if (data == null || data.Length == 0) return match.Value;

            var quote = match.Groups[2].Value;
            return $"{match.Groups[1].Value}{quote}data:{mime};base64,{Convert.ToBase64String(data)}{quote}";
        });
    }

    /// <summary>Local file path for a file:/// URL or absolute Windows/UNC path; null for web/data URLs and relative paths.</summary>
    public static string? TryGetLocalPath(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        var value = src.Trim();
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                var path = Uri.UnescapeDataString(uri.AbsolutePath);
                if (!string.IsNullOrEmpty(uri.Host)) return $@"\\{uri.Host}{path.Replace('/', '\\')}"; // UNC
                // file:///C:/x → "/C:/x" on some runtimes
                if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':') path = path[1..];
                return path.Length >= 2 && path[1] == ':' ? path.Replace('/', '\\') : path;
            }
            return null;
        }

        if (value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/')) return value;
        if (value.StartsWith(@"\\", StringComparison.Ordinal)) return value;
        if (value.StartsWith("/", StringComparison.Ordinal) && Path.DirectorySeparatorChar == '/') return value;
        return null;
    }

    /// <summary>MIME type for common image extensions; null for anything else (not embedded).</summary>
    public static string? GetImageMimeType(string path)
    {
        var extension = Path.GetExtension(path)?.ToLowerInvariant();
        return extension switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".ico" => "image/x-icon",
            ".avif" => "image/avif",
            _ => null
        };
    }

    #endregion
}
