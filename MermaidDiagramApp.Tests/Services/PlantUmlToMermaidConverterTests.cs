using System.Text;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// PlantUML → Mermaid (v2.0 spec §7.4 mapping table, C21, §8.2 caps). Every successful conversion is re-parsed with
/// the app's own Mermaid statement parsers, so the assertions check semantics (participants, messages, nodes, edges,
/// classes, relations, states, entities) and not only text.
/// </summary>
public class PlantUmlToMermaidConverterTests
{
    private static PlantUmlImportResult Convert(string text, PlantUmlImportOptions? options = null) =>
        PlantUmlToMermaidConverter.Convert(text, options);

    private static string Ok(string text, PlantUmlImportOptions? options = null)
    {
        var result = Convert(text, options);
        Assert.True(result.Success, result.Error);
        Assert.Null(result.Error);
        Assert.EndsWith("\n", result.Mermaid);
        return result.Mermaid;
    }

    private static string Uml(params string[] body) => "@startuml\n" + string.Join("\n", body) + "\n@enduml\n";

    private static (string[] Lines, DiagramBlock Block) Block(string mermaid, string expectedType)
    {
        var blocks = MermaidElementLocator.EnumerateBlocks(mermaid, false);
        Assert.Single(blocks);
        Assert.Equal(expectedType, blocks[0].Type);
        return (MarkdownFenceScanner.SplitLines(mermaid), blocks[0]);
    }

    private static SequenceModel Seq(string mermaid)
    {
        var (lines, block) = Block(mermaid, "sequence");
        var model = SequenceStatementParser.Parse(lines, block);
        Assert.NotNull(model);
        Assert.Equal(0, model!.OpenDepth);
        return model;
    }

    private static FlowchartModel Flow(string mermaid)
    {
        var (lines, block) = Block(mermaid, "flowchart");
        var model = FlowchartStatementParser.Parse(lines, block);
        Assert.NotNull(model);
        return model!;
    }

    private static ClassModel Cls(string mermaid)
    {
        var (lines, block) = Block(mermaid, "class");
        var model = ClassStatementParser.Parse(lines, block);
        Assert.NotNull(model);
        Assert.False(model!.HasOpenBlock);
        return model;
    }

    private static StateDiagramModel State(string mermaid)
    {
        var (lines, block) = Block(mermaid, "state");
        var model = StateStatementParser.Parse(lines, block);
        Assert.NotNull(model);
        Assert.False(model!.HasOpenBlock);
        return model;
    }

    private static ErDiagramModel Er(string mermaid)
    {
        var (lines, block) = Block(mermaid, "er");
        var model = ErStatementParser.Parse(lines, block);
        Assert.NotNull(model);
        Assert.False(model!.HasOpenBlock);
        return model;
    }

    private static bool HasEdge(FlowchartModel m, string from, string to, string? label = null) =>
        m.Edges.Any(e => e.From == from && e.To == to && (label == null || e.Label == label));

    // ------------------------------------------------------------------ sequence

    [Fact]
    public void Sequence_ParticipantsAndMessages_ParseBack()
    {
        var mermaid = Ok(Uml("participant Alice", "participant Bob", "Alice -> Bob : hello", "Bob --> Alice : hi"));
        Assert.StartsWith("sequenceDiagram\n", mermaid);
        var m = Seq(mermaid);
        Assert.Equal(new[] { "Alice", "Bob" }, m.ParticipantIds);
        Assert.Equal(2, m.Messages.Count);
        Assert.Equal(("Alice", "Bob", "->>", "hello"), (m.Messages[0].From, m.Messages[0].To, m.Messages[0].Arrow, m.Messages[0].Label));
        Assert.Equal(("Bob", "Alice", "-->>", "hi"), (m.Messages[1].From, m.Messages[1].To, m.Messages[1].Arrow, m.Messages[1].Label));
    }

    [Theory]
    [InlineData("A -> B : m", "->>")]
    [InlineData("A --> B : m", "-->>")]
    [InlineData("A ->x B : m", "-x")]
    [InlineData("A ->> B : m", "-)")]
    public void Sequence_ArrowMapping(string line, string arrow)
    {
        var m = Seq(Ok(Uml("participant A", "participant B", line)));
        Assert.Single(m.Messages);
        Assert.Equal(arrow, m.Messages[0].Arrow);
        Assert.Equal("m", m.Messages[0].Label);
    }

    [Fact]
    public void Sequence_ActorWithQuotedLabel_BecomesActorAlias()
    {
        var mermaid = Ok(Uml("actor \"The User\" as U", "participant W", "U -> W : go"));
        Assert.Contains("actor U as The User", mermaid);
        var m = Seq(mermaid);
        Assert.Contains(m.Declarations, d => d.Id == "U" && d.Alias == "The User");
    }

