using System.Net;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using Moq;
using Moq.Protected;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MermaidUpdateService: small npm "latest" endpoint, 24-hour throttle of automatic checks,
/// resolver-based current version and atomic installation into Data\Mermaid.
/// </summary>
public sealed class MermaidUpdateServiceThrottleTests : IDisposable
{
    private readonly Mock<ILogger> _logger = new();
    private readonly string _root;
    private readonly string _userData;
    private readonly string _bundled;
    private readonly InMemoryStore _settings = new();
    private DateTimeOffset _now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    public MermaidUpdateServiceThrottleTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MermaidUpdateTests-" + Guid.NewGuid().ToString("N"));
        _userData = Path.Combine(_root, "Data", "Mermaid");
        _bundled = Path.Combine(_root, "Assets");
        Directory.CreateDirectory(_bundled);
        File.WriteAllText(Path.Combine(_bundled, "mermaid.min.js"), new string('b', 4096));
        File.WriteAllText(Path.Combine(_bundled, "mermaid-version.txt"), "10.9.0");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task CheckForUpdatesAsync_RequestsSmallLatestManifest()
    {
        var requests = new List<Uri>();
        var service = CreateService(CreateHandler("""{"name":"mermaid","version":"11.4.0"}""", requests));

        var result = await service.CheckForUpdatesAsync();

        Assert.Equal(new Uri("https://registry.npmjs.org/mermaid/latest"), Assert.Single(requests));
        Assert.Equal("10.9.0", result.CurrentVersion);
        Assert.Equal("11.4.0", result.LatestVersion);
        Assert.True(result.UpdateAvailable);
    }

    [Theory]
    [InlineData("""{"name":"mermaid","version":"11.4.0"}""", "11.4.0")]
    [InlineData("""{"version":" 11.0.0 "}""", "11.0.0")]
    [InlineData("""{"dist-tags":{"latest":"10.9.1"}}""", "10.9.1")]
    [InlineData("""{"name":"mermaid"}""", null)]
    [InlineData("""{"version":42}""", null)]
    [InlineData("""{"version":""}""", null)]
    [InlineData("""["11.0.0"]""", null)]
    public void ParseLatestVersion_ReadsVersionField(string json, string? expected)
    {
        Assert.Equal(expected, MermaidUpdateService.ParseLatestVersion(json));
    }

    [Fact]
    public void GetCurrentVersion_PrefersDownloadedUpdate()
    {
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid.min.js"), new string('u', 4096));
        File.WriteAllText(Path.Combine(_userData, "mermaid-version.txt"), "11.4.0");
        var service = CreateService(CreateHandler("{}"));

        Assert.Equal("11.4.0", service.GetCurrentVersion());
        Assert.True(service.ResolveMermaidScript().IsUserData);
    }

    [Fact]
    public void GetCurrentVersion_NoVersionFiles_ReturnsDefault()
    {
        File.Delete(Path.Combine(_bundled, "mermaid-version.txt"));
        var service = CreateService(CreateHandler("{}"));

        Assert.Equal(MermaidVersionResolver.BundledVersion, service.GetCurrentVersion());
    }

    [Fact]
    public async Task ThrottledCheckForUpdatesAsync_FirstRun_ChecksAndRecordsTimestamp()
    {
        var requests = new List<Uri>();
        var service = CreateService(CreateHandler("""{"version":"11.4.0"}""", requests));

        var result = await service.ThrottledCheckForUpdatesAsync();

        Assert.NotNull(result);
        Assert.True(result!.UpdateAvailable);
        Assert.Single(requests);
        Assert.True(_settings.TryGetValue(MermaidUpdateService.LastAutomaticCheckKey, out var stored));
        Assert.Equal(_now, DateTimeOffset.Parse((string)stored!));
        Assert.False(service.IsAutomaticCheckDue());
    }

    [Fact]
    public async Task ThrottledCheckForUpdatesAsync_WithinTwentyFourHours_SkipsNetwork()
    {
        var requests = new List<Uri>();
        var service = CreateService(CreateHandler("""{"version":"11.4.0"}""", requests));
        await service.ThrottledCheckForUpdatesAsync();

        _now = _now.AddHours(23).AddMinutes(59);
        var second = await service.ThrottledCheckForUpdatesAsync();

        Assert.Null(second);
        Assert.Single(requests);
    }

    [Fact]
    public async Task ThrottledCheckForUpdatesAsync_AfterTwentyFourHours_ChecksAgain()
    {
        var requests = new List<Uri>();
        var service = CreateService(CreateHandler("""{"version":"11.4.0"}""", requests));
        await service.ThrottledCheckForUpdatesAsync();

        _now = _now.AddHours(24);
        var second = await service.ThrottledCheckForUpdatesAsync();

        Assert.NotNull(second);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task ThrottledCheckForUpdatesAsync_FailedCheck_IsNotRecorded()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("offline"));
        var service = CreateService(handler);

        var result = await service.ThrottledCheckForUpdatesAsync();

