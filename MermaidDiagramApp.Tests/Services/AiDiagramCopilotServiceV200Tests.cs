using System.Runtime.CompilerServices;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiDiagramCopilotServiceV200Tests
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

    /// <summary>Scripted streaming client: yields <see cref="Chunks"/>, advancing the clock per chunk.</summary>
    private sealed class FakeStreamingClient : IAiStreamingProviderClient
    {
        public FakeStreamingClient(params string[] chunks) => Chunks = chunks.ToList();

        public AiProviderKind Kind { get; init; } = AiProviderKind.Ollama;
        public List<string> Chunks { get; }
        public ManualClock? Clock { get; init; }
        public TimeSpan PerChunk { get; init; } = TimeSpan.FromMilliseconds(30);
        public int StreamCalls { get; private set; }
        public int CompleteCalls { get; private set; }
        public AiCompletionRequest? LastRequest { get; private set; }
        public Func<string, AiCompletionResponse?>? Outcome { get; init; }
        public Action<int>? AfterChunk { get; init; }
        public Exception? ThrowAfterFirst { get; init; }
        public string? FinishReason { get; init; } = "stop";

        public Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct)
        {
            CompleteCalls++;
            LastRequest = request;
            return Task.FromResult(new AiCompletionResponse(true, string.Concat(Chunks), request.Model, AiErrorKind.None, null, 200) { FinishReason = FinishReason });
        }

        public Task<AiConnectionTestResult> TestConnectionAsync(CancellationToken ct) =>
            Task.FromResult(new AiConnectionTestResult(true, "ok", Array.Empty<string>()));

        public async IAsyncEnumerable<AiStreamChunk> StreamAsync(AiCompletionRequest request, AiStreamOutcome outcome, [EnumeratorCancellation] CancellationToken ct)
        {
            StreamCalls++;
            LastRequest = request;
            var text = string.Empty;
            for (var i = 0; i < Chunks.Count; i++)
            {
                if (i == 1 && ThrowAfterFirst != null) throw ThrowAfterFirst;
                if (ct.IsCancellationRequested)
                {
                    outcome.Response = new AiCompletionResponse(false, string.Empty, request.Model, AiErrorKind.Cancelled, "cancelled", null);
                    yield break;
                }
                Clock?.Advance(PerChunk);
                text += Chunks[i];
                yield return new AiStreamChunk(Chunks[i], false);
                AfterChunk?.Invoke(i);
            }
            await Task.CompletedTask;
            outcome.Response = Outcome != null
                ? Outcome(text)
                : new AiCompletionResponse(true, text, request.Model, AiErrorKind.None, null, 200) { FinishReason = FinishReason };
            yield return new AiStreamChunk(string.Empty, true, FinishReason);
        }
    }

    private sealed class ListProgress : IProgress<AiStreamProgress>
    {
        public List<AiStreamProgress> Reports { get; } = new();
        public Action<AiStreamProgress>? OnReport { get; init; }
        public void Report(AiStreamProgress value)
        {
            Reports.Add(value);
            OnReport?.Invoke(value);
        }
    }

    private static AiProviderConfig Ollama => AiProviderDefaults.For(AiProviderKind.Ollama);

    private static AiDiagramCopilotService Svc(IAiProviderClient client, AiProviderConfig? config = null, TimeProvider? clock = null, bool hasKey = true, IEnumerable<string>? secrets = null) =>
        new(client, config ?? Ollama, clock, hasKey, secrets);

    private static string[] FencedChunks(string code, int size = 7)
    {
        var text = "Here:\n```mermaid\n" + code + "\n```\nDone.";
        return Enumerable.Range(0, (text.Length + size - 1) / size).Select(i => text.Substring(i * size, System.Math.Min(size, text.Length - i * size))).ToArray();
    }

    private static AiCopilotRequest Generate(string prompt = "login flow") => new(AiCopilotMode.Generate, null, prompt);

    // ---- Streaming vs fallback ----

    [Fact]
    public async Task Run_StreamingClient_Streams_AndRunsPipeline()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B"));
        var result = await Svc(client).RunAsync(Generate(), null, CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, client.StreamCalls);
        Assert.Equal(0, client.CompleteCalls);
        Assert.Equal("flowchart LR\n  A-->B", result.ProposedSource);
        Assert.Equal(2, result.DiffSummary!.AddedLines);
        Assert.Contains("Here:", result.Explanation);
        Assert.Contains("Done.", result.Explanation);
    }

    [Fact]
    public async Task Run_SettingOff_UsesCompleteAsync()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B"));
        var service = Svc(client);
        service.StreamResponses = false;
        var progress = new ListProgress();
        var result = await service.RunAsync(Generate(), progress, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(0, client.StreamCalls);
        Assert.Equal(1, client.CompleteCalls);
        Assert.Empty(progress.Reports);
    }

    [Fact]
    public async Task Run_NonStreamingClient_FallsBackToCompleteAsync()
    {
        var client = FakeAiProviderClient.Replying("```mermaid\nflowchart TD\n  X-->Y\n```");
        var result = await Svc(client).RunAsync(Generate(), new ListProgress(), CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal(1, client.CallCount);
        Assert.Equal("flowchart TD\n  X-->Y", result.ProposedSource);
    }

    [Fact]
    public async Task ExistingMethods_StillBuffer_EvenWithStreamingClient()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B"));
        await Svc(client).GenerateDiagramAsync("x", null, CancellationToken.None);
        await Svc(client).RefactorDiagramAsync(Source, "rename", CancellationToken.None);
        Assert.Equal(0, client.StreamCalls);
        Assert.Equal(2, client.CompleteCalls);
    }

    // ---- Progress ----

    [Fact]
    public async Task Progress_IsThrottledTo100ms_AndAccumulates()
    {
        var clock = new ManualClock();
        var chunks = Enumerable.Range(0, 20).Select(i => ((char)('a' + i)).ToString()).ToArray();
        var client = new FakeStreamingClient(chunks) { Clock = clock, PerChunk = TimeSpan.FromMilliseconds(30) };
        var progress = new ListProgress();
        await Svc(client, clock: clock).RunAsync(Generate(), progress, CancellationToken.None);

        Assert.InRange(progress.Reports.Count, 4, 7);
        for (var i = 1; i < progress.Reports.Count; i++)
        {
            Assert.True(progress.Reports[i].Elapsed - progress.Reports[i - 1].Elapsed >= AiDiagramCopilotService.ProgressInterval);
            Assert.StartsWith(progress.Reports[i - 1].AccumulatedText, progress.Reports[i].AccumulatedText);
        }
        Assert.All(progress.Reports, r => Assert.Equal(r.AccumulatedText.Length, r.CharCount));
        Assert.Equal("a", progress.Reports[0].AccumulatedText);
    }

    [Fact]
    public async Task Progress_RedactsKnownSecrets()
    {
        var progress = new ListProgress();
        var clock = new ManualClock();
        var streaming = new FakeStreamingClient("leaked ", Key, " here") { Clock = clock, PerChunk = TimeSpan.FromMilliseconds(200) };
        await Svc(streaming, clock: clock, secrets: new[] { Key }).RunAsync(Generate(), progress, CancellationToken.None);
        Assert.NotEmpty(progress.Reports);
        Assert.All(progress.Reports, r => Assert.DoesNotContain(Key, r.AccumulatedText));
        Assert.Equal(1, streaming.StreamCalls);
    }

    [Fact]
    public async Task Progress_HandlerThrowing_DoesNotBreakTheRun()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B"));
        var progress = new ListProgress { OnReport = _ => throw new InvalidOperationException("ui gone") };
        var result = await Svc(client).RunAsync(Generate(), progress, CancellationToken.None);
        Assert.True(result.Success);
    }

    // ---- Cancel and failures ----

    [Fact]
    public async Task Cancel_MidStream_IsCancelled_AndPartialDiscarded()
    {
        using var cts = new CancellationTokenSource();
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B")) { AfterChunk = i => { if (i == 2) cts.Cancel(); } };
        var progress = new ListProgress();
        var result = await Svc(client).RunAsync(Generate(), progress, cts.Token);

        Assert.False(result.Success);
        Assert.Equal(AiErrorKind.Cancelled, result.ErrorKind);
        Assert.Equal(string.Empty, result.ProposedSource);
        Assert.Empty(result.DiffLines);
        Assert.Equal(AiDiagramCopilotService.CancelledMessage, result.ErrorMessage);
    }

    [Fact]
    public async Task Cancel_ClientThrowsOperationCanceled_IsCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var client = new FakeStreamingClient("a", "b") { ThrowAfterFirst = new OperationCanceledException() };
        var result = await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, Source, "x"), null, cts.Token);
        Assert.Equal(AiErrorKind.Cancelled, result.ErrorKind);
        Assert.Equal(Source, result.OriginalSource);
    }

    [Fact]
    public async Task ClientThrowsHttpRequestException_IsNetwork()
    {
        var client = new FakeStreamingClient("a", "b") { ThrowAfterFirst = new HttpRequestException("down") };
        var result = await Svc(client).RunAsync(Generate(), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.Network, result.ErrorKind);
    }

    [Fact]
    public async Task StreamFailureOutcome_IsReported_AndRedacted()
    {
        var client = new FakeStreamingClient("partial") { Outcome = _ => new AiCompletionResponse(false, string.Empty, "m", AiErrorKind.RateLimited, "Rate limit for " + Key, 429) };
        var result = await Svc(client, secrets: new[] { Key }).RunAsync(Generate(), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.RateLimited, result.ErrorKind);
        Assert.DoesNotContain(Key, result.ErrorMessage);
        Assert.Equal(string.Empty, result.ProposedSource);
    }

    [Fact]
    public async Task TooLargeOutcome_SetsWasTruncated()
    {
        var client = new FakeStreamingClient("x") { Outcome = _ => new AiCompletionResponse(false, string.Empty, "m", AiErrorKind.TooLarge, "too big", null) { WasTruncated = true } };
        var result = await Svc(client).RunAsync(Generate(), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.TooLarge, result.ErrorKind);
        Assert.True(result.WasTruncated);
    }

    [Fact]
    public async Task MissingOutcome_UsesStreamedText()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B")) { Outcome = _ => null };
        var result = await Svc(client).RunAsync(Generate(), null, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal("flowchart LR\n  A-->B", result.ProposedSource);
    }

    [Fact]
    public async Task LengthFinish_FromStream_MarksTruncated()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B")) { FinishReason = "length" };
        var result = await Svc(client).RunAsync(Generate(), null, CancellationToken.None);
        Assert.True(result.WasTruncated);
        Assert.Contains(AiDiagramCopilotService.TruncatedWarning, result.Warnings);
    }

    // ---- Pipeline ----

    [Fact]
    public async Task Refactor_UnchangedOutput_IsUnchanged()
    {
        var client = new FakeStreamingClient(FencedChunks(Source));
        var result = await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, Source, "rename"), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.Unchanged, result.ErrorKind);
    }

    [Fact]
    public async Task Output_IsSafetyScanned()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart TD\n  A-->B\n  click A \"javascript:alert(1)\""));
        var result = await Svc(client).RunAsync(Generate(), null, CancellationToken.None);
        Assert.True(result.Success);
        Assert.NotEmpty(result.SafetyWarnings);
    }

    [Fact]
    public async Task NoMermaidInStream_IsEmptyResult()
    {
        var client = new FakeStreamingClient("Sorry, ", "I can't.");
        var result = await Svc(client).RunAsync(Generate(), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.EmptyResult, result.ErrorKind);
    }

    [Fact]
    public async Task Explain_Streamed_IsParsed()
    {
        var client = new FakeStreamingClient("## Overview\nA to B.\n\n", "## Key components\n- **A** — start\n");
        var result = await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Explain, Source, null), null, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal("A to B.", result.StructuredExplanation!.Overview);
        Assert.Single(result.StructuredExplanation.Components);
    }

    [Fact]
    public async Task SystemPrompt_CarriesModeMarker()
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->C"));
        await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.FixError, Source, null) { Error = "Parse error", ErrorLine = 2 }, null, CancellationToken.None);
        Assert.EndsWith("[mdd-mode:fix]", client.LastRequest!.SystemPrompt);
        Assert.Contains("(line 2 of the diagram)", client.LastRequest.UserPrompt);
    }

    // ---- Request validation and composition ----

    [Fact]
    public async Task NullRequest_IsInvalidConfig()
    {
        var result = await Svc(new FakeStreamingClient()).RunAsync(null!, null, CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Equal(AiDiagramCopilotService.EmptyRequestMessage, result.ErrorMessage);
    }

    [Theory]
    [InlineData("", AiErrorKind.InvalidConfig)]
    [InlineData(null, AiErrorKind.InvalidConfig)]
    public async Task Generate_EmptyPrompt_IsRejectedWithoutCall(string? prompt, AiErrorKind kind)
    {
        var client = new FakeStreamingClient("x");
        var result = await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Generate, null, prompt), null, CancellationToken.None);
        Assert.Equal(kind, result.ErrorKind);
        Assert.Equal(0, client.StreamCalls + client.CompleteCalls);
    }

    [Fact]
    public async Task Generate_TooLongPrompt_IsTooLarge()
    {
        var result = await Svc(new FakeStreamingClient("x")).RunAsync(Generate(new string('p', AiDiagramCopilotService.MaxPromptChars + 1)), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.TooLarge, result.ErrorKind);
    }

    [Fact]
    public async Task Generate_PreferredType_ReachesPrompt()
    {
        var client = new FakeStreamingClient(FencedChunks("sequenceDiagram\n  A->>B: x"));
        await Svc(client).RunAsync(Generate() with { PreferredDiagramType = "sequence" }, null, CancellationToken.None);
        Assert.Contains("sequenceDiagram", client.LastRequest!.UserPrompt);
    }

    [Fact]
    public async Task Refactor_Preset_ComposesInstruction_WithoutPrompt()
    {
        var client = new FakeStreamingClient(FencedChunks("graph LR\n  A-->B"));
        var result = await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, Source, null) { Preset = AiRefactorPreset.LeftToRight }, null, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Contains(AiPromptBuilder.LeftToRightInstruction, client.LastRequest!.UserPrompt);
    }

    [Fact]
    public async Task Refactor_PresetPlusPrompt_AppendsUserText()
    {
        var client = new FakeStreamingClient(FencedChunks("graph LR\n  A-->B"));
        await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, Source, "keep colors") { Preset = AiRefactorPreset.ReadableIds }, null, CancellationToken.None);
        Assert.Contains(AiPromptBuilder.ReadableIdsInstruction + " Also: keep colors", client.LastRequest!.UserPrompt);
    }

    [Fact]
    public async Task Refactor_CleanLayout_SendsNormalizedSource_DiffsAgainstOriginal()
    {
        const string messy = "graph TD\nA-->B;B-->C";
        var client = new FakeStreamingClient(FencedChunks("graph TD\n    A --> B\n    B --> C\n    C --> D"));
        var result = await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, messy, null) { Preset = AiRefactorPreset.CleanLayout }, null, CancellationToken.None);
        Assert.Contains("<diagram>\ngraph TD\n    A --> B\n    B --> C\n</diagram>", client.LastRequest!.UserPrompt);
        Assert.Contains(AiPromptBuilder.CleanLayoutInstruction, client.LastRequest.UserPrompt);
        Assert.Equal(messy, result.OriginalSource);
    }

    [Fact]
    public async Task Refactor_FreeWithoutPrompt_IsEmptyInstruction()
    {
        var result = await Svc(new FakeStreamingClient("x")).RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, Source, "  "), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Equal(AiDiagramCopilotService.EmptyInstructionMessage, result.ErrorMessage);
    }

    [Fact]
    public async Task Refactor_EmptySource_IsRejected()
    {
        var result = await Svc(new FakeStreamingClient("x")).RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, "", "x"), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.InvalidConfig, result.ErrorKind);
    }

    [Fact]
    public async Task Fix_WithoutError_IsRejected_AndHintFallsBackToPrompt()
    {
        var client = new FakeStreamingClient(FencedChunks("graph TD\n  A-->C"));
        var rejected = await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.FixError, Source, "hint"), null, CancellationToken.None);
        Assert.Equal(AiDiagramCopilotService.EmptyErrorMessage, rejected.ErrorMessage);

        await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.FixError, Source, "check arrows") { Error = "bad" }, null, CancellationToken.None);
        Assert.Contains("Extra hint: check arrows", client.LastRequest!.UserPrompt);
    }

    [Fact]
    public async Task Explain_FocusFallsBackToPrompt()
    {
        var client = new FakeStreamingClient("## Overview\nx");
        await Svc(client).RunAsync(new AiCopilotRequest(AiCopilotMode.Explain, Source, "the error path"), null, CancellationToken.None);
        Assert.Contains("Focus on: the error path", client.LastRequest!.UserPrompt);
    }

    [Fact]
    public async Task KeyedProviderWithoutKey_IsMissingKey_WithoutCall()
    {
        var client = new FakeStreamingClient("x") { Kind = AiProviderKind.OpenAI };
        var result = await Svc(client, AiProviderDefaults.For(AiProviderKind.OpenAI), hasKey: false).RunAsync(Generate(), null, CancellationToken.None);
        Assert.Equal(AiErrorKind.MissingKey, result.ErrorKind);
        Assert.Equal(0, client.StreamCalls);
    }

    [Theory]
    [InlineData(AiProviderKind.LmStudio)]
    [InlineData(AiProviderKind.Offline)]
    public async Task KeylessNewProviders_NeedNoKey(AiProviderKind kind)
    {
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B")) { Kind = kind };
        var result = await Svc(client, AiProviderDefaults.For(kind), hasKey: false).RunAsync(Generate(), null, CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(kind, result.Provider);
    }

    [Fact]
    public async Task Elapsed_ComesFromClock()
    {
        var clock = new ManualClock();
        var client = new FakeStreamingClient(FencedChunks("flowchart LR\n  A-->B", 100)) { Clock = clock, PerChunk = TimeSpan.FromMilliseconds(250) };
        var result = await Svc(client, clock: clock).RunAsync(Generate(), null, CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(250), result.Elapsed);
    }

    // ---- Offline end to end ----

    [Fact]
    public async Task Offline_EndToEnd_StreamsAndProducesDiagram()
    {
        var progress = new ListProgress();
        var service = new AiDiagramCopilotService(new OfflineAiProviderClient(), AiProviderDefaults.For(AiProviderKind.Offline), hasApiKey: false);
        var result = await service.RunAsync(Generate("Login then check password then show dashboard"), progress, CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(OfflineDiagramSketcher.Sketch("Login then check password then show dashboard", null), result.ProposedSource);
        Assert.NotEmpty(progress.Reports);
    }

    [Fact]
    public async Task Offline_CleanLayoutPreset_EndToEnd()
    {
        var service = new AiDiagramCopilotService(new OfflineAiProviderClient(), AiProviderDefaults.For(AiProviderKind.Offline), hasApiKey: false);
        var result = await service.RunAsync(new AiCopilotRequest(AiCopilotMode.Refactor, "flowchart TD\nA-->B;B-->C", null) { Preset = AiRefactorPreset.CleanLayout }, null, CancellationToken.None);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("    A --> B\n    B --> C", result.ProposedSource);
        Assert.Contains("nodeSpacing: 50", result.ProposedSource);
    }
}
