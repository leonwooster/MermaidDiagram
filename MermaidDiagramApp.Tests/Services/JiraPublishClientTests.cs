using System.Net;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.1 Jira Cloud publisher (§5.6). Offline only (<see cref="FakeHttpMessageHandler"/>): auth header, comment create /
/// update, description section replace, attachment replace with the no-check header, 3xx as an error, 409/412
/// retry, token redaction, opt-in round-trip header.
/// </summary>
public sealed class JiraPublishClientTests
{
    internal const string Base = "https://example.atlassian.net";
    internal const string Email = "dev@example.com";

    internal static PublishTargetProfile Jira(JiraPublishTarget target = JiraPublishTarget.Comment, bool roundTrip = true) =>
        new("p-jira01", "Arch issue", PublishProviderKind.JiraCloud)
        {
            BaseUrl = Base + "/",
            IssueKey = "arch-42",
            Email = Email,
            JiraTarget = target,
            RoundTripMetadata = roundTrip
        };

    private static JiraPublishClient Client(FakeHttpMessageHandler handler) => new(handler);

    private static PublishFileState State(string? remoteId) =>
        new("p-jira01", "/ws/a.md", 0, Marker, null, remoteId, null, "h", Now, null, Now);

    private static Task<PublishResult> Publish(FakeHttpMessageHandler handler, PublishRequest request, PublishFileState? state = null) =>
        Client(handler).PublishAsync(request, state, AtlassianToken, CancellationToken.None);

