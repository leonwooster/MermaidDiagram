using System.Text;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Mermaid → PlantUML (v2.0 spec §7.4 "Reverse conversion"): flowchart as activity or component style, sequence,
/// class, state and ER; dropped styling warns; failures are results; output is deterministic and never throws.
/// </summary>
public class MermaidToPlantUmlConverterTests
{
    private static PlantUmlExportResult Convert(string mermaid) => MermaidToPlantUmlConverter.ConvertSource(mermaid);

    private static string Ok(string mermaid)
    {
        var result = Convert(mermaid);
        Assert.True(result.Success, result.Error);
        return result.PlantUml;
    }

    private static string[] Lines(string plantUml) => plantUml.Split('\n');

    private static void HasLine(string plantUml, string line) =>
        Assert.True(Lines(plantUml).Any(l => l.Trim() == line), $"Missing line '{line}' in:\n{plantUml}");

    private static bool HasWarning(PlantUmlExportResult result, string code, string fragment) =>
        result.Warnings.Any(w => w.Code == code && w.Message.Contains(fragment, StringComparison.Ordinal));

    // ------------------------------------------------------------------ failures

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n  ")]
    public void EmptyInput_Fails(string? text)
    {
        var result = MermaidToPlantUmlConverter.Convert(text, isMarkdown: false, diagramIndex: 0);
        Assert.False(result.Success);
        Assert.Equal(MermaidToPlantUmlConverter.NoDiagramMessage, result.Error);
        Assert.Equal(string.Empty, result.PlantUml);
    }

    [Fact]
    public void OversizedInput_Fails()
    {
        var text = "flowchart TD\n" + new string('%', MermaidToPlantUmlConverter.MaxSourceChars);
        var result = Convert(text);
        Assert.False(result.Success);
        Assert.Equal(MermaidToPlantUmlConverter.TooLargeMessage, result.Error);
    }

    [Theory]
    [InlineData("pie title Pets\n    \"Dogs\" : 3")]
    [InlineData("gantt\n    title A\n    section S\n    Task :a1, 2024-01-01, 3d")]
    [InlineData("mindmap\n  root((x))")]
    [InlineData("architecture-beta\n    service api(server)[API]")]
    public void UnsupportedType_Fails(string mermaid)
    {
        var result = Convert(mermaid);
        Assert.False(result.Success);
        Assert.Equal(MermaidToPlantUmlConverter.UnsupportedTypeMessage, result.Error);
    }

    [Theory]
    [InlineData("flowchart", true)]
    [InlineData("sequence", true)]
    [InlineData("class", true)]
    [InlineData("state", true)]
    [InlineData("er", true)]
    [InlineData("pie", false)]
    [InlineData("diagram", false)]
    [InlineData(null, false)]
    public void IsSupportedType_MatchesTheFiveFamilies(string? type, bool expected) =>
        Assert.Equal(expected, MermaidToPlantUmlConverter.IsSupportedType(type));

    [Fact]
    public void BlockWithoutHeader_FailsWithNoDiagram()
    {
        var result = MermaidToPlantUmlConverter.Convert(new[] { "A --> B" }, new DiagramBlock(0, 0, 1, 1, "flowchart"));
        Assert.False(result.Success);
        Assert.Equal(MermaidToPlantUmlConverter.NoDiagramMessage, result.Error);
    }

    // ------------------------------------------------------------------ document handling

    private const string TwoDiagramMarkdown = "# Doc\n\n```mermaid\nflowchart LR\n    A --> B\n```\n\ntext\n\n```mermaid\nsequenceDiagram\n    A->>B: hi\n```\n";

    [Fact]
    public void Markdown_SelectsTheDiagramByIndex()
    {
        var first = MermaidToPlantUmlConverter.Convert(TwoDiagramMarkdown, isMarkdown: true, diagramIndex: 0);
        var second = MermaidToPlantUmlConverter.Convert(TwoDiagramMarkdown, isMarkdown: true, diagramIndex: 1);
        Assert.True(first.Success);
        Assert.Equal("flowchart", first.DiagramType);
        Assert.True(second.Success);
        Assert.Equal("sequence", second.DiagramType);
        HasLine(second.PlantUml, "A -> B : hi");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(99)]
    public void Markdown_InvalidIndex_Fails(int index)
    {
        var result = MermaidToPlantUmlConverter.Convert(TwoDiagramMarkdown, isMarkdown: true, diagramIndex: index);
        Assert.False(result.Success);
        Assert.Equal(MermaidToPlantUmlConverter.NoDiagramMessage, result.Error);
    }

