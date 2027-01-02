namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// How the app was distributed.
    /// </summary>
    public enum AppEdition
    {
        /// <summary>Portable zip / Inno installer from GitHub.</summary>
        Standalone,

        /// <summary>Any packaged (MSIX) install: Microsoft Store or sideloaded.</summary>
        MicrosoftStore
    }

    /// <summary>
    /// Microsoft Store policy gates (spec §6.2). Every packaged install gets the Store policy, so the
    /// behaviour is predictable and testable (C8 app updater, C9 Mermaid.js runtime updater, C10 sidecars).
    /// Pure: no WinRT.
    /// </summary>
    public sealed record DistributionPolicy(bool IsPackaged)
    {
        /// <summary>Policy of the standalone (unpackaged) edition.</summary>
        public static DistributionPolicy Standalone { get; } = new(false);

        /// <summary>Policy of the Microsoft Store (packaged) edition.</summary>
        public static DistributionPolicy MicrosoftStore { get; } = new(true);

        public AppEdition Edition => IsPackaged ? AppEdition.MicrosoftStore : AppEdition.Standalone;

        /// <summary>GitHub installer self-updates (C8); the Store manages updates when packaged.</summary>
        public bool AllowsInAppAppUpdates => !IsPackaged;        // C8

        /// <summary>Downloading Mermaid.js into <c>Data\Mermaid</c> and loading it (C9).</summary>
        public bool AllowsMermaidRuntimeUpdates => !IsPackaged;  // C9

        /// <summary>Tier 2 native sidecar plugins (C10).</summary>
        public bool AllowsSidecarPlugins => !IsPackaged;         // C10

        /// <summary>Bundled web plugins always run (sandboxed web content).</summary>
        public bool AllowsWebPlugins => true;

        /// <summary>Ready switch for user-installed web plugins (R1/R9).</summary>
        public bool AllowsUserWebPlugins { get; init; } = true;

        /// <summary>In-app download and install from the plugin marketplace (v2.0 C17: Store policy 10.2.2 forbids it when packaged).</summary>
        public bool AllowsMarketplaceInstall => !IsPackaged;     // C17

        /// <summary>v2.1: optional wiki REST pull/push (Confluence, Notion, Jira Cloud) with the user's own tokens. True in both editions; a policy switch.</summary>
        public bool AllowsWikiRestSync { get; init; } = true;

        /// <summary>About dialog / Plugin Manager label.</summary>
        public string EditionLabel => IsPackaged ? "Microsoft Store edition" : "Standalone edition";

        /// <summary>Help menu text shown instead of "Check for App Updates…" when packaged.</summary>
        public const string StoreUpdatesMessage = "This copy of MermaidDiagram is updated by the Microsoft Store.";

        /// <summary>Store deep link to Downloads and updates (C8).</summary>
        public const string StoreUpdatesUri = "ms-windows-store://downloadsandupdates";

        /// <summary>The process-wide policy (<see cref="AppEnvironment.IsPackaged"/>).</summary>
        public static DistributionPolicy Current { get; } = new(AppEnvironment.IsPackaged);
    }
}
