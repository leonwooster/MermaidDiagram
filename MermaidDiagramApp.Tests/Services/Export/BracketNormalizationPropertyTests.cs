using Xunit;
using FsCheck.Xunit;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Math;
using Moq;

namespace MermaidDiagramApp.Tests.Services.Export;

// Feature: word-math-equations, Property 6: Bracket normalization round-trip

/// <summary>
/// Property-based tests for bracket math delimiter normalization.
/// 
/// Property 6: For any LaTeX string, wrapping in [\n{latex}\n] and normalizing
/// SHALL produce $$\n{latex}\n$$ with identical LaTeX content.
/// 
/// **Validates: Requirements 5.1, 5.2**
/// </summary>
public class BracketNormalizationPropertyTests
{
    private readonly MarkdownToWordExportService _service;

    public BracketNormalizationPropertyTests()
    {
        var mockParser = new Mock<IMarkdownParser>();
        var mockWordGenerator = new Mock<IWordDocumentGenerator>();
        var mockMermaidRenderer = new Mock<IMermaidImageRenderer>();
        var mockLogger = new Mock<ILogger>();

        _service = new MarkdownToWordExportService(
            mockParser.Object,
            mockWordGenerator.Object,
            mockMermaidRenderer.Object,
            mockLogger.Object);
    }

    /// <summary>
    /// Property 6: Bracket normalization round-trip
    /// For any single-line LaTeX string, wrapping in [\n{latex}\n] and normalizing SHALL produce
    /// $$\n{latex}\n$$ with the LaTeX content byte-for-byte identical.
    /// 
    /// **Validates: Requirements 5.1, 5.2**
    /// </summary>
    [Property(MaxTest = 25)]
    public void BracketNormalization_RoundTrip_PreservesLatexContent(string latex)
    {
        // Filter: LaTeX must be non-empty and single-line (no newlines)
        if (string.IsNullOrEmpty(latex))
            return;

        // Remove newlines and carriage returns for single-line LaTeX
        latex = latex.Replace("\n", "").Replace("\r", "");

        if (string.IsNullOrEmpty(latex))
            return;

        // Arrange: wrap the LaTeX in bracket notation [\n{latex}\n]
        var bracketInput = $"[\n{latex}\n]";

        // Act: normalize
        var result = _service.NormalizeBracketMathDelimiters(bracketInput);

        // Assert: should produce $$\n{latex}\n$$ with identical LaTeX content
        var expected = $"$$\n{latex}\n$$";
        Assert.Equal(expected, result);
    }

    /// <summary>
    /// Property 6 (multiline variant): Bracket normalization round-trip with multi-line LaTeX.
    /// For any LaTeX string that contains internal newlines but does NOT contain a line
    /// that looks like a closing bracket (] on its own line), wrapping in [\n{latex}\n]
    /// and normalizing SHALL produce $$\n{latex}\n$$ with the LaTeX content preserved.
    /// 
    /// The regex uses [\s\S]*? (non-greedy) which stops at the first \n followed by ].
    /// Therefore valid multi-line LaTeX must not contain a lone ] on its own line.
    /// 
    /// **Validates: Requirements 5.1, 5.2**
    /// </summary>
    [Property(MaxTest = 25)]
    public void BracketNormalization_RoundTrip_MultilineLatex_PreservesContent(string line1, string line2)
    {
        // Filter out invalid inputs
        if (string.IsNullOrEmpty(line1) || string.IsNullOrEmpty(line2))
            return;

        // Remove newlines from individual lines to construct controlled multi-line content
        line1 = line1.Replace("\n", "").Replace("\r", "");
        line2 = line2.Replace("\n", "").Replace("\r", "");

        if (string.IsNullOrEmpty(line1) || string.IsNullOrEmpty(line2))
            return;

        // The regex is non-greedy: [\s\S]*? stops at the first \n\s*]\s*$
        // So the LaTeX content must not have a line that matches ^\s*]\s*$ pattern
        // (i.e., a line that is just whitespace and a closing bracket)
        if (line2.Trim() == "]" || line1.Trim() == "]")
            return;

        // Also exclude lines that are only ] with surrounding whitespace
        if (line2.Trim().StartsWith("]") && line2.Trim().Length == 1)
            return;

        // Construct multi-line LaTeX content
        var latex = $"{line1}\n{line2}";

        // Arrange: wrap the LaTeX in bracket notation
        var bracketInput = $"[\n{latex}\n]";

        // Act: normalize
        var result = _service.NormalizeBracketMathDelimiters(bracketInput);

        // Assert: should produce $$\n{latex}\n$$ with identical LaTeX content
        var expected = $"$$\n{latex}\n$$";
        Assert.Equal(expected, result);
    }

    /// <summary>
    /// Property 6 (contextual variant): Bracket normalization preserves LaTeX when
    /// bracket block appears as the entire input (the canonical case).
    /// 
    /// This validates that for any single-line LaTeX content, the normalizer
    /// correctly transforms the bracket delimiters to $$ delimiters while
    /// preserving the LaTeX content exactly.
    /// 
    /// **Validates: Requirements 5.1, 5.2**
    /// </summary>
    [Property(MaxTest = 25)]
    public void BracketNormalization_RoundTrip_ExtractsExactLatexContent(string latex)
    {
        // Filter: LaTeX must be non-empty and single-line
        if (string.IsNullOrEmpty(latex))
            return;

        // Remove newlines and carriage returns
        latex = latex.Replace("\n", "").Replace("\r", "");

        if (string.IsNullOrEmpty(latex))
            return;

        // Arrange: wrap the LaTeX in bracket notation with surrounding content
        var input = $"Some text before\n[\n{latex}\n]\nSome text after";

        // Act: normalize
        var result = _service.NormalizeBracketMathDelimiters(input);

        // Assert: the bracket block becomes $$ block, LaTeX is preserved
        var expected = $"Some text before\n$$\n{latex}\n$$\nSome text after";
        Assert.Equal(expected, result);
    }
}
