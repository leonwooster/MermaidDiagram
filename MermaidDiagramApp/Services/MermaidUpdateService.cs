using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Manages Mermaid.js version checking, downloading, and installation.
/// Extracted from MainWindow update logic.
/// </summary>
public class MermaidUpdateService : IMermaidUpdateService
{
    internal const string DefaultVersion = MermaidVersionResolver.BundledVersion;

    /// <summary>
    /// Manifest of the latest published version only (~4 KB) instead of the full package
    /// document at https://registry.npmjs.org/mermaid (~1.3 MB).
    /// </summary>
    internal const string NpmLatestUrl = "https://registry.npmjs.org/mermaid/latest";

    private const string CdnUrlTemplate = "https://cdn.jsdelivr.net/npm/mermaid@{0}/dist/mermaid.min.js";

    /// <summary>Settings key holding the UTC time of the last successful automatic check.</summary>
    internal const string LastAutomaticCheckKey = "MermaidLastUpdateCheckUtc";

    /// <summary>Automatic (startup) update checks run at most once per this interval.</summary>
    public static readonly TimeSpan AutomaticCheckInterval = TimeSpan.FromHours(24);

    private readonly ILogger _logger;
    private readonly HttpClient _httpClient;
    private readonly Func<IKeyValueStore?> _settingsFactory;
    private readonly Func<string> _userDataDirectoryFactory;
    private readonly Func<string> _bundledDirectoryFactory;
    private readonly Func<DateTimeOffset> _utcNow;

    public MermaidUpdateService(ILogger logger)
        : this(logger, new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
    {
    }

    /// <summary>
    /// Constructor that accepts an HttpClient for testability.
    /// </summary>
    internal MermaidUpdateService(ILogger logger, HttpClient httpClient)
        : this(
            logger,
            httpClient,
            () => PortableKeyValueStore.Instance,
            () => MermaidVersionResolver.GetUserDataDirectory(AppEnvironment.LocalDataPath),
            () => AppEnvironment.AssetsPath,
            () => DateTimeOffset.UtcNow)
    {
    }

    /// <summary>
    /// Fully injectable constructor for tests: explicit settings store, folders and clock.
    /// </summary>
    internal MermaidUpdateService(
        ILogger logger,
        HttpClient httpClient,
        Func<IKeyValueStore?> settingsFactory,
        Func<string> userDataDirectoryFactory,
        Func<string> bundledDirectoryFactory,
        Func<DateTimeOffset> utcNow)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _settingsFactory = settingsFactory ?? throw new ArgumentNullException(nameof(settingsFactory));
        _userDataDirectoryFactory = userDataDirectoryFactory ?? throw new ArgumentNullException(nameof(userDataDirectoryFactory));
        _bundledDirectoryFactory = bundledDirectoryFactory ?? throw new ArgumentNullException(nameof(bundledDirectoryFactory));
        _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
    }

    public MermaidScriptLocation ResolveMermaidScript()
    {
        try
        {
            return MermaidVersionResolver.Resolve(_userDataDirectoryFactory(), _bundledDirectoryFactory());
        }
        catch (Exception ex)
        {
            // Path resolution failed (e.g. data folder unavailable): report the bundled copy.
            _logger.LogWarning($"Failed to resolve Mermaid.js location: {ex.Message}");
            var bundled = SafeBundledDirectory();
            return new MermaidScriptLocation(
                MermaidScriptSource.Bundled,
                bundled,
                Path.Combine(bundled, MermaidVersionResolver.ScriptFileName),
                null);
        }
    }

    /// <summary>
    /// With <paramref name="allowUserData"/> false (Microsoft Store edition, C9) the downloaded
    /// <c>Data\Mermaid</c> copy is never considered; true is identical to <see cref="ResolveMermaidScript()"/>.
    /// </summary>
    public MermaidScriptLocation ResolveMermaidScript(bool allowUserData)
    {
        if (allowUserData)
        {
            return ResolveMermaidScript();
        }

        try
        {
            return MermaidVersionResolver.ResolveBundled(_bundledDirectoryFactory());
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Failed to resolve the bundled Mermaid.js location: {ex.Message}");
            var bundled = SafeBundledDirectory();
            return new MermaidScriptLocation(
                MermaidScriptSource.Bundled,
                bundled,
                Path.Combine(bundled, MermaidVersionResolver.ScriptFileName),
                null);
        }
    }

