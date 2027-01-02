using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Host-side part of <see cref="WikiAdapterRegistry"/>: lookup by publish provider (app only, not in the CLI).</summary>
    public static partial class WikiAdapterRegistry
    {
        /// <summary>The adapter for a publish provider; null for GitHub (no round trip).</summary>
        public static IWikiRoundTripAdapter? For(PublishProviderKind provider) =>
            FormatFor(provider) is { } format ? For(format) : null;

        public static WikiFormat? FormatFor(PublishProviderKind provider) => provider switch
        {
            PublishProviderKind.ConfluenceCloud or PublishProviderKind.ConfluenceServer => WikiFormat.ConfluenceStorage,
            PublishProviderKind.Notion => WikiFormat.NotionBlocks,
            PublishProviderKind.JiraCloud => WikiFormat.JiraAdf,
            _ => null
        };

    }
}
