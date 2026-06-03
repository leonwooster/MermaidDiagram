using Xunit;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Math;
using Moq;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Tests.Services.Export;

// Feature: word-math-equations, Property 3: Paragraph source order preservation

/// <summary>
/// Property-based tests for paragraph source order preservation in MarkdownToWordExportService.
/// 
/// Property 3: For any paragraph containing a mix of N text segments and M inline math
/// expressions, the Export Service SHALL produce a Word paragraph with exactly N + M segments
/// in the same order as they appear in the source.
/// 
/// Approach: Generate paragraphs with interleaved text and inline math ($...$), parse with
/// the real Markdig parser (UseAdvancedExtensions produces MathInline nodes within paragraphs),
/// process via the export service, and capture the segments list passed to AddParagraphWithMath.
/// Verify that segments preserve source order and total count matches expected.
/// 
/// **Validates: Requirements 2.2**
/// </summary>
public class MathEquationExportParagraphOrderPropertyTests
{
    /// <summary>
    /// Generates a safe text word (no $ signs, no newlines, no whitespace-only).
    /// </summary>
    private static string GenerateSafeWord(int seed, int minLength = 2, int maxLength = 10)
    {
        var safeChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var random = new System.Random(seed);
        var length = random.Next(minLength, maxLength);
        return new string(Enumerable.Range(0, length)
            .Select(_ => safeChars[random.Next(safeChars.Length)])
            .ToArray());
    }

    /// <summary>
    /// Generates a safe LaTeX expression that won't interfere with Markdig's inline math parsing.
    /// Avoids $, newlines, and ensures non-empty after trimming.
    /// </summary>
    private static string GenerateSafeLatex(int seed, int minLength = 1, int maxLength = 15)
    {
        var safeChars = "abcdefghijklmnopqrstuvwxyz0123456789+=^_{}()";
        var random = new System.Random(seed);
        var length = random.Next(minLength, maxLength);
        return new string(Enumerable.Range(0, length)
            .Select(_ => safeChars[random.Next(safeChars.Length)])
            .ToArray());
    }