    [Fact]
    public void Sequence_ActorAsAlias_UsesAliasAsId()
    {
        var mermaid = Ok(Uml("actor User as U", "U -> U : self"));
        Assert.Contains("actor U as User", mermaid);
        Assert.Equal(new[] { "U" }, Seq(mermaid).ParticipantIds);
    }

    [Theory]
    [InlineData("boundary")]
    [InlineData("control")]
    [InlineData("entity")]
    [InlineData("database")]
    [InlineData("collections")]
    [InlineData("queue")]
    public void Sequence_Stereotypes_BecomeParticipantsWithWarning(string keyword)
    {
        var result = Convert(Uml("participant A", keyword + " X", "A -> X : m"));
        Assert.True(result.Success, result.Error);
        Assert.Contains("participant X", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Approximated && w.Message.Contains(keyword));
        Assert.Contains("X", Seq(result.Mermaid).ParticipantIds);
    }

    [Fact]
    public void Sequence_ActivateDeactivate_AndNotes()
    {
        var mermaid = Ok(Uml("participant A", "participant B", "A -> B : m", "activate B", "deactivate B",
            "note left of A : left", "note right of B : right", "note over A, B : both"));
        Assert.Contains("activate B", mermaid);
        Assert.Contains("deactivate B", mermaid);
        Assert.Contains("Note left of A: left", mermaid);
        Assert.Contains("Note right of B: right", mermaid);
        Assert.Contains("Note over A,B: both", mermaid);
        Assert.Equal(3, Seq(mermaid).Notes.Count);
    }

    [Fact]
    public void Sequence_MultilineNote_JoinsWithBr()
    {
        var mermaid = Ok(Uml("participant A", "note over A", "  line1", "  line2", "end note"));
        Assert.Contains("Note over A: line1<br/>line2", mermaid);
    }

    [Theory]
    [InlineData("alt ok", "alt ok")]
    [InlineData("opt maybe", "opt maybe")]
    [InlineData("loop 3 times", "loop 3 times")]
    [InlineData("par", "par")]
    [InlineData("break stop", "break stop")]
    [InlineData("critical c", "critical c")]
    public void Sequence_Blocks_AreKeptAndClosed(string open, string expected)
    {
        var mermaid = Ok(Uml("participant A", "participant B", open, "A -> B : x", "end"));
        Assert.Contains(expected, mermaid);
        var m = Seq(mermaid);
        Assert.Single(m.Blocks);
    }

    [Fact]
    public void Sequence_AltElse_AndParElse_MapToElseAndAnd()
    {
        var mermaid = Ok(Uml("participant A", "participant B", "alt ok", "A -> B : 1", "else bad", "A -> B : 2", "end",
            "par", "A -> B : 3", "else", "A -> B : 4", "end"));
        Assert.Contains("else bad", mermaid);
        Assert.Contains("\n    and\n", mermaid);
        Assert.Equal(4, Seq(mermaid).Messages.Count);
    }

    [Fact]
    public void Sequence_Group_BecomesOptWithWarning()
    {
        var result = Convert(Uml("participant A", "group My group", "A -> A : x", "end"));
        Assert.Contains("opt My group", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Approximated && w.Message.Contains("group"));
        Seq(result.Mermaid);
    }

    [Fact]
    public void Sequence_Divider_BecomesNoteOverAllParticipants()
    {
        var mermaid = Ok(Uml("participant A", "participant B", "participant C", "A -> B : x", "== Phase 2 ==", "B -> C : y"));
        Assert.Contains("Note over A,C: Phase 2", mermaid);
        Seq(mermaid);
    }

    [Fact]
    public void Sequence_AutonumberAndTitle_AreKept()
    {
        var mermaid = Ok(Uml("title Login flow", "autonumber", "participant A", "A -> A : x"));
        Assert.Contains("title Login flow", mermaid);
        Assert.Contains("autonumber", mermaid);
        Seq(mermaid);
    }

    [Fact]
    public void Sequence_QuotedParticipantWithoutAlias_GetsGeneratedIdAndLabel()
    {
        var mermaid = Ok(Uml("participant \"Long Name\"", "participant Bob", "\"Long Name\" -> Bob : hi"));
        var m = Seq(mermaid);
        var decl = Assert.Single(m.Declarations, d => d.Alias == "Long Name");
        Assert.Equal(decl.Id, m.Messages[0].From);
    }

    [Fact]
    public void Sequence_MermaidKeywordIds_AreRenamed()
    {
        var mermaid = Ok(Uml("participant end", "participant class", "end -> class : x"));
        var m = Seq(mermaid);
        Assert.DoesNotContain("end", m.ParticipantIds);
        Assert.Contains(m.Declarations, d => d.Alias == "end");
        Assert.Single(m.Messages);
    }

