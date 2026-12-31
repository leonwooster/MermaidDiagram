using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services;

/// <summary>A GitHub release of the app.</summary>
/// <param name="TagName">Release tag as published ("v1.3.1").</param>
/// <param name="Version">Parsed tag.</param>
/// <param name="HtmlUrl">Release page.</param>
/// <param name="InstallerUrl">Download URL of the installer asset (Setup .exe, else .msi / .msix), if any.</param>
public sealed record AppReleaseInfo(
    string TagName,
    SemVersion Version,
    string HtmlUrl,
    string? InstallerUrl,
    string? Name,
    bool IsDraft,
    bool IsPrerelease,
    DateTimeOffset? PublishedAt)
{
    /// <summary>Where "Download" should go: the installer when the release has one, else the release page.</summary>
    public string DownloadUrl => string.IsNullOrEmpty(InstallerUrl) ? HtmlUrl : InstallerUrl!;
}

public enum AppUpdateStatus
{
    /// <summary>The installed version is the latest (or newer).</summary>
    UpToDate,

    /// <summary>A newer release exists.</summary>
    UpdateAvailable,

    /// <summary>A newer release exists, but the user chose "Skip this version" (automatic checks only).</summary>
    SkippedByUser,

    /// <summary>Automatic check not due yet (checked within the last 24 hours); nothing was fetched.</summary>
    NotDue,

    /// <summary>Offline, timed out, rate-limited, not found or an unreadable response.</summary>
    Failed
}

/// <summary>Outcome of an update check: what to show, never an exception.</summary>
public sealed record AppUpdateCheckResult(AppUpdateStatus Status, string CurrentVersion, AppReleaseInfo? Release, string Message)
{
    public bool IsUpdateAvailable => Status == AppUpdateStatus.UpdateAvailable;
}

/// <summary>A non-success HTTP answer from the GitHub API.</summary>
public sealed class AppUpdateHttpException : Exception
{
    public AppUpdateHttpException(HttpStatusCode statusCode, bool isRateLimited)
        : base($"GitHub returned {(int)statusCode} {statusCode}")
    {
        StatusCode = statusCode;
        IsRateLimited = isRateLimited;
    }

    public HttpStatusCode StatusCode { get; }
    public bool IsRateLimited { get; }
}

/// <summary>
/// Checks GitHub for a newer release of the app (Help > Check for App Updates…, and a throttled
/// check at startup). The network call is an injected delegate (or <see cref="HttpMessageHandler"/>),
/// so tests never touch the network. Never throws and never blocks: failures become
/// <see cref="AppUpdateStatus.Failed"/> with a friendly message.
/// </summary>
public sealed class AppUpdateService
{
    public const string RepositoryOwner = "leonwooster";
    public const string RepositoryName = "MermaidDiagram";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/leonwooster/MermaidDiagram/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/leonwooster/MermaidDiagram/releases";

    /// <summary>
    /// Version reported when the assembly version can't be read. Kept equal to the csproj
    /// &lt;Version&gt; (checked by VersionConsistencyTests).
    /// </summary>
    public const string FallbackCurrentVersion = "1.4.0";

    /// <summary>Settings keys (Data\settings.json).</summary>
    public const string LastCheckKey = "AppUpdate.LastCheckUtc";
    public const string SkippedVersionKey = "AppUpdate.SkippedVersion";

    public static readonly TimeSpan AutomaticCheckInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    private readonly string _currentVersion;
    private readonly Func<CancellationToken, Task<string>> _fetchLatestReleaseJson;
    private readonly IKeyValueStore? _store;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly ILogger? _logger;

    /// <summary>
    /// Production service: real HTTPS call to <see cref="LatestReleaseApiUrl"/>, settings in
    /// Data\settings.json, current version from the assembly.
    /// </summary>
    public AppUpdateService(ILogger? logger = null)
        : this(GetInstalledVersion(), CreateHttpFetcher(new HttpClientHandler(), GetInstalledVersion()), TryGetDefaultStore(), () => DateTimeOffset.UtcNow, logger)
    {
    }

    /// <summary>Uses <paramref name="handler"/> for HTTP (tests pass a fake handler).</summary>
    public AppUpdateService(string currentVersion, HttpMessageHandler handler, IKeyValueStore? store, Func<DateTimeOffset>? utcNow = null, ILogger? logger = null)
        : this(currentVersion, CreateHttpFetcher(handler, currentVersion), store, utcNow, logger)
    {
    }

    /// <summary>Fully injectable: the latest-release JSON comes from <paramref name="fetchLatestReleaseJson"/>.</summary>
    public AppUpdateService(
        string currentVersion,
        Func<CancellationToken, Task<string>> fetchLatestReleaseJson,
        IKeyValueStore? store,
        Func<DateTimeOffset>? utcNow = null,
        ILogger? logger = null)
    {
        _currentVersion = SemVersion.TryParse(currentVersion, out var parsed) ? parsed.ToString() : FallbackCurrentVersion;
        _fetchLatestReleaseJson = fetchLatestReleaseJson ?? throw new ArgumentNullException(nameof(fetchLatestReleaseJson));
        _store = store;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _logger = logger;
    }

