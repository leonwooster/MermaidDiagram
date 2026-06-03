using Xunit;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using Moq;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Tests.Services.Export;

/// <summary>
/// A test double that overrides ConvertToOmml to always return null,
/// simulating a converter that fails on all inputs.
/// </summary>
internal sealed class AlwaysFailingConverter : MermaidDiagramApp.Services.Export.LatexToOmmlConverter
{
    public AlwaysFailingConverter(ILogger logger) : base(logger, skipXslLoad: true) { }

    public override string? ConvertToOmml(string latex, bool displayMode) => null;
}
// Feature: word-math-equations, Property 1: Math node extraction preserves LaTeX content

/// <summary>
/// Property-based tests for math equation export in MarkdownToWordExportService.
/// 
/// Property 1: For any Markdown with math expressions, the LaTeX string passed to the
/// converter SHALL be identical to the content between delimiters.
/// 
/// Approach: Generate random LaTeX strings, wrap in $$...$$ block math delimiters,
/// parse with the real Markdig parser (UseAdvancedExtensions produces MathBlock nodes),
/// process via the export service. Since the LatexToOmmlConverter is null (not provided),
/// the fallback path emits the exact LaTeX as italic text — we verify that the
/// AddParagraph call receives the exact original LaTeX content.
/// 
/// **Validates: Requirements 1.1, 2.1**
/// </summary>
public class MathEquationExportPropertyTests
{
    /// <summary>
    /// Generates a non-empty LaTeX string from safe characters that won't interfere
    /// with Markdown/math delimiter parsing. The string has no leading/trailing whitespace
    /// (since Markdig trims the content between $$ delimiters).
    /// </summary>
    private static string GenerateSafeLatex(int seed, int minLength = 1, int maxLength = 50)
    {
        var safeChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-*/=^_{}()\\.,;:!?<>";
        var random = new System.Random(seed);
        var length = random.Next(minLength, maxLength);
        var result = new string(Enumerable.Range(0, length)
            .Select(_ => safeChars[random.Next(safeChars.Length)])
            .ToArray());
        return result;
    }

    /// <summary>
    /// Property 1: Math node extraction preserves LaTeX content (block math).
    /// For any single-line LaTeX string wrapped in $$...$$, when processed by the export
    /// service (without an OMML converter), the fallback AddParagraph call SHALL receive
    /// the exact LaTeX content that was between the $$ delimiters.
    /// 
    /// **Validates: Requirements 1.1, 2.1**
    /// </summary>
    [Property(MaxTest = 25)]
    public void MathNodeExtraction_PreservesBlockLatexContent(NonEmptyString latexInput)
    {
        // Get the raw string and sanitize: remove newlines, $, and null chars
        // to avoid interfering with math delimiter parsing. Also trim since
        // Markdig's MathBlock parser trims content between delimiters.
        var latex = latexInput.Get
            .Replace("\n", "")
            .Replace("\r", "")
            .Replace("$", "")
            .Replace("\0", "")
            .Trim();

        // Skip degenerate inputs
        if (string.IsNullOrWhiteSpace(latex))
            return;

        // Arrange: Create markdown with block math
        var markdown = $"$$\n{latex}\n$$";

        // Use the real Markdig parser so we get actual MathBlock AST nodes
        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // Do NOT provide LatexToOmmlConverter — this forces the fallback path,
        // which emits the LaTeX as italic text via AddParagraph
        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        // Act: Run the export pipeline
        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            var result = service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            // Assert: The word generator should have been called with AddParagraph
            // containing the exact LaTeX content (italic fallback).
            // We verify using It.IsAny<ParagraphStyle> first, then check content matches.
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    latex,
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Once(),
                $"Expected AddParagraph to be called with exact LaTeX content: '{latex}'");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 1 (variant): Math node extraction preserves LaTeX content with safe math characters.
    /// Uses a generator that produces strings from a safe character set typically found in LaTeX,
    /// ensuring the property holds for realistic math content.
    /// 
    /// **Validates: Requirements 1.1, 2.1**
    /// </summary>
    [Property(MaxTest = 25)]
    public void MathNodeExtraction_PreservesLatexContent_SafeCharacters(PositiveInt seed)
    {
        // Generate a LaTeX-like string from safe characters (no leading/trailing whitespace)
        var latex = GenerateSafeLatex(seed.Get);

        // Arrange: Create markdown with block math
        var markdown = $"$$\n{latex}\n$$";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            var result = service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            // Assert: AddParagraph called with exact LaTeX (italic fallback since no converter)
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    latex,
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Once(),
                $"Expected AddParagraph with exact LaTeX '{latex}' in italic style");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 1 (with context): Math node extraction preserves LaTeX content when math block
    /// appears within surrounding document content. Verifies that the exact LaTeX between
    /// delimiters is what gets emitted, regardless of surrounding text.
    /// 
    /// **Validates: Requirements 1.1, 2.1**
    /// </summary>
    [Property(MaxTest = 25)]
    public void MathNodeExtraction_PreservesLatexContent_WithSurroundingText(PositiveInt seed)
    {
        // Generate LaTeX content using safe characters (no leading/trailing whitespace)
        var latex = GenerateSafeLatex(seed.Get, 1, 40);

        // Arrange: Create markdown with block math in context of other text
        var markdown = $"# Title\n\nSome text before.\n\n$$\n{latex}\n$$\n\nSome text after.";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // No OMML converter — forces the fallback path which emits the latex as italic
        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            var result = service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            // Assert: The LaTeX content emitted via fallback is exactly what was between $$...$$
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    latex,
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Once(),
                $"Expected italic fallback with exact LaTeX: '{latex}'");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    // =========================================================================
    // Feature: word-math-equations, Property 2: Display mode routing by node type
    // =========================================================================

