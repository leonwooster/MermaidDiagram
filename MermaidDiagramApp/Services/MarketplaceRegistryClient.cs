using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Fetches the marketplace registry (spec §7.1/§7.2). One of the three code paths allowed to touch the network; the
/// <see cref="HttpMessageHandler"/> is injected (tests use a fake). Sends <c>If-None-Match</c>, honours a 24 h cache TTL,
/// times out after 8 s, follows at most 3 redirects by hand (each re-checked: https + <see cref="AllowedHosts"/>), caps the
/// body at 1 MB, and falls back to the (stale) cache and then the bundled offline catalog. Never throws.
/// Nothing calls it at startup: the UI fetches only when the Marketplace tab is opened or refreshed.
/// </summary>
public sealed class MarketplaceRegistryClient : IDisposable
{
    public const string DefaultRegistryUrl = "https://raw.githubusercontent.com/leonwooster/MermaidDiagram-plugins/main/registry/v1/plugins.json";

    /// <summary>Hosts the registry and packages may be fetched from (exact, case-insensitive match).</summary>
    public static IReadOnlyList<string> AllowedHosts { get; } = new[] { "raw.githubusercontent.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" };

    /// <summary>File name of the registry cache under the app data folder.</summary>
    public const string CacheFileName = "marketplace-cache.json";

    /// <summary>File name of the offline fallback catalog under <c>Assets</c>.</summary>
    public const string OfflineCatalogFileName = "marketplace-catalog.json";

    public const int MaxRedirects = 3;

    /// <summary>Largest cache file read back (the JSON inside is capped at 1 MB by the parser).</summary>
    public const int MaxCacheFileBytes = 3 * 1024 * 1024;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;