    public string GetCurrentVersion()
    {
        var location = ResolveMermaidScript();
        if (!string.IsNullOrWhiteSpace(location.Version))
        {
            _logger.LogDebug($"Current Mermaid.js version: {location.Version} ({location.SourceName})");
            return location.Version!;
        }

        _logger.LogWarning("Mermaid.js version file not found or empty, returning default version");
        return DefaultVersion;
    }

    public async Task<MermaidVersionInfo> CheckForUpdatesAsync()
    {
        var currentVersion = GetCurrentVersion();
        var latestVersion = await FetchLatestVersionAsync().ConfigureAwait(false);
        if (latestVersion == null)
        {
            return new MermaidVersionInfo(currentVersion, currentVersion, false);
        }

        _logger.LogInformation($"Latest Mermaid.js version from npm: {latestVersion}, Current version: {currentVersion}");
        var updateAvailable = CompareVersions(currentVersion, latestVersion);
        return new MermaidVersionInfo(currentVersion, latestVersion, updateAvailable);
    }

    public bool IsAutomaticCheckDue()
    {
        var last = GetLastAutomaticCheckUtc();
        return IsCheckDue(last, _utcNow(), AutomaticCheckInterval);
    }

    public async Task<MermaidVersionInfo?> ThrottledCheckForUpdatesAsync()
    {
        if (!IsAutomaticCheckDue())
        {
            _logger.LogDebug("Skipping automatic Mermaid.js update check (checked within the last 24 hours)");
            return null;
        }

        var currentVersion = GetCurrentVersion();
        var latestVersion = await FetchLatestVersionAsync().ConfigureAwait(false);
        if (latestVersion == null)
        {
            // Not recorded: a failed check (offline, timeout) is retried on the next start.
            return new MermaidVersionInfo(currentVersion, currentVersion, false);
        }

        RecordAutomaticCheck(_utcNow());
        _logger.LogInformation($"Latest Mermaid.js version from npm: {latestVersion}, Current version: {currentVersion}");
        return new MermaidVersionInfo(currentVersion, latestVersion, CompareVersions(currentVersion, latestVersion));
    }

    public async Task<bool> DownloadAndInstallUpdateAsync(string version)
    {
        if (string.IsNullOrEmpty(version))
        {
            _logger.LogError("Cannot download update: version string is null or empty");
            return false;
        }

        string? tempScriptPath = null;
        try
        {
            var downloadUrl = string.Format(CultureInfo.InvariantCulture, CdnUrlTemplate, version);
            var newMermaidJsContent = await _httpClient.GetStringAsync(downloadUrl).ConfigureAwait(false);

            if (newMermaidJsContent.Length < MermaidVersionResolver.MinimumScriptBytes)
            {
                _logger.LogError($"Downloaded mermaid.min.js {version} is too small ({newMermaidJsContent.Length} characters); not installing");
                return false;
            }

            var mermaidFolderPath = _userDataDirectoryFactory();
            Directory.CreateDirectory(mermaidFolderPath);

            // Write to a temp file and swap it in, so a failed write never leaves a truncated
            // script that the resolver would pick up on the next start.
            var localFilePath = Path.Combine(mermaidFolderPath, MermaidVersionResolver.ScriptFileName);
            tempScriptPath = localFilePath + ".download";
            await File.WriteAllTextAsync(tempScriptPath, newMermaidJsContent).ConfigureAwait(false);
            File.Move(tempScriptPath, localFilePath, overwrite: true);
            tempScriptPath = null;
            _logger.LogInformation($"Successfully saved mermaid.min.js {version} to {localFilePath}");

            var versionFilePath = Path.Combine(mermaidFolderPath, MermaidVersionResolver.VersionFileName);
            await File.WriteAllTextAsync(versionFilePath, version).ConfigureAwait(false);
            _logger.LogInformation($"Successfully saved version {version} to {versionFilePath}");

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError($"Failed to download and install Mermaid.js update: {ex.Message}", ex);
            return false;
        }
        finally
        {
            if (tempScriptPath != null)
            {
                try { File.Delete(tempScriptPath); } catch { /* best effort */ }
            }
        }
    }