    /// <summary>
    /// Property 2: Display mode routing by node type (MathBlock → block path)
    /// For any MathBlock node (created from $$...$$ delimiters), the Export Service SHALL
    /// route it through the block math processing path. When the converter is unavailable,
    /// this means AddParagraph is called with italic style (the block math fallback), and
    /// AddMathEquation is NEVER called with displayMode=false.
    /// 
    /// This verifies that MathBlock nodes are always handled as block-level (display) math
    /// rather than inline math — the routing invariant at the heart of Property 2.
    /// 
    /// **Validates: Requirements 1.2, 1.3, 2.3**
    /// </summary>
    [Property(MaxTest = 25)]
    public void DisplayModeRouting_MathBlock_RoutedAsBlockMath_NeverAsInline(PositiveInt seed)
    {
        // Generate LaTeX content
        var latex = GenerateSafeLatex(seed.Get, 1, 30);

        // Arrange: wrap LaTeX in $$ delimiters to create a MathBlock
        var markdown = $"$$\n{latex}\n$$";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // Track all calls to verify routing
        var addMathEquationCalls = new List<(string omml, bool displayMode)>();
        var addParagraphWithMathCalls = new List<IReadOnlyList<MathParagraphSegment>>();

        mockWordGenerator
            .Setup(w => w.AddMathEquation(It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, bool>((omml, displayMode) =>
            {
                addMathEquationCalls.Add((omml, displayMode));
            });
        mockWordGenerator
            .Setup(w => w.AddParagraphWithMath(It.IsAny<IReadOnlyList<MathParagraphSegment>>()))
            .Callback<IReadOnlyList<MathParagraphSegment>>(segments =>
            {
                addParagraphWithMathCalls.Add(segments);
            });
        mockWordGenerator.Setup(w => w.CreateDocument(It.IsAny<string>()));
        mockWordGenerator.Setup(w => w.Save());
        mockWordGenerator.Setup(w => w.Dispose());

        // No OMML converter — forces the fallback path which emits italic text
        // The key assertion is about ROUTING: block math goes to the block path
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

            // Assert: MathBlock NEVER triggers inline math path (AddParagraphWithMath)
            Assert.Empty(addParagraphWithMathCalls);

            // Assert: Any AddMathEquation calls (if converter were available) would use displayMode=true
            // With null converter, no AddMathEquation calls occur, but we verify no displayMode=false
            Assert.DoesNotContain(addMathEquationCalls, call => call.displayMode == false);

            // Assert: The block math fallback (AddParagraph with italic) was called,
            // proving the MathBlock was routed through ProcessMathBlock
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    latex,
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Once(),
                $"MathBlock with LaTeX '{latex}' should be routed through the block math path (italic fallback)");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 2 (multiple blocks variant): Display mode routing by node type
    /// For any document with multiple MathBlock nodes, ALL are routed through the
    /// block math processing path. None are treated as inline math.
    /// 
    /// **Validates: Requirements 1.2, 1.3, 2.3**
    /// </summary>
    [Property(MaxTest = 25)]
    public void DisplayModeRouting_MultipleMathBlocks_AllRoutedAsBlockMath(PositiveInt seed1, PositiveInt seed2)
    {
        // Generate two distinct LaTeX expressions
        var latex1 = GenerateSafeLatex(seed1.Get, 1, 20);
        var latex2 = GenerateSafeLatex(seed2.Get + 1000, 1, 20);

        // Arrange: document with two MathBlock nodes
        var markdown = $"# Title\n\n$$\n{latex1}\n$$\n\nText between.\n\n$$\n{latex2}\n$$\n";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        var addParagraphWithMathCalls = new List<IReadOnlyList<MathParagraphSegment>>();
        var addMathEquationCalls = new List<(string omml, bool displayMode)>();

        mockWordGenerator
            .Setup(w => w.AddMathEquation(It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, bool>((omml, displayMode) =>
            {
                addMathEquationCalls.Add((omml, displayMode));
            });
        mockWordGenerator
            .Setup(w => w.AddParagraphWithMath(It.IsAny<IReadOnlyList<MathParagraphSegment>>()))
            .Callback<IReadOnlyList<MathParagraphSegment>>(segments =>
            {
                addParagraphWithMathCalls.Add(segments);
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

            // Assert: NO MathBlock is routed through the inline math path
            Assert.Empty(addParagraphWithMathCalls);

            // Assert: No AddMathEquation with displayMode=false
            Assert.DoesNotContain(addMathEquationCalls, call => call.displayMode == false);

            // Assert: Both MathBlocks were processed through the block math path (italic fallback)
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    It.IsAny<string>(),
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Exactly(2),
                "Both MathBlock nodes should be routed through the block math path");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    // =========================================================================
    // Feature: word-math-equations, Property 5: Conversion failure always falls back to italic LaTeX text
    // =========================================================================

    /// <summary>
    /// Property 5: Conversion failure always falls back to italic LaTeX text (null converter).
    /// For any LaTeX string where no OMML converter is available, the Export Service SHALL
    /// emit the original LaTeX as italic text and SHALL NOT abort the export.
    /// 
    /// **Validates: Requirements 4.1, 4.2, 4.5**
    /// </summary>
    [Property(MaxTest = 25)]
    public void ConversionFailureFallback_NullConverter_EmitsItalicText_NeverAborts(NonEmptyString latexInput)
    {
        // Sanitize input to be valid block math content (no newlines, no $, no null chars)
        var latex = latexInput.Get
            .Replace("\n", "")
            .Replace("\r", "")
            .Replace("$", "")
            .Replace("\0", "")
            .Trim();

        if (string.IsNullOrWhiteSpace(latex))
            return;

        // Arrange: Create markdown with block math
        var markdown = $"$$\n{latex}\n$$";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // NO OMML converter — forces the fallback path
        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            // Act: The export MUST complete without throwing
            var result = service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            // Assert 1: Export did NOT abort — it completed successfully
            Assert.True(result.Success, "Export should complete successfully even when conversion fails");

            // Assert 2: The word generator received the LaTeX as italic text (fallback)
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    latex,
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Once(),
                $"Expected AddParagraph with italic style for LaTeX: '{latex}'");

            // Assert 3: AddMathEquation should NOT have been called (conversion failed)
            mockWordGenerator.Verify(
                wg => wg.AddMathEquation(It.IsAny<string>(), It.IsAny<bool>()),
                Times.Never(),
                "AddMathEquation should not be called when converter is null");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 5 (converter returns null variant): Conversion failure fallback.
    /// For any LaTeX string where the OMML converter returns null (simulating conversion failure),
    /// the Export Service SHALL emit the original LaTeX as italic text and SHALL NOT abort.
    /// 
    /// **Validates: Requirements 4.1, 4.2, 4.5**
    /// </summary>
    [Property(MaxTest = 25)]
    public void ConversionFailureFallback_ConverterReturnsNull_EmitsItalicText_NeverAborts(NonEmptyString latexInput)
    {
        // Sanitize input to be valid block math content
        var latex = latexInput.Get
            .Replace("\n", "")
            .Replace("\r", "")
            .Replace("$", "")
            .Replace("\0", "")
            .Trim();

        if (string.IsNullOrWhiteSpace(latex))
            return;

        // Arrange: Create markdown with block math
        var markdown = $"$$\n{latex}\n$$";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // Use a stub converter that ALWAYS returns null (simulating conversion failure)
        var failingConverter = new AlwaysFailingConverter(mockLogger.Object);

        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object,
            failingConverter);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            // Act: The export MUST complete without throwing
            var result = service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            // Assert 1: Export did NOT abort — it completed successfully
            Assert.True(result.Success, "Export should complete successfully even when converter returns null");

            // Assert 2: The word generator received the LaTeX as italic text (fallback)
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    latex,
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Once(),
                $"Expected italic fallback for LaTeX: '{latex}'");

            // Assert 3: AddMathEquation should NOT have been called (converter returned null)
            mockWordGenerator.Verify(
                wg => wg.AddMathEquation(It.IsAny<string>(), It.IsAny<bool>()),
                Times.Never(),
                "AddMathEquation should not be called when converter returns null");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 5 (multiple failures variant): Conversion failure fallback for multiple math blocks.
    /// For any document with multiple math blocks where conversion fails, ALL blocks SHALL
    /// fall back to italic text and the export SHALL NOT abort. Verifies Requirement 4.5
    /// (continue processing all remaining blocks without aborting).
    /// 
    /// **Validates: Requirements 4.1, 4.2, 4.5**
    /// </summary>
    [Property(MaxTest = 25)]
    public void ConversionFailureFallback_MultipleBlocks_AllFallbackToItalic_NeverAborts(PositiveInt seed1, PositiveInt seed2)
    {
        // Generate two distinct LaTeX expressions
        var latex1 = GenerateSafeLatex(seed1.Get, 1, 20);
        var latex2 = GenerateSafeLatex(seed2.Get + 1000, 1, 20);

        // Arrange: document with multiple MathBlock nodes
        var markdown = $"# Document\n\n$$\n{latex1}\n$$\n\nSome text.\n\n$$\n{latex2}\n$$\n";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // No converter — all math blocks will fail conversion
        var service = new MarkdownToWordExportService(
            realParser,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);

        var tempOutput = System.IO.Path.GetTempFileName();
        try
        {
            // Act: Export must complete without throwing
            var result = service.ExportToWordAsync(
                markdown,
                "test.md",
                tempOutput,
                null,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            // Assert 1: Export completed successfully (did NOT abort)
            Assert.True(result.Success, "Export should complete even when all math conversions fail");

            // Assert 2: BOTH math blocks received italic fallback
            mockWordGenerator.Verify(
                wg => wg.AddParagraph(
                    It.IsAny<string>(),
                    It.Is<ParagraphStyle>(s => s.IsItalic == true)),
                Times.Exactly(2),
                "Both math blocks should fall back to italic text");

            // Assert 3: No AddMathEquation calls (all conversions failed)
            mockWordGenerator.Verify(
                wg => wg.AddMathEquation(It.IsAny<string>(), It.IsAny<bool>()),
                Times.Never(),
                "AddMathEquation should never be called when all conversions fail");
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }

    /// <summary>
    /// Property 2 (inline contrast variant): Display mode routing by node type
    /// For any MathInline node (created from $...$ delimiters), it SHALL NOT be routed
    /// through the block math path (ProcessMathBlock). MathInline nodes should not
    /// trigger AddMathEquation with displayMode=true, nor should they produce italic
    /// fallback paragraphs (which is the block math fallback pattern).
    /// 
    /// **Validates: Requirements 1.2, 1.3, 2.3**
    /// </summary>
    [Property(MaxTest = 25)]
    public void DisplayModeRouting_MathInline_NeverRoutedAsBlockMath(PositiveInt seed)
    {
        // Generate LaTeX content (single-line, no $ characters)
        var latex = GenerateSafeLatex(seed.Get, 1, 20);
        // Ensure it doesn't contain $ which would break inline math delimiters
        latex = latex.Replace("$", "x");
        if (string.IsNullOrWhiteSpace(latex))
            return;

        // Arrange: inline math within a paragraph using $...$ delimiters
        var markdown = $"The formula ${latex}$ appears here.";

        var realParser = new MarkdigMarkdownParser();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        // Track calls to verify that block-level math paths are NOT triggered
        var addMathEquationCalls = new List<(string omml, bool displayMode)>();

        mockWordGenerator
            .Setup(w => w.AddMathEquation(It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, bool>((omml, displayMode) =>
            {
                addMathEquationCalls.Add((omml, displayMode));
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

            // Assert: MathInline should NEVER trigger AddMathEquation with displayMode=true
            // (block-level centered equation is only for MathBlock nodes)
            var blockMathCalls = addMathEquationCalls.FindAll(c => c.displayMode == true);
            Assert.Empty(blockMathCalls);
        }
        finally
        {
            if (System.IO.File.Exists(tempOutput))
                System.IO.File.Delete(tempOutput);
        }
    }
}
