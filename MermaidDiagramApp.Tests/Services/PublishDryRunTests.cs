using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class PublishDryRunTests
{
    private readonly FakeHttpMessageHandler _handler = new();

    private PublishDryRun Run(PublishTargetProfile profile, PublishFileState? state = null, PublishRequest? request = null) =>
        PublishProviderClientFactory.Create(profile.Provider, _handler).BuildDryRun(request ?? Request(profile), state);

    private static PublishFileState State(string profileId, string? remoteId, int? version) =>
        new(profileId, "/ws/a.md", 0, Marker, "https://x.example.com", remoteId, version, new string('1', 64), Now, null, Now);

    [Fact]
    public void Confluence_NoState_PlansReadLookupUploadAndPut()
    {
        var dry = Run(ConfluenceCloud());
        Assert.True(dry.IsValid, dry.Error);
        Assert.Equal(new[] { "GET", "GET", "POST", "PUT" }, dry.Calls.Select(c => c.Method));
        Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345/child/attachment", dry.Calls[2].Url);
        Assert.Equal("Will add a new section to page 12345 (version n+1).", dry.Summary);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void Confluence_WithState_UpdatesStoredAttachment_AndNamesVersion()
    {
        var dry = Run(ConfluenceCloud(), State("p-conf01", "att555", 14));
        Assert.Equal("https://acme.atlassian.net/wiki/rest/api/content/12345/child/attachment/att555/data", dry.Calls[2].Url);
        Assert.Contains("(stored id att555)", dry.Calls[2].Purpose);
        Assert.Contains("version 15", dry.Calls[3].Purpose);
        Assert.Equal("Will update the existing section on page 12345 (version 15).", dry.Summary);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void Confluence_PutPreview_IsStorageSection_AndUploadIsSummarized()
    {
        var dry = Run(ConfluenceCloud());
        Assert.Contains("mermaid-diagram-sync-a1b2c3d4e5f6-start", dry.Calls[3].BodyPreview);
        Assert.Contains("<ri:attachment ri:filename=\"mdd-a1b2c3d4e5f6.svg\" />", dry.Calls[3].BodyPreview);
        Assert.Matches(@"file=mdd-a1b2c3d4e5f6\.svg \(image/svg\+xml, \d+ B\); minorEdit=true", dry.Calls[2].BodyPreview);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(PublishTestData.Svg), dry.Calls[2].BodyBytes);
    }

    [Fact]
    public void Confluence_HeadersListedVerbatim_ExceptAuthorization()
    {
        var dry = Run(ConfluenceServer());
        var upload = dry.Calls[2].Headers;
        Assert.Contains(upload, h => h.Key == "X-Atlassian-Token" && h.Value == "no-check");
        Assert.Contains(upload, h => h.Key == "Accept" && h.Value == "application/json");
        Assert.Contains(upload, h => h.Key == "User-Agent" && h.Value.StartsWith("MermaidDiagramApp/"));
        Assert.Contains(upload, h => h.Key == "Authorization" && h.Value == "[REDACTED]");
        Assert.DoesNotContain(dry.Calls[0].Headers, h => h.Key == "X-Atlassian-Token");
    }

    [Fact]
    public void Confluence_MissingSvg_IsInvalid()
    {
        var dry = Run(ConfluenceCloud(), request: Request(ConfluenceCloud(), svg: null));
        Assert.False(dry.IsValid);
        Assert.Empty(dry.Calls);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void GitHub_NoState_ListsThenPosts()
    {
        var dry = Run(GitHub());
        Assert.Equal(new[] { "GET", "POST" }, dry.Calls.Select(c => c.Method));
        Assert.Equal("https://api.github.com/repos/acme/api/issues/42/comments?per_page=100&page=1", dry.Calls[0].Url);
        Assert.Contains("PR #42 in acme/api", dry.Summary);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void GitHub_StoredComment_IsPatched()
    {
        var dry = Run(GitHub(), State("p-gith01", "987654", null));
        Assert.Equal(new[] { "GET", "PATCH" }, dry.Calls.Select(c => c.Method));
        Assert.Equal("PATCH comment 987654 (stored)", dry.Calls[1].Purpose);
        Assert.Equal("https://api.github.com/repos/acme/api/issues/comments/987654", dry.Calls[1].Url);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void GitHub_BodyPreview_IsCommentJson()
    {
        var dry = Run(GitHub());
        Assert.Contains("<!-- mermaid-diagram-sync:a1b2c3d4e5f6 -->", dry.Calls[1].BodyPreview);
        Assert.Contains("```mermaid", dry.Calls[1].BodyPreview);
        Assert.Contains(dry.Calls[1].Headers, h => h.Key == "X-GitHub-Api-Version" && h.Value == "2022-11-28");
    }

    [Fact]
    public void LargeBody_PreviewIsCutTo8Kb_WithMoreBytesLine()
    {
        var source = "graph TD\n" + string.Join("\n", Enumerable.Range(0, 3000).Select(i => $"  N{i} --> N{i + 1}"));
        var dry = Run(GitHub(), request: Request(GitHub(), source: source));
        var call = dry.Calls[1];
        Assert.Matches(@"… \(\d+ more bytes\)$", call.BodyPreview);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(call.BodyPreview!) < 8 * 1024 + 64);
        Assert.True(call.BodyBytes > 8 * 1024);
    }

    [Fact]
    public void Notion_NoState_ReadsThenAppends()
    {
        var dry = Run(Notion());
        Assert.Equal(new[] { "GET", "PATCH" }, dry.Calls.Select(c => c.Method));
        Assert.Equal($"https://api.notion.com/v1/blocks/{NotionCanonical}/children", dry.Calls[1].Url);
        Assert.Contains("\"callout\"", dry.Calls[1].BodyPreview);
        Assert.Contains(dry.Calls[0].Headers, h => h.Key == "Notion-Version" && h.Value == "2022-06-28");
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void Notion_WithState_UpdatesStoredCodeBlock()
    {
        var dry = Run(Notion(), State("p-noti01", "code-77", null));
        Assert.Equal("https://api.notion.com/v1/blocks/code-77", dry.Calls[1].Url);
        Assert.Contains("(stored)", dry.Calls[1].Purpose);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void Notion_TooManyChunks_IsInvalid()
    {
        var dry = Run(Notion(), request: Request(Notion(), source: new string('x', 200_001)));
        Assert.False(dry.IsValid);
        Assert.Contains("too long for Notion", dry.Error);
    }

    [Theory]
    [InlineData(PublishProviderKind.ConfluenceCloud)]
    [InlineData(PublishProviderKind.GitHubPullRequest)]
    [InlineData(PublishProviderKind.Notion)]
    public void InvalidProfile_IsInvalid_WithNoCalls(PublishProviderKind kind)
    {
        var profile = new PublishTargetProfile("p-bad001", "Bad", kind) { BaseUrl = "https://127.0.0.1", PageId = "x", Repository = "nope" };
        var dry = Run(profile);
        Assert.False(dry.IsValid);
        Assert.NotNull(dry.Error);
        Assert.Empty(dry.Calls);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public void SyncService_DryRun_TouchesNoNetwork()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdd-pubdry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var metadata = new PublishMetadataService(Path.Combine(dir, PublishMetadataService.DefaultFileName), () => Now);
            Assert.True(metadata.SaveProfile(ConfluenceCloud(), out var error), error);
            var service = new PublishSyncService(metadata, new InMemoryPublishSecretStore(), k => PublishProviderClientFactory.Create(k, _handler), () => Now);
            var dry = service.DryRun("p-conf01", Path.Combine(dir, "a.md"), 0, "Overview", Source, PublishTestData.Svg);
            Assert.True(dry.IsValid, dry.Error);
            Assert.Equal(4, dry.Calls.Count);
            Assert.Empty(_handler.Requests);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SyncService_DryRun_UnsavedFile_IsInvalid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdd-pubdry-" + Guid.NewGuid().ToString("N"));
        try
        {
            var metadata = new PublishMetadataService(Path.Combine(dir, PublishMetadataService.DefaultFileName), () => Now);
            Assert.True(metadata.SaveProfile(GitHub(), out _));
            var service = new PublishSyncService(metadata, new InMemoryPublishSecretStore(), k => PublishProviderClientFactory.Create(k, _handler), () => Now);
            var dry = service.DryRun("p-gith01", null, 0, "Overview", Source, null);
            Assert.False(dry.IsValid);
            Assert.Equal("Save the file first.", dry.Error);
            Assert.Empty(_handler.Requests);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
