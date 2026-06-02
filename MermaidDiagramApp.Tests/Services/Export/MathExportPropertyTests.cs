using Xunit;
using FsCheck;
using FsCheck.Xunit;
using Moq;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Math;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Tests.Services.Export;

/// <summary>
/// Property-based tests for the Word-export math behavior of
/// <see cref="MarkdownToWordExportService"/>.
///
/// These cover the two export correctness properties defined in the
/// latex-math-rendering design document (Properties 6 and 7). Each test exercises the
/// REAL <see cref="MarkdigMarkdownParser"/> and REAL <see cref="MathExpressionExtractor"/>
/// so the AST-span ↔ math-position association runs end-to-end, with a mocked
/// <see cref="IWordDocumentGenerator"/> (to capture emitted content) and a mocked
/// <see cref="IMathImageRenderer"/> (to deterministically fail a chosen subset of renders
/// while producing real temp PNGs for the rest). No Mermaid is involved.
///
/// Inputs are constructed inside each test from FsCheck-generated primitives so the
/// math content of the generated document is fully known, keeping the properties meaningful.
/// </summary>
public class MathExportPropertyTests
{
    /// <summary>Simple, non-empty LaTeX bodies used to build generated documents.</summary>
    private static readonly string[] Templates = { "x", "a+b", "E=mc^2" };

    /// <summary>Upper bound on generated expressions per document to keep each run fast.</summary>
    private const int MaxExpressions = 8;

