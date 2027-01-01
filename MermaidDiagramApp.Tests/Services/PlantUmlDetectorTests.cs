using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>PlantUML detection (v2.0 spec §7.4): tagged and bare text, per-page kinds and names, and non-PlantUML text.</summary>
public class PlantUmlDetectorTests
{
    private static string Uml(params string[] body) => "@startuml\n" + string.Join("\n", body) + "\n@enduml\n";

    [Theory]
    [InlineData(PlantUmlDiagramKind.Sequence, "participant A", "A -> B : hi")]
    [InlineData(PlantUmlDiagramKind.Sequence, "Alice -> Bob : hi", "Bob --> Alice : ok")]
    [InlineData(PlantUmlDiagramKind.Sequence, "actor User", "User -> System : login", "activate System")]
    [InlineData(PlantUmlDiagramKind.Class, "class Order", "Order <|-- Special")]
    [InlineData(PlantUmlDiagramKind.Class, "interface IRepo", "abstract class Base")]
    [InlineData(PlantUmlDiagramKind.Class, "enum Color {", "RED", "}")]
    [InlineData(PlantUmlDiagramKind.Activity, "start", ":Work;", "stop")]
    [InlineData(PlantUmlDiagramKind.Activity, "if (a) then (yes)", ":x;", "endif")]
    [InlineData(PlantUmlDiagramKind.Activity, "|Lane|", ":x;")]
    [InlineData(PlantUmlDiagramKind.UseCase, "actor Customer", "Customer --> (Buy)")]
    [InlineData(PlantUmlDiagramKind.UseCase, "usecase (Pay) as P", "actor A", "A --> P")]
    [InlineData(PlantUmlDiagramKind.Component, "[Web] --> [API]", "[API] --> [DB]")]
    [InlineData(PlantUmlDiagramKind.Component, "component Cache", "node Server")]
    [InlineData(PlantUmlDiagramKind.State, "[*] --> Idle", "Idle --> [*]")]
    [InlineData(PlantUmlDiagramKind.State, "state Run {", "[*] --> A", "}")]
    [InlineData(PlantUmlDiagramKind.State, "state C <<choice>>", "A --> C")]
    [InlineData(PlantUmlDiagramKind.Er, "entity Customer {", "*id : int", "}")]
    [InlineData(PlantUmlDiagramKind.Er, "A ||--o{ B", "B }|..|{ C")]
    public void Detect_Kind(PlantUmlDiagramKind kind, params string[] body)
    {
        var result = PlantUmlDetector.Detect(Uml(body));
        Assert.True(result.IsPlantUml);
        Assert.True(result.HasStartTag);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(PlantUmlDiagramKinds.Name(kind), result.KindName);
        Assert.Equal(1, result.PageCount);
    }

    [Fact]
    public void Detect_MultiplePages_KindsAndNames()
    {
        var text = "@startuml first\nA -> B : x\n@enduml\n@startuml(id=second)\nclass X\n@enduml\n@startmindmap\n* root\n@endmindmap\n";
        var result = PlantUmlDetector.Detect(text);
        Assert.True(result.IsPlantUml);
        Assert.Equal(3, result.PageCount);
        Assert.Equal(new[] { PlantUmlDiagramKind.Sequence, PlantUmlDiagramKind.Class, PlantUmlDiagramKind.Unknown }, result.PageKinds);
        Assert.Equal(new[] { "first", "second", "Page 3" }, result.PageNames);
        Assert.Equal(PlantUmlDiagramKind.Sequence, result.Kind);
    }

    [Fact]
    public void Detect_QuotedPageName_IsUnquoted()
    {
        var result = PlantUmlDetector.Detect("@startuml \"My Diagram\"\nA -> B : x\n@enduml");
        Assert.Equal("My Diagram", Assert.Single(result.PageNames));
    }

    [Fact]
    public void Detect_TaggedButUnknownContent_IsPlantUmlOfUnknownKind()
    {
        var result = PlantUmlDetector.Detect(Uml("hello world"));
        Assert.True(result.IsPlantUml);
        Assert.Equal(PlantUmlDiagramKind.Unknown, result.Kind);
        Assert.Equal("unknown", result.KindName);
    }

    [Fact]
    public void Detect_BareSequenceWithTwoSignals_IsPlantUml()
    {
        var result = PlantUmlDetector.Detect("Alice -> Bob : hello\nBob --> Alice : hi\n");
        Assert.True(result.IsPlantUml);
        Assert.False(result.HasStartTag);
        Assert.Equal(PlantUmlDiagramKind.Sequence, result.Kind);
    }

