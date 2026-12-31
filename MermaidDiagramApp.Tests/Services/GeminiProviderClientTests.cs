using System.Net;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Gemini generateContent client: header auth (never in the URL), model whitelist, safety filters.</summary>
public sealed class GeminiProviderClientTests : AiProviderClientTestBase
{
    private const string GoogleKey = "AIzaSyD-0123456789abcdefghijklmnopqrstu";

    protected override AiProviderKind Kind => AiProviderKind.Gemini;

    protected override string? DefaultKey => GoogleKey;

    protected override string ExpectedCompletionUri => "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent";

    protected override string ExpectedModelsUri => "https://generativelanguage.googleapis.com/v1beta/models";

    protected override string SuccessJson(string text, string finishReason = "STOP") =>
        J(new { candidates = new[] { new { content = new { role = "model", parts = new[] { new { text } } }, finishReason } } });

    protected override string ModelsJson(params string[] ids) =>
        J(new { models = ids.Select(id => new { name = "models/" + id, displayName = id }).ToArray() });

    internal override IAiProviderClient CreateClient(AiProviderConfig config, string? key, HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new GeminiProviderClient(config, key, handler, timeout);

    [Fact]
    public async Task Request_KeyIsInHeader_NeverInUri()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(GoogleKey, handler.LastRequest.Header("x-goog-api-key"));
        var uri = handler.LastRequest.Uri!.ToString();
        Assert.DoesNotContain(GoogleKey, uri);
        Assert.DoesNotContain("key=", uri);
        Assert.Equal("", handler.LastRequest.Uri!.Query);
    }

    [Fact]
    public async Task Request_BodyShape_MatchesGenerateContent()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(system: "SYS", user: "USER", temperature: 0.4, maxTokens: 999), CancellationToken.None);

        var json = handler.LastRequest.Json!.Value;
        Assert.Equal("SYS", json.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        var content = json.GetProperty("contents")[0];
        Assert.Equal("user", content.GetProperty("role").GetString());
        Assert.Equal("USER", content.GetProperty("parts")[0].GetProperty("text").GetString());
        var generation = json.GetProperty("generationConfig");
        Assert.Equal(0.4, generation.GetProperty("temperature").GetDouble());
        Assert.Equal(999, generation.GetProperty("maxOutputTokens").GetInt32());
        Assert.False(json.TryGetProperty("model", out _));
    }

    [Fact]
    public async Task Request_ModelsPrefix_IsStripped()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        await Create(handler).CompleteAsync(Request(model: "models/gemini-2.5-pro"), CancellationToken.None);

        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-pro:generateContent", handler.LastRequest.Uri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("gemini:pro")]
    [InlineData("a/b")]
    [InlineData("x@y")]
    [InlineData("../../evil")]
    public async Task Request_ModelOutsideWhitelist_IsInvalidConfig(string model)
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var response = await Create(handler).CompleteAsync(Request(model: model), CancellationToken.None);

        Assert.Equal(AiErrorKind.InvalidConfig, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("gemini-2.5-flash", true)]
    [InlineData("gemini-1.5-pro_001", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    public void IsValidModelId_Whitelist(string model, bool expected) =>
        Assert.Equal(expected, GeminiProviderClient.IsValidModelId(model));

    [Fact]
    public async Task Response_MultipleParts_Joined_ThoughtsSkipped()
    {
        var body = J(new
        {
            candidates = new[]
            {
                new
                {
                    content = new { role = "model", parts = new object[] { new { text = "thinking...", thought = true }, new { text = "graph TD\n" }, new { text = "A-->B" } } },
                    finishReason = "STOP",
                },
            },
        });
        var handler = new FakeHttpMessageHandler().RespondJson(body);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("graph TD\nA-->B", response.Text);
        Assert.Equal("STOP", response.FinishReason);
    }

    [Theory]
    [InlineData("SAFETY")]
    [InlineData("RECITATION")]
    [InlineData("PROHIBITED_CONTENT")]
    public async Task Response_FilteredFinishReason_IsContentFiltered(string reason)
    {
        var handler = new FakeHttpMessageHandler().RespondJson(J(new { candidates = new[] { new { finishReason = reason } } }));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ContentFiltered, response.ErrorKind);
        Assert.Equal(reason, response.FinishReason);
    }

    [Fact]
    public async Task Response_PromptFeedbackBlockReason_IsContentFiltered()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.ContentFiltered, response.ErrorKind);
        Assert.Contains("SAFETY", response.ErrorMessage);
    }

    [Fact]
    public async Task Response_MaxTokens_IsReported()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("partial", "MAX_TOKENS"));
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.Success);
        Assert.Equal("MAX_TOKENS", response.FinishReason);
    }

    [Fact]
    public async Task Response_NoCandidates_IsBadResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"candidates\":[]}");
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
    }

    [Fact]
    public async Task ErrorStatus_GoogleErrorArrayShape_MessageExtracted()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("[{\"error\":{\"code\":400,\"message\":\"Invalid JSON payload\",\"status\":\"INVALID_ARGUMENT\"}}]", HttpStatusCode.BadRequest);
        var response = await Create(handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.BadResponse, response.ErrorKind);
        Assert.Contains("Invalid JSON payload", response.ErrorMessage);
    }

    [Fact]
    public async Task MissingKey_IsMissingKey_WithoutNetwork()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(SuccessJson("x"));
        var response = await new GeminiProviderClient(DefaultConfig, "", handler).CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(AiErrorKind.MissingKey, response.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_StripsModelsPrefix_AndUsesHeader()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(ModelsJson("gemini-2.5-pro", "gemini-2.5-flash"));
        var result = await Create(handler).TestConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(new[] { "gemini-2.5-pro", "gemini-2.5-flash" }, result.Models);
        Assert.Equal(GoogleKey, handler.LastRequest.Header("x-goog-api-key"));
        Assert.DoesNotContain(GoogleKey, handler.LastRequest.Uri!.ToString());
    }
}
