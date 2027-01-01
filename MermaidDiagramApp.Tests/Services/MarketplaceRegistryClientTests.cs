using System.Net;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.MarketplaceTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Registry fetch (spec §7.1/§7.2): ETag/304, 24 h TTL, 8 s timeout, fallbacks, host allowlist, manual redirects. Zero network.</summary>
public sealed class MarketplaceRegistryClientTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly string OnlineJson = Registry(EntryNode("org.example.online"));
    private static readonly string CachedJson = Registry(EntryNode("org.example.cached"));
    private static readonly string OfflineJson = Registry(BundledNode("com.mermaiddiagram.drawio-interop"), EntryNode("org.example.offline"));

    private readonly string _dir = NewTempDir("mdd-mkt-client-");

    public void Dispose() => DeleteDir(_dir);

    private static MarketplaceRegistryClient Client(FakeHttpMessageHandler handler, DateTimeOffset? now = null, string? url = null, TimeSpan? timeout = null, string? offline = null) =>
        new(handler, "2.0.0", () => now ?? Now, url)
        {
            OfflineCatalogLoader = () => offline ?? OfflineJson,
            Timeout = timeout ?? MarketplaceRegistryClient.DefaultTimeout,
        };

    private static HttpResponseMessage Ok(string json, string? etag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (etag != null) response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
        return response;
    }

    private static HttpResponseMessage Redirect(string location, HttpStatusCode status = HttpStatusCode.Found)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static string Ids(MarketplaceFetchResult result) => string.Join(",", result.Catalog.Plugins.Select(p => p.Id));

    [Fact]
    public void Constants_MatchTheSpec()
    {
        Assert.Equal("https://raw.githubusercontent.com/leonwooster/MermaidDiagram-plugins/main/registry/v1/plugins.json", MarketplaceRegistryClient.DefaultRegistryUrl);
        Assert.Equal(new[] { "raw.githubusercontent.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" }, MarketplaceRegistryClient.AllowedHosts);
        Assert.Equal(TimeSpan.FromSeconds(8), MarketplaceRegistryClient.DefaultTimeout);
        Assert.Equal(TimeSpan.FromHours(24), MarketplaceRegistryClient.CacheTtl);
        Assert.Equal("marketplace-cache.json", MarketplaceRegistryClient.CacheFileName);
        Assert.Equal(3, MarketplaceRegistryClient.MaxRedirects);
    }

    [Fact]
    public async Task Fetch_200_ReturnsOnlineCatalog_AndCacheRecord()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson, "\"v1\""));
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Online, result.Source);
        Assert.Equal("org.example.online", Ids(result));
        Assert.Equal(200, result.StatusCode);
        Assert.Null(result.Error);
        Assert.Equal(Now, result.FetchedUtc);
        Assert.NotNull(result.CacheToWrite);
        Assert.Equal("\"v1\"", result.CacheToWrite!.ETag);
        Assert.Equal(OnlineJson, result.CacheToWrite.Json);
        Assert.Equal(Now, result.CacheToWrite.FetchedUtc);
    }

    [Fact]
    public async Task Fetch_SendsUserAgent_Accept_AndNoConditionalHeaderWithoutCache()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);

        await client.FetchAsync(null, "\"stale\"", CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(MarketplaceRegistryClient.DefaultRegistryUrl, request.Uri!.ToString());
        Assert.Equal("MermaidDiagramApp/2.0.0", request.Header("User-Agent"));
        Assert.Contains("application/json", request.Header("Accept"));
        Assert.Null(request.Header("If-None-Match"));
    }

    [Fact]
    public async Task Fetch_WithCachedJson_SendsIfNoneMatch()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);

        await client.FetchAsync(CachedJson, "\"abc\"", CancellationToken.None);

        Assert.Equal("\"abc\"", handler.LastRequest.Header("If-None-Match"));
    }

    [Fact]
    public async Task Fetch_304_ReusesCachedJson_AsOnline()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var client = Client(handler);

        var result = await client.FetchAsync(CachedJson, "\"abc\"", CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Online, result.Source);
        Assert.True(result.NotModified);
        Assert.Equal(304, result.StatusCode);
        Assert.Equal("org.example.cached", Ids(result));
        Assert.Equal(CachedJson, result.CacheToWrite!.Json);
        Assert.Equal("\"abc\"", result.CacheToWrite.ETag);
        Assert.Equal(Now, result.CacheToWrite.FetchedUtc);
    }

    [Fact]
    public async Task Fetch_304_WithoutCache_FallsBackToOffline()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task FreshCache_IsReturned_WithoutARequest()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);
        var cache = new MarketplaceCacheRecord("\"e\"", Now.AddHours(-23), CachedJson);

        var result = await client.FetchAsync(cache, forceRefresh: false, CancellationToken.None);

        Assert.Empty(handler.Requests);
        Assert.Equal(MarketplaceCatalogSource.Cache, result.Source);
        Assert.True(result.FromFreshCache);
        Assert.Equal(cache.FetchedUtc, result.FetchedUtc);
        Assert.Null(result.CacheToWrite);
        Assert.Equal("org.example.cached", Ids(result));
    }

    [Theory]
    [InlineData(24.0)]
    [InlineData(25.0)]
    [InlineData(1000.0)]
    public async Task StaleCache_IsRevalidated_WithIfNoneMatch(double ageHours)
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var client = Client(handler);
        var cache = new MarketplaceCacheRecord("\"e\"", Now.AddHours(-ageHours), CachedJson);

        var result = await client.FetchAsync(cache, forceRefresh: false, CancellationToken.None);

        Assert.Equal("\"e\"", Assert.Single(handler.Requests).Header("If-None-Match"));
        Assert.True(result.NotModified);
        Assert.Equal(Now, result.CacheToWrite!.FetchedUtc);
    }

    [Fact]
    public async Task ForceRefresh_IgnoresFreshCache()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);
        var cache = new MarketplaceCacheRecord(null, Now.AddMinutes(-5), CachedJson);

        var result = await client.FetchAsync(cache, forceRefresh: true, CancellationToken.None);

        Assert.Single(handler.Requests);
        Assert.Equal("org.example.online", Ids(result));
    }

    [Fact]
    public async Task FutureDatedCache_IsNotTrustedAsFresh()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);
        var cache = new MarketplaceCacheRecord(null, Now.AddDays(3), CachedJson);

        await client.FetchAsync(cache, forceRefresh: false, CancellationToken.None);

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task UnparsableCache_IsIgnored_NoConditionalHeader()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);
        var cache = new MarketplaceCacheRecord("\"e\"", Now.AddMinutes(-5), "{garbage");

        var result = await client.FetchAsync(cache, forceRefresh: false, CancellationToken.None);

        Assert.Null(Assert.Single(handler.Requests).Header("If-None-Match"));
        Assert.Equal(MarketplaceCatalogSource.Online, result.Source);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ErrorStatus_FallsBackToStaleCache(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler().RespondText("nope", status);
        using var client = Client(handler);
        var cache = new MarketplaceCacheRecord("\"e\"", Now.AddDays(-3), CachedJson);

        var result = await client.FetchAsync(cache, forceRefresh: false, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Cache, result.Source);
        Assert.Equal("org.example.cached", Ids(result));
        Assert.Equal((int)status, result.StatusCode);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), result.Error);
        Assert.Null(result.CacheToWrite);
        Assert.Equal(cache.FetchedUtc, result.FetchedUtc);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ErrorStatus_WithoutCache_FallsBackToOffline(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler().RespondText("nope", status);
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Equal("com.mermaiddiagram.drawio-interop,org.example.offline", Ids(result));
        Assert.Null(result.FetchedUtc);
        Assert.Null(result.CacheToWrite);
    }

    [Fact]
    public async Task NetworkFailure_FallsBack_NeverThrows()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("dns") };
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Contains("internet", result.Error);
    }

    [Fact]
    public async Task UnexpectedException_FallsBack_NeverThrows()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new InvalidOperationException("boom") };
        using var client = Client(handler);

        var result = await client.FetchAsync(CachedJson, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Cache, result.Source);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task Timeout_FallsBack_AndIsNotReportedAsCancel()
    {
        var handler = new FakeHttpMessageHandler { Delay = TimeSpan.FromSeconds(30) }.Respond(_ => Ok(OnlineJson));
        using var client = Client(handler, timeout: TimeSpan.FromMilliseconds(40));

        var result = await client.FetchAsync(null, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.False(result.WasCanceled);
        Assert.Contains("in time", result.Error);
    }

    [Fact]
    public async Task CallerCancellation_FallsBack_WithWasCanceled()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await client.FetchAsync(CachedJson, null, cts.Token);

        Assert.True(result.WasCanceled);
        Assert.Equal(MarketplaceCatalogSource.Cache, result.Source);
    }

    [Fact]
    public async Task UnusableBody_FallsBack()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"registryVersion\":99,\"plugins\":[]}");
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Null(result.CacheToWrite);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-REGISTRY-VERSION");
    }

    [Fact]
    public async Task OversizedBody_FallsBack_WithoutContentLength()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => FakeHttpMessageHandler.LargeStreamingResponse(MarketplaceRegistryParser.MaxBytes + 10));
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Contains("1 MB", result.Error);
    }

    [Fact]
    public async Task PartiallyInvalidBody_KeepsValidEntries_AndDiagnostics()
    {
        var bad = EntryNode("org.example.bad");
        bad["tier"] = "native";
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(Registry(bad, EntryNode("org.example.good"))));
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Online, result.Source);
        Assert.Equal("org.example.good", Ids(result));
        Assert.Contains(result.Diagnostics, d => d.Code == "E-TIER");
    }

    [Theory]
    [InlineData("http://raw.githubusercontent.com/x/plugins.json")]
    [InlineData("https://example.com/plugins.json")]
    [InlineData("https://raw.githubusercontent.com.evil.io/plugins.json")]
    [InlineData("https://raw.githubusercontent.com:444/plugins.json")]
    public async Task NonAllowlistedRegistryUrl_IsNeverRequested(string url)
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson));
        using var client = Client(handler, url: url);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Empty(handler.Requests);
        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task Redirect_ToAllowedHost_IsFollowed()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => Redirect("https://objects.githubusercontent.com/registry.json"))
            .Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("objects.githubusercontent.com", handler.Requests[1].Uri!.Host);
        Assert.Equal(MarketplaceCatalogSource.Online, result.Source);
    }

    [Fact]
    public async Task RelativeRedirect_IsResolvedAgainstTheCurrentUrl()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => Redirect("/other/plugins.json", HttpStatusCode.TemporaryRedirect))
            .Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);

        await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal("https://raw.githubusercontent.com/other/plugins.json", handler.Requests[1].Uri!.ToString());
    }

    [Theory]
    [InlineData("https://evil.example.com/plugins.json")]
    [InlineData("http://raw.githubusercontent.com/x.json")]
    [InlineData("https://user@github.com/x.json")]
    public async Task Redirect_ToDisallowedTarget_IsRefused(string location)
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Redirect(location)).Respond(_ => Ok(OnlineJson));
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Single(handler.Requests);
        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Contains("Refused", result.Error);
    }

    [Fact]
    public async Task MoreThanThreeRedirects_AreRefused()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Redirect("https://github.com/loop"));
        using var client = Client(handler);

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Contains("redirect", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HandlerThatFollowedRedirectItself_ToForeignHost_IsRefused()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var response = Ok(OnlineJson);
            return response;
        });
        var wrapper = new FinalUriRewritingHandler(handler, new Uri("https://evil.example.com/plugins.json"));
        using var client = new MarketplaceRegistryClient(wrapper, "2.0.0", () => Now) { OfflineCatalogLoader = () => OfflineJson };

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Contains("Refused", result.Error);
    }

    [Fact]
    public void Ctor_DisablesAutoRedirect_OnStandardHandlers()
    {
        using var clientHandler = new HttpClientHandler();
        using var sockets = new SocketsHttpHandler();
        using var a = new MarketplaceRegistryClient(clientHandler, "2.0.0");
        using var b = new MarketplaceRegistryClient(sockets, "2.0.0");
        Assert.False(clientHandler.AllowAutoRedirect);
        Assert.False(sockets.AllowAutoRedirect);
    }

    [Theory]
    [InlineData("2.0.0", "MermaidDiagramApp/2.0.0")]
    [InlineData("v1.9.0", "MermaidDiagramApp/1.9.0")]
    [InlineData("2.0.0-beta.1", "MermaidDiagramApp/2.0.0-beta.1")]
    [InlineData("garbage", "MermaidDiagramApp/0.0.0")]
    [InlineData(null, "MermaidDiagramApp/0.0.0")]
    public void UserAgent_IsBuiltFromTheAppVersion(string? version, string expected)
    {
        using var client = new MarketplaceRegistryClient(new FakeHttpMessageHandler(), version!);
        Assert.Equal(expected, client.UserAgent);
    }

    [Fact]
    public async Task MissingOfflineCatalog_GivesEmptyCatalog_NeverThrows()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("x") };
        using var client = new MarketplaceRegistryClient(handler, "2.0.0", () => Now) { OfflineCatalogLoader = () => throw new IOException("gone") };

        var result = await client.FetchAsync(null, null, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Offline, result.Source);
        Assert.Empty(result.Catalog.Plugins);
    }

    // ---- Cache file helpers ----

    [Fact]
    public void CacheFile_RoundTrips_AsEtagFetchedUtcJson()
    {
        var path = Path.Combine(_dir, "sub", "marketplace-cache.json");
        var record = new MarketplaceCacheRecord("W/\"123\"", Now, CachedJson);

        Assert.True(MarketplaceRegistryClient.WriteCache(path, record));
        var read = MarketplaceRegistryClient.ReadCache(path);

        Assert.Equal(record, read);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(new[] { "etag", "fetchedUtc", "json" }, document.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void CacheFile_NullEtag_RoundTrips()
    {
        var path = Path.Combine(_dir, "c.json");
        Assert.True(MarketplaceRegistryClient.WriteCache(path, new MarketplaceCacheRecord(null, Now, CachedJson)));
        Assert.Null(MarketplaceRegistryClient.ReadCache(path)!.ETag);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"etag\":\"x\"}")]
    [InlineData("{\"fetchedUtc\":\"2027-01-01T00:00:00Z\",\"json\":5}")]
    [InlineData("{\"fetchedUtc\":\"nope\",\"json\":\"{}\"}")]
    [InlineData("{\"fetchedUtc\":\"2027-01-01T00:00:00Z\",\"json\":\"\"}")]
    public void CacheFile_Malformed_ReadsAsNull(string content)
    {
        var path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, content);
        Assert.Null(MarketplaceRegistryClient.ReadCache(path));
    }

    [Fact]
    public void CacheFile_MissingOrNullPath_ReadsAsNull_AndWriteFails()
    {
        Assert.Null(MarketplaceRegistryClient.ReadCache(Path.Combine(_dir, "missing.json")));
        Assert.Null(MarketplaceRegistryClient.ReadCache(null));
        Assert.False(MarketplaceRegistryClient.WriteCache(null, new MarketplaceCacheRecord(null, Now, "{}")));
        Assert.False(MarketplaceRegistryClient.WriteCache(Path.Combine(_dir, "x.json"), null));
    }

    [Fact]
    public async Task FetchWithCacheFile_WritesCache_ThenServesItFresh()
    {
        var path = Path.Combine(_dir, "marketplace-cache.json");
        var handler = new FakeHttpMessageHandler().Respond(_ => Ok(OnlineJson, "\"v7\""));
        using var client = Client(handler);

        var first = await client.FetchWithCacheFileAsync(path, forceRefresh: false, CancellationToken.None);
        var second = await client.FetchWithCacheFileAsync(path, forceRefresh: false, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Online, first.Source);
        Assert.Equal(MarketplaceCatalogSource.Cache, second.Source);
        Assert.True(second.FromFreshCache);
        Assert.Single(handler.Requests);
        Assert.Equal("\"v7\"", MarketplaceRegistryClient.ReadCache(path)!.ETag);
    }

    [Fact]
    public async Task FetchWithCacheFile_StaleCache_Sends304Revalidation_AndRefreshesTimestamp()
    {
        var path = Path.Combine(_dir, "marketplace-cache.json");
        MarketplaceRegistryClient.WriteCache(path, new MarketplaceCacheRecord("\"v7\"", Now.AddDays(-2), CachedJson));
        var handler = new FakeHttpMessageHandler().Respond(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var client = Client(handler);

        var result = await client.FetchWithCacheFileAsync(path, forceRefresh: false, CancellationToken.None);

        Assert.Equal("\"v7\"", handler.LastRequest.Header("If-None-Match"));
        Assert.True(result.NotModified);
        Assert.Equal(Now, MarketplaceRegistryClient.ReadCache(path)!.FetchedUtc);
    }

    [Fact]
    public async Task FetchWithCacheFile_Failure_LeavesCacheUntouched()
    {
        var path = Path.Combine(_dir, "marketplace-cache.json");
        var original = new MarketplaceCacheRecord("\"v7\"", Now.AddDays(-2), CachedJson);
        MarketplaceRegistryClient.WriteCache(path, original);
        var handler = new FakeHttpMessageHandler().RespondText("down", HttpStatusCode.ServiceUnavailable);
        using var client = Client(handler);

        var result = await client.FetchWithCacheFileAsync(path, forceRefresh: true, CancellationToken.None);

        Assert.Equal(MarketplaceCatalogSource.Cache, result.Source);
        Assert.Equal(original, MarketplaceRegistryClient.ReadCache(path));
    }

    [Fact]
    public void LoadOfflineCatalogJson_ReadsFile_OrNull()
    {
        var path = Path.Combine(_dir, "marketplace-catalog.json");
        File.WriteAllText(path, OfflineJson);
        Assert.Equal(OfflineJson, MarketplaceRegistryClient.LoadOfflineCatalogJson(path));
        Assert.Null(MarketplaceRegistryClient.LoadOfflineCatalogJson(Path.Combine(_dir, "nope.json")));
    }

    [Theory]
    [InlineData("https://github.com/a/b", true)]
    [InlineData("https://RAW.githubusercontent.com/a", true)]
    [InlineData("https://gist.github.com/a", false)]
    [InlineData("https://githubusercontent.com/a", false)]
    [InlineData("http://github.com/a", false)]
    [InlineData("https://github.com:443/a", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsAllowedUrl_Matrix(string? url, bool expected)
    {
        Assert.Equal(expected, MarketplaceRegistryClient.IsAllowedUrl(url));
    }

    /// <summary>Simulates a handler that followed a redirect on its own (the response's request URI is foreign).</summary>
    private sealed class FinalUriRewritingHandler : DelegatingHandler
    {
        private readonly Uri _final;

        public FinalUriRewritingHandler(HttpMessageHandler inner, Uri final) : base(inner) => _final = final;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, _final);
            return response;
        }
    }
}
