using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.7: Compare(string, string) and CompareGraphs(ParseGraph, ParseGraph) give the same structural results.</summary>
public class MermaidDiagramDiffServiceCompareGraphsTests
{
    public static IEnumerable<object?[]> Fixtures()
    {
        yield return new object?[] { "flowchart TD\n  A[Start] --> B[End]", "flowchart TD\n  A[Start] --> B[End]\n  B --> C{Done?}" };
        yield return new object?[] { "flowchart TD\n  A[Start] --> B\n  B --> C", "flowchart TD\n  A[Begin] --> C" };
        yield return new object?[] { "flowchart LR\n  A --> B\n  A --> B", "flowchart LR\n  A -.-> B\n  A --> B" };
        yield return new object?[] { "sequenceDiagram\n  Alice->>Bob: Hi", "sequenceDiagram\n  Alice->>Bob: Hello\n  Bob-->>Alice: Yo" };
        yield return new object?[] { "classDiagram\n  Animal <|-- Dog", "classDiagram\n  Animal <|-- Dog\n  Animal <|-- Cat" };
        yield return new object?[] { "stateDiagram-v2\n  [*] --> Idle\n  Idle --> Busy", "stateDiagram-v2\n  [*] --> Idle\n  Idle --> Done" };
        yield return new object?[] { "erDiagram\n  USER ||--o{ POST : writes", "erDiagram\n  USER ||--|{ POST : writes\n  POST }o--o{ TAG : has" };
        yield return new object?[] { null, "flowchart TD\n  A --> B" };
        yield return new object?[] { "flowchart TD\n  A --> B", null };
        yield return new object?[] { "pie\n  \"a\" : 1", "pie\n  \"a\" : 2" };
        yield return new object?[] { "flowchart TD\n  A --> B", "sequenceDiagram\n  A->>B: x" };
        yield return new object?[] { "flowchart TD\n  A --> B", "flowchart TD\n  A --> B" };
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void CompareGraphs_MatchesCompare(string? before, string? after)
    {
        var expected = MermaidDiagramDiffService.Compare(before, after);
        var actual = MermaidDiagramDiffService.CompareGraphs(MermaidDiagramDiffService.ParseGraph(before), MermaidDiagramDiffService.ParseGraph(after));

        Assert.Equal(expected.DiagramType, actual.DiagramType);
        Assert.Equal(expected.IsStructural, actual.IsStructural);
        Assert.Equal(expected.Summary, actual.Summary);
        Assert.Equal(expected.Nodes, actual.Nodes);
        Assert.Equal(expected.Edges, actual.Edges);
        Assert.NotNull(expected.TextDiff);
        Assert.Null(actual.TextDiff);
    }

    [Fact]
    public void CompareGraphs_NullArguments_Throw()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("flowchart TD\nA");
        Assert.Throws<ArgumentNullException>(() => MermaidDiagramDiffService.CompareGraphs(null!, graph));
        Assert.Throws<ArgumentNullException>(() => MermaidDiagramDiffService.CompareGraphs(graph, null!));
    }

    [Fact]
    public void CompareGraphs_HandBuiltGraphs()
    {
        var nodes = new Dictionary<string, DiagramGraphNode> { ["a"] = new("a", "A", null, 1), ["b"] = new("b", "B", null, 2) };
        var before = new DiagramGraph("flowchart", nodes, new[] { new DiagramGraphEdge("a", "b", "arrow", null, 0, 3) }, true);
        var after = new DiagramGraph("flowchart", new Dictionary<string, DiagramGraphNode> { ["a"] = new("a", "A2", null, 1) }, Array.Empty<DiagramGraphEdge>(), true);

        var diff = MermaidDiagramDiffService.CompareGraphs(before, after);
        Assert.True(diff.IsStructural);
        Assert.Equal(1, diff.Summary.ModifiedNodes);
        Assert.Equal(1, diff.Summary.RemovedNodes);
        Assert.Equal(1, diff.Summary.RemovedEdges);
    }
}
