using System.Net;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>OpenAI chat completions client: request shape, Bearer auth, content parsing, model list.</summary>
public sealed class OpenAiCompatibleProviderClientTests : AiProviderClientTestBase
{
    protected override AiProviderKind Kind => AiProviderKind.OpenAI;

    protected override string ExpectedCompletionUri => "https://api.openai.com/v1/chat/completions";

    protected override string ExpectedModelsUri => "https://api.openai.com/v1/models";

    protected override string SuccessJson(string text, string finishReason = "stop") =>
        J(new { id = "c1", choices = new[] { new { index = 0, message = new { role = "assistant", content = text }, finish_reason = finishReason } } });

    protected override string ModelsJson(params string[] ids) =>
        J(new { @object = "list", data = ids.Select(id => new { id, @object = "model" }).ToArray() });

    internal override IAiProviderClient CreateClient(AiProviderConfig config, string? key, HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new OpenAiCompatibleProviderClient(config, key, handler, timeout);

    [Fact]
    public async Task Request_UsesBearerAuthorization()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal("Bearer " + TestKey, handler.LastRequest.Header("Authorization"));
    }

    [Fact]
    public async Task Request_BodyShape_MatchesChatCompletions()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(model: "gpt-4.1", system: "SYS", user: "USER", temperature: 0.5, maxTokens: 2000), CancellationToken.None);

        var json = handler.LastRequest.Json!.Value;
        Assert.Equal("gpt-4.1", json.GetProperty("model").GetString());
        var messages = json.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("SYS", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("USER", messages[1].GetProperty("content").GetString());
        Assert.Equal(0.5, json.GetProperty("temperature").GetDouble());
        Assert.Equal(2000, json.GetProperty("max_tokens").GetInt32());
    }

    [Theory]
    [InlineData(5.0, 10, 1.0, 256)]
    [InlineData(-1.0, 100000, 0.0, 16384)]
    public async Task Request_ClampsTemperatureAndTokens(double temperature, int tokens, double expectedTemperature, int expectedTokens)
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(temperature: temperature, maxTokens: tokens), CancellationToken.None);

        var json = handler.LastRequest.Json!.Value;
        Assert.Equal(expectedTemperature, json.GetProperty("temperature").GetDouble());
        Assert.Equal(expectedTokens, json.GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task Request_LocalCompatibleServer_OverHttpLoopback()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var config = DefaultConfig with { Endpoint = "http://localhost:1234/v1/" };
        var response = await Create(handler, config).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("http://localhost:1234/v1/chat/completions", handler.LastRequest.Uri!.AbsoluteUri);
    }

    [Fact]
    public async Task Response_ContentPartArray_IsJoined()
    {
        var body = J(new
        {
            choices = new[]
            {
                new
                {
                    message = new { role = "assistant", content = new object[] { new { type = "text", text = "flowchart TD\n" }, new { type = "image_url", text = "ignored" }, new { type = "text", text = "A-->B" } } },
                    finish_reason = "stop",
                },
            },
        });
        var handler = new FakeHttpMessageHandler().RespondJson(body);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("flowchart TD\nA-->B", response.Text);
    }

    [Fact]
    public async Task Response_LengthFinishReason_IsReported()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("partial", "length"));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("length", response.FinishReason);
    }

    [Fact]
    public async Task Response_ContentFilter_IsContentFiltered()
    {
        var body = J(new { choices = new[] { new { message = new { role = "assistant", content = (string?)null }, finish_reason = "content_filter" } } });
        var handler = new FakeHttpMessageHandler().RespondJson(body);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ContentFiltered, response.ErrorKind);
    }

    [Fact]
    public async Task Response_Refusal_IsContentFiltered()
    {
        var body = J(new { choices = new[] { new { message = new { role = "assistant", content = (string?)null, refusal = "I can't help with that." }, finish_reason = "stop" } } });
        var handler = new FakeHttpMessageHandler().RespondJson(body);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ContentFiltered, response.ErrorKind);
        Assert.Contains("can't help", response.ErrorMessage);
    }

    [Fact]
    public async Task Response_EmptyChoices_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"choices\":[]}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
    }

    [Fact]
    public async Task Response_ErrorObjectWith200_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"error\":{\"message\":\"proxy failure\"}}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
        Assert.Contains("proxy failure", response.ErrorMessage);
    }

    [Fact]
    public async Task MissingKey_IsMissingKey_WithoutNetwork()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var client = new OpenAiCompatibleProviderClient(DefaultConfig, "  ", handler);
        var response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.MissingKey, response.ErrorKind);
        Assert.Equal("Add your OpenAI API key in AI Copilot Settings", response.ErrorMessage);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_MissingKey_FailsWithoutNetwork()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await new OpenAiCompatibleProviderClient(DefaultConfig, null, handler).TestConnectionAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_SendsBearer()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(ModelsJson("gpt-4.1"));
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("Bearer " + TestKey, handler.LastRequest.Header("Authorization"));
        Assert.Contains("1 model", result.Message);
    }
}
