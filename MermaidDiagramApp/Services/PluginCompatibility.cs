using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>App version range and manifest version checks (spec §3.3). Pure; separate from validity.</summary>
public static class PluginCompatibility
{
    /// <summary>Highest <c>manifestVersion</c> this app understands.</summary>
    public const int SupportedManifestVersion = 1;

    public static PluginCompatibilityResult Check(PluginManifest manifest, SemVersion appVersion) =>
        Check(manifest.ManifestVersion, manifest.MinAppVersion, manifest.MaxAppVersion, appVersion);

    /// <summary>
    /// <paramref name="minAppVersion"/> is compared against the app's release version (a 1.9.0 pre-release build
    /// loads plugins that require 1.9.0); <paramref name="maxAppVersion"/> is inclusive.
    /// </summary>
    public static PluginCompatibilityResult Check(int manifestVersion, SemVersion? minAppVersion, SemVersion? maxAppVersion, SemVersion appVersion)
    {
        if (manifestVersion > SupportedManifestVersion)
        {
            return new PluginCompatibilityResult(false, $"Made for a newer MermaidDiagram (manifest version {manifestVersion})");
        }

        var appRelease = new SemVersion(appVersion.Major, appVersion.Minor, appVersion.Patch);
        if (minAppVersion is { } min && appRelease < min)
        {
            return new PluginCompatibilityResult(false, $"Requires MermaidDiagram {min} or later");
        }
        if (maxAppVersion is { } max && appVersion > max)
        {
            return new PluginCompatibilityResult(false, $"Works up to MermaidDiagram {max}");
        }
        return PluginCompatibilityResult.Compatible;
    }

    public static bool IsCompatible(PluginManifest manifest, SemVersion appVersion) => Check(manifest, appVersion).IsCompatible;
}