    [Fact]
    public void Sequence_DelaysAndSpacing_AreDroppedWithWarnings()
    {
        var result = Convert(Uml("participant A", "A -> A : x", "...", "|||"));
        Assert.True(result.Success);
        Assert.Equal(2, result.Warnings.Count(w => w.Code == PlantUmlWarningCodes.Dropped));
    }

    // ------------------------------------------------------------------ class

    [Fact]
    public void Class_MembersVisibilityAndModifiers()
    {
        var mermaid = Ok(Uml("class Order {", "  + id : int", "  - total : decimal", "  # {static} count : int",
            "  ~ {abstract} calc() : void", "}"));
        Assert.StartsWith("classDiagram\n", mermaid);
        Assert.Contains("+int id", mermaid);
        Assert.Contains("-decimal total", mermaid);
        Assert.Contains("#int count$", mermaid);
        Assert.Contains("~calc()* void", mermaid);
        var m = Cls(mermaid);
        Assert.Equal(4, m.Find("Order")!.Members.Count);
    }

    [Theory]
    [InlineData("interface IRepo", "<<interface>>")]
    [InlineData("abstract class Base", "<<abstract>>")]
    [InlineData("abstract Base", "<<abstract>>")]
    [InlineData("enum Color", "<<enumeration>>")]
    public void Class_Kinds_BecomeAnnotations(string decl, string annotation)
    {
        var mermaid = Ok(Uml(decl));
        Assert.Contains(annotation, mermaid);
        Assert.Single(Cls(mermaid).Classes);
    }

    [Theory]
    [InlineData("A <|-- B", "<|--")]
    [InlineData("A *-- B", "*--")]
    [InlineData("A o-- B", "o--")]
    [InlineData("A --> B", "-->")]
    [InlineData("A ..> B", "..>")]
    [InlineData("A ..|> B", "..|>")]
    [InlineData("A -- B", "--")]
    [InlineData("A .. B", "..")]
    public void Class_Relations_ParseBack(string line, string arrow)
    {
        var mermaid = Ok(Uml("class A", "class B", line));
        var rel = Assert.Single(Cls(mermaid).Relationships);
        Assert.Equal(("A", "B", arrow), (rel.Left, rel.Right, rel.Arrow));
    }

    [Fact]
    public void Class_CardinalitiesAndLabel()
    {
        var mermaid = Ok(Uml("class Order", "class Item", "Order \"1\" *-- \"*\" Item : contains"));
        var rel = Assert.Single(Cls(mermaid).Relationships);
        Assert.Equal("1", rel.LeftCardinality);
        Assert.Equal("*", rel.RightCardinality);
        Assert.Equal("contains", rel.Label);
    }

    [Fact]
    public void Class_PackageAndNamespace_BecomeMermaidNamespaces()
    {
        var mermaid = Ok(Uml("package shop {", "class Order", "}", "namespace a.b {", "class C", "}"));
        Assert.Contains("namespace shop {", mermaid);
        Assert.Contains("namespace a.b {", mermaid);
        var m = Cls(mermaid);
        Assert.Equal(2, m.Namespaces.Count);
    }

    [Fact]
    public void Class_GenericsAndLabels()
    {
        var mermaid = Ok(Uml("class Foo<T> {", "  +List<T> items", "}", "class \"Display Name\" as DN", "Foo -- DN"));
        Assert.Contains("class Foo~T~", mermaid);
        Assert.Contains("+List~T~ items", mermaid);
        Assert.Contains("class DN[\"Display Name\"]", mermaid);
        Assert.Single(Cls(mermaid).Relationships);
    }

    [Fact]
    public void Class_EnumValues_AreMembers()
    {
        var mermaid = Ok(Uml("enum Color {", "  RED", "  GREEN", "}"));
        Assert.Contains("RED", mermaid);
        Assert.Contains("GREEN", mermaid);
        Assert.Equal(2, Cls(mermaid).Find("Color")!.Members.Count);
    }

    // ------------------------------------------------------------------ activity

    [Fact]
    public void Activity_StartActionsStop_FormAChain()
    {
        var mermaid = Ok(Uml("start", ":Read input;", ":Process;", "stop"));
        Assert.StartsWith("flowchart TD\n", mermaid);
        Assert.Contains("n0((start))", mermaid);
        Assert.Contains("n1[\"Read input\"]", mermaid);
        Assert.Contains("((end))", mermaid);
        var m = Flow(mermaid);
        Assert.True(HasEdge(m, "n0", "n1"));
        Assert.True(HasEdge(m, "n1", "n2"));
        Assert.True(HasEdge(m, "n2", "n3"));
    }

