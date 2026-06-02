using Xunit;
using Moq;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Math;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Tests.Services.Export;

/// <summary>
/// Example-based unit tests for task 10.2 — export orchestration of math through
/// <see cref="MarkdownToWordExportService"/>. These complement the property tests in
/// <see cref="MathExportPropertyTests"/> and the emission tests in
/// <see cref="MathEmissionExportTests"/> with two concrete end-to-end scenarios:
///
/// <list type="number">
/// <item>A document with one block AND one inline expression renders the math twice and
/// embeds two images (one centered block image + one inline image), with the correct
/// <c>displayMode</c> requested per expression.</item>
/// <item>A single failing expression falls back to literal LaTeX text while the export
/// still succeeds.</item>
/// </list>
///
/// Mirrors the <see cref="MathEmissionExportTests"/> harness (real
/// <see cref="MarkdigMarkdownParser"/> + real <see cref="MathExpressionExtractor"/>, mocked
/// <see cref="IWordDocumentGenerator"/> / <see cref="IMermaidImageRenderer"/> / <see cref="ILogger"/>,
/// and an <see cref="IMathImageRenderer"/> mock that writes real temp PNGs on success). It
/// additionally exposes the math-renderer mock and supports selective per-expression failure
/// so the call count and per-call <c>displayMode</c> can be verified directly.
///
/// Requirements: 7.1, 7.2, 7.3, 7.4, 8.1, 8.2
/// </summary>
public class MathExportOrchestrationTests : IDisposable
{
    private readonly List<string> _createdFiles = new();
    private readonly Mock<IWordDocumentGenerator> _mockWordGenerator = new();
    private readonly Mock<IMermaidImageRenderer> _mockMermaidRenderer = new();
    private readonly Mock<ILogger> _mockLogger = new();
    private readonly Mock<IMathImageRenderer> _mockMathRenderer = new();

    /// <summary>
    /// Builds the service under test with the real parser + extractor and the shared mocks.
    /// </summary>
    /// <param name="shouldFail">
    /// Optional predicate over <c>(latex, displayMode)</c> deciding which expressions the math
    /// renderer should fail (throw) for. When omitted, every render succeeds and writes a real
    /// temp PNG so the generator's <c>File.Exists</c> checks pass.
    /// </param>
    private MarkdownToWordExportService CreateService(Func<string, bool, bool>? shouldFail = null)
    {
        var parser = new MarkdigMarkdownParser();
        var extractor = new MathExpressionExtractor();

        _mockMathRenderer
            .Setup(m => m.RenderToImageAsync(
                It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, bool, string, CancellationToken>((latex, displayMode, path, ct) =>
            {
                if (shouldFail != null && shouldFail(latex, displayMode))
                {
                    return Task.FromException<string>(new InvalidOperationException("render failed"));
                }

                // Write a real (tiny) file so the generator's File.Exists check passes.
                File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
                _createdFiles.Add(path);
                return Task.FromResult(path);
            });

        return new MarkdownToWordExportService(
            parser,
            _mockWordGenerator.Object,
            _mockMermaidRenderer.Object,
            extractor,
            _mockMathRenderer.Object,
            _mockLogger.Object);
    }

    private async Task<ExportResult> RunExportAsync(MarkdownToWordExportService service, string markdown)
    {
        var markdownPath = Path.GetTempFileName();
        var outputPath = Path.GetTempFileName();
        _createdFiles.Add(markdownPath);
        _createdFiles.Add(outputPath);
        return await service.ExportToWordAsync(markdown, markdownPath, outputPath, null, CancellationToken.None);
    }

    [Fact]
    public async Task BlockAndInlineExpressions_RenderTwice_AndEmbedTwoImages()
    {
        // Arrange — one standalone block expression followed by a paragraph with one inline expression.
        var service = CreateService();
        var markdown = "$$\\int_0^1 x\\,dx$$\n\nThis is inline $E=mc^2$ math here.";

        IReadOnlyList<ParagraphSegment>? capturedSegments = null;
        _mockWordGenerator
            .Setup(w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()))
            .Callback<IReadOnlyList<ParagraphSegment>, ParagraphStyle>((segs, _) => capturedSegments = segs);

        // Act
        var result = await RunExportAsync(service, markdown);

        // Assert — Req 7.1/7.2: each expression is identified and rendered to an image exactly once.
        Assert.True(result.Success);
        _mockMathRenderer.Verify(
            m => m.RenderToImageAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        // Req 2/7.2: the block expression was rendered with displayMode == true...
        _mockMathRenderer.Verify(
            m => m.RenderToImageAsync(It.Is<string>(s => s.Contains("\\int")), true, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
        // ...and the inline expression with displayMode == false.
        _mockMathRenderer.Verify(
            m => m.RenderToImageAsync("E=mc^2", false, It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);

        // Req 7.3: the block expression is embedded as a single horizontally-centered image.
        _mockWordGenerator.Verify(
            w => w.AddImage(It.IsAny<string>(), It.Is<ImageOptions>(o => o.Alignment == HorizontalAlignment.Center)),
            Times.Once);

        // Req 7.4: the inline expression is embedded inside one AddParagraphWithInlineImages call,
        // contributing exactly one inline image segment.
        _mockWordGenerator.Verify(
            w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()),
            Times.Once);
        Assert.NotNull(capturedSegments);
        Assert.Single(capturedSegments!.OfType<InlineImageSegment>());

        // Two images embedded total: one centered block image + one inline image.
        var blockImages = 1;
        var inlineImages = capturedSegments!.OfType<InlineImageSegment>().Count();
        Assert.Equal(2, blockImages + inlineImages);
    }

    [Fact]
    public async Task OneFailingExpression_YieldsLiteralText_WithSuccessfulExport()
    {
        // Arrange — block expression succeeds, inline expression fails to render.
        // The renderer throws only for the inline (displayMode == false) expression.
        var service = CreateService(shouldFail: (latex, displayMode) => !displayMode);
        var markdown = "$$\\int_0^1 x\\,dx$$\n\nThis is inline $E=mc^2$ math here.";

        IReadOnlyList<ParagraphSegment>? capturedSegments = null;
        _mockWordGenerator
            .Setup(w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()))
            .Callback<IReadOnlyList<ParagraphSegment>, ParagraphStyle>((segs, _) => capturedSegments = segs);

        // Act
        var result = await RunExportAsync(service, markdown);

        // Assert — Req 8.2: a single render failure does not abort the export; a document is still produced.
        Assert.True(result.Success);

        // Req 8.1: the failed inline expression falls back to its literal LaTeX source as a text segment
        // (no inline image is emitted for it).
        Assert.NotNull(capturedSegments);
        Assert.DoesNotContain(capturedSegments!, seg => seg is InlineImageSegment);
        Assert.Contains(capturedSegments!, seg => seg is TextSegment ts && ts.Text.Contains("E=mc^2"));

        // The successful block expression is still embedded as a centered image.
        _mockWordGenerator.Verify(
            w => w.AddImage(It.IsAny<string>(), It.Is<ImageOptions>(o => o.Alignment == HorizontalAlignment.Center)),
            Times.Once);
    }

    public void Dispose()
    {
        foreach (var f in _createdFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }
    }
}
