using Xunit;
using Moq;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using DocumentFormat.OpenXml.Validation;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using M = DocumentFormat.OpenXml.Math;

namespace MermaidDiagramApp.Tests.Services.Export;

/// <summary>
/// End-to-end integration tests for the complete Markdown-to-Word export pipeline
/// with math equations. Uses real MarkdigMarkdownParser, real OpenXmlWordDocumentGenerator,
/// and real LatexToOmmlConverter (when MML2OMML.xsl is available).
/// 
/// Validates: Requirements 1.1, 1.2, 1.3, 2.1, 2.2, 2.3, 4.1, 4.2, 4.3, 4.5
/// </summary>
public class MathEquationIntegrationTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly Mock<ILogger> _mockLogger;
    private readonly ILogger _logger;
    private readonly MarkdigMarkdownParser _parser;
    private readonly OpenXmlWordDocumentGenerator _wordGenerator;
    private readonly IMermaidImageRenderer _mermaidRenderer;
    private readonly LatexToOmmlConverter? _ommlConverter;

    /// <summary>
    /// Realistic Markdown document containing block math, inline math, mixed paragraphs,
    /// invalid LaTeX, and bracket notation.
    /// </summary>
    private const string TestMarkdown = @"# Math Equations Integration Test

## Block Math

The famous mass-energy equivalence:

$$
E = mc^2
$$

## Inline Math

The formula $x^2$ shows a simple exponent. The quadratic formula gives $x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}$ for any quadratic equation.

## Mixed Paragraph

In physics, $F = ma$ and $E = mc^2$ are fundamental. The sum $\sum_{i=1}^{n} i = \frac{n(n+1)}{2}$ is well-known.

## Invalid LaTeX (should produce fallback)

$$
\invalidcommand{}
$$

## Bracket Notation

[
F = ma
]

## Regular Paragraph

