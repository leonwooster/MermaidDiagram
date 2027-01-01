using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class ConfluencePublishClientTests
{
    private static ConfluencePublishClient Cloud(FakeHttpMessageHandler handler) => new(PublishProviderKind.ConfluenceCloud, handler);
    private static ConfluencePublishClient Server(FakeHttpMessageHandler handler) => new(PublishProviderKind.ConfluenceServer, handler);

    private static Task<PublishResult> PublishCloud(FakeHttpMessageHandler handler, PublishRequest? request = null, PublishFileState? state = null) =>
        Cloud(handler).PublishAsync(request ?? Request(ConfluenceCloud()), state, AtlassianToken, CancellationToken.None);

    private static string PutStorage(FakeHttpMessageHandler handler) =>
        handler.Requests.Last(r => r.Method == HttpMethod.Put).Json!.Value.GetProperty("body").GetProperty("storage").GetProperty("value").GetString()!;

    [Fact]
    public async Task HappyPath_MakesFourCallsInOrder()
    {
        var handler = ConfluenceHappyPath();
        var result = await PublishCloud(handler);
        Assert.True(result.Success, result.Message);
        Assert.Collection(handler.Requests,
            r => { Assert.Equal(HttpMethod.Get, r.Method); Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345?expand=body.storage,version,title", r.Uri!.ToString()); },
            r => { Assert.Equal(HttpMethod.Get, r.Method); Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345/child/attachment?filename=mdd-a1b2c3d4e5f6.svg", r.Uri!.ToString()); },
            r => { Assert.Equal(HttpMethod.Post, r.Method); Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345/child/attachment", r.Uri!.ToString()); },
            r => { Assert.Equal(HttpMethod.Put, r.Method); Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345", r.Uri!.ToString()); });
    }

    [Fact]
    public async Task Cloud_UsesBasicAuth_WithEmailAndToken()
    {
        var handler = ConfluenceHappyPath();
        await PublishCloud(handler);
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("dev@acme.com:" + AtlassianToken));
        Assert.All(handler.Requests, r => Assert.Equal(expected, r.Header("Authorization")));
    }

    [Fact]
    public async Task Server_UsesBearerPat()
    {
        var handler = ConfluenceHappyPath();
        var result = await Server(handler).PublishAsync(Request(ConfluenceServer()), null, ServerPat, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.All(handler.Requests, r => Assert.Equal("Bearer " + ServerPat, r.Header("Authorization")));
        Assert.StartsWith("https://confluence.acme.com/rest/api/content/777", handler.Requests[0].Uri!.ToString());
    }

    [Fact]
    public async Task Upload_IsMultipart_WithFileField_MinorEdit_AndAtlassianTokenHeader()
    {
        var handler = ConfluenceHappyPath();
        await PublishCloud(handler);
        var upload = handler.Requests[2];
        Assert.Equal("no-check", upload.Header("X-Atlassian-Token"));
        Assert.StartsWith("multipart/form-data", upload.Header("Content-Type"));
        Assert.Contains("name=file", upload.Body);
        Assert.Contains("filename=mdd-a1b2c3d4e5f6.svg", upload.Body);
        Assert.Contains("image/svg+xml", upload.Body);
        Assert.Contains("name=minorEdit", upload.Body);
        Assert.Contains("<rect", upload.Body);
    }

    [Fact]
    public async Task OnlyUploadCarriesAtlassianTokenHeader()
    {
        var handler = ConfluenceHappyPath();
        await PublishCloud(handler);
        Assert.Null(handler.Requests[0].Header("X-Atlassian-Token"));
        Assert.Null(handler.Requests[3].Header("X-Atlassian-Token"));
    }

    [Fact]
    public async Task ExistingAttachment_IsUpdatedViaDataEndpoint()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(ConfluencePage(3))
            .RespondJson(Attachment("att555"))
            .RespondJson("{\"id\":\"att555\",\"title\":\"mdd-a1b2c3d4e5f6.svg\"}")
            .RespondJson(ConfluencePage(4));
        var result = await PublishCloud(handler);
        Assert.True(result.Success, result.Message);
        Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345/child/attachment/att555/data", handler.Requests[2].Uri!.ToString());
        Assert.Equal("att555", result.RemoteObjectId);
    }

    [Fact]
    public async Task Put_SendsVersionNPlusOne_UnchangedTitle_AndStorageRepresentation()
    {
        var handler = ConfluenceHappyPath(version: 14);
        var result = await PublishCloud(handler);
        var json = handler.Requests[3].Json!.Value;
        Assert.Equal(15, json.GetProperty("version").GetProperty("number").GetInt32());
        Assert.Equal("Diagram synced from MermaidDiagram", json.GetProperty("version").GetProperty("message").GetString());
        Assert.Equal("Architecture", json.GetProperty("title").GetString());
        Assert.Equal("page", json.GetProperty("type").GetString());
        Assert.Equal("12345", json.GetProperty("id").GetString());
        Assert.Equal("storage", json.GetProperty("body").GetProperty("storage").GetProperty("representation").GetString());
        Assert.Equal(15, result.RemoteVersion);
    }

    [Fact]
    public async Task NewSection_IsAppended_AndReportedAsCreated()
    {
        var handler = ConfluenceHappyPath(storage: "<p>Intro</p>");
        var result = await PublishCloud(handler);
        var storage = PutStorage(handler);
        Assert.StartsWith("<p>Intro</p>", storage);
        Assert.Contains("mermaid-diagram-sync-a1b2c3d4e5f6-start", storage);
        Assert.True(result.Created);
    }

    [Fact]
    public async Task ExistingSection_IsReplaced_NotDuplicated()
    {
        var old = ConfluenceStorageBuilder.BuildSection(Marker, "Old", "mdd-a1b2c3d4e5f6.svg", "graph TD\n OLDNODE", true, "1.7.0", Now, new string('0', 64));
        var handler = ConfluenceHappyPath(storage: "<p>Intro</p>" + old + "<p>Outro</p>");
        var result = await PublishCloud(handler);
        var storage = PutStorage(handler);
        Assert.False(result.Created);
        Assert.DoesNotContain("OLDNODE", storage);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(storage, "a1b2c3d4e5f6-start"));
        Assert.EndsWith("<p>Outro</p>", storage);
    }

    [Fact]
    public async Task Conflict_RereadsAndRetriesOnce()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(ConfluencePage(14))
            .RespondJson(NoAttachments)
            .RespondJson(AttachmentCreated)
            .RespondJson("{\"message\":\"Version conflict\"}", HttpStatusCode.Conflict)
            .RespondJson(ConfluencePage(15, "<p>Edited meanwhile</p>"))
            .RespondJson(ConfluencePage(16));
        var result = await PublishCloud(handler);
        Assert.True(result.Success, result.Message);
        Assert.Equal(6, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[4].Method);
        Assert.Equal(16, handler.Requests[5].Json!.Value.GetProperty("version").GetProperty("number").GetInt32());
        Assert.StartsWith("<p>Edited meanwhile</p>", PutStorage(handler));
        Assert.Equal(16, result.RemoteVersion);
    }

    [Fact]
    public async Task Conflict_Twice_GivesUp()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(ConfluencePage(14))
            .RespondJson(NoAttachments)
            .RespondJson(AttachmentCreated)
            .RespondJson("{}", HttpStatusCode.Conflict)
            .RespondJson(ConfluencePage(15))
            .RespondJson("{}", HttpStatusCode.Conflict);
        var result = await PublishCloud(handler);
        Assert.False(result.Success);
        Assert.Equal(PublishErrorKind.Conflict, result.ErrorKind);
        Assert.Contains("Retried once", result.Message);
        Assert.Equal(6, handler.Requests.Count);
    }

    [Fact]
    public async Task DamagedSection_FailsWithoutPut()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(ConfluencePage(2, "<p>x</p>" + ConfluenceStorageBuilder.Anchor(Marker, start: true)))
            .RespondJson(NoAttachments)
            .RespondJson(AttachmentCreated);
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.Contains("damaged", result.Message);
        Assert.DoesNotContain(handler.Requests, r => r.Method == HttpMethod.Put);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, PublishErrorKind.Unauthorized, "e-mail and API token")]
    [InlineData(HttpStatusCode.Forbidden, PublishErrorKind.Forbidden, "12345")]
    [InlineData(HttpStatusCode.NotFound, PublishErrorKind.NotFound, "page 12345 not found")]
    [InlineData(HttpStatusCode.BadRequest, PublishErrorKind.InvalidConfig, "HTTP 400")]
    [InlineData(HttpStatusCode.InternalServerError, PublishErrorKind.ServerError, "HTTP 500")]
    [InlineData(HttpStatusCode.BadGateway, PublishErrorKind.ServerError, "HTTP 502")]
    public async Task PageReadErrors_AreMapped(HttpStatusCode status, PublishErrorKind kind, string fragment)
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":\"nope\"}", status);
        var result = await PublishCloud(handler);
        Assert.False(result.Success);
        Assert.Equal(kind, result.ErrorKind);
        Assert.Contains(fragment, result.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task UploadTooLarge_MapsTo413()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(ConfluencePage(1))
            .RespondJson(NoAttachments)
            .RespondJson("{}", HttpStatusCode.RequestEntityTooLarge);
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.PayloadTooLarge, result.ErrorKind);
    }

    [Fact]
    public async Task RateLimit_ParsesRetryAfterSeconds()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var response = Json("{}", (HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.RateLimited, result.ErrorKind);
        Assert.Equal(TimeSpan.FromSeconds(7), result.RetryAfter);
        Assert.Contains("7 seconds", result.Message);
    }

    [Fact]
    public async Task Redirect_IsRefused()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://evil.example.com/steal");
            return response;
        });
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.Contains("redirected", result.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ResponseOverCap_IsRejected_Streaming()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => FakeHttpMessageHandler.LargeStreamingResponse(PublishHttpClientBase.MaxResponseBytes + 10));
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.Contains("4 MB", result.Message);
    }

    [Fact]
    public async Task MissingToken_MakesNoRequests()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await Cloud(handler).PublishAsync(Request(ConfluenceCloud()), null, "  ", CancellationToken.None);
        Assert.Equal(PublishErrorKind.MissingToken, result.ErrorKind);
        Assert.Contains("Eng Wiki", result.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task InvalidProfile_MakesNoRequests()
    {
        var handler = new FakeHttpMessageHandler();
        var request = Request(ConfluenceCloud() with { BaseUrl = "https://127.0.0.1/wiki" });
        var result = await PublishCloud(handler, request);
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task MissingSvg_IsInvalidConfig()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await PublishCloud(handler, Request(ConfluenceCloud(), svg: null));
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task PngFormat_UploadsPng()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(ConfluencePage(1))
            .RespondJson(NoAttachments)
            .RespondJson(AttachmentCreated)
            .RespondJson(ConfluencePage(2));
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var request = Request(ConfluenceCloud() with { AttachmentFormat = PublishAttachmentFormat.Png }, png: png);
        var result = await PublishCloud(handler, request);
        Assert.True(result.Success, result.Message);
        Assert.Contains("filename=mdd-a1b2c3d4e5f6.png", handler.Requests[2].Body);
        Assert.Contains("image/png", handler.Requests[2].Body);
        Assert.Contains("mdd-a1b2c3d4e5f6.png", PutStorage(handler));
    }

    [Fact]
    public async Task RemoteUrl_Cloud_UsesLinks()
    {
        var result = await PublishCloud(ConfluenceHappyPath());
        Assert.Equal("https://acme.atlassian.net/wiki/spaces/ENG/pages/12345/Architecture", result.RemoteUrl);
    }

    [Fact]
    public async Task RemoteUrl_Server_UsesViewPage()
    {
        var result = await Server(ConfluenceHappyPath()).PublishAsync(Request(ConfluenceServer()), null, ServerPat, CancellationToken.None);
        Assert.Equal("https://confluence.acme.com/pages/viewpage.action?pageId=777", result.RemoteUrl);
    }

    [Fact]
    public async Task SourceWithCdataTerminator_IsSplitInStorage()
    {
        var handler = ConfluenceHappyPath();
        await PublishCloud(handler, Request(ConfluenceCloud(), source: "graph TD\n A[\"x]]>y\"]"));
        Assert.Contains("x]]]]><![CDATA[>y", PutStorage(handler));
    }

    [Fact]
    public async Task TestConnection_ReadsPageOnly_AndReportsTitle()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(ConfluencePage(9));
        var result = await Cloud(handler).TestConnectionAsync(ConfluenceCloud(), AtlassianToken, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.Contains("Architecture", result.Message);
        Assert.Contains("version 9", result.Message);
        Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, handler.LastRequest.Method);
    }

    [Fact]
    public async Task TestConnection_Unauthorized()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}", HttpStatusCode.Unauthorized);
        var result = await Cloud(handler).TestConnectionAsync(ConfluenceCloud(), AtlassianToken, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Equal(PublishErrorKind.Unauthorized, result.ErrorKind);
    }

    [Fact]
    public async Task Timeout_IsToldApartFromCancel()
    {
        var handler = new FakeHttpMessageHandler { Delay = TimeSpan.FromSeconds(5) }.RespondJson("{}");
        var client = Cloud(handler);
        client.TimeoutOverride = TimeSpan.FromMilliseconds(50);
        var result = await client.PublishAsync(Request(ConfluenceCloud()), null, AtlassianToken, CancellationToken.None);
        Assert.Equal(PublishErrorKind.Timeout, result.ErrorKind);
    }

    [Fact]
    public async Task CallerCancel_IsCancelled()
    {
        var handler = new FakeHttpMessageHandler { Delay = TimeSpan.FromSeconds(5) }.RespondJson("{}");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var result = await Cloud(handler).PublishAsync(Request(ConfluenceCloud()), null, AtlassianToken, cts.Token);
        Assert.Equal(PublishErrorKind.Cancelled, result.ErrorKind);
    }

    [Fact]
    public async Task NetworkFailure_IsNetwork()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("No such host is known.") };
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.Network, result.ErrorKind);
        Assert.Contains("acme.atlassian.net", result.Message);
    }

    [Fact]
    public async Task Requests_CarryUserAgent_AndNoTokenInUrl()
    {
        var handler = ConfluenceHappyPath();
        await PublishCloud(handler);
        Assert.All(handler.Requests, r =>
        {
            Assert.StartsWith("MermaidDiagramApp/", r.Header("User-Agent"));
            Assert.DoesNotContain(AtlassianToken, r.Uri!.ToString());
        });
    }

    [Fact]
    public async Task PageWithoutVersion_IsUnexpectedResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"id\":\"12345\"}");
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
    }

    [Fact]
    public async Task InvalidJson_IsUnexpectedResponse()
    {
        var handler = new FakeHttpMessageHandler().RespondText("<html>login</html>", HttpStatusCode.OK, "text/html");
        var result = await PublishCloud(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.False(result.Success);
    }

    [Fact]
    public void Factory_CreatesConfluenceForBothKinds()
    {
        var handler = new FakeHttpMessageHandler();
        Assert.Equal(PublishProviderKind.ConfluenceCloud, PublishProviderClientFactory.Create(PublishProviderKind.ConfluenceCloud, handler).Kind);
        Assert.Equal(PublishProviderKind.ConfluenceServer, PublishProviderClientFactory.Create(PublishProviderKind.ConfluenceServer, handler).Kind);
        Assert.IsType<ConfluencePublishClient>(PublishProviderClientFactory.Create(PublishProviderKind.ConfluenceServer, handler));
    }
}
