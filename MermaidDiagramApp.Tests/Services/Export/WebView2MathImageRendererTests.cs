using Xunit;
using Moq;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Tests.Services.Export;

/// <summary>
/// Unit tests for <see cref="WebView2MathImageRenderer"/>.
/// Covers constructor null-guards, argument validation, and the failure path where
/// the WebView wrapper's ExecuteScriptAsync throws and is surfaced as an
/// InvalidOperationException (so the export orchestrator can fall back to literal text).
/// </summary>
/// <remarks>
/// The successful render path casts <see cref="IWebView2Wrapper"/> to the concrete
/// <c>CoreWebView2Wrapper</c> in order to call <c>CapturePreviewAsync</c>, so a pure mock
/// cannot exercise a full successful render. These tests therefore focus on the guards,
/// validation, and the ExecuteScriptAsync-throws path, mirroring the limitation handled by
/// <c>WebView2MermaidImageRendererTests</c>.
/// Requirements: 7.2, 8.1
/// </remarks>
public class WebView2MathImageRendererTests
{
    private readonly Mock<IWebView2Wrapper> _mockWebView;
    private readonly Mock<ILogger> _mockLogger;

    public WebView2MathImageRendererTests()
    {
        _mockWebView = new Mock<IWebView2Wrapper>();
        _mockLogger = new Mock<ILogger>();
    }

    [Fact]
    public void Constructor_WithNullWebView_ThrowsArgumentNullException()
    {
        // Act & Assert
        Assert.Throws<ArgumentNullException>(() =>
            new WebView2MathImageRenderer(null, _mockLogger.Object)
        );
    }

    [Fact]
    public void Constructor_WithNullLogger_ThrowsArgumentNullException()
    {
        // Act & Assert
        Assert.Throws<ArgumentNullException>(() =>
            new WebView2MathImageRenderer(_mockWebView.Object, null)
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RenderToImageAsync_WithNullOrWhitespaceLatex_ThrowsArgumentException(string? latex)
    {
        // Arrange
        var renderer = new WebView2MathImageRenderer(_mockWebView.Object, _mockLogger.Object);
        var outputPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.png");

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await renderer.RenderToImageAsync(
                latex,
                displayMode: false,
                outputPath,
                CancellationToken.None
            )
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RenderToImageAsync_WithNullOrWhitespaceOutputPath_ThrowsArgumentException(string? outputPath)
    {
        // Arrange
        var renderer = new WebView2MathImageRenderer(_mockWebView.Object, _mockLogger.Object);

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await renderer.RenderToImageAsync(
                "E = mc^2",
                displayMode: true,
                outputPath,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RenderToImageAsync_WhenExecuteScriptThrows_ThrowsInvalidOperationException()
    {
        // Arrange: the WebView wrapper fails while executing the render script.
        _mockWebView
            .Setup(w => w.ExecuteScriptAsync(It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("WebView2 is not available"));

        var renderer = new WebView2MathImageRenderer(_mockWebView.Object, _mockLogger.Object);
        var outputPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.png");

        try
        {
            // Act & Assert: failure is surfaced as InvalidOperationException so the
            // export orchestrator can fall back to literal LaTeX text.
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await renderer.RenderToImageAsync(
                    "\\frac{1}{2}",
                    displayMode: false,
                    outputPath,
                    CancellationToken.None
                )
            );

            Assert.Contains("Failed to render math expression", exception.Message);
            _mockWebView.Verify(w => w.ExecuteScriptAsync(It.IsAny<string>()), Times.Once());
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Fact]
    public async Task RenderToImageAsync_WhenExecuteScriptThrows_PreservesInnerException()
    {
        // Arrange
        var innerException = new InvalidOperationException("renderMathForExport not available");
        _mockWebView
            .Setup(w => w.ExecuteScriptAsync(It.IsAny<string>()))
            .ThrowsAsync(innerException);

        var renderer = new WebView2MathImageRenderer(_mockWebView.Object, _mockLogger.Object);
        var outputPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.png");

        try
        {
            // Act
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await renderer.RenderToImageAsync(
                    "x^2",
                    displayMode: true,
                    outputPath,
                    CancellationToken.None
                )
            );

            // Assert: the original WebView failure is preserved as the inner exception
            // and logged for diagnostics.
            Assert.Same(innerException, exception.InnerException);
            _mockLogger.Verify(
                l => l.Log(LogLevel.Error, It.IsAny<string>(), It.IsAny<Exception>(), null),
                Times.AtLeastOnce()
            );
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Fact]
    public async Task RenderToImageAsync_WithAlreadyCancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        var renderer = new WebView2MathImageRenderer(_mockWebView.Object, _mockLogger.Object);
        var outputPath = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.png");

        var cts = new CancellationTokenSource();
        cts.Cancel();

        try
        {
            // Act & Assert
            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                await renderer.RenderToImageAsync(
                    "E = mc^2",
                    displayMode: false,
                    outputPath,
                    cts.Token
                )
            );
        }
        finally
        {
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }
}
