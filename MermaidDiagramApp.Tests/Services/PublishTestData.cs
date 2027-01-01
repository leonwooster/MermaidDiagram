using System.Net;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Shared fixtures for the v1.8 publish tests (profiles, requests, tokens, canned responses).</summary>
internal static class PublishTestData
{
    public const string GitHubToken = "ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8";
    public const string NotionToken = "ntn_0123456789abcdefghijABCDEFGHIJ0123456789xyzXYZ";
    public const string AtlassianToken = "ATATT3xFfGF0aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789-_=ABCDEF";
    public const string ServerPat = "NjQ5MzE4MjczNDU2OkpQ0123456789abcdef";
    public const string Marker = "a1b2c3d4e5f6";
    public const string Source = "flowchart LR\n  A[Start] --> B[End]";
    public const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect width=\"10\" height=\"10\" fill=\"red\"/></svg>";
    public static readonly DateTimeOffset Now = new(2027, 1, 1, 10, 45, 12, TimeSpan.Zero);

    public static PublishTargetProfile ConfluenceCloud(string id = "p-conf01") =>
        new(id, "Eng Wiki", PublishProviderKind.ConfluenceCloud)
        {
            BaseUrl = "https://acme.atlassian.net/wiki",
            PageId = "12345",
            Email = "dev@acme.com",
        };

    public static PublishTargetProfile ConfluenceServer(string id = "p-serv01") =>
        new(id, "DC Wiki", PublishProviderKind.ConfluenceServer)
        {
            BaseUrl = "https://confluence.acme.com",
            PageId = "777",
        };

    public static PublishTargetProfile GitHub(string id = "p-gith01") =>
        new(id, "API PR", PublishProviderKind.GitHubPullRequest)
        {
            Repository = "acme/api",
            PullRequestNumber = 42,
        };

    public static PublishTargetProfile Notion(string id = "p-noti01") =>
        new(id, "Notion Docs", PublishProviderKind.Notion)
        {
            PageId = "0123456789abcdef0123456789abcdef",
        };

    public const string NotionCanonical = "01234567-89ab-cdef-0123-456789abcdef";

    public static PublishRequest Request(PublishTargetProfile profile, string source = Source, string? svg = Svg, byte[]? png = null,
        string title = "System Overview", string file = "architecture.md", string marker = Marker) =>
        new(profile, file, title, source, svg, png, marker, PublishContentHasher.Hash(source), "1.8.0", Now);

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>A Confluence page GET body.</summary>
    public static string ConfluencePage(int version, string storage = "<p>Intro</p>", string title = "Architecture") =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            id = "12345",
            type = "page",
            title,
            version = new { number = version },
            body = new { storage = new { value = storage, representation = "storage" } },
            _links = new { @base = "https://acme.atlassian.net/wiki", webui = "/spaces/ENG/pages/12345/Architecture" },
        });

    public const string NoAttachments = "{\"results\":[],\"size\":0}";

    public static string Attachment(string id, string fileName = "mdd-" + Marker + ".svg") =>
        "{\"results\":[{\"id\":\"" + id + "\",\"title\":\"" + fileName + "\"}],\"size\":1}";

    public const string AttachmentCreated = "{\"results\":[{\"id\":\"att900\",\"title\":\"mdd-a1b2c3d4e5f6.svg\"}]}";

    /// <summary>A queue for a full, successful Confluence publish (page v<paramref name="version"/>, no attachment yet).</summary>
    public static FakeHttpMessageHandler ConfluenceHappyPath(int version = 14, string storage = "<p>Intro</p>")
    {
        var handler = new FakeHttpMessageHandler();
        handler.RespondJson(ConfluencePage(version, storage));
        handler.RespondJson(NoAttachments);
        handler.RespondJson(AttachmentCreated);
        handler.RespondJson(ConfluencePage(version + 1));
        return handler;
    }
}