    [Fact]
    public void Output_IsWrappedWithLfLineEndsAndTrailingNewline()
    {
        var output = Ok("sequenceDiagram\r\n    A->>B: hi\r\n");
        Assert.StartsWith("@startuml\n", output);
        Assert.EndsWith("\n@enduml\n", output);
        Assert.DoesNotContain('\r', output);
    }

    [Fact]
    public void CrlfInput_GivesTheSameOutputAsLf()
    {
        const string lf = "classDiagram\n    class A {\n        +int x\n    }\n    A <|-- B : is\n";
        Assert.Equal(Ok(lf), Ok(lf.Replace("\n", "\r\n")));
    }

    [Fact]
    public void Conversion_IsDeterministic()
    {
        const string src = "flowchart LR\n    subgraph s[Group]\n        a[One]\n    end\n    a --> b((Two))\n    b -.-> a\n";
        var first = Convert(src);
        var second = Convert(src);
        Assert.Equal(first.PlantUml, second.PlantUml);
        Assert.Equal(first.Warnings, second.Warnings);
    }

    [Fact]
    public void FrontMatterTitle_BecomesTitleLine()
    {
        var output = Ok("---\ntitle: \"My Flow\"\n---\nflowchart TD\n    A --> B\n");
        Assert.Equal("title My Flow", Lines(output)[1]);
    }

    [Theory]
    [InlineData("flowchart TD\n    A --> B", "activity")]
    [InlineData("flowchart TD\n    A --> B\n    B --> A", "component")]
    [InlineData("sequenceDiagram\n    A->>B: x", "sequence")]
    [InlineData("classDiagram\n    class A", "class")]
    [InlineData("stateDiagram-v2\n    [*] --> A", "state")]
    [InlineData("erDiagram\n    A ||--o{ B : has", "er")]
    public void Style_NamesTheFlavourWritten(string mermaid, string style) => Assert.Equal(style, Convert(mermaid).Style);

    // ------------------------------------------------------------------ flowchart

    [Fact]
    public void Flowchart_AcyclicSingleStart_IsWrittenAsActivityWithIfElse()
    {
        const string src = "flowchart TD\n    A([Start]) --> B[Read input]\n    B --> C{Valid?}\n    C -->|yes| D[Process]\n    C -->|no| E[Reject]\n    D --> F[Done]\n    E --> F\n";
        Assert.Equal(
            "@startuml\n:Start;\n:Read input;\nif (Valid?) then (yes)\n  :Process;\nelse (no)\n  :Reject;\nendif\n:Done;\n@enduml\n",
            Ok(src));
    }

    [Fact]
    public void Flowchart_StartAndEndCircles_BecomeStartAndStop()
    {
        var output = Ok("flowchart TD\n    s((start)) --> a[Work]\n    a --> e((end))\n");
        Assert.Equal("@startuml\nstart\n:Work;\nstop\n@enduml\n", output);
    }

    [Fact]
    public void Flowchart_EdgeLabelInActivity_BecomesArrowLabel()
    {
        var output = Ok("flowchart TD\n    a[One] -->|then| b[Two]\n");
        HasLine(output, "-> then;");
    }

    [Theory]
    [InlineData("flowchart TD\n    A --> B\n    B --> A")]                       // cycle
    [InlineData("flowchart TD\n    A --> C\n    B --> C")]                       // two starts
    [InlineData("flowchart TD\n    A --> B\n    A --> C")]                       // fan-out without a decision
    [InlineData("flowchart TD\n    A --- B")]                                   // no arrowhead
    [InlineData("flowchart TD\n    subgraph g\n        A\n    end\n    A --> B")] // subgraph
    [InlineData("flowchart TD\n    A --> B\n    C")]                            // unreachable node
    public void Flowchart_Unstructured_FallsBackToComponentStyle(string mermaid)
    {
        var result = Convert(mermaid);
        Assert.True(result.Success, result.Error);
        Assert.Equal("component", result.Style);
    }

