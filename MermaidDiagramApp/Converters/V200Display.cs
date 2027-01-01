using System;
using System.Globalization;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Display helpers for the v2.0 Plugin Marketplace tab (spec §7.3), used by <c>ViewModels/V200Items.cs</c> and
/// <c>MainWindow.Marketplace.cs</c>. Pure static methods (MainWindow.xaml must not use converters: CS1503);
/// no WinUI types except <see cref="Visibility"/>.
/// </summary>
public static class V200Display
{
    /// <summary>Short state chip text for a listing.</summary>
    public static string MarketplaceStateLabel(MarketplaceInstallState state) => state switch
    {
        MarketplaceInstallState.Available => "Available",
        MarketplaceInstallState.Installed => "Installed",
        MarketplaceInstallState.UpdateAvailable => "Update available",
        MarketplaceInstallState.BuiltIn => "Built-in",
        MarketplaceInstallState.Incompatible => "Incompatible",
        MarketplaceInstallState.BlockedByStorePolicy => "Not available in the Store edition",
        MarketplaceInstallState.StoreManualInstall => "Get from the web",
        _ => string.Empty,
    };

    /// <summary>Primary action button text: Install / Update / "Get plugin…" (Store edition, C17) / Installed / Built-in.</summary>
    public static string MarketplaceActionText(MarketplaceInstallState state) => state switch
    {
        MarketplaceInstallState.Available => "Install",
        MarketplaceInstallState.UpdateAvailable => "Update",
        MarketplaceInstallState.StoreManualInstall => "Get plugin…",
        MarketplaceInstallState.Installed => "Installed",
        MarketplaceInstallState.BuiltIn => "Built-in",
        MarketplaceInstallState.Incompatible => "Incompatible",
        MarketplaceInstallState.BlockedByStorePolicy => "Unavailable",
        _ => "Install",
    };

    /// <summary>True when the Install button acts: a download (Standalone) or "Get plugin…" (Store).</summary>
    public static bool CanInstall(MarketplaceListing? listing) =>
        listing != null && (listing.State == MarketplaceInstallState.Available
            || (listing.State == MarketplaceInstallState.StoreManualInstall && !listing.IsUpdate && MarketplaceEntryHasHomepage(listing.Entry)));

    /// <summary>True when the Update button acts (Standalone update; the Store edition updates through "Get plugin…").</summary>
    public static bool CanUpdate(MarketplaceListing? listing) =>
        listing != null && (listing.State == MarketplaceInstallState.UpdateAvailable
            || (listing.State == MarketplaceInstallState.StoreManualInstall && listing.IsUpdate && MarketplaceEntryHasHomepage(listing.Entry)));

    public static bool MatchesCategory(MarketplaceListing? listing, string? kindName) =>
        listing != null && MarketplaceCatalogService.MatchesCategory(listing.Entry, kindName);

    public static bool MatchesSearch(MarketplaceListing? listing, string? query) =>
        listing != null && MarketplaceCatalogService.MatchesSearch(listing.Entry, query);

    public static Visibility UpdatesBadgeVisibility(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>"Online catalog · updated 5 min ago" / "Cached catalog · updated 3 h ago" / "Offline catalog".</summary>
    public static string SourceText(MarketplaceCatalogSource source, DateTimeOffset? fetchedUtc, DateTimeOffset now)
    {
        var label = source switch
        {
            MarketplaceCatalogSource.Online => "Online catalog",
            MarketplaceCatalogSource.Cache => "Cached catalog",
            _ => "Offline catalog",
        };
        if (source == MarketplaceCatalogSource.Offline || fetchedUtc is not DateTimeOffset fetched || fetched == DateTimeOffset.MinValue) return label;
        return label + " · updated " + Ago(now - fetched);
    }

    /// <summary>"just now", "5 min ago", "3 h ago", "2 days ago".</summary>
    public static string Ago(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.FromMinutes(1)) return "just now";
        if (elapsed < TimeSpan.FromHours(1)) return ((int)elapsed.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min ago";
        if (elapsed < TimeSpan.FromDays(1)) return ((int)elapsed.TotalHours).ToString(CultureInfo.InvariantCulture) + " h ago";
        var days = (int)elapsed.TotalDays;
        return days.ToString(CultureInfo.InvariantCulture) + (days == 1 ? " day ago" : " days ago");
    }

    /// <summary>"v1.2.0" or "v1.0.0 → v1.2.0" when an older copy is installed.</summary>
    public static string VersionText(MarketplaceListing? listing)
    {
        if (listing == null) return string.Empty;
        var latest = "v" + listing.Entry.Latest.Version;
        return listing.IsUpdate && listing.InstalledVersion != null ? $"v{listing.InstalledVersion} → {latest}" : latest;
    }

    public static string PublisherText(MarketplaceEntry? entry) =>
        entry == null ? string.Empty : "by " + entry.Publisher + (entry.Verified ? " · verified" : string.Empty);

    private static bool MarketplaceEntryHasHomepage(MarketplaceEntry entry) => PluginManifestParser.IsValidHomepage(entry.Homepage);
}
