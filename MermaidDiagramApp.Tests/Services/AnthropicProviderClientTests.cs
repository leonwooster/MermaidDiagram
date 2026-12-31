using System.Net;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Anthropic Messages client: x-api-key + anthropic-version, text blocks, stop_reason, error bodies.</summary>
public sealed class AnthropicProviderClientTests : AiProviderClientTestBase
{
    private const string AnthropicKey = "sk-ant-api03-ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";

    protected override AiProviderKind Kind => AiProviderKind.Anthropic;

    protected override string? DefaultKey => AnthropicKey;

    protected override string ExpectedCompletionUri => "https://api.anthropic.com/v1/messages";

    protected override string ExpectedModelsUri => "https://api.anthropic.com/v1/models";

    protected override string SuccessJson(string text, string finishReason = "end_turn") =>
        J(new { id = "msg_1", type = "message", role = "assistant", content = new[] { new { type = "text", text } }, stop_reason = finishReason });

    protected override string ModelsJson(params string[] ids) =>
        J(new { data = ids.Select(id => new { id, type = "model" }).ToArray(), has_more = false });

    internal override IAiProviderClient CreateClient(AiProviderConfig config, string? key, HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new AnthropicProviderClient(config, key, handler, timeout);

    [Fact]
    public async Task Request_SendsApiKeyAndVersionHeaders()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AnthropicKey, handler.LastRequest.Header("x-api-key"));
        Assert.Equal("2023-06-01", handler.LastRequest.Header("anthropic-version"));
        Assert.Null(handler.LastRequest.Header("Authorization"));
    }

    [Fact]
    public async Task Request_BodyShape_MatchesMessagesApi()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(model: "claude-opus-5-5", system: "SYS", user: "USER", temperature: 0.3, maxTokens: 3000), CancellationToken.None);

        var json = handler.LastRequest.Json!.Value;
        Assert.Equal("claude-opus-5-5", json.GetProperty("model").GetString());
        Assert.Equal(3000, json.GetProperty("max_tokens").GetInt32());
        Assert.Equal("SYS", json.GetProperty("system").GetString());
        Assert.Equal(0.3, json.GetProperty("temperature").GetDouble());
        var messages = json.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        Assert.Equal("USER", messages[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Response_MultipleTextBlocks_AreConcatenated_NonTextSkipped()
    {
        var body = J(new
        {
            type = "message",
            content = new object[]
            {
                new { type = "thinking", thinking = "hmm" },
                new { type = "text", text = "```mermaid\n" },
                new { type = "text", text = "graph TD; A-->B\n```" },
            },
            stop_reason = "end_turn",
        });
        var handler = new FakeHttpMessageHandler().RespondJson(body);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("```mermaid\ngraph TD; A-->B\n```", response.Text);
        Assert.Equal("end_turn", response.FinishReason);
    }

    [Fact]
    public async Task Response_MaxTokensStop_IsReported()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("partial", "max_tokens"));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("max_tokens", response.FinishReason);
    }

    [Fact]
    public async Task Response_Refusal_IsContentFiltered()
    {
        var body = J(new { type = "message", content = Array.Empty<object>(), stop_reason = "refusal" });
        var handler = new FakeHttpMessageHandler().RespondJson(body);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ContentFiltered, response.ErrorKind);
    }

    [Fact]
    public async Task Response_ErrorBodyWith200_IsBadResponseWithMessage()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
        Assert.Contains("Overloaded", response.ErrorMessage);
    }

    [Fact]
    public async Task ErrorStatus_UsesAnthropicErrorMessage()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(
            "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"messages: field required\"}}", HttpStatusCode.BadRequest);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
        Assert.Contains("messages: field required", response.ErrorMessage);
    }

    [Fact]
    public async Task ErrorStatus_529Overloaded_IsServerError()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}", (HttpStatusCode)529);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ServerError, response.ErrorKind);
        Assert.Contains("Overloaded", response.ErrorMessage);
    }

    [Fact]
    public async Task Response_MissingContent_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"type\":\"message\",\"stop_reason\":\"end_turn\"}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
    }

    [Fact]
    public async Task MissingKey_IsMissingKey_WithoutNetwork()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var response = await new AnthropicProviderClient(DefaultConfig, null, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.MissingKey, response.ErrorKind);
        Assert.Contains("Anthropic", response.ErrorMessage);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_SendsHeaders()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(ModelsJson("claude-sonnet-5-5"));
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(AnthropicKey, handler.LastRequest.Header("x-api-key"));
        Assert.Equal("2023-06-01", handler.LastRequest.Header("anthropic-version"));
        Assert.Equal(new[] { "claude-sonnet-5-5" }, result.Models);
    }
}