    [Fact]
    public void Flowchart_Component_WritesPackagesAliasesAndEdges()
    {
        const string src = "flowchart LR\n    subgraph api[API Layer]\n        G[Gateway]\n    end\n    G --> S[(Orders DB)]\n    S -.->|sync| C((Cache))\n    C --> G\n";
        Assert.Equal(
            "@startuml\nleft to right direction\ndatabase \"Orders DB\" as S\nactor \"Cache\" as C\npackage \"API Layer\" as api {\n  [Gateway] as G\n}\nG --> S\nS ..> C : sync\nC --> G\n@enduml\n",
            Ok(src));
    }

    [Fact]
    public void Flowchart_NestedSubgraphs_NestPackages()
    {
        var output = Ok("flowchart TD\n    subgraph outer[Outer]\n        subgraph inner[Inner]\n            a[A]\n        end\n    end\n    a --> b\n");
        var lines = Lines(output);
        var outer = Array.IndexOf(lines, "package \"Outer\" as outer {");
        var inner = Array.IndexOf(lines, "  package \"Inner\" as inner {");
        Assert.True(outer >= 0 && inner > outer, output);
        Assert.Equal("    [A] as a", lines[inner + 1]);
    }

    [Theory]
    [InlineData("A((Person))", "actor \"Person\" as A")]
    [InlineData("A([Use it])", "usecase \"Use it\" as A")]
    [InlineData("A[(Store)]", "database \"Store\" as A")]
    [InlineData("A[Box]", "[Box] as A")]
    [InlineData("A@{ shape: cyl, label: \"Disk\" }", "database \"Disk\" as A")]
    public void Flowchart_ComponentShapes(string node, string expected)
    {
        var output = Ok($"flowchart TD\n    {node}\n    A --> B\n    B --> A\n");
        HasLine(output, expected);
    }

    [Theory]
    [InlineData("-->", "A --> B")]
    [InlineData("-.->", "A ..> B")]
    [InlineData("==>", "A ==> B")]
    [InlineData("---", "A -- B")]
    [InlineData("--o", "A --o B")]
    [InlineData("--x", "A --x B")]
    [InlineData("<-->", "A <--> B")]
    public void Flowchart_ComponentEdgeStyles(string link, string expected)
    {
        var output = Ok($"flowchart TD\n    A {link} B\n    B --> C\n    C --> B\n");
        HasLine(output, expected);
    }

