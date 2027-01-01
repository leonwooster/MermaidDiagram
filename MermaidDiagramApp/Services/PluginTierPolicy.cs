using System;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Outcome of a tier policy check. <see cref="BlockedState"/> is the discovery state to show
    /// when <see cref="Allowed"/> is false.
    /// </summary>
    public sealed record PluginTierDecision(bool Allowed, PluginState? BlockedState, string? Reason)
    {
        public static PluginTierDecision Allow { get; } = new(true, null, null);
    }

    /// <summary>
    /// Packaged (Store) gating of plugin tiers (C10, T23). Pure. Packaged: sidecar plugins are listed
    /// as <see cref="PluginState.BlockedByStorePolicy"/>, never installed and never launched; web plugins
    /// run in both editions (user-installed ones behind <see cref="AllowsUserWebPlugins"/>).
    /// </summary>
    public sealed record PluginTierPolicy(bool IsPackaged, bool AllowsUserWebPlugins = true)
    {
        /// <summary>Plugin Manager notice for a discovered sidecar plugin in the Store edition.</summary>
        public const string SidecarBlockedNotice =
            "Native plugins aren't available in the Microsoft Store edition. They run in the standalone edition from GitHub.";

        /// <summary>Install refusal for a sidecar plugin in the Store edition.</summary>
        public const string SidecarInstallRefused = "Native plugins can't be installed in the Microsoft Store edition";

        /// <summary>Notice / refusal when user-installed web plugins are switched off.</summary>
        public const string UserWebPluginsDisabledNotice =
            "Installing your own plugins isn't available in this edition. Built-in plugins still work.";

        public static PluginTierPolicy Standalone { get; } = new(false);
        public static PluginTierPolicy MicrosoftStore { get; } = new(true);

        /// <summary>The process-wide policy, derived from <see cref="DistributionPolicy.Current"/>.</summary>
        public static PluginTierPolicy Current => FromDistribution(DistributionPolicy.Current);

        /// <summary>Tier 2 native sidecars may run / be installed.</summary>
        public bool AllowsSidecarPlugins => !IsPackaged;

        public static PluginTierPolicy FromDistribution(DistributionPolicy policy)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            return new PluginTierPolicy(policy.IsPackaged, policy.AllowsUserWebPlugins);
        }

        /// <summary>
        /// May a discovered plugin of <paramref name="tier"/> from <paramref name="source"/> be enabled and run?
        /// </summary>
        public PluginTierDecision EvaluateRun(PluginTier tier, PluginSource source)
        {
            if (tier == PluginTier.Sidecar && !AllowsSidecarPlugins)
            {
                return new PluginTierDecision(false, PluginState.BlockedByStorePolicy, SidecarBlockedNotice);
            }

            if (tier == PluginTier.Web && source == PluginSource.User && !AllowsUserWebPlugins)
            {
                return new PluginTierDecision(false, PluginState.BlockedByStorePolicy, UserWebPluginsDisabledNotice);
            }

            return PluginTierDecision.Allow;
        }

        /// <summary>
        /// May a plugin of <paramref name="tier"/> be installed into the user plugins folder?
        /// Packaged + sidecar is refused, so no executable is ever written to <c>LocalState</c>.
        /// </summary>
        public PluginTierDecision EvaluateInstall(PluginTier tier)
        {
            if (tier == PluginTier.Sidecar && !AllowsSidecarPlugins)
            {
                return new PluginTierDecision(false, PluginState.BlockedByStorePolicy, SidecarInstallRefused);
            }

            if (tier == PluginTier.Web && !AllowsUserWebPlugins)
            {
                return new PluginTierDecision(false, PluginState.BlockedByStorePolicy, UserWebPluginsDisabledNotice);
            }

            return PluginTierDecision.Allow;
        }

        public bool CanRun(PluginTier tier, PluginSource source) => EvaluateRun(tier, source).Allowed;

        public bool CanInstall(PluginTier tier) => EvaluateInstall(tier).Allowed;

        /// <summary>May a sidecar process be launched at all (defense in depth for <c>SidecarHostFactory</c>)?</summary>
        public bool CanLaunchSidecar => AllowsSidecarPlugins;
    }
}