    [Fact]
    public void Activity_IfElseifElse_HasLabelledEdges()
    {
        var mermaid = Ok(Uml("start", "if (valid?) then (yes)", ":A;", "elseif (retry?) then (again)", ":B;", "else (no)", ":C;", "endif", "stop"));
        Assert.Contains("{\"valid?\"}", mermaid);
        var m = Flow(mermaid);
        Assert.Contains(m.Edges, e => e.Label == "yes");
        Assert.Contains(m.Edges, e => e.Label == "again");
        Assert.Contains(m.Edges, e => e.Label == "no");
        // every branch rejoins the stop node
        var end = m.NodeIds[^1];
        Assert.Contains("((end))", mermaid);
        Assert.Equal(3, m.Edges.Count(e => e.To == end));
    }

    [Fact]
    public void Activity_While_LoopsBack()
    {
        var mermaid = Ok(Uml("start", "while (more?) is (yes)", ":Next;", "endwhile (no)", "stop"));
        var m = Flow(mermaid);
        Assert.True(HasEdge(m, "n1", "n2", "yes"));
        Assert.True(HasEdge(m, "n2", "n1"));
        Assert.Contains(m.Edges, e => e.From == "n1" && e.Label == "no");
    }

    [Fact]
    public void Activity_Repeat_LoopsBackToFirstAction()
    {
        var mermaid = Ok(Uml("start", "repeat", ":Poll;", "repeat while (pending?)", "stop"));
        var m = Flow(mermaid);
        Assert.Contains("{\"pending?\"}", mermaid);
        Assert.True(HasEdge(m, "n2", "n1"));
    }

    [Fact]
    public void Activity_Fork_SplitsAndJoins()
    {
        var mermaid = Ok(Uml("start", "fork", ":A;", "fork again", ":B;", "end fork", ":C;", "stop"));
        var m = Flow(mermaid);
        Assert.True(HasEdge(m, "n0", "n1"));
        Assert.True(HasEdge(m, "n0", "n2"));
        Assert.True(HasEdge(m, "n1", "n3"));
        Assert.True(HasEdge(m, "n2", "n3"));
    }

    [Fact]
    public void Activity_Partition_BecomesSubgraph()
    {
        var mermaid = Ok(Uml("start", "partition Cleanup {", ":Close;", "}", "stop"));
        Assert.Contains("subgraph p1[\"Cleanup\"]", mermaid);
        var m = Flow(mermaid);
        Assert.Contains("p1", m.SubgraphIds);
    }

    [Fact]
    public void Activity_Swimlanes_BecomeSubgraphs()
    {
        var mermaid = Ok(Uml("|Customer|", "start", ":Order;", "|Shop|", ":Ship;", "stop"));
        Assert.Contains("subgraph lane1[\"Customer\"]", mermaid);
        Assert.Contains("subgraph lane2[\"Shop\"]", mermaid);
        var m = Flow(mermaid);
        Assert.Equal(2, m.SubgraphIds.Count);
        Assert.True(HasEdge(m, "n1", "n2"));
    }

    [Fact]
    public void Activity_Switch_LabelsCases()
    {
        var mermaid = Ok(Uml("start", "switch (s)", "case (one)", ":1;", "case (two)", ":2;", "endswitch", "stop"));
        var m = Flow(mermaid);
        Assert.Contains(m.Edges, e => e.Label == "one");
        Assert.Contains(m.Edges, e => e.Label == "two");
    }

    [Fact]
    public void Activity_MultilineAction_JoinsWithBr()
    {
        var mermaid = Ok(Uml("start", ":multi", "line;", "stop"));
        Assert.Contains("[\"multi<br/>line\"]", mermaid);
        Flow(mermaid);
    }

    [Fact]
    public void Activity_QuotesInLabels_AreEscaped()
    {
        var mermaid = Ok(Uml("start", ":say \"hi\";", "stop"));
        Assert.Contains("#quot;hi#quot;", mermaid);
        Assert.Equal(3, Flow(mermaid).NodeIds.Count);
    }

    // ------------------------------------------------------------------ use case / component

    [Fact]
    public void UseCase_ActorsAndUseCases_MapToShapes()
    {
        var mermaid = Ok(Uml("left to right direction", "actor Customer", "(Place order) as PO", "usecase (Cancel) as C",
            "Customer --> PO", "Customer --> C : cancels"));
        Assert.StartsWith("flowchart LR\n", mermaid);
        Assert.Contains("Customer((\"Customer\"))", mermaid);
        Assert.Contains("PO([\"Place order\"])", mermaid);
        var m = Flow(mermaid);
        Assert.True(HasEdge(m, "Customer", "PO"));
        Assert.True(HasEdge(m, "Customer", "C", "cancels"));
    }

    [Fact]
    public void UseCase_InlineUseCaseAndColonActor()
    {
        var mermaid = Ok(Uml(":Main Admin: as Admin", "Admin --> (Use the application)"));
        Assert.Contains("Admin((\"Main Admin\"))", mermaid);
        var m = Flow(mermaid);
        Assert.Single(m.Edges);
        Assert.Equal("Admin", m.Edges[0].From);
    }

