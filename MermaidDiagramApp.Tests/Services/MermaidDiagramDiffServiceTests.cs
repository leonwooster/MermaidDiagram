using System.Text.Json;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MermaidDiagramDiffService: graph parsing per diagram type, node/edge classification and
/// ordering, occurrence keys, non-structural fallback, diagram pairing and the highlight payload.
/// </summary>
public class MermaidDiagramDiffServiceTests
{
    private static NodeDiff Node(DiagramDiffResult result, string id) => Assert.Single(result.Nodes, n => n.Id == id);

    private static EdgeDiff Edge(DiagramDiffResult result, string from, string to, int occurrence = 0) =>
        Assert.Single(result.Edges, e => e.From == from && e.To == to && e.Occurrence == occurrence);

    #region Flowchart

    [Fact]
    public void Flowchart_ParsesNodesLabelsShapesAndEdges()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("flowchart TD\n    A[Start] -->|go| B{Decide?}\n    B -.-> C((Done))\n    C ==> D\n");

        Assert.True(graph.IsStructural);
        Assert.Equal("flowchart", graph.DiagramType);
        Assert.Equal(new[] { "A", "B", "C", "D" }, graph.Nodes.Keys.OrderBy(k => k));
        Assert.Equal("Start", graph.Nodes["A"].Label);
        Assert.Equal("[]", graph.Nodes["A"].Shape);
        Assert.Equal("{}", graph.Nodes["B"].Shape);
        Assert.Equal("(())", graph.Nodes["C"].Shape);
        Assert.Equal("D", graph.Nodes["D"].Label);
        Assert.Null(graph.Nodes["D"].Shape);
        Assert.Equal(2, graph.Nodes["A"].Line);
        Assert.Equal(3, graph.Nodes["C"].Line);