        Assert.NotNull(result);
        Assert.False(result!.UpdateAvailable);
        Assert.False(_settings.TryGetValue(MermaidUpdateService.LastAutomaticCheckKey, out _));
        Assert.True(service.IsAutomaticCheckDue());
    }

    [Fact]
    public void IsAutomaticCheckDue_CorruptTimestamp_IsDue()
    {
        _settings.Set(MermaidUpdateService.LastAutomaticCheckKey, "not a date");
        var service = CreateService(CreateHandler("{}"));

        Assert.True(service.IsAutomaticCheckDue());
    }

    [Fact]
    public void IsAutomaticCheckDue_NoSettingsStore_IsDue()
    {
        var service = new MermaidUpdateService(_logger.Object, new HttpClient(CreateHandler("{}").Object),
            () => null, () => _userData, () => _bundled, () => _now);

        Assert.True(service.IsAutomaticCheckDue());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0.0, false)]
    [InlineData(23.99, false)]
    [InlineData(24.0, true)]
    [InlineData(100.0, true)]
    [InlineData(-1.0, true)] // timestamp in the future: clock was changed
    public void IsCheckDue_ThrottlesToOncePerInterval(double? hoursSinceLastCheck, bool expected)
    {
        var now = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset? last = hoursSinceLastCheck.HasValue ? now.AddHours(-hoursSinceLastCheck.Value) : null;

        Assert.Equal(expected, MermaidUpdateService.IsCheckDue(last, now, TimeSpan.FromHours(24)));
    }

    [Fact]
    public async Task DownloadAndInstallUpdateAsync_WritesScriptAndVersionToUserData()
    {
        var script = "/* mermaid 11.4.0 */" + new string('x', 8000);
        var requests = new List<Uri>();
        var service = CreateService(CreateHandler(script, requests));

        var ok = await service.DownloadAndInstallUpdateAsync("11.4.0");

        Assert.True(ok);
        Assert.Equal(new Uri("https://cdn.jsdelivr.net/npm/mermaid@11.4.0/dist/mermaid.min.js"), Assert.Single(requests));
        Assert.Equal(script, File.ReadAllText(Path.Combine(_userData, "mermaid.min.js")));
        Assert.Equal("11.4.0", File.ReadAllText(Path.Combine(_userData, "mermaid-version.txt")));
        Assert.False(File.Exists(Path.Combine(_userData, "mermaid.min.js.download")));

        var location = service.ResolveMermaidScript();
        Assert.True(location.IsUserData);
        Assert.Equal("11.4.0", location.Version);
    }

    [Fact]
    public async Task DownloadAndInstallUpdateAsync_TruncatedDownload_DoesNotReplaceExistingInstall()
    {
        Directory.CreateDirectory(_userData);
        var existing = new string('e', 4096);
        File.WriteAllText(Path.Combine(_userData, "mermaid.min.js"), existing);
        File.WriteAllText(Path.Combine(_userData, "mermaid-version.txt"), "11.0.0");
        var service = CreateService(CreateHandler("<html>error</html>"));

        var ok = await service.DownloadAndInstallUpdateAsync("11.4.0");

        Assert.False(ok);
        Assert.Equal(existing, File.ReadAllText(Path.Combine(_userData, "mermaid.min.js")));
        Assert.Equal("11.0.0", File.ReadAllText(Path.Combine(_userData, "mermaid-version.txt")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task DownloadAndInstallUpdateAsync_EmptyVersion_ReturnsFalse(string? version)
    {
        var service = CreateService(CreateHandler("x"));

        Assert.False(await service.DownloadAndInstallUpdateAsync(version!));
    }

    [Fact]
    public void PortableKeyValueStore_PersistsTimestampAcrossInstances()
    {
        var path = Path.Combine(_root, "settings.json");
        var store = new PortableKeyValueStore(path);
        store.Set(MermaidUpdateService.LastAutomaticCheckKey, "2026-12-31T12:00:00.0000000+00:00");

        var reloaded = new PortableKeyValueStore(path);

        Assert.True(reloaded.TryGetValue(MermaidUpdateService.LastAutomaticCheckKey, out var value));
        Assert.Equal("2026-12-31T12:00:00.0000000+00:00", value);
    }

    private MermaidUpdateService CreateService(Mock<HttpMessageHandler> handler) =>
        new(_logger.Object, new HttpClient(handler.Object), () => _settings, () => _userData, () => _bundled, () => _now);

    private static Mock<HttpMessageHandler> CreateHandler(string content, List<Uri>? requests = null)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage request, CancellationToken _) =>
            {
                requests?.Add(request.RequestUri!);
                return new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = new StringContent(content) };
            });
        return handler;
    }

    private sealed class InMemoryStore : IKeyValueStore
    {
        private readonly Dictionary<string, object> _values = new();

        public bool TryGetValue(string key, out object? value)
        {
            var found = _values.TryGetValue(key, out var stored);
            value = stored;
            return found;
        }

        public void Set(string key, object value) => _values[key] = value;
    }
}
