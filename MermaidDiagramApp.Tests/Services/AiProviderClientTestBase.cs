using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Behaviour shared by every AI provider client (status mapping, timeout vs cancel, 2 MB cap,
/// exception mapping, headers, connection test). Each provider test class derives from this, so
/// every inherited case runs once per provider.
/// </summary>
public abstract class AiProviderClientTestBase
{
    protected const string TestKey = "sk-test-0123456789abcdefghijklmnop";

    protected abstract AiProviderKind Kind { get; }

    /// <summary>Full URI of the completion request for the default config.</summary>
    protected abstract string ExpectedCompletionUri { get; }

    /// <summary>Full URI of the model-list request for the default config.</summary>
    protected abstract string ExpectedModelsUri { get; }

    /// <summary>A successful completion body with <paramref name="text"/> and a finish reason.</summary>
    protected abstract string SuccessJson(string text, string finishReason = "stop");

    /// <summary>A model-list body containing <paramref name="ids"/>.</summary>
    protected abstract string ModelsJson(params string[] ids);

    protected virtual string? DefaultKey => AiProviderDefaults.RequiresApiKey(Kind) ? TestKey : null;

    protected AiProviderConfig DefaultConfig => AiProviderConfig.Default(Kind);

    internal abstract IAiProviderClient CreateClient(AiProviderConfig config, string? key, HttpMessageHandler handler, TimeSpan? timeout = null);

    protected IAiProviderClient Create(FakeHttpMessageHandler handler, AiProviderConfig? config = null, TimeSpan? timeout = null) =>
        CreateClient(config ?? DefaultConfig, DefaultKey, handler, timeout);

    protected static AiCompletionRequest Request(string model = "", string system = "You are a Mermaid expert.", string user = "Draw A to B",
        double temperature = 0.2, int maxTokens = 1024) =>
        new(system, user, model, temperature, maxTokens);

    [Fact]
    public async Task Complete_PostsToExpectedUri()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("graph TD; A-->B"));
        await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, handler.LastRequest.Method);
        Assert.Equal(ExpectedCompletionUri, handler.LastRequest.Uri!.AbsoluteUri);
    }

    [Fact]
    public async Task Complete_TrailingSlashOnEndpoint_IsTolerated()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var config = DefaultConfig with { Endpoint = DefaultConfig.Endpoint + "/" };
        await Create(handler, config).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(ExpectedCompletionUri, handler.LastRequest.Uri!.AbsoluteUri);
    }

    [Fact]
    public async Task Complete_SendsUserAgentAndAcceptJson()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.StartsWith("MermaidDiagramApp/", handler.LastRequest.Header("User-Agent"));
        Assert.Contains("application/json", handler.LastRequest.Header("Accept"));
    }

    [Fact]
    public async Task Complete_BodyIsUtf8Json()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(user: "Quote \" and\nnewline </script> ünïcode"), CancellationToken.None);

        var contentType = handler.LastRequest.Header("Content-Type")!;
        Assert.Contains("application/json", contentType);
        Assert.Contains("charset=utf-8", contentType, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(handler.LastRequest.Json);
        Assert.Contains("Quote \" and\nnewline </script> ünïcode", AllStrings(handler.LastRequest.Json!.Value));
    }

    [Fact]
    public async Task Complete_Success_ReturnsTextAndFinishReason()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("flowchart TD\n  A-->B", "stop"));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal(AiErrorKind.None, response.ErrorKind);
        Assert.Equal("flowchart TD\n  A-->B", response.Text);
        Assert.Null(response.ErrorMessage);
        Assert.Equal(200, response.HttpStatus);
        Assert.False(string.IsNullOrEmpty(response.FinishReason));
    }

    [Fact]
    public async Task Complete_EchoesConfiguredModel_WhenRequestModelEmpty()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var response = await Create(handler).CompleteAsync(Request(model: ""), CancellationToken.None);

        Assert.Equal(DefaultConfig.Model, response.Model);
        Assert.True(response.Elapsed >= TimeSpan.Zero);
    }

    [Fact]
    public async Task Complete_EmptyText_IsSuccessWithEmptyText()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson(""));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("", response.Text);
    }

    [Theory]
    [InlineData(400, AiErrorKind.BadResponse)]
    [InlineData(401, AiErrorKind.Unauthorized)]
    [InlineData(403, AiErrorKind.Forbidden)]
    [InlineData(404, AiErrorKind.NotFound)]
    [InlineData(408, AiErrorKind.Timeout)]
    [InlineData(413, AiErrorKind.TooLarge)]
    [InlineData(429, AiErrorKind.RateLimited)]
    [InlineData(500, AiErrorKind.ServerError)]
    [InlineData(502, AiErrorKind.ServerError)]
    [InlineData(503, AiErrorKind.ServerError)]
    [InlineData(504, AiErrorKind.Timeout)]
    [InlineData(418, AiErrorKind.BadResponse)]
    public async Task Complete_MapsHttpStatus(int status, AiErrorKind expected)
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"error\":{\"message\":\"boom\"}}", (HttpStatusCode)status);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.False(response.Success);
        Assert.Equal(expected, response.ErrorKind);
        Assert.Equal(status, response.HttpStatus);
        Assert.False(string.IsNullOrWhiteSpace(response.ErrorMessage));
        Assert.True(response.ErrorMessage!.Length <= 303);
    }

    [Fact]
    public async Task Complete_401_SaysKeyWasRejected()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}", HttpStatusCode.Unauthorized);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal("The API key was rejected", response.ErrorMessage);
    }

    [Fact]
    public async Task Complete_400_IncludesProviderMessage()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"error\":{\"message\":\"max_tokens is too large\"}}", HttpStatusCode.BadRequest);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Contains("max_tokens is too large", response.ErrorMessage);
    }

    [Fact]
    public async Task Complete_404_MentionsModel()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}", HttpStatusCode.NotFound);
        var response = await Create(handler).CompleteAsync(Request(model: "my-model-x"), CancellationToken.None);

        Assert.Equal("Model or endpoint not found: my-model-x", response.ErrorMessage);
    }

    [Fact]
    public async Task Complete_429_ShowsRetryAfter()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}", HttpStatusCode.TooManyRequests,
            r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20)));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.RateLimited, response.ErrorKind);
        Assert.Contains("20 seconds", response.ErrorMessage);
    }

    [Fact]
    public async Task Complete_HtmlErrorPage_IsNotEchoed()
    {
        var handler = new FakeHttpMessageHandler().RespondText("<html><body>Bad gateway</body></html>", HttpStatusCode.BadGateway, "text/html");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ServerError, response.ErrorKind);
        Assert.DoesNotContain("<html", response.ErrorMessage);
    }

    [Fact]
    public async Task Complete_Timeout_IsTimeoutNotCancelled()
    {
        var handler = new FakeHttpMessageHandler { Delay = TimeSpan.FromSeconds(30) };
        var started = DateTime.UtcNow;
        var response = await Create(handler, timeout: TimeSpan.FromMilliseconds(100)).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.Timeout, response.ErrorKind);
        Assert.False(response.Success);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Complete_CallerCancel_IsCancelledNotTimeout()
    {
        var handler = new FakeHttpMessageHandler { Delay = TimeSpan.FromSeconds(30) };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var response = await Create(handler, timeout: TimeSpan.FromSeconds(30)).CompleteAsync(Request(), cts.Token);

        Assert.Equal(AiErrorKind.Cancelled, response.ErrorKind);
    }

    [Fact]
    public async Task Complete_AlreadyCancelled_DoesNotSend()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var response = await Create(handler).CompleteAsync(Request(), cts.Token);

        Assert.Equal(AiErrorKind.Cancelled, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Complete_ContentLengthOver2MB_IsTooLarge()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var content = new ByteArrayContent(new byte[16]);
            content.Headers.ContentLength = 3L * 1024 * 1024;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.TooLarge, response.ErrorKind);
    }

    [Fact]
    public async Task Complete_StreamedBodyOver2MB_IsTooLarge()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => FakeHttpMessageHandler.LargeStreamingResponse(2 * 1024 * 1024 + 10));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.TooLarge, response.ErrorKind);
    }

    [Fact]
    public async Task Complete_HttpRequestException_IsNetwork()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("No such host is known.") };
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.Network, response.ErrorKind);
        Assert.Contains("No such host is known", response.ErrorMessage);
        Assert.Null(response.HttpStatus);
    }

    [Fact]
    public async Task Complete_UnexpectedException_NeverThrows()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new InvalidCastException("weird") };
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.False(response.Success);
        Assert.NotEqual(AiErrorKind.None, response.ErrorKind);
    }

    [Fact]
    public async Task Complete_GarbledJson_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"choices\": [ not json");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
    }

    [Fact]
    public async Task Complete_EmptyJsonObject_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
    }

    [Fact]
    public async Task Complete_EmptyBody_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondText("", HttpStatusCode.OK);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
    }

    [Fact]
    public async Task Complete_InvalidEndpoint_IsInvalidConfig_WithoutNetwork()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var config = DefaultConfig with { Endpoint = "http://203.0.113.5/v1" };
        var response = await Create(handler, config).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Complete_InvalidModel_IsInvalidConfig_WithoutNetwork()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var response = await Create(handler).CompleteAsync(Request(model: "bad model with spaces"), CancellationToken.None);

        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Complete_NullRequest_NeverThrows()
    {
        var handler = new FakeHttpMessageHandler();
        var response = await Create(handler).CompleteAsync(null!, CancellationToken.None);

        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_GetsModelList()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(ModelsJson("model-a", "model-b"));
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(new[] { "model-a", "model-b" }, result.Models);
        Assert.Equal(HttpMethod.Get, handler.LastRequest.Method);
        Assert.Equal(ExpectedModelsUri, handler.LastRequest.Uri!.AbsoluteUri);
        Assert.Contains("2 models", result.Message);
    }

    [Fact]
    public async Task TestConnection_Unauthorized_Fails()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}", HttpStatusCode.Unauthorized);
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.Empty(result.Models);
        Assert.Equal("The API key was rejected", result.Message);
    }

    [Fact]
    public async Task TestConnection_GarbledJson_Fails()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("[[[");
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task TestConnection_NetworkError_Fails()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("Connection refused (localhost:11434)") };
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Connection refused", result.Message);
    }

    [Fact]
    public async Task Factory_CreatesMatchingKind_AndDoesNotDisposeInjectedHandler()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var client = AiProviderClientFactory.Create(DefaultConfig, DefaultKey, handler);
        var response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(Kind, client.Kind);
        Assert.True(response.Success);
        Assert.False(handler.Disposed);
    }

    /// <summary>All string values in a JSON tree (to find user text wherever the provider nests it).</summary>
    protected static List<string> AllStrings(JsonElement element)
    {
        var list = new List<string>();
        void Walk(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String: list.Add(e.GetString()!); break;
                case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) Walk(p.Value); break;
                case JsonValueKind.Array: foreach (var i in e.EnumerateArray()) Walk(i); break;
            }
        }
        Walk(element);
        return list;
    }

    protected static string J(object value) => JsonSerializer.Serialize(value);
}
