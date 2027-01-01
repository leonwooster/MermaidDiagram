using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.MarketplaceTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Listing states (all 7 <see cref="MarketplaceInstallState"/> values), ordering, update count, filters, bundled merge.</summary>
public sealed class MarketplaceCatalogServiceTests
{
    private static readonly SemVersion App = SemVersion.Parse("2.0.0");
    private static readonly MarketplaceCatalogService Service = new();

    private static MarketplaceListing One(MarketplaceEntry entry, DistributionPolicy? policy = null, SemVersion? app = null, params PluginDescriptor[] installed) =>
        Assert.Single(Service.BuildListings(new MarketplaceCatalog(1, null, new[] { entry }), installed, app ?? App, policy ?? DistributionPolicy.Standalone));

    [Fact]
    public void Enum_HasTheSpecValues_InOrder()
    {
        Assert.Equal(
            new[] { "Available", "Installed", "UpdateAvailable", "BuiltIn", "Incompatible", "BlockedByStorePolicy", "StoreManualInstall" },
            Enum.GetNames<MarketplaceInstallState>());
    }

    [Fact]
    public void NotInstalled_Compatible_Standalone_IsAvailable()
    {
        var listing = One(Entry(min: "2.0.0"));
        Assert.Equal(MarketplaceInstallState.Available, listing.State);
        Assert.Null(listing.InstalledVersion);
        Assert.Null(listing.Reason);
    }

    [Fact]
    public void InstalledSameVersion_IsInstalled()
    {
        var listing = One(Entry(version: "1.2.0"), null, null, Installed("org.example.c4-export", "1.2.0"));
        Assert.Equal(MarketplaceInstallState.Installed, listing.State);
        Assert.Equal("1.2.0", listing.InstalledVersion);
        Assert.False(listing.IsUpdate);
    }

    [Fact]
    public void InstalledNewerThanCatalog_IsInstalled()
    {
        var listing = One(Entry(version: "1.2.0"), null, null, Installed("org.example.c4-export", "1.3.0"));
        Assert.Equal(MarketplaceInstallState.Installed, listing.State);
        Assert.Equal("1.3.0", listing.InstalledVersion);
    }

    [Theory]
    [InlineData("1.1.9")]
    [InlineData("1.0.0")]
    [InlineData("1.2.0-beta.1")]
    public void InstalledOlder_IsUpdateAvailable(string installed)
    {
        var listing = One(Entry(version: "1.2.0"), null, null, Installed("org.example.c4-export", installed));
        Assert.Equal(MarketplaceInstallState.UpdateAvailable, listing.State);
        Assert.Equal(installed, listing.InstalledVersion);
        Assert.True(listing.IsUpdate);
        Assert.Contains("1.2.0", listing.Reason);
    }

    [Fact]
    public void InstalledOlder_ButNewVersionIncompatible_StaysInstalled_WithReason()
    {
        var listing = One(Entry(version: "1.2.0", min: "3.0.0"), null, null, Installed("org.example.c4-export", "1.0.0"));
        Assert.Equal(MarketplaceInstallState.Installed, listing.State);
        Assert.Contains("3.0.0", listing.Reason);
        Assert.False(listing.IsUpdate);
    }

    [Fact]
    public void BundledEntry_IsBuiltIn_EvenWhenNotDiscovered()
    {
        var listing = One(Entry("com.mermaiddiagram.cloud-icons", bundled: true));
        Assert.Equal(MarketplaceInstallState.BuiltIn, listing.State);
        Assert.Null(listing.InstalledVersion);
    }

    [Fact]
    public void BundledEntry_ReportsTheBundledVersion()
    {
        var listing = One(Entry("com.mermaiddiagram.drawio-interop", bundled: true), null, null,
            Installed("com.mermaiddiagram.drawio-interop", "1.0.0", PluginSource.Bundled));
        Assert.Equal(MarketplaceInstallState.BuiltIn, listing.State);
        Assert.Equal("1.0.0", listing.InstalledVersion);
    }

