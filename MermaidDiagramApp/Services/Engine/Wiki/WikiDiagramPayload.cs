using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 one diagram to write to a wiki (§5.3). <paramref name="DiagramIndex"/> is 1-based;
    /// <paramref name="MermaidSource"/> is the source without any <c>%% mdd-wiki</c> header (one is stripped
    /// if present); <paramref name="FileRelativePath"/> uses <c>/</c> separators.
    /// </summary>
    public sealed record WikiDiagramPayload(string DiagramId, int DiagramIndex, string Title, string MermaidSource, string AppVersion,
        DateTimeOffset Timestamp, string? FileRelativePath, byte[]? Png, string? Svg);

    /// <summary>The wiki document formats with an offline adapter.</summary>
    public enum WikiFormat { ConfluenceStorage, NotionBlocks, JiraAdf }

    /// <summary>
    /// One diagram block found in a remote document. <paramref name="Header"/> is null when the block has
    /// no header (<paramref name="HeaderDamaged"/> false) or an unparsable / unsupported one (true);
    /// <paramref name="Source"/> is the Mermaid source without the header; <paramref name="Ordinal"/> is the
    /// 0-based position among the blocks found.
    /// </summary>
    public sealed record WikiExtractedDiagram(WikiHeaderInfo? Header, string Source, string RawBlock, int Ordinal, bool HeaderDamaged);

    /// <summary>
    /// Serialization switches. <paramref name="ImageFileName"/> overrides <c>mdd-{id}.png|svg</c>;
    /// <paramref name="Caption"/> replaces the default info line.
    /// </summary>
    public sealed record WikiSerializeOptions(bool IncludeImageReference = true, string? ImageFileName = null, string? Caption = null)
    {
        /// <summary>Write the <c>%% mdd-wiki</c> header line (false: plain source, e.g. a Jira profile without round-trip).</summary>
        public bool IncludeHeader { get; init; } = true;

        /// <summary>Notion only: an external https image URL (Notion file upload is out of scope).</summary>
        public string? ImageUrl { get; init; }
    }

    /// <summary>A pure serializer/parser for one wiki format (no network).</summary>
    public interface IWikiRoundTripAdapter
    {
        WikiFormat Format { get; }

        /// <summary>The full section / fragment text for one diagram.</summary>
        string Serialize(WikiDiagramPayload payload, WikiSerializeOptions options);

        /// <summary>Every diagram block found (blocks with a header, plus Mermaid blocks without one).</summary>
        IReadOnlyList<WikiExtractedDiagram> Extract(string remoteDocument);

        /// <summary>The document with the block for <c>payload.DiagramId</c> replaced in place, or the block appended.</summary>
        string ReplaceOrAppend(string remoteDocument, WikiDiagramPayload payload, WikiSerializeOptions options);
    }

    /// <summary>A remote document an adapter can't update safely (damaged section, invalid document).</summary>
    public sealed class WikiRoundTripException : Exception
    {
        public WikiRoundTripException(string message) : base(message)
        {
        }
    }
}
