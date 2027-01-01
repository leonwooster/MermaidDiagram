using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Checks a staged marketplace package against its catalog entry before the review panel is shown (spec §7.2):
/// the manifest id equals the entry id, the version equals <c>latest.version</c>, the tier matches, and every
/// requested permission was declared in the catalog entry. Pure; never throws.
/// </summary>
public static class MarketplaceInstallVerifier
{
    public static bool TryVerify(MarketplaceEntry entry, PluginInstallPreparation prep, out string? error)
    {
        error = null;
        try
        {
            if (entry == null)
            {
                error = "No catalog entry to check the package against.";
                return false;
            }
            if (entry.Bundled)
            {
                error = "This plugin ships with MermaidDiagram and isn't installed from the marketplace.";
                return false;
            }
            if (prep == null)
            {
                error = "The package couldn't be prepared.";
                return false;
            }
            if (!prep.Success)
            {
                error = string.IsNullOrWhiteSpace(prep.Error) ? "The package couldn't be prepared." : prep.Error;
                return false;
            }

            var manifest = prep.Candidate?.Manifest;
            if (manifest == null)
            {
                error = "The package has no valid plugin.json.";
                return false;
            }
            if (!string.Equals(manifest.Id, entry.Id, StringComparison.Ordinal))
            {
                error = $"The package is plugin '{manifest.Id}', but the catalog lists '{entry.Id}'.";
                return false;
            }
            if (manifest.Version != entry.Latest.Version || !string.Equals(manifest.Version.ToString(), entry.Latest.Version.ToString(), StringComparison.Ordinal))
            {
                error = $"The package is version {manifest.Version}, but the catalog lists {entry.Latest.Version}.";
                return false;
            }
            if (manifest.Tier != entry.Tier)
            {
                error = "The package's plugin type doesn't match the catalog.";
                return false;
            }

            var extra = UndeclaredPermissions(entry, manifest.Permissions);
            if (extra.Count > 0)
            {
                error = "The package asks for permissions the catalog doesn't list: " + string.Join(", ", extra) + ".";
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = "The package couldn't be checked.";
            return false;
        }
    }

    /// <summary>Requested permissions that the catalog entry does not declare (ordinal, in request order).</summary>
    public static IReadOnlyList<string> UndeclaredPermissions(MarketplaceEntry entry, IEnumerable<string>? requested)
    {
        if (requested == null) return Array.Empty<string>();
        var declared = new HashSet<string>(entry?.Permissions ?? Array.Empty<string>(), StringComparer.Ordinal);
        return requested.Where(p => p != null && !declared.Contains(p)).Distinct(StringComparer.Ordinal).ToList();
    }
}
