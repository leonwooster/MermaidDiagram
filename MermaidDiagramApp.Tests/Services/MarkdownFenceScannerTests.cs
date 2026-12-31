using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// CommonMark-style fence detection shared by the Diagram Inspector, the Diagram Index and the
/// slide splitter.
/// </summary>
public class MarkdownFenceScannerTests
{
    [Fact]
    public void Scan_BacktickFence_ReportsLinesLanguageAndContent()
    {
        var blocks = MarkdownFenceScanner.Scan("# T\n```mermaid\ngraph TD\nA-->B\n```\ntext");

        var block = Assert.Single(blocks);
        Assert.Equal(2, block.OpenLine);
        Assert.Equal(5, block.CloseLine);
        Assert.Equal(3, block.ContentStartLine);
        Assert.Equal(4, block.ContentEndLine);
        Assert.Equal(5, block.EndLine);
        Assert.Equal('`', block.FenceChar);
        Assert.Equal(3, block.FenceLength);
        Assert.Equal("mermaid", block.Language);
        Assert.True(block.IsMermaid);
        Assert.True(block.IsClosed);
        Assert.Equal("graph TD\nA-->B", block.Content);
    }

    [Fact]
    public void Scan_TildeFence_WithInfoAttributes()
    {
        var block = Assert.Single(MarkdownFenceScanner.Scan("~~~~Mermaid {.class}\nx\n~~~~"));
        Assert.Equal('~', block.FenceChar);
        Assert.Equal(4, block.FenceLength);
        Assert.Equal("Mermaid", block.Language);
        Assert.Equal("Mermaid {.class}", block.Info);
        Assert.True(block.IsMermaid);
    }

    [Fact]
    public void Scan_ClosingFenceMayBeLongerButNotShorter()
    {
        var longer = Assert.Single(MarkdownFenceScanner.Scan("```\na\n`````\nb"));
        Assert.Equal(3, longer.CloseLine);

        var shorter = Assert.Single(MarkdownFenceScanner.Scan("````\na\n```\nb\n````"));
        Assert.Equal(5, shorter.CloseLine);
        Assert.Equal(new[] { "a", "```", "b" }, shorter.ContentLines);
    }

    [Fact]
    public void Scan_MismatchedFenceCharacterDoesNotClose()
    {
        var block = Assert.Single(MarkdownFenceScanner.Scan("```\n~~~\n```"));
        Assert.Equal(3, block.CloseLine);
        Assert.Equal(new[] { "~~~" }, block.ContentLines);
    }

    [Fact]
    public void Scan_ClosingFenceWithInfoStringDoesNotClose()
    {
        var block = Assert.Single(MarkdownFenceScanner.Scan("```\n```js\n```"));
        Assert.Equal(3, block.CloseLine);
    }

    [Fact]
    public void Scan_IndentUpToThreeSpaces_FourIsCode()
    {
        var block = Assert.Single(MarkdownFenceScanner.Scan("   ```mermaid\n   graph TD\n     A\n   ```"));
        Assert.Equal(3, block.Indent);
        Assert.Equal(new[] { "graph TD", "  A" }, block.ContentLines);

        Assert.Empty(MarkdownFenceScanner.Scan("    ```mermaid\n    graph TD\n    ```"));
    }

    [Fact]
    public void Scan_UnclosedFenceRunsToEnd()
    {
        var block = Assert.Single(MarkdownFenceScanner.Scan("text\n```mermaid\ngraph TD\nA"));
        Assert.False(block.IsClosed);
        Assert.Null(block.CloseLine);
        Assert.Equal(4, block.EndLine);
        Assert.Equal(4, block.ContentEndLine);
    }

    [Fact]
    public void Scan_BacktickInfoWithBackticksIsNotAFence()
    {
        Assert.Empty(MarkdownFenceScanner.Scan("```a`b\ncontent\n"));
        // Tilde fences may carry backticks in the info string
        Assert.Single(MarkdownFenceScanner.Scan("~~~a`b\ncontent\n~~~"));
    }

    [Fact]
    public void Scan_TwoFencesAndNestedFenceInsideLongerOuter()
    {
        var blocks = MarkdownFenceScanner.Scan("````markdown\n```mermaid\nA\n```\n````\n\n```mermaid\nB\n```");
        Assert.Equal(2, blocks.Count);
        Assert.Equal("markdown", blocks[0].Language);
        Assert.Equal("mermaid", blocks[1].Language);
        Assert.Equal(7, blocks[1].OpenLine);
    }

    [Fact]
    public void Scan_CrLfAndCr_AreNormalised()
    {
        var crlf = Assert.Single(MarkdownFenceScanner.Scan("a\r\n```mermaid\r\ngraph TD\r\n```\r\n"));
        Assert.Equal(2, crlf.OpenLine);
        Assert.Equal(4, crlf.CloseLine);
        Assert.Equal("graph TD", crlf.Content);

        var cr = Assert.Single(MarkdownFenceScanner.Scan("```\rx\r```"));
        Assert.Equal(3, cr.CloseLine);
    }

    [Fact]
    public void Scan_EmptyBlockAndNullText()
    {
        var block = Assert.Single(MarkdownFenceScanner.Scan("```\n```"));
        Assert.Empty(block.ContentLines);
        Assert.True(block.ContentEndLine < block.ContentStartLine);
        Assert.Empty(MarkdownFenceScanner.Scan((string?)null));
    }

    [Fact]
    public void IsInsideFence_MarksFenceAndContentLines()
    {
        var lines = MarkdownFenceScanner.SplitLines("a\n```\nb\n```\nc\n~~~\nd");
        var mask = MarkdownFenceScanner.IsInsideFence(lines);
        Assert.Equal(new[] { false, true, true, true, false, true, true }, mask);
    }

    [Fact]
    public void TryMatchOpenAndIsClosingFence()
    {
        Assert.True(MarkdownFenceScanner.TryMatchOpen("  ~~~ mermaid ", out var c, out var length, out var indent, out var info));
        Assert.Equal('~', c);
        Assert.Equal(3, length);
        Assert.Equal(2, indent);
        Assert.Equal("mermaid", info);
        Assert.False(MarkdownFenceScanner.TryMatchOpen("``", out _, out _, out _, out _));

        Assert.True(MarkdownFenceScanner.IsClosingFence("  ````  ", '`', 3));
        Assert.False(MarkdownFenceScanner.IsClosingFence("    ```", '`', 3));
        Assert.False(MarkdownFenceScanner.IsClosingFence("``", '`', 3));
        Assert.False(MarkdownFenceScanner.IsClosingFence(null, '`', 3));
    }
}
