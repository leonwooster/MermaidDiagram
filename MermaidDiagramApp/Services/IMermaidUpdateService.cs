using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Encapsulates Mermaid.js version checking, downloading, and installation.
/// </summary>
public interface IMermaidUpdateService
{
    /// <summary>
    /// Checks the npm registry for a newer version of Mermaid.js.
    /// Returns UpdateAvailable=false on any network or parsing failure.
    /// </summary>
    Task<MermaidVersionInfo> CheckForUpdatesAsync();

    /// <summary>
    /// Automatic (startup) variant of <see cref="CheckForUpdatesAsync"/>: returns null without any
    /// network request when a check already succeeded within the last 24 hours; otherwise checks
    /// and records the time of a successful check.
    /// </summary>
    Task<MermaidVersionInfo?> ThrottledCheckForUpdatesAsync();

    /// <summary>
    /// True when the automatic update check has not succeeded within the last 24 hours.
    /// </summary>
    bool IsAutomaticCheckDue();

    /// <summary>
    /// Downloads the specified Mermaid.js version from the CDN and installs it
    /// to the local application data folder (<c>Data\Mermaid</c>).
    /// </summary>
    /// <param name="version">The version string to download (e.g. "11.4.0").</param>
    /// <returns>True if the update was installed successfully; false otherwise.</returns>
    Task<bool> DownloadAndInstallUpdateAsync(string version);

    /// <summary>
    /// Returns the version of the Mermaid.js the preview loads (the resolved active copy, so a stale
    /// <c>Data\Mermaid</c> download older than the bundled copy is never reported).
    /// Falls back to the bundled version (<see cref="MermaidVersionResolver.BundledVersion"/>) if no version file can be read.
    /// </summary>
    string GetCurrentVersion();

    /// <summary>
    /// Resolves which mermaid.min.js the preview loads: the newer (by SemVer) of a usable
    /// <c>Data\Mermaid</c> download and the bundled <c>Assets</c> copy; see
    /// <see cref="MermaidVersionResolver.Resolve(string, string)"/>.
    /// </summary>
    MermaidScriptLocation ResolveMermaidScript();

    /// <summary>
    /// Same as <see cref="ResolveMermaidScript()"/>, but with <paramref name="allowUserData"/> false the
    /// <c>Data\Mermaid</c> download is ignored and the bundled copy is always used (Microsoft Store
    /// edition, C9: <c>DistributionPolicy.AllowsMermaidRuntimeUpdates</c>).
    /// </summary>
    MermaidScriptLocation ResolveMermaidScript(bool allowUserData) =>
        allowUserData ? ResolveMermaidScript() : MermaidVersionResolver.ResolveBundled(AppEnvironment.AssetsPath);
}