    [Theory]
    [InlineData("classDef hot fill:#f00", "'classDef'")]
    [InlineData("class A hot", "'class'")]
    [InlineData("style A fill:#f00", "'style'")]
    [InlineData("linkStyle 0 stroke:red", "'linkStyle'")]
    [InlineData("click A \"https://example.com\"", "'click'")]
    public void Flowchart_StylingDirectives_AreDroppedWithWarnings(string directive, string fragment)
    {
        var result = Convert($"flowchart TD\n    A --> B\n    {directive}\n");
        Assert.True(result.Success);
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, fragment), string.Join("; ", result.Warnings));
        Assert.DoesNotContain(directive.Split(' ')[0] + " ", result.PlantUml);
    }

    [Fact]
    public void Flowchart_SubgraphDirection_IsDropped()
    {
        var result = Convert("flowchart TD\n    subgraph g[G]\n        direction LR\n        a --> b\n    end\n");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "subgraph direction"));
    }

    [Fact]
    public void Flowchart_InvisibleLink_IsDropped()
    {
        var result = Convert("flowchart TD\n    A ~~~ B\n    A --> C\n    C --> A\n");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "invisible"));
        Assert.DoesNotContain("A -- B", result.PlantUml);
    }

    [Fact]
    public void Flowchart_ClassSuffix_IsDropped()
    {
        var result = Convert("flowchart TD\n    A:::hot --> B\n");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "':::'"));
    }

    [Fact]
    public void Flowchart_NonSimpleIds_GetSafeAliases()
    {
        var output = Ok("flowchart TD\n    my-node[Mine] --> end2[Other]\n    end2 --> my-node\n");
        HasLine(output, "[Mine] as my_node");
        HasLine(output, "my_node --> end2");
    }

    [Fact]
    public void Flowchart_BrLabels_BecomePlantUmlNewlines()
    {
        var output = Ok("flowchart TD\n    A[\"one<br/>two\"] --> B\n");
        HasLine(output, ":one\\ntwo;");
    }

    // ------------------------------------------------------------------ sequence

    [Theory]
    [InlineData("->>", "->")]
    [InlineData("-->>", "-->")]
    [InlineData("-x", "->x")]
    [InlineData("--x", "-->x")]
    [InlineData("-)", "->>")]
    [InlineData("--)", "-->>")]
    [InlineData("<<->>", "<->")]
    [InlineData("<<-->>", "<-->")]
    public void Sequence_ArrowMapping(string mermaid, string plantUml)
    {
        var result = Convert($"sequenceDiagram\n    A{mermaid}B: go\n");
        HasLine(result.PlantUml, $"A {plantUml} B : go");
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("->", "->")]
    [InlineData("-->", "-->")]
    public void Sequence_OpenArrows_AreApproximated(string mermaid, string plantUml)
    {
        var result = Convert($"sequenceDiagram\n    A{mermaid}B: go\n");
        HasLine(result.PlantUml, $"A {plantUml} B : go");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Approximated, "open arrow"));
    }

    [Fact]
    public void Sequence_FullSnapshot()
    {
        const string src = "---\ntitle: Login\n---\nsequenceDiagram\n    autonumber\n    participant A as Alice\n    actor B as Bob\n    A->>+B: Hello<br/>there\n    B-->>-A: Hi\n    alt ok\n        A-)B: async\n    else fail\n        A-xB: lost\n    end\n    Note over A,B: shared\n";
        Assert.Equal(
            "@startuml\ntitle Login\nautonumber\nparticipant \"Alice\" as A\nactor \"Bob\" as B\nA -> B : Hello\\nthere\nactivate B\nB --> A : Hi\ndeactivate B\nalt ok\n  A ->> B : async\nelse fail\n  A ->x B : lost\nend\nnote over A, B : shared\n@enduml\n",
            Ok(src));
    }

    [Theory]
    [InlineData("Note left of A: x", "note left of A : x")]
    [InlineData("Note right of A: x", "note right of A : x")]
    [InlineData("Note over A: x", "note over A : x")]
    [InlineData("note over A,B: x", "note over A, B : x")]
    public void Sequence_Notes(string note, string expected) =>
        HasLine(Ok($"sequenceDiagram\n    A->>B: m\n    {note}\n"), expected);

    [Fact]
    public void Sequence_ParAnd_BecomesParElse()
    {
        var output = Ok("sequenceDiagram\n    par one\n        A->>B: a\n    and two\n        A->>C: b\n    end\n");
        HasLine(output, "par one");
        HasLine(output, "else two");
        HasLine(output, "end");
    }

    [Fact]
    public void Sequence_RectIsDropped_ButItsMessagesAreKept()
    {
        var result = Convert("sequenceDiagram\n    rect rgb(0,0,255)\n        A->>B: inside\n    end\n");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "'rect'"));
        HasLine(result.PlantUml, "A -> B : inside");
        Assert.DoesNotContain("\nend\n", result.PlantUml);
    }

    [Fact]
    public void Sequence_Box_BecomesBoxEndBox()
    {
        var output = Ok("sequenceDiagram\n    box rgb(1,2,3) Team\n        participant A\n    end\n    A->>B: x\n");
        HasLine(output, "box \"Team\"");
        HasLine(output, "end box");
    }

    [Fact]
    public void Sequence_AccTitle_IsDropped_TitleDirectiveKept()
    {
        var result = Convert("sequenceDiagram\n    title Flow\n    accTitle: hidden\n    A->>B: x\n");
        Assert.Equal("title Flow", Lines(result.PlantUml)[1]);
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "'accTitle'"));
    }

    [Fact]
    public void Sequence_ActivateDeactivateLines_AreKept()
    {
        var output = Ok("sequenceDiagram\n    A->>B: x\n    activate B\n    deactivate B\n");
        HasLine(output, "activate B");
        HasLine(output, "deactivate B");
    }

    // ------------------------------------------------------------------ class

    [Theory]
    [InlineData("interface", "interface Shape")]
    [InlineData("abstract", "abstract class Shape")]
    [InlineData("enumeration", "enum Shape")]
    [InlineData("service", "class Shape <<service>>")]
    public void Class_Stereotypes(string stereotype, string expected) =>
        HasLine(Ok($"classDiagram\n    class Shape\n    <<{stereotype}>> Shape\n"), expected);

    [Fact]
    public void Class_Members_StaticAbstractAndGenerics()
    {
        var output = Ok("classDiagram\n    class Box~T~ {\n        +List~T~ items\n        +count()$ int\n        +draw()* void\n        -int size$\n    }\n");
        HasLine(output, "class Box<T> {");
        HasLine(output, "+List<T> items");
        HasLine(output, "{static} +count() int");
        HasLine(output, "{abstract} +draw() void");
        HasLine(output, "{static} -int size");
    }

    [Fact]
    public void Class_Relationships_KeepCardinalitiesAndLabels()
    {
        var output = Ok("classDiagram\n    A \"1\" --> \"*\" B : has\n    C <|.. D\n    E *-- F\n");
        HasLine(output, "A \"1\" --> \"*\" B : has");
        HasLine(output, "C <|.. D");
        HasLine(output, "E *-- F");
    }

    [Fact]
    public void Class_Namespace_BecomesNamespaceBlock()
    {
        var output = Ok("classDiagram\n    namespace zoo {\n        class Keeper\n    }\n    class Other\n");
        var lines = Lines(output);
        var ns = Array.IndexOf(lines, "namespace zoo {");
        Assert.True(ns > 0, output);
        Assert.Equal("  class Keeper", lines[ns + 1]);
        Assert.Equal("}", lines[ns + 2]);
    }

    [Fact]
    public void Class_NotesAndDirection()
    {
        var output = Ok("classDiagram\n    direction LR\n    class A\n    note for A \"remember\"\n    note \"free\"\n");
        HasLine(output, "left to right direction");
        HasLine(output, "note right of A : remember");
        HasLine(output, "note \"free\" as N1");
    }

    [Fact]
    public void Class_LabelledClass_UsesAs()
    {
        HasLine(Ok("classDiagram\n    class A[\"Pretty Name\"]\n"), "class \"Pretty Name\" as A");
    }

    [Fact]
    public void Class_StylingDirectives_AreDropped()
    {
        var result = Convert("classDiagram\n    class A\n    style A fill:#f00\n    cssClass \"A\" hot\n");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "'style'"));
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "'cssClass'"));
    }

    // ------------------------------------------------------------------ state

    [Fact]
    public void State_FullSnapshot()
    {
        const string src = "stateDiagram-v2\n    [*] --> Idle\n    Idle --> Running : start\n    state Running {\n        [*] --> Fast\n        --\n        [*] --> Hot\n    }\n    state Wait as \"Waiting\"\n    state pick <<choice>>\n    Running --> pick\n    pick --> [*]\n    note right of Idle : initial\n";
        Assert.Equal(
            "@startuml\n[*] --> Idle\nIdle --> Running : start\nstate Running {\n  [*] --> Fast\n  --\n  [*] --> Hot\n}\nstate \"Waiting\" as Wait\nstate pick <<choice>>\nRunning --> pick\npick --> [*]\nnote right of Idle : initial\n@enduml\n",
            Ok(src));
    }

    [Fact]
    public void State_MultiLineNote_IsKept()
    {
        var output = Ok("stateDiagram-v2\n    A --> B\n    note left of A\n        first\n        second\n    end note\n");
        HasLine(output, "note left of A");
        HasLine(output, "first");
        HasLine(output, "end note");
    }

    [Fact]
    public void State_StylingIsDropped_AndClassSuffixStripped()
    {
        var result = Convert("stateDiagram-v2\n    classDef bad fill:#f00\n    A:::bad --> B\n    class B bad\n    style A fill:red\n");
        HasLine(result.PlantUml, "A --> B");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "'classDef'"));
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "':::'"));
        Assert.DoesNotContain(":::", result.PlantUml);
    }

    [Fact]
    public void State_Directions()
    {
        var result = Convert("stateDiagram-v2\n    direction LR\n    state C {\n        direction TB\n        a --> b\n    }\n");
        HasLine(result.PlantUml, "left to right direction");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "composite state direction"));
    }

    // ------------------------------------------------------------------ ER

    [Fact]
    public void Er_FullSnapshot()
    {
        const string src = "erDiagram\n    CUSTOMER ||--o{ ORDER : places\n    CUSTOMER {\n        int id PK\n        string name\n    }\n    ORDER {\n        int id PK\n        int customerId FK\n    }\n    ORDER }|..|{ PRODUCT : contains\n";
        Assert.Equal(
            "@startuml\nentity CUSTOMER {\n  *id : int <<PK>>\n  --\n  name : string\n}\nentity ORDER {\n  *id : int <<PK>>\n  --\n  customerId : int <<FK>>\n}\nentity PRODUCT\nCUSTOMER ||--o{ ORDER : places\nORDER }|..|{ PRODUCT : contains\n@enduml\n",
            Ok(src));
    }

    [Fact]
    public void Er_AttributeComment_IsDroppedWithWarning()
    {
        var result = Convert("erDiagram\n    A {\n        int id PK \"the key\"\n    }\n");
        HasLine(result.PlantUml, "*id : int <<PK>>");
        Assert.True(HasWarning(result, PlantUmlWarningCodes.Dropped, "attribute comment"));
    }

    [Fact]
    public void Er_EntityWithoutPk_HasNoSeparator()
    {
        var output = Ok("erDiagram\n    A {\n        string name\n        int other FK\n    }\n");
        Assert.DoesNotContain("--\n", output.Replace("||--", string.Empty));
        HasLine(output, "other : int <<FK>>");
    }

    // ------------------------------------------------------------------ fuzz

    private static readonly string[] Fragments =
    {
        "flowchart TD\n", "sequenceDiagram\n", "classDiagram\n", "stateDiagram-v2\n", "erDiagram\n", "graph LR\n",
        "A", "B", " --> ", "-.->", "==>", "[x]", "((y))", "{z}", "|l|", "\n", "subgraph s\n", "end\n", ":::c", "%%", "---\n",
        "->>", "-x", ": m", "participant ", "actor ", "alt ", "else ", "loop ", "Note over A: n\n", "<<interface>>", "class ",
        "{\n", "}\n", "+int x", "()$", "[*]", "state ", " as ", "\"", "||--o{", "PK", "--\n", "note ", "end note\n", "~T~", ";",
        "```mermaid\n", "```\n", "\r\n", "<br/>", "#quot;", "@{ shape: cyl }",
    };

    [Property(MaxTest = 300)]
    public bool Fuzz_FragmentSoup_NeverThrows(int[] picks)
    {
        var sb = new StringBuilder();
        foreach (var p in picks ?? System.Array.Empty<int>()) sb.Append(Fragments[(int)((uint)p % (uint)Fragments.Length)]);
        try
        {
            var text = sb.ToString();
            var a = MermaidToPlantUmlConverter.ConvertSource(text);
            var b = MermaidToPlantUmlConverter.Convert(text, isMarkdown: true, diagramIndex: 0);
            return a != null && b != null && (a.Success ? a.PlantUml.EndsWith("@enduml\n", StringComparison.Ordinal) : a.Error != null);
        }
        catch
        {
            return false;
        }
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_RandomStrings_NeverThrow(NonNull<string> s, int index)
    {
        try
        {
            return MermaidToPlantUmlConverter.ConvertSource(s.Get) != null
                && MermaidToPlantUmlConverter.Convert(s.Get, isMarkdown: true, diagramIndex: index) != null;
        }
        catch
        {
            return false;
        }
    }
}
