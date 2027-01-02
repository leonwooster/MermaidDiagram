using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public sealed class DiffOverlaySourceBuilderTests
{
    private static OverlaySource Build(string before, string after) =>
        DiffOverlaySourceBuilder.Build(StructuralDiffEngine.CompareDiagram(before, after))!;

    [Fact]
    public void Flowchart_UnionGolden()
    {
        var o = Build("flowchart LR\n  subgraph G2 [Gone]\n    X(Round)\n  end\n  A[Start] --> B{Ok?}\n  B -.->|no| X\n  A --> C\n",
                      "flowchart LR\n  A[Start] --> B{Ok?}\n  B --> D\n");
        Assert.Equal(
            "flowchart LR\n  A[Start] --> B{Ok?}\n  B --> D\n    %% mdd-diff: removed elements\n    subgraph G2[\"Gone\"]\n        X(\"Round\")\n    end\n    C\n    B -.->|\"no\"| X\n    A --> C\n",
            o.Code);
        Assert.Equal(new Dictionary<string, string> { ["A"] = "unchanged", ["B"] = "unchanged", ["C"] = "removed", ["D"] = "added", ["X"] = "removed" }, o.NodeStatus);
        Assert.Equal(new[]
        {
            new OverlayEdgeStatus("A", "B", 0, "unchanged"), new OverlayEdgeStatus("B", "D", 0, "added"),
            new OverlayEdgeStatus("B", "X", 0, "removed"), new OverlayEdgeStatus("A", "C", 0, "removed")
        }, o.EdgeStatus);
        Assert.Equal("removed", o.SubgraphStatus["G2"]);
    }

    [Fact]
    public void Flowchart_ModifiedAndRemovedEdgeOccurrences()
    {
        var o = Build("graph TD\n  A --> B\n  A --> B\n  A[Alpha]\n", "graph TD\n  A --> B\n  A[Beta]\n");
        Assert.Equal("modified", o.NodeStatus["A"]);
        Assert.Equal(new[] { new OverlayEdgeStatus("A", "B", 0, "unchanged"), new OverlayEdgeStatus("A", "B", 1, "removed") }, o.EdgeStatus);
        Assert.EndsWith("    A --> B\n", o.Code);
    }

    [Fact]
    public void RemovedIdReusedBySubgraph_GetsSuffix()
    {
        var o = Build("graph TD\n  X[Old] --> Y\n", "graph TD\n  subgraph X\n    Y\n  end\n");
        Assert.Contains("X__mdd_removed[\"Old\"]", o.Code);
        Assert.Contains("X__mdd_removed --> Y", o.Code);
        Assert.Equal("removed", o.NodeStatus["X" + DiffOverlaySourceBuilder.RemovedSuffix]);
        Assert.Equal("added", o.SubgraphStatus["X"]);
        Assert.Equal(new OverlayEdgeStatus("X__mdd_removed", "Y", 0, "removed"), Assert.Single(o.EdgeStatus));
    }

    [Fact]
    public void State_Golden()
    {
        var o = Build("stateDiagram-v2\n  [*] --> Idle\n  Idle --> Busy : go\n  Busy : Working hard\n", "stateDiagram-v2\n  [*] --> Idle\n");
        Assert.Equal("stateDiagram-v2\n  [*] --> Idle\n    %% mdd-diff: removed elements\n    Busy : Working hard\n    Idle --> Busy : go\n", o.Code);
        Assert.Equal("removed", o.NodeStatus["Busy"]);
    }

    [Fact]
    public void Class_Golden()
    {
        var o = Build("classDiagram\n  class Order {\n    +int id\n  }\n  Order --> Customer : has\n", "classDiagram\n  class Customer\n");
        Assert.Equal("classDiagram\n  class Customer\n    %% mdd-diff: removed elements\n    class Order\n    Order : +int id\n    Order --> Customer : has\n", o.Code);
        Assert.Equal(new OverlayEdgeStatus("Order", "Customer", 0, "removed"), Assert.Single(o.EdgeStatus));
    }

    [Fact]
    public void Er_Golden()
    {
        var o = Build("erDiagram\n  CUSTOMER {\n    string name PK\n  }\n  CUSTOMER ||--o{ ORDER : places\n", "erDiagram\n  ORDER\n");
        Assert.Equal("erDiagram\n  ORDER\n    %% mdd-diff: removed elements\n    CUSTOMER {\n        string name PK\n    }\n    CUSTOMER ||--o{ ORDER : places\n", o.Code);
        Assert.Equal("unchanged", o.NodeStatus["ORDER"]);
    }

    [Fact]
    public void Sequence_RemovedMessageReinsertedAtItsBeforePosition()
    {
        var o = Build("sequenceDiagram\n  A->>B: one\n  B->>C: two\n  A->>B: three\n", "sequenceDiagram\n  A->>B: one\n  A->>B: three\n");
        Assert.Equal("sequenceDiagram\n  A->>B: one\n    B-->>C: ⌫ two\n  A->>B: three\n", o.Code);
        Assert.Equal(new[]
        {
            new OverlayEdgeStatus("A", "B", 0, "unchanged"), new OverlayEdgeStatus("B", "C", 0, "removed"), new OverlayEdgeStatus("A", "B", 1, "unchanged")
        }, o.EdgeStatus);
    }

    [Fact]
    public void Sequence_RemovedBeforeFirstMessage()
    {
        var o = Build("sequenceDiagram\n  participant A\n  A->>A: first\n  A->>A: second\n", "sequenceDiagram\n  participant A\n  A->>A: second\n");
        Assert.Equal("sequenceDiagram\n  participant A\n    A-->>A: ⌫ first\n  A->>A: second\n", o.Code);
    }

    [Fact]
    public void WholeDiagramRemoved_UsesBeforeCode_AllRemoved()
    {
        var o = Build("graph TD\n  A --> B\n", "");
        Assert.Equal("graph TD\n  A --> B\n", o.Code);
        Assert.All(o.NodeStatus.Values, s => Assert.Equal("removed", s));
        Assert.All(o.EdgeStatus, e => Assert.Equal("removed", e.Status));
    }

    [Fact]
    public void WholeDiagramAdded_AllAdded_NoRemovedBlock()
    {
        var o = Build("", "graph TD\n  A --> B\n");
        Assert.DoesNotContain("mdd-diff", o.Code);
        Assert.All(o.NodeStatus.Values, s => Assert.Equal("added", s));
    }

    [Fact]
    public void NonStructural_HasNoUnion()
    {
        Assert.Null(DiffOverlaySourceBuilder.Build(StructuralDiffEngine.CompareDiagram("mindmap\n  a\n", "mindmap\n  b\n")));
        Assert.Null(DiffOverlaySourceBuilder.Build(StructuralDiffEngine.CompareDiagram("graph TD\n A\n", "sequenceDiagram\n A->>B: x\n")));
    }

    [Fact]
    public void Deterministic_TwoRunsByteEqual()
    {
        const string before = "flowchart TD\n  subgraph S [Sub]\n    P[Pay] --> Q((Queue))\n  end\n  A --> P\n  A ==> R>Flag]\n";
        const string after = "flowchart TD\n  A --> Z\n";
        var a = Build(before, after);
        var b = Build(before, after);
        Assert.Equal(a.Code, b.Code);
        Assert.Equal(a.NodeStatus, b.NodeStatus);
        Assert.Equal(a.EdgeStatus, b.EdgeStatus);
        Assert.Contains("Q((\"Queue\"))", a.Code);
        Assert.Contains("R>\"Flag\"]", a.Code);
        Assert.Contains("A ==> R", a.Code);
    }

    [Theory]
    [InlineData(null, null, "-->")]
    [InlineData("dotted", null, "-.->")]
    [InlineData("thick", "x", "==>|\"x\"|")]
    [InlineData("<arrow", null, "<-->")]
    [InlineData("---", "a|b", "---|\"a#124;b\"|")]
    public void FlowArrow_MapsStyles(string? style, string? label, string expected) =>
        Assert.Equal(expected, DiffOverlaySourceBuilder.FlowArrow(style, label));
}
