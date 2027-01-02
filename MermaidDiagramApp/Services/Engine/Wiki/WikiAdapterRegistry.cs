using System;
using System.IO;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 adapter lookup by format or file name (§5.4, §5.6). The by-provider overload lives in the host-side
    /// partial <c>Services/WikiAdapterRegistry.Providers.cs</c> (publish models aren't in the CLI closure).
    /// </summary>
    public static partial class WikiAdapterRegistry
    {
        public const string ConfluenceExtension = ".confluence.xhtml";
        public const string NotionExtension = ".notion.json";
        public const string JiraExtension = ".jira-adf.json";

        public static IWikiRoundTripAdapter For(WikiFormat format) => format switch
        {
            WikiFormat.ConfluenceStorage => new ConfluenceRoundTripAdapter(),
            WikiFormat.NotionBlocks => new NotionRoundTripAdapter(),
            WikiFormat.JiraAdf => new JiraAdfRoundTripAdapter(),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        /// <summary>The offline export file extension (<c>.confluence.xhtml</c>, <c>.notion.json</c>, <c>.jira-adf.json</c>).</summary>
        public static string FileExtension(WikiFormat format) => format switch
        {
            WikiFormat.ConfluenceStorage => ConfluenceExtension,
            WikiFormat.NotionBlocks => NotionExtension,
            WikiFormat.JiraAdf => JiraExtension,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        /// <summary>The format of an offline file: by extension, else by content sniffing; null when unknown.</summary>
        public static WikiFormat? DetectFormat(string? fileName, string? content = null)
        {
            var name = Path.GetFileName(fileName ?? string.Empty);
            if (name.EndsWith(ConfluenceExtension, StringComparison.OrdinalIgnoreCase) || name.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)) return WikiFormat.ConfluenceStorage;
            if (name.EndsWith(NotionExtension, StringComparison.OrdinalIgnoreCase)) return WikiFormat.NotionBlocks;
            if (name.EndsWith(JiraExtension, StringComparison.OrdinalIgnoreCase)) return WikiFormat.JiraAdf;
            var text = content?.TrimStart() ?? string.Empty;
            if (text.StartsWith("<", StringComparison.Ordinal)) return WikiFormat.ConfluenceStorage;
            if (text.StartsWith("{", StringComparison.Ordinal) || text.StartsWith("[", StringComparison.Ordinal))
            {
                if (text.Contains("\"codeBlock\"", StringComparison.Ordinal) || text.Contains("\"type\":\"doc\"", StringComparison.Ordinal)) return WikiFormat.JiraAdf;
                if (text.Contains("\"rich_text\"", StringComparison.Ordinal)) return WikiFormat.NotionBlocks;
            }
            return null;
        }
    }
}
