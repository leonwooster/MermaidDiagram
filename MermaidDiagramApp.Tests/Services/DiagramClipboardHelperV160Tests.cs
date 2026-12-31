using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using Moq;
using SkiaSharp;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.6 high-DPI copy (<c>Ctrl+Shift+C</c>): scale clamping and reduction to the 16384 px edge /
/// 64 MP limits, the status messages, <c>CopyPngAsync(svg, scale, transparent)</c> orchestration
/// (clipboard and rasterizer mocked), and the rasterizer's transparent path (root style
/// stripping, alpha = 0 corners) with the real SkiaSharp.
/// </summary>
public class DiagramClipboardHelperV160Tests
{
    private const string SimpleSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 120 80\" width=\"120\" height=\"80\"><rect width=\"10\" height=\"10\"/></svg>";

    private static (DiagramClipboardHelper Helper, List<(string Svg, float Scale, string Background)> Rasterized) Create(bool clipboardSucceeds = true)
    {
        var clipboard = new Mock<IClipboardService>();
        clipboard.Setup(c => c.CopyPngToClipboardAsync(It.IsAny<byte[]>())).ReturnsAsync(clipboardSucceeds);

        var rasterized = new List<(string, float, string)>();
        Task<byte[]> Rasterize(string svg, float scale, string background)
        {
            rasterized.Add((svg, scale, background));
            return Task.FromResult(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        }

        return (new DiagramClipboardHelper(clipboard.Object, Rasterize, Mock.Of<ILogger>()), rasterized);
    }

    #region Scale math

    [Fact]
    public void Constants()
    {
        Assert.Equal(4.0f, DiagramClipboardHelper.MaxCopyScale);
        Assert.Equal(16384, DiagramClipboardHelper.MaxPixelEdge);
        Assert.Equal(64_000_000, DiagramClipboardHelper.MaxPixelCount);
    }

    [Theory]
    [InlineData(1f, 1f)]
    [InlineData(3f, 3f)]
    [InlineData(0.5f, 1f)]
    [InlineData(8f, 4f)]
    [InlineData(0f, 2f)]
    [InlineData(-3f, 2f)]
    [InlineData(float.NaN, 2f)]
    [InlineData(float.PositiveInfinity, 2f)]
    public void ClampCopyScale(float requested, float expected)
    {
        Assert.Equal(expected, DiagramClipboardHelper.ClampCopyScale(requested));
    }

    [Theory]
    [InlineData(800, 600, 3f, 3f)]          // 2400 x 1800: fine
    [InlineData(800, 600, 4f, 4f)]
    [InlineData(5000, 1000, 4f, 3.2f)]      // 20000 px edge → 16384 / 5000 = 3.2768 → 3.2
    [InlineData(4000, 4000, 3f, 2f)]        // 12000² = 144 MP → sqrt(64e6 / 16e6) = 2
    [InlineData(3000, 3000, 4f, 2.6f)]      // 12000 edge OK, 144 MP → 2.666 → 2.6
    [InlineData(100000, 10, 2f, 0.1f)]      // absurdly wide: 0.16384 → 0.1
    public void EffectiveScale_IsReducedToFitTheLimits(double width, double height, float requested, float expected)
    {
        var effective = DiagramClipboardHelper.GetEffectiveCopyScale(width, height, requested);

        Assert.Equal(expected, effective, 3);
        Assert.True(System.Math.Max(width, height) * effective <= DiagramClipboardHelper.MaxPixelEdge + 0.5);
        Assert.True(width * height * effective * effective <= DiagramClipboardHelper.MaxPixelCount * 1.0001);
    }

    [Theory]
    [InlineData(double.NaN, 10)]
    [InlineData(-5, 10)]
    [InlineData(0, 0)]
    public void EffectiveScale_InvalidSizes_KeepTheRequest(double width, double height)
    {
        Assert.Equal(3f, DiagramClipboardHelper.GetEffectiveCopyScale(width, height, 3f));
    }

    [Fact]
    public void EffectiveScale_FromSvg_UsesViewBox_OrRequestWithoutSize()
    {
        Assert.Equal(4f, DiagramClipboardHelper.GetEffectiveCopyScale(SimpleSvg, 4f));
        Assert.Equal(3.2f, DiagramClipboardHelper.GetEffectiveCopyScale("<svg viewBox=\"0 0 5000 1000\"></svg>", 4f), 3);
        Assert.Equal(4f, DiagramClipboardHelper.GetEffectiveCopyScale("<svg><rect/></svg>", 6f));
    }

    #endregion

    #region Status messages

    [Fact]
    public void ScaledStatusMessage_Transparent()
    {
        Assert.Equal("Diagram copied as PNG (3x, transparent)", DiagramClipboardHelper.GetScaledStatusMessage(3, 3, true));
    }

    [Fact]
    public void ScaledStatusMessage_Reduced()
    {
        Assert.Equal("Diagram copied as PNG (2.4x: reduced to fit the size limit)", DiagramClipboardHelper.GetScaledStatusMessage(4, 2.4f, false));
    }

    [Fact]
    public void ScaledStatusMessage_ReducedAndTransparent_AndPlain()
    {
        Assert.Equal("Diagram copied as PNG (2.4x: reduced to fit the size limit, transparent)", DiagramClipboardHelper.GetScaledStatusMessage(3, 2.4f, true));
        Assert.Equal("Diagram copied as PNG (2x)", DiagramClipboardHelper.GetScaledStatusMessage(2, 2, false));
        Assert.Equal("Diagram copied as PNG (1.5x)", DiagramClipboardHelper.GetScaledStatusMessage(1.5f, 1.5f, false));
    }

    [Fact]
    public void FormatScale_IsInvariant()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("2.4x", DiagramClipboardHelper.FormatScale(2.4f));
            Assert.Equal("3x", DiagramClipboardHelper.FormatScale(3f));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    #endregion

    #region CopyPngAsync(svg, scale, transparent)

    [Fact]
    public async Task CopyPng_Scaled_Transparent_PassesScaleAndTransparentBackground()
    {
        var (helper, rasterized) = Create();

        var result = await helper.CopyPngAsync(SimpleSvg, 3f, transparentBackground: true);

        Assert.True(result.Success);
        Assert.Equal("Diagram copied as PNG (3x, transparent)", result.Message);
        Assert.Equal(3f, result.EffectiveScale);
        var call = Assert.Single(rasterized);
        Assert.Equal(3f, call.Scale);
        Assert.Equal(DiagramExportService.TransparentBackground, call.Background);
    }

    [Fact]
    public async Task CopyPng_HugeDiagram_ReportsReducedScale()
    {
        var (helper, rasterized) = Create();
        var huge = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 5000 1000\"><rect width=\"10\" height=\"10\"/></svg>";

        var result = await helper.CopyPngAsync(huge, 4f, transparentBackground: false);

        Assert.Equal("Diagram copied as PNG (3.2x: reduced to fit the size limit)", result.Message);
        Assert.Equal(3.2f, Assert.Single(rasterized).Scale, 3);
        Assert.Equal(DiagramClipboardHelper.PngBackgroundColor, rasterized[0].Background);
    }

    [Fact]
    public async Task CopyPng_LegacyOverload_KeepsV13Behaviour()
    {
        var (helper, rasterized) = Create();

        var result = await helper.CopyPngAsync(SimpleSvg);

        Assert.Equal(DiagramClipboardHelper.PngCopiedMessage, result.Message);
        Assert.Equal(2f, result.EffectiveScale);
        Assert.Equal((2f, "#ffffff"), (rasterized[0].Scale, rasterized[0].Background));
    }

    [Fact]
    public async Task CopyPng_Scaled_Failures_UseTheV13Messages()
    {
        var (helper, rasterized) = Create(clipboardSucceeds: false);
        Assert.Equal(DiagramClipboardHelper.PngFailedMessage, (await helper.CopyPngAsync(SimpleSvg, 3f, true)).Message);
        Assert.Equal(DiagramClipboardHelper.NoDiagramMessage, (await helper.CopyPngAsync("nope", 3f, true)).Message);
        Assert.Single(rasterized);
    }

    #endregion

    #region Rasterizer transparent path (SkiaSharp)

    [Fact]
    public void StripRootBackgroundStyle_RemovesOnlyRootBackground()
    {
        var svg = "<svg id=\"m\" style=\"max-width: 200px; background-color: rgb(255, 255, 255);\" viewBox=\"0 0 10 10\">"
                  + "<rect style=\"background-color: red; fill: blue\"/></svg>";

        var stripped = DiagramExportService.StripRootBackgroundStyle(svg);

        Assert.StartsWith("<svg id=\"m\" style=\"max-width: 200px\" viewBox=\"0 0 10 10\">", stripped);
        Assert.Contains("<rect style=\"background-color: red; fill: blue\"/>", stripped);
    }

    [Theory]
    [InlineData("<svg style=\"background:#fff\"><g/></svg>", "<svg><g/></svg>")]
    [InlineData("<svg style='background-color: white; background: none'><g/></svg>", "<svg><g/></svg>")]
    [InlineData("<svg style=\"background-image: url(x.png)\"><g/></svg>", "<svg style=\"background-image: url(x.png)\"><g/></svg>")]
    [InlineData("<svg data-style=\"background:#fff\"><g/></svg>", "<svg data-style=\"background:#fff\"><g/></svg>")]
    [InlineData("<svg><g style=\"background:#fff\"/></svg>", "<svg><g style=\"background:#fff\"/></svg>")]
    [InlineData("<div>no svg</div>", "<div>no svg</div>")]
    [InlineData("", "")]
    public void StripRootBackgroundStyle_Cases(string input, string expected)
    {
        Assert.Equal(expected, DiagramExportService.StripRootBackgroundStyle(input));
    }

    [Theory]
    [InlineData("transparent", true)]
    [InlineData(" Transparent ", true)]
    [InlineData("#ffffff", false)]
    [InlineData(null, false)]
    public void IsTransparent(string? color, bool expected)
    {
        Assert.Equal(expected, DiagramExportService.IsTransparent(color));
    }

    private static DiagramExportService CreateRasterizer()
    {
        var logger = Mock.Of<ILogger>();
        return new DiagramExportService(new ExportService(logger), logger);
    }

    // The diagram only covers the centre; the root style carries a theme background (Mermaid does that)
    private const string CentredSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"40\" viewBox=\"0 0 40 40\" style=\"background-color: #123456;\">"
        + "<rect x=\"15\" y=\"15\" width=\"10\" height=\"10\" fill=\"#ff0000\"/></svg>";

    [Fact]
    public async Task Rasterize_Transparent_TopLeftPixelHasZeroAlpha()
    {
        var png = await CreateRasterizer().RasterizeSvgToPngAsync(CentredSvg, 2f, DiagramExportService.TransparentBackground);

        Assert.NotEmpty(png);
        using var bitmap = SKBitmap.Decode(png);
        Assert.Equal(80, bitmap.Width);
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
        Assert.Equal(0, bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).Alpha);
        var centre = bitmap.GetPixel(40, 40);
        Assert.Equal(255, centre.Alpha);
        Assert.Equal(255, centre.Red);
    }

    [Fact]
    public async Task Rasterize_WithColour_StillPaintsOpaque()
    {
        var png = await CreateRasterizer().RasterizeSvgToPngAsync(CentredSvg, 2f, "#ffffff");

        Assert.NotEmpty(png);
        using var bitmap = SKBitmap.Decode(png);
        Assert.Equal(255, bitmap.GetPixel(0, 0).Alpha);
    }

    #endregion
}
