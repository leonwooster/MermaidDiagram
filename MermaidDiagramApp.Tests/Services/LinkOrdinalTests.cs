using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="MermaidStyleInspectorService.ResolveLinkOrdinal"/> (C24): the <c>linkStyle N</c> index of
/// the occurrence-th from → to edge, in <c>FlowchartModel.Edges</c> order — chains, <c>&amp;</c>
/// groups, subgraph edges and duplicate pairs; .mmd and Markdown.
/// </summary>
public class LinkOrdinalTests
{
    private static int? Resolve(string text, string from, string to, int occurrence = 0, bool md = false, int index = 0) =>
        MermaidStyleInspectorService.ResolveLinkOrdinal(text, md, index, from, to, occurrence);

    [Fact]
    public void SingleEdge_IsZero() => Assert.Equal(0, Resolve("graph TD\n  A-->B", "A", "B"));

    [Fact]
    public void Chain_CountsEachHop()
    {
        const string src = "graph TD\n  A-->B-->C-->D";
        Assert.Equal(0, Resolve(src, "A", "B"));
        Assert.Equal(1, Resolve(src, "B", "C"));
        Assert.Equal(2, Resolve(src, "C", "D"));
    }

    [Fact]
    public void AmpersandGroup_IsTwoLinks()
    {
        const string src = "graph TD\n  A --> B & C\n  C --> D";
        Assert.Equal(0, Resolve(src, "A", "B"));
        Assert.Equal(1, Resolve(src, "A", "C"));
        Assert.Equal(2, Resolve(src, "C", "D"));
    }

    [Fact]
    public void AmpersandBothSides_IsCrossProduct()
    {
        const string src = "graph TD\n  A & B --> C & D";
        Assert.Equal(0, Resolve(src, "A", "C"));
        Assert.Equal(1, Resolve(src, "A", "D"));
        Assert.Equal(2, Resolve(src, "B", "C"));
        Assert.Equal(3, Resolve(src, "B", "D"));
    }

    [Fact]
    public void SubgraphEdges_InSourceOrder()
    {
        const string src = "graph TD\n  X-->Y\n  subgraph S\n    A-->B\n  end\n  B-->X";
        Assert.Equal(1, Resolve(src, "A", "B"));
        Assert.Equal(2, Resolve(src, "B", "X"));
    }

    [Fact]
    public void DuplicatePair_UsesOccurrence()
    {
        const string src = "graph TD\n  A-->B\n  B-->C\n  A-.->B";
        Assert.Equal(0, Resolve(src, "A", "B", 0));
        Assert.Equal(2, Resolve(src, "A", "B", 1));
        Assert.Null(Resolve(src, "A", "B", 2));
    }

    [Fact]
    public void Direction_Matters() => Assert.Null(Resolve("graph TD\n  A-->B", "B", "A"));

    [Fact]
    public void MissingNodes_AndNegativeOccurrence_AreNull()
    {
        Assert.Null(Resolve("graph TD\n  A-->B", "A", "Z"));
        Assert.Null(Resolve("graph TD\n  A-->B", "A", "B", -1));
    }

    [Fact]
    public void LabeledAndThickLinks_Counted()
    {
        const string src = "graph TD\n  A -- yes --> B\n  B ==> C\n  C -->|no| D";
        Assert.Equal(1, Resolve(src, "B", "C"));
        Assert.Equal(2, Resolve(src, "C", "D"));
    }

    [Fact]
    public void Markdown_SecondBlock()
    {
        const string src = "```mermaid\ngraph TD\n  P-->Q\n```\n\n```mermaid\ngraph TD\n  A-->B-->C\n```";
        Assert.Equal(1, Resolve(src, "B", "C", md: true, index: 1));
        Assert.Null(Resolve(src, "P", "Q", md: true, index: 1));
    }

    [Fact]
    public void NonFlowchart_OrMissingBlock_IsNull()
    {
        Assert.Null(Resolve("sequenceDiagram\n  A->>B: x", "A", "B"));
        Assert.Null(Resolve("graph TD\n  A-->B", "A", "B", index: 1));
    }

    [Fact]
    public void ResolvedOrdinal_DrivesLinkStyle_Crlf()
    {
        const string src = "graph TD\r\n  A --> B & C\r\n  C --> D";
        var ordinal = Resolve(src, "A", "C");
        Assert.Equal(1, ordinal);
        var result = MermaidStyleInspectorService.ApplyStyle(src, false, 0, new StyleTarget(StyleTargetKind.Edge, "A-->C", ordinal), new MermaidStyle(StrokeColor: "#ff0000"), StyleApplyMode.NodeOverride);
        Assert.True(result.Success);
        Assert.Equal("graph TD\r\n  A --> B & C\r\n  C --> D\r\n  linkStyle 1 stroke:#ff0000", result.UpdatedSource);
    }
}