    /// <summary>
    /// Property 3: Paragraph source order preservation — single inline math with surrounding text.
    /// For a paragraph "text1 $latex$ text2", the segments passed to AddParagraphWithMath SHALL be
    /// [TextMathSegment, InlineMathSegment, TextMathSegment] in that order.
    /// 
    /// **Validates: Requirements 2.2**
    /// </summary>
    [Property(MaxTest = 25)]
    public void ParagraphSourceOrder_SingleInlineMath_PreservesOrder(PositiveInt seed)
    {
        var textBefore = GenerateSafeWord(seed.Get, 3, 8);
        var latex = GenerateSafeLatex(seed.Get + 100, 2, 10);
        var textAfter = GenerateSafeWord(seed.Get + 200, 3, 8);

        // Build a paragraph with text, inline math, and more text
        var markdown = $"{textBefore} ${latex}$ {textAfter}";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // Capture the segments passed to AddParagraphWithMath
        IReadOnlyList<MathParagraphSegment>? capturedSegments = null;
        mockWordGenerator
            .Setup(w => w.AddParagraphWithMath(It.IsAny<IReadOnlyList<MathParagraphSegment>>()))
            .Callback<IReadOnlyList<MathParagraphSegment>>(segments =>
            {
                capturedSegments = segments;
            });
        mockWordGenerator.Setup(w => w.CreateDocument(It.IsAny<string>()));
        mockWordGenerator.Setup(w => w.Save());
        mockWordGenerator.Setup(w => w.Dispose());

        // No OMML converter — forces InlineMathSegment with null OMML (fallback)
        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            // Assert: AddParagraphWithMath was called
            Assert.NotNull(capturedSegments);

            // Expected order: [text, math, text] = 3 segments
            Assert.Equal(3, capturedSegments!.Count);

            // First segment is text containing textBefore
            Assert.IsType<TextMathSegment>(capturedSegments[0]);
            Assert.Contains(textBefore, ((TextMathSegment)capturedSegments[0]).Text);

            // Second segment is the inline math
            Assert.IsType<InlineMathSegment>(capturedSegments[1]);
            Assert.Equal(latex, ((InlineMathSegment)capturedSegments[1]).LatexFallback);

            // Third segment is text containing textAfter
            Assert.IsType<TextMathSegment>(capturedSegments[2]);
            Assert.Contains(textAfter, ((TextMathSegment)capturedSegments[2]).Text);
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 3: Paragraph source order preservation — two inline math expressions.
    /// For "text1 $latex1$ text2 $latex2$ text3", segments SHALL be
    /// [text, math, text, math, text] in that order, preserving source order.
    /// 
    /// **Validates: Requirements 2.2**
    /// </summary>
    [Property(MaxTest = 25)]
    public void ParagraphSourceOrder_TwoInlineMath_PreservesOrder(PositiveInt seed)
    {
        var text1 = GenerateSafeWord(seed.Get, 3, 8);
        var latex1 = GenerateSafeLatex(seed.Get + 100, 2, 10);
        var text2 = GenerateSafeWord(seed.Get + 200, 3, 8);
        var latex2 = GenerateSafeLatex(seed.Get + 300, 2, 10);
        var text3 = GenerateSafeWord(seed.Get + 400, 3, 8);

        // Build a paragraph: text $math$ text $math$ text
        var markdown = $"{text1} ${latex1}$ {text2} ${latex2}$ {text3}";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        IReadOnlyList<MathParagraphSegment>? capturedSegments = null;
        mockWordGenerator
            .Setup(w => w.AddParagraphWithMath(It.IsAny<IReadOnlyList<MathParagraphSegment>>()))
            .Callback<IReadOnlyList<MathParagraphSegment>>(segments =>
            {
                capturedSegments = segments;
            });
        mockWordGenerator.Setup(w => w.CreateDocument(It.IsAny<string>()));
        mockWordGenerator.Setup(w => w.Save());
        mockWordGenerator.Setup(w => w.Dispose());

        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            Assert.NotNull(capturedSegments);

            // Expected: [text, math, text, math, text] = 5 segments
            Assert.Equal(5, capturedSegments!.Count);

            // Verify segment types alternate: text, math, text, math, text
            Assert.IsType<TextMathSegment>(capturedSegments[0]);
            Assert.IsType<InlineMathSegment>(capturedSegments[1]);
            Assert.IsType<TextMathSegment>(capturedSegments[2]);
            Assert.IsType<InlineMathSegment>(capturedSegments[3]);
            Assert.IsType<TextMathSegment>(capturedSegments[4]);

            // Verify math segments contain the correct LaTeX in order
            Assert.Equal(latex1, ((InlineMathSegment)capturedSegments[1]).LatexFallback);
            Assert.Equal(latex2, ((InlineMathSegment)capturedSegments[3]).LatexFallback);

            // Verify text segments contain expected text in order
            Assert.Contains(text1, ((TextMathSegment)capturedSegments[0]).Text);
            Assert.Contains(text2, ((TextMathSegment)capturedSegments[2]).Text);
            Assert.Contains(text3, ((TextMathSegment)capturedSegments[4]).Text);
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 3: Paragraph source order preservation — variable number of math expressions.
    /// For any paragraph with N text segments and M inline math expressions (where M is between
    /// 1 and 4), the output SHALL have exactly N + M segments in source order, where N = M + 1
    /// (since text surrounds each math expression).
    /// 
    /// **Validates: Requirements 2.2**
    /// </summary>
    [Property(MaxTest = 25)]
    public void ParagraphSourceOrder_VariableMathCount_SegmentCountMatchesExpected(PositiveInt seed)
    {
        var random = new System.Random(seed.Get);
        var mathCount = random.Next(1, 5); // 1 to 4 inline math expressions

        // Build interleaved text and math: text $math$ text $math$ ... text
        var parts = new List<string>();
        var expectedLatexOrder = new List<string>();
        var expectedTextOrder = new List<string>();

        for (int i = 0; i <= mathCount; i++)
        {
            var text = GenerateSafeWord(seed.Get + i * 100, 3, 8);
            expectedTextOrder.Add(text);
            parts.Add(text);

            if (i < mathCount)
            {
                var latex = GenerateSafeLatex(seed.Get + i * 100 + 50, 2, 10);
                expectedLatexOrder.Add(latex);
                parts.Add($"${latex}$");
            }
        }

        var markdown = string.Join(" ", parts);

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        IReadOnlyList<MathParagraphSegment>? capturedSegments = null;
        mockWordGenerator
            .Setup(w => w.AddParagraphWithMath(It.IsAny<IReadOnlyList<MathParagraphSegment>>()))
            .Callback<IReadOnlyList<MathParagraphSegment>>(segments =>
            {
                capturedSegments = segments;
            });
        mockWordGenerator.Setup(w => w.CreateDocument(It.IsAny<string>()));
        mockWordGenerator.Setup(w => w.Save());
        mockWordGenerator.Setup(w => w.Dispose());

        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            Assert.NotNull(capturedSegments);

            // Total segments = textCount + mathCount = (mathCount + 1) + mathCount = 2*mathCount + 1
            var expectedTotalSegments = 2 * mathCount + 1;
            Assert.Equal(expectedTotalSegments, capturedSegments!.Count);

            // Verify alternating pattern: text, math, text, math, ..., text
            for (int i = 0; i < capturedSegments.Count; i++)
            {
                if (i % 2 == 0)
                {
                    // Even indices are text segments
                    Assert.IsType<TextMathSegment>(capturedSegments[i]);
                }
                else
                {
                    // Odd indices are math segments
                    Assert.IsType<InlineMathSegment>(capturedSegments[i]);
                }
            }

            // Verify math segments preserve source order (correct LaTeX in each position)
            var mathSegments = capturedSegments
                .OfType<InlineMathSegment>()
                .ToList();
            Assert.Equal(mathCount, mathSegments.Count);

            for (int i = 0; i < mathCount; i++)
            {
                Assert.Equal(expectedLatexOrder[i], mathSegments[i].LatexFallback);
            }
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 3: Paragraph source order preservation — math at paragraph boundaries.
    /// When inline math appears at the start or end of a paragraph (e.g., "$latex$ text" or
    /// "text $latex$"), the segments SHALL still preserve the relative order.
    /// 
    /// **Validates: Requirements 2.2**
    /// </summary>
    [Property(MaxTest = 25)]
    public void ParagraphSourceOrder_MathAtBoundaries_PreservesRelativeOrder(PositiveInt seed)
    {
        var latex1 = GenerateSafeLatex(seed.Get, 2, 10);
        var text = GenerateSafeWord(seed.Get + 100, 3, 8);
        var latex2 = GenerateSafeLatex(seed.Get + 200, 2, 10);

        // Paragraph starts with math, has text in middle, ends with math
        var markdown = $"${latex1}$ {text} ${latex2}$";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        IReadOnlyList<MathParagraphSegment>? capturedSegments = null;
        mockWordGenerator
            .Setup(w => w.AddParagraphWithMath(It.IsAny<IReadOnlyList<MathParagraphSegment>>()))
            .Callback<IReadOnlyList<MathParagraphSegment>>(segments =>
            {
                capturedSegments = segments;
            });
        mockWordGenerator.Setup(w => w.CreateDocument(It.IsAny<string>()));
        mockWordGenerator.Setup(w => w.Save());
        mockWordGenerator.Setup(w => w.Dispose());

        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            Assert.NotNull(capturedSegments);

            // Verify the math segments are in the correct relative order
            var mathSegments = capturedSegments!
                .OfType<InlineMathSegment>()
                .ToList();

            Assert.Equal(2, mathSegments.Count);
            Assert.Equal(latex1, mathSegments[0].LatexFallback);
            Assert.Equal(latex2, mathSegments[1].LatexFallback);

            // Verify that the first math segment appears before the text,
            // and the second math segment appears after the text
            int firstMathIdx = -1, textIdx = -1, secondMathIdx = -1;
            int mathSeen = 0;
            for (int i = 0; i < capturedSegments.Count; i++)
            {
                if (capturedSegments[i] is InlineMathSegment ims)
                {
                    if (mathSeen == 0) firstMathIdx = i;
                    else secondMathIdx = i;
                    mathSeen++;
                }
                else if (capturedSegments[i] is TextMathSegment tms && tms.Text.Contains(text))
                {
                    textIdx = i;
                }
            }

            // Source order: math1, text, math2
            Assert.True(firstMathIdx < textIdx, "First math should appear before text in segments");
            Assert.True(textIdx < secondMathIdx, "Text should appear before second math in segments");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }
}
