using System.Net;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiStreamingProviderClientTests
{
    private const string OpenAiKey = "sk-test-0123456789abcdefghijklmnop";
    private const string AnthropicKey = "sk-ant-api03-0123456789abcdefghijklmnop";
    private const string GoogleKey = "AIzaSyD-0123456789abcdefghijklmnopqrstu";

    private static AiCompletionRequest Req(string model = "") => new("system", "Draw A to B", model, 0.2, 1024);

    private static IAiStreamingProviderClient Client(AiProviderKind kind, HttpMessageHandler handler, string? key = null, TimeSpan? timeout = null)
    {
        var config = AiProviderDefaults.For(kind);
        key ??= kind switch
        {
            AiProviderKind.OpenAI => OpenAiKey,
            AiProviderKind.Anthropic => AnthropicKey,
            AiProviderKind.Gemini => GoogleKey,
            _ => null,
        };
        return kind switch
        {
            AiProviderKind.OpenAI => new OpenAiCompatibleProviderClient(config, key, handler, timeout),
            AiProviderKind.Anthropic => new AnthropicProviderClient(config, key, handler, timeout),
            AiProviderKind.Gemini => new GeminiProviderClient(config, key, handler, timeout),
            AiProviderKind.Ollama => new OllamaProviderClient(config, key, handler, timeout),
            AiProviderKind.LmStudio => new OpenAiCompatibleProviderClient(config, key, handler, timeout) { SendAuthorization = false },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static async Task<(List<AiStreamChunk> Chunks, AiCompletionResponse Response)> Run(IAiStreamingProviderClient client, CancellationToken ct = default, AiCompletionRequest? request = null)
    {
        var outcome = new AiStreamOutcome();
        var chunks = new List<AiStreamChunk>();
        await foreach (var chunk in client.StreamAsync(request ?? Req(), outcome, ct)) chunks.Add(chunk);
        Assert.NotNull(outcome.Response);
        return (chunks, outcome.Response!);
    }

    private static string OpenAiSse(params string[] deltas) =>
        string.Concat(deltas.Select(d => "data: {\"choices\":[{\"delta\":{\"content\":" + System.Text.Json.JsonSerializer.Serialize(d) + "}}]}\n\n"))
        + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";

    private static string AnthropicSse(params string[] deltas) =>
        "event: message_start\ndata: {\"type\":\"message_start\"}\n\n"
        + string.Concat(deltas.Select(d => "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":" + System.Text.Json.JsonSerializer.Serialize(d) + "}}\n\n"))
        + "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}\n\nevent: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";

    private static string GeminiSse(params string[] deltas) =>
        string.Concat(deltas.Select(d => "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":" + System.Text.Json.JsonSerializer.Serialize(d) + "}]}}]}\r\n\r\n"))
        + "data: {\"candidates\":[{\"content\":{\"parts\":[]},\"finishReason\":\"STOP\"}]}\r\n\r\n";

    private static string OllamaNdjson(params string[] deltas) =>
        string.Concat(deltas.Select(d => "{\"message\":{\"role\":\"assistant\",\"content\":" + System.Text.Json.JsonSerializer.Serialize(d) + "},\"done\":false}\n"))
        + "{\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"}\n";

    private static string Body(AiProviderKind kind, params string[] deltas) => kind switch
    {
        AiProviderKind.Anthropic => AnthropicSse(deltas),
        AiProviderKind.Gemini => GeminiSse(deltas),
        AiProviderKind.Ollama => OllamaNdjson(deltas),
        _ => OpenAiSse(deltas),
    };

    public static IEnumerable<object[]> StreamingKinds() => new[]
    {
        new object[] { AiProviderKind.OpenAI }, new object[] { AiProviderKind.Anthropic }, new object[] { AiProviderKind.Gemini },
        new object[] { AiProviderKind.Ollama }, new object[] { AiProviderKind.LmStudio },
    };

    public static IEnumerable<object[]> KindsAndSplits()
    {
        foreach (var kind in new[] { AiProviderKind.OpenAI, AiProviderKind.Anthropic, AiProviderKind.Gemini, AiProviderKind.Ollama, AiProviderKind.LmStudio })
        {
            foreach (var split in new[] { 1, 3, 17, 100_000 }) yield return new object[] { kind, split };
        }
    }

    // ---- Success, byte splits ----

    [Theory]
    [MemberData(nameof(KindsAndSplits))]
    public async Task Stream_AssemblesText_ForEveryByteSplit(AiProviderKind kind, int split)
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(Body(kind, "flowchart TD\n", "  A[Grüße 👋] --> B"), split);
        var (chunks, response) = await Run(Client(kind, handler));

        Assert.True(response.Success, response.ErrorMessage);
        Assert.Equal("flowchart TD\n  A[Grüße 👋] --> B", response.Text);
        Assert.Equal("flowchart TD\n  A[Grüße 👋] --> B", string.Concat(chunks.Select(c => c.TextDelta)));
        Assert.True(chunks[^1].IsFinal);
        Assert.Single(chunks, c => c.IsFinal);
        Assert.NotNull(response.FinishReason);
        Assert.Equal(200, response.HttpStatus);
    }

    [Theory]
    [MemberData(nameof(StreamingKinds))]
    public async Task Stream_YieldsChunksIncrementally(AiProviderKind kind)
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(Body(kind, "a", "b", "c"), 100_000);
        var (chunks, _) = await Run(Client(kind, handler));
        Assert.Equal(new[] { "a", "b", "c", "" }, chunks.Select(c => c.TextDelta));
    }

    [Theory]
    [MemberData(nameof(StreamingKinds))]
    public async Task Stream_RequestAsksForStreaming(AiProviderKind kind)
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(Body(kind, "x"), 64);
        await Run(Client(kind, handler));
        var request = handler.LastRequest;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Contains("text/event-stream", request.Header("Accept"));
        if (kind != AiProviderKind.Gemini)
        {
            Assert.True(request.Json!.Value.GetProperty("stream").GetBoolean());
        }
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI, "https://api.openai.com/v1/chat/completions")]
    [InlineData(AiProviderKind.Anthropic, "https://api.anthropic.com/v1/messages")]
    [InlineData(AiProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse")]
    [InlineData(AiProviderKind.Ollama, "http://localhost:11434/api/chat")]
    [InlineData(AiProviderKind.LmStudio, "http://localhost:1234/v1/chat/completions")]
    public async Task Stream_PostsToProviderStreamingUri(AiProviderKind kind, string uri)
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(Body(kind, "x"), 64);
        await Run(Client(kind, handler));
        Assert.Equal(uri, handler.LastRequest.Uri!.AbsoluteUri);
    }

    [Fact]
    public async Task Gemini_UsesHeaderKey_NeverKeyQuery()
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(GeminiSse("pie"), 10);
        await Run(Client(AiProviderKind.Gemini, handler));
        var request = handler.LastRequest;
        Assert.Equal(GoogleKey, request.Header("x-goog-api-key"));
        Assert.DoesNotContain("key=", request.Uri!.OriginalString);
        Assert.DoesNotContain(GoogleKey, request.Uri.OriginalString);
        Assert.Equal("?alt=sse", request.Uri.Query);
    }

    [Fact]
    public async Task Anthropic_SendsKeyAndVersionHeaders()
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(AnthropicSse("x"), 10);
        await Run(Client(AiProviderKind.Anthropic, handler));
        Assert.Equal(AnthropicKey, handler.LastRequest.Header("x-api-key"));
        Assert.Equal(AnthropicProviderClient.ApiVersion, handler.LastRequest.Header("anthropic-version"));
        Assert.Null(handler.LastRequest.Header("Authorization"));
    }

    [Fact]
    public async Task OpenAi_SendsBearer()
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(OpenAiSse("x"), 10);
        await Run(Client(AiProviderKind.OpenAI, handler));
        Assert.Equal("Bearer " + OpenAiKey, handler.LastRequest.Header("Authorization"));
    }

    [Fact]
    public async Task LmStudio_SendsNoAuthorization_EvenWithAKey()
    {
        var handler = FakeStreamingHttpHandler.SplitEvery(OpenAiSse("x"), 10);
        var client = Client(AiProviderKind.LmStudio, handler, key: OpenAiKey);
        var (_, response) = await Run(client);
        Assert.True(response.Success);
        Assert.Null(handler.LastRequest.Header("Authorization"));
        Assert.Equal(AiProviderKind.LmStudio, client.Kind);
    }

    [Fact]
    public async Task Factory_LmStudio_IsKeylessOpenAiCompatible()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"choices\":[{\"message\":{\"content\":\"graph TD\"},\"finish_reason\":\"stop\"}]}");
        var client = AiProviderClientFactory.Create(AiProviderDefaults.For(AiProviderKind.LmStudio), OpenAiKey, handler);
        var response = await client.CompleteAsync(Req(), CancellationToken.None);
        Assert.True(response.Success);
        Assert.Equal(AiProviderKind.LmStudio, client.Kind);
        Assert.IsAssignableFrom<IAiStreamingProviderClient>(client);
        Assert.Null(handler.LastRequest.Header("Authorization"));
        Assert.Equal("http://localhost:1234/v1/chat/completions", handler.LastRequest.Uri!.AbsoluteUri);
        Assert.Equal(JsonFalseOrMissing, StreamFlag(handler.LastRequest));
    }

    private const string JsonFalseOrMissing = "missing";

    private static string StreamFlag(FakeHttpMessageHandler.CapturedRequest request) =>
        request.Json!.Value.TryGetProperty("stream", out var s) ? s.ToString() : JsonFalseOrMissing;

    [Fact]
    public async Task Factory_LmStudio_TestConnection_ListsModels_WithoutAuthorization()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"data\":[{\"id\":\"qwen2.5-7b\"},{\"id\":\"local-model\"}]}");
        var client = AiProviderClientFactory.Create(AiProviderDefaults.For(AiProviderKind.LmStudio), null, handler);
        var result = await client.TestConnectionAsync(CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { "qwen2.5-7b", "local-model" }, result.Models);
        Assert.Equal("http://localhost:1234/v1/models", handler.LastRequest.Uri!.AbsoluteUri);
        Assert.Null(handler.LastRequest.Header("Authorization"));
        Assert.Contains("LM Studio", result.Message);
    }

    [Fact]
    public void Factory_Offline_IsBuiltIn_AndUnknownKindThrows()
    {
        Assert.IsType<OfflineAiProviderClient>(AiProviderClientFactory.Create(AiProviderDefaults.For(AiProviderKind.Offline), null, new FakeHttpMessageHandler()));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AiProviderClientFactory.Create(new AiProviderConfig((AiProviderKind)99, "http://localhost:1", "m"), null, new FakeHttpMessageHandler()));
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI)]
    [InlineData(AiProviderKind.Anthropic)]
    [InlineData(AiProviderKind.Gemini)]
    [InlineData(AiProviderKind.Ollama)]
    public void Factory_ExistingKinds_StillStream(AiProviderKind kind)
    {
        var client = AiProviderClientFactory.Create(AiProviderDefaults.For(kind), "k-0123456789abcdefghij", new FakeHttpMessageHandler());
        Assert.Equal(kind, client.Kind);
        Assert.IsAssignableFrom<IAiStreamingProviderClient>(client);
    }

    [Fact]
    public async Task Ollama_NonStreamingComplete_StillSendsStreamFalse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":{\"content\":\"graph TD\"},\"done\":true}");
        await Client(AiProviderKind.Ollama, handler).CompleteAsync(Req(), CancellationToken.None);
        Assert.False(handler.LastRequest.Json!.Value.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task OpenAi_NonStreamingComplete_HasNoStreamField()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"choices\":[{\"message\":{\"content\":\"x\"}}]}");
        await Client(AiProviderKind.OpenAI, handler).CompleteAsync(Req(), CancellationToken.None);
        Assert.Equal(JsonFalseOrMissing, StreamFlag(handler.LastRequest));
    }

    [Fact]
    public async Task Stream_EndsWithoutDoneMarker_IsStillSuccess()
    {
        var handler = FakeStreamingHttpHandler.FromParts("data: {\"choices\":[{\"delta\":{\"content\":\"abc\"}}]}\n\n");
        var (_, response) = await Run(Client(AiProviderKind.OpenAI, handler));
        Assert.True(response.Success);
        Assert.Equal("abc", response.Text);
    }

    [Fact]
    public async Task Stream_KeepAliveComments_AreIgnored()
    {
        var handler = FakeStreamingHttpHandler.FromParts(": ping\n\n", "data: {\"choices\":[{\"delta\":{\"content\":\"x\"}}]}\n\n", ": ping\n\n", "data: [DONE]\n\n");
        var (_, response) = await Run(Client(AiProviderKind.OpenAI, handler));
        Assert.Equal("x", response.Text);
    }

    // ---- Errors and redaction ----

    [Theory]
    [MemberData(nameof(StreamingKinds))]
    public async Task Stream_Http401_IsUnauthorized_NoChunks(AiProviderKind kind)
    {
        var handler = FakeStreamingHttpHandler.SplitEvery("{\"error\":{\"message\":\"bad key\"}}", 100, HttpStatusCode.Unauthorized, "application/json");
        var (chunks, response) = await Run(Client(kind, handler));
        Assert.Empty(chunks);
        Assert.False(response.Success);
        Assert.Equal(AiErrorKind.Unauthorized, response.ErrorKind);
        Assert.Equal(401, response.HttpStatus);
    }

    [Fact]
    public async Task Stream_ServerErrorBody_IsRedacted()
    {
        var handler = FakeStreamingHttpHandler.SplitEvery("{\"error\":{\"message\":\"upstream failed for key " + OpenAiKey + "\"}}", 7, HttpStatusCode.InternalServerError, "application/json");
        var (_, response) = await Run(Client(AiProviderKind.OpenAI, handler));
        Assert.Equal(AiErrorKind.ServerError, response.ErrorKind);
        Assert.DoesNotContain(OpenAiKey, response.ErrorMessage);
        Assert.Contains("upstream failed", response.ErrorMessage);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI, "data: {\"error\":{\"message\":\"boom KEY\"}}\n\n")]
    [InlineData(AiProviderKind.Anthropic, "event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"api_error\",\"message\":\"boom KEY\"}}\n\n")]
    [InlineData(AiProviderKind.Gemini, "data: {\"error\":{\"message\":\"boom KEY\",\"status\":\"INVALID_ARGUMENT\"}}\n\n")]
    [InlineData(AiProviderKind.Ollama, "{\"error\":\"boom KEY\"}\n")]
    public async Task Stream_ErrorEventMidStream_Fails_AndRedactsKey(AiProviderKind kind, string errorEvent)
    {
        var key = kind switch { AiProviderKind.Anthropic => AnthropicKey, AiProviderKind.Gemini => GoogleKey, _ => OpenAiKey };
        var first = kind switch
        {
            AiProviderKind.Anthropic => "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"par\"}}\n\n",
            AiProviderKind.Gemini => "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"par\"}]}}]}\n\n",
            AiProviderKind.Ollama => "{\"message\":{\"content\":\"par\"},\"done\":false}\n",
            _ => "data: {\"choices\":[{\"delta\":{\"content\":\"par\"}}]}\n\n",
        };
        var handler = FakeStreamingHttpHandler.FromParts(first, errorEvent.Replace("KEY", key));
        var (chunks, response) = await Run(Client(kind, handler, key));
        Assert.False(response.Success);
        Assert.Equal(string.Empty, response.Text);
        Assert.Contains("boom", response.ErrorMessage);
        Assert.DoesNotContain(key, response.ErrorMessage);
        Assert.DoesNotContain(chunks, c => c.IsFinal);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI)]
    [InlineData(AiProviderKind.Anthropic)]
    [InlineData(AiProviderKind.Gemini)]
    public async Task Stream_MissingKey_FailsWithoutRequest(AiProviderKind kind)
    {
        var handler = FakeStreamingHttpHandler.FromParts("x");
        var config = AiProviderDefaults.For(kind);
        IAiStreamingProviderClient client = kind switch
        {
            AiProviderKind.OpenAI => new OpenAiCompatibleProviderClient(config, null, handler),
            AiProviderKind.Anthropic => new AnthropicProviderClient(config, null, handler),
            _ => new GeminiProviderClient(config, null, handler),
        };
        var (chunks, response) = await Run(client);
        Assert.Empty(chunks);
        Assert.Equal(AiErrorKind.MissingKey, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Stream_InvalidEndpoint_IsInvalidConfig()
    {
        var handler = FakeStreamingHttpHandler.FromParts("x");
        var client = new OllamaProviderClient(AiProviderDefaults.For(AiProviderKind.Ollama) with { Endpoint = "ftp://x" }, null, handler);
        var (_, response) = await Run(client);
        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    // ---- Caps ----

    [Fact]
    public async Task Stream_Over2MB_StopsWithTooLarge_AndWasTruncated()
    {
        var line = "data: {\"choices\":[{\"delta\":{\"content\":\"" + new string('x', 4000) + "\"}}]}\n\n";
        var chunks = Enumerable.Repeat(Encoding.UTF8.GetBytes(line), (AiHttpProviderClientBase.MaxResponseBytes / line.Length) + 20).ToList();
        var handler = new FakeStreamingHttpHandler(chunks);
        var (received, response) = await Run(Client(AiProviderKind.OpenAI, handler));
        Assert.False(response.Success);
        Assert.Equal(AiErrorKind.TooLarge, response.ErrorKind);
        Assert.True(response.WasTruncated);
        Assert.Contains("2 MB", response.ErrorMessage);
        Assert.NotEmpty(received);
        Assert.DoesNotContain(received, c => c.IsFinal);
        Assert.True(handler.ChunksServed < chunks.Count);
        Assert.True(handler.StreamDisposed);
    }

    // ---- Cancellation and timeout ----

    [Theory]
    [MemberData(nameof(StreamingKinds))]
    public async Task Stream_CancelMidStream_EndsWithCancelled_NoThrow(AiProviderKind kind)
    {
        var body = Encoding.UTF8.GetBytes(Body(kind, "first"));
        var handler = new FakeStreamingHttpHandler(new[] { body, Encoding.UTF8.GetBytes(Body(kind, "never")) }) { BlockAtChunk = 1 };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = new AiStreamOutcome();
        var chunks = new List<AiStreamChunk>();
        await foreach (var chunk in Client(kind, handler).StreamAsync(Req(), outcome, cts.Token))
        {
            chunks.Add(chunk);
            if (chunk.TextDelta == "first") cts.Cancel();
        }
        Assert.Equal(AiErrorKind.Cancelled, outcome.Response!.ErrorKind);
        Assert.False(outcome.Response.Success);
        Assert.Equal(string.Empty, outcome.Response.Text);
        Assert.DoesNotContain(chunks, c => c.IsFinal);
    }

    [Fact]
    public async Task Stream_CancelWhileBlocked_EndsWithCancelled()
    {
        var handler = new FakeStreamingHttpHandler(new[] { Array.Empty<byte>(), Encoding.UTF8.GetBytes(OpenAiSse("x")) }) { BlockAtChunk = 1 };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        var (chunks, response) = await Run(Client(AiProviderKind.OpenAI, handler), cts.Token);
        Assert.Empty(chunks);
        Assert.Equal(AiErrorKind.Cancelled, response.ErrorKind);
    }

    [Fact]
    public async Task Stream_PreCancelled_SendsNothing()
    {
        var handler = FakeStreamingHttpHandler.FromParts(OpenAiSse("x"));
        var (chunks, response) = await Run(Client(AiProviderKind.OpenAI, handler), new CancellationToken(true));
        Assert.Empty(chunks);
        Assert.Equal(AiErrorKind.Cancelled, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Stream_IdleTimeout_IsTimeout_NotCancelled()
    {
        var handler = new FakeStreamingHttpHandler(new[] { Encoding.UTF8.GetBytes(OpenAiSse("a").Replace("data: [DONE]\n\n", string.Empty)), Array.Empty<byte>() }) { BlockAtChunk = 1 };
        var (chunks, response) = await Run(Client(AiProviderKind.OpenAI, handler, timeout: TimeSpan.FromMilliseconds(40)));
        Assert.Equal(AiErrorKind.Timeout, response.ErrorKind);
        Assert.Contains("ms", response.ErrorMessage);
        Assert.Contains(chunks, c => c.TextDelta == "a");
    }

    [Fact]
    public async Task Stream_ConsumerStopsEarly_DisposesStream()
    {
        var handler = FakeStreamingHttpHandler.FromParts(
            "data: {\"choices\":[{\"delta\":{\"content\":\"a\"}}]}\n\n", "data: {\"choices\":[{\"delta\":{\"content\":\"b\"}}]}\n\n", "data: [DONE]\n\n");
        var outcome = new AiStreamOutcome();
        await foreach (var chunk in Client(AiProviderKind.OpenAI, handler).StreamAsync(Req(), outcome, CancellationToken.None))
        {
            break;
        }
        Assert.True(handler.StreamDisposed);
        Assert.Null(outcome.Response);
    }

    [Fact]
    public async Task Stream_NetworkError_IsNetwork_AndRedacted()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("connection refused " + OpenAiKey) };
        var (_, response) = await Run(Client(AiProviderKind.OpenAI, handler));
        Assert.Equal(AiErrorKind.Network, response.ErrorKind);
        Assert.DoesNotContain(OpenAiKey, response.ErrorMessage);
    }

    [Fact]
    public async Task Stream_NullOutcome_IsTolerated()
    {
        var handler = FakeStreamingHttpHandler.FromParts(OpenAiSse("x"));
        var texts = new List<string>();
        await foreach (var chunk in Client(AiProviderKind.OpenAI, handler).StreamAsync(Req(), null!, CancellationToken.None)) texts.Add(chunk.TextDelta);
        Assert.Equal(new[] { "x", "" }, texts);
    }
}