    [Fact]
    public void UseCase_Rectangle_BecomesSubgraph()
    {
        var mermaid = Ok(Uml("actor A", "rectangle System {", "  (Login)", "}", "A --> (Login)"));
        Assert.Contains("subgraph System", mermaid);
        Assert.Contains("System", Flow(mermaid).SubgraphIds);
    }

    [Fact]
    public void Component_BracketsBecomeRectangles()
    {
        var mermaid = Ok(Uml("[Web] --> [API] : http", "[API] --> [DB]", "component Cache"));
        Assert.StartsWith("flowchart LR\n", mermaid);
        Assert.Contains("Web[\"Web\"]", mermaid);
        var m = Flow(mermaid);
        Assert.True(HasEdge(m, "Web", "API", "http"));
        Assert.True(HasEdge(m, "API", "DB"));
        Assert.Contains("Cache", m.NodeIds);
    }

    // ------------------------------------------------------------------ state

    [Fact]
    public void State_StartEndAndTransitions()
    {
        var mermaid = Ok(Uml("[*] --> Idle", "Idle --> Running : start", "Running --> [*]"));
        Assert.StartsWith("stateDiagram-v2\n", mermaid);
        var m = State(mermaid);
        Assert.Equal(3, m.Transitions.Count);
        Assert.Contains(m.Transitions, t => t.Label == "start");
        Assert.Contains(m.States, s => s.Id == "Idle");
    }

    [Fact]
    public void State_CompositeAndConcurrency()
    {
        var mermaid = Ok(Uml("state Run {", "  [*] --> A", "  A --> B", "  --", "  [*] --> C", "}"));
        var m = State(mermaid);
        var run = m.Find("Run");
        Assert.NotNull(run);
        Assert.Equal(StateNodeKind.Composite, run!.Kind);
        Assert.Equal("Run", m.Find("A")!.ParentId);
        Assert.True(m.Find("C")!.RegionIndex > m.Find("A")!.RegionIndex);
    }

    [Fact]
    public void State_HorizontalConcurrency_BecomesDashes()
    {
        var mermaid = Ok(Uml("state P {", "  [*] --> A", "  ||", "  [*] --> B", "}"));
        Assert.DoesNotContain("||", mermaid);
        Assert.Contains("--", mermaid);
        State(mermaid);
    }

    [Fact]
    public void State_LabelledStateAndDescription()
    {
        var mermaid = Ok(Uml("state \"Running fast\" as Run", "Idle : waiting", "Idle --> Run"));
        Assert.Contains("state \"Running fast\" as Run", mermaid);
        Assert.Contains("Idle : waiting", mermaid);
        var m = State(mermaid);
        Assert.Equal("Running fast", m.Find("Run")!.DisplayName);
        Assert.Contains("waiting", m.Find("Idle")!.Descriptions);
    }

    [Theory]
    [InlineData("choice", "Choice")]
    [InlineData("fork", "Fork")]
    [InlineData("join", "Join")]
    public void State_Pseudostates(string stereotype, string kind)
    {
        var mermaid = Ok(Uml("state S1 <<" + stereotype + ">>", "[*] --> S1"));
        Assert.Contains("<<" + stereotype + ">>", mermaid);
        Assert.Equal(kind, State(mermaid).Find("S1")!.Kind.ToString());
    }

    [Fact]
    public void State_Notes_SingleAndMultiline()
    {
        var mermaid = Ok(Uml("[*] --> D", "note right of D : short", "note left of D", " multi", " line", "end note"));
        var m = State(mermaid);
        Assert.Equal(2, m.Notes.Count);
        Assert.Contains(m.Notes, n => n.Position == "right of" || n.Position.Contains("right"));
    }

    [Fact]
    public void State_SingleDashArrow_IsNormalised()
    {
        var mermaid = Ok(Uml("[*] -> A", "A -> B"));
        Assert.Equal(2, State(mermaid).Transitions.Count);
    }

    // ------------------------------------------------------------------ ER

    [Fact]
    public void Er_EntitiesWithKeys()
    {
        var mermaid = Ok(Uml("entity Customer {", "  *id : int <<PK>>", "  --", "  name : text", "}",
            "entity Order {", "  *id : int <<PK>>", "  customer_id : int <<FK>>", "}", "Customer ||--o{ Order : places"));
        Assert.StartsWith("erDiagram\n", mermaid);
        Assert.Contains("int id PK", mermaid);
        Assert.Contains("int customer_id FK", mermaid);
        var m = Er(mermaid);
        Assert.Equal(2, m.Find("Customer")!.Attributes.Count());
        var rel = Assert.Single(m.Relationships);
        Assert.Equal(("Customer", "Order", "||", "o{", true), (rel.Left, rel.Right, rel.LeftSymbol, rel.RightSymbol, rel.Identifying));
        Assert.Equal("places", rel.Label);
    }