    [Fact]
    public void Detect_BareSingleWeakSignal_IsNotPlantUml()
    {
        Assert.False(PlantUmlDetector.IsPlantUml("Alice -> Bob : hello\n"));
    }

    [Fact]
    public void Detect_BareWithSkinparam_CountsGenericSignal()
    {
        Assert.True(PlantUmlDetector.IsPlantUml("skinparam monochrome true\nAlice -> Bob : hello\n"));
    }

    [Theory]
    [InlineData("sequenceDiagram\nAlice->>Bob: hi\nBob-->>Alice: ok\n")]
    [InlineData("flowchart TD\nA --> B\n")]
    [InlineData("graph LR\nA-->B\nB-->C\n")]
    [InlineData("classDiagram\nclass A\nA <|-- B\n")]
    [InlineData("stateDiagram-v2\n[*] --> A\nA --> [*]\n")]
    [InlineData("erDiagram\nA ||--o{ B : has\n")]
    [InlineData("%%{init: {}}%%\nsequenceDiagram\nA->>B: x\n")]
    [InlineData("---\ntitle: x\n---\nflowchart TD\nA-->B\n")]
    [InlineData("# Heading\n\n```mermaid\ngraph TD\nA-->B\n```\n")]
    public void Detect_Mermaid_IsNotPlantUml(string text)
    {
        Assert.False(PlantUmlDetector.IsPlantUml(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n  ")]
    [InlineData("<mxfile><diagram name=\"p\">x</diagram></mxfile>")]
    [InlineData("{\"a\": [1, 2, 3]}")]
    [InlineData("just some prose, nothing to see here.")]
    public void Detect_Other_IsNotPlantUml(string? text)
    {
        var result = PlantUmlDetector.Detect(text);
        Assert.False(result.IsPlantUml);
        Assert.Same(PlantUmlDetectResult.None, result);
    }

    [Fact]
    public void Detect_Crlf_SameAsLf()
    {
        var lf = Uml("[*] --> A", "A --> [*]");
        var a = PlantUmlDetector.Detect(lf);
        var b = PlantUmlDetector.Detect(lf.Replace("\n", "\r\n"));
        Assert.Equal(a.Kind, b.Kind);
        Assert.Equal(a.PageCount, b.PageCount);
    }

    [Fact]
    public void Detect_OversizedText_IsTruncatedNotThrown()
    {
        var text = Uml("A -> B : x") + new string('y', PlantUmlLexer.MaxInputChars);
        var result = PlantUmlDetector.Detect(text);
        Assert.True(result.IsPlantUml);
    }

    [Fact]
    public void Detect_PagesAreCapped()
    {
        var text = string.Concat(Enumerable.Repeat("@startuml\nA -> B : x\n@enduml\n", 20));
        Assert.Equal(PlantUmlLexer.MaxPages, PlantUmlDetector.Detect(text).PageCount);
    }

    [Fact]
    public void StartsLikeMermaid_RecognisesHeaders()
    {
        Assert.True(PlantUmlDetector.StartsLikeMermaid(new PlantUmlBlock(0, "p", "", 1, new[] { "", "  sequenceDiagram", "A->>B: x" })));
        Assert.False(PlantUmlDetector.StartsLikeMermaid(new PlantUmlBlock(0, "p", "", 1, new[] { "A -> B : x" })));
        Assert.False(PlantUmlDetector.StartsLikeMermaid(new PlantUmlBlock(0, "p", "", 1, Array.Empty<string>())));
    }

    [Theory]
    [InlineData(PlantUmlDiagramKind.Sequence, "sequence")]
    [InlineData(PlantUmlDiagramKind.Activity, "flowchart")]
    [InlineData(PlantUmlDiagramKind.UseCase, "flowchart")]
    [InlineData(PlantUmlDiagramKind.Component, "flowchart")]
    [InlineData(PlantUmlDiagramKind.Er, "er")]
    [InlineData(PlantUmlDiagramKind.Unknown, "unknown")]
    public void MermaidType_Mapping(PlantUmlDiagramKind kind, string type)
    {
        Assert.Equal(type, PlantUmlDiagramKinds.MermaidType(kind));
    }

    [Property(MaxTest = 300)]
    public bool Fuzz_NeverThrows(NonNull<string> s)
    {
        try
        {
            var a = PlantUmlDetector.Detect(s.Get);
            var b = PlantUmlDetector.Detect("@startuml\n" + s.Get + "\n@enduml");
            return a != null && b.IsPlantUml && b.PageKinds.Count == b.PageCount;
        }
        catch
        {
            return false;
        }
    }
}
