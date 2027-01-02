using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public sealed class StructuralDiffEngineTests
{
    private static StructuralElementChange One(StructuralDiagramDiff d, StructuralElementKind kind, string key) =>
        Assert.Single(d.Changes, c => c.Kind == kind && c.Key == key);

    [Fact]
    public void Flowchart_NodesEdgesAndLegacyResult()
    {
        var d = StructuralDiffEngine.CompareDiagram("graph TD\n  A[Start] --> B[End]\n", "graph TD\n  A[Begin] --> B[End]\n  B --> C\n");
        Assert.True(d.IsStructural);
        Assert.Equal("flowchart", d.DiagramType);
        Assert.Equal(DiagramChangeKind.Modified, One(d, StructuralElementKind.Node, "A").Change);
        Assert.Equal(ElementChange.Label, One(d, StructuralElementKind.Node, "A").Details);
        Assert.Equal("Start", One(d, StructuralElementKind.Node, "A").BeforeLabel);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.Node, "C").Change);
        var edge = One(d, StructuralElementKind.Edge, "B>C#0");
        Assert.Equal(DiagramChangeKind.Added, edge.Change);
        Assert.Equal(3, edge.AfterLine);
        Assert.Equal(1, d.Legacy.Summary.AddedNodes);
        Assert.Equal(1, d.Metrics.Modified);
        Assert.Equal(2, d.Metrics.Added);
        Assert.Equal(2, d.Metrics.Unchanged); // B, A-->B
    }

    [Fact]
    public void Flowchart_SubgraphAddRemoveTitleAndMembership()
    {
        const string before = "flowchart LR\n  subgraph G1 [Old title]\n    A\n    B\n  end\n  subgraph G2\n    C\n  end\n  A --> C\n";
        const string after = "flowchart LR\n  subgraph G1 [New title]\n    A\n  end\n  subgraph G3\n    B\n  end\n  C\n  A --> C\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);

        var g1 = One(d, StructuralElementKind.Subgraph, "G1");
        Assert.Equal((DiagramChangeKind.Modified, ElementChange.Label), (g1.Change, g1.Details));
        Assert.Equal(("Old title", "New title"), (g1.BeforeLabel, g1.AfterLabel));
        Assert.Equal(DiagramChangeKind.Removed, One(d, StructuralElementKind.Subgraph, "G2").Change);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.Subgraph, "G3").Change);

        var b = One(d, StructuralElementKind.Node, "B");
        Assert.Equal(DiagramChangeKind.Modified, b.Change);
        Assert.True(b.Details.HasFlag(ElementChange.Membership));
        Assert.Equal("G3", b.ParentKey);
        var c = One(d, StructuralElementKind.Node, "C");
        Assert.True(c.Details.HasFlag(ElementChange.Membership));
        Assert.Null(c.ParentKey);
        Assert.DoesNotContain(d.Changes, x => x.Key == "A" && x.Kind == StructuralElementKind.Node);
    }

    [Fact]
    public void Class_MembersAreChildren_AndParentGetsMembersFlag()
    {
        const string before = "classDiagram\n  class Order {\n    +int id\n    +total()\n  }\n  Order --> Customer\n";
        const string after = "classDiagram\n  class Order {\n    +int id\n    +cancel()\n  }\n  Order --> Customer\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);
        Assert.Equal(DiagramChangeKind.Removed, One(d, StructuralElementKind.ClassMember, "Order.+total()").Change);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.ClassMember, "Order.+cancel()").Change);
        Assert.Equal("Order", One(d, StructuralElementKind.ClassMember, "Order.+cancel()").ParentKey);
        Assert.True(One(d, StructuralElementKind.Node, "Order").Details.HasFlag(ElementChange.Members));
        Assert.DoesNotContain(d.Changes, c => c.Key == "Customer");
    }

    [Fact]
    public void Er_AttributesAddRemoveAndTypeChange()
    {
        const string before = "erDiagram\n  CUSTOMER {\n    string name\n    int age\n    string email\n  }\n  CUSTOMER ||--o{ ORDER : places\n";
        const string after = "erDiagram\n  CUSTOMER {\n    string name PK\n    long age\n    string phone\n  }\n  CUSTOMER ||--o{ ORDER : places\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);
        Assert.Equal(DiagramChangeKind.Removed, One(d, StructuralElementKind.ErAttribute, "CUSTOMER.email").Change);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.ErAttribute, "CUSTOMER.phone").Change);
        Assert.Equal(ElementChange.Type, One(d, StructuralElementKind.ErAttribute, "CUSTOMER.age").Details);
        Assert.Equal(ElementChange.Label, One(d, StructuralElementKind.ErAttribute, "CUSTOMER.name").Details);
        Assert.True(One(d, StructuralElementKind.Node, "CUSTOMER").Details.HasFlag(ElementChange.Members));
    }

    [Fact]
    public void Sequence_MessagesByFromToLabelOccurrence_AndParticipantOrder()
    {
        const string before = "sequenceDiagram\n  participant A\n  participant B\n  participant C\n  A->>B: hello\n  B->>C: ping\n  A->>B: hello\n";
        const string after = "sequenceDiagram\n  participant B\n  participant A\n  participant C\n  A->>B: hello\n  B->>C: pong\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);
        Assert.Equal(DiagramChangeKind.Removed, One(d, StructuralElementKind.Message, "B>C:ping#0").Change);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.Message, "B>C:pong#0").Change);
        Assert.Equal(DiagramChangeKind.Removed, One(d, StructuralElementKind.Message, "A>B:hello#1").Change);
        Assert.DoesNotContain(d.Changes, c => c.Key == "A>B:hello#0");
        Assert.Equal(ElementChange.Order, One(d, StructuralElementKind.Participant, "A").Details);
        Assert.Equal(ElementChange.Order, One(d, StructuralElementKind.Participant, "B").Details);
        Assert.DoesNotContain(d.Changes, c => c.Key == "C");
    }

    [Fact]
    public void Sequence_ParticipantAliasChange()
    {
        var d = StructuralDiffEngine.CompareDiagram("sequenceDiagram\n  participant A as Alice\n  A->>A: x\n",
                                                    "sequenceDiagram\n  participant A as Alicia\n  A->>A: x\n");
        var a = One(d, StructuralElementKind.Participant, "A");
        Assert.Equal(ElementChange.Label, a.Details);
    }

    [Fact]
    public void State_CompositeParentChange_IsMembership()
    {
        const string before = "stateDiagram-v2\n  [*] --> Idle\n  state Busy {\n    Working\n  }\n  Idle --> Working\n";
        const string after = "stateDiagram-v2\n  [*] --> Idle\n  state Busy {\n    Paused\n  }\n  Working\n  Idle --> Working\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);
        var working = One(d, StructuralElementKind.State, "Working");
        Assert.True(working.Details.HasFlag(ElementChange.Membership));
        Assert.Null(working.ParentKey);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.State, "Paused").Change);
        Assert.DoesNotContain(d.Changes, c => c.Key.Contains("[*]", StringComparison.Ordinal) && c.Kind == StructuralElementKind.State);
    }

    [Fact]
    public void Rename_EqualLabelsAndOverlappingNeighbours_IsOneModifiedChange()
    {
        const string before = "graph TD\n  A[Start] --> P[Pay]\n  P --> Z[Done]\n";
        const string after = "graph TD\n  A[Start] --> Pay1[Pay]\n  Pay1 --> Z[Done]\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);
        var rename = One(d, StructuralElementKind.Node, "Pay1");
        Assert.Equal(DiagramChangeKind.Modified, rename.Change);
        Assert.Equal("P", rename.RenamedFrom);
        Assert.DoesNotContain(d.Changes, c => c.Key == "P");
        Assert.DoesNotContain(d.Changes, c => c.Kind == StructuralElementKind.Edge); // edges follow the rename
        Assert.Equal(1, d.Metrics.Renamed);
        Assert.Equal(1, d.Metrics.Modified);
        Assert.Equal((0, 0), (d.Metrics.Added, d.Metrics.Removed));
    }

    [Fact]
    public void Rename_NotDetected_WhenNeighbourhoodsDiffer()
    {
        // Copy-pasted label into a different part of the graph: no rename
        const string before = "graph TD\n  A[Start] --> P[Pay]\n  B[Other] --> Q[Queue]\n";
        const string after = "graph TD\n  A[Start] --> X[Exit]\n  B[Other] --> Q[Queue]\n  Q --> P2[Pay]\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);
        Assert.Equal(DiagramChangeKind.Removed, One(d, StructuralElementKind.Node, "P").Change);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.Node, "P2").Change);
        Assert.Equal(0, d.Metrics.Renamed);
    }

    [Fact]
    public void Rename_TieBrokenBySourceLineOrder()
    {
        const string before = "graph TD\n  A[Start] --> P[Pay]\n";
        const string after = "graph TD\n  A[Start] --> P2[Pay]\n  A --> P3[Pay]\n";
        var d = StructuralDiffEngine.CompareDiagram(before, after);
        Assert.Equal("P", One(d, StructuralElementKind.Node, "P2").RenamedFrom);
        Assert.Equal(DiagramChangeKind.Added, One(d, StructuralElementKind.Node, "P3").Change);
    }

    [Theory]
    [InlineData(1, 2, 0, 5, 37.5, 62.5)]
    [InlineData(1, 0, 0, 2, 33.3, 66.7)]
    [InlineData(0, 0, 0, 0, 0.0, 100.0)]
    [InlineData(1, 0, 0, 7, 12.5, 87.5)]
    [InlineData(3, 0, 0, 0, 100.0, 0.0)]
    public void Metrics_ChurnAndStability_RoundToOneDecimal(int added, int removed, int modified, int unchanged, double churn, double stability)
    {
        var m = StructuralDiffEngine.Metrics(added, removed, modified, unchanged, 0);
        Assert.Equal(churn, m.ChurnPercent);
        Assert.Equal(stability, m.StabilityScore);
        Assert.Equal(removed + modified + unchanged, m.BeforeElementCount);
        Assert.Equal(added + modified + unchanged, m.AfterElementCount);
    }

    [Fact]
    public void Round1_IsAwayFromZero()
    {
        Assert.Equal(0.2, StructuralDiffEngine.Round1(0.15));
        Assert.Equal(2.5, StructuralDiffEngine.Round1(2.45));
    }

    [Fact]
    public void NonStructural_FallsBackToTextMetrics()
    {
        var d = StructuralDiffEngine.CompareDiagram("mindmap\n  root\n    a\n", "mindmap\n  root\n    a\n    b\n");
        Assert.False(d.IsStructural);
        Assert.Empty(d.Changes);
        Assert.Equal(1, d.Metrics.Added);
        Assert.Equal(3, d.Metrics.Unchanged);
        Assert.Contains("+    b", d.UnifiedTextDiff);
    }

    [Fact]
    public void UnifiedTextDiff_IsFilled_ForStructuralToo()
    {
        var d = StructuralDiffEngine.CompareDiagram("graph TD\n  A --> B\n", "graph TD\n  A --> C\n");
        Assert.Contains("-  A --> B", d.UnifiedTextDiff);
        Assert.Contains("+  A --> C", d.UnifiedTextDiff);
    }

    [Fact]
    public void AddedAndRemovedDiagram_AllElementsChange()
    {
        var added = StructuralDiffEngine.CompareDiagram(null, "graph TD\n  A --> B\n");
        Assert.True(added.IsStructural);
        Assert.All(added.Changes, c => Assert.Equal(DiagramChangeKind.Added, c.Change));
        Assert.Equal(3, added.Metrics.Added);
        var removed = StructuralDiffEngine.CompareDiagram("graph TD\n  A --> B\n", "   ");
        Assert.All(removed.Changes, c => Assert.Equal(DiagramChangeKind.Removed, c.Change));
        Assert.Equal(100.0, removed.Metrics.ChurnPercent);
    }

    [Fact]
    public void CompareDocuments_UsesDocumentLines_AndPairing()
    {
        const string before = "# Doc\n\n```mermaid\ngraph TD\n  A --> B\n```\n";
        const string after = "# Doc\n\nIntro\n\n```mermaid\nsequenceDiagram\n  A->>B: hi\n```\n\n```mermaid\ngraph TD\n  A --> B\n  B --> C\n```\n";
        var doc = StructuralDiffEngine.CompareDocuments(before, after, isMarkdown: true);
        Assert.Equal(2, doc.Diagrams.Count);
        Assert.Equal(new[] { 0 }, doc.AddedDiagramIndexes);
        Assert.Empty(doc.RemovedDiagramIndexes);

        var flow = doc.Diagrams.Single(d => d.DiagramType == "flowchart");
        Assert.Equal(DiagramPairingMethod.Content, flow.PairedBy);
        Assert.Equal((0, 1), (flow.BeforeIndex, flow.AfterIndex));
        var edge = One(flow, StructuralElementKind.Edge, "B>C#0");
        Assert.Equal(13, edge.AfterLine); // document line
        Assert.Equal(11, flow.AfterStartLine);
        Assert.Equal("Doc", flow.Title);
        Assert.Equal(doc.Diagrams.Sum(d => d.Metrics.Added), doc.Totals.Added);
        Assert.True(doc.HasChanges);
    }

    [Fact]
    public void CompareDocuments_Mmd_IsOneDiagram_AndIdenticalHasNoChanges()
    {
        const string text = "graph TD\n  A --> B\n";
        var doc = StructuralDiffEngine.CompareDocuments(text, text, isMarkdown: false);
        var only = Assert.Single(doc.Diagrams);
        Assert.Empty(only.Changes);
        Assert.False(doc.HasChanges);
        Assert.Equal(100.0, doc.Totals.StabilityScore);
    }

    [Fact]
    public void Deterministic()
    {
        const string before = "flowchart LR\n  subgraph G\n    A --> B\n  end\n  C --> D\n";
        const string after = "flowchart LR\n  subgraph H\n    A --> B\n  end\n  C --> E\n";
        var a = StructuralDiffEngine.CompareDiagram(before, after);
        var b = StructuralDiffEngine.CompareDiagram(before, after);
        Assert.Equal(a.Changes, b.Changes);
    }
}
