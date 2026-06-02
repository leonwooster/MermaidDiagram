using Xunit;
using MermaidDiagramApp.Services.Math;

namespace MermaidDiagramApp.Tests.Services.Math;

/// <summary>
/// Example-based unit tests for <see cref="MathExpressionExtractor"/> covering the
/// specific edge cases called out in the latex-math-rendering design and tasks:
/// single inline/block, multiline block, mixed inline+block, currency dollars,
/// inline code spans, fenced code blocks, the <c>\(...\)</c>/<c>\[...\]</c> forms,
/// adjacent expressions, and escaped dollars.
///
/// Requirements: 1.1, 1.2, 2.1, 2.2, 3.1, 3.2, 3.3, 3.4
/// </summary>
public class MathExpressionExtractorTests
{
    private readonly MathExpressionExtractor _extractor = new();

    #region Single expression

    [Fact]
    public void Extract_SingleInlineDollar_ReturnsOneInlineExpression()
    {
        var result = _extractor.Extract("$x$");

        var expr = Assert.Single(result);
        Assert.Equal(MathKind.Inline, expr.Kind);
        Assert.Equal("x", expr.Latex);
        Assert.Equal(0, expr.Start);
        Assert.Equal(3, expr.Length);
    }

    [Fact]
    public void Extract_SingleBlockDollar_ReturnsOneBlockExpression()
    {
        var result = _extractor.Extract("$$x$$");

        var expr = Assert.Single(result);
        Assert.Equal(MathKind.Block, expr.Kind);
        Assert.Equal("x", expr.Latex);
        Assert.Equal(0, expr.Start);
        Assert.Equal(5, expr.Length);
    }

    [Fact]
    public void Extract_MultilineBlock_PreservesInnerNewlines()
    {
        const string input = "$$\na\nb\n$$";

        var result = _extractor.Extract(input);

        var expr = Assert.Single(result);
        Assert.Equal(MathKind.Block, expr.Kind);
        Assert.Equal("\na\nb\n", expr.Latex);
        Assert.Equal(0, expr.Start);
        Assert.Equal(input.Length, expr.Length);
    }

    #endregion

    #region Backslash delimiter forms

    [Fact]
    public void Extract_BackslashParenForm_ReturnsInlineExpression()
    {
        var result = _extractor.Extract("\\(x\\)");

        var expr = Assert.Single(result);
        Assert.Equal(MathKind.Inline, expr.Kind);
        Assert.Equal("x", expr.Latex);
        Assert.Equal(0, expr.Start);
        Assert.Equal(5, expr.Length);
    }

    [Fact]
    public void Extract_BackslashBracketForm_ReturnsBlockExpression()
    {
        var result = _extractor.Extract("\\[x\\]");

        var expr = Assert.Single(result);
        Assert.Equal(MathKind.Block, expr.Kind);
        Assert.Equal("x", expr.Latex);
        Assert.Equal(0, expr.Start);
        Assert.Equal(5, expr.Length);
    }

    #endregion

    #region Mixed inline + block

    [Fact]
    public void Extract_MixedInlineAndBlock_DetectsBothInOrderWithCorrectKinds()
    {
        const string input = "text $x$ and $$y$$ end";

        var result = _extractor.Extract(input);

        Assert.Equal(2, result.Count);

        Assert.Equal(MathKind.Inline, result[0].Kind);
        Assert.Equal("x", result[0].Latex);
        Assert.Equal(5, result[0].Start);
        Assert.Equal(3, result[0].Length);

        Assert.Equal(MathKind.Block, result[1].Kind);
        Assert.Equal("y", result[1].Latex);
        Assert.Equal(13, result[1].Start);
        Assert.Equal(5, result[1].Length);
    }

    [Fact]
    public void Extract_MixedBackslashForms_DetectsInlineAndBlock()
    {
        const string input = "before \\(a\\) middle \\[b\\] after";

        var result = _extractor.Extract(input);

        Assert.Equal(2, result.Count);
        Assert.Equal(MathKind.Inline, result[0].Kind);
        Assert.Equal("a", result[0].Latex);
        Assert.Equal(MathKind.Block, result[1].Kind);
        Assert.Equal("b", result[1].Latex);
    }

    #endregion

    #region Currency / literal dollars

    [Fact]
    public void Extract_CurrencyAmounts_ReturnsNoExpressions()
    {
        // "$100 and $200" — the opening '$' is followed by a digit and the only
        // other '$' is preceded by whitespace, so neither forms a valid pair.
        var result = _extractor.Extract("$100 and $200");

        Assert.Empty(result);
    }

    [Fact]
    public void Extract_EscapedDollar_ReturnsNoExpressions()
    {
        // "\$5" — the escaped dollar is literal and never a delimiter.
        var result = _extractor.Extract("\\$5");

        Assert.Empty(result);
    }

    #endregion

    #region Code spans and fenced blocks

    [Fact]
    public void Extract_DollarsInsideInlineCodeSpan_ReturnsNoExpressions()
    {
        // `$x$` — the dollars sit inside an inline code span and stay literal.
        var result = _extractor.Extract("`$x$`");

        Assert.Empty(result);
    }

    [Fact]
    public void Extract_BlockDollarsInsideFencedCodeBlock_ReturnsNoExpressions()
    {
        const string input = "```\n$$x$$\n```\n";

        var result = _extractor.Extract(input);

        Assert.Empty(result);
    }

    [Fact]
    public void Extract_MathAfterFencedCodeBlock_StillDetectedOutsideTheFence()
    {
        // The '$$' inside the fence is literal; the inline math after the fence
        // is real. This confirms scanning resumes correctly past a fence.
        const string input = "```\n$$x$$\n```\nthen $y$";

        var result = _extractor.Extract(input);

        var expr = Assert.Single(result);
        Assert.Equal(MathKind.Inline, expr.Kind);
        Assert.Equal("y", expr.Latex);
    }

    #endregion

    #region Adjacent expressions

    [Fact]
    public void Extract_SpaceSeparatedAdjacentInline_DetectsTwoInlineExpressions()
    {
        const string input = "$a$ $b$";

        var result = _extractor.Extract(input);

        Assert.Equal(2, result.Count);

        Assert.Equal(MathKind.Inline, result[0].Kind);
        Assert.Equal("a", result[0].Latex);
        Assert.Equal(0, result[0].Start);
        Assert.Equal(3, result[0].Length);

        Assert.Equal(MathKind.Inline, result[1].Kind);
        Assert.Equal("b", result[1].Latex);
        Assert.Equal(4, result[1].Start);
        Assert.Equal(3, result[1].Length);
    }

    [Fact]
    public void Extract_DollarAdjacentInline_DocumentsImplementationBehavior()
    {
        // "$a$$b$" is genuinely ambiguous. The extractor resolves it greedily:
        // the first '$' is followed by a letter (not '$'), so it opens an inline
        // expression "a" that closes at the third '$'. The remaining "$b$" then
        // forms a second inline expression. The result is two adjacent inline
        // expressions rather than a block.
        const string input = "$a$$b$";

        var result = _extractor.Extract(input);

        Assert.Equal(2, result.Count);

        Assert.Equal(MathKind.Inline, result[0].Kind);
        Assert.Equal("a", result[0].Latex);
        Assert.Equal(0, result[0].Start);
        Assert.Equal(3, result[0].Length);

        Assert.Equal(MathKind.Inline, result[1].Kind);
        Assert.Equal("b", result[1].Latex);
        Assert.Equal(3, result[1].Start);
        Assert.Equal(3, result[1].Length);
    }

    #endregion
}