    /// <summary>
    /// Feature: latex-math-rendering, Property 6: Export degrades gracefully on render failure
    ///
    /// For any set of math expressions where a subset fail to render to images, the export
    /// still produces a Word document, and each failed expression is represented by its
    /// original LaTeX source text (emitted either via AddParagraph for block fallback or as a
    /// TextSegment inside an AddParagraphWithInlineImages call for inline fallback).
    /// Validates: Requirements 8.1, 8.2
    /// </summary>
    [Property(MaxTest = 100)]
    public async Task ExportDegradesGracefullyOnRenderFailure(int[]? rawSpecs, int failSeed)
    {
        // Arrange: build a document with a known set of math expressions, and decide which of
        // them the renderer will fail on (a randomly-chosen subset derived from failSeed).
        var markdown = BuildMarkdown(rawSpecs);
        var extractor = new MathExpressionExtractor();
        var expressions = extractor.Extract(markdown);

        var fails = new bool[expressions.Count];
        uint seed = unchecked((uint)failSeed);
        for (int k = 0; k < fails.Length; k++)
        {
            fails[k] = ((seed >> (k & 31)) & 1u) == 1u;
        }

        var parser = new MarkdigMarkdownParser();
        var mockGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();
        var mockMathRenderer = new Mock<IMathImageRenderer>();

        // Capture every plain paragraph (block-math fallback lands here).
        var addParagraphTexts = new List<string>();
        mockGenerator
            .Setup(w => w.AddParagraph(It.IsAny<string>(), It.IsAny<ParagraphStyle>()))
            .Callback<string, ParagraphStyle>((text, _) => addParagraphTexts.Add(text));

        // Capture every text segment of every inline-image paragraph (inline-math fallback lands here).
        var inlineTextSegments = new List<string>();
        mockGenerator
            .Setup(w => w.AddParagraphWithInlineImages(It.IsAny<IReadOnlyList<ParagraphSegment>>(), It.IsAny<ParagraphStyle>()))
            .Callback<IReadOnlyList<ParagraphSegment>, ParagraphStyle>((segments, _) =>
            {
                foreach (var segment in segments)
                {
                    if (segment is TextSegment ts)
                    {
                        inlineTextSegments.Add(ts.Text);
                    }
                }
            });

        // The renderer fails (throws) for the chosen subset and writes a real temp PNG otherwise.
        // Calls arrive in extraction (source) order, so the call index aligns with the fails array.
        int callIndex = 0;
        var createdFiles = new List<string>();
        mockMathRenderer
            .Setup(m => m.RenderToImageAsync(
                It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, bool, string, CancellationToken>((latex, displayMode, outputPath, ct) =>
            {
                int idx = callIndex++;
                if (idx < fails.Length && fails[idx])
                {
                    return Task.FromException<string>(new InvalidOperationException("simulated render failure"));
                }

                File.WriteAllBytes(outputPath, PngMagic);
                createdFiles.Add(outputPath);
                return Task.FromResult(outputPath);
            });

        var service = new MarkdownToWordExportService(
            parser,
            mockGenerator.Object,
            mockMermaidRenderer.Object,
            extractor,
            mockMathRenderer.Object,
            mockLogger.Object);

        var markdownPath = Path.GetTempFileName();
        var outputPath2 = Path.GetTempFileName();

        try
        {
            // Act
            var result = await service.ExportToWordAsync(
                markdown, markdownPath, outputPath2, null, CancellationToken.None);

            // Assert: a document is still produced even when a subset of renders failed (Req 8.2).
            Assert.True(result.Success, $"Export should still produce a document. Error: {result.ErrorMessage}");

            // Assert: every failed expression's literal LaTeX source was emitted as text (Req 8.1).
            for (int k = 0; k < expressions.Count; k++)
            {
                if (!fails[k])
                {
                    continue;
                }

                var latex = expressions[k].Latex;
                bool emitted =
                    addParagraphTexts.Any(t => t != null && t.Contains(latex)) ||
                    inlineTextSegments.Any(t => t != null && t.Contains(latex));

                Assert.True(
                    emitted,
                    $"Failed expression '{latex}' (index {k}) should appear as its literal LaTeX source text. Markdown:\n{markdown}");
            }
        }
        finally
        {
            TryDelete(markdownPath);
            TryDelete(outputPath2);
            foreach (var f in createdFiles)
            {
                TryDelete(f);
            }
        }
    }

    /// <summary>
    /// Feature: latex-math-rendering, Property 7: Temporary math images are always cleaned up
    ///
    /// For any export run (all-success OR mixed success/failure), after completion every
    /// temporary math image file the service created has been deleted. The mock records every
    /// outputPath the service asks it to write (the exact temp path the service generated and
    /// tracks for cleanup); successful renders actually create that file so there is something
    /// to delete. After export, none of the recorded temp paths still exist on disk.
    /// Validates: Requirements 7.5
    /// </summary>
    [Property(MaxTest = 100)]
    public async Task TemporaryMathImagesAreAlwaysCleanedUp(int[]? rawSpecs, int failSeed)
    {
        var markdown = BuildMarkdown(rawSpecs);

        // Run for an all-success input...
        await AssertTempImagesCleanedUp(markdown, _ => false);

        // ...and for a mixed success/failure input (subset chosen from failSeed).
        uint seed = unchecked((uint)failSeed);
        await AssertTempImagesCleanedUp(markdown, idx => ((seed >> (idx & 31)) & 1u) == 1u);
    }

    /// <summary>
    /// Runs a single export with the REAL parser + extractor, a mocked generator, and a math
    /// renderer that records every temp path it is asked to write (creating the file for
    /// successes). Asserts the export succeeds and that none of the recorded temp paths survive.
    /// </summary>
    private static async Task AssertTempImagesCleanedUp(string markdown, Func<int, bool> failAt)
    {
        var parser = new MarkdigMarkdownParser();
        var extractor = new MathExpressionExtractor();
        var mockGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();
        var mockMathRenderer = new Mock<IMathImageRenderer>();

        int callIndex = 0;
        var recordedPaths = new List<string>();
        mockMathRenderer
            .Setup(m => m.RenderToImageAsync(
                It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, bool, string, CancellationToken>((latex, displayMode, outputPath, ct) =>
            {
                int idx = callIndex++;
                // Record the temp path the service generated; this is exactly what it will clean up.
                recordedPaths.Add(outputPath);

                if (failAt(idx))
                {
                    return Task.FromException<string>(new InvalidOperationException("simulated render failure"));
                }

                File.WriteAllBytes(outputPath, PngMagic);
                return Task.FromResult(outputPath);
            });

        var service = new MarkdownToWordExportService(
            parser,
            mockGenerator.Object,
            mockMermaidRenderer.Object,
            extractor,
            mockMathRenderer.Object,
            mockLogger.Object);

        var markdownPath = Path.GetTempFileName();
        var outputPath = Path.GetTempFileName();

        try
        {
            var result = await service.ExportToWordAsync(
                markdown, markdownPath, outputPath, null, CancellationToken.None);

            Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

            // Req 7.5 — every temporary math image the service created must have been deleted.
            foreach (var path in recordedPaths)
            {
                Assert.False(
                    File.Exists(path),
                    $"Temporary math image should have been cleaned up after export: {path}");
            }
        }
        finally
        {
            TryDelete(markdownPath);
            TryDelete(outputPath);
            foreach (var path in recordedPaths)
            {
                TryDelete(path);
            }
        }
    }

    /// <summary>The first four bytes of a PNG file; enough to satisfy a File.Exists check.</summary>
    private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47 };

    /// <summary>
    /// Builds a Markdown document from the generated specs. Each spec contributes one paragraph
    /// that is either a standalone block expression (<c>$$latex$$</c>) or an inline expression
    /// surrounded by text (<c>before $latex$ after</c>). The document always starts with a plain
    /// intro paragraph so it is non-empty even when no specs are supplied. Surrounding words
    /// ("before"/"after"/"intro") deliberately contain none of the template LaTeX bodies, so a
    /// template only appears as emitted text when it is used as a literal-source fallback.
    /// </summary>
    private static string BuildMarkdown(int[]? rawSpecs)
    {
        var specs = rawSpecs ?? Array.Empty<int>();
        var sb = new StringBuilder();
        sb.Append("Intro paragraph here.");

        int count = 0;
        foreach (var spec in specs)
        {
            if (count >= MaxExpressions)
            {
                break;
            }

            count++;
            int templateIndex = ((spec % Templates.Length) + Templates.Length) % Templates.Length;
            bool isBlock = ((((spec / Templates.Length) % 2) + 2) % 2) == 0;
            var latex = Templates[templateIndex];

            sb.Append("\n\n");
            if (isBlock)
            {
                sb.Append("$$").Append(latex).Append("$$");
            }
            else
            {
                sb.Append("before $").Append(latex).Append("$ after");
            }
        }

        return sb.ToString();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