    private static string ExpectedBasic => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Email + ":" + AtlassianToken));

    [Fact]
    public async Task Comment_IsCreated_WithBasicAuth_AndAnAdfBody()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"id\":\"10001\"}", HttpStatusCode.Created);
        var result = await Publish(handler, Request(Jira(), svg: null));

        Assert.True(result.Success, result.Message);
        Assert.True(result.Created);
        Assert.Equal("10001", result.RemoteObjectId);
        Assert.Equal(Base + "/browse/ARCH-42?focusedCommentId=10001", result.RemoteUrl);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42/comment", request.Uri!.ToString());
        Assert.Equal(ExpectedBasic, request.Header("Authorization"));
        Assert.Equal("application/json", request.Header("Accept"));
        var body = request.Json!.Value.GetProperty("body");
        Assert.Equal("doc", body.GetProperty("type").GetString());
        var blocks = new JiraAdfRoundTripAdapter().Extract(request.Body!);
        var block = Assert.Single(blocks);
        Assert.Equal(Source, block.Source);
        Assert.Equal("d-" + Marker, block.Header!.DiagramId);
    }

    [Fact]
    public async Task WithoutRoundTrip_TheHeaderIsOmitted()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"id\":\"10001\"}");
        await Publish(handler, Request(Jira(roundTrip: false), svg: null));
        Assert.DoesNotContain("mdd-wiki", handler.LastRequest.Body);
        Assert.Contains("Mermaid diagram · System Overview", handler.LastRequest.Body);
    }

    [Fact]
    public async Task Comment_IsUpdated_ByItsStoredId_AndRecreatedWhenDeleted()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"id\":\"10001\"}");
        var result = await Publish(handler, Request(Jira(), svg: null), State("10001"));
        Assert.True(result.Success, result.Message);
        Assert.False(result.Created);
        Assert.Equal(HttpMethod.Put, handler.LastRequest.Method);
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42/comment/10001", handler.LastRequest.Uri!.ToString());

        var gone = new FakeHttpMessageHandler().RespondJson("{\"errorMessages\":[\"gone\"]}", HttpStatusCode.NotFound).RespondJson("{\"id\":\"10002\"}");
        var recreated = await Publish(gone, Request(Jira(), svg: null), State("10001"));
        Assert.True(recreated.Success, recreated.Message);
        Assert.True(recreated.Created);
        Assert.Equal("10002", recreated.RemoteObjectId);
        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Post }, gone.Requests.Select(r => r.Method));
    }

    [Fact]
    public async Task StoredIdThatIsNotNumeric_IsNeverPutInTheUrl()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"id\":\"10003\"}");
        await Publish(handler, Request(Jira(), svg: null), State("../../evil"));
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42/comment", handler.LastRequest.Uri!.ToString());
    }

    [Fact]
    public async Task DescriptionSection_ReplacesTheSection_AndKeepsTheRest()
    {
        var adapter = new JiraAdfRoundTripAdapter();
        var old = adapter.Serialize(new WikiDiagramPayload("d-" + Marker, 1, "Old", "flowchart LR\n X", "1.8.0", Now, null, null, null), new WikiSerializeOptions());
        var description = old.Replace("\"content\":[", "\"content\":[{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":\"Keep\"}]},", StringComparison.Ordinal);
        var issue = "{\"fields\":{\"description\":" + description + ",\"updated\":\"2027-01-01T10:00:00.000+0000\"}}";
        var handler = new FakeHttpMessageHandler().RespondJson(issue).RespondText("", HttpStatusCode.NoContent);

        var result = await Publish(handler, Request(Jira(JiraPublishTarget.DescriptionSection), svg: null));
        Assert.True(result.Success, result.Message);
        Assert.False(result.Created);
        Assert.Null(result.RemoteObjectId);
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42?fields=description,updated", handler.Requests[0].Uri!.ToString());
        var put = handler.Requests[1];
        Assert.Equal(HttpMethod.Put, put.Method);
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42", put.Uri!.ToString());
        var newDescription = put.Json!.Value.GetProperty("fields").GetProperty("description");
        Assert.Equal("Keep", newDescription.GetProperty("content")[0].GetProperty("content")[0].GetProperty("text").GetString());
        var block = Assert.Single(adapter.Extract(newDescription.GetRawText()));
        Assert.Equal(Source, block.Source);
    }

    [Fact]
    public async Task DescriptionSection_EmptyDescription_IsCreated()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"fields\":{\"description\":null}}").RespondText("", HttpStatusCode.NoContent);
        var result = await Publish(handler, Request(Jira(JiraPublishTarget.DescriptionSection), svg: null));
        Assert.True(result.Success, result.Message);
        Assert.True(result.Created);
    }

    [Fact]
    public async Task Png_IsAttached_ReplacingThePreviousCopy()
    {
        var png = PptxDeckBuilderServiceTests.FakePng(10, 10);
        var fileName = "mdd-d-" + Marker + ".png";
        var handler = new FakeHttpMessageHandler()
            .RespondJson("{\"fields\":{\"attachment\":[{\"id\":\"500\",\"filename\":\"other.png\"},{\"id\":\"501\",\"filename\":\"" + fileName + "\"}]}}")
            .RespondText("", HttpStatusCode.NoContent)
            .RespondJson("[{\"id\":\"502\",\"filename\":\"" + fileName + "\"}]")
            .RespondJson("{\"id\":\"10001\"}");
        var result = await Publish(handler, Request(Jira(), svg: null, png: png));

        Assert.True(result.Success, result.Message);
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42?fields=attachment", handler.Requests[0].Uri!.ToString());
        Assert.Equal(HttpMethod.Delete, handler.Requests[1].Method);
        Assert.Equal(Base + "/rest/api/3/attachment/501", handler.Requests[1].Uri!.ToString());
        var upload = handler.Requests[2];
        Assert.Equal(HttpMethod.Post, upload.Method);
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42/attachments", upload.Uri!.ToString());
        Assert.Equal("no-check", upload.Header("X-Atlassian-Token"));
        Assert.StartsWith("multipart/form-data", upload.Header("Content-Type"));
        Assert.Contains(fileName, upload.Body);
        Assert.Contains("Rendered image: " + fileName, handler.Requests[3].Body);
        Assert.Null(handler.Requests[3].Header("X-Atlassian-Token"));
    }

    [Fact]
    public async Task Redirect_IsAnError_NotFollowed()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://evil.example/steal");
            return response;
        });
        var result = await Publish(handler, Request(Jira(), svg: null));
        Assert.False(result.Success);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    public async Task ConflictOrPrecondition_IsRetriedOnce(HttpStatusCode status)
    {
        var ok = new FakeHttpMessageHandler().RespondJson("{}", status).RespondJson("{\"id\":\"10001\"}");
        Assert.True((await Publish(ok, Request(Jira(), svg: null))).Success);
        Assert.Equal(2, ok.Requests.Count);

        var twice = new FakeHttpMessageHandler().RespondJson("{}", status);
        var failed = await Publish(twice, Request(Jira(), svg: null));
        Assert.False(failed.Success);
        Assert.Equal(PublishErrorKind.Conflict, failed.ErrorKind);
        Assert.Equal(2, twice.Requests.Count);
    }

    [Fact]
    public async Task DescriptionConflict_ReReadsTheIssue()
    {
        var issue = "{\"fields\":{\"description\":null}}";
        var handler = new FakeHttpMessageHandler().RespondJson(issue).RespondJson("{}", HttpStatusCode.Conflict).RespondJson(issue).RespondText("", HttpStatusCode.NoContent);
        var result = await Publish(handler, Request(Jira(JiraPublishTarget.DescriptionSection), svg: null));
        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Put, HttpMethod.Get, HttpMethod.Put }, handler.Requests.Select(r => r.Method));
    }

    [Fact]
    public async Task Token_NeverAppearsInMessages()
    {
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(Email + ":" + AtlassianToken));
        var handler = new FakeHttpMessageHandler().RespondJson("{\"errorMessages\":[\"bad token " + AtlassianToken + " / " + basic + "\"]}", HttpStatusCode.BadRequest);
        var result = await Publish(handler, Request(Jira(), svg: null));
        Assert.False(result.Success);
        Assert.DoesNotContain(AtlassianToken, result.Message);
        Assert.DoesNotContain(basic, result.Message);

        var test = await Client(new FakeHttpMessageHandler().RespondJson("{\"errorMessages\":[\"" + AtlassianToken + "\"]}", HttpStatusCode.Unauthorized))
            .TestConnectionAsync(Jira(), AtlassianToken, CancellationToken.None);
        Assert.False(test.Success);
        Assert.Equal(PublishErrorKind.Unauthorized, test.ErrorKind);
        Assert.DoesNotContain(AtlassianToken, test.Message);
    }

    [Fact]
    public async Task MissingToken_AndInvalidProfile_MakeNoCalls()
    {
        var handler = new FakeHttpMessageHandler();
        var noToken = await Client(handler).PublishAsync(Request(Jira(), svg: null), null, " ", CancellationToken.None);
        Assert.Equal(PublishErrorKind.MissingToken, noToken.ErrorKind);
        var bad = await Publish(handler, Request(Jira() with { IssueKey = "not a key" }, svg: null));
        Assert.Equal(PublishErrorKind.InvalidConfig, bad.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_ReadsTheIssueSummary()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"key\":\"ARCH-42\",\"fields\":{\"summary\":\"Payments\"}}");
        var result = await Client(handler).TestConnectionAsync(Jira(), AtlassianToken, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.Equal("Connected to Jira. Issue ARCH-42 \"Payments\".", result.Message);
        Assert.Equal(Base + "/rest/api/3/issue/ARCH-42?fields=summary", handler.LastRequest.Uri!.ToString());
    }

    [Fact]
    public void DryRun_IsPure_AndRedactsAuth()
    {
        var dry = Client(new FakeHttpMessageHandler()).BuildDryRun(Request(Jira(), svg: null, png: PptxDeckBuilderServiceTests.FakePng(4, 4)), State("10001"));
        Assert.True(dry.IsValid, dry.Error);
        Assert.Equal(new[] { "GET", "POST", "PUT" }, dry.Calls.Select(c => c.Method));
        Assert.All(dry.Calls, c => Assert.Contains(c.Headers, h => h.Key == "Authorization" && h.Value == AiSecretRedactor.Placeholder));
        Assert.Contains(dry.Calls[1].Headers, h => h.Key == "X-Atlassian-Token" && h.Value == "no-check");
        var description = Client(new FakeHttpMessageHandler()).BuildDryRun(Request(Jira(JiraPublishTarget.DescriptionSection), svg: null), null);
        Assert.Equal(new[] { "GET", "PUT" }, description.Calls.Select(c => c.Method));
    }
}
