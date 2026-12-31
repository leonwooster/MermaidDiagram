using System.Net;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// API keys never leak: not in URIs (Gemini), not in ErrorMessage for error bodies that echo them,
/// not in exception paths, not in ToString() of results (spec §3.1.6).
/// </summary>
public sealed class AiProviderLeakTests
{
    private const string OpenAiKey = "sk-proj-Q7zX9vLm2KpW4rT8yN1bH6cJ";
    private const string AnthropicKey = "sk-ant-api03-Zq8Wd3Rf6Ty1Ui4Op7As0Df";
    private const string GoogleKey = "AIzaSyQ7zX9vLm2KpW4rT8yN1bH6cJ_Hj3Kl5";
    // Matches none of the redactor patterns: only the known-secret path can catch it.
    private const string CustomKey = "proxyTok3n-Mv5Nb8Xc2Zl";

    private static AiCompletionRequest Request() => new("system", "draw a flowchart", "", 0.2, 1024);

    private static IAiProviderClient Client(AiProviderKind kind, string key, FakeHttpMessageHandler handler) =>
        AiProviderClientFactory.Create(AiProviderConfig.Default(kind), key, handler);

    /// <summary>Fails when any ≥ 6-character substring of <paramref name="secret"/> appears in <paramref name="text"/>.</summary>
    private static void AssertNoPartOf(string secret, string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (var i = 0; i + 6 <= secret.Length; i++)
        {
            var part = secret.Substring(i, 6);
            Assert.False(text.Contains(part, StringComparison.Ordinal), $"'{part}' of the key leaked into: {text}");
        }
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task OpenAi_ErrorBodyEchoingKey_IsRedacted(int status)
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            "{\"error\":{\"message\":\"Incorrect API key provided: " + OpenAiKey + ". You can find your API key at https://platform.openai.com/account/api-keys.\"}}",
            (HttpStatusCode)status);
        var response = await Client(AiProviderKind.OpenAI, OpenAiKey, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.False(response.Success);
        AssertNoPartOf(OpenAiKey, response.ErrorMessage);
        AssertNoPartOf(OpenAiKey, response.ToString());
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI, 400)]
    [InlineData(AiProviderKind.OpenAI, 500)]
    [InlineData(AiProviderKind.Anthropic, 403)]
    [InlineData(AiProviderKind.Anthropic, 429)]
    [InlineData(AiProviderKind.Gemini, 400)]
    [InlineData(AiProviderKind.Gemini, 503)]
    public async Task CustomKey_EchoedInErrorBody_IsRedactedByKnownSecret(AiProviderKind kind, int status)
    {
        var handler = new FakeHttpMessageHandler().RespondText("rejected credential " + CustomKey + " for this project", (HttpStatusCode)status);
        var response = await Client(kind, CustomKey, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Contains("[REDACTED]", response.ErrorMessage);
        AssertNoPartOf(CustomKey, response.ErrorMessage);
    }

    [Fact]
    public async Task Anthropic_ErrorBodyEchoingKey_IsRedacted()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            "{\"type\":\"error\",\"error\":{\"type\":\"authentication_error\",\"message\":\"invalid x-api-key " + AnthropicKey + "\"}}",
            HttpStatusCode.BadRequest);
        var response = await Client(AiProviderKind.Anthropic, AnthropicKey, handler).CompleteAsync(Request(), CancellationToken.None);

        AssertNoPartOf(AnthropicKey, response.ErrorMessage);
    }

    [Fact]
    public async Task Gemini_ErrorBodyEchoingKeyInUrl_IsRedacted()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            "{\"error\":{\"code\":400,\"message\":\"API key not valid. Request: https://generativelanguage.googleapis.com/v1beta/models?key=" + GoogleKey + "\"}}",
            HttpStatusCode.BadRequest);
        var response = await Client(AiProviderKind.Gemini, GoogleKey, handler).CompleteAsync(Request(), CancellationToken.None);

        AssertNoPartOf(GoogleKey, response.ErrorMessage);
    }

    [Fact]
    public async Task Gemini_KeyNeverInRequestUri()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"x\"}]},\"finishReason\":\"STOP\"}]}")
            .RespondJson("{\"models\":[{\"name\":\"models/gemini-2.5-flash\"}]}");
        var client = Client(AiProviderKind.Gemini, GoogleKey, handler);
        await client.CompleteAsync(Request(), CancellationToken.None);
        await client.TestConnectionAsync(CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        foreach (var request in handler.Requests)
        {
            AssertNoPartOf(GoogleKey, request.Uri!.OriginalString);
            Assert.DoesNotContain("key=", request.Uri!.OriginalString);
        }
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI, OpenAiKey)]
    [InlineData(AiProviderKind.Anthropic, AnthropicKey)]
    [InlineData(AiProviderKind.Gemini, GoogleKey)]
    [InlineData(AiProviderKind.OpenAI, CustomKey)]
    public async Task HttpRequestException_ContainingKey_IsRedacted(AiProviderKind kind, string key)
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("Proxy refused request with credential " + key + " (407)") };
        var response = await Client(kind, key, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.Network, response.ErrorKind);
        AssertNoPartOf(key, response.ErrorMessage);
    }

    [Fact]
    public async Task HttpRequestException_WithSkAntKey_FromOtherSource_IsRedactedByPattern()
    {
        var foreign = "sk-ant-api03-Foreign0Key1Value2Here3";
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("failed: " + foreign) };
        var response = await Client(AiProviderKind.OpenAI, OpenAiKey, handler).CompleteAsync(Request(), CancellationToken.None);

        AssertNoPartOf(foreign, response.ErrorMessage);
    }

    [Fact]
    public async Task UnexpectedException_ContainingKey_IsRedacted()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new InvalidOperationException("state dump: " + CustomKey) };
        var response = await Client(AiProviderKind.OpenAI, CustomKey, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.False(response.Success);
        AssertNoPartOf(CustomKey, response.ErrorMessage);
    }

    [Fact]
    public async Task TestConnection_ErrorEchoingKey_IsRedacted()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"error\":{\"message\":\"bad key " + CustomKey + "\"}}", HttpStatusCode.Forbidden);
        var result = await Client(AiProviderKind.OpenAI, CustomKey, handler).TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Success);
        AssertNoPartOf(CustomKey, result.Message);
        AssertNoPartOf(CustomKey, result.ToString());
    }

    [Fact]
    public async Task TestConnection_ExceptionEchoingKey_IsRedacted()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("x-goog-api-key " + GoogleKey + " rejected") };
        var result = await Client(AiProviderKind.Gemini, GoogleKey, handler).TestConnectionAsync(CancellationToken.None);

        AssertNoPartOf(GoogleKey, result.Message);
    }

    [Fact]
    public async Task UrlEncodedAndJsonEscapedKey_InBody_IsRedacted()
    {
        const string key = "custom/Key+With=Chars42";
        var body = "{\"error\":{\"message\":\"echo " + Uri.EscapeDataString(key) + " and " + key.Replace("/", "\\/") + "\"}}";
        var handler = new FakeHttpMessageHandler().RespondJson(body, HttpStatusCode.BadRequest);
        var response = await Client(AiProviderKind.OpenAI, key, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.DoesNotContain(Uri.EscapeDataString(key), response.ErrorMessage);
        AssertNoPartOf(key, response.ErrorMessage);
    }

    [Fact]
    public async Task KeyNearTruncationBoundary_IsNotPartiallyLeaked()
    {
        var body = new string('x', 270) + " " + CustomKey + " tail";
        var handler = new FakeHttpMessageHandler().RespondText(body, HttpStatusCode.BadRequest);
        var response = await Client(AiProviderKind.OpenAI, CustomKey, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.ErrorMessage!.Length <= 303);
        AssertNoPartOf(CustomKey, response.ErrorMessage);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI, OpenAiKey)]
    [InlineData(AiProviderKind.Anthropic, AnthropicKey)]
    [InlineData(AiProviderKind.Gemini, GoogleKey)]
    public async Task Key_IsNeverInRequestBodyOrUri(AiProviderKind kind, string key)
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}");
        await Client(kind, key, handler).CompleteAsync(Request(), CancellationToken.None);

        AssertNoPartOf(key, handler.LastRequest.Body);
        AssertNoPartOf(key, handler.LastRequest.Uri!.OriginalString);
    }

    [Fact]
    public async Task SuccessfulResponse_ToString_HasNoKey()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"choices\":[{\"message\":{\"content\":\"graph TD\"},\"finish_reason\":\"stop\"}]}");
        var response = await Client(AiProviderKind.OpenAI, OpenAiKey, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        AssertNoPartOf(OpenAiKey, response.ToString());
    }
}
