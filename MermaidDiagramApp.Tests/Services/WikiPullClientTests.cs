using System.Net;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 read-only wiki pulls (§5.6): Confluence / Notion / Jira GET shapes, paging caps, gates. Offline only.</summary>
public sealed class WikiPullClientTests
{
    private static PublishFileState State(string? remoteId) =>
        new("p-x", "/ws/a.md", 0, Marker, null, remoteId, null, "h", Now, null, Now);

    private static WikiDiagramPayload Payload(string source = Source) =>
        new("d-" + Marker, 1, "System Overview", source, "2.1.0", Now, "architecture.md", null, null);

    [Fact]
    public async Task Confluence_ReadsStorageAndVersion()
    {
        var storage = new ConfluenceRoundTripAdapter().Serialize(Payload(), new WikiSerializeOptions());
        var page = JsonSerializer.Serialize(new
        {
            id = "12345",
            body = new { storage = new { value = storage } },
            version = new { number = 7, when = "2027-01-01T09:30:00.000Z", by = new { displayName = "Ada" } }
        });
        var handler = new FakeHttpMessageHandler().RespondJson(page);
        IWikiPullClient client = new ConfluencePublishClient(PublishProviderKind.ConfluenceCloud, handler);
        var result = await client.PullAsync(ConfluenceCloud(), AtlassianToken, null, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(WikiFormat.ConfluenceStorage, result.Format);
        Assert.Equal(7, result.RemoteVersion);
        Assert.Equal("Ada", result.LastModifiedBy);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 9, 30, 0, TimeSpan.Zero), result.LastModifiedUtc);
        Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345?expand=body.storage,version", handler.LastRequest.Uri!.ToString());
        Assert.Equal(HttpMethod.Get, handler.LastRequest.Method);
        var block = Assert.Single(WikiAdapterRegistry.For(result.Format).Extract(result.RawDocument!));
        Assert.Equal(WikiDriftState.InSync, WikiDriftClassifier.Classify(block, Source).State);
    }

    [Fact]
    public async Task Notion_ConcatenatesPages_UpToTheCap()
    {
        var code = JsonDocument.Parse(new NotionRoundTripAdapter().Serialize(Payload(), new WikiSerializeOptions())).RootElement.GetProperty("children")[1].Clone();
        string Page(bool more, object? block = null) => JsonSerializer.Serialize(new
        {
            results = block == null ? Array.Empty<object>() : new[] { block },
            has_more = more,
            next_cursor = more ? "cur" : null
        });
        var handler = new FakeHttpMessageHandler().RespondJson(Page(true, new { type = "paragraph", paragraph = new { rich_text = Array.Empty<object>() } })).RespondJson(Page(false, code));
        IWikiPullClient client = new NotionPublishClient(handler);
        var result = await client.PullAsync(Notion(), NotionToken, null, CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal($"https://api.notion.com/v1/blocks/{NotionCanonical}/children?page_size=100&start_cursor=cur", handler.Requests[1].Uri!.ToString());
        Assert.Equal(2, JsonDocument.Parse(result.RawDocument!).RootElement.GetProperty("results").GetArrayLength());
        Assert.Equal(Source, Assert.Single(new NotionRoundTripAdapter().Extract(result.RawDocument!)).Source);

        var endless = new FakeHttpMessageHandler().RespondJson(Page(true));
        await new NotionPublishClient(endless).PullAsync(Notion(), NotionToken, null, CancellationToken.None);
        Assert.Equal(NotionPublishClient.MaxPages, endless.Requests.Count);
        Assert.Equal("2022-06-28", endless.LastRequest.Header("Notion-Version"));
    }

    [Fact]
    public async Task Jira_Comment_ByStoredId()
    {
        var adf = new JiraAdfRoundTripAdapter().Serialize(Payload(), new WikiSerializeOptions());
        var handler = new FakeHttpMessageHandler().RespondJson("{\"id\":\"10001\",\"body\":" + adf + ",\"updated\":\"2027-01-01T10:00:00.000+0000\",\"updateAuthor\":{\"displayName\":\"Bo\"}}");
        IWikiPullClient client = new JiraPublishClient(handler);
        var result = await client.PullAsync(JiraPublishClientTests.Jira(), AtlassianToken, State("10001"), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal(JiraPublishClientTests.Base + "/rest/api/3/issue/ARCH-42/comment/10001", handler.LastRequest.Uri!.ToString());
        Assert.Equal("Bo", result.LastModifiedBy);
        Assert.Equal("10001", result.RemoteObjectId);
        Assert.Equal(Source, Assert.Single(new JiraAdfRoundTripAdapter().Extract(result.RawDocument!)).Source);
    }

    [Fact]
    public async Task Jira_NothingPublished_OrDeleted_GivesNoDocument()
    {
        var handler = new FakeHttpMessageHandler();
        var none = await new JiraPublishClient(handler).PullAsync(JiraPublishClientTests.Jira(), AtlassianToken, null, CancellationToken.None);
        Assert.True(none.Success);
        Assert.Null(none.RawDocument);
        Assert.Empty(handler.Requests);
        Assert.Equal(WikiDriftState.Missing, WikiDriftClassifier.ClassifyDocument(Array.Empty<WikiExtractedDiagram>(), "d-" + Marker, Source).State);

        var deleted = await new JiraPublishClient(new FakeHttpMessageHandler().RespondJson("{}", HttpStatusCode.NotFound))
            .PullAsync(JiraPublishClientTests.Jira(), AtlassianToken, State("10001"), CancellationToken.None);
        Assert.True(deleted.Success);
        Assert.Null(deleted.RawDocument);
    }

    [Fact]
    public async Task Jira_Description()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"fields\":{\"description\":{\"type\":\"doc\",\"version\":1,\"content\":[]},\"updated\":\"2027-01-01T10:00:00.000+0000\"}}");
        var result = await new JiraPublishClient(handler).PullAsync(JiraPublishClientTests.Jira(JiraPublishTarget.DescriptionSection), AtlassianToken, null, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.Contains("\"doc\"", result.RawDocument);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), result.LastModifiedUtc);
    }

    [Fact]
    public async Task MissingSecret_MakesNoCall_AndErrorsAreRedacted()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await new ConfluencePublishClient(PublishProviderKind.ConfluenceCloud, handler).PullAsync(ConfluenceCloud(), "", null, CancellationToken.None);
        Assert.Equal(PublishErrorKind.MissingToken, result.ErrorKind);
        Assert.Empty(handler.Requests);

        var leaky = new FakeHttpMessageHandler().RespondJson("{\"message\":\"nope " + NotionToken + "\"}", HttpStatusCode.Unauthorized);
        var failed = await new NotionPublishClient(leaky).PullAsync(Notion(), NotionToken, null, CancellationToken.None);
        Assert.False(failed.Success);
        Assert.Equal(PublishErrorKind.Unauthorized, failed.ErrorKind);
        Assert.DoesNotContain(NotionToken, failed.Message);
    }

    [Fact]
    public async Task Pull_IsReadOnly()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(ConfluencePage(3));
        await new ConfluencePublishClient(PublishProviderKind.ConfluenceCloud, handler).PullAsync(ConfluenceCloud(), AtlassianToken, State("att1"), CancellationToken.None);
        Assert.All(handler.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public void Factory_AndGates()
    {
        var handler = new FakeHttpMessageHandler();
        Assert.IsType<ConfluencePublishClient>(PublishProviderClientFactory.CreatePullClient(PublishProviderKind.ConfluenceServer, handler));
        Assert.IsType<NotionPublishClient>(PublishProviderClientFactory.CreatePullClient(PublishProviderKind.Notion, handler));
        Assert.IsType<JiraPublishClient>(PublishProviderClientFactory.CreatePullClient(PublishProviderKind.JiraCloud, handler));
        Assert.Null(PublishProviderClientFactory.CreatePullClient(PublishProviderKind.GitHubPullRequest, handler));

        Assert.Null(WikiRestSyncGate.Check(DistributionPolicy.Standalone, JiraPublishClientTests.Jira(), AtlassianToken));
        Assert.Null(WikiRestSyncGate.Check(DistributionPolicy.MicrosoftStore, Notion(), NotionToken));
        Assert.NotNull(WikiRestSyncGate.Check(DistributionPolicy.Standalone, Notion(), null));
        Assert.NotNull(WikiRestSyncGate.Check(DistributionPolicy.Standalone, GitHub(), GitHubToken));
        Assert.NotNull(WikiRestSyncGate.Check(DistributionPolicy.Standalone with { AllowsWikiRestSync = false }, Notion(), NotionToken));
        Assert.NotNull(WikiRestSyncGate.Check(DistributionPolicy.Standalone, JiraPublishClientTests.Jira() with { BaseUrl = "http://example.atlassian.net" }, AtlassianToken));
    }
}