    /// <summary>The running app's version ("1.4.0").</summary>
    public string CurrentVersion => _currentVersion;

    /// <summary>User-Agent sent to GitHub (required by its API): "MermaidDiagramApp/1.4.0".</summary>
    public static string GetUserAgent(string currentVersion) =>
        $"MermaidDiagramApp/{(SemVersion.TryParse(currentVersion, out var v) ? v.ToString() : FallbackCurrentVersion)}";

    /// <summary>The installed app's version from the assembly (Major.Minor.Build), or the fallback.</summary>
    public static string GetInstalledVersion()
    {
        try
        {
            var version = typeof(AppUpdateService).Assembly.GetName().Version;
            // 1.0.0.0 is the SDK default for a project without a <Version>: treat it as unknown
            if (version != null && (version.Major > 1 || version.Minor > 0 || version.Build > 0))
            {
                return $"{version.Major}.{version.Minor}.{System.Math.Max(0, version.Build)}";
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Could not read the app version: {ex.Message}");
        }
        return FallbackCurrentVersion;
    }

    /// <summary>
    /// Builds the HTTP delegate: GET <see cref="LatestReleaseApiUrl"/> with the GitHub headers and
    /// an <see cref="RequestTimeout"/> timeout; non-success answers throw <see cref="AppUpdateHttpException"/>.
    /// </summary>
    public static Func<CancellationToken, Task<string>> CreateHttpFetcher(HttpMessageHandler handler, string currentVersion)
    {
        if (handler == null) throw new ArgumentNullException(nameof(handler));
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = RequestTimeout };

        return async cancellationToken =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd(GetUserAgent(currentVersion));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var rateLimited = response.StatusCode == (HttpStatusCode)429
                    || (response.StatusCode == HttpStatusCode.Forbidden
                        && response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
                        && string.Join(",", remaining).Trim() == "0");
                throw new AppUpdateHttpException(response.StatusCode, rateLimited);
            }

            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        };
    }

    /// <summary>
    /// Reads a GitHub "release" JSON object. Returns false for unreadable JSON or a tag that is
    /// not a version.
    /// </summary>
    public static bool TryParseRelease(string? json, out AppReleaseInfo? release)
    {
        release = null;
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            var tag = GetString(root, "tag_name");
            if (!SemVersion.TryParse(tag, out var version))
            {
                // Some releases carry the version only in the name ("MermaidDiagram 1.3.1")
                var name = GetString(root, "name");
                if (!TryParseVersionFromName(name, out version)) return false;
            }

            var htmlUrl = GetString(root, "html_url");
            if (!IsHttpsUrl(htmlUrl)) htmlUrl = ReleasesPageUrl;

            DateTimeOffset? publishedAt = null;
            if (DateTimeOffset.TryParse(GetString(root, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var published))
            {
                publishedAt = published;
            }

            release = new AppReleaseInfo(
                tag ?? version.ToString(),
                version,
                htmlUrl!,
                FindInstallerUrl(root),
                GetString(root, "name"),
                GetBool(root, "draft"),
                GetBool(root, "prerelease"),
                publishedAt);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>True when the last automatic check is more than 24 hours ago (or never happened / unreadable / in the future).</summary>
    public bool IsAutomaticCheckDue()
    {
        var last = ReadLastCheck();
        if (last == null) return true;

        var now = _utcNow();
        if (last.Value > now) return true; // clock moved backwards
        return now - last.Value >= AutomaticCheckInterval;
    }

    /// <summary>The version the user chose to skip ("1.3.1"), if any.</summary>
    public string? GetSkippedVersion()
    {
        var value = ReadString(SkippedVersionKey);
        return SemVersion.TryParse(value, out var version) ? version.ToString() : null;
    }

    /// <summary>Stops automatic checks from announcing <paramref name="version"/> (manual checks still show it).</summary>
    public void SkipVersion(string version)
    {
        if (!SemVersion.TryParse(version, out var parsed)) return;
        WriteString(SkippedVersionKey, parsed.ToString());
    }

    /// <summary>
    /// Checks GitHub for the latest release. Automatic checks (<paramref name="isManual"/> false)
    /// run at most once per 24 hours and stay quiet about a skipped version; manual checks always
    /// fetch and always report. Drafts and pre-releases are ignored unless
    /// <paramref name="includePrereleases"/>. Never throws.
    /// </summary>
    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(bool isManual, bool includePrereleases = false, CancellationToken cancellationToken = default)
    {
        if (!isManual && !IsAutomaticCheckDue())
        {
            return new AppUpdateCheckResult(AppUpdateStatus.NotDue, _currentVersion, null, string.Empty);
        }

        string json;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            json = await _fetchLatestReleaseJson(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var message = DescribeFailure(ex, cancellationToken.IsCancellationRequested);
            _logger?.LogWarning($"App update check failed: {ex.GetType().Name}: {ex.Message}");
            return new AppUpdateCheckResult(AppUpdateStatus.Failed, _currentVersion, null, message);
        }

        // Got an answer: the next automatic check waits 24 hours
        if (!isManual) WriteString(LastCheckKey, _utcNow().ToString("o", CultureInfo.InvariantCulture));

        if (!TryParseRelease(json, out var release) || release == null)
        {
            _logger?.LogWarning("App update check: unreadable GitHub response");
            return new AppUpdateCheckResult(AppUpdateStatus.Failed, _currentVersion, null, "Couldn't read the latest release information from GitHub.");
        }

        var current = SemVersion.Parse(_currentVersion);
        var ignored = release.IsDraft || ((release.IsPrerelease || release.Version.IsPreRelease) && !includePrereleases);
        if (ignored || release.Version <= current)
        {
            return new AppUpdateCheckResult(AppUpdateStatus.UpToDate, _currentVersion, release, FormatUpToDate(_currentVersion));
        }

        if (!isManual && string.Equals(GetSkippedVersion(), release.Version.ToString(), StringComparison.Ordinal))
        {
            _logger?.LogInformation($"App update {release.Version} available but skipped by the user");
            return new AppUpdateCheckResult(AppUpdateStatus.SkippedByUser, _currentVersion, release, FormatAvailable(release, _currentVersion));
        }

        _logger?.LogInformation($"App update available: {release.Version} (installed {_currentVersion})");
        return new AppUpdateCheckResult(AppUpdateStatus.UpdateAvailable, _currentVersion, release, FormatAvailable(release, _currentVersion));
    }

    public static string FormatUpToDate(string currentVersion) => $"You're up to date (v{currentVersion}).";

    public static string FormatAvailable(AppReleaseInfo release, string currentVersion) =>
        $"MermaidDiagram v{release.Version} is available. You have v{currentVersion}.";

    /// <summary>Friendly text for a failed check.</summary>
    public static string DescribeFailure(Exception ex, bool cancelledByCaller = false) => ex switch
    {
        AppUpdateHttpException { IsRateLimited: true } => "GitHub's rate limit was reached. Please try again later.",
        AppUpdateHttpException { StatusCode: HttpStatusCode.NotFound } => "No published release was found on GitHub.",
        AppUpdateHttpException http => $"GitHub couldn't be reached ({(int)http.StatusCode}). Please try again later.",
        OperationCanceledException when !cancelledByCaller => "The update check timed out. Check your internet connection.",
        OperationCanceledException => "The update check was cancelled.",
        HttpRequestException => "Couldn't connect to GitHub. Check your internet connection.",
        _ => "Couldn't check for updates. Please try again later."
    };

    private static string? FindInstallerUrl(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        string? best = null;
        var bestRank = int.MaxValue;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = GetString(asset, "name") ?? string.Empty;
            var url = GetString(asset, "browser_download_url");
            if (!IsHttpsUrl(url)) continue;

            var rank = RankInstaller(name);
            if (rank < bestRank)
            {
                bestRank = rank;
                best = url;
            }
        }
        return bestRank == int.MaxValue ? null : best;
    }

    // Lower is better: Setup .exe, any .exe, .msi, .msixbundle / .msix; other assets don't count
    private static int RankInstaller(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.EndsWith(".exe", StringComparison.Ordinal)) return lower.Contains("setup", StringComparison.Ordinal) ? 0 : 1;
        if (lower.EndsWith(".msi", StringComparison.Ordinal)) return 2;
        if (lower.EndsWith(".msixbundle", StringComparison.Ordinal) || lower.EndsWith(".msix", StringComparison.Ordinal)) return 3;
        return int.MaxValue;
    }

    private static bool TryParseVersionFromName(string? name, out SemVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var token in name.Split(new[] { ' ', '\t', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.IndexOf('.') > 0 && SemVersion.TryParse(token, out version)) return true;
        }
        return false;
    }

    private static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private DateTimeOffset? ReadLastCheck()
    {
        var text = ReadString(LastCheckKey);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : null;
    }

    private string? ReadString(string key)
    {
        if (_store == null) return null;
        try
        {
            return _store.TryGetValue(key, out var value) ? value as string : null;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning($"Failed to read {key}: {ex.Message}");
            return null;
        }
    }

    private void WriteString(string key, string value)
    {
        if (_store == null) return;
        try
        {
            _store.Set(key, value);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning($"Failed to save {key}: {ex.Message}");
        }
    }

    private static IKeyValueStore? TryGetDefaultStore()
    {
        try
        {
            return PortableKeyValueStore.Instance;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"App update settings unavailable: {ex.Message}");
            return null;
        }
    }
}
