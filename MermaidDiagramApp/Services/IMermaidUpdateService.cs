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
    /// Returns the version of the Mermaid.js the preview loads (downloaded update or bundled copy).
    /// Falls back to "10.9.0" if no version file can be read.
    /// </summary>
    string GetCurrentVersion();

    /// <summary>
    /// Resolves which mermaid.min.js the preview loads: <c>Data\Mermaid</c> when present and
    /// non-empty, otherwise the bundled <c>Assets</c> copy.
    /// </summary>
    MermaidScriptLocation ResolveMermaidScript();
}