    [Theory]
    [InlineData("A ||--o{ B", "||", "o{", true)]
    [InlineData("A |o--|| B", "|o", "||", true)]
    [InlineData("A }|..|{ B", "}|", "|{", false)]
    [InlineData("A }o--o| B", "}o", "o|", true)]
    public void Er_Cardinalities_AndNonIdentifying(string line, string left, string right, bool identifying)
    {
        var mermaid = Ok(Uml("entity A {", " id : int", "}", line));
        var rel = Assert.Single(Er(mermaid).Relationships);
        Assert.Equal((left, right, identifying), (rel.LeftSymbol, rel.RightSymbol, rel.Identifying));
    }

    [Fact]
    public void Er_UntypedAttribute_GetsStringWithWarning()
    {
        var result = Convert(Uml("entity A {", "  id", "}", "A ||--|| B"));
        Assert.Contains("string id", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Approximated);
        Er(result.Mermaid);
    }

    // ------------------------------------------------------------------ refused / dropped constructs (C21)

    [Theory]
    [InlineData("!include common.puml", PlantUmlWarningCodes.Include)]
    [InlineData("!includeurl https://example.com/x.puml", PlantUmlWarningCodes.Include)]
    [InlineData("!include_many /etc/passwd", PlantUmlWarningCodes.Include)]
    [InlineData("!import lib", PlantUmlWarningCodes.Include)]
    [InlineData("!define FOO bar", PlantUmlWarningCodes.Preprocessor)]
    [InlineData("!$x = 1", PlantUmlWarningCodes.Preprocessor)]
    [InlineData("!theme cerulean", PlantUmlWarningCodes.Styling)]
    [InlineData("skinparam monochrome true", PlantUmlWarningCodes.Styling)]
    [InlineData("hide footbox", PlantUmlWarningCodes.Dropped)]
    public void Refused_Lines_WarnAndAreDropped(string line, string code)
    {
        var result = Convert(Uml(line, "participant A", "participant B", "A -> B : hi"));
        Assert.True(result.Success, result.Error);
        Assert.Contains(result.Warnings, w => w.Code == code && w.Line == 2);
        Assert.Single(Seq(result.Mermaid).Messages);
    }

