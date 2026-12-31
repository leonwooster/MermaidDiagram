using System.Net;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using Moq;
using Moq.Protected;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// End-to-end in-app updater flow against the bundled Mermaid 13.0.0: npm version check, download
/// into Data\Mermaid, and the resolver then picking the newer of Data\Mermaid and the bundled copy.
/// Uses temp folders and a fake HTTP handler (npm registry + jsDelivr CDN), never the real app paths.
/// </summary>
public sealed class MermaidUpdaterFlowTests : IDisposable
{
    private const string NpmLatestUrl = "https://registry.npmjs.org/mermaid/latest";
    private const string CdnUrlPrefix = "https://cdn.jsdelivr.net/npm/mermaid@";

    private readonly Mock<ILogger> _logger = new();
    private readonly string _root;
    private readonly string _userData;
    private readonly string _bundled;
    private readonly InMemoryKeyValueStore _settings = new();
    private readonly List<Uri> _requests = new();
    private readonly DateTimeOffset _now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Version npm reports as "latest"; null makes the registry request fail.</summary>
    private string? _npmLatest = "13.0.0";

    /// <summary>When false the CDN returns an error page instead of a script.</summary>
    private bool _cdnServesScript = true;

    public MermaidUpdaterFlowTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MermaidUpdaterFlowTests-" + Guid.NewGuid().ToString("N"));
        _userData = Path.Combine(_root, "Data", "Mermaid");
        _bundled = Path.Combine(_root, "Assets");
        WriteInstall(_bundled, MermaidVersionResolver.BundledVersion);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task FreshInstall_Bundled13_LatestIs13_NoUpdatePrompt()
    {
        var service = CreateService();

        var location = service.ResolveMermaidScript();
        var result = await service.CheckForUpdatesAsync();

        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
        Assert.Equal("13.0.0", location.Version);
        Assert.Equal("13.0.0", result.CurrentVersion);
        Assert.Equal("13.0.0", result.LatestVersion);
        Assert.False(result.UpdateAvailable);
    }

