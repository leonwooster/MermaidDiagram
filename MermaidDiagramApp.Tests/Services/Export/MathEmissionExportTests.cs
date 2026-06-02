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
/// Unit tests for task 9.2 — emitting math during Word document generation.
/// Exercises the real <see cref="MarkdigMarkdownParser"/> and real
/// <see cref="MathExpressionExtractor"/> so the AST-span ↔ math-position association is
/// validated end-to-end, with a mocked <see cref="IWordDocumentGenerator"/> to capture
/// the emitted content and a mocked <see cref="IMathImageRenderer"/> that produces real
/// temp PNG files (so the generator's File.Exists checks pass).
/// Requirements: 7.3, 7.4, 8.1
/// </summary>
public class MathEmissionExportTests : IDisposable
{
    private readonly List<string> _createdFiles = new();
    private readonly Mock<IWordDocumentGenerator> _mockWordGenerator = new();
    private readonly Mock<ILogger> _mockLogger = new();

    private MarkdownToWordExportService CreateService(bool renderSucceeds = true)
    {
        var parser = new MarkdigMarkdownParser();
        var extractor = new MathExpressionExtractor();
        var mermaidRenderer = new Mock<IMermaidImageRenderer>().Object;

        var mathRenderer = new Mock<IMathImageRenderer>();
        if (renderSucceeds)
        {
            mathRenderer
                .Setup(m => m.RenderToImageAsync(
                    It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, bool, string, CancellationToken>((latex, display, path, ct) =>
                {
                    // Create a real (tiny) file so the generator's File.Exists check passes.
                    File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
                    _createdFiles.Add(path);
                    return Task.FromResult(path);
                });
        }
        else
        {
            mathRenderer
                .Setup(m => m.RenderToImageAsync(
                    It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("render failed"));
        }

        return new MarkdownToWordExportService(
            parser,
            _mockWordGenerator.Object,
            mermaidRenderer,
            extractor,
            mathRenderer.Object,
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
    public async Task BlockMath_EmitsCenteredImage()
    {
        // Arrange
        var service = CreateService();
        var markdown = "Intro paragraph.\n\n$$\\int_0^1 x\\,dx$$\n\nOutro paragraph.";

        // Act
        var result = await RunExportAsync(service, markdown);

        // Assert — Req 7.3: block math is a standalone, horizontally centered image.
        Assert.True(result.Success);
        _mockWordGenerator.Verify(
            w => w.AddImage(It.IsAny<string>(), It.Is<ImageOptions>(o => o.Alignment == HorizontalAlignment.Center)),
            Times.Once);
        // The surrounding plain paragraphs are still emitted as text.
        _mockWordGenerator.Verify(w => w.AddParagraph("Intro paragraph.", It.IsAny<ParagraphStyle>()), Times.Once);
        _mockWordGenerator.Verify(w => w.AddParagraph("Outro paragraph.", It.IsAny<ParagraphStyle>()), Times.Once);
    }

    [Fact]
    public async Task InlineMath_EmitsParagraphWithInterleavedSegments()
    {
        // Arrange
        var service = CreateService();
        var markdown = "This is inline $E=mc^2$ math here.";

        IReadOnlyList<ParagraphSegment>? captured = null;
        _mockWordGenerator
            .Setup(w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()))
            .Callback<IReadOnlyList<ParagraphSegment>, ParagraphStyle>((segs, _) => captured = segs);

        // Act
        var result = await RunExportAsync(service, markdown);

        // Assert — Req 7.4: paragraph with inline math is emitted via AddParagraphWithInlineImages.
        Assert.True(result.Success);
        _mockWordGenerator.Verify(
            w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()),
            Times.Once);
        // It should never fall back to a plain AddParagraph for this paragraph.
        _mockWordGenerator.Verify(w => w.AddParagraph(It.IsAny<string>(), It.IsAny<ParagraphStyle>()), Times.Never);

        Assert.NotNull(captured);
        // Ordered: "This is inline " (text), inline image, " math here." (text).
        Assert.Equal(3, captured!.Count);
        var s0 = Assert.IsType<TextSegment>(captured[0]);
        Assert.Equal("This is inline ", s0.Text);
        Assert.IsType<InlineImageSegment>(captured[1]);
        var s2 = Assert.IsType<TextSegment>(captured[2]);
        Assert.Equal(" math here.", s2.Text);
    }

    [Fact]
    public async Task FailedBlockMath_EmitsLiteralLatexSource()
    {
        // Arrange — renderer throws, so the block expression has no image.
        var service = CreateService(renderSucceeds: false);
        var markdown = "$$\\badcmd{x}$$";

        // Act
        var result = await RunExportAsync(service, markdown);

        // Assert — Req 8.1: failed block math falls back to the literal LaTeX source as a paragraph.
        Assert.True(result.Success);
        _mockWordGenerator.Verify(w => w.AddImage(It.IsAny<string>(), It.IsAny<ImageOptions>()), Times.Never);
        _mockWordGenerator.Verify(
            w => w.AddParagraph(It.Is<string>(s => s.Contains("\\badcmd{x}")), It.IsAny<ParagraphStyle>()),
            Times.Once);
    }

    [Fact]
    public async Task FailedInlineMath_FallsBackToTextSegment()
    {
        // Arrange — renderer throws, so the inline expression has no image.
        var service = CreateService(renderSucceeds: false);
        var markdown = "Before $E=mc^2$ after.";

        IReadOnlyList<ParagraphSegment>? captured = null;
        _mockWordGenerator
            .Setup(w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()))
            .Callback<IReadOnlyList<ParagraphSegment>, ParagraphStyle>((segs, _) => captured = segs);

        // Act
        var result = await RunExportAsync(service, markdown);

        // Assert — Req 8.1: a failed inline expression becomes a TextSegment carrying the LaTeX source.
        Assert.True(result.Success);
        Assert.NotNull(captured);
        Assert.DoesNotContain(captured!, seg => seg is InlineImageSegment);
        Assert.Contains(captured!, seg => seg is TextSegment ts && ts.Text.Contains("E=mc^2"));
    }

    [Fact]
    public async Task NoMath_UsesPlainParagraphPath()
    {
        // Arrange
        var service = CreateService();
        var markdown = "Just a plain paragraph with no math.";

        // Act
        var result = await RunExportAsync(service, markdown);

        // Assert — non-math paragraphs are unchanged (existing behavior preserved).
        Assert.True(result.Success);
        _mockWordGenerator.Verify(
            w => w.AddParagraph("Just a plain paragraph with no math.", It.IsAny<ParagraphStyle>()),
            Times.Once);
        _mockWordGenerator.Verify(
            w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()),
            Times.Never);
    }

    public void Dispose()
    {
        foreach (var f in _createdFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
        }
    }
}
