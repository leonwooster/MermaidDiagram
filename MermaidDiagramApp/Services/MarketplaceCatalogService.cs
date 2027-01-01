using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Turns a catalog + the installed plugins into Marketplace listings (spec §7.2). Pure and deterministic.
/// State precedence per entry:
/// <list type="number">
/// <item>bundled entry or a bundled copy installed → <see cref="MarketplaceInstallState.BuiltIn"/>;</item>
/// <item>user copy installed → <see cref="MarketplaceInstallState.BlockedByStorePolicy"/> (sidecar, packaged),
/// <see cref="MarketplaceInstallState.UpdateAvailable"/> (newer + compatible + install allowed),
/// <see cref="MarketplaceInstallState.StoreManualInstall"/> (newer + compatible, packaged web), else
/// <see cref="MarketplaceInstallState.Installed"/>;</item>
/// <item>not installed → <see cref="MarketplaceInstallState.BlockedByStorePolicy"/> (sidecar when sidecars are not allowed,
/// or user web plugins switched off), <see cref="MarketplaceInstallState.Incompatible"/> (min/maxAppVersion),
/// <see cref="MarketplaceInstallState.StoreManualInstall"/> (packaged web), else <see cref="MarketplaceInstallState.Available"/>.</item>
/// </list>
/// Listings are ordered by name (ordinal, case-insensitive), then id (ordinal).
/// </summary>
public sealed class MarketplaceCatalogService
{
    public IReadOnlyList<MarketplaceListing> BuildListings(MarketplaceCatalog catalog, IReadOnlyList<PluginDescriptor> installed, SemVersion appVersion, DistributionPolicy policy)
    {
        var listings = new List<MarketplaceListing>();
        if (catalog?.Plugins == null) return listings;
        policy ??= DistributionPolicy.Standalone;
        var byId = IndexInstalled(installed);

        foreach (var entry in catalog.Plugins)
        {
            if (entry == null) continue;
            byId.TryGetValue(entry.Id, out var copies);
            listings.Add(BuildListing(entry, copies, appVersion, policy));
        }

        listings.Sort(CompareListings);
        return listings;
    }

    /// <summary>Number of listings that offer an update (badge count).</summary>
    public static int CountUpdates(IEnumerable<MarketplaceListing>? listings) =>
        listings?.Count(l => l != null && l.IsUpdate) ?? 0;

    /// <summary>
    /// Adds the <paramref name="fallback"/> catalog's bundled entries that <paramref name="primary"/> does not list (the
    /// online registry usually omits bundled plugins), so they show as Built-in. Primary order first. Never throws.
    /// </summary>
    public static MarketplaceCatalog MergeBundled(MarketplaceCatalog? primary, MarketplaceCatalog? fallback)
    {
        primary ??= MarketplaceCatalog.Empty;
        if (fallback == null || fallback.Plugins.Count == 0) return primary;
        var ids = new HashSet<string>(primary.Plugins.Select(p => p.Id), StringComparer.Ordinal);
        var extra = fallback.Plugins.Where(p => p.Bundled && ids.Add(p.Id)).ToList();
        if (extra.Count == 0) return primary;
        var merged = primary.Plugins.Concat(extra).Take(MarketplaceRegistryParser.MaxEntries).ToList();
        return primary with { Plugins = merged };
    }