    [Fact]
    public async Task AppUpgrade_StaleUserData12_1_0_ReportsBundled13_AndDoesNotPromptFor13()
    {
        // Left behind by the in-app updater of an older app build
        WriteInstall(_userData, "12.1.0");
        var service = CreateService();

        var location = service.ResolveMermaidScript();
        var current = service.GetCurrentVersion();
        var manual = await service.CheckForUpdatesAsync();
        var automatic = await service.ThrottledCheckForUpdatesAsync();

        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
        Assert.Equal("13.0.0", location.Version);
        Assert.Equal("13.0.0", current);

        Assert.Equal("13.0.0", manual.CurrentVersion);
        Assert.False(manual.UpdateAvailable);

        Assert.NotNull(automatic);
        Assert.Equal("13.0.0", automatic!.CurrentVersion);
        Assert.False(automatic.UpdateAvailable);

        // Nothing was downloaded
        Assert.DoesNotContain(_requests, uri => uri.AbsoluteUri.StartsWith(CdnUrlPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpdateFlow_FromBundled13_DownloadsNewerVersion_AndResolverPicksIt()
    {
        // Stale download from an older app build is present too; it must simply be replaced.
        WriteInstall(_userData, "12.1.0");
        _npmLatest = "13.1.0";
        var service = CreateService();

        // 1. Check: active 13.0.0 (bundled) vs npm 13.1.0
        var check = await service.CheckForUpdatesAsync();
        Assert.Equal("13.0.0", check.CurrentVersion);
        Assert.Equal("13.1.0", check.LatestVersion);
        Assert.True(check.UpdateAvailable);

        // 2. Download and install into Data\Mermaid
        var installed = await service.DownloadAndInstallUpdateAsync(check.LatestVersion);
        Assert.True(installed);
        Assert.Contains(new Uri(CdnUrlPrefix + "13.1.0/dist/mermaid.min.js"), _requests);
        Assert.Equal(ScriptFor("13.1.0"), File.ReadAllText(Path.Combine(_userData, "mermaid.min.js")));
        Assert.Equal("13.1.0", File.ReadAllText(Path.Combine(_userData, "mermaid-version.txt")));
        Assert.False(File.Exists(Path.Combine(_userData, "mermaid.min.js.download")));

        // 3. Next start: the resolver picks the newer download over bundled 13.0.0
        var restarted = CreateService();
        var location = restarted.ResolveMermaidScript();
        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.Equal(_userData, location.Directory);
        Assert.Equal("13.1.0", location.Version);
        Assert.Equal("13.1.0", restarted.GetCurrentVersion());
        Assert.Contains("mermaidDataVersion=13.1.0", MermaidVersionResolver.BuildRendererQuery(location));

        // 4. Checking again reports no further update
        var recheck = await restarted.CheckForUpdatesAsync();
        Assert.Equal("13.1.0", recheck.CurrentVersion);
        Assert.False(recheck.UpdateAvailable);
    }

    [Fact]
    public async Task UpdateFlow_MajorUpdateTo14_ReplacesEarlierDownload()
    {
        WriteInstall(_userData, "13.1.0");
        _npmLatest = "14.0.0";
        var service = CreateService();

        var check = await service.CheckForUpdatesAsync();
        Assert.Equal("13.1.0", check.CurrentVersion);
        Assert.True(check.UpdateAvailable);

        Assert.True(await service.DownloadAndInstallUpdateAsync(check.LatestVersion));

        var location = service.ResolveMermaidScript();
        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.Equal("14.0.0", location.Version);
    }

    [Fact]
    public async Task UpdateFlow_FailedDownload_KeepsBundled13Active()
    {
        WriteInstall(_userData, "12.1.0");
        _npmLatest = "13.1.0";
        _cdnServesScript = false;
        var service = CreateService();

        var check = await service.CheckForUpdatesAsync();
        Assert.True(check.UpdateAvailable);

        var installed = await service.DownloadAndInstallUpdateAsync(check.LatestVersion);

        Assert.False(installed);
        Assert.Equal("12.1.0", File.ReadAllText(Path.Combine(_userData, "mermaid-version.txt")));
        var location = service.ResolveMermaidScript();
        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
        Assert.Equal("13.0.0", location.Version);
    }

    [Fact]
    public async Task UpdateFlow_RegistryUnavailable_ReportsActiveVersionWithoutUpdate()
    {
        WriteInstall(_userData, "12.1.0");
        _npmLatest = null;
        var service = CreateService();

        var check = await service.CheckForUpdatesAsync();

        Assert.Equal("13.0.0", check.CurrentVersion);
        Assert.Equal("13.0.0", check.LatestVersion);
        Assert.False(check.UpdateAvailable);
    }

    [Fact]
    public void LaterAppUpgrade_BundledNewerThanDownload_PicksBundled()
    {
        // User had updated to 13.1.0; a later app release bundles 14.0.0.
        WriteInstall(_userData, "13.1.0");
        WriteInstall(_bundled, "14.0.0");
        var service = CreateService();

        var location = service.ResolveMermaidScript();

        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
        Assert.Equal("14.0.0", location.Version);
        Assert.Equal("14.0.0", service.GetCurrentVersion());
    }

    [Fact]
    public async Task UpdateFlow_DownloadSameAsBundled_ResolvesUserDataDeterministically()
    {
        // e.g. the user re-installs 13.0.0 through the updater: ties go to Data\Mermaid.
        var service = CreateService();

        Assert.True(await service.DownloadAndInstallUpdateAsync("13.0.0"));

        var location = service.ResolveMermaidScript();
        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.Equal("13.0.0", location.Version);
        Assert.Equal("13.0.0", service.GetCurrentVersion());
    }

    private MermaidUpdateService CreateService() =>
        new(_logger.Object, new HttpClient(CreateHandler().Object), () => _settings, () => _userData, () => _bundled, () => _now);

    private Mock<HttpMessageHandler> CreateHandler()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                var uri = request.RequestUri!;
                _requests.Add(uri);

                if (uri.AbsoluteUri == NpmLatestUrl)
                {
                    return _npmLatest == null
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : Ok($$"""{"name":"mermaid","version":"{{_npmLatest}}"}""");
                }

                if (uri.AbsoluteUri.StartsWith(CdnUrlPrefix, StringComparison.Ordinal))
                {
                    var version = uri.AbsoluteUri.Substring(CdnUrlPrefix.Length).Split('/')[0];
                    return Ok(_cdnServesScript ? ScriptFor(version) : "<html>error</html>");
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
        return handler;
    }

    private static HttpResponseMessage Ok(string content) =>
        new() { StatusCode = HttpStatusCode.OK, Content = new StringContent(content) };

    /// <summary>A fake mermaid.min.js large enough to pass the truncated-download check.</summary>
    private static string ScriptFor(string version) =>
        $"/* mermaid {version} */" + new string('x', 8000);

    private static void WriteInstall(string directory, string version)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "mermaid.min.js"), ScriptFor(version));
        File.WriteAllText(Path.Combine(directory, "mermaid-version.txt"), version);
    }
}
