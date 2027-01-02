using System;
using System.Collections.Generic;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models
{
    /// <summary>How a cross-file link was written in the source document.</summary>
    public enum CrossFileLinkSyntax { MarkdownInline, MarkdownReference, MermaidClick, ClickHref, LinkDirective, ParentDirective, FrontMatterSubdiagram, WikiLink }

    /// <summary>
    /// A link found in a workspace document by <see cref="WorkspaceExplorerService.ExtractLinks"/>.
    /// </summary>
    /// <param name="SourceRelativePath">Workspace-relative path of the document ('/' separators).</param>
    /// <param name="Line">1-based line of the link.</param>
    /// <param name="Column">1-based column where the target starts.</param>
    /// <param name="RawTarget">The target exactly as written (without <c>&lt;…&gt;</c> or a title).</param>
    public sealed record CrossFileLink(string SourceRelativePath, int Line, int Column, string RawTarget, CrossFileLinkSyntax Syntax)
    {
        /// <summary>Mermaid click links: 0-based diagram in the source file.</summary>
        public int? DiagramIndex { get; init; }

        /// <summary>Mermaid click links: the node id.</summary>
        public string? NodeId { get; init; }

        /// <summary>v2.1: the <c>#diagram-id</c> fragment when it names a <c>%% @id</c> anchor.</summary>
        public string? DiagramId { get; init; }

        /// <summary>v2.1: display label (wiki link <c>[[target|label]]</c>, <c>%% @link</c> title).</summary>
        public string? Label { get; init; }

        /// <summary>v2.1: written as a <c>[[wiki]]</c> link.</summary>
        public bool IsWikiLink { get; init; }
    }

    /// <summary>Why a link is reported in the Broken Links strip.</summary>
    public enum BrokenLinkReason { FileNotFound, OutsideWorkspace, AnchorNotFound, DiagramNotFound, LineOutOfRange, BlockedScheme, UnsupportedFileType, InvalidPath, DiagramIdNotFound, AmbiguousWikiLink, CyclicReference }

    /// <summary>A broken or blocked link with a plain-words message ("File not found: adr/0009.md").</summary>
    public sealed record BrokenLinkDiagnostic(string SourceRelativePath, string SourceFullPath, int Line, int Column, string Target, BrokenLinkReason Reason, string Message);

    /// <summary>Workspace Explorer scan limits and switches.</summary>
    public sealed record WorkspaceExplorerOptions
    {
        /// <summary>Skip paths ignored by the folder's <c>.gitignore</c> files and <c>.git/info/exclude</c>.</summary>
        public bool RespectGitIgnore { get; init; } = true;

        /// <summary>At this many files the scan stops and the snapshot is marked truncated.</summary>
        public int MaxFiles { get; init; } = WorkspaceIndexService.DefaultMaxFiles;

        /// <summary>Larger files are listed but neither counted nor scanned for links.</summary>
        public long MaxFileBytesForScan { get; init; } = 2 * 1024 * 1024;

        /// <summary>Upper bound on links taken from one file.</summary>
        public int MaxLinksPerFile { get; init; } = 5_000;
    }

    /// <summary>Everything one Workspace Explorer scan found.</summary>
    /// <param name="DiagramCounts">Relative path ('/') → diagram count, OrdinalIgnoreCase keys.</param>
    /// <param name="SkippedDirectories">Directories pruned (skip list, dot-folders, .gitignore).</param>
    public sealed record WorkspaceExplorerSnapshot(
        string RootPath,
        IReadOnlyList<WorkspaceTreeNode> Tree,
        IReadOnlyList<WorkspaceFile> Files,
        IReadOnlyDictionary<string, int> DiagramCounts,
        IReadOnlyList<CrossFileLink> Links,
        IReadOnlyList<BrokenLinkDiagnostic> BrokenLinks,
        int SkippedDirectories,
        bool Truncated,
        DateTimeOffset ScannedAt)
    {
        /// <summary>Files over <see cref="WorkspaceExplorerOptions.MaxFileBytesForScan"/> (or unreadable) that were not scanned.</summary>
        public int SkippedLargeFiles { get; init; }
    }

    /// <summary>What a clicked or validated link points at.</summary>
    public enum CrossFileLinkKind { LocalFile, ExternalUrl, AnchorOnly, Broken, Blocked }

    /// <summary>
    /// Result of <see cref="CrossFileLinkResolverService.Resolve"/>. <paramref name="Reason"/> is the
    /// user-facing text for <see cref="CrossFileLinkKind.Broken"/> / <see cref="CrossFileLinkKind.Blocked"/>.
    /// </summary>
    public sealed record CrossFileLinkResolution(CrossFileLinkKind Kind, string? FullPath, string? RelativePath, string? Reason)
    {
        /// <summary>Heading anchor (lower-case), without '#'.</summary>
        public string? Anchor { get; init; }

        /// <summary>0-based diagram (from <c>#diagram-N</c>, N 1-based).</summary>
        public int? DiagramIndex { get; init; }

        /// <summary>1-based line (from <c>#L42</c>).</summary>
        public int? Line { get; init; }

        /// <summary>Normalized absolute http(s) URL.</summary>
        public string? ExternalUrl { get; init; }

        /// <summary>Set for <see cref="CrossFileLinkKind.Broken"/> and <see cref="CrossFileLinkKind.Blocked"/>.</summary>
        public BrokenLinkReason? BrokenReason { get; init; }
    }
}
