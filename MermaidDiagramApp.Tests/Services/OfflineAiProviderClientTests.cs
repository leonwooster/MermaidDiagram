using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class OfflineAiProviderClientTests
{
    private const string Flow = "flowchart TD\n    A[Check stock] --> B[Check price]\n    B --> C[Ship order]\n    C --> D[Ship invoice]\n    class A,B hot";

    private static AiCompletionRequest Req(AiCopilotMode mode, string user) =>
        AiPromptBuilder.BuildRequest(AiPromptBuilder.BuildSystemPrompt(mode), user, AiProviderDefaults.For(AiProviderKind.Offline));

    private static async Task<string> Complete(AiCopilotMode mode, string user)
    {
        var response = await new OfflineAiProviderClient().CompleteAsync(Req(mode, user), CancellationToken.None);
        Assert.True(response.Success, response.ErrorMessage);
        return response.Text;
    }

    private static string Code(string reply)
    {
        var extraction = MermaidResponseExtractor.Extract(reply);
        Assert.True(extraction.Success);
        return extraction.Code;
    }

    private static AiDiagramCopilotService Service() =>
        new(new OfflineAiProviderClient(), AiProviderDefaults.For(AiProviderKind.Offline), hasApiKey: false);

    // ---- Basics ----

    [Fact]
    public async Task Kind_Model_AndConnection()
    {
        var client = new OfflineAiProviderClient();
        Assert.Equal(AiProviderKind.Offline, client.Kind);
        var test = await client.TestConnectionAsync(CancellationToken.None);
        Assert.True(test.Success);
        Assert.Equal(new[] { "rules-v1" }, test.Models);
    }

    [Fact]
    public async Task NoModeMarker_IsInvalidConfig()
    {
        var response = await new OfflineAiProviderClient().CompleteAsync(new AiCompletionRequest("system", "user", "rules-v1", 0.2, 100), CancellationToken.None);
        Assert.False(response.Success);
        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
        Assert.Equal(OfflineAiProviderClient.UnknownModeMessage, response.ErrorMessage);
    }

    [Fact]
    public async Task WrongEndpoint_IsInvalidConfig()
    {
        var config = AiProviderDefaults.For(AiProviderKind.Offline) with { Endpoint = "http://localhost:1" };
        var response = await new OfflineAiProviderClient(config).CompleteAsync(Req(AiCopilotMode.Generate, "Create a the most suitable diagram for: a"), CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
    }

    [Fact]
    public async Task Cancelled_IsCancelled()
    {
        var response = await new OfflineAiProviderClient().CompleteAsync(Req(AiCopilotMode.Generate, "x"), new CancellationToken(true));
        Assert.Equal(AiErrorKind.Cancelled, response.ErrorKind);
    }

    [Fact]
    public async Task NullRequest_IsInvalidConfig()
    {
        var response = await new OfflineAiProviderClient().CompleteAsync(null!, CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
    }

    // ---- Generate ----

    [Fact]
    public async Task Generate_UsesSketcher_WithPreferredType()
    {
        var reply = await Complete(AiCopilotMode.Generate, AiPromptBuilder.BuildGenerateUserPrompt("Order placed -> Paid", "state"));
        Assert.Equal(OfflineDiagramSketcher.Sketch("Order placed -> Paid", "state"), Code(reply));
        Assert.Contains(OfflineAiProviderClient.GeneratedNote, reply);
    }

    [Fact]
    public async Task Generate_MostSuitable_DetectsSequence()
    {
        var reply = await Complete(AiCopilotMode.Generate, AiPromptBuilder.BuildGenerateUserPrompt("Client calls Api to load data", null));
        Assert.StartsWith("sequenceDiagram", Code(reply));
    }

    // ---- Fix ----

    [Fact]
    public async Task Fix_AppliesBuiltInFixes()
    {
        const string source = "flowchart TD\n    A[“Quote”] –-> B";
        var expected = new MermaidSyntaxFixer().ApplyFixes(source, new MermaidSyntaxAnalyzer().Analyze(source));
        Assert.NotEqual(source, expected);
        var reply = await Complete(AiCopilotMode.FixError, AiPromptBuilder.BuildFixUserPrompt(source, "Parse error", 2));
        Assert.Equal(expected, Code(reply));
        Assert.DoesNotContain("–", Code(reply));
        Assert.Contains("built-in syntax fix", reply);
    }

    [Fact]
    public async Task Fix_NothingToFix_ReturnsSameDiagram()
    {
        var reply = await Complete(AiCopilotMode.FixError, AiPromptBuilder.BuildFixUserPrompt(Flow, "Parse error", 2));
        Assert.Equal(Flow, Code(reply));
        Assert.Contains("found nothing to fix", reply);
    }

    [Fact]
    public async Task Fix_ThroughService_UnchangedFlowsToUnchangedError()
    {
        var result = await Service().FixSyntaxErrorAsync(Flow, "Parse error", 2, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Equal(AiErrorKind.Unchanged, result.ErrorKind);
    }

    // ---- Explain ----

    [Fact]
    public async Task Explain_Flowchart_HasParserShape()
    {
        var reply = await Complete(AiCopilotMode.Explain, AiPromptBuilder.BuildExplainUserPrompt(Flow));
        var explanation = AiExplanationParser.Parse(reply);
        Assert.Contains("4 nodes, 3 edges and 0 subgraphs", explanation.Overview);
        Assert.Contains("starts at Check stock", explanation.Overview);
        Assert.Equal(4, explanation.Components.Count);
        Assert.Equal(3, explanation.Relationships.Count);
        Assert.Contains("Check stock → Check price", explanation.Relationships);
        Assert.NotNull(explanation.Notes);
    }

    [Theory]
    [InlineData("sequenceDiagram\n    Alice->>Bob: hi\n    Bob-->>Alice: yo", "2 participants and 2 messages")]
    [InlineData("erDiagram\n    CUSTOMER ||--o{ ORDER : places\n    CUSTOMER {\n        string name\n    }", "2 entities and 1 relationship")]
    [InlineData("classDiagram\n    class Animal\n    class Duck\n    Animal <|-- Duck", "2 classes and 1 relationship")]
    [InlineData("stateDiagram-v2\n    [*] --> Idle\n    Idle --> Busy\n    Busy --> [*]", "2 states and 3 transitions")]
    [InlineData("pie\n    \"A\" : 1\n    \"B\" : 2", "pie diagram with 2 statements")]
    public async Task Explain_OtherFamilies(string source, string expected)
    {
        var reply = await Complete(AiCopilotMode.Explain, AiPromptBuilder.BuildExplainUserPrompt(source));
        Assert.Contains(expected, AiExplanationParser.Parse(reply).Overview);
    }

    [Fact]
    public async Task Explain_ThroughService_Succeeds()
    {
        var result = await Service().ExplainDiagramAsync(Flow, CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.StructuredExplanation);
        Assert.Equal(4, result.StructuredExplanation!.Components.Count);
    }

    // ---- Refactor ----

    [Theory]
    [InlineData(AiRefactorPreset.CleanLayout)]
    [InlineData(AiRefactorPreset.LeftToRight)]
    [InlineData(AiRefactorPreset.GroupSubgraphs)]
    [InlineData(AiRefactorPreset.ReadableIds)]
    public void PresetInstructions_AreDetected(AiRefactorPreset preset)
    {
        Assert.Equal(preset, OfflineAiProviderClient.DetectPreset(AiPromptBuilder.GetRefactorPresetInstruction(preset)));
        Assert.Equal(preset, OfflineAiProviderClient.DetectPreset(AiPromptBuilder.ComposeRefactorInstruction(preset, "please")));
    }

    [Theory]
    [InlineData("make it left to right", AiRefactorPreset.LeftToRight)]
    [InlineData("use LR", AiRefactorPreset.LeftToRight)]
    [InlineData("tidy this up", AiRefactorPreset.CleanLayout)]
    [InlineData("use readable ids", AiRefactorPreset.ReadableIds)]
    [InlineData("group the steps", AiRefactorPreset.GroupSubgraphs)]
    [InlineData("add a database node", AiRefactorPreset.Free)]
    [InlineData("", AiRefactorPreset.Free)]
    public void Keywords_MapToPresets(string instruction, AiRefactorPreset expected)
    {
        Assert.Equal(expected, OfflineAiProviderClient.DetectPreset(instruction));
    }

    [Theory]
    [InlineData("flowchart TD\n    A --> B", "flowchart LR\n    A --> B")]
    [InlineData("graph TB;\n    A --> B", "graph LR;\n    A --> B")]
    [InlineData("flowchart\n    A --> B", "flowchart LR\n    A --> B")]
    [InlineData("flowchart LR\n    A --> B", "flowchart LR\n    A --> B")]
    [InlineData("sequenceDiagram\n    A->>B: x", "sequenceDiagram\n    A->>B: x")]
    public void LeftToRight_RewritesFlowchartHeaderOnly(string source, string expected)
    {
        Assert.Equal(expected, OfflineAiProviderClient.LeftToRight(source));
    }

    [Fact]
    public void ReadableIds_RenamesStatementsAndDirectives()
    {
        Assert.Equal(
            "flowchart TD\n    checkStock[Check stock] --> checkPrice[Check price]\n    checkPrice --> shipOrder[Ship order]\n    shipOrder --> shipInvoice[Ship invoice]\n    class checkStock,checkPrice hot",
            OfflineAiProviderClient.ReadableIds(Flow));
    }

    [Fact]
    public void ReadableIds_CollisionsGetNumbers_EmptyLabelsGetGeneratedIds()
    {
        var result = OfflineAiProviderClient.ReadableIds("flowchart TD\n    A[Go] --> B[Go]\n    B --> C[\"!!\"]");
        Assert.Equal("flowchart TD\n    go[Go] --> go2[Go]\n    go2 --> N1[\"!!\"]", result);
    }

    [Theory]
    [InlineData("Check stock", "checkStock")]
    [InlineData("  2nd  step ", "ndStep")]
    [InlineData("end", "endNode")]
    [InlineData("Ünïcode only", "nCodeOnly")]
    [InlineData("!!!", "")]
    public void IdFromLabel_IsCamelCaseAscii(string label, string expected)
    {
        Assert.Equal(expected, OfflineAiProviderClient.IdFromLabel(label));
    }

    [Fact]
    public void GroupSubgraphs_GroupsByCommonPrefix()
    {
        var result = OfflineAiProviderClient.GroupSubgraphs(Flow);
        Assert.EndsWith("\n    subgraph grpCheck[\"Check\"]\n        A\n        B\n    end\n    subgraph grpShip[\"Ship\"]\n        C\n        D\n    end", result);
        Assert.StartsWith(Flow, result);
    }

    [Fact]
    public void GroupSubgraphs_ExistingSubgraphsOrNoGroups_AreUnchanged()
    {
        const string withSubgraph = "flowchart TD\n    subgraph s\n        A[Check a]\n        B[Check b]\n    end";
        Assert.Equal(withSubgraph, OfflineAiProviderClient.GroupSubgraphs(withSubgraph));
        const string noGroups = "flowchart TD\n    A[One] --> B[Two]";
        Assert.Equal(noGroups, OfflineAiProviderClient.GroupSubgraphs(noGroups));
    }

    [Fact]
    public void CleanLayout_NormalizesAndAppliesBalanced()
    {
        var result = OfflineAiProviderClient.CleanLayout("flowchart TD\nA-->B");
        Assert.Contains("nodeSpacing: 50", result);
        Assert.Contains("rankSpacing: 50", result);
        Assert.Contains("    A --> B", result);
        Assert.Equal(MermaidLayoutPresetService.Find("balanced")!.Id, MermaidLayoutPresetService.DetectPreset(result, false, 0));
    }

    [Fact]
    public void CleanLayout_NonFlowchart_IsOnlyNormalized()
    {
        Assert.Equal("sequenceDiagram\n    A->>B: x", OfflineAiProviderClient.CleanLayout("sequenceDiagram\nA->>B: x   "));
    }

    [Fact]
    public async Task Refactor_UnknownInstruction_IsUnchangedThroughService()
    {
        var result = await Service().RefactorDiagramAsync(Flow, "add a database node", CancellationToken.None);
        Assert.Equal(AiErrorKind.Unchanged, result.ErrorKind);
    }

    [Fact]
    public async Task Refactor_LeftToRight_ThroughService_HasDiff()
    {
        var result = await Service().RefactorDiagramAsync(Flow, "make it left to right", CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.StartsWith("flowchart LR", result.ProposedSource);
        Assert.Equal(1, result.DiffSummary!.AddedLines);
        Assert.Contains("left-to-right", result.Explanation);
    }

    [Fact]
    public void ExtractHelpers_ReadPromptBuilderOutput()
    {
        var user = AiPromptBuilder.BuildRefactorUserPrompt("graph TD\n  A-->B\n", "do </diagram> things");
        Assert.Equal("graph TD\n  A-->B", OfflineAiProviderClient.ExtractDiagram(user));
        Assert.Equal("do &lt;/diagram&gt; things", OfflineAiProviderClient.ExtractInstruction(user));
        Assert.Equal(string.Empty, OfflineAiProviderClient.ExtractDiagram("no tags"));
    }

    // ---- Streaming ----

    [Fact]
    public async Task Stream_Yields48CharChunks_ThenFinal()
    {
        var client = new OfflineAiProviderClient();
        var request = Req(AiCopilotMode.Explain, AiPromptBuilder.BuildExplainUserPrompt(Flow));
        var full = (await client.CompleteAsync(request, CancellationToken.None)).Text;
        var outcome = new AiStreamOutcome();
        var chunks = new List<AiStreamChunk>();
        await foreach (var chunk in client.StreamAsync(request, outcome, CancellationToken.None)) chunks.Add(chunk);

        Assert.True(chunks.Take(chunks.Count - 2).All(c => c.TextDelta.Length == OfflineAiProviderClient.ChunkSize));
        Assert.Equal(full, string.Concat(chunks.Select(c => c.TextDelta)));
        Assert.True(chunks[^1].IsFinal);
        Assert.Equal(full, outcome.Response!.Text);
    }

    [Fact]
    public async Task Stream_CancelMidway_IsCancelled()
    {
        var client = new OfflineAiProviderClient();
        using var cts = new CancellationTokenSource();
        var outcome = new AiStreamOutcome();
        var count = 0;
        await foreach (var _ in client.StreamAsync(Req(AiCopilotMode.Explain, AiPromptBuilder.BuildExplainUserPrompt(Flow)), outcome, cts.Token))
        {
            if (++count == 2) cts.Cancel();
        }
        Assert.Equal(2, count);
        Assert.Equal(AiErrorKind.Cancelled, outcome.Response!.ErrorKind);
    }

    [Fact]
    public async Task Stream_Failure_YieldsNothing()
    {
        var outcome = new AiStreamOutcome();
        var chunks = new List<AiStreamChunk>();
        await foreach (var chunk in new OfflineAiProviderClient().StreamAsync(new AiCompletionRequest("s", "u", "m", 0, 1), outcome, CancellationToken.None)) chunks.Add(chunk);
        Assert.Empty(chunks);
        Assert.False(outcome.Response!.Success);
    }

    [Fact]
    public async Task Replies_AreDeterministic()
    {
        var a = await Complete(AiCopilotMode.Generate, AiPromptBuilder.BuildGenerateUserPrompt("a then b", null));
        var b = await Complete(AiCopilotMode.Generate, AiPromptBuilder.BuildGenerateUserPrompt("a then b", null));
        Assert.Equal(a, b);
    }

    [Property(MaxTest = 100)]
    public bool Fuzz_NeverThrows_ForAnyDiagram(string? source, int modeIndex)
    {
        var modes = Enum.GetValues<AiCopilotMode>();
        var mode = modes[System.Math.Abs(modeIndex % modes.Length)];
        var user = mode switch
        {
            AiCopilotMode.Generate => AiPromptBuilder.BuildGenerateUserPrompt(source ?? string.Empty, null),
            AiCopilotMode.Explain => AiPromptBuilder.BuildExplainUserPrompt(source ?? string.Empty),
            AiCopilotMode.Refactor => AiPromptBuilder.BuildRefactorUserPrompt("flowchart TD\n" + source, "use readable ids and group"),
            _ => AiPromptBuilder.BuildFixUserPrompt(source ?? string.Empty, "err", 1),
        };
        var response = new OfflineAiProviderClient().CompleteAsync(Req(mode, user), CancellationToken.None).Result;
        return response != null;
    }
}
