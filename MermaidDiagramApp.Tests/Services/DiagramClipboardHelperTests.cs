using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using Moq;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Copy PNG (2x) / Copy SVG from the diagram hover toolbar and the Edit menu: SVG validation and
/// sanitization, the 2x raster size, and the clipboard orchestration with its status messages.
/// The clipboard and rasterizer are mocked, so nothing touches Windows or SkiaSharp.
/// </summary>
public class DiagramClipboardHelperTests
{
    private const string SimpleSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 120 80\" width=\"120\" height=\"80\"><rect width=\"10\" height=\"10\"/></svg>";

    private static (DiagramClipboardHelper Helper, Mock<IClipboardService> Clipboard, List<(string Svg, float Scale, string Background)> Rasterized) Create(
        byte[]? png = null, bool clipboardSucceeds = true)
    {
        var clipboard = new Mock<IClipboardService>();
        clipboard.Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>())).ReturnsAsync(clipboardSucceeds);
        clipboard.Setup(c => c.CopyTextToClipboardAsync(It.IsAny<string>())).ReturnsAsync(clipboardSucceeds);

        var rasterized = new List<(string, float, string)>();
        Task<byte[]> Rasterize(string svg, float scale, string background)
        {
            rasterized.Add((svg, scale, background));
            return Task.FromResult(png ?? new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        }

        var helper = new DiagramClipboardHelper(clipboard.Object, Rasterize, Mock.Of<ILogger>());
        return (helper, clipboard, rasterized);
    }

    // ---------- Validation ----------

    [Theory]
    [InlineData(SimpleSvg)]
    [InlineData("  <svg viewBox=\"0 0 1 1\"></svg>  ")]
    [InlineData("<?xml version=\"1.0\"?>\n<!-- generated -->\n<svg><g/></svg>")]
    [InlineData("<SVG width=\"1\" height=\"1\"></SVG>")]
    public void IsValidSvg_AcceptsSvgDocuments(string svg)
    {
        Assert.True(DiagramClipboardHelper.IsValidSvg(svg));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<div><svg></svg></div>")]
    [InlineData("<svgfoo></svgfoo>")]
    [InlineData("<svg viewBox=\"0 0 1 1\">")]
    [InlineData("not an svg")]
    [InlineData("<html><body></body></html>")]
    public void IsValidSvg_RejectsEverythingElse(string? svg)
    {
        Assert.False(DiagramClipboardHelper.IsValidSvg(svg));
    }

    [Fact]
    public void IsValidSvg_RejectsHugeMarkup()
    {
        var huge = "<svg>" + new string(' ', DiagramClipboardHelper.MaxSvgLength) + "</svg>";

        Assert.False(DiagramClipboardHelper.IsValidSvg(huge));
    }

    [Fact]
    public void SanitizeSvg_RemovesScriptsAndEventHandlers()
    {
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"><script>alert(2)</script><g onclick='x()'><rect/></g></svg>";

        var clean = DiagramClipboardHelper.SanitizeSvg(svg)!;

        Assert.DoesNotContain("<script", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<rect/>", clean);
        Assert.True(DiagramClipboardHelper.IsValidSvg(clean));
    }

    [Fact]
    public void SanitizeSvg_AddsSvgNamespace_WhenMissing()
    {
        var clean = DiagramClipboardHelper.SanitizeSvg("<svg viewBox=\"0 0 4 4\"><rect/></svg>")!;

        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\"", clean);
    }

    [Fact]
    public void SanitizeSvg_KeepsExistingNamespace_AndTrims()
    {
        var clean = DiagramClipboardHelper.SanitizeSvg("\n  " + SimpleSvg + "  \n");

        Assert.Equal(SimpleSvg, clean);
    }

    [Fact]
    public void SanitizeSvg_ReturnsNull_ForInvalidInput()
    {
        Assert.Null(DiagramClipboardHelper.SanitizeSvg("<div/>"));
        Assert.Null(DiagramClipboardHelper.SanitizeSvg(null));
    }

    // ---------- 2x raster size ----------

    [Fact]
    public void PngCopyScale_IsTwo()
    {
        Assert.Equal(2.0f, DiagramClipboardHelper.PngCopyScale);
    }

    [Theory]
    [InlineData(120, 80, 240, 160)]
    [InlineData(100.4, 50.2, 201, 101)]   // rounded up, never cut off
    [InlineData(1, 1, 2, 2)]
    public void CalculatePngSize_DoublesTheDiagramSize(double width, double height, int expectedWidth, int expectedHeight)
    {
        var (pixelWidth, pixelHeight, scale) = DiagramClipboardHelper.CalculatePngSize(width, height);

        Assert.Equal(expectedWidth, pixelWidth);
        Assert.Equal(expectedHeight, pixelHeight);
        Assert.Equal(2.0f, scale);
    }

    [Fact]
    public void CalculatePngSize_LimitsHugeDiagrams()
    {
        var (pixelWidth, pixelHeight, scale) = DiagramClipboardHelper.CalculatePngSize(20000, 1000);

        Assert.True(pixelWidth <= MermaidDiagramApp.Services.Export.DocumentExportService.MaxPngDimension);
        Assert.True(scale < 2.0f);
        Assert.True(pixelHeight >= 1);
    }

    [Fact]
    public void CalculatePngSize_FromSvg_UsesViewBox()
    {
        var size = DiagramClipboardHelper.CalculatePngSize(SimpleSvg);

        Assert.NotNull(size);
        Assert.Equal(240, size!.Value.Width);
        Assert.Equal(160, size.Value.Height);
    }

    [Fact]
    public void CalculatePngSize_FromSvg_WithoutSize_IsNull()
    {
        Assert.Null(DiagramClipboardHelper.CalculatePngSize("<svg><rect/></svg>"));
    }

    // ---------- Messages ----------

    [Theory]
    [InlineData(DiagramClipboardFormat.Png, true, "Diagram copied as PNG")]
    [InlineData(DiagramClipboardFormat.Svg, true, "Diagram copied as SVG")]
    [InlineData(DiagramClipboardFormat.Png, false, DiagramClipboardHelper.PngFailedMessage)]
    [InlineData(DiagramClipboardFormat.Svg, false, DiagramClipboardHelper.SvgFailedMessage)]
    public void GetStatusMessage_MatchesFormatAndOutcome(DiagramClipboardFormat format, bool success, string expected)
    {
        Assert.Equal(expected, DiagramClipboardHelper.GetStatusMessage(format, success));
    }

    // ---------- Copy PNG ----------

    [Fact]
    public async Task CopyPngAsync_RasterizesAt2xOnWhite_AndCopiesPng()
    {
        var png = new byte[] { 1, 2, 3 };
        var (helper, clipboard, rasterized) = Create(png);

        var result = await helper.CopyPngAsync(SimpleSvg);

        Assert.True(result.Success);
        Assert.Equal("Diagram copied as PNG", result.Message);
        var call = Assert.Single(rasterized);
        Assert.Equal(2.0f, call.Scale);
        Assert.Equal("#ffffff", call.Background);
        Assert.Equal(SimpleSvg, call.Svg);
        clipboard.Verify(c => c.CopyPngToClipboardAsync(png), Times.Once);
        clipboard.Verify(c => c.CopyTextToClipboardAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task CopyPngAsync_PassesSanitizedSvgToRasterizer()
    {
        var (helper, _, rasterized) = Create();

        await helper.CopyPngAsync("<svg viewBox=\"0 0 2 2\"><script>x</script><rect/></svg>");

        var svg = Assert.Single(rasterized).Svg;
        Assert.DoesNotContain("script", svg);
        Assert.Contains("xmlns=\"http://www.w3.org/2000/svg\"", svg);
    }

    [Fact]
    public async Task CopyPngAsync_InvalidSvg_DoesNothing()
    {
        var (helper, clipboard, rasterized) = Create();

        var result = await helper.CopyPngAsync("<p>no diagram</p>");

        Assert.False(result.Success);
        Assert.Equal(DiagramClipboardHelper.NoDiagramMessage, result.Message);
        Assert.Empty(rasterized);
        clipboard.Verify(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public async Task CopyPngAsync_EmptyRaster_ReportsFailure_WithoutTouchingClipboard()
    {
        var (helper, clipboard, _) = Create(Array.Empty<byte>());

        var result = await helper.CopyPngAsync(SimpleSvg);

        Assert.False(result.Success);
        Assert.Equal(DiagramClipboardHelper.PngFailedMessage, result.Message);
        clipboard.Verify(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public async Task CopyPngAsync_ClipboardFailure_ReportsFailure()
    {
        var (helper, _, _) = Create(clipboardSucceeds: false);

        var result = await helper.CopyPngAsync(SimpleSvg);

        Assert.False(result.Success);
        Assert.Equal(DiagramClipboardHelper.PngFailedMessage, result.Message);
    }

    [Fact]
    public async Task CopyPngAsync_RasterizerThrows_NeverThrows()
    {
        var clipboard = new Mock<IClipboardService>();
        var helper = new DiagramClipboardHelper(clipboard.Object, (_, _, _) => throw new InvalidOperationException("boom"));

        var result = await helper.CopyPngAsync(SimpleSvg);

        Assert.False(result.Success);
        Assert.Equal(DiagramClipboardHelper.PngFailedMessage, result.Message);
    }

    // ---------- Copy SVG ----------

    [Fact]
    public async Task CopySvgAsync_CopiesSanitizedMarkupAsText()
    {
        var (helper, clipboard, rasterized) = Create();
        string? copied = null;
        clipboard.Setup(c => c.CopyTextToClipboardAsync(It.IsAny<string>()))
            .Callback<string>(text => copied = text)
            .ReturnsAsync(true);

        var result = await helper.CopySvgAsync("<svg viewBox=\"0 0 2 2\" onmouseover=\"x()\"><rect/></svg>");

        Assert.True(result.Success);
        Assert.Equal("Diagram copied as SVG", result.Message);
        Assert.NotNull(copied);
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\"", copied);
        Assert.DoesNotContain("onmouseover", copied);
        Assert.Empty(rasterized);
        clipboard.Verify(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>()), Times.Never);
    }

    [Fact]
    public async Task CopySvgAsync_InvalidSvg_DoesNothing()
    {
        var (helper, clipboard, _) = Create();

        var result = await helper.CopySvgAsync("");

        Assert.False(result.Success);
        Assert.Equal(DiagramClipboardHelper.NoDiagramMessage, result.Message);
        clipboard.Verify(c => c.CopyTextToClipboardAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task CopySvgAsync_ClipboardThrows_NeverThrows()
    {
        var clipboard = new Mock<IClipboardService>();
        clipboard.Setup(c => c.CopyTextToClipboardAsync(It.IsAny<string>())).ThrowsAsync(new InvalidOperationException("locked"));
        var helper = new DiagramClipboardHelper(clipboard.Object, (_, _, _) => Task.FromResult(Array.Empty<byte>()));

        var result = await helper.CopySvgAsync(SimpleSvg);

        Assert.False(result.Success);
        Assert.Equal(DiagramClipboardHelper.SvgFailedMessage, result.Message);
    }

    [Fact]
    public void Constructor_RequiresClipboardAndRasterizer()
    {
        Assert.Throws<ArgumentNullException>(() => new DiagramClipboardHelper(null!, (_, _, _) => Task.FromResult(Array.Empty<byte>())));
        Assert.Throws<ArgumentNullException>(() => new DiagramClipboardHelper(Mock.Of<IClipboardService>(), null!));
    }
}