    public MarketplaceRegistryClient(HttpMessageHandler handler, string appVersion, Func<DateTimeOffset>? clock = null, string? registryUrl = null)
    {
        if (handler == null) throw new ArgumentNullException(nameof(handler));
        MarketplaceHttp.TryDisableAutoRedirect(handler);
        _http = new HttpClient(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        RegistryUrl = string.IsNullOrWhiteSpace(registryUrl) ? DefaultRegistryUrl : registryUrl.Trim();
        UserAgent = MarketplaceHttp.BuildUserAgent(appVersion);
        OfflineCatalogLoader = () => LoadOfflineCatalogJson();
    }

    public string RegistryUrl { get; }

    /// <summary>"MermaidDiagramApp/&lt;appVersion&gt;".</summary>
    public string UserAgent { get; }

    /// <summary>Whole-request timeout (default 8 s).</summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>Returns the offline catalog text (default: <c>&lt;app&gt;/Assets/marketplace-catalog.json</c>). Tests inject text.</summary>
    public Func<string?> OfflineCatalogLoader { get; init; }

    /// <summary>Default cache path: <c>AppStoragePaths.Current.GetDataFile("marketplace-cache.json")</c>.</summary>
    public static string DefaultCachePath => AppStoragePaths.Current.GetDataFile(CacheFileName);

    /// <summary>Default offline catalog path next to the executable.</summary>
    public static string DefaultOfflineCatalogPath => Path.Combine(AppContext.BaseDirectory, "Assets", OfflineCatalogFileName);

    /// <summary>True for an absolute https URL on an <see cref="AllowedHosts"/> host, default port, no user info.</summary>
    public static bool IsAllowedUrl(string? url) =>
        url != null && url.Length <= MarketplaceRegistryParser.MaxUrlLength && Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsAllowedUri(uri);

    public static bool IsAllowedUri(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort) return false;
        var host = uri.IdnHost;
        foreach (var allowed in AllowedHosts)
        {
            if (string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// Spec shape: always asks the registry (with <c>If-None-Match: etag</c> when <paramref name="cachedJson"/> is given);
    /// 304 reuses <paramref name="cachedJson"/>; any failure falls back to <paramref name="cachedJson"/>, then to the offline catalog.
    /// </summary>
    public Task<MarketplaceFetchResult> FetchAsync(string? cachedJson, string? etag, CancellationToken ct)
    {
        var cache = string.IsNullOrEmpty(cachedJson) ? null : new MarketplaceCacheRecord(etag, DateTimeOffset.MinValue, cachedJson);
        return FetchAsync(cache, forceRefresh: true, ct);
    }

    /// <summary>
    /// Cache-aware fetch: a parsable cache younger than <see cref="CacheTtl"/> is returned without a request unless
    /// <paramref name="forceRefresh"/>; otherwise a conditional GET is sent. Never throws.
    /// </summary>
    public async Task<MarketplaceFetchResult> FetchAsync(MarketplaceCacheRecord? cache, bool forceRefresh, CancellationToken ct)
    {
        try
        {
            var now = _clock();
            MarketplaceParseResult? cached = null;
            if (cache != null && !string.IsNullOrEmpty(cache.Json))
            {
                cached = MarketplaceRegistryParser.Parse(cache.Json);
                if (!cached.IsUsable) cached = null;
            }

            if (cached != null && !forceRefresh && cache!.FetchedUtc <= now && now - cache.FetchedUtc < CacheTtl)
            {
                return new MarketplaceFetchResult(cached.Catalog, MarketplaceCatalogSource.Cache, cached.Diagnostics)
                {
                    FetchedUtc = cache.FetchedUtc,
                    FromFreshCache = true,
                };
            }

            if (!IsAllowedUrl(RegistryUrl))
            {
                return Fallback(cache, cached, "The marketplace address isn't an allowed https address.", null, false);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(Timeout);
            var conditionalEtag = cached != null ? cache!.ETag : null;

            HttpResponseMessage? response = null;
            try
            {
                var send = await MarketplaceHttp.SendWithRedirectsAsync(_http, new Uri(RegistryUrl), UserAgent, conditionalEtag,
                    "application/json", timeoutCts.Token).ConfigureAwait(false);
                if (send.Error != null) return Fallback(cache, cached, send.Error, null, false);
                response = send.Response!;

                var status = (int)response.StatusCode;
                if (response.StatusCode == HttpStatusCode.NotModified)
                {
                    if (cached != null)
                    {
                        return new MarketplaceFetchResult(cached.Catalog, MarketplaceCatalogSource.Online, cached.Diagnostics)
                        {
                            FetchedUtc = now,
                            NotModified = true,
                            StatusCode = status,
                            CacheToWrite = new MarketplaceCacheRecord(ReadEtag(response) ?? cache!.ETag, now, cache!.Json),
                        };
                    }
                    return Fallback(cache, cached, "The marketplace answered without a catalog.", status, false);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return Fallback(cache, cached, $"The marketplace isn't available right now (HTTP {status}).", status, false);
                }

                var body = await MarketplaceHttp.ReadCappedStringAsync(response, MarketplaceRegistryParser.MaxBytes, timeoutCts.Token).ConfigureAwait(false);
                if (body == null)
                {
                    return Fallback(cache, cached, "The marketplace catalog is larger than 1 MB.", status, false);
                }

                var parsed = MarketplaceRegistryParser.Parse(body);
                if (!parsed.IsUsable)
                {
                    return Fallback(cache, cached, "The marketplace catalog couldn't be read.", status, false, parsed.Diagnostics);
                }

                return new MarketplaceFetchResult(parsed.Catalog, MarketplaceCatalogSource.Online, parsed.Diagnostics)
                {
                    FetchedUtc = now,
                    StatusCode = status,
                    CacheToWrite = new MarketplaceCacheRecord(ReadEtag(response), now, body),
                };
            }
            catch (OperationCanceledException)
            {
                var canceled = ct.IsCancellationRequested;
                return Fallback(cache, cached, canceled ? "Refresh canceled." : "The marketplace didn't answer in time.", null, canceled);
            }
            catch (HttpRequestException)
            {
                return Fallback(cache, cached, "Couldn't reach the marketplace. Check your internet connection.", null, false);
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fallback(cache, null, "Couldn't reach the marketplace.", null, ct.IsCancellationRequested);
        }
    }

    /// <summary>
    /// What the UI calls: reads <paramref name="cachePath"/>, fetches (TTL-aware unless <paramref name="forceRefresh"/>)
    /// and writes the new cache record. Never throws.
    /// </summary>
    public async Task<MarketplaceFetchResult> FetchWithCacheFileAsync(string cachePath, bool forceRefresh, CancellationToken ct)
    {
        var cache = ReadCache(cachePath);
        var result = await FetchAsync(cache, forceRefresh, ct).ConfigureAwait(false);
        if (result.CacheToWrite != null) WriteCache(cachePath, result.CacheToWrite);
        return result;
    }

    /// <summary>Reads <c>{etag, fetchedUtc, json}</c>; null when missing, too large or malformed. Never throws.</summary>
    public static MarketplaceCacheRecord? ReadCache(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            if (new FileInfo(path).Length > MaxCacheFileBytes) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("json", out var json) || json.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("fetchedUtc", out var fetched) || fetched.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(fetched.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var fetchedUtc))
            {
                return null;
            }
            string? etag = null;
            if (root.TryGetProperty("etag", out var etagElement) && etagElement.ValueKind == JsonValueKind.String) etag = etagElement.GetString();
            var text = json.GetString();
            if (string.IsNullOrEmpty(text)) return null;
            return new MarketplaceCacheRecord(etag, fetchedUtc.ToUniversalTime(), text);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Writes the cache atomically (temp file + replace). Returns false on any failure. Never throws.</summary>
    public static bool WriteCache(string? path, MarketplaceCacheRecord? record)
    {
        if (string.IsNullOrWhiteSpace(path) || record == null) return false;
        var temp = path + ".tmp";
        try
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            using (var stream = new MemoryStream())
            {
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
                {
                    writer.WriteStartObject();
                    if (record.ETag != null) writer.WriteString("etag", record.ETag);
                    else writer.WriteNull("etag");
                    writer.WriteString("fetchedUtc", record.FetchedUtc.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture));
                    writer.WriteString("json", record.Json);
                    writer.WriteEndObject();
                }
                File.WriteAllBytes(temp, stream.ToArray());
            }
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
            return false;
        }
    }

    /// <summary>Reads the offline catalog text (≤ 1 MB); null when missing or unreadable. Never throws.</summary>
    public static string? LoadOfflineCatalogJson(string? path = null)
    {
        try
        {
            var file = string.IsNullOrWhiteSpace(path) ? DefaultOfflineCatalogPath : path;
            if (!File.Exists(file) || new FileInfo(file).Length > MarketplaceRegistryParser.MaxBytes) return null;
            return File.ReadAllText(file, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Parses the offline catalog (empty catalog when missing). Never throws.</summary>
    public MarketplaceParseResult LoadOfflineCatalog()
    {
        string? text;
        try { text = OfflineCatalogLoader?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { text = null; }
        return MarketplaceRegistryParser.Parse(text);
    }

    public void Dispose() => _http.Dispose();

    private MarketplaceFetchResult Fallback(MarketplaceCacheRecord? cache, MarketplaceParseResult? cached, string error, int? status, bool canceled,
        IReadOnlyList<MarketplaceDiagnostic>? fetchDiagnostics = null)
    {
        if (cached == null && cache != null && !string.IsNullOrEmpty(cache.Json))
        {
            var reparsed = MarketplaceRegistryParser.Parse(cache.Json);
            if (reparsed.IsUsable) cached = reparsed;
        }

        if (cached != null)
        {
            return new MarketplaceFetchResult(cached.Catalog, MarketplaceCatalogSource.Cache, cached.Diagnostics)
            {
                FetchedUtc = cache!.FetchedUtc == DateTimeOffset.MinValue ? null : cache.FetchedUtc,
                StatusCode = status,
                Error = error,
                WasCanceled = canceled,
            };
        }

        var offline = LoadOfflineCatalog();
        var diagnostics = new List<MarketplaceDiagnostic>();
        if (fetchDiagnostics != null) diagnostics.AddRange(fetchDiagnostics);
        diagnostics.AddRange(offline.Diagnostics);
        return new MarketplaceFetchResult(offline.Catalog, MarketplaceCatalogSource.Offline, diagnostics)
        {
            StatusCode = status,
            Error = error,
            WasCanceled = canceled,
        };
    }

    private static string? ReadEtag(HttpResponseMessage response)
    {
        var tag = response.Headers.ETag;
        if (tag != null) return tag.ToString();
        return response.Headers.TryGetValues("ETag", out var values) ? string.Join(",", values) : null;
    }
}

/// <summary>Shared HTTP plumbing for the registry client and the package downloader (manual, re-checked redirects).</summary>
internal static class MarketplaceHttp
{
    public static string BuildUserAgent(string? appVersion)
    {
        var version = SemVersion.TryParse(appVersion, out var parsed) ? parsed.ToString() : "0.0.0";
        return "MermaidDiagramApp/" + version;
    }

    /// <summary>Turns off automatic redirects on the standard handlers so every hop is re-checked here. Best effort.</summary>
    public static void TryDisableAutoRedirect(HttpMessageHandler handler)
    {
        try
        {
            switch (handler)
            {
                case HttpClientHandler clientHandler:
                    clientHandler.AllowAutoRedirect = false;
                    break;
                case SocketsHttpHandler socketsHandler:
                    socketsHandler.AllowAutoRedirect = false;
                    break;
            }
        }
        catch (InvalidOperationException)
        {
            // Already used: the final-URL check in SendWithRedirectsAsync still refuses foreign hosts.
        }
    }

    public readonly record struct SendResult(HttpResponseMessage? Response, string? Error, Uri? FinalUri);

    /// <summary>
    /// GET <paramref name="uri"/> with up to <see cref="MarketplaceRegistryClient.MaxRedirects"/> manual redirects; every hop
    /// (and the handler's final URL) must pass <see cref="MarketplaceRegistryClient.IsAllowedUri"/>. Headers only are read.
    /// </summary>
    public static async Task<SendResult> SendWithRedirectsAsync(HttpClient http, Uri uri, string userAgent, string? ifNoneMatch, string accept, CancellationToken ct)
    {
        var current = uri;
        for (var hop = 0; ; hop++)
        {
            if (!MarketplaceRegistryClient.IsAllowedUri(current))
            {
                return new SendResult(null, "Refused to connect to " + Describe(current) + " (only https GitHub addresses are allowed).", current);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            request.Headers.TryAddWithoutValidation("Accept", accept);
            if (!string.IsNullOrEmpty(ifNoneMatch)) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);

            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null) return new SendResult(null, "The server sent a redirect without an address.", current);
                if (hop >= MarketplaceRegistryClient.MaxRedirects) return new SendResult(null, "Too many redirects.", current);
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            // A handler that still follows redirects itself: refuse when it ended up somewhere not allowed.
            var final = response.RequestMessage?.RequestUri;
            if (final != null && final.IsAbsoluteUri && !MarketplaceRegistryClient.IsAllowedUri(final))
            {
                response.Dispose();
                return new SendResult(null, "Refused to connect to " + Describe(final) + " (only https GitHub addresses are allowed).", final);
            }
            return new SendResult(response, null, final != null && final.IsAbsoluteUri ? final : current);
        }
    }

    /// <summary>Reads the body as UTF-8 text; null when it exceeds <paramref name="maxBytes"/>.</summary>
    public static async Task<string?> ReadCappedStringAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long declared && declared > maxBytes) return null;
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false);
            if (read <= 0) break;
            if (buffer.Length + read > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
    }

    private static string Describe(Uri uri)
    {
        try
        {
            return uri.IsAbsoluteUri ? uri.Scheme + "://" + uri.Host : "a relative address";
        }
        catch (InvalidOperationException)
        {
            return "an invalid address";
        }
    }
}