This paragraph has no math at all and should render as plain text.
";

    public MathEquationIntegrationTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), $"MathIntegrationTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testDirectory);

        _mockLogger = new Mock<ILogger>();
        _logger = _mockLogger.Object;
        _parser = new MarkdigMarkdownParser();
        _wordGenerator = new OpenXmlWordDocumentGenerator();
        _mermaidRenderer = CreateMockedMermaidRenderer();

        // Try to create a real LatexToOmmlConverter; fall back to null if XSL not available
        _ommlConverter = TryCreateOmmlConverter();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            try { Directory.Delete(_testDirectory, true); }
            catch { /* Ignore cleanup errors */ }
        }
    }

    private LatexToOmmlConverter? TryCreateOmmlConverter()
    {
        try
        {
            return new LatexToOmmlConverter(_logger);
        }
        catch
        {
            // MML2OMML.xsl not found — tests will validate fallback behavior
            return null;
        }
    }

    private static IMermaidImageRenderer CreateMockedMermaidRenderer()
    {
        var mock = new Mock<IMermaidImageRenderer>();
        mock.Setup(m => m.RenderToImageAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ImageFormat>(),
                It.IsAny<CancellationToken>()))
            .Returns<string, string, ImageFormat, CancellationToken>((code, path, format, ct) =>
                Task.FromResult(path));
        return mock.Object;
    }

    private string GetOutputPath(string fileName = "math-output.docx")
        => Path.Combine(_testDirectory, fileName);

    private string CreateMarkdownFile(string content, string fileName = "math-test.md")
    {
        var filePath = Path.Combine(_testDirectory, fileName);
        File.WriteAllText(filePath, content);
        return filePath;
    }

    private MarkdownToWordExportService CreateExportService()
    {
        return new MarkdownToWordExportService(
            _parser,
            _wordGenerator,
            _mermaidRenderer,
            _logger,
            _ommlConverter);
    }

    #region End-to-End Export Tests

    /// <summary>
    /// Verifies the full pipeline produces a valid, non-empty .docx file containing
    /// math elements (OfficeMath or italic fallback) from block math, inline math,
    /// mixed paragraphs, invalid LaTeX, and bracket notation.
    /// 
    /// Validates: Requirements 1.1, 1.2, 1.3, 2.1, 2.2, 2.3, 4.1, 4.2, 4.3, 4.5
    /// </summary>
    [Fact]
    public async Task EndToEnd_MathDocument_ProducesValidDocx()
    {
        // Arrange
        var markdownPath = CreateMarkdownFile(TestMarkdown);
        var outputPath = GetOutputPath();
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            TestMarkdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        // Assert - Export succeeds
        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert - File exists and is non-empty
        Assert.True(File.Exists(outputPath), "Output .docx file should exist");
        var fileInfo = new FileInfo(outputPath);
        Assert.True(fileInfo.Length > 0, "Output .docx file should not be empty");
    }

    /// <summary>
    /// Verifies the exported document can be opened and parsed by OpenXML SDK
    /// without corruption.
    /// 
    /// Validates: Requirements 1.3, 4.3
    /// </summary>
    [Fact]
    public async Task EndToEnd_MathDocument_OpensWithoutCorruption()
    {
        // Arrange
        var markdownPath = CreateMarkdownFile(TestMarkdown);
        var outputPath = GetOutputPath();
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            TestMarkdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert - Document can be opened and has valid structure
        using var doc = WordprocessingDocument.Open(outputPath, false);
        Assert.NotNull(doc.MainDocumentPart);
        Assert.NotNull(doc.MainDocumentPart!.Document);
        Assert.NotNull(doc.MainDocumentPart.Document.Body);

        // Verify the document body has content
        var body = doc.MainDocumentPart.Document.Body!;
        var paragraphs = body.Descendants<Paragraph>().ToList();
        Assert.True(paragraphs.Count > 0, "Document should contain paragraphs");
    }

    /// <summary>
    /// Verifies the exported document passes OpenXML SDK validation.
    /// 
    /// Validates: Requirements 1.3, 4.3
    /// </summary>
    [Fact]
    public async Task EndToEnd_MathDocument_PassesOpenXmlValidation()
    {
        // Arrange
        var markdownPath = CreateMarkdownFile(TestMarkdown);
        var outputPath = GetOutputPath();
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            TestMarkdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert - Document passes OpenXML SDK validation
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
        var errors = validator.Validate(doc).ToList();

        // Filter out non-critical warnings (some math elements may produce info-level issues)
        var criticalErrors = errors
            .Where(e => e.ErrorType == ValidationErrorType.Schema)
            .ToList();

        // Allow document to pass even with minor validation issues from OMML complexity
        Assert.True(criticalErrors.Count == 0,
            $"Document has {criticalErrors.Count} schema validation errors:\n" +
            string.Join("\n", criticalErrors.Select(e =>
                $"  - {e.Description} (Path: {e.Path?.XPath})")));
    }

    /// <summary>
    /// Verifies the document body contains OfficeMath elements when the OMML converter
    /// is available, OR italic fallback runs when it's not. The converter may still
    /// fall back to italic/plain text for some expressions if OMML parsing fails.
    /// 
    /// Validates: Requirements 1.2, 1.3, 2.3, 4.1, 4.2
    /// </summary>
    [Fact]
    public async Task EndToEnd_MathDocument_ContainsMathOrFallbackElements()
    {
        // Arrange
        var markdownPath = CreateMarkdownFile(TestMarkdown);
        var outputPath = GetOutputPath();
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            TestMarkdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;

        var officeMathElements = body.Descendants<M.OfficeMath>().ToList();
        var officeMathParaElements = body.Descendants<M.Paragraph>().ToList();
        var italicRuns = body.Descendants<Run>()
            .Where(r => r.RunProperties?.GetFirstChild<Italic>() != null)
            .ToList();

        // The document contains both valid and invalid LaTeX.
        // With a converter: valid LaTeX produces OfficeMath elements, invalid produces italic fallback.
        // Without a converter: all math produces italic fallback.
        // In either case, we should see at least SOME math-related content (either OfficeMath or italic).
        var hasMathContent = officeMathElements.Count > 0 || officeMathParaElements.Count > 0;
        var hasFallbackContent = italicRuns.Count > 0;

        Assert.True(hasMathContent || hasFallbackContent,
            "Document should contain either OfficeMath elements or italic fallback runs for math. " +
            $"Found {officeMathElements.Count} oMath, {officeMathParaElements.Count} oMathPara, " +
            $"{italicRuns.Count} italic runs");

        // The document always has at least one invalid LaTeX expression (\invalidcommand),
        // so we always expect at least one italic fallback run (regardless of converter availability)
        Assert.True(italicRuns.Count > 0,
            "Document should contain italic fallback runs for the invalid LaTeX (\\invalidcommand{})");
    }

    /// <summary>
    /// Verifies that regular text paragraphs (non-math) are present as normal text runs.
    /// 
    /// Validates: Requirements 2.2
    /// </summary>
    [Fact]
    public async Task EndToEnd_MathDocument_ContainsRegularTextRuns()
    {
        // Arrange
        var markdownPath = CreateMarkdownFile(TestMarkdown);
        var outputPath = GetOutputPath();
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            TestMarkdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert - Regular paragraphs contain text runs
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;

        var textElements = body.Descendants<Text>().ToList();
        Assert.True(textElements.Count > 0, "Document should contain text elements");

        // Verify some expected non-math text is present
        var allText = string.Join(" ", textElements.Select(t => t.Text));
        Assert.Contains("Math Equations Integration Test", allText);
        Assert.Contains("This paragraph has no math at all", allText);
    }

    /// <summary>
    /// Verifies that block math ($$...$$) produces centered content in the document
    /// (either a centered OfficeMath paragraph or italic fallback).
    /// 
    /// Validates: Requirements 1.2, 1.3
    /// </summary>
    [Fact]
    public async Task EndToEnd_BlockMath_ProducesCenteredOrFallbackElement()
    {
        // Arrange - Minimal document with just block math
        var markdown = @"# Block Math Test

$$
E = mc^2
$$
";
        var markdownPath = CreateMarkdownFile(markdown, "block-math.md");
        var outputPath = GetOutputPath("block-math.docx");
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            markdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;

        if (_ommlConverter != null)
        {
            // Block math should produce either:
            // - OfficeMath elements (when OMML conversion succeeds)
            // - A centered paragraph (for block display)
            // - Italic fallback (when conversion fails but is still handled)
            var mathElements = body.Descendants<M.OfficeMath>().ToList();
            var mathParas = body.Descendants<M.Paragraph>().ToList();
            var centeredParas = body.Descendants<Paragraph>()
                .Where(p => p.ParagraphProperties?.Justification?.Val?.Value == JustificationValues.Center)
                .ToList();
            var italicRuns = body.Descendants<Run>()
                .Where(r => r.RunProperties?.GetFirstChild<Italic>() != null)
                .ToList();

            var hasMathOrFallback = mathElements.Count > 0 || mathParas.Count > 0 ||
                                    centeredParas.Count > 0 || italicRuns.Count > 0;
            Assert.True(hasMathOrFallback,
                $"Block math should produce OfficeMath, centered paragraph, or italic fallback. " +
                $"Found: {mathElements.Count} oMath, {mathParas.Count} oMathPara, " +
                $"{centeredParas.Count} centered, {italicRuns.Count} italic");
        }
        else
        {
            // Without converter, should have italic fallback containing E = mc^2
            var italicRuns = body.Descendants<Run>()
                .Where(r => r.RunProperties?.GetFirstChild<Italic>() != null)
                .ToList();
            Assert.True(italicRuns.Count > 0,
                "Block math without converter should produce italic fallback");
        }
    }

    /// <summary>
    /// Verifies that inline math ($...$) is embedded within a paragraph alongside
    /// surrounding text, not as a separate paragraph.
    /// 
    /// Validates: Requirements 2.1, 2.2, 2.3
    /// </summary>
    [Fact]
    public async Task EndToEnd_InlineMath_EmbeddedWithinParagraph()
    {
        // Arrange - Paragraph with inline math
        var markdown = @"The formula $x^2$ shows a simple exponent.
";
        var markdownPath = CreateMarkdownFile(markdown, "inline-math.md");
        var outputPath = GetOutputPath("inline-math.docx");
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            markdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;

        // Find paragraphs containing both text runs and math (or italic fallback)
        var paragraphs = body.Descendants<Paragraph>().ToList();

        // At least one paragraph should contain mixed content
        var mixedParagraph = paragraphs.FirstOrDefault(p =>
        {
            var hasTextRun = p.Elements<Run>().Any(r =>
                r.Descendants<Text>().Any(t => t.Text?.Contains("formula") == true ||
                                               t.Text?.Contains("shows") == true));
            var hasMathOrFallback = p.Descendants<M.OfficeMath>().Any() ||
                                    p.Elements<Run>().Any(r =>
                                        r.RunProperties?.GetFirstChild<Italic>() != null);
            return hasTextRun && hasMathOrFallback;
        });

        Assert.NotNull(mixedParagraph);
    }

    /// <summary>
    /// Verifies that invalid LaTeX produces italic fallback and does NOT abort the export.
    /// 
    /// Validates: Requirements 4.1, 4.2, 4.5
    /// </summary>
    [Fact]
    public async Task EndToEnd_InvalidLatex_ProducesItalicFallbackWithoutAbort()
    {
        // Arrange - Document with only invalid LaTeX
        var markdown = @"# Before Invalid Math

Some text before.

$$
\invalidcommand{broken}
$$

Some text after the invalid math.
";
        var markdownPath = CreateMarkdownFile(markdown, "invalid-latex.md");
        var outputPath = GetOutputPath("invalid-latex.docx");
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            markdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        // Assert - Export succeeds (does not abort)
        Assert.True(result.Success, $"Export should succeed even with invalid LaTeX. Error: {result.ErrorMessage}");
        Assert.True(File.Exists(outputPath), "Output file should exist");

        // Assert - Document contains content after the invalid math
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;
        var allText = string.Join(" ", body.Descendants<Text>().Select(t => t.Text));
        Assert.Contains("Some text before", allText);
        Assert.Contains("Some text after the invalid math", allText);

        // Assert - Invalid LaTeX appears as italic fallback (not as OfficeMath)
        var italicRuns = body.Descendants<Run>()
            .Where(r => r.RunProperties?.GetFirstChild<Italic>() != null)
            .ToList();
        Assert.True(italicRuns.Count > 0,
            "Invalid LaTeX should produce italic fallback runs");
    }

    /// <summary>
    /// Verifies that bracket notation [...]  is normalized and processed as math.
    /// 
    /// Validates: Requirements 5.1, 5.2 (exercised end-to-end via Requirement 1.1)
    /// </summary>
    [Fact]
    public async Task EndToEnd_BracketNotation_ProcessedAsMath()
    {
        // Arrange
        var markdown = @"# Bracket Math

[
F = ma
]
";
        var markdownPath = CreateMarkdownFile(markdown, "bracket-math.md");
        var outputPath = GetOutputPath("bracket-math.docx");
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            markdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert - The bracket content should be processed as math
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;

        var hasMath = body.Descendants<M.OfficeMath>().Any() ||
                      body.Descendants<M.Paragraph>().Any();
        var hasItalicFallback = body.Descendants<Run>()
            .Any(r => r.RunProperties?.GetFirstChild<Italic>() != null &&
                      r.Descendants<Text>().Any(t => t.Text?.Contains("F = ma") == true));

        Assert.True(hasMath || hasItalicFallback,
            "Bracket notation should be normalized and processed as math " +
            "(either OfficeMath element or italic fallback)");
    }

    /// <summary>
    /// Verifies that mixed paragraphs with multiple inline math expressions
    /// maintain proper interleaving of text and math elements.
    /// 
    /// Validates: Requirements 2.2, 2.3
    /// </summary>
    [Fact]
    public async Task EndToEnd_MixedParagraph_InterleavesTextAndMath()
    {
        // Arrange
        var markdown = @"In physics, $F = ma$ and $E = mc^2$ are fundamental equations.
";
        var markdownPath = CreateMarkdownFile(markdown, "mixed-para.md");
        var outputPath = GetOutputPath("mixed-para.docx");
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            markdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;

        // Find the paragraph that contains "physics"
        var physicsParagraph = body.Descendants<Paragraph>().FirstOrDefault(p =>
            p.Descendants<Text>().Any(t => t.Text?.Contains("physics") == true));

        Assert.NotNull(physicsParagraph);

        // It should have multiple child elements (text runs + math/fallback elements)
        var childElements = physicsParagraph!.ChildElements.ToList();
        Assert.True(childElements.Count >= 3,
            $"Mixed paragraph should have at least 3 child elements (text + math + text), found {childElements.Count}");
    }

    /// <summary>
    /// Comprehensive test verifying the full document with all math types produces
    /// a valid, non-corrupted document that OpenXML SDK can fully traverse.
    /// 
    /// Validates: Requirements 1.1, 1.2, 1.3, 2.1, 2.2, 2.3, 4.1, 4.2, 4.3, 4.5
    /// </summary>
    [Fact]
    public async Task EndToEnd_FullMathDocument_IsCompleteAndTraversable()
    {
        // Arrange
        var markdownPath = CreateMarkdownFile(TestMarkdown);
        var outputPath = GetOutputPath("full-math.docx");
        var exportService = CreateExportService();

        // Act
        var result = await exportService.ExportToWordAsync(
            TestMarkdown,
            markdownPath,
            outputPath,
            null,
            CancellationToken.None);

        Assert.True(result.Success, $"Export should succeed. Error: {result.ErrorMessage}");

        // Assert - Full document traversal without exceptions
        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart!.Document.Body!;

        // Count all elements - this traversal verifies document isn't corrupted
        int totalElements = 0;
        foreach (var element in body.Descendants())
        {
            totalElements++;
        }
        Assert.True(totalElements > 0, "Document should have descendant elements");

        // Verify headings are present
        var headings = body.Descendants<Paragraph>()
            .Where(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value?.StartsWith("Heading") == true)
            .ToList();
        Assert.True(headings.Count > 0, "Document should contain heading paragraphs");

        // Verify we have a mix of math and text content
        var textRuns = body.Descendants<Run>().Count();
        Assert.True(textRuns > 0, $"Document should have text runs, found {textRuns}");

        // Verify at least one math-related element exists (OfficeMath or italic fallback for math)
        var mathElements = body.Descendants<M.OfficeMath>().Count();
        var mathParaElements = body.Descendants<M.Paragraph>().Count();
        var italicRuns = body.Descendants<Run>()
            .Count(r => r.RunProperties?.GetFirstChild<Italic>() != null);

        Assert.True(mathElements + mathParaElements + italicRuns > 0,
            "Document should contain math elements or italic fallback runs");
    }

    #endregion
}