    [Fact]
    public void Refused_ProcedureBody_IsDroppedEntirely()
    {
        var result = Convert(Uml("!procedure $p($x)", "  A -> B : $x", "!endprocedure", "C -> D : real"));
        var m = Seq(result.Mermaid);
        Assert.Single(m.Messages);
        Assert.Equal("C", m.Messages[0].From);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Preprocessor);
    }

    [Fact]
    public void Refused_UnclosedProcedure_Warns()
    {
        var result = Convert(Uml("A -> B : ok", "!procedure $p()", "C -> D : gone"));
        Assert.True(result.Success);
        Assert.Single(Seq(result.Mermaid).Messages);
        Assert.Equal(2, result.Warnings.Count(w => w.Code == PlantUmlWarningCodes.Preprocessor));
    }

    [Fact]
    public void Refused_SkinparamBlockAndSprites_AreSkipped()
    {
        var result = Convert(Uml("skinparam class {", "  BackgroundColor red", "}", "sprite $foo [16x16/16] {", "  FFFF", "}",
            "Alice -> Bob : hi <$foo>"));
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Styling);
        Assert.Equal(2, result.Warnings.Count(w => w.Code == PlantUmlWarningCodes.Sprite));
        var m = Seq(result.Mermaid);
        Assert.Equal("hi", m.Messages.Single().Label);
    }

    [Fact]
    public void Refused_IncludeOfExistingFile_IsNeverRead()
    {
        var dir = Path.Combine(Path.GetTempPath(), "puml-inc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var inc = Path.Combine(dir, "evil.puml");
            File.WriteAllText(inc, "Secret -> Leak : data\n");
            var result = Convert(Uml("!include " + inc, "A -> B : x"));
            Assert.DoesNotContain("Secret", result.Mermaid);
            Assert.DoesNotContain("Leak", result.Mermaid);
            Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Include);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Refused_StyleBlockAndLegend_AreSkipped()
    {
        var result = Convert(Uml("<style>", "root { FontColor red }", "</style>", "legend", "some legend", "endlegend", "A -> B : x"));
        Assert.Single(Seq(result.Mermaid).Messages);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Styling);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Dropped);
    }

    // ------------------------------------------------------------------ pages

    private const string ThreePages = "@startuml first\nA -> B : one\n@enduml\n@startuml(id=second)\nclass X\n@enduml\n@startuml\n[*] --> S\n@enduml\n";

    [Fact]
    public void Pages_DefaultIsFirstPage_WithNames()
    {
        var result = Convert(ThreePages);
        Assert.True(result.Success);
        Assert.Equal(3, result.PageCount);
        Assert.Equal(0, result.PageIndex);
        Assert.Equal(new[] { "first", "second", "Page 3" }, result.PageNames);
        Assert.Equal(PlantUmlDiagramKind.Sequence, result.Kind);
    }

    [Theory]
    [InlineData(1, PlantUmlDiagramKind.Class, "classDiagram")]
    [InlineData(2, PlantUmlDiagramKind.State, "stateDiagram-v2")]
    public void Pages_PageIndex_SelectsPage(int page, PlantUmlDiagramKind kind, string header)
    {
        var result = Convert(ThreePages, new PlantUmlImportOptions { PageIndex = page });
        Assert.True(result.Success, result.Error);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(page, result.PageIndex);
        Assert.StartsWith(header + "\n", result.Mermaid);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(99)]
    public void Pages_InvalidPageIndex_Fails(int page)
    {
        var result = Convert(ThreePages, new PlantUmlImportOptions { PageIndex = page });
        Assert.False(result.Success);
        Assert.Equal(PlantUmlToMermaidConverter.NoPageMessage, result.Error);
    }

    [Fact]
    public void Pages_AllPages_ProducesOneFencePerPage()
    {
        var result = Convert(ThreePages, new PlantUmlImportOptions { AllPages = true });
        Assert.True(result.Success);
        Assert.Contains("## first", result.Mermaid);
        Assert.Contains("## second", result.Mermaid);
        var blocks = MermaidElementLocator.EnumerateBlocks(result.Mermaid, true);
        Assert.Equal(new[] { "sequence", "class", "state" }, blocks.Select(b => b.Type));
    }

    [Fact]
    public void Pages_AllPages_UnconvertiblePageIsNotedAndWarned()
    {
        var text = "@startuml\nA -> B : x\n@enduml\n@startmindmap\n* root\n@endmindmap\n";
        var result = Convert(text, new PlantUmlImportOptions { AllPages = true });
        Assert.True(result.Success);
        Assert.Contains("> This page couldn't be converted", result.Mermaid);
        Assert.Single(MermaidElementLocator.EnumerateBlocks(result.Mermaid, true));
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Dropped);
    }

    [Fact]
    public void Pages_NonUmlStartTag_Fails()
    {
        var result = Convert("@startmindmap\n* root\n@endmindmap\n");
        Assert.False(result.Success);
        Assert.Contains("@startmindmap", result.Error);
    }

    [Fact]
    public void Pages_MoreThan16_AreCapped()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 20; i++) sb.Append("@startuml\nA -> B : ").Append(i).Append("\n@enduml\n");
        var result = Convert(sb.ToString());
        Assert.True(result.Success);
        Assert.Equal(PlantUmlLexer.MaxPages, result.PageCount);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Cap);
        Assert.False(Convert(sb.ToString(), new PlantUmlImportOptions { PageIndex = 16 }).Success);
    }

    [Fact]
    public void Pages_UnclosedBlock_ConvertsWithWarning()
    {
        var result = Convert("@startuml\nA -> B : x\n");
        Assert.True(result.Success);
        Assert.Contains(result.Warnings, w => w.Code == PlantUmlWarningCodes.Unrecognized && w.Message.Contains("@enduml"));
    }

    // ------------------------------------------------------------------ caps & failure results

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t\n")]
    public void Empty_Fails(string? text)
    {
        var result = PlantUmlToMermaidConverter.Convert(text);
        Assert.False(result.Success);
        Assert.Equal(PlantUmlToMermaidConverter.EmptyMessage, result.Error);
        Assert.Equal(string.Empty, result.Mermaid);
    }

    [Fact]
    public void Oversized_Fails()
    {
        var text = "@startuml\n" + new string('x', PlantUmlLexer.MaxInputChars) + "\n@enduml";
        var result = Convert(text);
        Assert.False(result.Success);
        Assert.Equal(PlantUmlLexer.TooLargeMessage, result.Error);
    }

    [Fact]
    public void TooManyStatements_Fails()
    {
        var sb = new StringBuilder("@startuml\n");
        for (var i = 0; i <= PlantUmlLexer.MaxStatements; i++) sb.Append("A -> B : ").Append(i).Append('\n');
        sb.Append("@enduml\n");
        var result = Convert(sb.ToString());
        Assert.False(result.Success);
        Assert.Equal(PlantUmlLexer.TooManyStatementsMessage, result.Error);
    }

    [Fact]
    public void ExactlyMaxStatements_Converts()
    {
        var sb = new StringBuilder("@startuml\n");
        for (var i = 0; i < PlantUmlLexer.MaxStatements; i++) sb.Append("A -> B : ").Append(i).Append('\n');
        sb.Append("@enduml\n");
        Assert.True(Convert(sb.ToString()).Success);
    }

    [Fact]
    public void Warnings_AreCapped()
    {
        var sb = new StringBuilder("@startuml\nA -> B : x\n");
        for (var i = 0; i < 300; i++) sb.Append("!define X").Append(i).Append('\n');
        sb.Append("@enduml\n");
        var result = Convert(sb.ToString());
        Assert.True(result.Success);
        Assert.Equal(PlantUmlLexer.MaxWarnings + 1, result.Warnings.Count);
        Assert.Equal(PlantUmlWarningCodes.Cap, result.Warnings[^1].Code);
    }

    [Theory]
    [InlineData("@startuml\nhello world\nthis is nonsense\n@enduml\n")]
    [InlineData("@startuml\n@enduml\n")]
    [InlineData("@startuml\n(*) --> \"First\"\n\"First\" --> (*)\n@enduml\n")]
    public void Unrecognized_Fails(string text)
    {
        var result = Convert(text);
        Assert.False(result.Success);
        Assert.Equal(PlantUmlToMermaidConverter.NotRecognizedMessage, result.Error);
    }

    [Theory]
    [InlineData("sequenceDiagram\nAlice->>Bob: hi\n")]
    [InlineData("flowchart TD\nA --> B\n")]
    [InlineData("%% comment\ngraph LR\nA-->B\n")]
    public void MermaidText_IsNotConverted(string text)
    {
        var result = Convert(text);
        Assert.False(result.Success);
        Assert.Equal(PlantUmlToMermaidConverter.NotRecognizedMessage, result.Error);
    }

    [Fact]
    public void BareText_WithoutStartTag_Converts()
    {
        var mermaid = Ok("Alice -> Bob : hello\nBob --> Alice : hi\n");
        Assert.Equal(2, Seq(mermaid).Messages.Count);
    }

    // ------------------------------------------------------------------ text handling, determinism

    [Fact]
    public void Crlf_AndLf_GiveIdenticalOutput()
    {
        var lf = Uml("participant A", "participant B", "A -> B : hi", "B --> A : back");
        Assert.Equal(Ok(lf), Ok(lf.Replace("\n", "\r\n")));
        Assert.DoesNotContain("\r", Ok(lf.Replace("\n", "\r\n")));
    }

    [Fact]
    public void Comments_AreRemoved_ButApostrophesInTextKept()
    {
        var mermaid = Ok(Uml("' a comment", "/' block", "comment '/", "A -> B : it's fine", "/' inline '/ B -> C : x"));
        var m = Seq(mermaid);
        Assert.Equal(2, m.Messages.Count);
        Assert.Equal("it's fine", m.Messages[0].Label);
        Assert.DoesNotContain("comment", mermaid);
    }

    [Fact]
    public void Conversion_IsDeterministic()
    {
        var text = "@startuml\nstart\nif (a) then (y)\n:x;\nelse (n)\n:z;\nendif\nstop\n@enduml\n";
        var first = Convert(text);
        for (var i = 0; i < 5; i++)
        {
            var again = Convert(text);
            Assert.Equal(first.Mermaid, again.Mermaid);
            Assert.Equal(first.Warnings, again.Warnings);
        }
    }

    [Fact]
    public void NullOptions_MeanFirstPage()
    {
        Assert.Equal(Convert(ThreePages).Mermaid, Convert(ThreePages, new PlantUmlImportOptions()).Mermaid);
    }

    private static readonly string[] Fragments =
    {
        "@startuml\n", "@enduml\n", "\n", " ", "A", "B", "->", "-->", ":", ";", "(", ")", "[", "]", "{", "}", "[*]", "<<", ">>",
        "if", "then", "else", "endif", "while", "end", "fork", "state", "class", "entity", "participant", "note", "over",
        "|o--o{", "<|--", "\"", "'", "/'", "'/", "!include x", "!procedure", "skinparam", "partition", "|L|", "start", "stop",
        "alt", "group", "==", "\\n", "<$s>", "#red", "@startmindmap\n", "repeat", "switch", "case", "--", "||", "as",
    };

    [Property(MaxTest = 300)]
    public bool Fuzz_Fragments_NeverThrow(int[] picks)
    {
        var sb = new StringBuilder();
        foreach (var p in picks ?? Array.Empty<int>()) sb.Append(Fragments[(int)((uint)p % (uint)Fragments.Length)]);
        try
        {
            var result = PlantUmlToMermaidConverter.Convert(sb.ToString());
            var all = PlantUmlToMermaidConverter.Convert(sb.ToString(), new PlantUmlImportOptions { AllPages = true });
            return result != null && all != null && (result.Success || result.Error != null) && result.Warnings != null;
        }
        catch
        {
            return false;
        }
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_RandomStrings_NeverThrow(NonNull<string> s)
    {
        try
        {
            var result = PlantUmlToMermaidConverter.Convert("@startuml\n" + s.Get + "\n@enduml");
            return result != null && (result.Success || result.Error != null);
        }
        catch
        {
            return false;
        }
    }
}
