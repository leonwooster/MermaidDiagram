using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class GitHubPrPublishClientTests
{
    private const string Api = "https://api.github.com";
    private static readonly string OurMarker = GitHubCommentBuilder.Marker(Marker);

    private static string Comments(int count, int markerAt = -1, long firstId = 1000, string? issueUrl = null) =>
        JsonSerializer.Serialize(Enumerable.Range(0, count).Select(i => new
        {
            id = firstId + i,
            body = i == markerAt ? OurMarker + "\n### old" : "LGTM " + i,
            html_url = $"https://github.com/acme/api/pull/42#issuecomment-{firstId + i}",
            issue_url = issueUrl ?? "https://api.github.com/repos/acme/api/issues/42",
        }));

    private static string Saved(long id = 987654) =>
        JsonSerializer.Serialize(new { id, html_url = $"https://github.com/acme/api/pull/42#issuecomment-{id}" });

    private static GitHubPrPublishClient Client(FakeHttpMessageHandler handler) => new(handler);

    private static Task<PublishResult> Publish(FakeHttpMessageHandler handler, PublishFileState? state = null, PublishRequest? request = null) =>
        Client(handler).PublishAsync(request ?? Request(GitHub()), state, GitHubToken, CancellationToken.None);

    private static PublishFileState Stored(string id) =>
        new("p-gith01", "/ws/a.md", 0, Marker, null, id, null, new string('1', 64), Now, null, Now);

    [Fact]
    public async Task NoExistingComment_ListsThenPosts()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(3)).RespondJson(Saved(), HttpStatusCode.Created);
        var result = await Publish(handler);
        Assert.True(result.Success, result.Message);
        Assert.True(result.Created);
        Assert.Equal($"{Api}/repos/acme/api/issues/42/comments?per_page=100&page=1", handler.Requests[0].Uri!.ToString());
        Assert.Equal(HttpMethod.Post, handler.Requests[1].Method);
        Assert.Equal($"{Api}/repos/acme/api/issues/42/comments", handler.Requests[1].Uri!.ToString());
        Assert.Equal("987654", result.RemoteObjectId);
        Assert.Equal("https://github.com/acme/api/pull/42#issuecomment-987654", result.RemoteUrl);
    }

    [Fact]
    public async Task MarkerFound_Patches()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(5, markerAt: 3)).RespondJson(Saved(1003));
        var result = await Publish(handler);
        Assert.True(result.Success, result.Message);
        Assert.False(result.Created);
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Equal($"{Api}/repos/acme/api/issues/comments/1003", handler.Requests[1].Uri!.ToString());
    }

    [Fact]
    public async Task Pagination_FollowsFullPages_UntilMarker()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(Comments(100, firstId: 1))
            .RespondJson(Comments(100, markerAt: 50, firstId: 101))
            .RespondJson(Saved(151));
        var result = await Publish(handler);
        Assert.True(result.Success, result.Message);
        Assert.EndsWith("page=2", handler.Requests[1].Uri!.ToString());
        Assert.Equal($"{Api}/repos/acme/api/issues/comments/151", handler.Requests[2].Uri!.ToString());
    }

    [Fact]
    public async Task Pagination_StopsOnShortPage()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(100)).RespondJson(Comments(20, firstId: 5000)).RespondJson(Saved());
        await Publish(handler);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(HttpMethod.Post, handler.Requests[2].Method);
    }

    [Fact]
    public async Task Pagination_StopsAfterTenPages()
    {
        var handler = new FakeHttpMessageHandler();
        for (var i = 0; i < 10; i++) handler.RespondJson(Comments(100, firstId: i * 100));
        handler.RespondJson(Saved());
        await Publish(handler);
        Assert.Equal(11, handler.Requests.Count);
        Assert.Equal(10, handler.Requests.Count(r => r.Method == HttpMethod.Get));
        Assert.Equal(HttpMethod.Post, handler.LastRequest.Method);
    }

    [Fact]
    public async Task StoredId_VerifiedByMarker_IsPatchedDirectly()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(JsonSerializer.Serialize(new { id = 777, body = OurMarker + "\nold", issue_url = "https://api.github.com/repos/acme/api/issues/42" }))
            .RespondJson(Saved(777));
        var result = await Publish(handler, Stored("777"));
        Assert.True(result.Success, result.Message);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal($"{Api}/repos/acme/api/issues/comments/777", handler.Requests[0].Uri!.ToString());
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
    }

    [Fact]
    public async Task StoredId_WithoutMarker_FallsBackToList()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(JsonSerializer.Serialize(new { id = 777, body = "someone edited this away" }))
            .RespondJson(Comments(2))
            .RespondJson(Saved());
        var result = await Publish(handler, Stored("777"));
        Assert.True(result.Success, result.Message);
        Assert.Contains("per_page=100", handler.Requests[1].Uri!.ToString());
        Assert.Equal(HttpMethod.Post, handler.Requests[2].Method);
    }

    [Fact]
    public async Task StoredId_OnOtherPr_IsNotReused()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson(JsonSerializer.Serialize(new { id = 777, body = OurMarker, issue_url = "https://api.github.com/repos/acme/api/issues/41" }))
            .RespondJson(Comments(0))
            .RespondJson(Saved());
        await Publish(handler, Stored("777"));
        Assert.Equal(HttpMethod.Post, handler.LastRequest.Method);
    }

    [Fact]
    public async Task StoredId_Deleted404_FallsBackToList()
    {
        var handler = new FakeHttpMessageHandler()
            .RespondJson("{\"message\":\"Not Found\"}", HttpStatusCode.NotFound)
            .RespondJson(Comments(1, markerAt: 0, firstId: 55))
            .RespondJson(Saved(55));
        var result = await Publish(handler, Stored("777"));
        Assert.True(result.Success, result.Message);
        Assert.Equal($"{Api}/repos/acme/api/issues/comments/55", handler.LastRequest.Uri!.ToString());
    }

    [Fact]
    public async Task NonNumericStoredId_IsIgnored()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(0)).RespondJson(Saved());
        await Publish(handler, Stored("../../evil"));
        Assert.Contains("per_page", handler.Requests[0].Uri!.ToString());
    }

    [Fact]
    public async Task Headers_AreGitHubRestHeaders()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(0)).RespondJson(Saved());
        await Publish(handler);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("application/vnd.github+json", r.Header("Accept"));
            Assert.Equal("2022-11-28", r.Header("X-GitHub-Api-Version"));
            Assert.Equal("Bearer " + GitHubToken, r.Header("Authorization"));
            Assert.StartsWith("MermaidDiagramApp/", r.Header("User-Agent"));
            Assert.DoesNotContain(GitHubToken, r.Uri!.ToString());
        });
    }

    [Fact]
    public async Task Body_IsCommentMarkdown()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(0)).RespondJson(Saved());
        await Publish(handler);
        var body = handler.LastRequest.Json!.Value.GetProperty("body").GetString()!;
        Assert.StartsWith("<!-- mermaid-diagram-sync:a1b2c3d4e5f6 -->", body);
        Assert.Contains("```mermaid\n" + Source, body);
    }

    [Fact]
    public async Task Enterprise_UsesConfiguredApiBase()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(0)).RespondJson(Saved());
        var profile = GitHub() with { BaseUrl = "https://ghe.acme.com/api/v3/" };
        await Publish(handler, request: Request(profile));
        Assert.StartsWith("https://ghe.acme.com/api/v3/repos/acme/api/issues/42/comments", handler.Requests[0].Uri!.ToString());
    }

    [Fact]
    public async Task RateLimit403_IsRateLimited_WithReset()
    {
        var reset = DateTimeOffset.UtcNow.AddSeconds(120).ToUnixTimeSeconds();
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var r = Json("{\"message\":\"API rate limit exceeded\"}", HttpStatusCode.Forbidden);
            r.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "0");
            r.Headers.TryAddWithoutValidation("x-ratelimit-reset", reset.ToString());
            return r;
        });
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.RateLimited, result.ErrorKind);
        Assert.NotNull(result.RetryAfter);
        Assert.InRange(result.RetryAfter!.Value.TotalSeconds, 60, 130);
    }

    [Fact]
    public async Task Plain403_IsForbidden()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var r = Json("{\"message\":\"Resource not accessible by integration\"}", HttpStatusCode.Forbidden);
            r.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "4999");
            return r;
        });
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.Forbidden, result.ErrorKind);
        Assert.Contains("Resource not accessible by integration", result.Message);
    }

    [Fact]
    public async Task NotFound_NamesPrAndRepo()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":\"Not Found\"}", HttpStatusCode.NotFound);
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.NotFound, result.ErrorKind);
        Assert.Equal("GitHub: PR #42 not found in acme/api (404).", result.Message);
    }

    [Fact]
    public async Task Unauthorized_IsMapped()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":\"Bad credentials\"}", HttpStatusCode.Unauthorized);
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.Unauthorized, result.ErrorKind);
    }

    [Fact]
    public async Task Secondary429_WithRetryAfter()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var r = Json("{}", (HttpStatusCode)429);
            r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return r;
        });
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.RateLimited, result.ErrorKind);
        Assert.Equal(TimeSpan.FromSeconds(60), result.RetryAfter);
    }

    [Fact]
    public async Task PostFailure422_IsUnexpected_WithDetail()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(0)).RespondJson("{\"message\":\"Validation Failed\"}", (HttpStatusCode)422);
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.Contains("Validation Failed", result.Message);
    }

    [Fact]
    public async Task HugeSource_BodyStaysUnderCap()
    {
        var source = string.Join("\n", Enumerable.Range(0, 9000).Select(i => $"  N{i} --> N{i + 1}"));
        Assert.InRange(source.Length, 70_000, 190_000);
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(0)).RespondJson(Saved());
        var result = await Publish(handler, request: Request(GitHub(), source: source));
        Assert.True(result.Success, result.Message);
        var body = handler.LastRequest.Json!.Value.GetProperty("body").GetString()!;
        Assert.True(body.Length <= 65_536);
        Assert.Contains("truncated", body);
    }

    [Fact]
    public async Task ListNotArray_IsUnexpected()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"oops\":true}");
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
    }

    [Fact]
    public async Task NonHttpsHtmlUrl_IsDropped()
    {
        var handler = new FakeHttpMessageHandler().RespondJson(Comments(0)).RespondJson("{\"id\":5,\"html_url\":\"javascript:alert(1)\"}");
        var result = await Publish(handler);
        Assert.True(result.Success);
        Assert.Null(result.RemoteUrl);
    }

    [Fact]
    public async Task MissingToken_NoRequests()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await Client(handler).PublishAsync(Request(GitHub()), null, "", CancellationToken.None);
        Assert.Equal(PublishErrorKind.MissingToken, result.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task InvalidRepository_NoRequests()
    {
        var handler = new FakeHttpMessageHandler();
        var result = await Publish(handler, request: Request(GitHub() with { Repository = "acme/../x" }));
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_ReadsPull()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"title\":\"Add gateway\",\"state\":\"open\"}");
        var result = await Client(handler).TestConnectionAsync(GitHub(), GitHubToken, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.Equal($"{Api}/repos/acme/api/pulls/42", handler.LastRequest.Uri!.ToString());
        Assert.Contains("Add gateway", result.Message);
        Assert.Contains("open", result.Message);
    }

    [Fact]
    public async Task TestConnection_NotFound()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{}", HttpStatusCode.NotFound);
        var result = await Client(handler).TestConnectionAsync(GitHub(), GitHubToken, CancellationToken.None);
        Assert.Equal(PublishErrorKind.NotFound, result.ErrorKind);
        Assert.Contains("PR #42", result.Message);
    }

    [Fact]
    public async Task Redirect_IsRefused()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => new HttpResponseMessage(HttpStatusCode.MovedPermanently));
        var result = await Publish(handler);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Factory_CreatesGitHubClient() =>
        Assert.IsType<GitHubPrPublishClient>(PublishProviderClientFactory.Create(PublishProviderKind.GitHubPullRequest, new FakeHttpMessageHandler()));
}