    /// <summary>
    /// True when no automatic check has been recorded, the recorded time is in the future (clock
    /// changed), or at least <paramref name="interval"/> has passed since it.
    /// </summary>
    internal static bool IsCheckDue(DateTimeOffset? lastCheckUtc, DateTimeOffset nowUtc, TimeSpan interval)
    {
        if (lastCheckUtc == null) return true;
        var elapsed = nowUtc - lastCheckUtc.Value;
        return elapsed < TimeSpan.Zero || elapsed >= interval;
    }

    /// <summary>
    /// Extracts the version from an npm response: the <c>version</c> field of
    /// <c>/mermaid/latest</c>, or <c>dist-tags.latest</c> of the full package document.
    /// Returns null if neither is present. Throws <see cref="JsonException"/> for invalid JSON.
    /// </summary>
    internal static string? ParseLatestVersion(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String)
        {
            var text = version.GetString();
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
        }

        if (root.TryGetProperty("dist-tags", out var distTags)
            && distTags.ValueKind == JsonValueKind.Object
            && distTags.TryGetProperty("latest", out var latest)
            && latest.ValueKind == JsonValueKind.String)
        {
            var text = latest.GetString();
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
        }

        return null;
    }

    /// <summary>
    /// Compares two version strings by SemVer precedence (the same rules the resolver uses to pick
    /// between <c>Data\Mermaid</c> and the bundled copy). Returns true if latest is newer than
    /// current; false when they are equal, latest is older, or either is malformed.
    /// </summary>
    internal static bool CompareVersions(string currentVersionStr, string latestVersionStr) =>
        MermaidVersionResolver.IsNewer(latestVersionStr, currentVersionStr);

    /// <summary>
    /// Downloads the npm "latest" manifest and returns its version, or null on any failure.
    /// </summary>
    private async Task<string?> FetchLatestVersionAsync()
    {
        try
        {
            var response = await _httpClient.GetStringAsync(NpmLatestUrl).ConfigureAwait(false);
            if (string.IsNullOrEmpty(response))
            {
                _logger.LogWarning("Received empty response from npm registry");
                return null;
            }

            var latest = ParseLatestVersion(response);
            if (string.IsNullOrEmpty(latest))
            {
                _logger.LogWarning("Could not find latest version in npm registry response");
            }
            return latest;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError($"HTTP error checking for Mermaid.js updates: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError($"Timeout checking for Mermaid.js updates: {ex.Message}", ex);
        }
        catch (JsonException ex)
        {
            _logger.LogError($"JSON parsing error checking for Mermaid.js updates: {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            _logger.LogError($"Unexpected error checking for Mermaid.js updates: {ex.Message}", ex);
        }
        return null;
    }

    private DateTimeOffset? GetLastAutomaticCheckUtc()
    {
        try
        {
            var settings = _settingsFactory();
            if (settings != null
                && settings.TryGetValue(LastAutomaticCheckKey, out var value)
                && value is string text
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                return parsed.ToUniversalTime();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug($"Could not read last Mermaid.js update check time: {ex.Message}");
        }
        return null;
    }

    private void RecordAutomaticCheck(DateTimeOffset nowUtc)
    {
        try
        {
            _settingsFactory()?.Set(LastAutomaticCheckKey, nowUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            _logger.LogDebug($"Could not persist Mermaid.js update check time: {ex.Message}");
        }
    }

    private string SafeBundledDirectory()
    {
        try { return _bundledDirectoryFactory(); }
        catch { return AppContext.BaseDirectory; }
    }
}
