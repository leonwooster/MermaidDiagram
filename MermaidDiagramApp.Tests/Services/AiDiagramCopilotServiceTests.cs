using System.Net.Http;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiDiagramCopilotServiceTests
{
    private const string Source = "graph TD\n  A-->B";
    private const string Key = "sk-test-0123456789abcdefghij";

    private sealed class ManualClock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
        public void Advance(TimeSpan by) => Ticks += by.Ticks;
    }

    private static AiProviderConfig Ollama => AiProviderDefaults.For(AiProviderKind.Ollama);
    private static AiProviderConfig OpenAi => AiProviderDefaults.For(AiProviderKind.OpenAI);

    private static AiDiagramCopilotService Svc(FakeAiProviderClient client, AiProviderConfig? config = null, bool hasKey = true, TimeProvider? clock = null, IEnumerable<string>? secrets = null) =>
        new(client, config ?? Ollama, clock, hasKey, secrets);

    private static string Fence(string code, string before = "", string after = "") => before + "\n```mermaid\n" + code + "\n```\n" + after;

    // ---- Generate ----

    [Fact]
    public async Task Generate_Success_ReturnsCodeDiffAndProvider()
    {
        var client = FakeAiProviderClient.Replying(Fence("flowchart LR\n  A-->B", "Here it is:"));
        var r = await Svc(client).GenerateDiagramAsync("login flow", "flowchart", CancellationToken.None);

        Assert.True(r.Success);
        Assert.Equal(AiCopilotMode.Generate, r.Mode);
        Assert.Equal("", r.OriginalSource);
        Assert.Equal("flowchart LR\n  A-->B", r.ProposedSource);
        Assert.Equal("Here it is:", r.Explanation);
        Assert.Equal(AiErrorKind.None, r.ErrorKind);
        Assert.Null(r.ErrorMessage);
        Assert.All(r.DiffLines, l => Assert.Equal(DiffLineKind.Added, l.Kind));
        Assert.Equal(2, r.DiffSummary!.AddedLines);
        Assert.Equal(AiProviderKind.Ollama, r.Provider);
        Assert.Equal(AiProviderDefaults.OllamaModel, r.Model);
    }

    [Fact]
    public async Task Generate_SendsSystemAndUserPrompts_WithClampedNumbers()
    {
        var client = FakeAiProviderClient.Replying(Fence("graph TD\nA"));
        var config = Ollama with { Temperature = 5, MaxOutputTokens = 99999 };
        await Svc(client, config).GenerateDiagramAsync("OAuth", "sequence", CancellationToken.None);
        var req = Assert.Single(client.Requests);
        Assert.Equal(AiPromptBuilder.BuildSystemPrompt(AiCopilotMode.Generate), req.SystemPrompt);
        Assert.Contains("sequenceDiagram", req.UserPrompt);
        Assert.Contains("OAuth", req.UserPrompt);
        Assert.Equal(1.0, req.Temperature);
        Assert.Equal(16384, req.MaxOutputTokens);
        Assert.Equal(config.Model, req.Model);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Generate_EmptyPrompt_IsInvalidConfig_NoCall(string prompt)
    {
        var client = FakeAiProviderClient.Replying("x");
        var r = await Svc(client).GenerateDiagramAsync(prompt, null, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal(AiErrorKind.InvalidConfig, r.ErrorKind);
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task Generate_PromptTooLong_IsTooLarge()
    {
        var client = FakeAiProviderClient.Replying("x");
        var r = await Svc(client).GenerateDiagramAsync(new string('p', 4001), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.TooLarge, r.ErrorKind);
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task Generate_NoDiagramInResponse_IsEmptyResult()
    {
        var r = await Svc(FakeAiProviderClient.Replying("Sorry, I can't help with that.")).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal(AiErrorKind.EmptyResult, r.ErrorKind);
        Assert.Equal("The AI response contained no Mermaid diagram", r.ErrorMessage);
        Assert.Empty(r.DiffLines);
    }

    [Fact]
    public async Task EmptySuccessText_IsEmptyResult()
    {
        var r = await Svc(FakeAiProviderClient.Replying("")).RefactorDiagramAsync(Source, "simplify", CancellationToken.None);
        Assert.Equal(AiErrorKind.EmptyResult, r.ErrorKind);
    }

    // ---- Refactor ----

    [Fact]
    public async Task Refactor_Success_DiffLinesAreCorrect()
    {
        var client = FakeAiProviderClient.Replying(Fence("graph LR\n  A-->B\n  B-->C", after: "- Switched to LR\n- Added C"));
        var r = await Svc(client).RefactorDiagramAsync(Source, "left to right", CancellationToken.None);

        Assert.True(r.Success);
        Assert.Equal(Source, r.OriginalSource);
        var expected = MarkdownDiffService.ComputeDiff(Source, r.ProposedSource, "Current", "Proposed");
        Assert.Equal(expected.Lines, r.DiffLines);
        Assert.Equal(new[] { DiffLineKind.Removed, DiffLineKind.Added, DiffLineKind.Unchanged, DiffLineKind.Added }, r.DiffLines.Select(l => l.Kind));
        Assert.Equal(2, r.DiffSummary!.AddedLines);
        Assert.Equal(1, r.DiffSummary.RemovedLines);
        Assert.Equal("- Switched to LR\n- Added C", r.Explanation);
        Assert.Contains("left to right", client.LastRequest!.UserPrompt);
        Assert.Contains("<diagram>\n" + Source + "\n</diagram>", client.LastRequest.UserPrompt);
    }

    [Theory]
    [InlineData("graph TD\n  A-->B")]
    [InlineData("graph TD   \r\n  A-->B  \r\n\r\n")]
    [InlineData("\n\ngraph TD\n  A-->B\n")]
    public async Task Refactor_SameDiagram_IsUnchanged(string returned)
    {
        var r = await Svc(FakeAiProviderClient.Replying(Fence(returned))).RefactorDiagramAsync(Source, "nothing", CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal(AiErrorKind.Unchanged, r.ErrorKind);
        Assert.Equal("The AI returned the diagram unchanged.", r.ErrorMessage);
    }

    [Fact]
    public async Task Refactor_EmptyInstruction_IsInvalidConfig()
    {
        var r = await Svc(FakeAiProviderClient.Replying("x")).RefactorDiagramAsync(Source, " ", CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, r.ErrorKind);
    }

    [Fact]
    public async Task Refactor_EmptySource_IsInvalidConfig()
    {
        var r = await Svc(FakeAiProviderClient.Replying("x")).RefactorDiagramAsync("", "x", CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, r.ErrorKind);
    }

    [Fact]
    public async Task SourceTooLarge_IsTooLarge_WithSpecMessage()
    {
        var client = FakeAiProviderClient.Replying("x");
        var r = await Svc(client).ExplainDiagramAsync("graph TD\n" + new string('a', 32_000), CancellationToken.None);
        Assert.Equal(AiErrorKind.TooLarge, r.ErrorKind);
        Assert.Equal("Diagram is too large for AI (max 32,000 characters)", r.ErrorMessage);
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task SourceAtLimit_IsAccepted()
    {
        var client = FakeAiProviderClient.Replying("## Overview\nok");
        var source = "graph TD\n" + new string('a', 32_000 - 9);
        var r = await Svc(client).ExplainDiagramAsync(source, CancellationToken.None);
        Assert.True(r.Success);
    }

    // ---- Fix ----

    [Fact]
    public async Task Fix_Success_PromptHasErrorAndLine_ExplanationIsProse()
    {
        var client = FakeAiProviderClient.Replying(Fence("graph TD\n  A-->B\n  B-->C", after: "Added the missing target."));
        var r = await Svc(client).FixSyntaxErrorAsync("graph TD\n  A-->B\n  B-->", "Parse error on line 3", 3, CancellationToken.None);
        Assert.True(r.Success);
        Assert.Equal(AiCopilotMode.FixError, r.Mode);
        Assert.Equal("Added the missing target.", r.Explanation);
        Assert.Contains("<error>Parse error on line 3</error> (line 3 of the diagram)", client.LastRequest!.UserPrompt);
        Assert.Equal(AiPromptBuilder.BuildSystemPrompt(AiCopilotMode.FixError), client.LastRequest.SystemPrompt);
    }

    [Fact]
    public async Task Fix_EmptyError_IsInvalidConfig()
    {
        var r = await Svc(FakeAiProviderClient.Replying("x")).FixSyntaxErrorAsync(Source, "", 1, CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, r.ErrorKind);
    }

    [Fact]
    public async Task Fix_LongError_IsShortened_NotRejected()
    {
        var client = FakeAiProviderClient.Replying(Fence("graph TD\n  A-->C"));
        var r = await Svc(client).FixSyntaxErrorAsync(Source, new string('e', 5000), null, CancellationToken.None);
        Assert.True(r.Success);
        Assert.DoesNotContain(new string('e', 2001), client.LastRequest!.UserPrompt);
        Assert.Contains(new string('e', 2000), client.LastRequest.UserPrompt);
    }

    [Fact]
    public async Task Fix_Hint_IsSent()
    {
        var client = FakeAiProviderClient.Replying(Fence("graph TD\n  A-->C"));
        await Svc(client).FixSyntaxErrorAsync(Source, "err", 2, "keep the colors", CancellationToken.None);
        Assert.Contains("Extra hint: keep the colors", client.LastRequest!.UserPrompt);
    }

    // ---- Explain ----

    [Fact]
    public async Task Explain_Success_HasStructuredExplanation_NoDiff()
    {
        var client = FakeAiProviderClient.Replying("## Overview\nA login.\n## Key components\n- A\n## Flow & relationships\n- A to B");
        var r = await Svc(client).ExplainDiagramAsync(Source, CancellationToken.None);
        Assert.True(r.Success);
        Assert.Equal("", r.ProposedSource);
        Assert.Empty(r.DiffLines);
        Assert.Equal("A login.", r.StructuredExplanation!.Overview);
        Assert.Equal(new[] { "A" }, r.StructuredExplanation.Components);
        Assert.StartsWith("## Overview", r.Explanation);
        Assert.Equal(AiPromptBuilder.BuildSystemPrompt(AiCopilotMode.Explain), client.LastRequest!.SystemPrompt);
    }

    [Fact]
    public async Task Explain_Focus_IsSent()
    {
        var client = FakeAiProviderClient.Replying("text");
        await Svc(client).ExplainDiagramAsync(Source, "key risks", CancellationToken.None);
        Assert.Contains("Focus on: key risks", client.LastRequest!.UserPrompt);
    }

    [Fact]
    public async Task Explain_EmptyText_IsEmptyResult()
    {
        var r = await Svc(FakeAiProviderClient.Replying("  ")).ExplainDiagramAsync(Source, CancellationToken.None);
        Assert.Equal(AiErrorKind.EmptyResult, r.ErrorKind);
    }

    // ---- Truncation ----

    [Theory]
    [InlineData("length")]
    [InlineData("max_tokens")]
    [InlineData("MAX_TOKENS")]
    public async Task LengthFinishReason_IsTruncated(string reason)
    {
        var r = await Svc(FakeAiProviderClient.Replying(Fence("graph TD\n  A-->C"), finishReason: reason)).RefactorDiagramAsync(Source, "x", CancellationToken.None);
        Assert.True(r.Success);
        Assert.True(r.WasTruncated);
        Assert.Contains("The response was cut off; review carefully.", r.Warnings);
    }

    [Fact]
    public async Task UnclosedFence_IsTruncated()
    {
        var r = await Svc(FakeAiProviderClient.Replying("```mermaid\ngraph TD\n  A-->C")).RefactorDiagramAsync(Source, "x", CancellationToken.None);
        Assert.True(r.Success);
        Assert.True(r.WasTruncated);
        Assert.Contains(AiDiagramCopilotService.TruncatedWarning, r.Warnings);
    }

    [Fact]
    public async Task StopFinishReason_IsNotTruncated()
    {
        var r = await Svc(FakeAiProviderClient.Replying(Fence("graph TD\n  A-->C"))).RefactorDiagramAsync(Source, "x", CancellationToken.None);
        Assert.False(r.WasTruncated);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public async Task ExtractorWarnings_AreForwarded()
    {
        var r = await Svc(FakeAiProviderClient.Replying(Fence("graph TD\n  A-->C") + Fence("graph TD\n  X"))).RefactorDiagramAsync(Source, "x", CancellationToken.None);
        Assert.Contains("The response had 2 diagrams; using the first", r.Warnings);
    }

    [Fact]
    public async Task SafetyWarnings_AreReported_ButResultSucceeds()
    {
        var r = await Svc(FakeAiProviderClient.Replying(Fence("graph TD\n  A-->B\n  click A call evil()"))).RefactorDiagramAsync(Source, "x", CancellationToken.None);
        Assert.True(r.Success);
        Assert.Contains("Runs a JavaScript callback when clicked (line 3)", r.SafetyWarnings);
    }

    // ---- Config / key ----

    [Fact]
    public async Task MissingKey_ForKeyedProvider_NoCall()
    {
        var client = FakeAiProviderClient.Replying("x", AiProviderKind.OpenAI);
        var r = await Svc(client, OpenAi, hasKey: false).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.MissingKey, r.ErrorKind);
        Assert.Equal("Add your OpenAI API key in AI Copilot Settings", r.ErrorMessage);
        Assert.Equal(AiProviderKind.OpenAI, r.Provider);
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task Ollama_NeverNeedsKey()
    {
        var client = FakeAiProviderClient.Replying(Fence("graph TD\nA"));
        var r = await Svc(client, Ollama, hasKey: false).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.True(r.Success);
    }

    [Fact]
    public async Task InvalidConfig_NoCall()
    {
        var client = FakeAiProviderClient.Replying("x", AiProviderKind.OpenAI);
        var config = OpenAi with { Endpoint = "http://api.example.com/v1" };
        var r = await Svc(client, config).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, r.ErrorKind);
        Assert.False(string.IsNullOrEmpty(r.ErrorMessage));
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task InputValidation_ComesBeforeConfigValidation()
    {
        var r = await Svc(FakeAiProviderClient.Replying("x"), OpenAi, hasKey: false).GenerateDiagramAsync("", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, r.ErrorKind);
        Assert.Equal(AiDiagramCopilotService.EmptyPromptMessage, r.ErrorMessage);
    }

    // ---- Provider failures ----

    [Theory]
    [InlineData(AiErrorKind.Unauthorized)]
    [InlineData(AiErrorKind.RateLimited)]
    [InlineData(AiErrorKind.ServerError)]
    [InlineData(AiErrorKind.ContentFiltered)]
    [InlineData(AiErrorKind.NotFound)]
    public async Task ProviderFailure_KindIsPassedThrough(AiErrorKind kind)
    {
        var r = await Svc(FakeAiProviderClient.Failing(kind, "provider said no", 400)).RefactorDiagramAsync(Source, "x", CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal(kind, r.ErrorKind);
        Assert.Equal("provider said no", r.ErrorMessage);
        Assert.Empty(r.DiffLines);
    }

    [Fact]
    public async Task ProviderFailure_WithoutMessage_GetsDefaultText()
    {
        var r = await Svc(FakeAiProviderClient.Failing(AiErrorKind.Unauthorized, null)).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal("The API key was rejected", r.ErrorMessage);
    }

    [Fact]
    public async Task ProviderFailure_KindNone_BecomesBadResponse()
    {
        var r = await Svc(FakeAiProviderClient.Failing(AiErrorKind.None, "odd")).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.BadResponse, r.ErrorKind);
    }

    [Fact]
    public async Task ErrorMessage_IsRedactedAgain_AtBoundary()
    {
        var client = FakeAiProviderClient.Failing(AiErrorKind.Unauthorized, "Incorrect API key provided: " + Key, 401, AiProviderKind.OpenAI);
        var r = await Svc(client, OpenAi).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.DoesNotContain(Key, r.ErrorMessage);
        Assert.DoesNotContain("0123456789abcdef", r.ErrorMessage);
        Assert.Contains("[REDACTED]", r.ErrorMessage);
    }

    [Fact]
    public async Task KnownSecret_IsRedacted_FromMessagesAndProse()
    {
        const string custom = "custom-proxy-token-XYZ123";
        var failing = FakeAiProviderClient.Failing(AiErrorKind.BadResponse, "echo " + custom);
        var r1 = await Svc(failing, secrets: new[] { custom }).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.DoesNotContain(custom, r1.ErrorMessage);

        var replying = FakeAiProviderClient.Replying(Fence("graph TD\nA", after: "your key " + custom));
        var r2 = await Svc(replying, secrets: new[] { custom }).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.DoesNotContain(custom, r2.Explanation);
    }

    [Fact]
    public async Task ClientThrowsHttpRequestException_IsNetwork_NoThrow()
    {
        var client = new FakeAiProviderClient { Throw = new HttpRequestException("socket " + Key) };
        var r = await Svc(client).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.Network, r.ErrorKind);
        Assert.DoesNotContain(Key, r.ErrorMessage);
    }

    [Fact]
    public async Task ClientThrowsUnexpected_IsBadResponse_NoThrow_NoRawMessage()
    {
        var client = new FakeAiProviderClient { Throw = new InvalidOperationException("internal detail " + Key) };
        var r = await Svc(client).ExplainDiagramAsync(Source, CancellationToken.None);
        Assert.Equal(AiErrorKind.BadResponse, r.ErrorKind);
        Assert.DoesNotContain("internal detail", r.ErrorMessage);
    }

    [Fact]
    public async Task ClientReturnsNull_IsBadResponse()
    {
        var client = new FakeAiProviderClient { Responder = _ => null! };
        var r = await Svc(client).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.BadResponse, r.ErrorKind);
    }

    // ---- Cancellation / timeout ----

    [Fact]
    public async Task AlreadyCancelled_IsCancelled_NoCall()
    {
        var client = FakeAiProviderClient.Replying("x");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = await Svc(client).GenerateDiagramAsync("x", null, cts.Token);
        Assert.Equal(AiErrorKind.Cancelled, r.ErrorKind);
        Assert.Equal(0, client.CallCount);
    }

    [Fact]
    public async Task CancelDuringCall_IsCancelled()
    {
        var client = new FakeAiProviderClient { WaitForCancellation = true };
        using var cts = new CancellationTokenSource();
        var task = Svc(client).RefactorDiagramAsync(Source, "x", cts.Token);
        cts.Cancel();
        var r = await task;
        Assert.Equal(AiErrorKind.Cancelled, r.ErrorKind);
        Assert.False(r.Success);
    }

    [Fact]
    public async Task OperationCanceled_WithoutUserCancel_IsTimeout()
    {
        var client = new FakeAiProviderClient { Throw = new TaskCanceledException("timeout") };
        var r = await Svc(client).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.Timeout, r.ErrorKind);
    }

    [Fact]
    public async Task ProviderTimeoutKind_IsPassedThrough()
    {
        var r = await Svc(FakeAiProviderClient.Failing(AiErrorKind.Timeout, null)).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(AiErrorKind.Timeout, r.ErrorKind);
        Assert.Equal(AiDiagramCopilotService.TimeoutMessage, r.ErrorMessage);
    }

    // ---- Elapsed / model ----

    [Fact]
    public async Task Elapsed_ComesFromClock()
    {
        var clock = new ManualClock();
        var client = new FakeAiProviderClient
        {
            Responder = req =>
            {
                clock.Advance(TimeSpan.FromSeconds(3.2));
                return new AiCompletionResponse(true, Fence("graph TD\nA"), req.Model, AiErrorKind.None, null, 200);
            },
        };
        var r = await Svc(client, clock: clock).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(3.2), r.Elapsed);
    }

    [Fact]
    public async Task Model_IsEchoedFromResponse_OrConfig()
    {
        var client = FakeAiProviderClient.Replying(Fence("graph TD\nA"), AiProviderKind.Anthropic);
        client.ResponseModel = "claude-sonnet-5-5-20270101";
        var config = AiProviderDefaults.For(AiProviderKind.Anthropic);
        var r = await Svc(client, config).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal("claude-sonnet-5-5-20270101", r.Model);
        Assert.Equal(AiProviderKind.Anthropic, r.Provider);

        var failed = await Svc(client, config, hasKey: false).GenerateDiagramAsync("x", null, CancellationToken.None);
        Assert.Equal(config.Model, failed.Model);
    }

    [Fact]
    public void NormalizeForCompare_IgnoresLineEndingsAndTrailingWhitespace()
    {
        Assert.Equal(AiDiagramCopilotService.NormalizeForCompare("a  \r\nb\t\r\n\r\n"), AiDiagramCopilotService.NormalizeForCompare("a\nb"));
        Assert.NotEqual(AiDiagramCopilotService.NormalizeForCompare("  a"), AiDiagramCopilotService.NormalizeForCompare("a"));
    }

    [Fact]
    public void Constants_MatchSpec()
    {
        Assert.Equal(32_000, AiDiagramCopilotService.MaxSourceChars);
        Assert.Equal(4_000, AiDiagramCopilotService.MaxPromptChars);
        Assert.Equal(2_000, AiDiagramCopilotService.MaxErrorChars);
    }
}
