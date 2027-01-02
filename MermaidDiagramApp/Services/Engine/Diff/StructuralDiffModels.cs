using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>What changed on a Modified element (flags).</summary>
    [Flags]
    public enum ElementChange { None = 0, Label = 1, Shape = 2, Style = 4, Membership = 8, Endpoints = 16, Order = 32, Members = 64, Type = 128 }

    public enum StructuralElementKind { Node, Edge, Subgraph, Participant, Message, ClassMember, ErAttribute, State }

    /// <summary>How two diagrams of a document were matched ("matched by id / title / content / position").</summary>
    public enum DiagramPairingMethod { Id, Title, Content, Index, Unpaired }

    /// <summary>
    /// One changed element. <paramref name="Key"/> is the element id (nodes/states/participants/subgraphs), <c>From&gt;To#occ</c>
    /// (edges), <c>From&gt;To:label#occ</c> (messages), <c>Class.member</c> or <c>ENTITY.attr</c> (children).
    /// Lines are 1-based (document lines for <see cref="StructuralDiffEngine.CompareDocuments"/>, code lines otherwise).
    /// A rename is a Modified change whose <paramref name="RenamedFrom"/> is the old id.
    /// </summary>
    public sealed record StructuralElementChange(StructuralElementKind Kind, string Key, DiagramChangeKind Change, ElementChange Details,
        string? BeforeLabel, string? AfterLabel, int? BeforeLine, int? AfterLine, string? ParentKey, string? RenamedFrom);

    /// <summary>
    /// Element counts. <see cref="Renamed"/> is a subset of <see cref="Modified"/>.
    /// ChurnPercent = (A+R+M) / max(1, union) × 100 and StabilityScore = 100 − min(100, churn), both rounded to 1 decimal.
    /// For non-structural diagrams the counts are lines.
    /// </summary>
    public sealed record StructuralDiffMetrics(int Added, int Removed, int Modified, int Unchanged, int Renamed,
        double ChurnPercent, double StabilityScore, int BeforeElementCount, int AfterElementCount)
    {
        public bool HasChanges => Added + Removed + Modified > 0;
    }

    /// <summary>Diff of one diagram pair. <see cref="Legacy"/> is the v1.6 result the renderer highlights.</summary>
    public sealed record StructuralDiagramDiff(int PairIndex, string? Title, string DiagramType, bool IsStructural,
        DiagramDiffResult Legacy, IReadOnlyList<StructuralElementChange> Changes,
        StructuralDiffMetrics Metrics, string UnifiedTextDiff, string? BeforeCode, string? AfterCode, DiagramPairingMethod PairedBy)
    {
        /// <summary>0-based diagram index in the before document (null when added).</summary>
        public int? BeforeIndex { get; init; }

        /// <summary>0-based diagram index in the after document (null when removed).</summary>
        public int? AfterIndex { get; init; }

        /// <summary>Document line where the before code starts (1 for a single diagram); 0 when absent.</summary>
        public int BeforeStartLine { get; init; }

        /// <summary>Document line where the after code starts (1 for a single diagram); 0 when absent.</summary>
        public int AfterStartLine { get; init; }
    }

    /// <summary>All diagram pairs of two document versions; diagram indexes are 0-based.</summary>
    public sealed record StructuralDocumentDiff(IReadOnlyList<StructuralDiagramDiff> Diagrams, StructuralDiffMetrics Totals,
        IReadOnlyList<int> AddedDiagramIndexes, IReadOnlyList<int> RemovedDiagramIndexes)
    {
        public bool HasChanges => Totals.HasChanges || AddedDiagramIndexes.Count > 0 || RemovedDiagramIndexes.Count > 0;
    }
}