    [Fact]
    public void BundledCopyInstalled_ForANonBundledEntry_IsBuiltIn()
    {
        var listing = One(Entry(version: "9.0.0"), null, null, Installed("org.example.c4-export", "1.0.0", PluginSource.Bundled));
        Assert.Equal(MarketplaceInstallState.BuiltIn, listing.State);
    }

    [Fact]
    public void BundledEntry_InStoreEdition_IsStillBuiltIn()
    {
        Assert.Equal(MarketplaceInstallState.BuiltIn, One(Entry("com.mermaiddiagram.plantuml-interop", bundled: true), DistributionPolicy.MicrosoftStore).State);
    }

    [Theory]
    [InlineData("2.0.1", null)]
    [InlineData("3.0.0", null)]
    [InlineData(null, "1.9.9")]
    [InlineData("1.0.0", "1.9.0")]
    public void AppOutsideRange_IsIncompatible(string? min, string? max)
    {
        var listing = One(Entry(min: min, max: max));
        Assert.Equal(MarketplaceInstallState.Incompatible, listing.State);
        Assert.False(string.IsNullOrEmpty(listing.Reason));
    }

    [Theory]
    [InlineData("2.0.0", "2.0.0")]
    [InlineData("1.0.0", null)]
    [InlineData(null, "2.0.0")]
    [InlineData(null, null)]
    public void AppInsideRange_IsAvailable(string? min, string? max)
    {
        Assert.Equal(MarketplaceInstallState.Available, One(Entry(min: min, max: max)).State);
    }

    [Fact]
    public void PreReleaseApp_MeetsItsReleaseMinimum()
    {
        Assert.Equal(MarketplaceInstallState.Available, One(Entry(min: "2.0.0"), app: SemVersion.Parse("2.0.0-beta.1")).State);
    }

    [Fact]
    public void Sidecar_InStoreEdition_IsBlockedByStorePolicy()
    {
        var listing = One(Entry(tier: PluginTier.Sidecar, permissions: new[] { "network.mediated" }), DistributionPolicy.MicrosoftStore);
        Assert.Equal(MarketplaceInstallState.BlockedByStorePolicy, listing.State);
        Assert.Contains("Store", listing.Reason);
    }

    [Fact]
    public void Sidecar_InStoreEdition_BlockTakesPrecedenceOverIncompatible()
    {
        var listing = One(Entry(tier: PluginTier.Sidecar, min: "9.0.0"), DistributionPolicy.MicrosoftStore);
        Assert.Equal(MarketplaceInstallState.BlockedByStorePolicy, listing.State);
    }

    [Fact]
    public void InstalledSidecar_InStoreEdition_IsBlockedByStorePolicy_WithVersion()
    {
        var listing = One(Entry(tier: PluginTier.Sidecar, version: "2.0.0"), DistributionPolicy.MicrosoftStore, null,
            Installed("org.example.c4-export", "1.0.0", tier: PluginTier.Sidecar));
        Assert.Equal(MarketplaceInstallState.BlockedByStorePolicy, listing.State);
        Assert.Equal("1.0.0", listing.InstalledVersion);
    }

    [Fact]
    public void Sidecar_Standalone_IsAvailable()
    {
        Assert.Equal(MarketplaceInstallState.Available, One(Entry(tier: PluginTier.Sidecar)).State);
    }

    [Fact]
    public void Web_InStoreEdition_IsStoreManualInstall()
    {
        var listing = One(Entry(), DistributionPolicy.MicrosoftStore);
        Assert.Equal(MarketplaceInstallState.StoreManualInstall, listing.State);
        Assert.Null(listing.InstalledVersion);
        Assert.Contains("From ZIP", listing.Reason);
        Assert.False(listing.IsUpdate);
    }

    [Fact]
    public void Web_InStoreEdition_Incompatible_IsIncompatible()
    {
        Assert.Equal(MarketplaceInstallState.Incompatible, One(Entry(min: "5.0.0"), DistributionPolicy.MicrosoftStore).State);
    }

    [Fact]
    public void InstalledOlderWeb_InStoreEdition_IsStoreManualInstall_AndCountsAsUpdate()
    {
        var listing = One(Entry(version: "1.2.0"), DistributionPolicy.MicrosoftStore, null, Installed("org.example.c4-export", "1.0.0"));
        Assert.Equal(MarketplaceInstallState.StoreManualInstall, listing.State);
        Assert.Equal("1.0.0", listing.InstalledVersion);
        Assert.True(listing.IsUpdate);
    }

