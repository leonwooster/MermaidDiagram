using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="WorkspaceExplorerService.ExtractLinks"/> and <see cref="WorkspaceExplorerService.CountDiagrams"/>.</summary>
public class WorkspaceLinkExtractorTests
{
    private static IReadOnlyList<CrossFileLink> Md(string text, int max = 5000) => WorkspaceExplorerService.ExtractLinks("docs/a.md", text, true, max);

    [Fact]
    public void InlineLink_TargetLineAndColumn()
    {
        var link = Assert.Single(Md("intro\nsee [the guide](guide.md) now"));
        Assert.Equal("guide.md", link.RawTarget);
        Assert.Equal(2, link.Line);
        Assert.Equal(17, link.Column);
        Assert.Equal(CrossFileLinkSyntax.MarkdownInline, link.Syntax);
        Assert.Equal("docs/a.md", link.SourceRelativePath);
        Assert.Null(link.DiagramIndex);
        Assert.Null(link.NodeId);
    }

    [Theory]
    [InlineData("[a](b.md \"Title\")", "b.md")]
    [InlineData("[a](b.md 'Title')", "b.md")]
    [InlineData("[a](b.md (Title))", "b.md")]
    [InlineData("[a](<my file.md>)", "my file.md")]
    [InlineData("[a](b.md#setup)", "b.md#setup")]
    [InlineData("[a](#local)", "#local")]
    [InlineData("[a](https://example.com/x)", "https://example.com/x")]
    [InlineData("[a](wiki/Page_(disambiguation).md)", "wiki/Page_(disambiguation).md")]
    [InlineData("[a]( b.md )", "b.md")]
    public void InlineLink_TargetForms(string text, string expected)
    {
        Assert.Equal(expected, Assert.Single(Md(text)).RawTarget);
    }

    [Fact]
    public void Images_AreNotLinks()
    {
        Assert.Empty(Md("![diagram](diagram.png)"));
    }

    [Fact]
    public void LinkAroundImage_TakesOuterTarget()
    {
        var link = Assert.Single(Md("[![logo](logo.png)](home.md)"));
        Assert.Equal("home.md", link.RawTarget);
    }

    [Fact]
    public void NestedBracketsInLabel_DepthOne()
    {
        Assert.Equal("x.md", Assert.Single(Md("[see [note] here](x.md)")).RawTarget);
    }

    [Fact]
    public void MultipleLinksOnOneLine()
    {
        var links = Md("[a](a.md) and [b](b.md)");
        Assert.Equal(new[] { "a.md", "b.md" }, links.Select(l => l.RawTarget));
        Assert.Equal(new[] { 5, 19 }, links.Select(l => l.Column));
    }

    [Fact]
    public void InlineCode_IsIgnored()
    {
        Assert.Empty(Md("use `[x](y.md)` syntax"));
        Assert.Single(Md("use ``[x](y.md)`` but [z](z.md)"));
    }

    [Fact]
    public void UnmatchedBacktick_DoesNotHideLinks()
    {
        Assert.Single(Md("a ` lone backtick [x](x.md)"));
    }

    [Fact]
    public void NonMermaidFence_IsIgnored()
    {
        Assert.Empty(Md("```md\n[x](x.md)\n```"));
        Assert.Empty(Md("~~~\n[x](x.md)\nclick A \"b.md\"\n~~~"));
    }

    [Fact]
    public void EscapedBracket_IsNotALink()
    {
        Assert.Empty(Md("\\[x](x.md)"));
    }

    [Fact]
    public void EmptyTarget_IsIgnored()
    {
        Assert.Empty(Md("[x]()"));
    }

    [Fact]
    public void ReferenceDefinition()
    {
        var link = Assert.Single(Md("text\n[guide]: docs/guide.md \"Guide\""));
        Assert.Equal("docs/guide.md", link.RawTarget);
        Assert.Equal(CrossFileLinkSyntax.MarkdownReference, link.Syntax);
        Assert.Equal(2, link.Line);
        Assert.Equal(10, link.Column);
    }

    [Theory]
    [InlineData("[id]: <with space.md>", "with space.md")]
    [InlineData("   [id]: x.md", "x.md")]
    [InlineData("[id]:x.md", "x.md")]
    public void ReferenceDefinition_Forms(string text, string expected)
    {
        Assert.Equal(expected, Assert.Single(Md(text)).RawTarget);
    }

    [Fact]
    public void Footnotes_AndIndentedFourSpaces_AreNotReferences()
    {
        Assert.Empty(Md("[^1]: a footnote"));
        Assert.Empty(Md("    [id]: x.md"));
    }

    [Fact]
    public void AutolinksAndBareUrls_AreNotExtracted()
    {
        Assert.Empty(Md("<https://example.com> and https://example.org"));
    }

