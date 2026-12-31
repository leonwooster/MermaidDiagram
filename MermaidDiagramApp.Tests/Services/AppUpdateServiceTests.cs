using System.Net;
using System.Net.Http;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// In-app GitHub release check: SemVer comparison (v-prefix, pre-releases), release JSON parsing
/// and installer asset selection, the 24-hour startup throttle, "Skip this version", and
/// offline / HTTP error handling. Every network call is faked: no test touches the network.
/// </summary>
public class AppUpdateServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static string ReleaseJson(
        string tag = "v1.4.0",
        bool draft = false,
        bool prerelease = false,
        string assets = "[{\"name\":\"MermaidDiagramApp-Setup-1.4.0.exe\",\"browser_download_url\":\"https://github.com/leonwooster/MermaidDiagram/releases/download/v1.4.0/MermaidDiagramApp-Setup-1.4.0.exe\"}]") =>
        $$"""
        {
          "tag_name": "{{tag}}",
          "name": "MermaidDiagram {{tag}}",
          "html_url": "https://github.com/leonwooster/MermaidDiagram/releases/tag/{{tag}}",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "published_at": "2026-12-30T10:00:00Z",
          "assets": {{assets}}
        }
        """;

    private sealed class FakeFetcher
    {
        private readonly Func<string> _respond;

        public FakeFetcher(Func<string> respond) => _respond = respond;

        public int Calls { get; private set; }

        public Task<string> FetchAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_respond());
        }
    }

    private static (AppUpdateService Service, FakeFetcher Fetcher, InMemoryKeyValueStore Store) Create(
        string current = "1.3.0", Func<string>? respond = null, Func<DateTimeOffset>? clock = null, InMemoryKeyValueStore? store = null)
    {
        var fetcher = new FakeFetcher(respond ?? (() => ReleaseJson()));
        store ??= new InMemoryKeyValueStore();
        var service = new AppUpdateService(current, fetcher.FetchAsync, store, clock ?? (() => Now));
        return (service, fetcher, store);
    }

    // ---------- SemVer ----------

    [Theory]
    [InlineData("1.3.0", 1, 3, 0, "")]
    [InlineData("v1.3.1", 1, 3, 1, "")]
    [InlineData("V2.0.0", 2, 0, 0, "")]
    [InlineData("1.4.0-beta.1", 1, 4, 0, "beta.1")]
    [InlineData("1.4", 1, 4, 0, "")]
    [InlineData("1.3.0.0", 1, 3, 0, "")]
    [InlineData(" v1.2.3+build.7 ", 1, 2, 3, "")]
    public void SemVersion_Parses(string text, int major, int minor, int patch, string pre)
    {
        Assert.True(SemVersion.TryParse(text, out var version));
        Assert.Equal((major, minor, patch, pre), (version.Major, version.Minor, version.Patch, version.PreRelease));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1..2")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-beta..1")]
    [InlineData("-1.2.3")]
    public void SemVersion_RejectsInvalid(string? text)
    {
        Assert.False(SemVersion.TryParse(text, out _));
    }

    [Theory]
    [InlineData("1.3.0", "1.3.1")]
    [InlineData("1.3.9", "1.4.0")]
    [InlineData("1.9.0", "1.10.0")]
    [InlineData("1.4.0-beta.1", "1.4.0")]
    [InlineData("1.4.0-alpha", "1.4.0-beta")]
    [InlineData("1.4.0-beta.2", "1.4.0-beta.11")]
    [InlineData("1.4.0-beta", "1.4.0-beta.1")]
    [InlineData("1.4.0-1", "1.4.0-alpha")]
    [InlineData("v1.3.0", "1.3.1")]
    public void SemVersion_OrdersCorrectly(string lower, string higher)
    {
        var low = SemVersion.Parse(lower);
        var high = SemVersion.Parse(higher);

        Assert.True(low < high);
        Assert.True(high > low);
        Assert.True(SemVersion.Compare(lower, higher) < 0);
        Assert.True(SemVersion.Compare(higher, lower) > 0);
    }

    [Theory]
    [InlineData("1.3.0", "v1.3.0")]
    [InlineData("1.3", "1.3.0")]
    [InlineData("1.3.0+abc", "1.3.0")]
    [InlineData("1.3.0.0", "1.3.0")]
    public void SemVersion_Equal(string left, string right)
    {
        Assert.Equal(0, SemVersion.Compare(left, right));
        Assert.True(SemVersion.Parse(left) == SemVersion.Parse(right));
    }

    [Fact]
    public void SemVersion_ToString_HasNoPrefix()
    {
        Assert.Equal("1.3.1", SemVersion.Parse("v1.3.1").ToString());
        Assert.Equal("1.4.0-rc.1", SemVersion.Parse("v1.4.0-rc.1").ToString());
    }

    [Fact]
    public void SemVersion_Compare_InvalidSortsLowest()
    {
        Assert.True(SemVersion.Compare("garbage", "0.0.1") < 0);
        Assert.Equal(0, SemVersion.Compare("garbage", "nonsense"));
    }

    // ---------- Release JSON ----------

    [Fact]
    public void TryParseRelease_ReadsTagUrlFlagsAndInstaller()
    {
        Assert.True(AppUpdateService.TryParseRelease(ReleaseJson(), out var release));

        Assert.Equal("v1.4.0", release!.TagName);
        Assert.Equal(SemVersion.Parse("1.4.0"), release.Version);
        Assert.Equal("https://github.com/leonwooster/MermaidDiagram/releases/tag/v1.4.0", release.HtmlUrl);
        Assert.Equal("https://github.com/leonwooster/MermaidDiagram/releases/download/v1.4.0/MermaidDiagramApp-Setup-1.4.0.exe", release.InstallerUrl);
        Assert.Equal(release.InstallerUrl, release.DownloadUrl);
        Assert.False(release.IsDraft);
        Assert.False(release.IsPrerelease);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), release.PublishedAt);
    }

    [Fact]
    public void TryParseRelease_PrefersSetupExe_OverOtherAssets()
    {
        var assets = """
            [
              {"name":"source.zip","browser_download_url":"https://example.com/source.zip"},
              {"name":"MermaidDiagramApp.msix","browser_download_url":"https://example.com/app.msix"},
              {"name":"portable.exe","browser_download_url":"https://example.com/portable.exe"},
              {"name":"MermaidDiagramApp-Setup-1.4.0.exe","browser_download_url":"https://example.com/setup.exe"}
            ]
            """;

        Assert.True(AppUpdateService.TryParseRelease(ReleaseJson(assets: assets), out var release));
        Assert.Equal("https://example.com/setup.exe", release!.InstallerUrl);
    }

    [Fact]
    public void TryParseRelease_FallsBackToMsi_ThenReleasePage()
    {
        var msiOnly = """[{"name":"app.msi","browser_download_url":"https://example.com/app.msi"},{"name":"notes.txt","browser_download_url":"https://example.com/notes.txt"}]""";
        Assert.True(AppUpdateService.TryParseRelease(ReleaseJson(assets: msiOnly), out var withMsi));
        Assert.Equal("https://example.com/app.msi", withMsi!.InstallerUrl);

        Assert.True(AppUpdateService.TryParseRelease(ReleaseJson(assets: "[]"), out var noAssets));
        Assert.Null(noAssets!.InstallerUrl);
        Assert.Equal(noAssets.HtmlUrl, noAssets.DownloadUrl);
    }

    [Fact]
    public void TryParseRelease_IgnoresNonHttpsAssetUrls()
    {
        var assets = """[{"name":"setup.exe","browser_download_url":"http://insecure.example.com/setup.exe"}]""";

        Assert.True(AppUpdateService.TryParseRelease(ReleaseJson(assets: assets), out var release));
        Assert.Null(release!.InstallerUrl);
    }

    [Fact]
    public void TryParseRelease_MissingHtmlUrl_UsesReleasesPage()
    {
        Assert.True(AppUpdateService.TryParseRelease("""{"tag_name":"v2.0.0"}""", out var release));
        Assert.Equal(AppUpdateService.ReleasesPageUrl, release!.HtmlUrl);
    }

    [Fact]
    public void TryParseRelease_VersionFromName_WhenTagIsNotAVersion()
    {
        Assert.True(AppUpdateService.TryParseRelease("""{"tag_name":"release","name":"MermaidDiagram 1.5.2"}""", out var release));
        Assert.Equal("1.5.2", release!.Version.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"message":"Not Found"}""")]
    [InlineData("""{"tag_name":"nightly"}""")]
    public void TryParseRelease_RejectsUnusableResponses(string json)
    {
        Assert.False(AppUpdateService.TryParseRelease(json, out var release));
        Assert.Null(release);
    }

    // ---------- Checks ----------

    [Fact]
    public async Task ManualCheck_NewerRelease_IsAvailable()
    {
        var (service, fetcher, _) = Create();

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.UpdateAvailable, result.Status);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("1.3.0", result.CurrentVersion);
        Assert.Equal("1.4.0", result.Release!.Version.ToString());
        Assert.Contains("v1.4.0", result.Message);
        Assert.Equal(1, fetcher.Calls);
    }

    [Theory]
    [InlineData("v1.3.0")]
    [InlineData("1.2.9")]
    [InlineData("v0.9.0")]
    public async Task ManualCheck_SameOrOlder_IsUpToDate(string tag)
    {
        var (service, _, _) = Create(respond: () => ReleaseJson(tag));

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.UpToDate, result.Status);
        Assert.Equal("You're up to date (v1.3.0).", result.Message);
    }

    [Fact]
    public async Task PrereleaseAndDraft_AreIgnoredByDefault()
    {
        var (prerelease, _, _) = Create(respond: () => ReleaseJson("v1.4.0-beta.1", prerelease: true));
        var (draft, _, _) = Create(respond: () => ReleaseJson("v1.5.0", draft: true));
        var (taggedBeta, _, _) = Create(respond: () => ReleaseJson("v1.4.0-rc.1", prerelease: false));

        Assert.Equal(AppUpdateStatus.UpToDate, (await prerelease.CheckForUpdatesAsync(true)).Status);
        Assert.Equal(AppUpdateStatus.UpToDate, (await draft.CheckForUpdatesAsync(true)).Status);
        Assert.Equal(AppUpdateStatus.UpToDate, (await taggedBeta.CheckForUpdatesAsync(true)).Status);
    }

    [Fact]
    public async Task Prerelease_IsOfferedWhenOptedIn()
    {
        var (service, _, _) = Create(respond: () => ReleaseJson("v1.4.0-beta.1", prerelease: true));

        var result = await service.CheckForUpdatesAsync(isManual: true, includePrereleases: true);

        Assert.Equal(AppUpdateStatus.UpdateAvailable, result.Status);
    }

    [Fact]
    public async Task PrereleaseOfCurrentVersion_IsNotAnUpdate()
    {
        var (service, _, _) = Create(respond: () => ReleaseJson("v1.3.0-rc.1", prerelease: true));

        var result = await service.CheckForUpdatesAsync(isManual: true, includePrereleases: true);

        Assert.Equal(AppUpdateStatus.UpToDate, result.Status);
    }

    // ---------- Throttle ----------

    [Fact]
    public async Task AutomaticCheck_RunsOnce_ThenWaits24Hours()
    {
        var now = Now;
        var store = new InMemoryKeyValueStore();
        var (service, fetcher, _) = Create(clock: () => now, store: store);

        Assert.True(service.IsAutomaticCheckDue());
        Assert.Equal(AppUpdateStatus.UpdateAvailable, (await service.CheckForUpdatesAsync(isManual: false)).Status);
        Assert.Equal(1, fetcher.Calls);

        now = Now.AddHours(23);
        var throttled = await service.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(AppUpdateStatus.NotDue, throttled.Status);
        Assert.Equal(1, fetcher.Calls);

        now = Now.AddHours(24);
        await service.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(2, fetcher.Calls);
    }

    [Fact]
    public async Task ManualCheck_IgnoresThrottle_AndDoesNotResetIt()
    {
        var store = new InMemoryKeyValueStore();
        var (service, fetcher, _) = Create(store: store);
        await service.CheckForUpdatesAsync(isManual: false);

        var manual = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.UpdateAvailable, manual.Status);
        Assert.Equal(2, fetcher.Calls);
        Assert.False(service.IsAutomaticCheckDue());
    }

    [Fact]
    public async Task ThrottleIsPersisted_AcrossServiceInstances()
    {
        var store = new InMemoryKeyValueStore();
        var (first, _, _) = Create(store: store);
        await first.CheckForUpdatesAsync(isManual: false);

        var (second, fetcher, _) = Create(store: store, clock: () => Now.AddHours(1));
        var result = await second.CheckForUpdatesAsync(isManual: false);

        Assert.Equal(AppUpdateStatus.NotDue, result.Status);
        Assert.Equal(0, fetcher.Calls);
        Assert.True(store.TryGetValue(AppUpdateService.LastCheckKey, out var saved));
        Assert.IsType<string>(saved);
    }

    [Fact]
    public async Task FailedAutomaticCheck_IsRetriedNextLaunch()
    {
        var store = new InMemoryKeyValueStore();
        var (offline, _, _) = Create(store: store, respond: () => throw new HttpRequestException("offline"));
        await offline.CheckForUpdatesAsync(isManual: false);

        var (online, fetcher, _) = Create(store: store, clock: () => Now.AddMinutes(5));
        await online.CheckForUpdatesAsync(isManual: false);

        Assert.Equal(1, fetcher.Calls);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("2099-01-01T00:00:00Z")] // clock moved backwards
    public void CorruptOrFutureTimestamp_MakesCheckDue(string stored)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(AppUpdateService.LastCheckKey, stored);
        var (service, _, _) = Create(store: store);

        Assert.True(service.IsAutomaticCheckDue());
    }

    [Fact]
    public void NoStore_IsAlwaysDue_AndNeverThrows()
    {
        var service = new AppUpdateService("1.3.0", _ => Task.FromResult(ReleaseJson()), store: null, () => Now);

        Assert.True(service.IsAutomaticCheckDue());
        service.SkipVersion("1.4.0");
        Assert.Null(service.GetSkippedVersion());
    }

    // ---------- Skip this version ----------

    [Fact]
    public async Task SkippedVersion_StaysQuietOnStartup_ButManualCheckShowsIt()
    {
        var store = new InMemoryKeyValueStore();
        var (service, _, _) = Create(store: store);
        service.SkipVersion("v1.4.0");

        var automatic = await service.CheckForUpdatesAsync(isManual: false);
        var manual = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.SkippedByUser, automatic.Status);
        Assert.False(automatic.IsUpdateAvailable);
        Assert.Equal(AppUpdateStatus.UpdateAvailable, manual.Status);
    }

    [Fact]
    public async Task SkippedVersion_IsPersisted_AndANewerReleaseIsAnnounced()
    {
        var store = new InMemoryKeyValueStore();
        var (first, _, _) = Create(store: store);
        first.SkipVersion("1.4.0");

        var (second, _, _) = Create(store: store, respond: () => ReleaseJson("v1.4.1"));

        Assert.Equal("1.4.0", second.GetSkippedVersion());
        Assert.Equal(AppUpdateStatus.UpdateAvailable, (await second.CheckForUpdatesAsync(isManual: false)).Status);
    }

    [Fact]
    public void SkipVersion_IgnoresInvalidVersions()
    {
        var (service, _, store) = Create();

        service.SkipVersion("not-a-version");

        Assert.Null(service.GetSkippedVersion());
        Assert.False(store.TryGetValue(AppUpdateService.SkippedVersionKey, out _));
    }

    // ---------- Failures never throw ----------

    [Fact]
    public async Task Offline_ReportsFailure()
    {
        var (service, _, _) = Create(respond: () => throw new HttpRequestException("No such host is known."));

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.Failed, result.Status);
        Assert.Contains("internet connection", result.Message);
    }

    [Fact]
    public async Task Timeout_ReportsFailure()
    {
        var (service, _, _) = Create(respond: () => throw new TaskCanceledException("timeout"));

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.Failed, result.Status);
        Assert.Contains("timed out", result.Message);
    }

    [Fact]
    public async Task UnreadableResponse_ReportsFailure()
    {
        var (service, _, _) = Create(respond: () => "<html>rate limited</html>");

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.Failed, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, false, "No published release")]
    [InlineData(HttpStatusCode.Forbidden, true, "rate limit")]
    [InlineData((HttpStatusCode)429, true, "rate limit")]
    [InlineData(HttpStatusCode.InternalServerError, false, "(500)")]
    public void DescribeFailure_FriendlyMessages(HttpStatusCode status, bool rateLimited, string expected)
    {
        Assert.Contains(expected, AppUpdateService.DescribeFailure(new AppUpdateHttpException(status, rateLimited)));
    }

    // ---------- HTTP (fake handler, no network) ----------

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_respond(request));
        }
    }

    [Fact]
    public async Task HttpFetcher_CallsLatestReleaseApi_WithUserAgentAndGitHubAccept()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson()) });
        var service = new AppUpdateService("1.3.0", handler, new InMemoryKeyValueStore(), () => Now);

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.UpdateAvailable, result.Status);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.github.com/repos/leonwooster/MermaidDiagram/releases/latest", request.RequestUri!.ToString());
        Assert.Equal("MermaidDiagramApp/1.3.0", request.Headers.UserAgent.ToString());
        Assert.Contains(request.Headers.Accept, a => a.MediaType == "application/vnd.github+json");
    }

    [Fact]
    public async Task HttpFetcher_404_IsFailure_NotException()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var service = new AppUpdateService("1.3.0", handler, new InMemoryKeyValueStore(), () => Now);

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.Failed, result.Status);
        Assert.Contains("No published release", result.Message);
    }

    [Fact]
    public async Task HttpFetcher_403WithNoRemainingQuota_IsRateLimit()
    {
        var handler = new FakeHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("X-RateLimit-Remaining", "0");
            return response;
        });
        var service = new AppUpdateService("1.3.0", handler, new InMemoryKeyValueStore(), () => Now);

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.Failed, result.Status);
        Assert.Contains("rate limit", result.Message);
    }

    [Fact]
    public async Task HttpFetcher_HandlerThrows_IsFailure()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("DNS failure"));
        var service = new AppUpdateService("1.3.0", handler, new InMemoryKeyValueStore(), () => Now);

        var result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(AppUpdateStatus.Failed, result.Status);
    }

    // ---------- Constants ----------

    [Fact]
    public void Constants_TargetTheAppRepository()
    {
        Assert.Equal("https://api.github.com/repos/leonwooster/MermaidDiagram/releases/latest", AppUpdateService.LatestReleaseApiUrl);
        Assert.Equal(TimeSpan.FromSeconds(8), AppUpdateService.RequestTimeout);
        Assert.Equal(TimeSpan.FromHours(24), AppUpdateService.AutomaticCheckInterval);
        Assert.Equal("MermaidDiagramApp/1.3.0", AppUpdateService.GetUserAgent("v1.3.0"));
    }

    [Fact]
    public void InvalidCurrentVersion_FallsBackToProjectVersion()
    {
        var (service, _, _) = Create(current: "dev");

        Assert.Equal(AppUpdateService.FallbackCurrentVersion, service.CurrentVersion);
    }
}