    [Fact]
    public void UserWebPluginsSwitchedOff_IsBlockedByStorePolicy()
    {
        var policy = DistributionPolicy.Standalone with { AllowsUserWebPlugins = false };
        Assert.Equal(MarketplaceInstallState.BlockedByStorePolicy, One(Entry(), policy).State);
    }

    [Fact]
    public void InvalidInstalledDescriptor_IsIgnored()
    {
        var broken = new PluginDescriptor("plugins/x", PluginSource.User, null, Array.Empty<PluginDiagnostic>(), null, PluginState.Invalid, "bad");
        Assert.Equal(MarketplaceInstallState.Available, One(Entry(), null, null, broken).State);
    }

    [Fact]
    public void InstalledIdMatch_IsOrdinal()
    {
        var listing = One(Entry(), null, null, Installed("org.example.c4-export".ToUpperInvariant(), "1.0.0"));
        Assert.Equal(MarketplaceInstallState.Available, listing.State);
    }

    [Fact]
    public void Listings_AreOrderedByNameThenId_Deterministically()
    {
        var catalog = new MarketplaceCatalog(1, null, new[]
        {
            Entry("org.example.z", name: "zeta"),
            Entry("org.example.b", name: "Alpha"),
            Entry("org.example.a", name: "alpha"),
            Entry("org.example.m", name: "Mid"),
        });

        var first = Service.BuildListings(catalog, Array.Empty<PluginDescriptor>(), App, DistributionPolicy.Standalone).Select(l => l.Entry.Id).ToArray();
        var reversed = Service.BuildListings(catalog with { Plugins = catalog.Plugins.Reverse().ToArray() }, Array.Empty<PluginDescriptor>(), App, DistributionPolicy.Standalone)
            .Select(l => l.Entry.Id).ToArray();

        Assert.Equal(new[] { "org.example.a", "org.example.b", "org.example.m", "org.example.z" }, first);
        Assert.Equal(first, reversed);
    }

    [Fact]
    public void NullOrEmptyInputs_GiveEmptyOrAvailable_NeverThrow()
    {
        Assert.Empty(Service.BuildListings(null!, Array.Empty<PluginDescriptor>(), App, DistributionPolicy.Standalone));
        Assert.Empty(Service.BuildListings(MarketplaceCatalog.Empty, null!, App, DistributionPolicy.Standalone));
        var listing = Assert.Single(Service.BuildListings(new MarketplaceCatalog(1, null, new[] { Entry() }), null!, App, null!));
        Assert.Equal(MarketplaceInstallState.Available, listing.State);
    }

    [Fact]
    public void AllSevenStates_CanBeProducedFromOneCatalog()
    {
        var catalog = new MarketplaceCatalog(1, null, new[]
        {
            Entry("org.example.available"),
            Entry("org.example.installed", version: "1.0.0"),
            Entry("org.example.update", version: "2.0.0"),
            Entry("com.mermaiddiagram.builtin", bundled: true),
            Entry("org.example.incompatible", min: "9.0.0"),
        });
        var installed = new[] { Installed("org.example.installed", "1.0.0"), Installed("org.example.update", "1.0.0") };
        var standalone = Service.BuildListings(catalog, installed, App, DistributionPolicy.Standalone).Select(l => l.State).ToHashSet();

        var store = Service.BuildListings(new MarketplaceCatalog(1, null, new[] { Entry("org.example.web"), Entry("org.example.native", tier: PluginTier.Sidecar) }),
            Array.Empty<PluginDescriptor>(), App, DistributionPolicy.MicrosoftStore).Select(l => l.State);

        standalone.UnionWith(store);
        Assert.Equal(Enum.GetValues<MarketplaceInstallState>().ToHashSet(), standalone);
    }

