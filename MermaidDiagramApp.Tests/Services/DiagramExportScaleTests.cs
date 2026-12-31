using Moq;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using SkiaSharp;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// High-DPI PNG export: the vector rasterizer produces exactly SVG size × scale pixels (1x/2x/3x)
/// on the theme background, instead of upscaling a screenshot.
/// </summary>
public class DiagramExportScaleTests
{
    private const string Svg =
        @"<svg width=""100"" height=""50"" viewBox=""0 0 100 50"" xmlns=""http://www.w3.org/2000/svg""><rect x=""10"" y=""10"" width=""20"" height=""20"" fill=""blue""/></svg>";

    private static DiagramExportService CreateService(Mock<IExportService>? exportService = null)
    {
        exportService ??= new Mock<IExportService>();
        exportService.Setup(s => s.AddBackgroundToSvg(It.IsAny<string>())).Returns((string svg) => svg);
        exportService.Setup(s => s.AddBackgroundToSvg(It.IsAny<string>(), It.IsAny<string>())).Returns((string svg, string _) => svg);
        return new DiagramExportService(exportService.Object, new Mock<ILogger>().Object);
    }

    [Theory]
    [InlineData(1f, 100, 50)]
    [InlineData(2f, 200, 100)]
    [InlineData(3f, 300, 150)]
    [InlineData(2.5f, 250, 125)]
    public async Task Rasterize_ProducesSvgSizeTimesScale(float scale, int width, int height)
    {
        var png = await CreateService().RasterizeSvgToPngAsync(Svg, scale, "#ffffff");

        using var bitmap = SKBitmap.Decode(png);
        Assert.Equal(width, bitmap.Width);
        Assert.Equal(height, bitmap.Height);
    }

    [Fact]
    public async Task Rasterize_UsesRequestedBackground_AndIsCrispAtEdges()
    {
        var png = await CreateService().RasterizeSvgToPngAsync(Svg, 3f, "#ffffff");

        using var bitmap = SKBitmap.Decode(png);
        Assert.Equal(new SKColor(255, 255, 255), bitmap.GetPixel(2, 2));          // background
        Assert.Equal(new SKColor(0, 0, 255), bitmap.GetPixel(45, 45));            // inside the rect (15,15 in SVG units)
        // Vector rendering: the rect edge at x = 10*3 = 30 is sharp (no 3-pixel blur from upscaling)
        Assert.Equal(new SKColor(255, 255, 255), bitmap.GetPixel(29, 45));
        Assert.Equal(new SKColor(0, 0, 255), bitmap.GetPixel(30, 45));
    }

    [Fact]
    public async Task Rasterize_WithColor_PassesColorToSvgBackground()
    {
        var exportService = new Mock<IExportService>();
        var service = CreateService(exportService);

        await service.RasterizeSvgToPngAsync(Svg, 1f, "#202020");

        exportService.Verify(s => s.AddBackgroundToSvg(Svg, "#202020"), Times.Once);
        exportService.Verify(s => s.AddBackgroundToSvg(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void AddBackgroundToSvg_WithColorAndViewBox_CoversViewBox()
    {
        var service = new ExportService(new Mock<ILogger>().Object);

        var result = service.AddBackgroundToSvg(@"<svg width=""100%"" viewBox=""-8 -8 316 216""><g/></svg>", "#ffffff");

        Assert.Contains(@"<rect x=""-8"" y=""-8"" width=""316"" height=""216"" fill=""#ffffff""/>", result);
    }

    [Theory]
    [InlineData("\"><script>")]
    [InlineData("")]
    public void AddBackgroundToSvg_RejectsUnsafeColor(string color)
    {
        var service = new ExportService(new Mock<ILogger>().Object);

        var result = service.AddBackgroundToSvg(@"<svg width=""10"" height=""10""></svg>", color);

        Assert.Contains(@"fill=""#222222""", result);
        Assert.DoesNotContain("<script>", result);
    }
}
