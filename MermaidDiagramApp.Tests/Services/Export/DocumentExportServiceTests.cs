using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Tests.Services;

namespace MermaidDiagramApp.Tests.Services.Export;

/// <summary>
/// Unified export helpers: standalone HTML building (no scripts, inline SVGs with unique id
/// prefixes, embedded local images, escaped title), print CSS, suggested names, PDF page size and
/// PNG output dimensions, plus the remembered format / scale.
/// </summary>
public class DocumentExportServiceTests
{
    private const string MermaidSvg =
        "<svg id=\"mermaid-1\" width=\"100%\" viewBox=\"0 0 200 100\" xmlns=\"http://www.w3.org/2000/svg\" aria-labelledby=\"chart-title-mermaid-1\">" +
        "<title id=\"chart-title-mermaid-1\">t</title>" +
        "<style>#mermaid-1{font-family:x;}#mermaid-1 .node rect{fill:#eee;} #mermaid-10{color:red}</style>" +
        "<defs><marker id=\"mermaid-1_flowchart-pointEnd\"><path d=\"M0 0\"/></marker></defs>" +
        "<g class=\"node\" data-id=\"A\" id=\"flowchart-A-0\"><rect/></g>" +
        "<path marker-end=\"url(#mermaid-1_flowchart-pointEnd)\"/>" +
        "<use href=\"#flowchart-A-0\"/><use xlink:href='#flowchart-A-0'/>" +
        "</svg>";

    #region Standalone HTML

