using System;
using System.IO;
using System.Linq;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Where the Mermaid.js script used by the preview comes from.
/// </summary>
public enum MermaidScriptSource
{
    /// <summary>Downloaded update in the writable data folder (<c>Data\Mermaid</c>).</summary>
    UserData,

    /// <summary>Copy shipped with the app in the <c>Assets</c> folder.</summary>
    Bundled
}

/// <summary>
/// The Mermaid.js script selected for the preview.
/// </summary>
/// <param name="Source">Whether the script is the downloaded update or the bundled copy.</param>
/// <param name="Directory">Folder containing <c>mermaid.min.js</c> (mapped into WebView2 for <see cref="MermaidScriptSource.UserData"/>).</param>
/// <param name="ScriptPath">Full path of <c>mermaid.min.js</c>.</param>
/// <param name="Version">Version read from <c>mermaid-version.txt</c> next to the script, or null if unknown.</param>
public sealed record MermaidScriptLocation(MermaidScriptSource Source, string Directory, string ScriptPath, string? Version)
{
    public bool IsUserData => Source == MermaidScriptSource.UserData;

    /// <summary>Human-readable source name for logs and the About dialog.</summary>
    public string SourceName => IsUserData ? @"Data\Mermaid" : "bundled Assets";

    /// <summary>The version, or "unknown" when no version file was found.</summary>
    public string DisplayVersion => string.IsNullOrWhiteSpace(Version) ? "unknown" : Version!;
}

/// <summary>
/// Chooses which Mermaid.js the preview loads: the downloaded update in <c>Data\Mermaid</c> when it
/// exists and is non-empty, otherwise the copy bundled in <c>Assets</c>. Pure file-system logic with
/// explicit directories so it can be unit tested; <see cref="ResolveDefault"/> uses the app paths.
/// </summary>
public static class MermaidVersionResolver
{
    public const string ScriptFileName = "mermaid.min.js";
    public const string VersionFileName = "mermaid-version.txt";
    public const string UserDataFolderName = "Mermaid";

    /// <summary>
    /// WebView2 virtual host mapped to <c>Data\Mermaid</c> when a downloaded update is in use.
    /// </summary>
    public const string UserDataVirtualHost = "mermaid-data.local";

    /// <summary>
    /// Smallest file accepted as a real mermaid.min.js; anything shorter is a truncated or failed download.
    /// </summary>
    internal const long MinimumScriptBytes = 1024;

    /// <summary>
    /// Returns the <c>Data\Mermaid</c> folder under the given writable data folder.
    /// </summary>
    public static string GetUserDataDirectory(string localDataPath) =>
        Path.Combine(localDataPath, UserDataFolderName);

    /// <summary>
    /// Resolves the Mermaid.js script using the app's data and asset folders.
    /// </summary>
    public static MermaidScriptLocation ResolveDefault() =>
        Resolve(GetUserDataDirectory(AppEnvironment.LocalDataPath), AppEnvironment.AssetsPath);

    /// <summary>
    /// Prefers <paramref name="userDataDirectory"/> when it holds a usable <c>mermaid.min.js</c>;
    /// falls back to <paramref name="bundledDirectory"/> when the update is missing, empty or
    /// truncated, or when its version is known to be older than the bundled one (e.g. after the
    /// app itself was upgraded). Never throws.
    /// </summary>
    public static MermaidScriptLocation Resolve(string? userDataDirectory, string bundledDirectory)
    {
        var bundledScript = Path.Combine(bundledDirectory, ScriptFileName);
        var bundledVersion = ReadVersion(bundledDirectory);
        var bundled = new MermaidScriptLocation(MermaidScriptSource.Bundled, bundledDirectory, bundledScript, bundledVersion);

        if (string.IsNullOrWhiteSpace(userDataDirectory))
        {
            return bundled;
        }

        var userScript = Path.Combine(userDataDirectory, ScriptFileName);
        if (!IsUsableScript(userScript))
        {
            return bundled;
        }

        var userVersion = ReadVersion(userDataDirectory);
        if (IsOlder(userVersion, bundledVersion))
        {
            return bundled;
        }

        return new MermaidScriptLocation(MermaidScriptSource.UserData, userDataDirectory, userScript, userVersion);
    }

    /// <summary>
    /// Builds the query string the host appends to UnifiedRenderer.html so the page loads Mermaid
    /// from the mapped <c>Data\Mermaid</c> host first. Empty for the bundled copy (the page then
    /// loads its local <c>mermaid.min.js</c>). The version is appended to the script URL so a new
    /// download is never served from a stale WebView2 cache entry.
    /// </summary>
    public static string BuildRendererQuery(MermaidScriptLocation location)
    {
        if (location == null || !location.IsUserData)
        {
            return string.Empty;
        }

        var scriptUrl = $"https://{UserDataVirtualHost}/{ScriptFileName}";
        if (!string.IsNullOrWhiteSpace(location.Version))
        {
            scriptUrl += "?v=" + Uri.EscapeDataString(location.Version!);
        }

        var query = "?mermaidDataUrl=" + Uri.EscapeDataString(scriptUrl);
        if (!string.IsNullOrWhiteSpace(location.Version))
        {
            query += "&mermaidDataVersion=" + Uri.EscapeDataString(location.Version!);
        }
        return query;
    }

    /// <summary>
    /// Reads and trims <c>mermaid-version.txt</c> in <paramref name="directory"/>; null if missing,
    /// empty or unreadable.
    /// </summary>
    public static string? ReadVersion(string directory)
    {
        try
        {
            var path = Path.Combine(directory, VersionFileName);
            if (!File.Exists(path)) return null;

            var text = File.ReadAllText(path).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="path"/> exists and is large enough to be a real script.
    /// </summary>
    internal static bool IsUsableScript(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length >= MinimumScriptBytes;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses a version string such as "11.4.0", "v11.4" or "11.0.0-rc.1" (pre-release suffix ignored).
    /// </summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;

        var core = text.Trim().TrimStart('v', 'V');
        var suffix = core.IndexOfAny(new[] { '-', '+', ' ' });
        if (suffix >= 0) core = core.Substring(0, suffix);
        if (core.Length == 0 || !core.All(c => char.IsDigit(c) || c == '.')) return false;
        if (!core.Contains('.')) core += ".0";

        if (Version.TryParse(core, out var parsed))
        {
            version = parsed;
            return true;
        }
        return false;
    }

    private static bool IsOlder(string? candidate, string? reference) =>
        TryParseVersion(candidate, out var a) && TryParseVersion(reference, out var b) && a < b;
}
