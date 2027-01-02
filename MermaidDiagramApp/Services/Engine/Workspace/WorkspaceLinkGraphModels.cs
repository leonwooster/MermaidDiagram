using System;
using System.Collections.Generic;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    public enum WorkspaceNodeKind { Document, Diagram }

    /// <summary>
    /// A graph node. Document keys are the workspace-relative path (<c>arch/payments.md</c>); diagram
    /// keys are <c>arch/payments.md#diagram-2</c> (1-based <see cref="DiagramIndex"/>).
    /// </summary>
    public sealed record WorkspaceGraphNode(string Key, WorkspaceNodeKind Kind, string RelativePath, int? DiagramIndex, string Title, string? DiagramType)
    {
        /// <summary>Diagram nodes: the <c>%% @id</c> / front matter id, if any.</summary>
        public string? DiagramId { get; init; }

        /// <summary>1-based line (diagram: the anchor line; document: 1).</summary>
        public int Line { get; init; } = 1;
    }

    /// <summary>
    /// A link. <see cref="ToKey"/> is a node key, or <c>?</c> + the raw target for broken links.
    /// <see cref="IsBackReference"/> marks <c>%% @parent</c> pointers (hierarchy navigation, not cycles).
    /// </summary>
    public sealed record WorkspaceGraphEdge(string FromKey, string ToKey, CrossFileLink Link, CrossFileLinkResolution Resolution, bool IsBroken)
    {
        public bool IsBackReference { get; init; }

        /// <summary>Document key of the target (null for broken/external links).</summary>
        public string? ToDocumentKey { get; init; }

        /// <summary>Document key of the source.</summary>
        public string FromDocumentKey => Link.SourceRelativePath;
    }

    /// <summary>A workspace link problem with its stable rule id (LINK001…LINK008).</summary>
    public sealed record WorkspaceLinkDiagnostic(string RuleId, LintSeverity Severity, BrokenLinkDiagnostic Detail, IReadOnlyList<string>? CyclePath)
    {
        /// <summary>Ambiguous wiki links: the candidate relative paths.</summary>
        public IReadOnlyList<string>? Candidates { get; init; }
    }

    public sealed record WorkspaceGraphSummary(int Documents, int Diagrams, int Links, int ExternalLinks, int Broken, int Cycles, int OrphanDocuments);

    /// <summary>
    /// The workspace link graph. <see cref="Backlinks"/> maps a document key to the (non-broken)
    /// edges pointing at it from other documents, ordered by source path and line.
    /// </summary>
    public sealed record WorkspaceLinkGraph(string RootPath, IReadOnlyList<WorkspaceGraphNode> Nodes, IReadOnlyList<WorkspaceGraphEdge> Edges,
        IReadOnlyDictionary<string, IReadOnlyList<WorkspaceGraphEdge>> Backlinks, IReadOnlyList<WorkspaceLinkDiagnostic> Diagnostics,
        WorkspaceGraphSummary Summary, bool Truncated)
    {
        /// <summary>Every anchor per document key (1-based diagram indexes).</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<DiagramAnchor>> Anchors { get; init; } =
            new Dictionary<string, IReadOnlyList<DiagramAnchor>>();

        /// <summary>Document key → full path.</summary>
        public IReadOnlyDictionary<string, string> FullPaths { get; init; } = new Dictionary<string, string>();

        /// <summary>Documents found, as workspace files (sorted like the Explorer).</summary>
        public IReadOnlyList<WorkspaceFile> Files { get; init; } = Array.Empty<WorkspaceFile>();

        public static WorkspaceLinkGraph Empty(string rootPath) => new(rootPath ?? string.Empty, Array.Empty<WorkspaceGraphNode>(),
            Array.Empty<WorkspaceGraphEdge>(), new Dictionary<string, IReadOnlyList<WorkspaceGraphEdge>>(), Array.Empty<WorkspaceLinkDiagnostic>(),
            new WorkspaceGraphSummary(0, 0, 0, 0, 0, 0, 0), false);
    }

    /// <summary>Where a clicked link goes. <see cref="DiagramIndex"/> is 0-based (like <see cref="CrossFileLinkResolution.DiagramIndex"/>).</summary>
    public sealed record WorkspaceNavigationTarget(string FullPath, int? DiagramIndex, string? NodeId, int? Line, string? DiagramId);

    /// <summary>Progress of a graph build. Phase: scan | parse | resolve | validate.</summary>
    public sealed record WorkspaceScanProgress(string Phase, int Done, int Total);

    /// <summary>Stable LINK rule ids (§3.3).</summary>
    public static class WorkspaceLinkRules
    {
        public const string FileNotFound = "LINK001";
        public const string AnchorNotFound = "LINK002";
        public const string DiagramNotFound = "LINK003";
        public const string Blocked = "LINK004";
        public const string Cycle = "LINK005";
        public const string Ambiguous = "LINK006";
        public const string UnsupportedFileType = "LINK007";
        public const string OrphanDocument = "LINK008";

        public static IReadOnlyList<string> All { get; } = new[]
        {
            FileNotFound, AnchorNotFound, DiagramNotFound, Blocked, Cycle, Ambiguous, UnsupportedFileType, OrphanDocument
        };

        /// <summary>Rule id for a broken-link reason.</summary>
        public static string ForReason(BrokenLinkReason reason) => reason switch
        {
            BrokenLinkReason.FileNotFound => FileNotFound,
            BrokenLinkReason.AnchorNotFound or BrokenLinkReason.LineOutOfRange => AnchorNotFound,
            BrokenLinkReason.DiagramNotFound or BrokenLinkReason.DiagramIdNotFound => DiagramNotFound,
            BrokenLinkReason.CyclicReference => Cycle,
            BrokenLinkReason.AmbiguousWikiLink => Ambiguous,
            BrokenLinkReason.UnsupportedFileType => UnsupportedFileType,
            _ => Blocked // OutsideWorkspace, BlockedScheme, InvalidPath
        };

        /// <summary>Default severity of a LINK rule.</summary>
        public static LintSeverity DefaultSeverity(string ruleId) => ruleId switch
        {
            Cycle or Ambiguous => LintSeverity.Warn,
            UnsupportedFileType or OrphanDocument => LintSeverity.Info,
            _ => LintSeverity.Error
        };

        /// <summary>Short rule names (for SARIF/catalog listings).</summary>
        public static string Name(string ruleId) => ruleId switch
        {
            FileNotFound => "broken-file-link",
            AnchorNotFound => "broken-anchor",
            DiagramNotFound => "broken-diagram-reference",
            Blocked => "blocked-link",
            Cycle => "cyclic-doc-links",
            Ambiguous => "ambiguous-wiki-link",
            UnsupportedFileType => "unsupported-link-target",
            OrphanDocument => "orphan-document",
            _ => ruleId
        };

        public static string Description(string ruleId) => ruleId switch
        {
            FileNotFound => "A link points at a file that doesn't exist.",
            AnchorNotFound => "A link's heading anchor or #L line doesn't exist in the target.",
            DiagramNotFound => "A link's #diagram-N or #diagram-id doesn't exist in the target.",
            Blocked => "A link leaves the workspace, uses a blocked scheme or is invalid.",
            Cycle => "Documents link to each other in a cycle.",
            Ambiguous => "A wiki link matches more than one file.",
            UnsupportedFileType => "A link points at a file type that doesn't open from links.",
            OrphanDocument => "A document has no incoming or outgoing links.",
            _ => ruleId
        };
    }
}