    [Fact]
    public void CountUpdates_CountsUpdatesOnly()
    {
        var catalog = new MarketplaceCatalog(1, null, new[]
        {
            Entry("org.example.a", version: "2.0.0"),
            Entry("org.example.b", version: "2.0.0"),
            Entry("org.example.c", version: "1.0.0"),
            Entry("org.example.d"),
        });
        var installed = new[] { Installed("org.example.a", "1.0.0"), Installed("org.example.b", "1.5.0"), Installed("org.example.c", "1.0.0") };

        Assert.Equal(2, MarketplaceCatalogService.CountUpdates(Service.BuildListings(catalog, installed, App, DistributionPolicy.Standalone)));
        Assert.Equal(2, MarketplaceCatalogService.CountUpdates(Service.BuildListings(catalog, installed, App, DistributionPolicy.MicrosoftStore)));
        Assert.Equal(0, MarketplaceCatalogService.CountUpdates(null));
        Assert.Equal(0, MarketplaceCatalogService.CountUpdates(Array.Empty<MarketplaceListing>()));
    }

    [Fact]
    public void MergeBundled_AddsMissingBundledEntries_Only()
    {
        var online = new MarketplaceCatalog(1, null, new[] { Entry("org.example.online") });
        var offline = new MarketplaceCatalog(1, null, new[]
        {
            Entry("com.mermaiddiagram.drawio-interop", bundled: true),
            Entry("org.example.curated"),
            Entry("org.example.online", version: "0.1.0"),
        });

        var merged = MarketplaceCatalogService.MergeBundled(online, offline);

        Assert.Equal(new[] { "org.example.online", "com.mermaiddiagram.drawio-interop" }, merged.Plugins.Select(p => p.Id));
        Assert.Same(online, MarketplaceCatalogService.MergeBundled(online, null));
        Assert.Same(online, MarketplaceCatalogService.MergeBundled(online, MarketplaceCatalog.Empty));
        Assert.Single(MarketplaceCatalogService.MergeBundled(null, offline).Plugins);
    }

    [Fact]
    public void MergeBundled_DoesNotDuplicate_WhenPrimaryAlreadyListsIt()
    {
        var bundled = Entry("com.mermaiddiagram.cloud-icons", bundled: true);
        var primary = new MarketplaceCatalog(1, null, new[] { bundled });
        Assert.Same(primary, MarketplaceCatalogService.MergeBundled(primary, primary));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("all", true)]
    [InlineData("All", true)]
    [InlineData("exporters", true)]
    [InlineData("Exporters", true)]
    [InlineData("importers", false)]
    [InlineData("iconPacks", false)]
    public void MatchesCategory_Matrix(string? category, bool expected)
    {
        Assert.Equal(expected, MarketplaceCatalogService.MatchesCategory(Entry(), category));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("c4", true)]
    [InlineData("EXAMPLE", true)]
    [InlineData("exports c4", true)]
    [InlineData("org.example", true)]
    [InlineData("plantuml", false)]
    [InlineData("c4 plantuml", false)]
    public void MatchesSearch_Matrix(string? query, bool expected)
    {
        Assert.Equal(expected, MarketplaceCatalogService.MatchesSearch(Entry(), query));
    }

    [Fact]
    public void Filters_NullEntry_AreFalse()
    {
        Assert.False(MarketplaceCatalogService.MatchesCategory(null, null));
        Assert.False(MarketplaceCatalogService.MatchesSearch(null, null));
    }

    [Fact]
    public void OfflineCatalogAsset_InStandalone_ShowsBuiltInAndAvailable()
    {
        var json = File.ReadAllText(Path.Combine(RepoRoot, "MermaidDiagramApp", "Assets", "marketplace-catalog.json"));
        var catalog = MarketplaceRegistryParser.Parse(json).Catalog;

        var listings = Service.BuildListings(catalog, new[] { Installed("com.mermaiddiagram.drawio-interop", "1.0.0", PluginSource.Bundled) }, App, DistributionPolicy.Standalone);

        Assert.Equal(3, listings.Count(l => l.State == MarketplaceInstallState.BuiltIn));
        Assert.All(listings.Where(l => !l.Entry.Bundled), l => Assert.Equal(MarketplaceInstallState.Available, l.State));
    }
}
