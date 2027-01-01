using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Packaged (Store) gating of plugin tiers (C10, T23): sidecars are listed as
/// <see cref="PluginState.BlockedByStorePolicy"/>, never installed and never launched in the Store
/// edition; web plugins run in both editions.
/// </summary>
public class PluginTierPolicyTests
{
    [Theory]
    [InlineData(PluginSource.Bundled)]
    [InlineData(PluginSource.User)]
    public void Standalone_RunsBothTiers(PluginSource source)
    {
        Assert.True(PluginTierPolicy.Standalone.CanRun(PluginTier.Web, source));
        Assert.True(PluginTierPolicy.Standalone.CanRun(PluginTier.Sidecar, source));
        Assert.Same(PluginTierDecision.Allow, PluginTierPolicy.Standalone.EvaluateRun(PluginTier.Sidecar, source));
    }

    [Theory]
    [InlineData(PluginSource.Bundled)]
    [InlineData(PluginSource.User)]
    public void Store_BlocksSidecars_WithTheNotice(PluginSource source)
    {
        var decision = PluginTierPolicy.MicrosoftStore.EvaluateRun(PluginTier.Sidecar, source);

        Assert.False(decision.Allowed);
        Assert.Equal(PluginState.BlockedByStorePolicy, decision.BlockedState);
        Assert.Equal("Native plugins aren't available in the Microsoft Store edition. They run in the standalone edition from GitHub.", decision.Reason);
    }

    [Theory]
    [InlineData(PluginSource.Bundled)]
    [InlineData(PluginSource.User)]
    public void Store_RunsWebPlugins(PluginSource source)
    {
        Assert.True(PluginTierPolicy.MicrosoftStore.CanRun(PluginTier.Web, source));
    }

    [Fact]
    public void Store_RefusesSidecarInstall()
    {
        var decision = PluginTierPolicy.MicrosoftStore.EvaluateInstall(PluginTier.Sidecar);

        Assert.False(decision.Allowed);
        Assert.Equal(PluginTierPolicy.SidecarInstallRefused, decision.Reason);
        Assert.StartsWith("Native plugins can't be installed in the Microsoft Store edition", decision.Reason);
        Assert.False(PluginTierPolicy.MicrosoftStore.CanInstall(PluginTier.Sidecar));
    }

    [Fact]
    public void Store_AllowsWebInstall_Standalone_AllowsBoth()
    {
        Assert.True(PluginTierPolicy.MicrosoftStore.CanInstall(PluginTier.Web));
        Assert.True(PluginTierPolicy.Standalone.CanInstall(PluginTier.Web));
        Assert.True(PluginTierPolicy.Standalone.CanInstall(PluginTier.Sidecar));
    }

    [Fact]
    public void CanLaunchSidecar_OnlyStandalone()
    {
        Assert.True(PluginTierPolicy.Standalone.CanLaunchSidecar);
        Assert.False(PluginTierPolicy.MicrosoftStore.CanLaunchSidecar);
        Assert.False(PluginTierPolicy.MicrosoftStore.AllowsSidecarPlugins);
    }

    [Fact]
    public void UserWebPluginsSwitchOff_BlocksUserWebOnly()
    {
        var policy = new PluginTierPolicy(true, AllowsUserWebPlugins: false);

        Assert.True(policy.CanRun(PluginTier.Web, PluginSource.Bundled));
        Assert.False(policy.CanRun(PluginTier.Web, PluginSource.User));
        Assert.False(policy.CanInstall(PluginTier.Web));
        Assert.Equal(PluginState.BlockedByStorePolicy, policy.EvaluateRun(PluginTier.Web, PluginSource.User).BlockedState);
        Assert.Equal(PluginTierPolicy.UserWebPluginsDisabledNotice, policy.EvaluateInstall(PluginTier.Web).Reason);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void FromDistribution_CopiesBothSwitches(bool packaged, bool userWeb)
    {
        var policy = PluginTierPolicy.FromDistribution(new DistributionPolicy(packaged) { AllowsUserWebPlugins = userWeb });

        Assert.Equal(new PluginTierPolicy(packaged, userWeb), policy);
        Assert.Equal(new DistributionPolicy(packaged).AllowsSidecarPlugins, policy.AllowsSidecarPlugins);
    }

    [Fact]
    public void FromDistribution_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => PluginTierPolicy.FromDistribution(null!));
    }

    [Fact]
    public void Current_IsStandaloneInTests()
    {
        Assert.Equal(PluginTierPolicy.Standalone, PluginTierPolicy.Current);
        Assert.True(PluginTierPolicy.Current.CanRun(PluginTier.Sidecar, PluginSource.User));
    }

    [Fact]
    public void EveryTier_IsDecided_InBothEditions()
    {
        foreach (var policy in new[] { PluginTierPolicy.Standalone, PluginTierPolicy.MicrosoftStore })
        foreach (var tier in Enum.GetValues<PluginTier>())
        foreach (var source in Enum.GetValues<PluginSource>())
        {
            var decision = policy.EvaluateRun(tier, source);
            Assert.Equal(decision.Allowed, decision.BlockedState == null);
            Assert.Equal(decision.Allowed, decision.Reason == null);
        }
    }
}
