using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 <see cref="MermaidLabelEditService.RenameLabel"/> per family (flowchart node / edge / subgraph, state and
/// transition, ER entity alias and relationship, class and relationship, sequence message), run as .mmd and as the
/// second fence of a Markdown document, LF and CRLF. Only label columns change: ids, shapes, <c>:::class</c>,
/// comments and indentation stay; every success is exactly one <see cref="SourceEdit"/>.
/// </summary>
public class MermaidLabelEditServiceTests
{
    public enum Host { Mmd, Markdown, MmdCrlf, MarkdownCrlf }

    private static bool IsMarkdown(Host host) => host is Host.Markdown or Host.MarkdownCrlf;

    private static string Wrap(string diagram, Host host)
    {
        var text = IsMarkdown(host)
            ? "# Doc\n\n```mermaid\ngraph LR\n  X --> Y\n```\n\nText\n\n```mermaid\n" + diagram + "\n```\n\nTail\n"
            : diagram;
        return host is Host.MmdCrlf or Host.MarkdownCrlf ? text.Replace("\n", "\r\n") : text;
    }

    public static IEnumerable<object[]> Hosts() => Enum.GetValues<Host>().Select(h => new object[] { h });

    private static CanvasEditResult Rename(string diagram, Host host, CanvasLabelTarget target, string label) =>
        MermaidLabelEditService.RenameLabel(Wrap(diagram, host), IsMarkdown(host) ? 1 : 0, target, label, IsMarkdown(host));

    /// <summary>Runs the rename and checks the result against <paramref name="expected"/> and the single-edit contract.</summary>
    private static CanvasEditResult AssertRename(string diagram, Host host, CanvasLabelTarget target, string label, string expected)
    {
        var source = Wrap(diagram, host);
        var result = MermaidLabelEditService.RenameLabel(source, IsMarkdown(host) ? 1 : 0, target, label, IsMarkdown(host));
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(Wrap(expected, host), result.UpdatedSource);
        Assert.NotNull(result.Edit);
        Assert.True(MermaidSourceEditService.TryApply(source, result.Edit!, out var applied));
        Assert.Equal(result.UpdatedSource, applied);
        return result;
    }

    // ---------------- flowchart nodes ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void Node_Shaped_ReplacesLabelOnly(Host host) =>
        AssertRename("graph TD\n    A[Start] --> B", host, CanvasLabelTarget.ForNode("A"), "Begin", "graph TD\n    A[Begin] --> B");

    [Theory, MemberData(nameof(Hosts))]
    public void Node_Quoted_StaysQuoted(Host host) =>
        AssertRename("graph TD\n    A[\"Start\"] --> B", host, CanvasLabelTarget.ForNode("A"), "Go", "graph TD\n    A[\"Go\"] --> B");

    [Theory, MemberData(nameof(Hosts))]
    public void Node_KeepsShapeClassAndComment(Host host) =>
        AssertRename("graph TD\n\tA((x)):::hot --> B %% note", host, CanvasLabelTarget.ForNode("A"), "y", "graph TD\n\tA((y)):::hot --> B %% note");

    [Theory, MemberData(nameof(Hosts))]
    public void Node_SpecialCharacters_AreQuoted(Host host) =>
        AssertRename("graph TD\n    A[x]", host, CanvasLabelTarget.ForNode("A"), "a (b) \"c\"", "graph TD\n    A[\"a (b) #quot;c#quot;\"]");

    [Theory, MemberData(nameof(Hosts))]
    public void Node_Bare_GetsDefaultShapeAtFirstMention(Host host) =>
        AssertRename("graph TD\n    A --> B\n    B --> C", host, CanvasLabelTarget.ForNode("B"), "Middle", "graph TD\n    A --> B[Middle]\n    B --> C");

    [Fact]
    public void Node_BareWithClass_ShapeGoesBeforeClass() =>
        AssertRename("graph TD\n  B:::c --> D", Host.Mmd, CanvasLabelTarget.ForNode("B"), "L", "graph TD\n  B[L]:::c --> D");

    [Fact]
    public void Node_UsesFirstShapedDeclaration_NotLaterMentions() =>
        AssertRename("graph TD\n  A --> B\n  B(Round)\n  B --> C", Host.Mmd, CanvasLabelTarget.ForNode("B"), "R2", "graph TD\n  A --> B\n  B(R2)\n  B --> C");

    [Fact]
    public void Node_AttributeLabel_IsReplaced() =>
        AssertRename("graph TD\n  A@{ shape: cyl, label: \"Old\" }", Host.Mmd, CanvasLabelTarget.ForNode("A"), "New", "graph TD\n  A@{ shape: cyl, label: \"New\" }");

    [Fact]
    public void Node_AttributeWithoutLabel_GetsOne() =>
        AssertRename("graph TD\n  A@{ shape: cyl }", Host.Mmd, CanvasLabelTarget.ForNode("A"), "New", "graph TD\n  A@{ label: \"New\", shape: cyl }");

    [Fact]
    public void Node_OnHeaderLine() =>
        AssertRename("graph TD; A-->B", Host.Mmd, CanvasLabelTarget.ForNode("B"), "Bee", "graph TD; A-->B[Bee]");

    [Fact]
    public void Node_InsideSubgraph_KeepsIndent() =>
        AssertRename("graph TD\n  subgraph s\n      A{Q}\n  end", Host.Mmd, CanvasLabelTarget.ForNode("A"), "Ok?", "graph TD\n  subgraph s\n      A{Ok?}\n  end");

    [Fact]
    public void Node_WhenSubgraphId_RenamesSubgraph() =>
        AssertRename("graph TD\n  subgraph s [Old]\n    A\n  end", Host.Mmd, CanvasLabelTarget.ForNode("s"), "New", "graph TD\n  subgraph s [New]\n    A\n  end");

    [Fact]
    public void Node_SameLabel_IsNoChange()
    {
        var result = Rename("graph TD\n  A[Same]", Host.Mmd, CanvasLabelTarget.ForNode("A"), "Same");
        Assert.True(result.Success);
        Assert.Null(result.Edit);
        Assert.Equal(CanvasDocument.NoChangeSummary, result.Summary);
    }

    // ---------------- flowchart edges ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void Edge_PipeLabel_Replaced(Host host) =>
        AssertRename("graph TD\n    A -->|yes| B", host, CanvasLabelTarget.ForEdge("A", "B"), "no", "graph TD\n    A -->|no| B");

    [Theory, MemberData(nameof(Hosts))]
    public void Edge_TextLabel_Replaced(Host host) =>
        AssertRename("graph TD\n    A -- yes --> B", host, CanvasLabelTarget.ForEdge("A", "B"), "no way", "graph TD\n    A -- no way --> B");

    [Theory, MemberData(nameof(Hosts))]
    public void Edge_NoLabel_PipeInserted(Host host) =>
        AssertRename("graph TD\n    A --> B %% c", host, CanvasLabelTarget.ForEdge("A", "B"), "go", "graph TD\n    A -->|go| B %% c");

    [Theory, MemberData(nameof(Hosts))]
    public void Edge_RemovePipeLabel(Host host) =>
        AssertRename("graph TD\n    A -->|yes| B", host, CanvasLabelTarget.ForEdge("A", "B"), "", "graph TD\n    A --> B");

    [Theory]
    [InlineData("A -- yes --> B", "A --> B")]
    [InlineData("A -. yes .-> B", "A -.-> B")]
    [InlineData("A == yes ==> B", "A ==> B")]
    [InlineData("A -- yes --- B", "A --- B")]
    public void Edge_RemoveTextLabel(string line, string expected) =>
        AssertRename("graph TD\n  " + line, Host.Mmd, CanvasLabelTarget.ForEdge("A", "B"), " ", "graph TD\n  " + expected);

    [Fact]
    public void Edge_TextLabelWithDashes_IsQuoted() =>
        AssertRename("graph TD\n  A -- x --> B", Host.Mmd, CanvasLabelTarget.ForEdge("A", "B"), "a-b", "graph TD\n  A -- \"a-b\" --> B");

    [Fact]
    public void Edge_PipeLabelNeedingQuotes() =>
        AssertRename("graph TD\n  A --> B", Host.Mmd, CanvasLabelTarget.ForEdge("A", "B"), "f(x)", "graph TD\n  A -->|\"f(x)\"| B");

    [Fact]
    public void Edge_PipeCharacter_IsRefused()
    {
        var result = Rename("graph TD\n  A --> B", Host.Mmd, CanvasLabelTarget.ForEdge("A", "B"), "a|b");
        Assert.False(result.Success);
        Assert.Equal(MermaidLabelEditService.PipeInLabelMessage, result.ErrorMessage);
    }

    [Fact]
    public void Edge_Occurrence_SelectsSecondEdge() =>
        AssertRename("graph TD\n  A --> B\n  A -->|two| B", Host.Mmd, CanvasLabelTarget.ForEdge("A", "B", 1), "2", "graph TD\n  A --> B\n  A -->|2| B");

    [Fact]
    public void Edge_InChain() =>
        AssertRename("graph TD\n  A --> B --> C", Host.Mmd, CanvasLabelTarget.ForEdge("B", "C"), "then", "graph TD\n  A --> B -->|then| C");

    [Fact]
    public void Edge_RemoveWhenNone_IsNoOpSuccess()
    {
        var result = Rename("graph TD\n  A --> B", Host.Mmd, CanvasLabelTarget.ForEdge("A", "B"), "");
        Assert.True(result.Success);
        Assert.Null(result.Edit);
    }

    [Fact]
    public void Edge_Unknown_Fails() =>
        Assert.False(Rename("graph TD\n  A --> B", Host.Mmd, CanvasLabelTarget.ForEdge("B", "A"), "x").Success);

    // ---------------- subgraphs ----------------

    [Theory]
    [InlineData("subgraph s [Old]", "subgraph s [New name]")]
    [InlineData("subgraph s[\"Old\"]", "subgraph s[\"New name\"]")]
    [InlineData("subgraph s", "subgraph s [New name]")]
    [InlineData("subgraph Old Title", "subgraph New name")]
    [InlineData("subgraph \"Old\"", "subgraph \"New name\"")]
    public void Subgraph_TitleForms(string header, string expected)
    {
        var id = header.Contains("Old Title") ? "Old Title" : header.Contains("\"Old\"") && !header.Contains('[') ? "Old" : "s";
        AssertRename("graph TD\n  " + header + "\n    A\n  end", Host.Mmd, CanvasLabelTarget.ForSubgraph(id), "New name", "graph TD\n  " + expected + "\n    A\n  end");
    }

    [Theory, MemberData(nameof(Hosts))]
    public void Subgraph_Nested_WithComment(Host host) =>
        AssertRename("graph TD\n  subgraph o\n    subgraph i [In] %% c\n      A\n    end\n  end", host, CanvasLabelTarget.ForSubgraph("i"), "Inner",
            "graph TD\n  subgraph o\n    subgraph i [Inner] %% c\n      A\n    end\n  end");

    [Fact]
    public void Subgraph_Unknown_Fails() =>
        Assert.False(Rename("graph TD\n  A", Host.Mmd, CanvasLabelTarget.ForSubgraph("zz"), "x").Success);

    // ---------------- state ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void State_AliasBefore(Host host) =>
        AssertRename("stateDiagram-v2\n    state \"Old\" as S1\n    [*] --> S1", host, CanvasLabelTarget.ForState("S1"), "New", "stateDiagram-v2\n    state \"New\" as S1\n    [*] --> S1");

    [Fact]
    public void State_AliasAfter() =>
        AssertRename("stateDiagram-v2\n  state S1 as \"Old\"", Host.Mmd, CanvasLabelTarget.ForState("S1"), "N \"q\"", "stateDiagram-v2\n  state S1 as \"N #quot;q#quot;\"");

    [Theory, MemberData(nameof(Hosts))]
    public void State_Description(Host host) =>
        AssertRename("stateDiagram-v2\n    S1 : old text\n    S1 --> S2", host, CanvasLabelTarget.ForState("S1"), "new text", "stateDiagram-v2\n    S1 : new text\n    S1 --> S2");

    [Theory, MemberData(nameof(Hosts))]
    public void State_Bare_InsertsAliasBeforeFirstMention(Host host) =>
        AssertRename("stateDiagram-v2\n    [*] --> Idle\n    Idle --> Busy", host, CanvasLabelTarget.ForState("Busy"), "Working",
            "stateDiagram-v2\n    [*] --> Idle\n    state \"Working\" as Busy\n    Idle --> Busy");

    [Fact]
    public void State_NestedChild_StaysInComposite()
    {
        var result = AssertRename("stateDiagram-v2\n  state P {\n    [*] --> C\n  }", Host.Mmd, CanvasLabelTarget.ForState("C"), "Child",
            "stateDiagram-v2\n  state P {\n    [*] --> C\n    state \"Child\" as C\n  }".Replace("    [*] --> C\n    state \"Child\" as C", "    state \"Child\" as C\n    [*] --> C"));
        var model = StateStatementParser.Parse(result.UpdatedSource)!;
        Assert.Equal("P", model.Find("C")!.ParentId);
        Assert.Equal("Child", model.Find("C")!.DisplayName);
    }

    [Fact]
    public void State_Pseudo_IsRefused() =>
        Assert.False(Rename("stateDiagram-v2\n  [*] --> A", Host.Mmd, CanvasLabelTarget.ForState("__start"), "x").Success);

    [Theory, MemberData(nameof(Hosts))]
    public void Transition_ReplaceAddRemove(Host host)
    {
        AssertRename("stateDiagram-v2\n    A --> B : go", host, CanvasLabelTarget.ForEdge("A", "B"), "stop", "stateDiagram-v2\n    A --> B : stop");
        AssertRename("stateDiagram-v2\n    A --> B", host, CanvasLabelTarget.ForEdge("A", "B"), "go", "stateDiagram-v2\n    A --> B : go");
        AssertRename("stateDiagram-v2\n    A --> B : go", host, CanvasLabelTarget.ForEdge("A", "B"), "", "stateDiagram-v2\n    A --> B");
    }

    [Fact]
    public void Transition_PseudoIdsAndOccurrence() =>
        AssertRename("stateDiagram-v2\n  [*] --> A\n  [*] --> A : two", Host.Mmd, CanvasLabelTarget.ForEdge("__start", "A", 1), "2", "stateDiagram-v2\n  [*] --> A\n  [*] --> A : 2");

    [Fact]
    public void Transition_WithClassSuffix() =>
        AssertRename("stateDiagram-v2\n  A:::x --> B:::y", Host.Mmd, CanvasLabelTarget.ForEdge("A", "B"), "t", "stateDiagram-v2\n  A:::x --> B:::y : t");

    // ---------------- ER ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void Entity_AliasReplaced(Host host) =>
        AssertRename("erDiagram\n    CUSTOMER[\"Old\"] {\n        string name\n    }", host, CanvasLabelTarget.ForEntity("CUSTOMER"), "Client",
            "erDiagram\n    CUSTOMER[\"Client\"] {\n        string name\n    }");

    [Theory, MemberData(nameof(Hosts))]
    public void Entity_AliasInserted(Host host) =>
        AssertRename("erDiagram\n    CUSTOMER {\n        string name\n    }", host, CanvasLabelTarget.ForEntity("CUSTOMER"), "Client",
            "erDiagram\n    CUSTOMER[\"Client\"] {\n        string name\n    }");

    [Fact]
    public void Entity_Implicit_GetsDeclarationLine() =>
        AssertRename("erDiagram\n  A ||--o{ B : has", Host.Mmd, CanvasLabelTarget.ForEntity("B"), "Bee", "erDiagram\n  B[\"Bee\"]\n  A ||--o{ B : has");

    [Fact]
    public void Entity_BareLine() =>
        AssertRename("erDiagram\n  A\n  A ||--o{ B : has", Host.Mmd, CanvasLabelTarget.ForEntity("A"), "Ay", "erDiagram\n  A[\"Ay\"]\n  A ||--o{ B : has");

    [Theory]
    [InlineData("places", "buys", "buys")]
    [InlineData("places", "buys often", "\"buys often\"")]
    [InlineData("\"places\"", "buys", "\"buys\"")]
    [InlineData("places", "", "\"\"")]
    public void ErRelationship_Label(string old, string label, string expected) =>
        AssertRename("erDiagram\n  CUSTOMER ||--o{ ORDER : " + old, Host.Mmd, CanvasLabelTarget.ForEdge("CUSTOMER", "ORDER"), label,
            "erDiagram\n  CUSTOMER ||--o{ ORDER : " + expected);

    // ---------------- class ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void Class_LabelReplaced(Host host) =>
        AssertRename("classDiagram\n    class A[\"Old\"]\n    A <|-- B", host, CanvasLabelTarget.ForClass("A"), "Animal", "classDiagram\n    class A[\"Animal\"]\n    A <|-- B");

    [Theory, MemberData(nameof(Hosts))]
    public void Class_LabelAddedToBlock(Host host) =>
        AssertRename("classDiagram\n    class A~T~ {\n        +int x\n    }", host, CanvasLabelTarget.ForClass("A"), "Box",
            "classDiagram\n    class A~T~[\"Box\"] {\n        +int x\n    }");

    [Fact]
    public void Class_Implicit_GetsDeclaration() =>
        AssertRename("classDiagram\n  A <|-- B", Host.Mmd, CanvasLabelTarget.ForClass("B"), "Bee", "classDiagram\n  class B[\"Bee\"]\n  A <|-- B");

    [Theory]
    [InlineData("A <|-- B : old", "new", "A <|-- B : new")]
    [InlineData("A <|-- B", "new", "A <|-- B : new")]
    [InlineData("A <|-- B : old", "", "A <|-- B")]
    [InlineData("A \"1\" --> \"*\" B : has", "owns", "A \"1\" --> \"*\" B : owns")]
    public void ClassRelationship_Label(string line, string label, string expected) =>
        AssertRename("classDiagram\n  " + line, Host.Mmd, CanvasLabelTarget.ForEdge("A", "B"), label, "classDiagram\n  " + expected);

    // ---------------- sequence ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void Message_DelegatesToSequenceService(Host host)
    {
        var result = AssertRename("sequenceDiagram\n    A->>B: hi\n    B-->>A: yo", host, CanvasLabelTarget.ForMessage(1), "hey", "sequenceDiagram\n    A->>B: hi\n    B-->>A: hey");
        Assert.Equal("B", result.NodeId);
    }

    // ---------------- validation ----------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyLabel_RefusedForNodes(string label)
    {
        var result = Rename("graph TD\n  A[x]", Host.Mmd, CanvasLabelTarget.ForNode("A"), label);
        Assert.False(result.Success);
        Assert.Equal(MermaidLabelEditService.EnterLabelMessage, result.ErrorMessage);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\r\nb")]
    [InlineData("a\rb")]
    public void LineBreaks_Refused(string label)
    {
        var result = Rename("graph TD\n  A[x]", Host.Mmd, CanvasLabelTarget.ForNode("A"), label);
        Assert.Equal(MermaidLabelEditService.LineBreakMessage, result.ErrorMessage);
    }

    [Fact]
    public void LongLabel_Refused_500Accepted()
    {
        Assert.False(Rename("graph TD\n  A[x]", Host.Mmd, CanvasLabelTarget.ForNode("A"), new string('a', 501)).Success);
        Assert.True(Rename("graph TD\n  A[x]", Host.Mmd, CanvasLabelTarget.ForNode("A"), new string('a', 500)).Success);
    }

    [Theory]
    [InlineData("graph TD\n  A", 0)]           // state kind on a flowchart
    [InlineData("stateDiagram-v2\n  A", 1)]     // node kind on a state diagram
    [InlineData("erDiagram\n  A", 2)]           // class kind on ER
    public void WrongFamily_IsStale(string text, int which)
    {
        var target = which switch { 0 => CanvasLabelTarget.ForState("A"), 1 => CanvasLabelTarget.ForNode("A"), _ => CanvasLabelTarget.ForClass("A") };
        var result = MermaidLabelEditService.RenameLabel(text, 0, target, "x");
        Assert.False(result.Success);
        Assert.Equal(MermaidCanvasEditService.StaleDiagramMessage, result.ErrorMessage);
        Assert.Equal(text, result.UpdatedSource);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void BadDiagramIndex_IsStale(int index) =>
        Assert.Equal(MermaidCanvasEditService.StaleDiagramMessage, MermaidLabelEditService.RenameLabel("graph TD\n  A", index, CanvasLabelTarget.ForNode("A"), "x").ErrorMessage);

    [Fact]
    public void NullTargetAndSource_Fail()
    {
        Assert.False(MermaidLabelEditService.RenameLabel("graph TD\n  A", 0, null!, "x").Success);
        Assert.False(MermaidLabelEditService.RenameLabel(null, 0, CanvasLabelTarget.ForNode("A"), "x").Success);
        Assert.False(MermaidLabelEditService.RenameLabel("graph TD\n  A", 0, CanvasLabelTarget.ForNode("A"), null!).Success);
    }

    [Theory]
    [InlineData("node", CanvasLabelTargetKind.Node)]
    [InlineData(" Edge ", CanvasLabelTargetKind.Edge)]
    [InlineData("SUBGRAPH", CanvasLabelTargetKind.Subgraph)]
    [InlineData("message", CanvasLabelTargetKind.Message)]
    public void TryParseKind_Accepts(string value, CanvasLabelTargetKind expected)
    {
        Assert.True(CanvasLabelTarget.TryParseKind(value, out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("participant")]
    public void TryParseKind_Rejects(string? value) => Assert.False(CanvasLabelTarget.TryParseKind(value, out _));

    private static readonly string[] Samples =
    {
        "graph TD\n  A[x] -->|y| B\n  subgraph s [T]\n    C\n  end",
        "stateDiagram-v2\n  state \"L\" as A\n  [*] --> A : go\n  state P {\n    B\n  }",
        "erDiagram\n  A[\"x\"] {\n    string n\n  }\n  A ||--o{ B : has",
        "classDiagram\n  class A[\"x\"]\n  A <|-- B : is",
        "sequenceDiagram\n  A->>B: hi"
    };

    [Property(MaxTest = 300)]
    public void Property_RandomInput_NeverThrows(byte sample, byte kind, string? id, string? other, string? label, int occ)
    {
        var target = new CanvasLabelTarget((CanvasLabelTargetKind)(kind % 7), id, id, other, occ % 4, occ % 3);
        var result = MermaidLabelEditService.RenameLabel(Samples[sample % Samples.Length], 0, target, label!);
        Assert.NotNull(result);
        if (result.Success && result.Edit != null)
        {
            Assert.True(MermaidSourceEditService.TryApply(Samples[sample % Samples.Length], result.Edit, out var applied));
            Assert.Equal(result.UpdatedSource, applied);
        }
    }

    [Property(MaxTest = 150)]
    public void Property_RandomSource_NeverThrows(NonNull<string> body, string? label)
    {
        foreach (var header in new[] { "graph TD\n", "stateDiagram-v2\n", "erDiagram\n", "classDiagram\n" })
        {
            MermaidLabelEditService.RenameLabel(header + body.Get, 0, CanvasLabelTarget.ForNode("A"), label ?? "x");
            MermaidLabelEditService.RenameLabel(header + body.Get, 0, CanvasLabelTarget.ForEdge("A", "B"), label ?? "x");
        }
    }
}
