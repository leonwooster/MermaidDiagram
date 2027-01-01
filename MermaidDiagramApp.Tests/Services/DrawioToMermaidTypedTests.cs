using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioToMermaidTypedTests
{
    private const string Lifeline = "shape=umlLifeline;perimeter=lifelinePerimeter;whiteSpace=wrap;html=1;container=1;size=40;";
    private const string Entity = "swimlane;fontStyle=1;childLayout=stackLayout;horizontal=1;startSize=26;html=1;";
    private const string Row = "text;strokeColor=none;fillColor=none;align=left;html=1;";
    private const string ClassBox = "swimlane;fontStyle=1;childLayout=stackLayout;startSize=26;html=1;";
    private const string Line = "line;strokeWidth=1;fillColor=none;";

    private static DrawioImportResult Import(DrawioPage page)
    {
        var result = DrawioToMermaidConverter.Convert(Xml(page));
        Assert.True(result.Success, result.Error);
        return result;
    }

    #region Detection

    [Fact]
    public void Detect_Lifelines_IsSequence()
    {
        Assert.Equal(DrawioDiagramKind.Sequence, DrawioTypeDetector.Heuristic(NewPage(Vertex("a", "A", Lifeline), Vertex("b", "B", Lifeline, 200))));
    }

    [Fact]
    public void Detect_OneLifeline_IsNotSequence()
    {
        Assert.Equal(DrawioDiagramKind.Flowchart, DrawioTypeDetector.Heuristic(NewPage(Vertex("a", "A", Lifeline))));
    }

    [Fact]
    public void Detect_ErArrows_IsEr()
    {
        Assert.Equal(DrawioDiagramKind.Er, DrawioTypeDetector.Heuristic(NewPage(Vertex("a", "A", Entity), Vertex("b", "B", Entity, 300),
            Edge("e", "a", "b", "edgeStyle=entityRelationEdgeStyle;startArrow=ERmandOne;endArrow=ERzeroToMany;"))));
    }

    [Fact]
    public void Detect_StackWithSeparator_IsClass()
    {
        Assert.Equal(DrawioDiagramKind.Class, DrawioTypeDetector.Heuristic(NewPage(Vertex("a", "A", ClassBox, 0, 0, 160, 80), Vertex("s", "", Line, 0, 26, 160, 8, "a"))));
    }

    [Fact]
    public void Detect_StackWithUmlArrows_IsClass()
    {
        Assert.Equal(DrawioDiagramKind.Class, DrawioTypeDetector.Heuristic(NewPage(Vertex("a", "A", ClassBox), Vertex("b", "B", ClassBox, 300),
            Edge("e", "b", "a", "endArrow=block;endFill=0;"))));
    }

    [Fact]
    public void Detect_StartState_IsState()
    {
        Assert.Equal(DrawioDiagramKind.State, DrawioTypeDetector.Heuristic(NewPage(Vertex("s", "", "ellipse;shape=startState;"), Vertex("a", "A", "rounded=1;"))));
    }

    [Fact]
    public void Detect_Default_IsFlowchart()
    {
        Assert.Equal(DrawioDiagramKind.Flowchart, DrawioTypeDetector.Heuristic(NewPage(Vertex("a", "A", "rounded=0;"))));
    }

    [Theory]
    [InlineData("sequence", DrawioDiagramKind.Sequence)]
    [InlineData("er", DrawioDiagramKind.Er)]
    [InlineData("class", DrawioDiagramKind.Class)]
    [InlineData("state", DrawioDiagramKind.State)]
    [InlineData("flowchart", DrawioDiagramKind.Flowchart)]
    public void Detect_MetadataTypeWins(string type, DrawioDiagramKind expected)
    {
        var page = NewPage(Vertex("a", "A", Lifeline), Vertex("b", "B", Lifeline, 200));
        page.RootCell!.SetAttribute("mdd-type", type);
        Assert.Equal(expected, DrawioTypeDetector.Detect(page));
    }

    [Fact]
    public void Detect_UnknownMetadataType_UsesHeuristic()
    {
        var page = NewPage(Vertex("a", "A", Lifeline), Vertex("b", "B", Lifeline, 200));
        page.RootCell!.SetAttribute("mdd-type", "gantt");
        Assert.Equal(DrawioDiagramKind.Sequence, DrawioTypeDetector.Detect(page));
    }

    #endregion

    #region Sequence

    private static DrawioCell Message(string id, string from, string to, double y, string style, string label)
    {
        var edge = Edge(id, from, to, style, label);
        edge.Geometry!.SourcePoint = new DrawioPoint(0, y);
        return edge;
    }

    [Fact]
    public void Sequence_Heuristic_ParticipantsMessagesInOrder()
    {
        var page = NewPage(Vertex("a", "Alice", Lifeline, 200, 0, 100, 400), Vertex("b", "Bob", Lifeline, 0, 0, 100, 400),
            Message("m2", "b", "a", 160, "endArrow=open;endFill=0;dashed=1;", "second"),
            Message("m1", "a", "b", 100, "endArrow=block;endFill=1;", "first"));
        var result = Import(page);
        Assert.Equal(DrawioDiagramKind.Sequence, result.Kind);
        Assert.Equal("sequenceDiagram\n    participant Bob\n    participant Alice\n    Alice->>Bob: first\n    Bob-->Alice: second\n", result.Mermaid);
    }

    [Theory]
    [InlineData("endArrow=block;endFill=1;", "->>")]
    [InlineData("endArrow=block;endFill=1;dashed=1;", "-->>")]
    [InlineData("endArrow=open;endFill=0;", "->")]
    [InlineData("endArrow=cross;", "-x")]
    [InlineData("endArrow=openAsync;dashed=1;", "--)")]
    [InlineData("startArrow=block;endArrow=block;endFill=1;", "<<->>")]
    public void Sequence_ArrowsAreInverted(string style, string arrow)
    {
        Assert.Equal(arrow, DrawioSequenceWriter.Arrow(DrawioStyle.Parse(style)));
    }

    [Fact]
    public void Sequence_Actor_IsDeclaredAsActor()
    {
        var text = Import(NewPage(Vertex("a", "User", Lifeline + "participant=umlActor;"), Vertex("b", "Sys", Lifeline, 200))).Mermaid;
        Assert.Contains("    actor User\n", text);
        Assert.Contains("    participant Sys\n", text);
    }

    [Fact]
    public void Sequence_AliasWhenLabelIsNotAnId()
    {
        var text = Import(NewPage(Vertex("a", "Web Server", Lifeline), Vertex("b", "DB", Lifeline, 200))).Mermaid;
        Assert.Contains("    participant Web_Server as Web Server\n", text);
    }

    [Fact]
    public void Sequence_FramesWrapTheirMessages()
    {
        var frame = Vertex("f", "loop every minute", "shape=umlFrame;", 0, 80, 400, 100);
        var page = NewPage(Vertex("a", "A", Lifeline, 0, 0, 100, 400), Vertex("b", "B", Lifeline, 200, 0, 100, 400), frame,
            Message("m1", "a", "b", 120, "endArrow=block;endFill=1;", "ping"),
            Message("m2", "b", "a", 220, "endArrow=block;endFill=1;", "after"));
        var text = Import(page).Mermaid;
        Assert.Contains("    loop every minute\n        A->>B: ping\n    end\n    B->>A: after\n", text);
    }

    [Fact]
    public void Sequence_ElseDividers_SplitTheFrame()
    {
        var frame = Vertex("f", "alt ok", "shape=umlFrame;", 0, 80, 400, 200);
        var divider = Vertex("d", "else bad", "line;dashed=1;", 0, 80, 400, 8, "f");
        var page = NewPage(Vertex("a", "A", Lifeline, 0, 0, 100, 400), Vertex("b", "B", Lifeline, 200, 0, 100, 400), frame, divider,
            Message("m1", "a", "b", 120, "endArrow=block;endFill=1;", "yes"),
            Message("m2", "a", "b", 200, "endArrow=block;endFill=1;", "no"));
        Assert.Contains("    alt ok\n        A->>B: yes\n    else bad\n        A->>B: no\n    end\n", Import(page).Mermaid);
    }

    [Fact]
    public void Sequence_Notes_ArePlaced()
    {
        var page = NewPage(Vertex("a", "A", Lifeline, 0, 0, 100, 400), Vertex("b", "B", Lifeline, 200, 0, 100, 400),
            Vertex("n1", "over both", "shape=note;", 20, 100, 260, 30),
            Vertex("n2", "left", "shape=note;", -150, 200, 100, 30));
        var text = Import(page).Mermaid;
        Assert.Contains("    Note over A,B: over both\n", text);
        Assert.Contains("    Note left of A: left\n", text);
    }

    [Fact]
    public void Sequence_FromExport_UsesStoredPlacementAndAutonumber()
    {
        var export = ExportOk("sequenceDiagram\n    autonumber\n    A->>B: one\n    Note right of B: hi\n");
        var text = Regenerate(export.Xml).Mermaid;
        Assert.Contains("    autonumber\n", text);
        Assert.Contains("    A->>B: one\n", text);
        Assert.Contains("    Note right of B: hi\n", text);
    }

    [Fact]
    public void Sequence_MessageLabels_AreSingleLine()
    {
        var page = NewPage(Vertex("a", "A", Lifeline), Vertex("b", "B", Lifeline, 200), Message("m", "a", "b", 100, "endArrow=block;", "two<br>lines; here"));
        var text = Import(page).Mermaid;
        Assert.Contains("A->>B: two<br>lines#59; here\n", text);
    }

    #endregion

    #region ER

    [Fact]
    public void Er_Heuristic_EntitiesRowsRelationships()
    {
        var page = NewPage(
            Vertex("c", "CUSTOMER", Entity, 0, 0, 160, 80), Vertex("c1", "string name PK", Row, 0, 26, 160, 26, "c"), Vertex("c2", "int age", Row, 0, 52, 160, 26, "c"),
            Vertex("o", "ORDER", Entity, 300, 0, 160, 52),
            Edge("r", "c", "o", "edgeStyle=entityRelationEdgeStyle;startArrow=ERmandOne;endArrow=ERzeroToMany;", "places"));
        var result = Import(page);
        Assert.Equal(DrawioDiagramKind.Er, result.Kind);
        Assert.Equal("erDiagram\n    CUSTOMER ||--o{ ORDER : places\n    CUSTOMER {\n        string name PK\n        int age\n    }\n", result.Mermaid);
    }

    [Theory]
    [InlineData("ERmandOne", "ERmandOne", "||--||")]
    [InlineData("ERzeroToOne", "ERzeroToOne", "|o--o|")]
    [InlineData("ERoneToMany", "ERoneToMany", "}|--|{")]
    [InlineData("ERzeroToMany", "ERzeroToMany", "}o--o{")]
    public void Er_ArrowsBecomeSymbols(string start, string end, string symbols)
    {
        var page = NewPage(Vertex("a", "A", Entity), Vertex("b", "B", Entity, 300), Edge("r", "a", "b", $"startArrow={start};endArrow={end};", "x"));
        Assert.Contains("    A " + symbols + " B : x\n", Import(page).Mermaid);
    }

    [Fact]
    public void Er_DashedIsNonIdentifying_AndEmptyLabelQuoted()
    {
        var page = NewPage(Vertex("a", "A", Entity), Vertex("b", "B", Entity, 300), Edge("r", "a", "b", "startArrow=ERmandOne;endArrow=ERmandOne;dashed=1;"));
        Assert.Contains("    A ||..|| B : \"\"\n", Import(page).Mermaid);
    }

    [Fact]
    public void Er_LabelWithSpaces_IsQuoted()
    {
        var page = NewPage(Vertex("a", "A", Entity), Vertex("b", "B", Entity, 300), Edge("r", "a", "b", "startArrow=ERmandOne;endArrow=ERmandOne;", "is part of"));
        Assert.Contains(" : \"is part of\"\n", Import(page).Mermaid);
    }

    [Fact]
    public void Er_UnparseableRow_BecomesStringWithComment()
    {
        var k = 0;
        Assert.Equal("string Some_free_text \"Some free text!\"", DrawioErWriter.AttributeLine("Some free text!", ref k));
        Assert.Equal("int id PK, FK \"key\"", DrawioErWriter.AttributeLine("int id PK,FK \"key\"", ref k));
    }

    [Fact]
    public void Er_FromExport_RoundTripsThroughRegeneration()
    {
        const string source = "erDiagram\n    A ||--o{ B : has\n    A {\n        int id PK\n    }\n";
        Assert.Equal(source + "\n".Substring(1), Regenerate(ExportOk(source).Xml).Mermaid);
    }

    #endregion

    #region Class

    [Fact]
    public void Class_Heuristic_MembersAndInheritance()
    {
        var page = NewPage(
            Vertex("a", "Animal", ClassBox, 0, 0, 160, 100), Vertex("a1", "+String name", Row, 0, 26, 160, 26, "a"),
            Vertex("a2", "", Line, 0, 52, 160, 8, "a"), Vertex("a3", "+eat() void", Row, 0, 60, 160, 26, "a"),
            Vertex("d", "Duck", ClassBox, 0, 200, 160, 40),
            Edge("e", "d", "a", "endArrow=block;endFill=0;"));
        var result = Import(page);
        Assert.Equal(DrawioDiagramKind.Class, result.Kind);
        Assert.Equal("classDiagram\n    class Animal {\n        +String name\n        +eat() void\n    }\n    class Duck\n    Animal <|-- Duck\n", result.Mermaid);
    }

    [Theory]
    [InlineData("endArrow=block;endFill=0;", "B <|-- A")]
    [InlineData("endArrow=block;endFill=0;dashed=1;", "B <|.. A")]
    [InlineData("endArrow=diamondThin;endFill=1;", "B *-- A")]
    [InlineData("endArrow=diamondThin;endFill=0;", "B o-- A")]
    [InlineData("endArrow=open;endFill=0;", "A --> B")]
    [InlineData("endArrow=open;dashed=1;", "A ..> B")]
    [InlineData("endArrow=none;", "A -- B")]
    [InlineData("endArrow=none;dashed=1;", "A .. B")]
    public void Class_RelationsAreInverted(string style, string expected)
    {
        var page = NewPage(Vertex("a", "A", ClassBox), Vertex("b", "B", ClassBox, 300), Edge("e", "a", "b", style));
        page.RootCell!.SetAttribute("mdd-type", "class");
        Assert.Contains("    " + expected + "\n", Import(page).Mermaid);
    }

    [Fact]
    public void Class_AnnotationAndGeneric()
    {
        var page = NewPage(Vertex("a", "&lt;&lt;interface&gt;&gt;<br>Repo&lt;T&gt;", ClassBox, 0, 0, 160, 60), Vertex("s", "", Line, 0, 26, 160, 8, "a"));
        var text = Import(page).Mermaid;
        Assert.Contains("    class Repo~T~ {\n        <<interface>>\n    }\n", text);
    }

    [Fact]
    public void Class_Cardinalities_AreWritten()
    {
        var export = ExportOk("classDiagram\n    Customer \"1\" --> \"*\" Order : places\n");
        Assert.Contains("    Customer \"1\" --> \"*\" Order : places\n", Regenerate(export.Xml).Mermaid);
    }

    [Fact]
    public void Class_Namespaces_AreWritten()
    {
        var export = ExportOk("classDiagram\n    namespace Shapes {\n        class Circle\n    }\n");
        Assert.Contains("    namespace Shapes {\n        class Circle\n    }\n", Regenerate(export.Xml).Mermaid);
    }

    #endregion

    #region State

    [Fact]
    public void State_Heuristic_StartEndTransitions()
    {
        var page = NewPage(Vertex("s", "", "ellipse;shape=startState;", 0, 0, 30, 30), Vertex("a", "Idle", "rounded=1;", 0, 80),
            Vertex("e", "", "ellipse;shape=endState;", 0, 200, 30, 30),
            Edge("t1", "s", "a"), Edge("t2", "a", "e", label: "done"));
        var result = Import(page);
        Assert.Equal(DrawioDiagramKind.State, result.Kind);
        Assert.Equal("stateDiagram-v2\n    Idle\n    [*] --> Idle\n    Idle --> [*] : done\n", result.Mermaid);
    }

    [Fact]
    public void State_ChoiceForkComposite()
    {
        var export = ExportOk("stateDiagram-v2\n    state c <<choice>>\n    state f <<fork>>\n    state Comp {\n        [*] --> X\n    }\n    c --> f\n    f --> Comp\n");
        var text = Regenerate(export.Xml).Mermaid;
        Assert.Contains("    state c <<choice>>\n", text);
        Assert.Contains("    state f <<fork>>\n", text);
        Assert.Contains("    state Comp {\n", text);
        Assert.Contains("        [*] --> X\n", text);
        Assert.Contains("    f --> Comp\n", text);
    }

    [Fact]
    public void State_Concurrency_IsWrittenWithSeparator()
    {
        var export = ExportOk("stateDiagram-v2\n    state P {\n        A --> B\n        --\n        C --> D\n    }\n");
        var text = Regenerate(export.Xml).Mermaid;
        Assert.Contains("        --\n", text);
        var dash = text.IndexOf("        --\n", System.StringComparison.Ordinal);
        Assert.True(text.IndexOf("A --> B", System.StringComparison.Ordinal) < dash);
        Assert.True(text.IndexOf("C --> D", System.StringComparison.Ordinal) > dash);
    }

    [Fact]
    public void State_DescriptionsAndAliases()
    {
        var text = Regenerate(ExportOk("stateDiagram-v2\n    state \"Waiting room\" as W\n    W : please wait\n").Xml).Mermaid;
        Assert.Contains("    state \"Waiting room\" as W\n", text);
        Assert.Contains("    W : please wait\n", text);
    }

    #endregion

    #region Fallback

    [Fact]
    public void TypedWriterFailure_FallsBackToFlowchart_WithWarning()
    {
        var page = NewPage(Vertex("a", "A", "rounded=0;"), Vertex("b", "B", "rounded=0;", 0, 100), Edge("e", "a", "b"));
        page.RootCell!.SetAttribute("mdd-type", "sequence");
        var result = Import(page);
        Assert.Equal(DrawioDiagramKind.Flowchart, result.Kind);
        Assert.StartsWith("flowchart", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == "W-TYPED-FALLBACK" && w.Message == "Imported as a flowchart");
    }

    [Fact]
    public void TypedFallback_ForClassWithoutClasses()
    {
        var page = NewPage(Vertex("a", "A", "rounded=0;"));
        page.RootCell!.SetAttribute("mdd-type", "class");
        Assert.StartsWith("flowchart", Import(page).Mermaid);
    }

    [Fact]
    public void TypedFallback_ForErWithoutEntities()
    {
        var page = NewPage();
        page.RootCell!.SetAttribute("mdd-type", "er");
        var result = Import(page);
        Assert.Equal("flowchart TD\n", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == "W-TYPED-FALLBACK");
    }

    #endregion
}
