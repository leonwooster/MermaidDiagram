using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>PrDiffHighlightBuilder (§3.5.6): flowchart-only classDef/class/linkStyle appends.</summary>
public class PrDiffHighlightBuilderTests
{
    private const string Before = "flowchart TD\n  A[Start] --> B[Pay]\n  B --> L[Legacy]";
    private const string After = "flowchart TD\n  A[Start] --> B[Pay 3DS]\n  B --> F[Fraud]\n  F --> N[Notify]";

    private static DiagramDiffResult Diff() => MermaidDiagramDiffService.Compare(Before, After);

    [Fact]
    public void After_MarksAddedAndModifiedNodes()
    {
        var code = PrDiffHighlightBuilder.Build(After, Diff(), PrDiffSide.After);
        Assert.StartsWith(After, code);
        Assert.Contains(PrDiffHighlightBuilder.AddedClassDef, code);
        Assert.Contains(PrDiffHighlightBuilder.ModifiedClassDef, code);
        Assert.Contains("class F,N mddAdded", code);
        Assert.Contains("class B mddModified", code);
        Assert.DoesNotContain("mddRemoved", code);
    }

    [Fact]
    public void Before_MarksRemovedAndModifiedNodes()
    {
        var code = PrDiffHighlightBuilder.Build(Before, Diff(), PrDiffSide.Before);
        Assert.Contains(PrDiffHighlightBuilder.RemovedClassDef, code);
        Assert.Contains("class L mddRemoved", code);
        Assert.Contains("class B mddModified", code);
        Assert.DoesNotContain("mddAdded", code);
    }

    [Fact]
    public void After_LinkStyle_UsesThatSidesEdgeOrdinals()
    {
        var code = PrDiffHighlightBuilder.Build(After, Diff(), PrDiffSide.After);
        // After edges: 0 A-->B (unchanged), 1 B-->F (added), 2 F-->N (added)
        Assert.Contains("linkStyle 1,2 " + PrDiffHighlightBuilder.AddedLinkStyle, code);
    }

    [Fact]
    public void Before_LinkStyle_MarksRemovedEdges()
    {
        var code = PrDiffHighlightBuilder.Build(Before, Diff(), PrDiffSide.Before);
        Assert.Contains("linkStyle 1 " + PrDiffHighlightBuilder.RemovedLinkStyle, code);
    }

    [Fact]
    public void ModifiedEdges_GetTheModifiedLinkStyle()
    {
        var before = "flowchart LR\n  A --> B\n  B --> C";
        var after = "flowchart LR\n  A --> B\n  B -.-> C";
        var code = PrDiffHighlightBuilder.Build(after, MermaidDiagramDiffService.Compare(before, after), PrDiffSide.After);
        Assert.Contains("linkStyle 1 " + PrDiffHighlightBuilder.ModifiedLinkStyle, code);
    }

    [Fact]
    public void ChainedAndAmpersandEdges_UseGlobalOrdinals()
    {
        var before = "flowchart LR\n  A --> B --> C";
        var after = "flowchart LR\n  A --> B --> C\n  X & Y --> C";
        var code = PrDiffHighlightBuilder.Build(after, MermaidDiagramDiffService.Compare(before, after), PrDiffSide.After);
        Assert.Contains("linkStyle 2,3 ", code);
        Assert.Contains("class X,Y mddAdded", code);
    }

    [Fact]
    public void NoChangesOnThisSide_ReturnsCodeUnchanged()
    {
        var before = "flowchart TD\n  A --> B";
        var after = "flowchart TD\n  A --> B\n  B --> C";
        var diff = MermaidDiagramDiffService.Compare(before, after);
        Assert.Equal(before, PrDiffHighlightBuilder.Build(before, diff, PrDiffSide.Before));
    }

    [Fact]
    public void Sequence_IsEmittedUnchanged()
    {
        var before = "sequenceDiagram\n  A->>B: hi";
        var after = "sequenceDiagram\n  A->>B: hi\n  B->>C: yo";
        Assert.Equal(after, PrDiffHighlightBuilder.Build(after, MermaidDiagramDiffService.Compare(before, after), PrDiffSide.After));
    }

    [Fact]
    public void NonStructural_IsEmittedUnchanged()
    {
        var before = "pie\n  \"a\" : 1";
        var after = "pie\n  \"a\" : 2";
        Assert.Equal(after, PrDiffHighlightBuilder.Build(after, MermaidDiagramDiffService.Compare(before, after), PrDiffSide.After));
    }

    [Fact]
    public void ExistingClassDefs_AreNotOverwritten()
    {
        var before = "flowchart TD\n  classDef added fill:#000\n  A --> B";
        var after = "flowchart TD\n  classDef added fill:#000\n  A --> B\n  B --> C";
        var code = PrDiffHighlightBuilder.Build(after, MermaidDiagramDiffService.Compare(before, after), PrDiffSide.After);
        Assert.Contains("classDef added fill:#000", code);
        Assert.Contains("classDef mddAdded", code);
        Assert.Equal(1, code.Split("classDef added ").Length - 1);
    }

    [Fact]
    public void AppendedLines_ParseAsDirectives_AndKeepTheGraph()
    {
        var code = PrDiffHighlightBuilder.Build(After, Diff(), PrDiffSide.After);
        var reparsed = MermaidDiagramDiffService.ParseGraph(code);
        var original = MermaidDiagramDiffService.ParseGraph(After);
        Assert.Equal(original.Nodes.Keys.OrderBy(k => k), reparsed.Nodes.Keys.OrderBy(k => k));
        Assert.Equal(original.Edges.Count, reparsed.Edges.Count);
    }

    [Fact]
    public void CrlfCode_KeepsCrlf()
    {
        var after = After.Replace("\n", "\r\n");
        var code = PrDiffHighlightBuilder.Build(after, MermaidDiagramDiffService.Compare(Before, after), PrDiffSide.After);
        Assert.Contains("\r\n    class F,N mddAdded", code);
    }

    [Fact]
    public void EmptyOrNullInputs_AreSafe()
    {
        Assert.Equal(string.Empty, PrDiffHighlightBuilder.Build("", Diff(), PrDiffSide.After));
        Assert.Equal(After, PrDiffHighlightBuilder.Build(After, null!, PrDiffSide.After));
    }

    [Theory]
    [InlineData("A", true)]
    [InlineData("node_1", true)]
    [InlineData("a-b.c", true)]
    [InlineData("a b", false)]
    [InlineData("a,b", false)]
    [InlineData("", false)]
    public void IsSafeId(string id, bool expected) => Assert.Equal(expected, PrDiffHighlightBuilder.IsSafeId(id));
}
