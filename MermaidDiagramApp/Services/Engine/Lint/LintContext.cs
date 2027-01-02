using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>A lint rule (ids are stable and test-pinned; see <see cref="LintRuleCatalog"/>).</summary>
    public interface ILintRule
    {
        string Id { get; }
        string Name { get; }
        LintCategory Category { get; }
        LintSeverity DefaultSeverity { get; }
        /// <summary>Subset of "flowchart", "sequence", "class", "er", "state".</summary>
        IReadOnlyCollection<string> DiagramTypes { get; }
        string Description { get; }
        /// <summary><c>docs/USER_GUIDE.md#lint-&lt;id&gt;</c>.</summary>
        string HelpAnchor { get; }
        IEnumerable<LintFinding> Analyze(LintContext context);
    }

    /// <summary>A node of the normalized lint graph (flowchart node, participant, class, entity or state).</summary>
    public sealed record LintNode(string Id, string Label, string Kind, int Line)
    {
        /// <summary>Flowchart shape opener (<c>[</c>, <c>{</c>, <c>((</c> …); null without a shape.</summary>
        public string? Shape { get; init; }
        /// <summary>Enclosing subgraph / composite / namespace id; null at top level.</summary>
        public string? ParentId { get; init; }
        /// <summary>Nesting depth (0 = top level).</summary>
        public int Depth { get; init; }
        /// <summary>State <c>[*]</c> start/end pseudo states: excluded from orphan/fan/label rules.</summary>
        public bool IsPseudo { get; init; }
        /// <summary>Decision node: flowchart <c>{}</c>/<c>{{}}</c> or state <c>&lt;&lt;choice&gt;&gt;</c>.</summary>
        public bool IsDecision { get; init; }
        /// <summary>True when the label was written explicitly (not just the id).</summary>
        public bool HasExplicitLabel { get; init; }
        /// <summary>Class members / entity attributes.</summary>
        public int MemberCount { get; init; }
        /// <summary>ER: an attribute carries PK.</summary>
        public bool HasPrimaryKey { get; init; }
    }

    /// <summary>An edge (flowchart link, sequence message, relationship, transition). <see cref="Occurrence"/> counts earlier From→To edges.</summary>
    public sealed record LintEdge(string From, string To, int Occurrence, string? Label, int Line)
    {
        public string? Style { get; init; }
    }

    /// <summary>A subgraph / composite state / class namespace / sequence block.</summary>
    public sealed record LintSubgraph(string Id, string Title, string? ParentId, int Depth, IReadOnlyList<string> Members, int StartLine, int EndLine)
    {
        public bool HasNestedSubgraphs { get; init; }
    }

    /// <summary>A node box from the renderer (<c>window.getDiagramLayoutAt</c>).</summary>
    public sealed record LintRect(double X, double Y, double Width, double Height);

    /// <summary>A rendered edge polyline.</summary>
    public sealed record LintEdgePolyline(string From, string To, int Occurrence, IReadOnlyList<(double X, double Y)> Points);

    /// <summary>Optional host layout used for exact crossing counts.</summary>
    public sealed record LintLayoutHint(IReadOnlyDictionary<string, LintRect> Nodes, IReadOnlyList<LintEdgePolyline> Edges);

    /// <summary>
    /// The normalized, type-agnostic graph of one diagram (spec §4.1) plus the raw per-type model.
    /// Built by <see cref="LintContextBuilder"/>.
    /// </summary>
    public sealed class LintContext
    {
        private readonly Dictionary<string, LintNode> _byId;
        private Dictionary<string, HashSet<string>>? _out;
        private Dictionary<string, HashSet<string>>? _in;
        private Dictionary<string, int>? _degree;

        internal LintContext(DiagramBlock block, string diagramType, string[] lines, IReadOnlyList<LintNode> nodes,
            IReadOnlyList<LintEdge> edges, IReadOnlyList<LintSubgraph> subgraphs, LintEffectiveConfig config, LintLayoutHint? layout)
        {
            Block = block;
            DiagramType = diagramType;
            Lines = lines;
            Nodes = nodes;
            Edges = edges;
            Subgraphs = subgraphs;
            Config = config;
            Layout = layout;
            _byId = new Dictionary<string, LintNode>(StringComparer.Ordinal);
            foreach (var n in nodes) _byId.TryAdd(n.Id, n);
        }

        public DiagramBlock Block { get; }
        /// <summary>flowchart | sequence | class | er | state.</summary>
        public string DiagramType { get; }
        /// <summary>All document lines (1-based line n is <c>Lines[n-1]</c>).</summary>
        public string[] Lines { get; }
        public IReadOnlyList<LintNode> Nodes { get; }
        public IReadOnlyList<LintEdge> Edges { get; }
        public IReadOnlyList<LintSubgraph> Subgraphs { get; }
        public LintEffectiveConfig Config { get; }
        public LintLayoutHint? Layout { get; }
        /// <summary>Header line (0 when none).</summary>
        public int HeaderLine => Block.HeaderLine;
        /// <summary>Flowchart header / state / class / ER <c>direction</c>; null when none.</summary>
        public string? Direction { get; internal set; }
        /// <summary>Deepest nesting level (subgraph / composite / sequence block); 0 when flat.</summary>
        public int MaxNesting { get; internal set; }
        /// <summary>Sequence: participants used by a message or a note.</summary>
        public IReadOnlySet<string> UsedParticipants { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Sequence: explicitly declared participants (id → declaration line).</summary>
        public IReadOnlyDictionary<string, int> DeclaredParticipants { get; internal set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>True when the parser reported problems (open blocks, state warnings): fixes are refused.</summary>
        public bool HasParserWarnings { get; internal set; }

        internal FlowchartModel? Flowchart { get; set; }
        internal FlowchartSubgraphIndex? SubgraphIndex { get; set; }
        internal SequenceModel? Sequence { get; set; }
        internal ClassModel? Class { get; set; }
        internal ErDiagramModel? Er { get; set; }
        internal StateDiagramModel? State { get; set; }

        public LintNode? Node(string? id) => id != null && _byId.TryGetValue(id, out var n) ? n : null;

        public string LabelOf(string id) => Node(id)?.Label ?? id;

        /// <summary>Distinct successors (self excluded).</summary>
        public int OutDegree(string id) { EnsureDegrees(); return _out!.TryGetValue(id, out var s) ? s.Count : 0; }

        /// <summary>Distinct predecessors (self excluded).</summary>
        public int InDegree(string id) { EnsureDegrees(); return _in!.TryGetValue(id, out var s) ? s.Count : 0; }

        /// <summary>Number of edges touching the id (self-loops included).</summary>
        public int Degree(string id) { EnsureDegrees(); return _degree!.TryGetValue(id, out var d) ? d : 0; }

        public bool IsIgnored(string id) => Config.IsIgnoredElement(id);

        private void EnsureDegrees()
        {
            if (_out != null) return;
            _out = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            _in = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            _degree = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in Edges)
            {
                _degree[e.From] = (_degree.TryGetValue(e.From, out var a) ? a : 0) + 1;
                if (e.To != e.From) _degree[e.To] = (_degree.TryGetValue(e.To, out var b) ? b : 0) + 1;
                if (e.From == e.To) continue;
                if (!_out.TryGetValue(e.From, out var o)) _out[e.From] = o = new HashSet<string>(StringComparer.Ordinal);
                o.Add(e.To);
                if (!_in.TryGetValue(e.To, out var i)) _in[e.To] = i = new HashSet<string>(StringComparer.Ordinal);
                i.Add(e.From);
            }
        }

        /// <summary>Node-to-node adjacency (ids in <see cref="Nodes"/> order; edges to non-nodes dropped).</summary>
        public (IReadOnlyList<string> Keys, IReadOnlyList<IReadOnlyList<int>> Adjacency) NodeGraph(Func<LintNode, bool>? include = null)
        {
            var keys = Nodes.Where(n => include == null || include(n)).Select(n => n.Id).ToList();
            var set = new HashSet<string>(keys, StringComparer.Ordinal);
            return GraphAlgorithms.BuildAdjacency(keys, Edges.Where(e => set.Contains(e.From) && set.Contains(e.To)).Select(e => (e.From, e.To)));
        }
    }
}