    [Fact]
    public void BuildStandaloneHtml_IsCompleteDocument_WithInlineCss_AndEscapedTitle()
    {
        var html = DocumentExportService.BuildStandaloneHtml("<Notes & \"Plans\">", "<p>Hello</p>", "body{color:red}");

        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<meta charset=\"utf-8\">", html);
        Assert.Contains("<title>&lt;Notes &amp; &quot;Plans&quot;&gt;</title>", html);
        Assert.Contains("body{color:red}", html);
        Assert.Contains("<p>Hello</p>", html);
        Assert.Contains("class=\"light-theme\"", html);
        Assert.Contains("class=\"markdown-mode\"", html);
        Assert.EndsWith("</html>\n", html);
    }

    [Fact]
    public void BuildStandaloneHtml_MermaidOnly_UsesDiagramLayout()
    {
        var html = DocumentExportService.BuildStandaloneHtml("d", MermaidSvg, "", isMermaidOnly: true);
        Assert.Contains("class=\"mermaid-mode\"", html);
    }

    [Fact]
    public void BuildStandaloneHtml_HasNoScripts_NoHandlers_NoExternalDependencies()
    {
        var body = "<p onclick=\"alert(1)\">x</p><script src=\"https://cdn.example/x.js\"></script>" +
                   "<SCRIPT>evil()</SCRIPT><a href=\"javascript:alert(2)\">l</a><img src=\"x.png\" onerror='bad()'>";
        var css = "@import url('https://fonts.example/css');\n@font-face { font-family: KaTeX; src: url(https://appassets/fonts/a.woff2); }\n.k{color:blue}";

        var html = DocumentExportService.BuildStandaloneHtml("t", body, css);

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@import", html);
        Assert.DoesNotContain("@font-face", html);
        Assert.DoesNotContain("https://", html);
        Assert.Contains(".k{color:blue}", html);
    }

    [Fact]
    public void BuildStandaloneHtml_InlinesSvgs_WithUniquePrefixes()
    {
        var body = $"<h1>Two</h1><div class=\"diagram-wrapper\">{MermaidSvg}</div><div class=\"diagram-wrapper\">{MermaidSvg}</div>";

        var html = DocumentExportService.BuildStandaloneHtml("t", body, "");

        Assert.Equal(2, Regex.Matches(html, "<svg").Count);
        Assert.Contains("id=\"d1-mermaid-1\"", html);
        Assert.Contains("id=\"d2-mermaid-1\"", html);
        Assert.DoesNotContain("id=\"mermaid-1\"", html);

        var ids = Regex.Matches(html, "(?<![\\w-])id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void PrefixSvgIds_RewritesDefinitionsAndAllReferences()
    {
        var result = DocumentExportService.PrefixSvgIds(MermaidSvg, "d7-");

        Assert.Contains("id=\"d7-mermaid-1\"", result);
        Assert.Contains("id=\"d7-mermaid-1_flowchart-pointEnd\"", result);
        Assert.Contains("url(#d7-mermaid-1_flowchart-pointEnd)", result);
        Assert.Contains("href=\"#d7-flowchart-A-0\"", result);
        Assert.Contains("xlink:href='#d7-flowchart-A-0'", result);
        Assert.Contains("aria-labelledby=\"d7-chart-title-mermaid-1\"", result);
        Assert.Contains("#d7-mermaid-1{font-family:x;}", result);
        Assert.Contains("#d7-mermaid-1 .node rect", result);
        // Not a defined id: must not be rewritten through its "mermaid-1" prefix
        Assert.Contains("#mermaid-10{color:red}", result);
        // data-id is not an id
        Assert.Contains("data-id=\"A\"", result);
    }

    [Fact]
    public void PrefixSvgIds_NoIds_Unchanged()
    {
        const string svg = "<svg><rect/></svg>";
        Assert.Equal(svg, DocumentExportService.PrefixSvgIds(svg, "p-"));
    }

    [Fact]
    public void PrefixAllSvgIds_HandlesEmpty()
    {
        Assert.Equal(string.Empty, DocumentExportService.PrefixAllSvgIds(string.Empty));
    }

    [Fact]
    public void EmbedLocalImages_ReplacesFileUrls_WithDataUris()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var requested = new List<string>();
        var html = "<img src=\"file:///C:/docs/img/a%20b.png\" alt=\"x\"><img src='https://example.com/web.png'><img src=\"data:image/gif;base64,AAA\">";

        var result = DocumentExportService.EmbedLocalImages(html, path =>
        {
            requested.Add(path);
            return png;
        });

        Assert.Contains($"src=\"data:image/png;base64,{Convert.ToBase64String(png)}\"", result);
        Assert.Contains("src='https://example.com/web.png'", result);
        Assert.Contains("data:image/gif;base64,AAA", result);
        Assert.Equal(new[] { @"C:\docs\img\a b.png" }, requested);
    }

    [Fact]
    public void EmbedLocalImages_UnreadableOrUnknownType_KeepsOriginal()
    {
        var html = "<img src=\"file:///C:/missing.png\"><img src=\"C:\\docs\\file.tiff\">";

        var result = DocumentExportService.EmbedLocalImages(html, _ => null);

        Assert.Equal(html, result);
    }

    [Fact]
    public void BuildStandaloneHtml_EmbedsImagesThroughLoader()
    {
        var html = DocumentExportService.BuildStandaloneHtml("t", "<img src=\"C:\\pics\\photo.JPG\">", "", loadLocalImage: _ => new byte[] { 1, 2 });

        Assert.Contains("src=\"data:image/jpeg;base64,AQI=\"", html);
    }

    [Theory]
    [InlineData("file:///C:/a/b.png", @"C:\a\b.png")]
    [InlineData("C:\\a\\b.png", "C:\\a\\b.png")]
    [InlineData("D:/x/y.svg", "D:/x/y.svg")]
    [InlineData("\\\\server\\share\\i.png", "\\\\server\\share\\i.png")]
    [InlineData("https://x/y.png", null)]
    [InlineData("data:image/png;base64,AA", null)]
    [InlineData("relative/path.png", null)]
    [InlineData("", null)]
    public void TryGetLocalPath(string src, string? expected)
    {
        Assert.Equal(expected, DocumentExportService.TryGetLocalPath(src));
    }

    [Theory]
    [InlineData("a.png", "image/png")]
    [InlineData("a.JPEG", "image/jpeg")]
    [InlineData("a.svg", "image/svg+xml")]
    [InlineData("a.webp", "image/webp")]
    [InlineData("a.exe", null)]
    public void GetImageMimeType(string path, string? expected)
    {
        Assert.Equal(expected, DocumentExportService.GetImageMimeType(path));
    }

    [Fact]
    public void SanitizeCss_CannotCloseStyleElement()
    {
        Assert.DoesNotContain("</style", DocumentExportService.SanitizeCss("a{content:'</style><script>x</script>'}"), StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Print CSS / PDF

    [Fact]
    public void PrintCss_LightPalette_NoBreaksInsideDiagramsAndTables_HidesChrome()
    {
        var css = DocumentExportService.PrintCss;

        Assert.Contains("@media print", css);
        Assert.Contains("@page", css);
        Assert.Contains("#ffffff", css);
        Assert.Matches(@"\.diagram-wrapper[^{]*\btable\b[^{]*\{[^}]*break-inside:\s*avoid", css.Replace("\n", " "));
        Assert.Contains("page-break-inside: avoid", css);
        Assert.Contains(".diagram-hover-toolbar", css);
        Assert.Contains("#debug-info", css);
        Assert.Contains("print-color-adjust: exact", css);
    }

    [Theory]
    [InlineData("US", 8.5, 11.0)]
    [InlineData("ca", 8.5, 11.0)]
    [InlineData("GB", 8.27, 11.69)]
    [InlineData("MY", 8.27, 11.69)]
    [InlineData(null, 8.27, 11.69)]
    public void GetPdfPageSize_LetterOrA4(string? region, double width, double height)
    {
        var (w, h) = DocumentExportService.GetPdfPageSize(region);
        Assert.Equal(width, w);
        Assert.Equal(height, h);
    }

    #endregion

    #region Names

    [Theory]
    [InlineData(@"C:\docs\Project Plan.md", ExportFormat.Pdf, ContentType.Markdown, "Project Plan")]
    [InlineData(@"C:\docs\flow.mmd", ExportFormat.Png, ContentType.Mermaid, "flow")]
    [InlineData("/home/u/notes.markdown", ExportFormat.Html, ContentType.Markdown, "notes")]
    [InlineData("", ExportFormat.Pdf, ContentType.Markdown, "Document")]
    [InlineData(null, ExportFormat.Html, ContentType.MarkdownWithMermaid, "Document")]
    [InlineData("", ExportFormat.Svg, ContentType.Markdown, "Diagram")]
    [InlineData("", ExportFormat.Png, ContentType.Unknown, "Diagram")]
    [InlineData("", ExportFormat.Pdf, ContentType.Mermaid, "Diagram")]
    public void GetSuggestedFileName(string? path, ExportFormat format, ContentType type, string expected)
    {
        Assert.Equal(expected, DocumentExportService.GetSuggestedFileName(path, format, type));
    }

    [Fact]
    public void GetSuggestedFolder()
    {
        Assert.Null(DocumentExportService.GetSuggestedFolder(null));
        Assert.Equal(Path.GetDirectoryName(Path.Combine("a", "b.md")), DocumentExportService.GetSuggestedFolder(Path.Combine("a", "b.md")));
    }

    [Theory]
    [InlineData(ExportFormat.Pdf, ".pdf")]
    [InlineData(ExportFormat.Html, ".html")]
    [InlineData(ExportFormat.Svg, ".svg")]
    [InlineData(ExportFormat.Png, ".png")]
    [InlineData(ExportFormat.Word, ".docx")]
    public void Extensions(ExportFormat format, string extension)
    {
        Assert.Equal(extension, ExportFormats.Extension(format));
        Assert.False(string.IsNullOrWhiteSpace(ExportFormats.FileTypeLabel(format)));
        Assert.False(string.IsNullOrWhiteSpace(ExportFormats.DisplayName(format)));
    }

    [Fact]
    public void ExportFormats_ParseRoundTrip_RejectsJunk()
    {
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            Assert.True(ExportFormats.TryParse(ExportFormats.ToStoredValue(format), out var parsed));
            Assert.Equal(format, parsed);
        }
        Assert.False(ExportFormats.TryParse("3", out _));
        Assert.False(ExportFormats.TryParse("Gif", out _));
        Assert.False(ExportFormats.TryParse(null, out _));
        Assert.True(ExportFormats.IsDiagramFormat(ExportFormat.Png));
        Assert.False(ExportFormats.IsDiagramFormat(ExportFormat.Pdf));
    }

    #endregion

    #region PNG dimensions

    [Theory]
    [InlineData(200, 100, 1f, 200, 100)]
    [InlineData(200, 100, 2f, 400, 200)]
    [InlineData(200, 100, 3f, 600, 300)]
    [InlineData(100.4, 50.2, 2f, 201, 101)]   // rounded up, never cropped
    [InlineData(200, 100, 1.5f, 300, 150)]
    public void GetPngPixelSize_ScalesFromSvgSize(double w, double h, float scale, int expectedW, int expectedH)
    {
        var (pw, ph, effective) = DocumentExportService.GetPngPixelSize(w, h, scale);

        Assert.Equal(expectedW, pw);
        Assert.Equal(expectedH, ph);
        Assert.Equal(scale, effective);
    }

    [Fact]
    public void GetPngPixelSize_LimitsHugeOutput_KeepsAspectRatio()
    {
        var (pw, ph, effective) = DocumentExportService.GetPngPixelSize(10000, 5000, 3f);

        Assert.Equal(DocumentExportService.MaxPngDimension, pw);
        Assert.Equal(DocumentExportService.MaxPngDimension / 2, ph);
        Assert.True(effective < 3f);
    }

    [Theory]
    [InlineData(float.NaN, 2f)]
    [InlineData(0f, 2f)]
    [InlineData(-1f, 2f)]
    [InlineData(0.1f, 0.5f)]
    [InlineData(50f, 10f)]
    [InlineData(3f, 3f)]
    public void ClampPngScale(float input, float expected)
    {
        Assert.Equal(expected, DocumentExportService.ClampPngScale(input));
    }

    [Fact]
    public void GetPngPixelSize_InvalidSvgSize_AtLeastOnePixel()
    {
        var (pw, ph, _) = DocumentExportService.GetPngPixelSize(double.NaN, 0, 2f);
        Assert.True(pw >= 1 && ph >= 1);
    }

    [Theory]
    [InlineData("<svg viewBox=\"-8 -8 316 216\" width=\"100%\">", 316, 216)]
    [InlineData("<svg width=\"120px\" height=\"80\">", 120, 80)]
    [InlineData("<svg viewBox='0,0,50,25'>", 50, 25)]
    public void TryGetSvgSize(string svgStart, double w, double h)
    {
        Assert.True(DocumentExportService.TryGetSvgSize(svgStart + "</svg>", out var width, out var height));
        Assert.Equal(w, width);
        Assert.Equal(h, height);
    }

    [Theory]
    [InlineData("<svg width=\"100%\" height=\"100%\"></svg>")]
    [InlineData("<div></div>")]
    [InlineData("")]
    public void TryGetSvgSize_Unknown(string svg)
    {
        Assert.False(DocumentExportService.TryGetSvgSize(svg, out _, out _));
    }

    [Fact]
    public void PngScalePresets_Are1x2x3x()
    {
        Assert.Equal(new[] { 1f, 2f, 3f }, DocumentExportService.PngScalePresets);
        Assert.Equal(2f, DocumentExportService.DefaultPngScale);
    }

    #endregion

    #region Remembered format / scale

    [Fact]
    public void ExportSettings_Defaults_PdfAnd2x()
    {
        var settings = new ExportSettingsService(new InMemoryKeyValueStore());

        Assert.Equal(ExportFormat.Pdf, settings.LoadLastFormat());
        Assert.Equal(2f, settings.LoadPngScale());
    }

    [Fact]
    public void ExportSettings_RoundTrip_ThroughSettingsFile()
    {
        var file = Path.Combine(Path.GetTempPath(), "mdapp-export-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            new ExportSettingsService(new MermaidDiagramApp.Services.PortableKeyValueStore(file)).Save(ExportFormat.Png, 3f);

            var loaded = new ExportSettingsService(new MermaidDiagramApp.Services.PortableKeyValueStore(file));
            Assert.Equal(ExportFormat.Png, loaded.LoadLastFormat());
            Assert.Equal(3f, loaded.LoadPngScale());
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { }
        }
    }

    [Fact]
    public void ExportSettings_SaveWithoutScale_KeepsPreviousScale_ClampsBadValues()
    {
        var store = new InMemoryKeyValueStore();
        var settings = new ExportSettingsService(store);
        settings.Save(ExportFormat.Png, 25f);
        settings.Save(ExportFormat.Html);

        Assert.Equal(ExportFormat.Html, settings.LoadLastFormat());
        Assert.Equal(10f, settings.LoadPngScale());

        store.Set(ExportSettingsService.PngScaleKey, "abc");
        store.Set(ExportSettingsService.LastFormatKey, "Bmp");
        Assert.Equal(2f, settings.LoadPngScale());
        Assert.Equal(ExportFormat.Pdf, settings.LoadLastFormat());
    }

    #endregion
}
