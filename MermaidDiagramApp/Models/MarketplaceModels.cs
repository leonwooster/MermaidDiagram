using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models;

/// <summary>What a marketplace listing offers in this app (spec §7.2).</summary>
public enum MarketplaceInstallState
{
    /// <summary>Not installed; Install downloads, verifies and opens the review panel.</summary>
    Available,

    /// <summary>A user copy is installed and up to date (or the newer version is incompatible).</summary>
    Installed,

    /// <summary>A user copy is installed and a newer compatible version is in the catalog.</summary>
    UpdateAvailable,

    /// <summary>Ships with the app (bundled); nothing to install.</summary>
    BuiltIn,

    /// <summary>The latest version's minAppVersion/maxAppVersion excludes this app.</summary>
    Incompatible,

    /// <summary>Sidecar (native) plugin in the packaged Store edition, or user web plugins switched off.</summary>
    BlockedByStorePolicy,

    /// <summary>Web plugin in the packaged Store edition: "Get plugin…" opens the homepage, then Install ▸ From ZIP (C17).</summary>
    StoreManualInstall,
}

/// <summary>Where the catalog shown in the Marketplace tab came from.</summary>
public enum MarketplaceCatalogSource
{
    /// <summary>Fetched from the registry now (200 or 304 Not Modified).</summary>
    Online,

    /// <summary>The on-disk <c>marketplace-cache.json</c> (fresh within the TTL, or stale after a fetch error).</summary>
    Cache,

    /// <summary>The bundled <c>Assets/marketplace-catalog.json</c> fallback.</summary>
    Offline,
}

public enum MarketplaceDiagnosticSeverity { Error, Warning }

/// <summary>One registry parser finding. Errors on an entry drop that entry; errors on the root drop the whole catalog.</summary>
public sealed record MarketplaceDiagnostic(string Code, MarketplaceDiagnosticSeverity Severity, string JsonPath, string Message)
{
    public bool IsError => Severity == MarketplaceDiagnosticSeverity.Error;

    public override string ToString() => Code + " " + JsonPath + ": " + Message;
}

/// <summary>The <c>latest</c> object of a registry entry. <see cref="Download"/>/<see cref="Sha256"/> are null for bundled entries.</summary>
public sealed record MarketplaceRelease(
    SemVersion Version,
    SemVersion? MinAppVersion,
    SemVersion? MaxAppVersion,
    string? Download,
    string? Sha256,
    long Size,
    string? Released);

/// <summary>One validated registry entry.</summary>
public sealed record MarketplaceEntry(
    string Id,
    string Name,
    string Publisher,
    string Description,
    IReadOnlyList<string> Categories,
    PluginTier Tier,
    string? Homepage,
    IReadOnlyList<string> Permissions,
    bool Verified,
    bool Bundled,
    MarketplaceRelease Latest)
{
    /// <summary>True when the entry can be downloaded (not bundled, has a download URL and checksum).</summary>
    public bool IsDownloadable => !Bundled && Latest.Download != null && Latest.Sha256 != null;

    public bool HasCategory(string kindName) => Categories.Contains(kindName, StringComparer.Ordinal);
}

/// <summary>A validated registry (registry order preserved; invalid entries already dropped).</summary>
public sealed record MarketplaceCatalog(int RegistryVersion, DateTimeOffset? Generated, IReadOnlyList<MarketplaceEntry> Plugins)
{
    public static MarketplaceCatalog Empty { get; } = new(1, null, Array.Empty<MarketplaceEntry>());

    public MarketplaceEntry? Find(string? id) =>
        id == null ? null : Plugins.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
}

/// <summary>Result of <c>MarketplaceRegistryParser.Parse</c>. <see cref="IsUsable"/> is false when the root itself was rejected.</summary>
public sealed record MarketplaceParseResult(MarketplaceCatalog Catalog, IReadOnlyList<MarketplaceDiagnostic> Diagnostics, bool IsUsable)
{
    public IEnumerable<MarketplaceDiagnostic> Errors => Diagnostics.Where(d => d.IsError);
    public IEnumerable<MarketplaceDiagnostic> Warnings => Diagnostics.Where(d => !d.IsError);
}

/// <summary>One row of the Marketplace list: the entry plus what this app can do with it.</summary>
public sealed record MarketplaceListing(MarketplaceEntry Entry, MarketplaceInstallState State, string? InstalledVersion, string? Reason)
{
    /// <summary>True when an installed copy is older than the catalog's latest version (UpdateAvailable, or a Store manual update).</summary>
    public bool IsUpdate =>
        InstalledVersion != null
        && (State == MarketplaceInstallState.UpdateAvailable || State == MarketplaceInstallState.StoreManualInstall)
        && SemVersion.TryParse(InstalledVersion, out var installed) && Entry.Latest.Version > installed;
}

/// <summary>The on-disk cache record (<c>marketplace-cache.json</c>: <c>{etag, fetchedUtc, json}</c>).</summary>
public sealed record MarketplaceCacheRecord(string? ETag, DateTimeOffset FetchedUtc, string Json);

/// <summary>Result of <c>MarketplaceRegistryClient.FetchAsync</c>. Never null; the catalog is always usable (possibly empty).</summary>
public sealed record MarketplaceFetchResult(
    MarketplaceCatalog Catalog,
    MarketplaceCatalogSource Source,
    IReadOnlyList<MarketplaceDiagnostic> Diagnostics)
{
    /// <summary>When the shown catalog was fetched from the registry (null for the offline fallback).</summary>
    public DateTimeOffset? FetchedUtc { get; init; }

    /// <summary>The registry answered 304 Not Modified (the cached JSON was reused).</summary>
    public bool NotModified { get; init; }

    /// <summary>HTTP status of the last registry response, when there was one.</summary>
    public int? StatusCode { get; init; }

    /// <summary>User-facing reason the online catalog could not be used (null on success or when no fetch was needed).</summary>
    public string? Error { get; init; }

    /// <summary>The caller's token was cancelled (the result is the fallback catalog).</summary>
    public bool WasCanceled { get; init; }

    /// <summary>No request was made because the cache was fresh (within the 24 h TTL).</summary>
    public bool FromFreshCache { get; init; }

    /// <summary>What to write to <c>marketplace-cache.json</c> (null when the cache should be left as is).</summary>
    public MarketplaceCacheRecord? CacheToWrite { get; init; }
}

/// <summary>Result of <c>MarketplacePackageDownloader.DownloadAsync</c>. On failure no file is left behind.</summary>
public sealed record MarketplaceDownloadResult(bool Success, string? FilePath, string? Error, long BytesWritten)
{
    /// <summary>The caller cancelled; the partial file was deleted.</summary>
    public bool WasCanceled { get; init; }

    /// <summary>Lowercase hex SHA-256 of the downloaded bytes (set when the whole body was read).</summary>
    public string? Sha256 { get; init; }

    /// <summary>The final (post-redirect) URL.</summary>
    public string? FinalUrl { get; init; }

    public static MarketplaceDownloadResult Fail(string error, long bytes = 0) => new(false, null, error, bytes);
}
