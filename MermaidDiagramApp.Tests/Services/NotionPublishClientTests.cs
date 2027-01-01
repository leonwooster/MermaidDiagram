using System.Net;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class NotionPublishClientTests
{
    private const string Api = "https://api.notion.com/v1";

    private static object Block(string id, string type, string text = "") => new Dictionary<string, object>
    {
        ["object"] = "block",
        ["id"] = id,
        ["type"] = type,
        [type] = new { rich_text = new[] { new { type = "text", plain_text = text, text = new { content = text } } } },
    };

    private static string Children(bool hasMore = false, string? cursor = null, params object[] blocks) =>
        JsonSerializer.Serialize(new { @object = "list", results = blocks, has_more = hasMore, next_cursor = cursor });

    private static string MarkerText => "🧜 System Overview — synced · mermaid-diagram-sync:" + Marker;

    private const string Appended = "{\"results\":[{\"id\":\"new-callout\",\"type\":\"callout\"},{\"id\":\"new-code\",\"type\":\"code\"}]}";

    private static NotionPublishClient Client(FakeHttpMessageHandler handler) => new(handler);

    private static Task<PublishResult> Publish(FakeHttpMessageHandler handler, PublishRequest? request = null, PublishFileState? state = null) =>
        Client(handler).PublishAsync(request ?? Request(Notion()), state, NotionToken, CancellationToken.None);

    [Fact]
    public async Task EmptyPage_AppendsCalloutAndCode()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        var result = await Publish(handler);
        Assert.True(result.Success, result.Message);
        Assert.True(result.Created);
        Assert.Equal($"{Api}/blocks/{NotionCanonical}/children?page_size=100", handler.Requests[0].Uri!.ToString());
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Equal($"{Api}/blocks/{NotionCanonical}/children", handler.Requests[1].Uri!.ToString());
        var children = handler.Requests[1].Json!.Value.GetProperty("children");
        Assert.Equal(2, children.GetArrayLength());
        Assert.Equal("callout", children[0].GetProperty("type").GetString());
        Assert.Equal("code", children[1].GetProperty("type").GetString());
        Assert.Equal("new-code", result.RemoteObjectId);
    }

    [Fact]
    public async Task Callout_HasEmojiIcon_AndMarkerText()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        await Publish(handler);
        var callout = handler.Requests[1].Json!.Value.GetProperty("children")[0].GetProperty("callout");
        Assert.Equal("🧜", callout.GetProperty("icon").GetProperty("emoji").GetString());
        var text = callout.GetProperty("rich_text")[0].GetProperty("text").GetProperty("content").GetString()!;
        Assert.StartsWith("🧜 System Overview — synced from MermaidDiagram 1.8.0 · 2027-01-01 10:45 UTC · sha256:", text);
        Assert.EndsWith("mermaid-diagram-sync:" + Marker, text);
    }

    [Fact]
    public async Task CodeBlock_IsMermaidLanguage_WithSource()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        await Publish(handler);
        var code = handler.Requests[1].Json!.Value.GetProperty("children")[1].GetProperty("code");
        Assert.Equal("mermaid", code.GetProperty("language").GetString());
        Assert.Equal(Source, code.GetProperty("rich_text")[0].GetProperty("text").GetProperty("content").GetString());
    }

    [Fact]
    public async Task MetadataOff_UsesMarkerParagraph()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        await Publish(handler, Request(Notion() with { IncludeMetadata = false }));
        var first = handler.Requests[1].Json!.Value.GetProperty("children")[0];
        Assert.Equal("paragraph", first.GetProperty("type").GetString());
        Assert.Equal("mermaid-diagram-sync:" + Marker, first.GetProperty("paragraph").GetProperty("rich_text")[0].GetProperty("text").GetProperty("content").GetString());
    }

    [Fact]
    public async Task MarkerFound_PatchesCodeThenCallout()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Children(false, null, Block("intro", "paragraph", "Hello"), Block("callout-1", "callout", MarkerText), Block("code-1", "code", "old"), Block("tail", "paragraph", "bye")))
            .RespondJson("{}")
            .RespondJson("{}");
        var result = await Publish(handler);
        Assert.True(result.Success, result.Message);
        Assert.False(result.Created);
        Assert.Equal($"{Api}/blocks/code-1", handler.Requests[1].Uri!.ToString());
        Assert.Equal("mermaid", handler.Requests[1].Json!.Value.GetProperty("code").GetProperty("language").GetString());
        Assert.Equal($"{Api}/blocks/callout-1", handler.Requests[2].Uri!.ToString());
        Assert.True(handler.Requests[2].Json!.Value.TryGetProperty("callout", out _));
        Assert.Equal("code-1", result.RemoteObjectId);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task MarkerParagraph_IsPatchedAsParagraph()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Children(false, null, Block("p-1", "paragraph", "mermaid-diagram-sync:" + Marker), Block("code-1", "code", "old")))
            .RespondJson("{}")
            .RespondJson("{}");
        await Publish(handler, Request(Notion() with { IncludeMetadata = false }));
        Assert.True(handler.Requests[2].Json!.Value.TryGetProperty("paragraph", out _));
    }

    [Fact]
    public async Task MarkerWithoutCodeSibling_AppendsNewPair()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Children(false, null, Block("callout-1", "callout", MarkerText), Block("x", "paragraph", "user text")))
            .RespondJson(Appended);
        var result = await Publish(handler);
        Assert.True(result.Created);
        Assert.Equal($"{Api}/blocks/{NotionCanonical}/children", handler.LastRequest.Uri!.ToString());
    }

    [Fact]
    public async Task MarkerAsLastBlock_AppendsNewPair()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children(false, null, Block("callout-1", "callout", MarkerText))).RespondJson(Appended);
        var result = await Publish(handler);
        Assert.True(result.Created);
    }

    [Fact]
    public async Task OtherMarker_IsIgnored()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Children(false, null, Block("c", "callout", "mermaid-diagram-sync:zzzzzzzzzzzz"), Block("k", "code", "x")))
            .RespondJson(Appended);
        var result = await Publish(handler);
        Assert.True(result.Created);
    }

    [Fact]
    public async Task MarkerInCodeBlock_IsNotAMarker()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Children(false, null, Block("k0", "code", "mermaid-diagram-sync:" + Marker), Block("k1", "code", "x")))
            .RespondJson(Appended);
        var result = await Publish(handler);
        Assert.True(result.Created);
    }

    [Fact]
    public async Task Pagination_UsesStartCursor()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Children(true, "cursor-2", Block("a", "paragraph", "one")))
            .RespondJson(Children(false, null, Block("callout-1", "callout", MarkerText), Block("code-1", "code", "x")))
            .RespondJson("{}")
            .RespondJson("{}");
        var result = await Publish(handler);
        Assert.False(result.Created);
        Assert.Equal($"{Api}/blocks/{NotionCanonical}/children?page_size=100&start_cursor=cursor-2", handler.Requests[1].Uri!.ToString());
    }

    [Fact]
    public async Task Pagination_StopsAfterTenPages()
    {
        var handler = new FakeHttpMessageHandler();
        for (var i = 0; i < 10; i++) handler.RespondJson(Children(true, "c" + i, Block("b" + i, "paragraph", "x")));
        handler.RespondJson(Appended);
        await Publish(handler);
        Assert.Equal(10, handler.Requests.Count(r => r.Method == HttpMethod.Get));
        Assert.Equal(11, handler.Requests.Count);
    }

    [Fact]
    public void Chunk_SplitsAt2000()
    {
        var chunks = NotionPublishClient.Chunk(new string('a', 4500));
        Assert.Equal(new[] { 2000, 2000, 500 }, chunks.Select(c => c.Length));
    }

    [Fact]
    public void Chunk_DoesNotSplitSurrogatePairs()
    {
        var text = new string('a', 1999) + "😀" + "b";
        var chunks = NotionPublishClient.Chunk(text);
        Assert.Equal(1999, chunks[0].Length);
        Assert.StartsWith("😀", chunks[1]);
        Assert.Equal(text, string.Concat(chunks));
    }

    [Fact]
    public void Chunk_Empty_IsOneEmptyChunk() => Assert.Single(NotionPublishClient.Chunk(""));

    [Fact]
    public async Task LongSource_IsSentInChunks()
    {
        var source = "graph TD\n" + new string('x', 5000);
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        await Publish(handler, Request(Notion(), source: source));
        var rich = handler.LastRequest.Json!.Value.GetProperty("children")[1].GetProperty("code").GetProperty("rich_text");
        Assert.Equal(3, rich.GetArrayLength());
        Assert.All(rich.EnumerateArray(), r => Assert.True(r.GetProperty("text").GetProperty("content").GetString()!.Length <= 2000));
    }

    [Fact]
    public async Task Over100Chunks_IsRefused_WithoutRequests()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await Publish(handler, Request(Notion(), source: new string('x', 200_001)));
        Assert.False(result.Success);
        Assert.Equal(PublishErrorKind.PayloadTooLarge, result.ErrorKind);
        Assert.Contains("too long for Notion", result.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Headers_IncludeNotionVersion_AndBearer()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        await Publish(handler);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("2022-06-28", r.Header("Notion-Version"));
            Assert.Equal("Bearer " + NotionToken, r.Header("Authorization"));
            Assert.StartsWith("https://api.notion.com/v1/", r.Uri!.ToString());
        });
    }

    [Fact]
    public async Task PageUrlInput_IsCanonicalized()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        var profile = Notion() with { PageId = "https://www.notion.so/acme/Architecture-0123456789abcdef0123456789abcdef" };
        var result = await Publish(handler, Request(profile));
        Assert.Contains(NotionCanonical, handler.Requests[0].Uri!.ToString());
        Assert.Equal("https://www.notion.so/0123456789abcdef0123456789abcdef", result.RemoteUrl);
    }

    [Fact]
    public async Task NotFound_ExplainsSharing()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"object\":\"error\",\"status\":404,\"code\":\"object_not_found\",\"message\":\"Could not find block\"}", HttpStatusCode.NotFound);
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.NotFound, result.ErrorKind);
        Assert.Contains("isn't shared with this page", result.Message);
    }

    [Fact]
    public async Task RateLimited_HasRetryAfter()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var r = Json("{\"message\":\"rate limited\"}", (HttpStatusCode)429);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(3));
            return r;
        });
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.RateLimited, result.ErrorKind);
        Assert.Equal(TimeSpan.FromSeconds(3), result.RetryAfter);
    }

    [Fact]
    public async Task Unauthorized_IsMapped()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":\"API token is invalid.\"}", HttpStatusCode.Unauthorized);
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.Unauthorized, result.ErrorKind);
    }

    [Fact]
    public async Task ValidationError400_IsInvalidConfig_WithDetail()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson("{\"message\":\"body failed validation\"}", HttpStatusCode.BadRequest);
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Contains("body failed validation", result.Message);
    }

    [Fact]
    public async Task PatchCodeFailure_StopsBeforeCallout()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Children(false, null, Block("callout-1", "callout", MarkerText), Block("code-1", "code", "x")))
            .RespondJson("{}", HttpStatusCode.Conflict);
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.Conflict, result.ErrorKind);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task MissingResults_IsUnexpected()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"object\":\"list\"}");
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
    }

    [Fact]
    public async Task InvalidPageId_NoRequests()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await Publish(handler, Request(Notion() with { PageId = "nope" }));
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task MissingToken_NoRequests()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await Client(handler).PublishAsync(Request(Notion()), null, "", CancellationToken.None);
        Assert.Equal(PublishErrorKind.MissingToken, result.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_ReadsPageTitle()
    {
        var page = "{\"object\":\"page\",\"url\":\"https://www.notion.so/x\",\"properties\":{\"Name\":{\"type\":\"title\",\"title\":[{\"plain_text\":\"Architecture\"},{\"plain_text\":\" Notes\"}]}}}";
        var handler = new FakeHttpMessageHandler().RespondJson(page);
        var result = await Client(handler).TestConnectionAsync(Notion(), NotionToken, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.Contains("Architecture Notes", result.Message);
        Assert.Equal($"{Api}/pages/{NotionCanonical}", handler.LastRequest.Uri!.ToString());
    }

    [Fact]
    public async Task SvgIsNotRequired()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Children()).RespondJson(Appended);
        var result = await Publish(handler, Request(Notion(), svg: null));
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void Factory_CreatesNotionClient() =>
        Assert.IsType<NotionPublishClient>(PublishProviderClientFactory.Create(PublishProviderKind.Notion, new FakeHttpMessageHandler()));
}
