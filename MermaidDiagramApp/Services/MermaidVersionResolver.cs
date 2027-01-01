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
/// Chooses which Mermaid.js the preview loads: the downloaded update in <c>Data\Mermaid</c> or the
/// copy bundled in <c>Assets</c>, whichever has the higher semantic version (see
/// <see cref="Resolve(string, string)"/> for the exact rules). Pure file-system logic with explicit directories so
/// it can be unit tested; <see cref="ResolveDefault()"/> uses the app paths.
/// </summary>
public static class MermaidVersionResolver
{
    /// <summary>
    /// Version of the <c>mermaid.min.js</c> shipped in <c>Assets</c>; must match
    /// <c>Assets\mermaid-version.txt</c>. Used when no version file can be read.
    /// </summary>
    public const string BundledVersion = "13.0.0";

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
    /// Resolves the Mermaid.js script using the app's folders; with <paramref name="allowUserData"/>
    /// false (Microsoft Store edition, C9) <c>Data\Mermaid</c> is ignored and the bundled copy is used.
    /// </summary>
    public static MermaidScriptLocation ResolveDefault(bool allowUserData) =>
        allowUserData ? ResolveDefault() : ResolveBundled(AppEnvironment.AssetsPath);

    /// <summary>
    /// Like <see cref="Resolve(string, string)"/>, but with <paramref name="allowUserData"/> false the
    /// downloaded copy in <paramref name="userDataDirectory"/> is never read or returned.
    /// </summary>
    public static MermaidScriptLocation Resolve(string? userDataDirectory, string bundledDirectory, bool allowUserData) =>
        Resolve(allowUserData ? userDataDirectory : null, bundledDirectory);

    /// <summary>
    /// The bundled copy in <paramref name="bundledDirectory"/> (version from its <c>mermaid-version.txt</c>). Never throws.
    /// </summary>
    public static MermaidScriptLocation ResolveBundled(string bundledDirectory) =>
        Resolve(null, bundledDirectory);

    /// <summary>
    /// Picks the newer of the downloaded update in <paramref name="userDataDirectory"/> and the
    /// bundled copy in <paramref name="bundledDirectory"/>, so upgrading the app never downgrades
    /// Mermaid and an in-app update newer than the bundled copy is kept. Never throws.
    /// <list type="bullet">
    /// <item>No usable update (folder missing, script missing, empty or truncated): bundled.</item>
    /// <item>Both versions known: SemVer 2.0 precedence (<see cref="CompareVersions"/>) decides;
    /// e.g. Data 12.1.0 vs bundled 13.0.0 picks bundled, Data 13.1.0 vs bundled 13.0.0 picks Data,
    /// Data 13.0.0-rc.1 vs bundled 13.0.0 picks bundled.</item>
    /// <item>Same precedence (e.g. both 13.0.0): <c>Data\Mermaid</c>, deterministically.</item>
    /// <item>Either version missing or unparseable (nothing to compare): <c>Data\Mermaid</c>,
    /// since a usable downloaded script is an explicit user choice.</item>
    /// </list>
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
        if (TryCompareVersions(userVersion, bundledVersion, out var comparison) && comparison < 0)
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
    public static bool TryParseVersion(string? text, out Version version) =>
        TryParseSemVer(text, out version, out _);

    /// <summary>
    /// Compares two version strings by SemVer 2.0 precedence: major/minor/patch numerically
    /// (missing components count as 0, so "13" == "13.0.0"), then a release is newer than any of its
    /// pre-releases ("13.0.0-rc.1" &lt; "13.0.0"), pre-release identifiers compared per SemVer
    /// (numeric numerically, numeric &lt; alphanumeric, otherwise ordinal; more identifiers win a
    /// tie). Build metadata ("+...") and a leading "v" are ignored.
    /// </summary>
    /// <param name="comparison">Negative when <paramref name="left"/> is older, 0 when equal,
    /// positive when newer; 0 when the method returns false.</param>
    /// <returns>False when either version is missing or unparseable.</returns>
    public static bool TryCompareVersions(string? left, string? right, out int comparison)
    {
        comparison = 0;
        if (!TryParseSemVer(left, out var leftCore, out var leftPre)
            || !TryParseSemVer(right, out var rightCore, out var rightPre))
        {
            return false;
        }

        comparison = Normalize(leftCore).CompareTo(Normalize(rightCore));
        if (comparison == 0)
        {
            comparison = ComparePreRelease(leftPre, rightPre);
        }
        comparison = System.Math.Sign(comparison);
        return true;
    }

    /// <summary>
    /// SemVer comparison that treats unparseable versions as equal (0). Prefer
    /// <see cref="TryCompareVersions"/> when "unknown" must be distinguished from "equal".
    /// </summary>
    public static int CompareVersions(string? left, string? right) =>
        TryCompareVersions(left, right, out var comparison) ? comparison : 0;

    /// <summary>
    /// True when both versions parse and <paramref name="candidate"/> has higher SemVer precedence
    /// than <paramref name="reference"/>.
    /// </summary>
    public static bool IsNewer(string? candidate, string? reference) =>
        TryCompareVersions(candidate, reference, out var comparison) && comparison > 0;

    /// <summary>
    /// Splits "v13.0.0-rc.1+build" into its numeric core (13.0.0) and pre-release identifiers
    /// (["rc", "1"]). Build metadata and anything after a space are ignored.
    /// </summary>
    internal static bool TryParseSemVer(string? text, out Version core, out string[] preRelease)
    {
        core = new Version(0, 0);
        preRelease = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(text)) return false;

        var value = text.Trim().TrimStart('v', 'V');
        var end = value.IndexOfAny(new[] { '+', ' ' });
        if (end >= 0) value = value.Substring(0, end);

        var dash = value.IndexOf('-');
        var coreText = dash >= 0 ? value.Substring(0, dash) : value;
        if (coreText.Length == 0 || !coreText.All(c => char.IsDigit(c) || c == '.')) return false;
        if (!coreText.Contains('.')) coreText += ".0";
        if (!Version.TryParse(coreText, out var parsed)) return false;

        if (dash >= 0)
        {
            // Empty identifiers ("13.0.0-", "13.0.0-rc..1") are dropped rather than rejected.
            preRelease = value.Substring(dash + 1).Split('.', StringSplitOptions.RemoveEmptyEntries);
        }

        core = parsed;
        return true;
    }

    /// <summary>Fills unspecified components with 0 so "11.4" and "11.4.0" compare equal.</summary>
    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, System.Math.Max(v.Build, 0), System.Math.Max(v.Revision, 0));

    private static int ComparePreRelease(string[] left, string[] right)
    {
        // A version without pre-release identifiers has higher precedence.
        if (left.Length == 0 || right.Length == 0)
        {
            return right.Length.CompareTo(left.Length);
        }

        for (var i = 0; i < System.Math.Min(left.Length, right.Length); i++)
        {
            var leftIsNumber = ulong.TryParse(left[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var leftNumber);
            var rightIsNumber = ulong.TryParse(right[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rightNumber);

            int result;
            if (leftIsNumber && rightIsNumber) result = leftNumber.CompareTo(rightNumber);
            else if (leftIsNumber) result = -1;
            else if (rightIsNumber) result = 1;
            else result = string.CompareOrdinal(left[i], right[i]);

            if (result != 0) return result;
        }

        return left.Length.CompareTo(right.Length);
    }
}
