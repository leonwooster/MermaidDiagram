using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.MarketplaceTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.0 C17: Store policy 10.2.2 — no in-app plugin download when packaged (<see cref="DistributionPolicy.AllowsMarketplaceInstall"/>).</summary>
public sealed class DistributionPolicyV200Tests
{
    [Fact]
    public void Standalone_AllowsMarketplaceInstall()
    {
        Assert.True(DistributionPolicy.Standalone.AllowsMarketplaceInstall);
        Assert.True(new DistributionPolicy(false).AllowsMarketplaceInstall);
    }

    [Fact]
    public void Packaged_RefusesMarketplaceInstall()
    {
        Assert.False(DistributionPolicy.MicrosoftStore.AllowsMarketplaceInstall);
        Assert.False(new DistributionPolicy(true).AllowsMarketplaceInstall);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarketplaceInstall_IsTheInverseOfIsPackaged(bool packaged)
    {
        Assert.Equal(!packaged, new DistributionPolicy(packaged).AllowsMarketplaceInstall);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarketplaceInstall_FollowsTheSameGateAsOtherDownloads(bool packaged)
    {
        var policy = new DistributionPolicy(packaged);
        Assert.Equal(policy.AllowsInAppAppUpdates, policy.AllowsMarketplaceInstall);
        Assert.Equal(policy.AllowsMermaidRuntimeUpdates, policy.AllowsMarketplaceInstall);
        Assert.Equal(policy.AllowsSidecarPlugins, policy.AllowsMarketplaceInstall);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarketplaceInstall_IsIndependentOfTheUserWebPluginSwitch(bool packaged)
    {
        var off = new DistributionPolicy(packaged) { AllowsUserWebPlugins = false };
        Assert.Equal(!packaged, off.AllowsMarketplaceInstall);
    }

    [Fact]
    public void ExistingMembers_AreUnchanged()
    {
        var store = DistributionPolicy.MicrosoftStore;
        Assert.Equal(AppEdition.MicrosoftStore, store.Edition);
        Assert.True(store.AllowsWebPlugins);
        Assert.True(store.AllowsUserWebPlugins);
        Assert.Equal("Microsoft Store edition", store.EditionLabel);
        Assert.Equal("Standalone edition", DistributionPolicy.Standalone.EditionLabel);
        Assert.Equal("ms-windows-store://downloadsandupdates", DistributionPolicy.StoreUpdatesUri);
    }

    [Fact]
    public void RecordEquality_IsUnaffected_ByTheComputedMember()
    {
        Assert.Equal(new DistributionPolicy(true), DistributionPolicy.MicrosoftStore);
        Assert.Equal(new DistributionPolicy(false), DistributionPolicy.Standalone);
        Assert.NotEqual(DistributionPolicy.Standalone, DistributionPolicy.MicrosoftStore);
    }

    [Fact]
    public void Property_IsGetOnly_AndBool()
    {
        var property = typeof(DistributionPolicy).GetProperty(nameof(DistributionPolicy.AllowsMarketplaceInstall))!;
        Assert.Equal(typeof(bool), property.PropertyType);
        Assert.False(property.CanWrite);
    }

    [Fact]
    public void Source_DeclaresTheSpecExpression()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot, "MermaidDiagramApp", "Services", "DistributionPolicy.cs"));
        Assert.Contains("public bool AllowsMarketplaceInstall => !IsPackaged;", source);
    }

    [Fact]
    public void Current_MatchesAppEnvironment()
    {
        Assert.Equal(!AppEnvironment.IsPackaged, DistributionPolicy.Current.AllowsMarketplaceInstall);
    }

    // ---- How the policy drives marketplace listings (C17) ----

    private static MarketplaceInstallState StateFor(DistributionPolicy policy, PluginTier tier, params PluginDescriptor[] installed) =>
        new MarketplaceCatalogService().BuildListings(new MarketplaceCatalog(1, null, new[] { Entry(tier: tier, version: "2.0.0") }), installed, SemVersion.Parse("2.0.0"), policy)[0].State;

    [Fact]
    public void Store_WebPlugin_IsManualInstall_NotDownload()
    {
        Assert.Equal(MarketplaceInstallState.StoreManualInstall, StateFor(DistributionPolicy.MicrosoftStore, PluginTier.Web));
    }

    [Fact]
    public void Store_Sidecar_IsBlocked()
    {
        Assert.Equal(MarketplaceInstallState.BlockedByStorePolicy, StateFor(DistributionPolicy.MicrosoftStore, PluginTier.Sidecar));
    }

    [Fact]
    public void Store_Update_IsManual_NeverUpdateAvailable()
    {
        Assert.Equal(MarketplaceInstallState.StoreManualInstall, StateFor(DistributionPolicy.MicrosoftStore, PluginTier.Web, Installed("org.example.c4-export", "1.0.0")));
    }

    [Theory]
    [InlineData(PluginTier.Web)]
    [InlineData(PluginTier.Sidecar)]
    public void Standalone_IsAvailable(PluginTier tier)
    {
        Assert.Equal(MarketplaceInstallState.Available, StateFor(DistributionPolicy.Standalone, tier));
    }

    [Fact]
    public void Standalone_Update_IsUpdateAvailable()
    {
        Assert.Equal(MarketplaceInstallState.UpdateAvailable, StateFor(DistributionPolicy.Standalone, PluginTier.Web, Installed("org.example.c4-export", "1.0.0")));
    }

    [Theory]
    [InlineData(false, PluginTier.Web, null, MarketplaceInstallState.Available)]
    [InlineData(false, PluginTier.Web, "2.0.0", MarketplaceInstallState.Installed)]
    [InlineData(false, PluginTier.Sidecar, "1.0.0", MarketplaceInstallState.UpdateAvailable)]
    [InlineData(true, PluginTier.Web, "2.0.0", MarketplaceInstallState.Installed)]
    [InlineData(true, PluginTier.Sidecar, "2.0.0", MarketplaceInstallState.BlockedByStorePolicy)]
    [InlineData(true, PluginTier.Sidecar, "1.0.0", MarketplaceInstallState.BlockedByStorePolicy)]
    public void PolicyMatrix(bool packaged, PluginTier tier, string? installed, MarketplaceInstallState expected)
    {
        var copies = installed == null ? Array.Empty<PluginDescriptor>() : new[] { Installed("org.example.c4-export", installed, tier: tier) };
        Assert.Equal(expected, StateFor(new DistributionPolicy(packaged), tier, copies));
    }

    [Fact]
    public void NoListing_EverOffersDownload_WhenPackaged()
    {
        var catalog = MarketplaceRegistryParser.Parse(File.ReadAllText(Path.Combine(RepoRoot, "MermaidDiagramApp", "Assets", "marketplace-catalog.json"))).Catalog;
        var listings = new MarketplaceCatalogService().BuildListings(catalog, Array.Empty<PluginDescriptor>(), SemVersion.Parse("2.0.0"), DistributionPolicy.MicrosoftStore);
        Assert.DoesNotContain(listings, l => l.State is MarketplaceInstallState.Available or MarketplaceInstallState.UpdateAvailable);
    }
}