        Assert.Equal(3, graph.Edges.Count);
        Assert.Equal(("A", "B", "arrow", "go"), (graph.Edges[0].From, graph.Edges[0].To, graph.Edges[0].Style, graph.Edges[0].Label));
        Assert.Equal("dotted", graph.Edges[1].Style);
        Assert.Equal("thick", graph.Edges[2].Style);
        Assert.Equal(4, graph.Edges[2].Line);
    }

    [Fact]
    public void Flowchart_OpenLinkStyleIsRawLinkWithoutLabel()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("graph LR\n  A ---|text| B\n  B --o C\n  C <--> D\n");

        Assert.Equal("---", graph.Edges[0].Style);
        Assert.Equal("text", graph.Edges[0].Label);
        Assert.Equal("--o", graph.Edges[1].Style);
        Assert.Equal("<arrow", graph.Edges[2].Style);
    }

    [Fact]
    public void Flowchart_AmpersandChainsExpandInMermaidOrder()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("graph TD\n  A & B --> C & D\n");
        Assert.Equal(new[] { "A>C", "A>D", "B>C", "B>D" }, graph.Edges.Select(e => e.From + ">" + e.To));
    }

    [Fact]
    public void Flowchart_AddedNodeAndEdge()
    {
        var result = MermaidDiagramDiffService.Compare("graph TD\n  A --> B\n", "graph TD\n  A --> B\n  B --> C[New]\n");

        Assert.True(result.IsStructural);
        Assert.Equal(DiagramChangeKind.Added, Node(result, "C").Kind);
        Assert.Equal("New", Node(result, "C").After!.Label);
        Assert.Equal(DiagramChangeKind.Added, Edge(result, "B", "C").Kind);
        Assert.Equal(DiagramChangeKind.Unchanged, Edge(result, "A", "B").Kind);
        Assert.Equal(1, result.Summary.AddedNodes);
        Assert.Equal(1, result.Summary.AddedEdges);
        Assert.Equal(2, result.Summary.UnchangedNodes);
        Assert.Equal(1, result.Summary.UnchangedEdges);
        Assert.True(result.Summary.HasChanges);
    }

    [Fact]
    public void Flowchart_RemovedNode_RemovesItsEdgesToo()
    {
        var result = MermaidDiagramDiffService.Compare("graph TD\n  A --> B\n  B --> C\n", "graph TD\n  A --> B\n");

        Assert.Equal(DiagramChangeKind.Removed, Node(result, "C").Kind);
        Assert.Null(Node(result, "C").After);
        var edge = Edge(result, "B", "C");
        Assert.Equal(DiagramChangeKind.Removed, edge.Kind);
        Assert.NotNull(edge.Before);
        Assert.Equal(1, result.Summary.RemovedNodes);
        Assert.Equal(1, result.Summary.RemovedEdges);
    }

    [Fact]
    public void Flowchart_LabelOnlyChange_IsModifiedLabel()
    {
        var result = MermaidDiagramDiffService.Compare("graph TD\n  A[Start] --> B\n", "graph TD\n  A[Begin] --> B\n");
        var node = Node(result, "A");
        Assert.Equal(DiagramChangeKind.Modified, node.Kind);
        Assert.Equal("label", node.ChangeDetail);
        Assert.Equal("Start", node.Before!.Label);
        Assert.Equal("Begin", node.After!.Label);
        Assert.Equal(1, result.Summary.ModifiedNodes);
    }

    [Fact]
    public void Flowchart_ShapeOnlyChange_IsModifiedShape()
    {
        var node = Node(MermaidDiagramDiffService.Compare("graph TD\n  A[Start]\n", "graph TD\n  A(Start)\n"), "A");
        Assert.Equal(DiagramChangeKind.Modified, node.Kind);
        Assert.Equal("shape", node.ChangeDetail);
    }

    [Fact]
    public void Flowchart_LabelAndShapeChange()
    {
        var node = Node(MermaidDiagramDiffService.Compare("graph TD\n  A[Start]\n", "graph TD\n  A{Go?}\n"), "A");
        Assert.Equal("label, shape", node.ChangeDetail);
    }

    [Fact]
    public void Flowchart_LabelWhitespaceAndQuotEntity_AreNotChanges()
    {
        var result = MermaidDiagramDiffService.Compare(
            "graph TD\n  A[\"Say #quot;hi#quot;\"]\n  B[Two  words]\n",
            "graph TD\n  A[Say \"hi\"]\n  B[ Two words ]\n");
        Assert.Equal(DiagramChangeKind.Unchanged, Node(result, "A").Kind);
        Assert.Equal(DiagramChangeKind.Unchanged, Node(result, "B").Kind);
        Assert.False(result.Summary.HasChanges);
    }

    [Fact]
    public void Flowchart_EdgeStyleChange_IsModifiedStyle()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("graph TD\n  A --> B\n", "graph TD\n  A -.-> B\n"), "A", "B");
        Assert.Equal(DiagramChangeKind.Modified, edge.Kind);
        Assert.Equal("style", edge.ChangeDetail);
        Assert.Equal("arrow", edge.Before!.Style);
        Assert.Equal("dotted", edge.After!.Style);
    }

    [Fact]
    public void Flowchart_EdgeLabelChange_IsModifiedLabel()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("graph TD\n  A -->|yes| B\n", "graph TD\n  A -->|no| B\n"), "A", "B");
        Assert.Equal(DiagramChangeKind.Modified, edge.Kind);
        Assert.Equal("label", edge.ChangeDetail);
    }

    [Fact]
    public void Flowchart_EdgeStyleAndLabelChange()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("graph TD\n  A -->|yes| B\n", "graph TD\n  A ==>|no| B\n"), "A", "B");
        Assert.Equal("style, label", edge.ChangeDetail);
    }

    [Fact]
    public void Flowchart_LabelSyntaxSwitch_IsUnchanged()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("graph TD\n  A -->|yes| B\n", "graph TD\n  A -- yes --> B\n"), "A", "B");
        Assert.Equal(DiagramChangeKind.Unchanged, edge.Kind);
    }

    [Fact]
    public void Flowchart_DuplicateEdges_GetOccurrenceKeys()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("graph TD\n  A --> B\n  A -->|again| B\n  B --> A\n");
        Assert.Equal(new[] { 0, 1, 0 }, graph.Edges.Select(e => e.Occurrence));
        Assert.Equal("A\u001fB\u001f1", graph.Edges[1].Key);

        var result = MermaidDiagramDiffService.Compare("graph TD\n  A --> B\n", "graph TD\n  A --> B\n  A -->|again| B\n");
        Assert.Equal(DiagramChangeKind.Unchanged, Edge(result, "A", "B", 0).Kind);
        Assert.Equal(DiagramChangeKind.Added, Edge(result, "A", "B", 1).Kind);
    }

    [Fact]
    public void Flowchart_IdRename_IsRemovedPlusAdded()
    {
        var result = MermaidDiagramDiffService.Compare("graph TD\n  A[Start] --> B\n", "graph TD\n  Start[Start] --> B\n");

        Assert.Equal(DiagramChangeKind.Removed, Node(result, "A").Kind);
        Assert.Equal(DiagramChangeKind.Added, Node(result, "Start").Kind);
        Assert.Equal(DiagramChangeKind.Removed, Edge(result, "A", "B").Kind);
        Assert.Equal(DiagramChangeKind.Added, Edge(result, "Start", "B").Kind);
        Assert.Equal(DiagramChangeKind.Unchanged, Node(result, "B").Kind);
    }

    [Fact]
    public void Flowchart_IgnoresCommentsDirectivesAndSubgraphLines()
    {
        var graph = MermaidDiagramDiffService.ParseGraph(
            "%%{init: {}}%%\ngraph TD\n  %% note\n  subgraph S [Group]\n    A --> B\n  end\n  classDef hot fill:#f00\n  class A hot\n  style B fill:#0f0\n");
        Assert.Equal(new[] { "A", "B" }, graph.Nodes.Keys.OrderBy(k => k));
        Assert.Single(graph.Edges);
    }

    [Fact]
    public void Flowchart_ClassSuffixAndAttributesKeepTheId()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("graph TD\n  A:::hot --> B@{ shape: cyl }\n");
        Assert.Contains("A", graph.Nodes.Keys);
        Assert.Contains("B", graph.Nodes.Keys);
        Assert.Equal(("A", "B"), (graph.Edges[0].From, graph.Edges[0].To));
    }

    [Fact]
    public void Flowchart_IdenticalCode_HasNoChanges()
    {
        const string code = "graph TD\n  A[Start] --> B{Ok?}\n  B -->|yes| C\n";
        var result = MermaidDiagramDiffService.Compare(code, code);
        Assert.False(result.Summary.HasChanges);
        Assert.All(result.Nodes, n => Assert.Equal(DiagramChangeKind.Unchanged, n.Kind));
        Assert.Equal(3, result.Summary.UnchangedNodes);
        Assert.Equal(2, result.Summary.UnchangedEdges);
    }

    [Fact]
    public void Ordering_IsRemovedModifiedAddedUnchanged_ThenLine()
    {
        var result = MermaidDiagramDiffService.Compare(
            "graph TD\n  A --> B\n  X[Old]\n  Y\n  Z\n",
            "graph TD\n  A --> B\n  N2\n  X[New]\n  N1\n");

        Assert.Equal(
            new[] { DiagramChangeKind.Removed, DiagramChangeKind.Removed, DiagramChangeKind.Modified, DiagramChangeKind.Added, DiagramChangeKind.Added,
                    DiagramChangeKind.Unchanged, DiagramChangeKind.Unchanged },
            result.Nodes.Select(n => n.Kind));
        Assert.Equal(new[] { "Y", "Z", "X", "N2", "N1", "A", "B" }, result.Nodes.Select(n => n.Id));
    }

    #endregion

    #region Sequence

    [Fact]
    public void Sequence_ParticipantsAndMessages()
    {
        var graph = MermaidDiagramDiffService.ParseGraph(
            "sequenceDiagram\n  participant A as Alice\n  actor B\n  A->>B: Hello\n  B-->>A: Hi back\n  A-xC: lost\n");

        Assert.True(graph.IsStructural);
        Assert.Equal("sequence", graph.DiagramType);
        Assert.Equal("Alice", graph.Nodes["A"].Label);
        Assert.Equal("participant", graph.Nodes["A"].Shape);
        Assert.Equal("actor", graph.Nodes["B"].Shape);
        Assert.Equal("C", graph.Nodes["C"].Label);
        Assert.Equal(new[] { "->>", "-->>", "-x" }, graph.Edges.Select(e => e.Style));
        Assert.Equal("Hello", graph.Edges[0].Label);
    }

    [Fact]
    public void Sequence_MessageTextChange_IsModifiedLabel()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("sequenceDiagram\n  A->>B: Hello\n", "sequenceDiagram\n  A->>B: Goodbye\n"), "A", "B");
        Assert.Equal(DiagramChangeKind.Modified, edge.Kind);
        Assert.Equal("label", edge.ChangeDetail);
    }

    [Fact]
    public void Sequence_ArrowChange_IsModifiedStyle()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("sequenceDiagram\n  A->>B: Hello\n", "sequenceDiagram\n  A--)B: Hello\n"), "A", "B");
        Assert.Equal("style", edge.ChangeDetail);
    }

    [Fact]
    public void Sequence_AddedParticipantAndMessage()
    {
        var result = MermaidDiagramDiffService.Compare("sequenceDiagram\n  A->>B: Hi\n", "sequenceDiagram\n  A->>B: Hi\n  B->>C: Forward\n");
        Assert.Equal(DiagramChangeKind.Added, Node(result, "C").Kind);
        Assert.Equal(DiagramChangeKind.Added, Edge(result, "B", "C").Kind);
    }

    [Fact]
    public void Sequence_AliasChange_IsModifiedLabel_AndActorSwitchIsShape()
    {
        var result = MermaidDiagramDiffService.Compare(
            "sequenceDiagram\n  participant A as Alice\n  participant B\n  A->>B: x\n",
            "sequenceDiagram\n  participant A as Alicia\n  actor B\n  A->>B: x\n");
        Assert.Equal("label", Node(result, "A").ChangeDetail);
        Assert.Equal("shape", Node(result, "B").ChangeDetail);
    }

    [Fact]
    public void Sequence_RemovedMessage()
    {
        var result = MermaidDiagramDiffService.Compare("sequenceDiagram\n  A->>B: one\n  A->>B: two\n", "sequenceDiagram\n  A->>B: one\n");
        Assert.Equal(DiagramChangeKind.Removed, Edge(result, "A", "B", 1).Kind);
        Assert.Equal(DiagramChangeKind.Unchanged, Edge(result, "A", "B", 0).Kind);
    }

    #endregion

    #region Class

    [Fact]
    public void Class_DeclarationsMembersAndRelations()
    {
        var graph = MermaidDiagramDiffService.ParseGraph(
            "classDiagram\n  class Animal {\n    +name\n  }\n  Duck : +swim()\n  Animal <|-- Duck\n  Zoo *-- Animal\n  Zoo --> Keeper : employs\n");

        Assert.Equal(new[] { "Animal", "Duck", "Keeper", "Zoo" }, graph.Nodes.Keys.OrderBy(k => k));
        Assert.All(graph.Nodes.Values, n => { Assert.Equal(n.Id, n.Label); Assert.Null(n.Shape); });
        Assert.Equal(new[] { "<|--", "*--", "-->" }, graph.Edges.Select(e => e.Style));
        Assert.Equal("employs", graph.Edges[2].Label);
    }

    [Fact]
    public void Class_RelationTypeChange_IsModifiedStyle()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("classDiagram\n  A <|-- B\n", "classDiagram\n  A *-- B\n"), "A", "B");
        Assert.Equal(DiagramChangeKind.Modified, edge.Kind);
        Assert.Equal("style", edge.ChangeDetail);
    }

    [Fact]
    public void Class_AddedAndRemovedClasses()
    {
        var result = MermaidDiagramDiffService.Compare("classDiagram\n  class A\n  class B\n", "classDiagram\n  class A\n  class C\n");
        Assert.Equal(DiagramChangeKind.Removed, Node(result, "B").Kind);
        Assert.Equal(DiagramChangeKind.Added, Node(result, "C").Kind);
        Assert.Equal(DiagramChangeKind.Unchanged, Node(result, "A").Kind);
    }

    [Fact]
    public void Class_MemberChanges_AreIgnored()
    {
        var result = MermaidDiagramDiffService.Compare("classDiagram\n  class A {\n    +x\n  }\n", "classDiagram\n  class A {\n    +y\n  }\n");
        Assert.True(result.IsStructural);
        Assert.False(result.Summary.HasChanges);
        Assert.True(result.TextDiff!.Summary.HasChanges);
    }

    #endregion

    #region State

    [Fact]
    public void State_StartAndEndPseudoStates()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("stateDiagram-v2\n  [*] --> Idle\n  Idle --> Busy : start\n  Busy --> [*]\n");

        Assert.Contains("[*]start", graph.Nodes.Keys);
        Assert.Contains("[*]end", graph.Nodes.Keys);
        Assert.Equal(("[*]start", "Idle"), (graph.Edges[0].From, graph.Edges[0].To));
        Assert.Equal("start", graph.Edges[1].Label);
        Assert.Equal(("Busy", "[*]end"), (graph.Edges[2].From, graph.Edges[2].To));
    }

    [Fact]
    public void State_DescriptionChange_IsModifiedLabel()
    {
        var result = MermaidDiagramDiffService.Compare(
            "stateDiagram-v2\n  Idle : Waiting\n  [*] --> Idle\n",
            "stateDiagram-v2\n  Idle : Sleeping\n  [*] --> Idle\n");
        Assert.Equal("label", Node(result, "Idle").ChangeDetail);
    }

    [Fact]
    public void State_AliasAndChoice()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("stateDiagram-v2\n  state \"Long name\" as L\n  state C <<choice>>\n  L --> C\n");
        Assert.Equal("Long name", graph.Nodes["L"].Label);
        Assert.Equal("choice", graph.Nodes["C"].Shape);
    }

    [Fact]
    public void State_TransitionLabelChangeAndAddition()
    {
        var result = MermaidDiagramDiffService.Compare(
            "stateDiagram-v2\n  A --> B : go\n",
            "stateDiagram-v2\n  A --> B : run\n  B --> C\n");
        Assert.Equal("label", Edge(result, "A", "B").ChangeDetail);
        Assert.Equal(DiagramChangeKind.Added, Edge(result, "B", "C").Kind);
        Assert.Equal(DiagramChangeKind.Added, Node(result, "C").Kind);
    }

    #endregion

    #region ER

    [Fact]
    public void Er_EntitiesRelationsAndCardinality()
    {
        var graph = MermaidDiagramDiffService.ParseGraph(
            "erDiagram\n  CUSTOMER ||--o{ ORDER : places\n  ORDER ||--|{ LINE-ITEM : \"contains\"\n  PRODUCT[\"Product item\"] {\n    string sku\n  }\n");

        Assert.Equal(new[] { "CUSTOMER", "LINE-ITEM", "ORDER", "PRODUCT" }, graph.Nodes.Keys.OrderBy(k => k));
        Assert.Equal("Product item", graph.Nodes["PRODUCT"].Label);
        Assert.Equal(new[] { "||--o{", "||--|{" }, graph.Edges.Select(e => e.Style));
        Assert.Equal("contains", graph.Edges[1].Label);
    }

    [Fact]
    public void Er_CardinalityChange_IsModifiedStyle()
    {
        var edge = Edge(MermaidDiagramDiffService.Compare("erDiagram\n  A ||--o{ B : has\n", "erDiagram\n  A ||--|{ B : has\n"), "A", "B");
        Assert.Equal(DiagramChangeKind.Modified, edge.Kind);
        Assert.Equal("style", edge.ChangeDetail);
    }

    [Fact]
    public void Er_AddedEntityAndRelation()
    {
        var result = MermaidDiagramDiffService.Compare("erDiagram\n  A ||--o{ B : has\n", "erDiagram\n  A ||--o{ B : has\n  B }|..|{ C : links\n");
        Assert.Equal(DiagramChangeKind.Added, Node(result, "C").Kind);
        Assert.Equal(DiagramChangeKind.Added, Edge(result, "B", "C").Kind);
    }

    #endregion

    #region Non-structural, empty sides

    [Fact]
    public void NonStructuralType_FallsBackToTextDiff()
    {
        var result = MermaidDiagramDiffService.Compare("pie\n  \"A\" : 1\n", "pie\n  \"A\" : 2\n");

        Assert.False(result.IsStructural);
        Assert.Equal("pie", result.DiagramType);
        Assert.Empty(result.Nodes);
        Assert.Empty(result.Edges);
        Assert.False(result.Summary.HasChanges);
        Assert.NotNull(result.TextDiff);
        Assert.Equal(1, result.TextDiff!.Summary.AddedLines);
        Assert.Equal(1, result.TextDiff.Summary.RemovedLines);
        Assert.False(MermaidDiagramDiffService.ParseGraph("gantt\n  title x\n").IsStructural);
    }

    [Fact]
    public void TypeChange_IsNonStructural()
    {
        var result = MermaidDiagramDiffService.Compare("graph TD\n  A --> B\n", "sequenceDiagram\n  A->>B: x\n");
        Assert.False(result.IsStructural);
        Assert.Equal("sequence", result.DiagramType);
    }

    [Fact]
    public void NullBefore_EverythingAdded()
    {
        var result = MermaidDiagramDiffService.Compare(null, "graph TD\n  A --> B\n");
        Assert.True(result.IsStructural);
        Assert.Equal(2, result.Summary.AddedNodes);
        Assert.Equal(1, result.Summary.AddedEdges);
        Assert.All(result.Nodes, n => Assert.Null(n.Before));
    }

    [Fact]
    public void NullAfter_EverythingRemoved()
    {
        var result = MermaidDiagramDiffService.Compare("erDiagram\n  A ||--o{ B : has\n", "  ");
        Assert.Equal("er", result.DiagramType);
        Assert.Equal(2, result.Summary.RemovedNodes);
        Assert.Equal(1, result.Summary.RemovedEdges);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("%% only a comment\n")]
    public void ParseGraph_EmptyInput_IsNonStructural(string? code)
    {
        var graph = MermaidDiagramDiffService.ParseGraph(code);
        Assert.False(graph.IsStructural);
        Assert.Empty(graph.Nodes);
        var result = MermaidDiagramDiffService.Compare(code, code);
        Assert.False(result.IsStructural);
    }

    [Fact]
    public void ParseGraph_HandlesCrlfAndFrontMatter()
    {
        var graph = MermaidDiagramDiffService.ParseGraph("---\r\ntitle: T\r\n---\r\nflowchart LR\r\n  A --> B\r\n");
        Assert.True(graph.IsStructural);
        Assert.Equal(2, graph.Nodes.Count);
        Assert.Equal(5, graph.Edges[0].Line);
    }

    #endregion

    #region PairDiagrams

    [Fact]
    public void PairDiagrams_MarkdownTitlesFromNearestHeading()
    {
        const string before = "# Doc\n\n## Login flow\n\n```mermaid\ngraph TD\n  A --> B\n```\n\nText\n\n### Data model\n```mermaid\nerDiagram\n  A ||--o{ B : has\n```\n";
        const string after = "# Doc\n\n## Login flow\n\n```mermaid\ngraph TD\n  A --> C\n```\n\nText\n\n### Data model\n```mermaid\nerDiagram\n  A ||--o{ B : has\n```\n";

        var pairs = MermaidDiagramDiffService.PairDiagrams(before, after, isMarkdown: true);

        Assert.Equal(2, pairs.Count);
        Assert.Equal("Login flow", pairs[0].Title);
        Assert.Equal("graph TD\n  A --> B", pairs[0].BeforeCode);
        Assert.Equal("graph TD\n  A --> C", pairs[0].AfterCode);
        Assert.Equal("Data model", pairs[1].Title);
        Assert.Equal(1, pairs[1].Index);
    }

    [Fact]
    public void PairDiagrams_UnequalCounts_GetNullSides()
    {
        const string one = "```mermaid\ngraph TD\n  A --> B\n```\n";
        const string three = one + "\n```mermaid\npie\n  \"x\" : 1\n```\n\n## Third\n~~~mermaid\nsequenceDiagram\n  A->>B: hi\n~~~\n";

        var added = MermaidDiagramDiffService.PairDiagrams(one, three, isMarkdown: true);
        Assert.Equal(3, added.Count);
        Assert.Null(added[1].BeforeCode);
        Assert.NotNull(added[1].AfterCode);
        Assert.Equal("Diagram 2", added[1].Title);
        Assert.Equal("Third", added[2].Title);

        var removed = MermaidDiagramDiffService.PairDiagrams(three, one, isMarkdown: true);
        Assert.Equal(3, removed.Count);
        Assert.Null(removed[2].AfterCode);
        Assert.Equal("Third", removed[2].Title);

        Assert.Empty(MermaidDiagramDiffService.PairDiagrams(null, "", isMarkdown: true));
    }

    [Fact]
    public void PairDiagrams_HeadingInsideCodeFenceIsIgnored()
    {
        const string doc = "## Real\n```bash\n# not a heading\n```\n```mermaid\ngraph TD\n  A-->B\n```\n";
        Assert.Equal("Real", MermaidDiagramDiffService.PairDiagrams(doc, doc, isMarkdown: true)[0].Title);
    }

    [Fact]
    public void PairDiagrams_MermaidFile_IsOneDiagram()
    {
        var pairs = MermaidDiagramDiffService.PairDiagrams("graph TD\n  A --> B\n", "graph TD\n  A --> B\n  B --> C\n", isMarkdown: false);
        var pair = Assert.Single(pairs);
        Assert.Equal("Diagram 1", pair.Title);
        Assert.Equal("graph TD\n  A --> B", pair.BeforeCode);
        Assert.Equal("graph TD\n  A --> B\n  B --> C", pair.AfterCode);

        var created = Assert.Single(MermaidDiagramDiffService.PairDiagrams(null, "graph TD\n  A\n", isMarkdown: false));
        Assert.Null(created.BeforeCode);
    }

    #endregion

    #region Highlight payload

    [Fact]
    public void Payload_HasSpecShape_AndOmitsUnchanged()
    {
        var result = MermaidDiagramDiffService.Compare(
            "graph TD\n  A --> B\n  B[Old] --> C\n",
            "graph TD\n  A --> B\n  B[New] --> D\n");

        using var json = JsonDocument.Parse(MermaidDiagramDiffService.BuildHighlightPayload(result));
        var root = json.RootElement;

        Assert.Equal("flowchart", root.GetProperty("type").GetString());
        Assert.True(root.GetProperty("structural").GetBoolean());

        var before = root.GetProperty("before");
        var beforeNodes = before.GetProperty("nodes");
        Assert.Equal("removed", beforeNodes.GetProperty("C").GetString());
        Assert.Equal("modified", beforeNodes.GetProperty("B").GetString());
        Assert.False(beforeNodes.TryGetProperty("A", out _));
        Assert.False(beforeNodes.TryGetProperty("D", out _));
        var beforeEdge = Assert.Single(before.GetProperty("edges").EnumerateArray());
        Assert.Equal("B", beforeEdge.GetProperty("from").GetString());
        Assert.Equal("C", beforeEdge.GetProperty("to").GetString());
        Assert.Equal(0, beforeEdge.GetProperty("occ").GetInt32());
        Assert.Equal("removed", beforeEdge.GetProperty("status").GetString());

        var afterNodes = root.GetProperty("after").GetProperty("nodes");
        Assert.Equal("added", afterNodes.GetProperty("D").GetString());
        Assert.Equal("modified", afterNodes.GetProperty("B").GetString());
        Assert.False(afterNodes.TryGetProperty("C", out _));

        var summary = root.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("addedNodes").GetInt32());
        Assert.Equal(1, summary.GetProperty("removedNodes").GetInt32());
        Assert.Equal(1, summary.GetProperty("modifiedNodes").GetInt32());
        Assert.True(summary.GetProperty("hasChanges").GetBoolean());
    }

    [Fact]
    public void Payload_EscapesScriptClosingTags()
    {
        var node = new DiagramGraphNode("</script><script>alert(1)</script>", "x", null, 1);
        var edge = new DiagramGraphEdge("</script>", "b&c", null, null, 0, 1);
        var result = new DiagramDiffResult("flowchart", true,
            new[] { new NodeDiff(node.Id, DiagramChangeKind.Added, null, node, null) },
            new[] { new EdgeDiff(edge.From, edge.To, 0, DiagramChangeKind.Removed, edge, null, null) },
            new DiagramDiffSummary(1, 0, 0, 0, 1, 0, 0, 0), null);

        var payload = MermaidDiagramDiffService.BuildHighlightPayload(result);

        Assert.DoesNotContain("</script", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<", payload);
        Assert.DoesNotContain("&", payload);
        using var json = JsonDocument.Parse(payload);
        Assert.Equal("added", json.RootElement.GetProperty("after").GetProperty("nodes").GetProperty("</script><script>alert(1)</script>").GetString());
        Assert.Equal("</script>", json.RootElement.GetProperty("before").GetProperty("edges")[0].GetProperty("from").GetString());
    }

    [Fact]
    public void Payload_NonStructural_IsEmptySides()
    {
        var result = MermaidDiagramDiffService.Compare("pie\n  \"a\" : 1\n", "pie\n  \"a\" : 2\n");
        using var json = JsonDocument.Parse(MermaidDiagramDiffService.BuildHighlightPayload(result));
        Assert.False(json.RootElement.GetProperty("structural").GetBoolean());
        Assert.Equal(0, json.RootElement.GetProperty("before").GetProperty("edges").GetArrayLength());
        Assert.Equal(JsonValueKind.Object, json.RootElement.GetProperty("after").GetProperty("nodes").ValueKind);
        Assert.Throws<ArgumentNullException>(() => MermaidDiagramDiffService.BuildHighlightPayload(null!));
    }

    #endregion
}
