using System.Net;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class PublishSyncServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v180-pubsync-" + Guid.NewGuid().ToString("N"));
    private readonly PublishMetadataService _metadata;
    private readonly InMemoryPublishSecretStore _secrets = new();
    private readonly RecordingClient _client = new();
    private readonly string _file;
    private DateTimeOffset _now = Now;

    public PublishSyncServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _metadata = new PublishMetadataService(Path.Combine(_dir, PublishMetadataService.DefaultFileName), () => _now);
        _file = Path.Combine(_dir, "architecture.md");
        Assert.True(_metadata.SaveProfile(ConfluenceCloud(), out var e1), e1);
        Assert.True(_metadata.SaveProfile(GitHub(), out var e2), e2);
        Assert.True(_metadata.SaveProfile(Notion(), out var e3), e3);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private PublishSyncService Service(Func<PublishProviderKind, IPublishProviderClient>? factory = null) =>
        new(_metadata, _secrets, factory ?? (_ => _client), () => _now) { AppVersion = "1.8.0" };

    private void AddToken(string profileId, string token) => Assert.True(_secrets.TrySetSecret(profileId, token, out _));

    private Task<PublishResult> Publish(string profileId = "p-gith01", string? source = Source, string? svg = PublishTestData.Svg, string? title = "System Overview", string? file = null, int index = 0) =>
        Service().PublishAsync(profileId, file ?? _file, index, title, source, svg, null, CancellationToken.None);

    [Fact]
    public void GetState_UntitledOrUnknown_IsNeverPublished()
    {
        Assert.Equal(PublishSyncState.NeverPublished, Service().GetState("p-gith01", null, 0, Source));
        Assert.Equal(PublishSyncState.NeverPublished, Service().GetState("p-unknown", _file, 0, Source));
    }

    [Fact]
    public async Task GetState_AfterSuccess_UpToDate_ThenOutOfSync_IgnoringCosmeticWhitespace()
    {
        AddToken("p-gith01", GitHubToken);
        Assert.True((await Publish()).Success);
        var service = Service();
        Assert.Equal(PublishSyncState.UpToDate, service.GetState("p-gith01", _file, 0, Source));
        Assert.Equal(PublishSyncState.UpToDate, service.GetState("p-gith01", _file, 0, Source.Replace("\n", "\r\n") + "   \n"));
        Assert.Equal(PublishSyncState.OutOfSync, service.GetState("p-gith01", _file, 0, Source + "\n  B --> C"));
        Assert.Equal(PublishSyncState.NeverPublished, service.GetState("p-noti01", _file, 0, Source));
    }

    [Fact]
    public async Task UnknownProfile_IsInvalidConfig_ClientNotCalled()
    {
        var result = await Publish("p-nothere");
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Equal(PublishSyncService.NoProfileMessage, result.Message);
        Assert.Equal(0, _client.PublishCalls);
    }

    [Fact]
    public async Task UnsavedFile_IsRefused()
    {
        AddToken("p-gith01", GitHubToken);
        var result = await Service().PublishAsync("p-gith01", null, 0, "T", Source, null, null, CancellationToken.None);
        Assert.Equal("Save the file first.", result.Message);
        Assert.Equal(0, _client.PublishCalls);
    }

    [Fact]
    public async Task MissingToken_IsReported_AndNotRecorded()
    {
        var result = await Publish("p-conf01");
        Assert.Equal(PublishErrorKind.MissingToken, result.ErrorKind);
        Assert.Equal("Add a token for Eng Wiki first.", result.Message);
        Assert.Equal(0, _client.PublishCalls);
        Assert.NotEqual(PublishSyncState.Failed, Service().GetState("p-conf01", _file, 0, Source));
    }

    [Fact]
    public async Task Success_IsRecorded_WithHashAndRemoteData()
    {
        AddToken("p-gith01", GitHubToken);
        _client.Result = new PublishResult(true, PublishErrorKind.None, "ok", "https://github.com/acme/api/pull/42#c1", "4242", null, true, null);
        var result = await Publish();
        Assert.True(result.Success);
        var key = PublishMetadataService.GetFileKey(_file)!;
        var state = _metadata.GetState("p-gith01", key, 0)!;
        Assert.Equal(PublishContentHasher.Hash(Source), state.LastPublishedHash);
        Assert.Equal("4242", state.RemoteObjectId);
        Assert.Equal("https://github.com/acme/api/pull/42#c1", state.RemoteUrl);
        Assert.Equal(Now, state.LastPublishedUtc);
    }

    [Fact]
    public async Task Failure_IsRecorded_AndStateIsFailed()
    {
        AddToken("p-gith01", GitHubToken);
        _client.Result = new PublishResult(false, PublishErrorKind.NotFound, "GitHub: PR #42 not found in acme/api (404).", null, null, null, false, null);
        var result = await Publish();
        Assert.False(result.Success);
        var key = PublishMetadataService.GetFileKey(_file)!;
        Assert.Equal("GitHub: PR #42 not found in acme/api (404).", _metadata.GetState("p-gith01", key, 0)!.LastError);
        Assert.Equal(PublishSyncState.Failed, Service().GetState("p-gith01", _file, 0, Source));
    }

    [Fact]
    public async Task Cancelled_IsNotRecordedAsFailure()
    {
        AddToken("p-gith01", GitHubToken);
        _client.Result = new PublishResult(false, PublishErrorKind.Cancelled, "The publish was cancelled.", null, null, null, false, null);
        await Publish();
        Assert.Null(_metadata.GetState("p-gith01", PublishMetadataService.GetFileKey(_file)!, 0)!.LastError);
    }

    [Fact]
    public async Task ClientThrowing_NeverEscapes()
    {
        AddToken("p-gith01", GitHubToken);
        _client.Throw = new InvalidOperationException("kaboom");
        var result = await Publish();
        Assert.False(result.Success);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
        Assert.Contains("kaboom", result.Message);
    }

    [Fact]
    public async Task FactoryThrowing_NeverEscapes()
    {
        AddToken("p-gith01", GitHubToken);
        var service = Service(_ => throw new NotSupportedException("no client"));
        var result = await service.PublishAsync("p-gith01", _file, 0, "T", Source, null, null, CancellationToken.None);
        Assert.Equal(PublishErrorKind.UnexpectedResponse, result.ErrorKind);
    }

    [Fact]
    public async Task Svg_IsSanitized_BeforeReachingClient()
    {
        AddToken("p-conf01", AtlassianToken);
        var dirty = "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"><script>alert(2)</script><rect width=\"5\" height=\"5\"/></svg>";
        await Publish("p-conf01", svg: dirty);
        var svg = _client.LastRequest!.RenderedSvg!;
        Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload", svg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rect", svg);
    }

    [Fact]
    public async Task Confluence_WithoutSvg_IsRefused_GitHubIsNot()
    {
        AddToken("p-conf01", AtlassianToken);
        AddToken("p-gith01", GitHubToken);
        var conf = await Publish("p-conf01", svg: null);
        Assert.Equal(PublishErrorKind.InvalidConfig, conf.ErrorKind);
        Assert.Contains("rendered", conf.Message);
        var gh = await Publish("p-gith01", svg: null);
        Assert.True(gh.Success, gh.Message);
    }

    [Fact]
    public async Task Confluence_UnsanitizableSvg_IsRefused()
    {
        AddToken("p-conf01", AtlassianToken);
        var result = await Publish("p-conf01", svg: "not an svg at all");
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
        Assert.Equal(0, _client.PublishCalls);
    }

    [Fact]
    public async Task MarkerId_IsStableAcrossPublishes_AndSharedAcrossProviders()
    {
        AddToken("p-gith01", GitHubToken);
        AddToken("p-noti01", NotionToken);
        await Publish("p-gith01");
        var first = _client.LastRequest!.MarkerId;
        await Publish("p-gith01");
        Assert.Equal(first, _client.LastRequest!.MarkerId);
        await Publish("p-noti01");
        Assert.Equal(first, _client.LastRequest!.MarkerId);
        Assert.Matches("^[a-z0-9]{12}$", first);
    }

    [Fact]
    public async Task Request_CarriesVersionClockHashAndDisplayName()
    {
        AddToken("p-gith01", GitHubToken);
        _now = Now.AddHours(1);
        await Publish();
        var request = _client.LastRequest!;
        Assert.Equal("1.8.0", request.AppVersion);
        Assert.Equal(Now.AddHours(1), request.NowUtc);
        Assert.Equal(PublishContentHasher.Hash(Source), request.ContentHash);
        Assert.Equal("architecture.md", request.FileDisplayName);
        Assert.Equal("https://api.github.com", request.Profile.BaseUrl);
        Assert.Equal(GitHubToken, _client.LastToken);
    }

    [Fact]
    public async Task BlankTitle_DefaultsToDiagramNumber()
    {
        AddToken("p-gith01", GitHubToken);
        await Publish(title: "  ", index: 2);
        Assert.Equal("Diagram 3", _client.LastRequest!.DiagramTitle);
    }

    [Fact]
    public async Task TooLongSource_IsPayloadTooLarge()
    {
        AddToken("p-gith01", GitHubToken);
        var result = await Publish(source: new string('x', 190_001));
        Assert.Equal(PublishErrorKind.PayloadTooLarge, result.ErrorKind);
        Assert.Equal(0, _client.PublishCalls);
    }

    [Fact]
    public async Task NegativeIndex_IsInvalid()
    {
        AddToken("p-gith01", GitHubToken);
        var result = await Publish(index: -1);
        Assert.Equal(PublishErrorKind.InvalidConfig, result.ErrorKind);
    }

    [Fact]
    public async Task SecondPublish_PassesStoredState()
    {
        AddToken("p-gith01", GitHubToken);
        _client.Result = new PublishResult(true, PublishErrorKind.None, "ok", null, "555", null, true, null);
        await Publish();
        Assert.Null(_client.LastState?.LastPublishedHash);
        await Publish();
        Assert.Equal("555", _client.LastState!.RemoteObjectId);
    }

    [Fact]
    public async Task ClientMessageWithToken_IsRedacted()
    {
        AddToken("p-gith01", GitHubToken);
        _client.Result = new PublishResult(false, PublishErrorKind.ServerError, "echo " + GitHubToken, null, null, null, false, null);
        var result = await Publish();
        Assert.DoesNotContain(GitHubToken, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(GitHubToken, File.ReadAllText(_metadata.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnection_Paths()
    {
        var service = Service();
        Assert.Equal(PublishErrorKind.InvalidConfig, (await service.TestConnectionAsync("p-none01", CancellationToken.None)).ErrorKind);
        Assert.Equal(PublishErrorKind.MissingToken, (await service.TestConnectionAsync("p-gith01", CancellationToken.None)).ErrorKind);
        AddToken("p-gith01", GitHubToken);
        var ok = await service.TestConnectionAsync("p-gith01", CancellationToken.None);
        Assert.True(ok.Success);
        Assert.Equal(GitHubToken, _client.LastToken);
        Assert.Equal("https://api.github.com", _client.LastProfile!.BaseUrl);
    }

    [Fact]
    public async Task TestConnection_ClientThrowing_IsRedacted()
    {
        AddToken("p-gith01", GitHubToken);
        _client.Throw = new InvalidOperationException("bad " + GitHubToken);
        var result = await Service().TestConnectionAsync("p-gith01", CancellationToken.None);
        Assert.False(result.Success);
        Assert.DoesNotContain(GitHubToken, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteProfile_RemovesMetadataAndToken()
    {
        AddToken("p-gith01", GitHubToken);
        await Publish();
        Assert.True(Service().DeleteProfile("p-gith01"));
        Assert.Null(_metadata.GetProfile("p-gith01"));
        Assert.False(_secrets.HasSecret("p-gith01"));
        Assert.DoesNotContain(_metadata.FileStates, s => s.ProfileId == "p-gith01");
    }

    [Fact]
    public void DryRun_PassesStateToClient_AndNeverThrows()
    {
        var dry = Service().DryRun("p-gith01", _file, 0, "T", Source, null);
        Assert.True(dry.IsValid);
        Assert.Equal(1, _client.DryRunCalls);
        _client.Throw = new InvalidOperationException("dry boom");
        var failed = Service().DryRun("p-gith01", _file, 0, "T", Source, null);
        Assert.False(failed.IsValid);
        Assert.Contains("dry boom", failed.Error);
    }

    [Fact]
    public void DryRun_UnknownProfile_IsInvalid() =>
        Assert.False(Service().DryRun("p-nothere", _file, 0, "T", Source, null).IsValid);

    [Fact]
    public async Task EndToEnd_GitHub_RealClient_PostThenPatchStoredComment()
    {
        AddToken("p-gith01", GitHubToken);
        var handler = new FakeHttpMessageHandler()
            .RespondJson("[]")
            .RespondJson("{\"id\":9001,\"html_url\":\"https://github.com/acme/api/pull/42#issuecomment-9001\"}", HttpStatusCode.Created);
        var service = Service(k => PublishProviderClientFactory.Create(k, handler));
        var first = await service.PublishAsync("p-gith01", _file, 0, "Overview", Source, null, null, CancellationToken.None);
        Assert.True(first.Success, first.Message);
        var marker = _metadata.GetState("p-gith01", PublishMetadataService.GetFileKey(_file)!, 0)!.MarkerId;

        handler.RespondJson(JsonSerializer.Serialize(new { id = 9001, body = "<!-- mermaid-diagram-sync:" + marker + " -->\nold", issue_url = "https://api.github.com/repos/acme/api/issues/42" }))
               .RespondJson("{\"id\":9001,\"html_url\":\"https://github.com/acme/api/pull/42#issuecomment-9001\"}");
        var second = await service.PublishAsync("p-gith01", _file, 0, "Overview", Source + "\n  B --> C", null, null, CancellationToken.None);
        Assert.True(second.Success, second.Message);
        Assert.False(second.Created);
        Assert.Equal(HttpMethod.Patch, handler.LastRequest.Method);
        Assert.EndsWith("/issues/comments/9001", handler.LastRequest.Uri!.ToString());
        Assert.Equal(PublishSyncState.UpToDate, service.GetState("p-gith01", _file, 0, Source + "\n  B --> C"));
    }

    private sealed class RecordingClient : IPublishProviderClient
    {
        public PublishResult Result { get; set; } = new(true, PublishErrorKind.None, "ok", null, null, null, true, null);
        public Exception? Throw { get; set; }
        public int PublishCalls { get; private set; }
        public int DryRunCalls { get; private set; }
        public PublishRequest? LastRequest { get; private set; }
        public PublishFileState? LastState { get; private set; }
        public string? LastToken { get; private set; }
        public PublishTargetProfile? LastProfile { get; private set; }

        public PublishProviderKind Kind => PublishProviderKind.GitHubPullRequest;

        public PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state)
        {
            DryRunCalls++;
            if (Throw != null) throw Throw;
            LastRequest = request;
            LastState = state;
            return new PublishDryRun(true, null, Array.Empty<PublishPlannedCall>(), "dry");
        }

        public Task<PublishConnectionTestResult> TestConnectionAsync(PublishTargetProfile profile, string token, CancellationToken ct)
        {
            if (Throw != null) throw Throw;
            LastProfile = profile;
            LastToken = token;
            return Task.FromResult(new PublishConnectionTestResult(true, PublishErrorKind.None, "Connected"));
        }

        public Task<PublishResult> PublishAsync(PublishRequest request, PublishFileState? state, string token, CancellationToken ct)
        {
            PublishCalls++;
            if (Throw != null) throw Throw;
            LastRequest = request;
            LastState = state;
            LastToken = token;
            return Task.FromResult(Result);
        }
    }
}
