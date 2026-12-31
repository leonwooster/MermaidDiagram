using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Source line mapping for the click-to-jump Diagram Inspector: diagram blocks, element
/// declarations per diagram kind, Locate and the inspect map payload.
/// </summary>
public class MermaidElementLocatorTests
{
    private static DiagramElement Element(IReadOnlyList<DiagramElement> elements, string id) =>
        Assert.Single(elements, e => e.Id == id);

    #region Blocks

    [Fact]
    public void EnumerateBlocks_Markdown_FindsMermaidFencesOnly()
    {
        var text = "# Doc\n\n```mermaid\ngraph TD\nA-->B\n```\n\n```js\nx\n```\n\n~~~mermaid\nsequenceDiagram\nA->>B: hi\n~~~\n";
        var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown: true);

        Assert.Equal(2, blocks.Count);
        Assert.Equal(new DiagramBlock(0, 3, 4, 5, "flowchart"), blocks[0] with { HeaderLine = 0, CloseFenceLine = null });
        Assert.Equal(4, blocks[0].HeaderLine);
        Assert.Equal(6, blocks[0].CloseFenceLine);
        Assert.True(blocks[0].IsMarkdownFence);
        Assert.Equal(1, blocks[1].Index);
        Assert.Equal(12, blocks[1].FenceLine);
        Assert.Equal("sequence", blocks[1].Type);
        Assert.Equal(15, blocks[1].CloseFenceLine);
    }

    [Fact]
    public void EnumerateBlocks_MermaidFile_IsOneBlockWithFenceLineZero()
    {
        var block = Assert.Single(MermaidElementLocator.EnumerateBlocks("graph LR\nA-->B\n\n", isMarkdown: false));
        Assert.Equal(0, block.FenceLine);
        Assert.Equal(1, block.ContentStartLine);
        Assert.Equal(2, block.ContentEndLine);
        Assert.Equal(1, block.HeaderLine);
        Assert.Null(block.CloseFenceLine);
        Assert.False(block.IsMarkdownFence);

        Assert.Empty(MermaidElementLocator.EnumerateBlocks("  \n", isMarkdown: false));
        Assert.Empty(MermaidElementLocator.EnumerateBlocks(null, isMarkdown: false));
    }

    [Fact]
    public void EnumerateBlocks_SkipsFrontMatterInitDirectivesAndComments()
    {
        var text = "---\ntitle: Flow\nconfig:\n  theme: dark\n---\n%%{init: {'theme':'forest'}}%%\n%% a comment\n\nflowchart TD\nA[Start]";
        var block = Assert.Single(MermaidElementLocator.EnumerateBlocks(text, isMarkdown: false));
        Assert.Equal(9, block.HeaderLine);
        Assert.Equal("flowchart", block.Type);
        Assert.Equal(10, Element(MermaidElementLocator.EnumerateElements(text, false), "A").Line);
    }

    [Fact]
    public void EnumerateBlocks_SkipsMultiLineInitDirective()
    {
        var text = "%%{\n  init: { 'theme': 'dark' }\n}%%\nstateDiagram-v2\nS1 --> S2";
        var block = Assert.Single(MermaidElementLocator.EnumerateBlocks(text, isMarkdown: false));
        Assert.Equal(4, block.HeaderLine);
        Assert.Equal("state", block.Type);
    }

    [Theory]
    [InlineData("graph TD", "flowchart")]
    [InlineData("flowchart LR", "flowchart")]
    [InlineData("sequenceDiagram", "sequence")]
    [InlineData("classDiagram-v2", "class")]
    [InlineData("stateDiagram", "state")]
    [InlineData("erDiagram", "er")]
    [InlineData("pie title Pets", "pie")]
    [InlineData("gantt", "gantt")]
    [InlineData("C4Context", "c4")]
    [InlineData("xychart-beta", "xychart")]
    [InlineData("whatever", "diagram")]
    public void EnumerateBlocks_DetectsType(string header, string expected)
    {
        Assert.Equal(expected, Assert.Single(MermaidElementLocator.EnumerateBlocks(header + "\n", false)).Type);
    }

    [Fact]
    public void UnsupportedDiagramTypes_HaveNoElements()
    {
        Assert.Empty(MermaidElementLocator.EnumerateElements("pie title Pets\n\"Dogs\" : 3\n\"Cats\" : 2", false));
        Assert.Empty(MermaidElementLocator.EnumerateElements("gantt\nsection A\nTask :a1, 2024-01-01, 3d", false));
    }

    #endregion

    #region Flowchart

    [Fact]
    public void Flowchart_NodesWithShapes_SeveralPerLine()
    {
        var elements = MermaidElementLocator.EnumerateElements("flowchart TD\n    A[Start] --> B(Round) & C{Decide}\n    C -->|yes| D((Done))", false);

        Assert.Equal(new[] { "A", "B", "C", "D" }, elements.Select(e => e.Id));
        Assert.All(elements, e => Assert.Equal("node", e.Kind));
        Assert.All(elements, e => Assert.Equal("flowchart", e.Type));
        Assert.Equal("Start", Element(elements, "A").Label);
        Assert.Equal("Round", Element(elements, "B").Label);
        Assert.Equal("Decide", Element(elements, "C").Label);
        Assert.Equal(2, Element(elements, "C").Line);
        Assert.Equal("Done", Element(elements, "D").Label);
        Assert.Equal(3, Element(elements, "D").Line);
    }

    [Theory]
    [InlineData("A[Label]", "[", "]")]
    [InlineData("A(Label)", "(", ")")]
    [InlineData("A{Label}", "{", "}")]
    [InlineData("A((Label))", "((", "))")]
    [InlineData("A(((Label)))", "(((", ")))")]
    [InlineData("A([Label])", "([", "])")]
    [InlineData("A[[Label]]", "[[", "]]")]
    [InlineData("A[(Label)]", "[(", ")]")]
    [InlineData("A>Label]", ">", "]")]
    [InlineData("A{{Label}}", "{{", "}}")]
    [InlineData("A[/Label/]", "[/", "/]")]
    [InlineData("A[\\Label\\]", "[\\", "\\]")]
    [InlineData("A[/Label\\]", "[/", "\\]")]
    [InlineData("A[\"Label\"]", "[", "]")]
    public void Flowchart_EveryShape_IsLocated(string declaration, string open, string close)
    {
        var text = "graph TD\n  " + declaration + " --> B";
        var location = MermaidElementLocator.Locate(text, false, 0, "A", "node");

        Assert.NotNull(location);
        Assert.Equal(2, location!.Line);
        Assert.Equal("Label", location.Label);
        Assert.Equal("Label", "  " + declaration is var line ? line.Substring(location.LabelStart, location.LabelLength) : null);
        Assert.Equal(open, location.ShapeOpen);
        Assert.Equal(close, location.ShapeClose);
        Assert.Equal(3, location.ShapeStart);
        Assert.Equal(2 + declaration.Length, location.ShapeEnd);
        Assert.Equal(MermaidElementLocator.DeclarationShape, location.DeclarationKind);
        Assert.True(location.HasExplicitLabel);
        Assert.Equal(declaration.Contains('"'), location.IsQuoted);
    }

    [Fact]
    public void Flowchart_EdgeLabels_AreNotNodes()
    {
        var elements = MermaidElementLocator.EnumerateElements(
            "graph LR\nA -- some text --> B\nB -->|label here| C\nC == thick ==> D\nD -. dotted .-> E\nE --- F\nF -.-> G\nG ==> H\nH ~~~ I\nI --o J\nJ --x K\nK <--> L", false);

        Assert.Equal(new[] { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L" }, elements.Select(e => e.Id));
    }

    [Fact]
    public void Flowchart_NoSpacesAroundArrows()
    {
        var elements = MermaidElementLocator.EnumerateElements("graph TD\nA-->B\nB---C\nC-.->D\nmy-node-->E", false);
        Assert.Equal(new[] { "A", "B", "C", "D", "my-node", "E" }, elements.Select(e => e.Id));
    }

    [Fact]
    public void Flowchart_FirstShapedLineIsTheDeclaration()
    {
        var text = "graph TD\nA --> B\nB[Second] --> C\nB[Ignored]";
        var b = MermaidElementLocator.Locate(text, false, 0, "B", "node")!;
        Assert.Equal(3, b.Line);
        Assert.Equal("Second", b.Label);

        var a = MermaidElementLocator.Locate(text, false, 0, "A", "node")!;
        Assert.Equal(2, a.Line);
        Assert.Equal(MermaidElementLocator.DeclarationBare, a.DeclarationKind);
        Assert.False(a.HasExplicitLabel);
        Assert.Equal(0, a.LabelStart);
        Assert.Equal(1, a.LabelLength);
        Assert.Equal("A", a.Label);
    }

    [Fact]
    public void Flowchart_IgnoresStylingClickAndCommentLines()
    {
        var elements = MermaidElementLocator.EnumerateElements(
            "graph TD\n%% X[comment]\nclassDef hot fill:#f00\nclass A hot\nstyle A fill:#fff\nlinkStyle 0 stroke:#f00\nclick A href \"x\"\nA[One]:::hot --> B", false);
        Assert.Equal(new[] { "A", "B" }, elements.Select(e => e.Id));
        Assert.Equal(8, Element(elements, "A").Line);
    }

    [Fact]
    public void Flowchart_QuotedLabelWithBrackets()
    {
        var location = MermaidElementLocator.Locate("graph TD\nA[\"a [b] (c)\"] --> B", false, 0, "A", "node")!;
        Assert.Equal("a [b] (c)", location.Label);
        Assert.True(location.IsQuoted);
        Assert.Equal(3, location.LabelStart);
        Assert.Equal(14, location.ShapeEnd);
    }

    [Fact]
    public void Flowchart_HeaderWithSemicolonStatements()
    {
        var elements = MermaidElementLocator.EnumerateElements("graph TD; A[One]-->B;", false);
        Assert.Equal(new[] { "A", "B" }, elements.Select(e => e.Id));
        Assert.Equal(1, Element(elements, "A").Line);
    }

    [Fact]
    public void Flowchart_Subgraphs()
    {
        var text = "flowchart TB\n  subgraph one [First Group]\n    A1-->A2\n  end\n  subgraph Second Group\n    B1\n  end\n  subgraph s3[\"Third\"]\n  end";
        var elements = MermaidElementLocator.EnumerateElements(text, false);

        var one = Element(elements, "one");
        Assert.Equal("subgraph", one.Kind);
        Assert.Equal("First Group", one.Label);
        Assert.Equal(2, one.Line);

        var second = Element(elements, "Second Group");
        Assert.Equal("Second Group", second.Label);

        var oneLocation = MermaidElementLocator.Locate(text, false, 0, "one", "subgraph")!;
        Assert.Equal(MermaidElementLocator.DeclarationSubgraphBracket, oneLocation.DeclarationKind);
        Assert.Equal("First Group", "  subgraph one [First Group]".Substring(oneLocation.LabelStart, oneLocation.LabelLength));

        var titleLocation = MermaidElementLocator.Locate(text, false, 0, "Second Group", "subgraph")!;
        Assert.Equal(MermaidElementLocator.DeclarationSubgraphTitle, titleLocation.DeclarationKind);
        Assert.Equal(11, titleLocation.LabelStart);

        Assert.Equal("Third", Element(elements, "s3").Label);
        Assert.Contains(elements, e => e.Id == "A1");
        Assert.Contains(elements, e => e.Id == "B1");
        Assert.DoesNotContain(elements, e => e.Id == "end");
    }

    #endregion

    #region Sequence

    [Fact]
    public void Sequence_ExplicitAndImplicitParticipants()
    {
        var text = "sequenceDiagram\n    participant A as Alice\n    actor B\n    A->>B: Hello\n    B-->>C: Forward\n    C-)A: Async\n    Note over A,B: note";
        var elements = MermaidElementLocator.EnumerateElements(text, false);

        Assert.Equal(new[] { "A", "B", "C" }, elements.Select(e => e.Id));
        Assert.Equal("participant", Element(elements, "A").Kind);
        Assert.Equal("Alice", Element(elements, "A").Label);
        Assert.Equal("actor", Element(elements, "B").Kind);
        Assert.Equal(3, Element(elements, "B").Line);
        Assert.Equal("participant", Element(elements, "C").Kind);
        Assert.Equal(5, Element(elements, "C").Line);

        var a = MermaidElementLocator.Locate(text, false, 0, "A", "actor")!; // participant/actor interchangeable
        Assert.Equal(MermaidElementLocator.DeclarationParticipantAs, a.DeclarationKind);
        Assert.Equal("Alice", "    participant A as Alice".Substring(a.LabelStart, a.LabelLength));

        var b = MermaidElementLocator.Locate(text, false, 0, "B", "actor")!;
        Assert.Equal(MermaidElementLocator.DeclarationParticipant, b.DeclarationKind);
        Assert.False(b.HasExplicitLabel);
        Assert.Equal(10, b.LabelStart);

        var c = MermaidElementLocator.Locate(text, false, 0, "C", "participant")!;
        Assert.Equal(MermaidElementLocator.DeclarationImplicit, c.DeclarationKind);
        Assert.Equal(9, c.LabelStart);
    }

    [Fact]
    public void Sequence_DeclarationAfterFirstMessageWins()
    {
        var text = "sequenceDiagram\nA->>B: hi\nparticipant B as Bob";
        var b = MermaidElementLocator.Locate(text, false, 0, "B", null)!;
        Assert.Equal(3, b.Line);
        Assert.Equal("Bob", b.Label);
        Assert.Equal("B", MermaidElementLocator.EnumerateElements(text, false)[1].Id);
    }

    [Fact]
    public void Sequence_ArrowVariants()
    {
        var elements = MermaidElementLocator.EnumerateElements(
            "sequenceDiagram\nA->B: x\nB-->C: x\nC-xD: x\nD--xE: x\nE->>+F: x\nF-->>-G: x\nG<<->>H: x", false);
        Assert.Equal(new[] { "A", "B", "C", "D", "E", "F", "G", "H" }, elements.Select(e => e.Id));
    }

    #endregion

    #region State, class, ER

    [Fact]
    public void State_AliasDescriptionAndTransitions()
    {
        var text = "stateDiagram-v2\n    [*] --> Idle\n    state \"Waiting for input\" as Wait\n    Idle --> Wait : start\n    Done : All finished\n    Wait --> Done\n    Done --> [*]";
        var elements = MermaidElementLocator.EnumerateElements(text, false);

        Assert.Equal(new[] { "Idle", "Wait", "Done" }, elements.Select(e => e.Id));
        Assert.All(elements, e => Assert.Equal("state", e.Kind));
        Assert.Equal("Idle", Element(elements, "Idle").Label);
        Assert.Equal(2, Element(elements, "Idle").Line);
        Assert.Equal("Waiting for input", Element(elements, "Wait").Label);
        Assert.Equal(3, Element(elements, "Wait").Line);
        Assert.Equal("All finished", Element(elements, "Done").Label);
        Assert.Equal(5, Element(elements, "Done").Line);

        Assert.Equal(MermaidElementLocator.DeclarationStateAlias, MermaidElementLocator.Locate(text, false, 0, "Wait", "state")!.DeclarationKind);
        Assert.Equal(MermaidElementLocator.DeclarationStateDescription, MermaidElementLocator.Locate(text, false, 0, "Done", "state")!.DeclarationKind);
        Assert.Equal(MermaidElementLocator.DeclarationBare, MermaidElementLocator.Locate(text, false, 0, "Idle", "state")!.DeclarationKind);
    }

    [Fact]
    public void State_CompositeAndNotesAreHandled()
    {
        var text = "stateDiagram-v2\nstate Busy {\n  Working --> Paused\n}\nnote right of Busy\n  Ghost --> Phantom\nend note\nnote left of Busy : inline";
        var elements = MermaidElementLocator.EnumerateElements(text, false);
        Assert.Equal(new[] { "Busy", "Working", "Paused" }, elements.Select(e => e.Id));
    }

    [Fact]
    public void Class_DeclarationsRelationshipsAndMembers()
    {
        var text = "classDiagram\n    Animal <|-- Duck\n    class Duck[\"Rubber Duck\"]\n    class Fish {\n        +int size\n        Ghost : nope\n    }\n    Animal : +int age\n    Zoo \"1\" --> \"*\" Animal : holds\n    class Gen~T~";
        var elements = MermaidElementLocator.EnumerateElements(text, false);

        Assert.Equal(new[] { "Animal", "Duck", "Fish", "Zoo", "Gen" }, elements.Select(e => e.Id));
        Assert.All(elements, e => Assert.Equal("class", e.Kind));
        Assert.Equal("Rubber Duck", Element(elements, "Duck").Label);
        Assert.Equal(3, Element(elements, "Duck").Line);
        Assert.Equal(4, Element(elements, "Fish").Line);

        var duck = MermaidElementLocator.Locate(text, false, 0, "Duck", "class")!;
        Assert.Equal(MermaidElementLocator.DeclarationClassLabel, duck.DeclarationKind);
        Assert.True(duck.IsQuoted);
    }

    [Fact]
    public void Er_EntitiesFromRelationshipsBlocksAndAliases()
    {
        var text = "erDiagram\n    CUSTOMER ||--o{ ORDER : places\n    ORDER ||--|{ LINE-ITEM : contains\n    CUSTOMER {\n        string name\n        NOTANENTITY x\n    }\n    p[Person] }|..|| CUSTOMER : is\n    PRODUCT[\"Catalog Product\"]";
        var elements = MermaidElementLocator.EnumerateElements(text, false);

        Assert.Equal(new[] { "CUSTOMER", "ORDER", "LINE-ITEM", "p", "PRODUCT" }, elements.Select(e => e.Id));
        Assert.All(elements, e => Assert.Equal("entity", e.Kind));
        Assert.Equal("Person", Element(elements, "p").Label);
        Assert.Equal("Catalog Product", Element(elements, "PRODUCT").Label);
        Assert.Equal(MermaidElementLocator.DeclarationEntityAlias, MermaidElementLocator.Locate(text, false, 0, "p", "entity")!.DeclarationKind);
    }

    #endregion

    #region Multi-diagram documents, Locate

    [Fact]
    public void SameIdInTwoDiagrams_IsDisambiguatedByIndex()
    {
        var text = "# A\n```mermaid\ngraph TD\nA[First]\n```\n\n~~~mermaid\ngraph LR\nA[Second]\n~~~";

        var first = MermaidElementLocator.Locate(text, 0, "A", "node")!;
        var second = MermaidElementLocator.Locate(text, 1, "A", "node")!;

        Assert.Equal(4, first.Line);
        Assert.Equal("First", first.Label);
        Assert.Equal(0, first.Block.Index);
        Assert.Equal(9, second.Line);
        Assert.Equal("Second", second.Label);
        Assert.Equal(1, second.Block.Index);
        Assert.Null(MermaidElementLocator.Locate(text, 2, "A", "node"));
        Assert.Null(MermaidElementLocator.Locate(text, 0, "Missing", "node"));
        Assert.Null(MermaidElementLocator.Locate(text, -1, "A", "node"));
        Assert.Null(MermaidElementLocator.Locate(text, 0, "", "node"));
    }

    [Fact]
    public void Locate_WithoutDocumentKind_HandlesMermaidFiles()
    {
        var location = MermaidElementLocator.Locate("graph TD\nX[Hello]", 0, "X", "node")!;
        Assert.Equal(2, location.Line);
        Assert.Equal(0, location.Block.FenceLine);
    }

    [Fact]
    public void Locate_KindMismatchFallsBackToId()
    {
        var location = MermaidElementLocator.Locate("graph TD\nX[Hello]", false, 0, "X", "state");
        Assert.NotNull(location);
        Assert.Equal("node", location!.Kind);
    }

    [Fact]
    public void Locate_CrLfDocument_ColumnsAndOffsetsIgnoreCarriageReturns()
    {
        var text = "intro\r\n```mermaid\r\ngraph TD\r\n  A[Start] --> B\r\n```\r\n";
        var location = MermaidElementLocator.Locate(text, 0, "A", "node")!;

        Assert.Equal(4, location.Line);
        Assert.Equal(4, location.LabelStart);
        var joined = string.Join("\n", text.Replace("\r\n", "\n").Split('\n'));
        var offset = location.GetAbsoluteOffset(text);
        Assert.Equal("Start", joined.Substring(offset, location.LabelLength));
    }

    [Fact]
    public void GetLineStartOffset_UsesNewlineJoinedConvention()
    {
        Assert.Equal(0, MermaidElementLocator.GetLineStartOffset("ab\ncd", 1));
        Assert.Equal(3, MermaidElementLocator.GetLineStartOffset("ab\r\ncd", 2));
        Assert.Equal(6, MermaidElementLocator.GetLineStartOffset("ab\ncd\n", 3));
    }

    [Fact]
    public void FenceInsideLongerFence_IsNotADiagram()
    {
        var text = "````markdown\n```mermaid\ngraph TD\nA\n```\n````";
        Assert.Empty(MermaidElementLocator.EnumerateBlocks(text, true));
    }

    #endregion

    #region Inspect map

    [Fact]
    public void SerializeInspectMap_ProducesCompactPayload()
    {
        var json = MermaidElementLocator.SerializeInspectMap("```mermaid\ngraph TD\nA[Start] --> B\n```\n```mermaid\nsequenceDiagram\nX->>Y: hi\n```", true);
        using var document = JsonDocument.Parse(json);
        var items = document.RootElement.EnumerateArray().ToList();

        Assert.Equal(4, items.Count);
        Assert.Equal(0, items[0].GetProperty("d").GetInt32());
        Assert.Equal("A", items[0].GetProperty("id").GetString());
        Assert.Equal("node", items[0].GetProperty("kind").GetString());
        Assert.Equal(3, items[0].GetProperty("line").GetInt32());
        Assert.Equal("Start", items[0].GetProperty("label").GetString());
        Assert.Equal("flowchart", items[0].GetProperty("type").GetString());
        Assert.Equal(1, items[2].GetProperty("d").GetInt32());
        Assert.Equal("sequence", items[2].GetProperty("type").GetString());
        Assert.Equal("participant", items[2].GetProperty("kind").GetString());
    }

    [Fact]
    public void SerializeInspectMap_EscapesScriptBreakingCharacters()
    {
        var json = MermaidElementLocator.SerializeInspectMap("graph TD\nA[\"</script><b>&'\"]", false);
        Assert.DoesNotContain("</script>", json);
        Assert.DoesNotContain("<", json);
        Assert.DoesNotContain("'", json);
        Assert.Equal("[]", MermaidElementLocator.SerializeInspectMap("", false));
    }

    #endregion
}
