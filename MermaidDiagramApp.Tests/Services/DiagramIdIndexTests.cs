using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §3.1/§3.3 named diagram anchors: <c>%% @id</c>, front matter id/title, invalid ids and duplicates.</summary>
public class DiagramIdIndexTests
{
    [Theory]
    [InlineData("checkout-flow", true)]
    [InlineData("A", true)]
    [InlineData("a.b_c-9", true)]
    [InlineData("9lives", false)]
    [InlineData("-x", false)]
    [InlineData("has space", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("ünicode", false)]
    public void IsValidId(string? id, bool expected) => Assert.Equal(expected, DiagramIdIndex.IsValidId(id));

    [Fact]
    public void IsValidId_LengthLimit()
    {
        Assert.True(DiagramIdIndex.IsValidId("a" + new string('b', 63)));
        Assert.False(DiagramIdIndex.IsValidId("a" + new string('b', 64)));
    }

    private const string Doc =
        "# Payments\n" +                 // 1
        "\n" +                           // 2
        "```mermaid\n" +                 // 3
        "%% @id checkout-flow\n" +       // 4
        "flowchart TD\n" +               // 5
        "  A-->B\n" +                    // 6
        "```\n" +                        // 7
        "\n" +                           // 8
        "```mermaid\n" +                 // 9
        "sequenceDiagram\n" +            // 10
        "  accTitle: Refunds\n" +        // 11
        "  A->>B: hi\n" +                // 12
        "```\n";                         // 13

    [Fact]
    public void Build_MarkdownIdsTitlesAndLines()
    {
        var anchors = DiagramIdIndex.Build("docs\\payments.md", Doc, isMarkdown: true);
        Assert.Equal(2, anchors.Count);
        Assert.Equal(new DiagramAnchor("docs/payments.md", 1, "checkout-flow", null, "flowchart", 4), anchors[0]);
        Assert.Equal(new DiagramAnchor("docs/payments.md", 2, null, "Refunds", "sequence", 9), anchors[1]);
    }

    [Fact]
    public void Build_FrontMatterIdAndTitle()
    {
        const string text = "```mermaid\n---\ntitle: \"Checkout\"\nid: checkout\nconfig:\n  id: nested-is-ignored\n---\nflowchart LR\n  A-->B\n```\n";
        var anchor = Assert.Single(DiagramIdIndex.Build("a.md", text, true));
        Assert.Equal("checkout", anchor.Id);
        Assert.Equal("Checkout", anchor.Title);
        Assert.Equal(4, anchor.Line);
    }

    [Fact]
    public void Build_MermaidFile()
    {
        var anchor = Assert.Single(DiagramIdIndex.Build("p.mmd", "%% @id pay\ngraph TD\nA-->B\n", false));
        Assert.Equal(1, anchor.DiagramIndex);
        Assert.Equal("pay", anchor.Id);
        Assert.Equal(1, anchor.Line);
        Assert.Equal("flowchart", anchor.Type);
    }

    [Fact]
    public void Build_MermaidFileWithoutId_UsesHeaderLine()
    {
        var anchor = Assert.Single(DiagramIdIndex.Build("p.mmd", "\n%% comment\ngraph TD\nA-->B\n", false));
        Assert.Null(anchor.Id);
        Assert.Equal(3, anchor.Line);
    }

    [Fact]
    public void Build_InvalidIdIsDropped_ButScanReportsIt()
    {
        const string text = "```mermaid\n%% @id 9bad\ngraph TD\nA\n```\n";
        Assert.Null(Assert.Single(DiagramIdIndex.Build("a.md", text, true)).Id);
        var declaration = Assert.Single(DiagramIdIndex.ScanDeclarations(text, true));
        Assert.False(declaration.IsValid);
        Assert.Equal("9bad", declaration.Id);
        Assert.Equal(2, declaration.Line);
    }

    [Fact]
    public void ScanDeclarations_EmptyIdIsInvalid()
    {
        var declaration = Assert.Single(DiagramIdIndex.ScanDeclarations("graph TD\n%% @id\nA\n", false));
        Assert.False(declaration.IsValid);
        Assert.Equal(string.Empty, declaration.Id);
    }

    [Fact]
    public void ScanDeclarations_IgnoresProseOutsideFences()
    {
        Assert.Empty(DiagramIdIndex.ScanDeclarations("%% @id prose\n\n```js\n%% @id code\n```\n", true));
    }

    [Fact]
    public void FindDuplicates_CaseInsensitiveAcrossDiagrams()
    {
        const string text = "```mermaid\n%% @id Flow\ngraph TD\nA\n```\n```mermaid\n%% @id flow\ngraph TD\nB\n```\n```mermaid\n%% @id other\ngraph TD\nC\n```\n";
        var duplicate = Assert.Single(DiagramIdIndex.FindDuplicates(DiagramIdIndex.ScanDeclarations(text, true)));
        Assert.Equal(new[] { 1, 2 }, duplicate.Select(d => d.DiagramIndex));
    }

    [Fact]
    public void FindDuplicates_SameDiagramTwiceIsNotADuplicate()
    {
        const string text = "```mermaid\n%% @id a\n%% @id a\ngraph TD\nA\n```\n";
        Assert.Empty(DiagramIdIndex.FindDuplicates(DiagramIdIndex.ScanDeclarations(text, true)));
    }

    [Fact]
    public void Find_IsCaseInsensitive()
    {
        var anchors = DiagramIdIndex.Build("a.md", Doc, true);
        Assert.Equal(1, DiagramIdIndex.Find(anchors, "CHECKOUT-FLOW")!.DiagramIndex);
        Assert.Null(DiagramIdIndex.Find(anchors, "missing"));
        Assert.Null(DiagramIdIndex.Find(anchors, null));
    }

    [Fact]
    public void Build_EmptyText()
    {
        Assert.Empty(DiagramIdIndex.Build("a.md", null, true));
        Assert.Empty(DiagramIdIndex.Build("a.md", "no diagrams", true));
    }
}
