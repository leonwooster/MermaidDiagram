using System.Net;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class PublishLeakTests
{
    public static TheoryData<PublishProviderKind, string> Providers() => new()
    {
        { PublishProviderKind.ConfluenceCloud, AtlassianToken },
        { PublishProviderKind.ConfluenceServer, ServerPat },
        { PublishProviderKind.GitHubPullRequest, GitHubToken },
        { PublishProviderKind.Notion, NotionToken },
    };

    private static PublishTargetProfile ProfileFor(PublishProviderKind kind) => kind switch
    {
        PublishProviderKind.ConfluenceCloud => ConfluenceCloud(),
        PublishProviderKind.ConfluenceServer => ConfluenceServer(),
        PublishProviderKind.GitHubPullRequest => GitHub(),
        _ => Notion(),
    };

    private static void AssertNoToken(string? text, string token)
    {
        Assert.DoesNotContain(token, text ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(token), text ?? string.Empty, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task ServerEchoingToken_InErrorBody_IsRedacted(PublishProviderKind kind, string token)
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":\"Token " + token + " is not allowed here\"}", HttpStatusCode.BadRequest);
        var client = PublishProviderClientFactory.Create(kind, handler);
        var result = await client.PublishAsync(Request(ProfileFor(kind)), null, token, CancellationToken.None);
        Assert.False(result.Success);
        AssertNoToken(result.Message, token);
        AssertNoToken(result.ToString(), token);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task TokenNeverInRequestUrls(PublishProviderKind kind, string token)
    {
        var handler = kind is PublishProviderKind.ConfluenceCloud or PublishProviderKind.ConfluenceServer
            ? ConfluenceHappyPath()
            : new FakeHttpMessageHandler().RespondJson(kind == PublishProviderKind.Notion ? "{\"results\":[],\"has_more\":false}" : "[]").RespondJson("{\"id\":1,\"results\":[]}");
        var client = PublishProviderClientFactory.Create(kind, handler);
        var result = await client.PublishAsync(Request(ProfileFor(kind)), null, token, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        Assert.NotEmpty(handler.Requests);
        Assert.All(handler.Requests, r => AssertNoToken(r.Uri!.ToString(), token));
        AssertNoToken(result.ToString(), token);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void DryRun_RedactsAuthorization_AndHasNoToken(PublishProviderKind kind, string token)
    {
        var handler = new FakeHttpMessageHandler();
        var dryRun = PublishProviderClientFactory.Create(kind, handler).BuildDryRun(Request(ProfileFor(kind)), null);
        Assert.True(dryRun.IsValid, dryRun.Error);
        foreach (var call in dryRun.Calls)
        {
            Assert.Contains(call.Headers, h => h.Key == "Authorization" && h.Value == "[REDACTED]");
            AssertNoToken(call.ToString(), token);
            AssertNoToken(call.BodyPreview, token);
        }
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ConfluenceCloud_EchoedBasicCredential_IsRedacted()
    {
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("dev@acme.com:" + AtlassianToken));
        var handler = new FakeHttpMessageHandler().RespondJson("{\"message\":\"bad header Basic " + basic + " / dev@acme.com:" + AtlassianToken + "\"}", HttpStatusCode.BadRequest);
        var result = await new ConfluencePublishClient(PublishProviderKind.ConfluenceCloud, handler).PublishAsync(Request(ConfluenceCloud()), null, AtlassianToken, CancellationToken.None);
        Assert.DoesNotContain(basic, result.Message, StringComparison.Ordinal);
        AssertNoToken(result.Message, AtlassianToken);
    }

    [Fact]
    public async Task NetworkExceptionMentioningToken_IsRedacted()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("proxy said: Authorization: Bearer " + GitHubToken) };
        var result = await new GitHubPrPublishClient(handler).PublishAsync(Request(GitHub()), null, GitHubToken, CancellationToken.None);
        Assert.Equal(PublishErrorKind.Network, result.ErrorKind);
        AssertNoToken(result.Message, GitHubToken);
    }

    [Fact]
    public async Task SuccessMessage_EchoingTokenInTitle_IsRedacted()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"title\":\"" + GitHubToken + "\",\"state\":\"open\"}");
        var result = await new GitHubPrPublishClient(handler).TestConnectionAsync(GitHub(), GitHubToken, CancellationToken.None);
        Assert.True(result.Success);
        AssertNoToken(result.Message, GitHubToken);
    }

    [Fact]
    public void DryRun_BodyPreview_RedactsTokensPastedIntoSource()
    {
        var source = "graph TD\n A[\"" + NotionToken + "\"] --> B";
        var dryRun = new NotionPublishClient(new FakeHttpMessageHandler()).BuildDryRun(Request(Notion(), source: source), null);
        Assert.All(dryRun.Calls, c => AssertNoToken(c.BodyPreview, NotionToken));
    }

    [Theory]
    [InlineData(GitHubToken)]
    [InlineData(NotionToken)]
    [InlineData(AtlassianToken)]
    public void LogSanitizer_RedactsPublishTokens(string token)
    {
        var line = "publish failed for header value " + token + " at 10:45";
        AssertNoToken(LogSanitizer.RedactSecrets(line), token);
    }

    [Fact]
    public void RequestToString_OmitsSourceAndSvg()
    {
        var request = Request(GitHub(), source: "graph TD\n TOPSECRETNODE");
        var text = request.ToString();
        Assert.DoesNotContain("TOPSECRETNODE", text);
        Assert.DoesNotContain("<svg", text);
    }

    [Fact]
    public async Task SyncService_ClientThrowingWithToken_IsRedacted_AndNotPersisted()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdd-publeak-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var metadataPath = Path.Combine(dir, PublishMetadataService.DefaultFileName);
            var metadata = new PublishMetadataService(metadataPath, () => Now);
            Assert.True(metadata.SaveProfile(GitHub(), out var error), error);
            var secrets = new InMemoryPublishSecretStore();
            Assert.True(secrets.TrySetSecret("p-gith01", GitHubToken, out _));
            var client = new ThrowingClient(new InvalidOperationException("boom " + GitHubToken));
            var service = new PublishSyncService(metadata, secrets, _ => client, () => Now);

            var result = await service.PublishAsync("p-gith01", Path.Combine(dir, "a.md"), 0, "T", Source, null, null, CancellationToken.None);
            Assert.False(result.Success);
            AssertNoToken(result.Message, GitHubToken);
            Assert.DoesNotContain(GitHubToken, File.ReadAllText(metadataPath), StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SecretStore_ErrorMessages_NeverEchoToken()
    {
        var store = new InMemoryPublishSecretStore();
        Assert.False(store.TrySetSecret("p-gith01", "ghp_ with spaces " + GitHubToken, out var error));
        AssertNoToken(error, GitHubToken);
    }

    [Fact]
    public void Models_HaveNoSecretLikeProperties()
    {
        var types = new[] { typeof(PublishTargetProfile), typeof(PublishFileState), typeof(PublishRequest), typeof(PublishResult), typeof(PublishPlannedCall) };
        foreach (var type in types)
        {
            foreach (var property in type.GetProperties())
            {
                Assert.DoesNotMatch("(?i)token|secret|password|authorization", property.Name);
            }
        }
    }

    private sealed class ThrowingClient : IPublishProviderClient
    {
        private readonly Exception _exception;
        public ThrowingClient(Exception exception) => _exception = exception;
        public PublishProviderKind Kind => PublishProviderKind.GitHubPullRequest;
        public PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state) => throw _exception;
        public Task<PublishConnectionTestResult> TestConnectionAsync(PublishTargetProfile profile, string token, CancellationToken ct) => throw _exception;
        public Task<PublishResult> PublishAsync(PublishRequest request, PublishFileState? state, string token, CancellationToken ct) => throw _exception;
    }
}
