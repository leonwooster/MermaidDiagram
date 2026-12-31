using System.Net;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Ollama /api/chat client: no auth, stream:false, options, done_reason, /api/tags.</summary>
public sealed class OllamaProviderClientTests : AiProviderClientTestBase
{
    protected override AiProviderKind Kind => AiProviderKind.Ollama;

    protected override string ExpectedCompletionUri => "http://localhost:11434/api/chat";

    protected override string ExpectedModelsUri => "http://localhost:11434/api/tags";

    protected override string SuccessJson(string text, string finishReason = "stop") =>
        J(new { model = "llama3.1", message = new { role = "assistant", content = text }, done = true, done_reason = finishReason });

    protected override string ModelsJson(params string[] ids) =>
        J(new { models = ids.Select(id => new { name = id, model = id, size = 123 }).ToArray() });

    internal override IAiProviderClient CreateClient(AiProviderConfig config, string? key, HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new OllamaProviderClient(config, key, handler, timeout);

    [Fact]
    public async Task Request_BodyShape_MatchesApiChat()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(model: "qwen2.5-coder:7b", system: "SYS", user: "USER", temperature: 0.1, maxTokens: 512), CancellationToken.None);

        var json = handler.LastRequest.Json!.Value;
        Assert.Equal("qwen2.5-coder:7b", json.GetProperty("model").GetString());
        Assert.False(json.GetProperty("stream").GetBoolean());
        var messages = json.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("SYS", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("USER", messages[1].GetProperty("content").GetString());
        Assert.Equal(0.1, json.GetProperty("options").GetProperty("temperature").GetDouble());
        Assert.Equal(512, json.GetProperty("options").GetProperty("num_predict").GetInt32());
    }

    [Fact]
    public async Task Request_NoAuthHeaders_EvenWhenKeyGiven()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await new OllamaProviderClient(DefaultConfig, "sk-should-never-be-sent-123456", handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Null(handler.LastRequest.Header("Authorization"));
        Assert.Null(handler.LastRequest.Header("x-api-key"));
        Assert.DoesNotContain("sk-should-never-be-sent", handler.LastRequest.Body);
    }

    [Fact]
    public async Task Request_NoKeyNeeded()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("graph TD"));
        var response = await new OllamaProviderClient(DefaultConfig, null, handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("graph TD", response.Text);
    }

    [Fact]
    public async Task Request_PrivateLanEndpoint_IsAllowed()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var config = DefaultConfig with { Endpoint = "http://192.168.1.20:11434/" };
        var response = await Create(handler, config).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("http://192.168.1.20:11434/api/chat", handler.LastRequest.Uri!.AbsoluteUri);
    }

    [Fact]
    public async Task Request_MetadataAddress_IsRejected()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var config = DefaultConfig with { Endpoint = "http://169.254.169.254" };
        var response = await Create(handler, config).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("stop")]
    public async Task Response_DoneReason_IsFinishReason(string reason)
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x", reason));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(reason, response.FinishReason);
    }

    [Fact]
    public async Task Response_ErrorField_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"error\":\"unexpected EOF\"}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
        Assert.Contains("unexpected EOF", response.ErrorMessage);
    }

    [Fact]
    public async Task ErrorStatus_ModelNotPulled_IsNotFound()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"error\":\"model 'llama9' not found, try pulling it first\"}", HttpStatusCode.NotFound);
        var response = await Create(handler).CompleteAsync(Request(model: "llama9"), CancellationToken.None);

        Assert.Equal(AiErrorKind.NotFound, response.ErrorKind);
        Assert.Contains("llama9", response.ErrorMessage);
    }

    [Fact]
    public async Task ErrorStatus_500_UsesOllamaErrorString()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"error\":\"out of memory\"}", HttpStatusCode.InternalServerError);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ServerError, response.ErrorKind);
        Assert.Contains("out of memory", response.ErrorMessage);
    }

    [Fact]
    public async Task Response_MissingMessage_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"done\":true}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
    }

    [Fact]
    public async Task TestConnection_ListsTags()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(ModelsJson("llama3.1:latest", "qwen2.5-coder:7b", "llama3.1:latest"));
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(new[] { "llama3.1:latest", "qwen2.5-coder:7b" }, result.Models);
        Assert.Null(handler.LastRequest.Header("Authorization"));
    }

    [Fact]
    public async Task TestConnection_EmptyTagList_IsSuccessWithNoModels()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"models\":[]}");
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Empty(result.Models);
        Assert.Contains("0 models", result.Message);
    }
}