    [Fact]
    public void MermaidClick_InFence()
    {
        var text = "# T\n```mermaid\ngraph TD\nA-->B\nclick A \"other.md#diagram-2\" \"Tooltip\"\n```\n";
        var link = Assert.Single(Md(text));
        Assert.Equal(CrossFileLinkSyntax.MermaidClick, link.Syntax);
        Assert.Equal("other.md#diagram-2", link.RawTarget);
        Assert.Equal(0, link.DiagramIndex);
        Assert.Equal("A", link.NodeId);
        Assert.Equal(5, link.Line);
        Assert.Equal(10, link.Column);
    }

    [Fact]
    public void MermaidClick_DiagramIndexCountsMermaidFencesOnly()
    {
        var text = "```mermaid\ngraph TD\n```\n```js\nx\n```\n```mermaid\ngraph TD\nclick B href \"b.md\" _blank\n```";
        var link = Assert.Single(Md(text));
        Assert.Equal(1, link.DiagramIndex);
        Assert.Equal("B", link.NodeId);
        Assert.Equal("b.md", link.RawTarget);
    }

    [Theory]
    [InlineData("click A call callback()")]
    [InlineData("click A callback")]
    [InlineData("click A callback \"tooltip\"")]
    [InlineData("click A call doIt(\"x.md\")")]
    [InlineData("%% click A \"x.md\"")]
    public void MermaidClick_CallbacksAndCommentsIgnored(string line)
    {
        Assert.Empty(Md("```mermaid\ngraph TD\n" + line + "\n```"));
    }

    [Fact]
    public void MermaidClick_OutsideFence_IsNotALink()
    {
        Assert.Empty(Md("click A \"x.md\""));
    }

    [Fact]
    public void MarkdownLinks_InsideMermaidFence_AreNotLinks()
    {
        Assert.Empty(Md("```mermaid\ngraph TD\nA[\"[x](y.md)\"]\n```"));
    }

    [Fact]
    public void MmdFile_ClickLines()
    {
        var links = WorkspaceExplorerService.ExtractLinks("flows.mmd", "graph TD\nA-->B\n  click A \"a.md\"\nclick B href \"https://x.com\" \"t\" _self", false);
        Assert.Equal(2, links.Count);
        Assert.All(links, l => Assert.Equal(0, l.DiagramIndex));
        Assert.Equal(3, links[0].Line);
        Assert.Equal(12, links[0].Column);
    }

    [Fact]
    public void MmdFile_IgnoresMarkdownSyntax()
    {
        Assert.Empty(WorkspaceExplorerService.ExtractLinks("x.mmd", "[a](b.md)", false));
    }

    [Fact]
    public void UnclosedMermaidFence_StillScansClicks()
    {
        Assert.Single(Md("```mermaid\ngraph TD\nclick A \"a.md\""));
    }

    [Fact]
    public void MaxLinks_Caps()
    {
        Assert.Equal(3, Md("[a](a.md) [b](b.md)\n[c](c.md) [d](d.md)", 3).Count);
        Assert.Empty(Md("[a](a.md)", 0));
    }

    [Fact]
    public void NullOrEmptyText_NoLinks()
    {
        Assert.Empty(WorkspaceExplorerService.ExtractLinks("a.md", null, true));
        Assert.Empty(WorkspaceExplorerService.ExtractLinks("a.md", "", false));
    }

    [Fact]
    public void OverlongTarget_IsNotExtracted()
    {
        Assert.Empty(Md("[a](" + new string('x', 2100) + ".md)"));
    }

    [Fact]
    public void PathologicalInput_FinishesQuickly()
    {
        var text = new string('[', 5000) + new string('a', 5000) + "](" + new string('(', 3000);
        var started = DateTime.UtcNow;
        Md(text);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void CrlfLineEndings_LinesCorrect()
    {
        var links = Md("a\r\nb\r\n[x](x.md)");
        Assert.Equal(3, Assert.Single(links).Line);
    }

    [Theory]
    [InlineData("```mermaid\ngraph TD\n```\n\n```mermaid\npie\n```", true, 2)]
    [InlineData("```mermaid\ngraph TD\n", true, 1)]
    [InlineData("```js\nx\n```", true, 0)]
    [InlineData("~~~Mermaid\ngraph TD\n~~~", true, 1)]
    [InlineData("graph TD\nA-->B", false, 1)]
    [InlineData("%% comment\n\n   ", false, 0)]
    [InlineData("", false, 0)]
    [InlineData(null, true, 0)]
    public void CountDiagrams(string? text, bool isMarkdown, int expected)
    {
        Assert.Equal(expected, WorkspaceExplorerService.CountDiagrams(text, isMarkdown));
    }

    [Theory]
    [InlineData("a `b` c", "a     c")]
    [InlineData("``x ` y``z", "         z")]
    [InlineData("no code", "no code")]
    [InlineData("`open", "`open")]
    public void MaskInlineCode(string line, string expected)
    {
        Assert.Equal(expected, WorkspaceExplorerService.MaskInlineCode(line));
    }
}
