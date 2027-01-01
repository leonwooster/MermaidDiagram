using System.Text.Json;
using System.Text.Json.Nodes;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Host service <c>plantuml</c> (v2.0 spec §7.4, C4, C21): method dispatch, parameter validation (types, caps, page
/// numbers), detect/import results, export from the active document only, error codes from
/// <see cref="PluginHostErrorCodes"/>, and "never throws" for any input.
/// </summary>
public class PlantUmlHostServiceTests
{
    private const string Sequence = "@startuml\nAlice -> Bob : hello\nBob --> Alice : hi\n@enduml\n";

    private const string TwoPages = "@startuml first\nAlice -> Bob : one\n@enduml\n\n@startuml second\nclass Car\nclass Wheel\nCar *-- Wheel\n@enduml\n";

    private sealed class FakeEnvironment : IPlantUmlHostEnvironment
    {
        public DrawioHostDocument? Document { get; set; }

        public int Calls { get; private set; }

        public DrawioHostDocument? GetActiveDocument()
        {
            Calls++;
            return Document;
        }
    }

    private static PlantUmlHostService Create(out FakeEnvironment environment, string? text = null, bool isMarkdown = false)
    {
        environment = new FakeEnvironment
        {
            Document = text == null ? null : new DrawioHostDocument("tab-1", text, isMarkdown, isMarkdown ? "doc.md" : "doc.mmd")
        };
        return new PlantUmlHostService(environment);
    }

    private static PlantUmlHostService Create(string? text = null, bool isMarkdown = false) => Create(out _, text, isMarkdown);

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static JsonObject Ok(PluginHostServiceResponse response)
    {
        Assert.True(response.Ok, response.ErrorCode + ": " + response.Message);
        Assert.Null(response.ErrorCode);
        return Assert.IsType<JsonObject>(response.Result);
    }

    private static void Fails(PluginHostServiceResponse response, string code)
    {
        Assert.False(response.Ok);
        Assert.Null(response.Result);
        Assert.Equal(code, response.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(response.Message));
        Assert.Contains(code, PluginHostErrorCodes.All);
    }

    // ---- service shape ----------------------------------------------------------------------------------------

    [Fact]
    public void ServiceName_And_Methods_MatchTheSpec()
    {
        Assert.Equal("plantuml", PlantUmlHostService.ServiceName);
        Assert.Equal(new[] { "detect", "import", "export" }, PlantUmlHostService.Methods);
        Assert.Contains(PlantUmlHostService.ServiceName, PluginHostRequestValidator.DefaultServices);
    }

    [Fact]
    public void Ctor_RejectsNullEnvironment()
    {
        Assert.Throws<ArgumentNullException>(() => new PlantUmlHostService(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Detect")]
    [InlineData("openInDesktop")]
    [InlineData("render")]
    [InlineData("import ")]
    public void UnknownMethod_IsRefused(string? method)
    {
        Fails(Create().Invoke(method, "{}"), PluginHostErrorCodes.UnknownMethod);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("true")]
    public void NonObjectParams_AreInvalid(string json)
    {
        Fails(Create().Invoke("detect", json), PluginHostErrorCodes.InvalidParams);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"text\":}")]
    [InlineData("not json")]
    public void MalformedJson_IsInvalid(string json)
    {
        Fails(Create().Invoke("detect", json), PluginHostErrorCodes.InvalidParams);
    }

    // ---- detect -----------------------------------------------------------------------------------------------

    [Fact]
    public void Detect_SequenceDiagram()
    {
        var result = Ok(Create().Invoke("detect", Json(new { text = Sequence })));
        Assert.True(result["isPlantUml"]!.GetValue<bool>());
        Assert.Equal("sequence", result["kind"]!.GetValue<string>());
        Assert.Equal(1, result["pageCount"]!.GetValue<int>());
        Assert.True(result["hasStartTag"]!.GetValue<bool>());
        Assert.Equal(new[] { "sequence" }, result["pageKinds"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void Detect_TwoPages_ReportsKindsAndNames()
    {
        var result = Ok(Create().Invoke("detect", Json(new { text = TwoPages })));
        Assert.Equal(2, result["pageCount"]!.GetValue<int>());
        Assert.Equal(new[] { "sequence", "class" }, result["pageKinds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(2, result["pageNames"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("flowchart TD\n  A --> B\n")]
    [InlineData("<mxfile><diagram/></mxfile>")]
    [InlineData("{\"a\":1}")]
    [InlineData("hello world")]
    public void Detect_NonPlantUml_IsFalse(string text)
    {
        var result = Ok(Create().Invoke("detect", Json(new { text })));
        Assert.False(result["isPlantUml"]!.GetValue<bool>());
    }

    [Fact]
    public void Detect_MissingText_IsInvalid()
    {
        Fails(Create().Invoke("detect", "{}"), PluginHostErrorCodes.InvalidParams);
        Fails(Create().Invoke("detect", "{\"text\":5}"), PluginHostErrorCodes.InvalidParams);
        Fails(Create().Invoke("detect", "{\"text\":null}"), PluginHostErrorCodes.InvalidParams);
        Fails(Create().Invoke("detect", default(JsonElement)), PluginHostErrorCodes.InvalidParams);
    }

    [Fact]
    public void Detect_TooLargeText_IsTooLarge()
    {
        var text = "@startuml\n" + new string('x', PlantUmlHostService.MaxTextChars) + "\n@enduml";
        Fails(Create().Invoke("detect", Json(new { text })), PluginHostErrorCodes.TooLarge);
    }

    // ---- import -----------------------------------------------------------------------------------------------

    [Fact]
    public void Import_Sequence_ReturnsMermaid()
    {
        var result = Ok(Create().Invoke("import", Json(new { text = Sequence, fileName = "chat.puml" })));
        var mermaid = result["mermaid"]!.GetValue<string>();
        Assert.StartsWith("sequenceDiagram", mermaid);
        Assert.Contains("->>", mermaid);
        Assert.Equal("sequence", result["diagramType"]!.GetValue<string>());
        Assert.Equal("sequence", result["kind"]!.GetValue<string>());
        Assert.Equal(1, result["pageCount"]!.GetValue<int>());
        Assert.Equal(0, result["pageIndex"]!.GetValue<int>());
        Assert.Equal("chat.mmd", result["suggestedName"]!.GetValue<string>());
        Assert.NotNull(result["warnings"]);
        Assert.NotNull(result["warningCodes"]);
    }

    [Fact]
    public void Import_MatchesTheConverterOutput()
    {
        var result = Ok(Create().Invoke("import", Json(new { text = Sequence })));
        Assert.Equal(PlantUmlToMermaidConverter.Convert(Sequence).Mermaid, result["mermaid"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("page")]
    [InlineData("pageIndex")]
    public void Import_SecondPage_ByEitherParamName(string name)
    {
        var json = "{\"text\":" + JsonSerializer.Serialize(TwoPages) + ",\"" + name + "\":1}";
        var result = Ok(Create().Invoke("import", json));
        Assert.Equal("class", result["diagramType"]!.GetValue<string>());
        Assert.Equal(1, result["pageIndex"]!.GetValue<int>());
        Assert.StartsWith("classDiagram", result["mermaid"]!.GetValue<string>());
    }

    [Fact]
    public void Import_AllPages_IsMarkdown()
    {
        var result = Ok(Create().Invoke("import", Json(new { text = TwoPages, allPages = true, fileName = "both.puml" })));
        Assert.Equal("markdown", result["diagramType"]!.GetValue<string>());
        var mermaid = result["mermaid"]!.GetValue<string>();
        Assert.Equal(2, mermaid.Split("```mermaid").Length - 1);
        Assert.Equal("both.md", result["suggestedName"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"page\":-1}")]
    [InlineData("{\"page\":16}")]
    [InlineData("{\"page\":1.5}")]
    [InlineData("{\"page\":\"1\"}")]
    [InlineData("{\"pageIndex\":-3}")]
    [InlineData("{\"allPages\":\"yes\"}")]
    [InlineData("{\"allPages\":1}")]
    [InlineData("{\"fileName\":7}")]
    public void Import_InvalidParams(string extra)
    {
        var json = "{\"text\":" + JsonSerializer.Serialize(Sequence) + "," + extra.TrimStart('{');
        Fails(Create().Invoke("import", json), PluginHostErrorCodes.InvalidParams);
    }

    [Fact]
    public void Import_FileNameWithControlChars_OrTooLong_IsInvalid()
    {
        Fails(Create().Invoke("import", Json(new { text = Sequence, fileName = "a\u0001.puml" })), PluginHostErrorCodes.InvalidParams);
        Fails(Create().Invoke("import", Json(new { text = Sequence, fileName = new string('a', 300) + ".puml" })), PluginHostErrorCodes.InvalidParams);
    }

    [Fact]
    public void Import_PageBeyondTheFile_IsAHostError()
    {
        Fails(Create().Invoke("import", Json(new { text = Sequence, page = 3 })), PluginHostErrorCodes.HostError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("just some words")]
    public void Import_NotConvertible_IsAHostError(string text)
    {
        Fails(Create().Invoke("import", Json(new { text })), PluginHostErrorCodes.HostError);
    }

    [Fact]
    public void Import_Include_IsRefusedWithAWarning_AndNeverReadsAFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "mdd-puml-" + Guid.NewGuid().ToString("N") + ".iuml");
        var text = "@startuml\n!include " + path + "\nAlice -> Bob : hi\n@enduml\n";
        var result = Ok(Create().Invoke("import", Json(new { text })));
        Assert.Contains(PlantUmlWarningCodes.Include, result["warningCodes"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.False(File.Exists(path));
        Assert.NotEmpty(result["warnings"]!.AsArray());
    }

    [Fact]
    public void Import_Warnings_HaveLinePrefixes()
    {
        var text = "@startuml\nskinparam monochrome true\nAlice -> Bob : hi\n@enduml\n";
        var result = Ok(Create().Invoke("import", Json(new { text })));
        var warnings = result["warnings"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains(warnings, w => w.StartsWith("Line ", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w.Contains(": Line ", StringComparison.Ordinal));
        Assert.Contains(PlantUmlWarningCodes.Styling, result["warningCodes"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void Import_DoesNotTouchTheActiveDocument()
    {
        var service = Create(out var environment, "flowchart TD\nA-->B\n");
        Ok(service.Invoke("import", Json(new { text = Sequence })));
        Ok(service.Invoke("detect", Json(new { text = Sequence })));
        Assert.Equal(0, environment.Calls);
    }

    [Fact]
    public void Import_IsDeterministic()
    {
        var a = Create().Invoke("import", Json(new { text = TwoPages, allPages = true }));
        var b = Create().Invoke("import", Json(new { text = TwoPages, allPages = true }));
        Assert.Equal(a.Result!.ToJsonString(), b.Result!.ToJsonString());
    }

    // ---- export -----------------------------------------------------------------------------------------------

    [Fact]
    public void Export_NoActiveDocument_IsNotAllowed()
    {
        Fails(Create().Invoke("export", "{}"), PluginHostErrorCodes.NotAllowed);
    }

    [Fact]
    public void Export_Sequence_FromTheActiveDocument()
    {
        var service = Create(out var environment, "sequenceDiagram\n    Alice->>Bob: hello\n    Bob-->>Alice: hi\n");
        var result = Ok(service.Invoke("export", "{\"diagramIndex\":0}"));
        var content = result["content"]!.GetValue<string>();
        Assert.StartsWith("@startuml", content);
        Assert.EndsWith("@enduml\n", content);
        Assert.Contains("Alice -> Bob", content);
        Assert.Equal("sequence", result["diagramType"]!.GetValue<string>());
        Assert.Equal("sequence", result["style"]!.GetValue<string>());
        Assert.Equal(1, environment.Calls);
    }

    [Fact]
    public void Export_DefaultsToTheFirstDiagram()
    {
        var result = Ok(Create("classDiagram\n    class Car\n    Car *-- Wheel\n").Invoke("export", "{}"));
        Assert.Equal("class", result["diagramType"]!.GetValue<string>());
    }

    [Fact]
    public void Export_MarkdownDocument_PicksTheIndexedFence()
    {
        var md = "# Doc\n\n```mermaid\nsequenceDiagram\n    A->>B: x\n```\n\n```mermaid\nerDiagram\n    CUSTOMER ||--o{ ORDER : places\n```\n";
        var result = Ok(Create(md, isMarkdown: true).Invoke("export", "{\"diagramIndex\":1}"));
        Assert.Equal("er", result["diagramType"]!.GetValue<string>());
        Assert.Contains("CUSTOMER", result["content"]!.GetValue<string>());
    }

    [Fact]
    public void Export_MatchesTheConverterOutput()
    {
        const string text = "stateDiagram-v2\n    [*] --> Idle\n    Idle --> Busy : go\n    Busy --> [*]\n";
        var result = Ok(Create(text).Invoke("export", "{}"));
        Assert.Equal(MermaidToPlantUmlConverter.Convert(text, false, 0).PlantUml, result["content"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"diagramIndex\":-1}")]
    [InlineData("{\"diagramIndex\":10001}")]
    [InlineData("{\"diagramIndex\":\"0\"}")]
    [InlineData("{\"diagramIndex\":0.5}")]
    public void Export_InvalidIndex_IsInvalid(string json)
    {
        Fails(Create("sequenceDiagram\n A->>B: x\n").Invoke("export", json), PluginHostErrorCodes.InvalidParams);
    }

    [Fact]
    public void Export_MissingDiagram_IsAHostError()
    {
        Fails(Create("sequenceDiagram\n A->>B: x\n").Invoke("export", "{\"diagramIndex\":4}"), PluginHostErrorCodes.HostError);
    }

    [Fact]
    public void Export_UnsupportedType_IsAHostError()
    {
        var response = Create("pie title Pets\n    \"Dogs\" : 3\n").Invoke("export", "{}");
        Fails(response, PluginHostErrorCodes.HostError);
    }

    [Fact]
    public void Export_IgnoresASourceParam_PluginsCannotInjectText()
    {
        var service = Create("sequenceDiagram\n    Alice->>Bob: real\n");
        var result = Ok(service.Invoke("export", Json(new { diagramIndex = 0, text = "flowchart TD\nX-->Y\n", source = "flowchart TD\nX-->Y\n" })));
        Assert.Contains("real", result["content"]!.GetValue<string>());
        Assert.DoesNotContain("X", result["content"]!.GetValue<string>().Replace("@startuml", "").Replace("@enduml", ""));
    }

    [Fact]
    public void Export_TooLargeDocument_IsTooLarge()
    {
        var text = "sequenceDiagram\n" + new string('%', MermaidToPlantUmlConverter.MaxSourceChars + 1);
        Fails(Create(text).Invoke("export", "{}"), PluginHostErrorCodes.TooLarge);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("flow.puml", false, "flow.mmd")]
    [InlineData("flow.PlantUML", false, "flow.mmd")]
    [InlineData("a.b.pu", false, "a.b.mmd")]
    [InlineData("lib.iuml", true, "lib.md")]
    [InlineData("old.wsd", false, "old.mmd")]
    [InlineData("notes.txt", false, "notes.mmd")]
    [InlineData(null, false, "diagram.mmd")]
    [InlineData("", true, "diagram.md")]
    [InlineData("dir/sub/seq.puml", false, "seq.mmd")]
    [InlineData("dir\\sub\\seq.puml", false, "seq.mmd")]
    [InlineData(".puml", false, "diagram.mmd")]
    [InlineData("a:b?.puml", false, "a_b_.mmd")]
    public void SuggestImportName(string? fileName, bool allPages, string expected)
    {
        Assert.Equal(expected, PlantUmlHostService.SuggestImportName(fileName, allPages));
    }

    [Theory]
    [InlineData("x.puml", true)]
    [InlineData("X.PUML", true)]
    [InlineData("x.plantuml", true)]
    [InlineData("x.pu", true)]
    [InlineData("x.iuml", true)]
    [InlineData("x.wsd", true)]
    [InlineData("x.txt", false)]
    [InlineData("x.mmd", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsPlantUmlFileName(string? fileName, bool expected)
    {
        Assert.Equal(expected, PlantUmlHostService.IsPlantUmlFileName(fileName));
    }

    [Fact]
    public void FormatWarning_PrefixesTheLine()
    {
        Assert.Equal("Line 3: dropped.", PlantUmlHostService.FormatWarning(new PlantUmlWarning("X", 3, "dropped.")));
        Assert.Equal("dropped.", PlantUmlHostService.FormatWarning(new PlantUmlWarning("X", 0, "dropped.")));
        Assert.Equal("Line 3: dropped.", PlantUmlHostService.FormatWarning(new PlantUmlWarning("X", 3, "Line 3: dropped.")));
    }

    private static readonly string[] FuzzMethods = { "detect", "import", "export", "bogus" };

    [Property(MaxTest = 200)]
    public bool Invoke_NeverThrows_ForArbitraryParams(int methodPick, NonNull<string> text)
    {
        var service = Create("sequenceDiagram\n A->>B: x\n");
        var method = FuzzMethods[(int)((uint)methodPick % (uint)FuzzMethods.Length)];
        var viaText = service.Invoke(method, Json(new { text = text.Get, page = 0, diagramIndex = 0 }));
        var viaRaw = service.Invoke(method, text.Get);
        return (viaText.Ok || viaText.ErrorCode != null) && (viaRaw.Ok || viaRaw.ErrorCode != null);
    }
}