    /// <summary>
    /// Category filter: null/empty/"all" matches everything; otherwise a contribution kind name
    /// (<see cref="PluginManifestParser.ContributionKindNames"/>, e.g. "iconPacks"), ordinal case-insensitive.
    /// </summary>
    public static bool MatchesCategory(MarketplaceEntry? entry, string? kindName)
    {
        if (entry == null) return false;
        if (string.IsNullOrWhiteSpace(kindName) || string.Equals(kindName, "all", StringComparison.OrdinalIgnoreCase)) return true;
        return entry.Categories.Any(c => string.Equals(c, kindName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Search filter over name, publisher, description and id (ordinal case-insensitive; empty matches all).</summary>
    public static bool MatchesSearch(MarketplaceEntry? entry, string? query)
    {
        if (entry == null) return false;
        if (string.IsNullOrWhiteSpace(query)) return true;
        foreach (var term in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!(Contains(entry.Name, term) || Contains(entry.Publisher, term) || Contains(entry.Description, term) || Contains(entry.Id, term)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool Contains(string? text, string term) => text != null && text.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static MarketplaceListing BuildListing(MarketplaceEntry entry, List<PluginDescriptor>? copies, SemVersion appVersion, DistributionPolicy policy)
    {
        var bundledCopy = copies?.FirstOrDefault(d => d.IsBundled);
        var userCopy = copies?.FirstOrDefault(d => !d.IsBundled);
        var compatibility = PluginCompatibility.Check(PluginCompatibility.SupportedManifestVersion, entry.Latest.MinAppVersion, entry.Latest.MaxAppVersion, appVersion);
        var isSidecar = entry.Tier == PluginTier.Sidecar;

        if (entry.Bundled || bundledCopy != null)
        {
            var version = (bundledCopy ?? userCopy)?.Manifest?.Version.ToString();
            return new MarketplaceListing(entry, MarketplaceInstallState.BuiltIn, version, "Included with MermaidDiagram");
        }

        if (userCopy != null)
        {
            var installedVersion = userCopy.Manifest!.Version;
            var installedText = installedVersion.ToString();
            if (isSidecar && !policy.AllowsSidecarPlugins)
            {
                return new MarketplaceListing(entry, MarketplaceInstallState.BlockedByStorePolicy, installedText, "Native plugins aren't available in the Microsoft Store edition");
            }
            if (entry.Latest.Version > installedVersion)
            {
                if (!compatibility.IsCompatible)
                {
                    return new MarketplaceListing(entry, MarketplaceInstallState.Installed, installedText, "Version " + entry.Latest.Version + ": " + compatibility.Reason);
                }
                if (!policy.AllowsMarketplaceInstall)
                {
                    return new MarketplaceListing(entry, MarketplaceInstallState.StoreManualInstall, installedText,
                        "Version " + entry.Latest.Version + " is available. Get it from the plugin's page, then use Install ▸ From ZIP.");
                }
                return new MarketplaceListing(entry, MarketplaceInstallState.UpdateAvailable, installedText, "Version " + entry.Latest.Version + " is available");
            }
            return new MarketplaceListing(entry, MarketplaceInstallState.Installed, installedText, null);
        }

        if (isSidecar && !policy.AllowsSidecarPlugins)
        {
            return new MarketplaceListing(entry, MarketplaceInstallState.BlockedByStorePolicy, null, "Native plugins aren't available in the Microsoft Store edition");
        }
        if (!policy.AllowsUserWebPlugins)
        {
            return new MarketplaceListing(entry, MarketplaceInstallState.BlockedByStorePolicy, null, "Installing plugins is turned off in this edition");
        }
        if (!compatibility.IsCompatible)
        {
            return new MarketplaceListing(entry, MarketplaceInstallState.Incompatible, null, compatibility.Reason);
        }
        if (!policy.AllowsMarketplaceInstall)
        {
            return new MarketplaceListing(entry, MarketplaceInstallState.StoreManualInstall, null,
                "The Microsoft Store edition can't download plugins. Get it from the plugin's page, then use Install ▸ From ZIP.");
        }
        return new MarketplaceListing(entry, MarketplaceInstallState.Available, null, null);
    }

    private static Dictionary<string, List<PluginDescriptor>> IndexInstalled(IReadOnlyList<PluginDescriptor>? installed)
    {
        var byId = new Dictionary<string, List<PluginDescriptor>>(StringComparer.Ordinal);
        if (installed == null) return byId;
        foreach (var descriptor in installed)
        {
            var id = descriptor?.Manifest?.Id;
            if (id == null) continue;
            if (!byId.TryGetValue(id, out var list)) byId[id] = list = new List<PluginDescriptor>();
            list.Add(descriptor!);
        }
        return byId;
    }

    private static int CompareListings(MarketplaceListing a, MarketplaceListing b)
    {
        var result = StringComparer.OrdinalIgnoreCase.Compare(a.Entry.Name, b.Entry.Name);
        if (result != 0) return result;
        return string.CompareOrdinal(a.Entry.Id, b.Entry.Id);
    }
}
