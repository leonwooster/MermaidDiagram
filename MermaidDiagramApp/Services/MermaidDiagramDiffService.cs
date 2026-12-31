using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    public enum DiagramChangeKind { Unchanged, Added, Removed, Modified }

    /// <summary>A node of a parsed diagram. <see cref="Line"/> is 1-based within the diagram code.</summary>
    public sealed record DiagramGraphNode(string Id, string Label, string? Shape, int Line);

    /// <summary>
    /// An edge of a parsed diagram. <see cref="Occurrence"/> numbers repeated From→To edges in
    /// document order (0-based), so duplicates get distinct <see cref="Key"/>s.
    /// </summary>
    public sealed record DiagramGraphEdge(string From, string To, string? Style, string? Label, int Occurrence, int Line)
    {
        public string Key => $"{From}\u001f{To}\u001f{Occurrence}";
    }

    /// <summary>Nodes and edges of one diagram; <see cref="IsStructural"/> is false for types without a graph parser.</summary>
    public sealed record DiagramGraph(string DiagramType, IReadOnlyDictionary<string, DiagramGraphNode> Nodes, IReadOnlyList<DiagramGraphEdge> Edges, bool IsStructural);

    public sealed record NodeDiff(string Id, DiagramChangeKind Kind, DiagramGraphNode? Before, DiagramGraphNode? After, string? ChangeDetail /* "label", "shape", "label, shape" */);

    public sealed record EdgeDiff(string From, string To, int Occurrence, DiagramChangeKind Kind, DiagramGraphEdge? Before, DiagramGraphEdge? After, string? ChangeDetail /* "style", "label" */);

    public sealed record DiagramDiffSummary(int AddedNodes, int RemovedNodes, int ModifiedNodes, int AddedEdges, int RemovedEdges, int ModifiedEdges,
                                            int UnchangedNodes, int UnchangedEdges)
    {
        public bool HasChanges => AddedNodes + RemovedNodes + ModifiedNodes + AddedEdges + RemovedEdges + ModifiedEdges > 0;
    }

    /// <summary>
    /// Structural diff of two versions of one diagram. <see cref="TextDiff"/> is always filled: it
    /// is the whole result for non-structural types and a companion line diff otherwise.
    /// </summary>
    public sealed record DiagramDiffResult(string DiagramType, bool IsStructural, IReadOnlyList<NodeDiff> Nodes, IReadOnlyList<EdgeDiff> Edges,
                                           DiagramDiffSummary Summary, DiffResult? TextDiff);

    /// <summary>Diagram <see cref="Index"/> of two document versions; a null side means the diagram was added / removed.</summary>
    public sealed record DiagramPair(int Index, string? BeforeCode, string? AfterCode, string Title);

    /// <summary>
    /// Diagram-aware diff for Diagram History (Ctrl+Shift+G). Flowchart, sequence, class, state and
    /// ER diagrams are parsed into node/edge graphs and compared by id (nodes) and
    /// From→To+occurrence (edges); every other type falls back to a line diff. Pure: no IO.
    /// </summary>
    public static class MermaidDiagramDiffService
    {
        #region Graph parsing

        /// <summary>Nodes and edges of <paramref name="mermaidCode"/> (one diagram, no fences).</summary>
        public static DiagramGraph ParseGraph(string? mermaidCode)
        {
            var lines = MarkdownFenceScanner.SplitLines(mermaidCode ?? string.Empty);
            var block = MermaidElementLocator.EnumerateBlocks(mermaidCode ?? string.Empty, isMarkdown: false).FirstOrDefault();
            if (block == null || block.HeaderLine <= 0) return Empty(block?.Type ?? "diagram", isStructural: false);

            var builder = new GraphBuilder(block.Type);
            try
            {
                switch (block.Type)
                {
                    case "flowchart": ParseFlowchart(lines, block, builder); break;
                    case "sequence": ParseSequence(lines, block, builder); break;
                    case "class": ParseClass(lines, block, builder); break;
                    case "state": ParseState(lines, block, builder); break;
                    case "er": ParseEr(lines, block, builder); break;
                    default: return Empty(block.Type, isStructural: false);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException or RegexMatchTimeoutException)
            {
                // A parser hiccup on odd input must not break the history view: fall back to text
                System.Diagnostics.Debug.WriteLine($"Diagram graph parse failed: {ex.Message}");
                return Empty(block.Type, isStructural: false);
            }

            return builder.Build();
        }

        private static DiagramGraph Empty(string type, bool isStructural) =>
            new(type, new Dictionary<string, DiagramGraphNode>(StringComparer.Ordinal), Array.Empty<DiagramGraphEdge>(), isStructural);

        private static IEnumerable<int> BodyLines(DiagramBlock block)
        {
            for (var line = block.HeaderLine + 1; line <= block.ContentEndLine; line++) yield return line;
        }

        private static bool IsSkippable(string trimmed) => trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal);

        /// <summary>Collects nodes (first declaration wins label/shape; bare mentions fill in) and edges with occurrence numbers.</summary>
        private sealed class GraphBuilder
        {
            private readonly string _type;
            private readonly Dictionary<string, DiagramGraphNode> _nodes = new(StringComparer.Ordinal);
            private readonly HashSet<string> _declared = new(StringComparer.Ordinal);
            private readonly List<DiagramGraphEdge> _edges = new();
            private readonly Dictionary<string, int> _occurrences = new(StringComparer.Ordinal);

            public GraphBuilder(string type) => _type = type;

            /// <summary>A mention without label/shape: label = id unless declared elsewhere.</summary>
            public void Seen(string id, int line, string? shape = null)
            {
                if (string.IsNullOrEmpty(id) || _nodes.ContainsKey(id)) return;
                _nodes[id] = new DiagramGraphNode(id, id, shape, line);
            }

            /// <summary>A declaration with label/shape: the first one wins; keeps the first-seen line.</summary>
            public void Declared(string id, string label, string? shape, int line)
            {
                if (string.IsNullOrEmpty(id) || !_declared.Add(id)) return;
                var firstLine = _nodes.TryGetValue(id, out var existing) ? existing.Line : line;
                _nodes[id] = new DiagramGraphNode(id, label, shape, firstLine);
            }

            public void Edge(string from, string to, string? style, string? label, int line)
            {
                if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return;
                var pair = from + "\u001f" + to;
                _occurrences.TryGetValue(pair, out var occurrence);
                _occurrences[pair] = occurrence + 1;
                _edges.Add(new DiagramGraphEdge(from, to, style, string.IsNullOrEmpty(label) ? null : label, occurrence, line));
            }

            public DiagramGraph Build() => new(_type, _nodes, _edges, true);
        }

        #region Flowchart

        private static void ParseFlowchart(string[] lines, DiagramBlock block, GraphBuilder builder)
        {
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null) return;

            // Nodes in document order; the first shaped declaration gives label and shape
            foreach (var statement in model.Statements)
            {
                foreach (var group in statement.Groups)
                {
                    foreach (var node in group)
                    {
                        builder.Seen(node.Id, statement.Line);
                    }
                }
            }
            foreach (var (id, declaration) in model.Declarations)
            {
                var line = FirstStatementLine(model, id);
                var shape = declaration.ShapeOpen == null ? null : declaration.ShapeOpen + declaration.ShapeClose;
                builder.Declared(id, declaration.Label ?? id, shape, line);
            }

            foreach (var edge in model.Edges)
            {
                builder.Edge(edge.From, edge.To, FlowEdgeStyle(model, edge), edge.Label, edge.Line);
            }
        }

        private static int FirstStatementLine(FlowchartModel model, string id)
        {
            foreach (var statement in model.Statements)
            {
                foreach (var group in statement.Groups)
                {
                    foreach (var node in group)
                    {
                        if (string.Equals(node.Id, id, StringComparison.Ordinal)) return statement.Line;
                    }
                }
            }
            return 0;
        }

        /// <summary>"arrow" / "dotted" / "thick" for the canvas styles, else the raw link text without its label (e.g. "---", "--o", "<-->").</summary>
        private static string? FlowEdgeStyle(FlowchartModel model, FlowEdge edge)
        {
            FlowLink? link = null;
            if (edge.StatementIndex >= 0 && edge.StatementIndex < model.Statements.Count)
            {
                var links = model.Statements[edge.StatementIndex].Links;
                if (edge.LinkIndex >= 0 && edge.LinkIndex < links.Count) link = links[edge.LinkIndex];
            }

            if (edge.Style is { } style)
            {
                var name = style.ToString().ToLowerInvariant();
                return link is { Bidirectional: true } ? "<" + name : name;
            }
            return link == null ? null : StripLinkLabel(link.Text, link.Label);
        }

        private static readonly Regex PipeLabel = new(@"\|[^|]*\|", RegexOptions.Compiled);

        internal static string StripLinkLabel(string text, string? label)
        {
            var raw = PipeLabel.Replace(text ?? string.Empty, string.Empty);
            if (!string.IsNullOrEmpty(label))
            {
                var index = raw.IndexOf(label, StringComparison.Ordinal);
                if (index >= 0) raw = raw.Remove(index, label.Length);
            }
            return Regex.Replace(raw, @"[\s""]+", string.Empty);
        }

        #endregion

        #region Sequence

        private static readonly Regex SequenceParticipant = new(
            @"^\s*(?:create\s+)?(?<kw>participant|actor)\s+(?<id>[^\s@]+)(?:@\{[^}]*\})?(?:\s+as\s+(?<label>.*?))?\s*$", RegexOptions.Compiled);

        private static readonly Regex SequenceMessage = new(
            @"^\s*(?<from>[\p{L}\p{N}_.]+)\s*(?<arrow><<-{1,2}>>|-{1,2}(?:>>|>|x|\)))\s*[+\-]?\s*(?<to>[\p{L}\p{N}_.]+)\s*:(?<text>.*)$", RegexOptions.Compiled);

        private static void ParseSequence(string[] lines, DiagramBlock block, GraphBuilder builder)
        {
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                if (IsSkippable(line.Trim())) continue;

                var participant = SequenceParticipant.Match(line);
                if (participant.Success)
                {
                    var id = participant.Groups["id"].Value;
                    var label = participant.Groups["label"].Success && participant.Groups["label"].Length > 0 ? participant.Groups["label"].Value : id;
                    builder.Declared(id, label, participant.Groups["kw"].Value, lineNumber);
                    continue;
                }

                var message = SequenceMessage.Match(line);
                if (!message.Success) continue;
                var from = message.Groups["from"].Value;
                var to = message.Groups["to"].Value;
                // Implicit participants render as plain participant boxes
                builder.Seen(from, lineNumber, "participant");
                builder.Seen(to, lineNumber, "participant");
                builder.Edge(from, to, message.Groups["arrow"].Value, message.Groups["text"].Value.Trim(), lineNumber);
            }
        }

        #endregion

        #region Class

        private static readonly Regex ClassDeclaration = new(
            @"^\s*class\s+(?<id>[\w.\-]+)(?:~[^~]*~)?", RegexOptions.Compiled);

        private static readonly Regex ClassRelation = new(
            @"^\s*(?<a>[\w.]+)(?:~[^~]*~)?\s*(?:""[^""]*""\s*)?(?<arrow>(?:<\||\*|o|<)?(?:--|\.\.)(?:\|>|\*|o|>)?)\s*(?:""[^""]*""\s*)?(?<b>[\w.]+)(?:~[^~]*~)?\s*(?::\s*(?<label>.*?))?\s*$",
            RegexOptions.Compiled);

        private static readonly Regex ClassMember = new(@"^\s*(?<id>[\w.]+)\s*:", RegexOptions.Compiled);

        private static readonly Regex ClassSkip = new(
            @"^(note|classDef|cssClass|style|click|link|callback|direction|namespace|accTitle|accDescr|title)\b", RegexOptions.Compiled);

        private static void ParseClass(string[] lines, DiagramBlock block, GraphBuilder builder)
        {
            var bodyDepth = 0;
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (IsSkippable(trimmed)) continue;

                if (bodyDepth > 0)
                {
                    if (trimmed.StartsWith('}')) bodyDepth--;
                    continue;
                }

                var declaration = ClassDeclaration.Match(line);
                if (declaration.Success)
                {
                    builder.Seen(declaration.Groups["id"].Value, lineNumber);
                    if (trimmed.EndsWith('{')) bodyDepth++;
                    continue;
                }

                if (ClassSkip.IsMatch(trimmed) || trimmed.StartsWith("<<", StringComparison.Ordinal) || trimmed == "}") continue;

                var relation = ClassRelation.Match(line);
                if (relation.Success)
                {
                    var a = relation.Groups["a"].Value;
                    var b = relation.Groups["b"].Value;
                    builder.Seen(a, lineNumber);
                    builder.Seen(b, lineNumber);
                    builder.Edge(a, b, relation.Groups["arrow"].Value, relation.Groups["label"].Value.Trim(), lineNumber);
                    continue;
                }

                var member = ClassMember.Match(line);
                if (member.Success) builder.Seen(member.Groups["id"].Value, lineNumber);
            }
        }

        #endregion

        #region State

        internal const string StateStartId = "[*]start";
        internal const string StateEndId = "[*]end";

        private static readonly Regex StateAlias = new(@"^\s*state\s+""(?<label>[^""]*)""\s+as\s+(?<id>[\w.\-]+)", RegexOptions.Compiled);
        private static readonly Regex StateDeclaration = new(@"^\s*state\s+(?<id>[\w.\-]+)(?:\s*<<(?<kind>\w+)>>)?", RegexOptions.Compiled);
        private static readonly Regex StateDescription = new(@"^\s*(?<id>[\w.\-]+)\s*:\s*(?<label>.*?)\s*$", RegexOptions.Compiled);
        private static readonly Regex StateTransition = new(
            @"^\s*(?<a>\[\*\]|[\w.\-]+?)\s*-->\s*(?<b>\[\*\]|[\w.\-]+)\s*(?::\s*(?<label>.*?))?\s*$", RegexOptions.Compiled);
        private static readonly Regex StateSkip = new(@"^(direction|classDef|class|style|accTitle|accDescr|title)\b", RegexOptions.Compiled);

        private static void ParseState(string[] lines, DiagramBlock block, GraphBuilder builder)
        {
            var inNote = false;
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (IsSkippable(trimmed)) continue;

                if (inNote)
                {
                    if (trimmed.StartsWith("end note", StringComparison.OrdinalIgnoreCase)) inNote = false;
                    continue;
                }
                if (trimmed.StartsWith("note ", StringComparison.OrdinalIgnoreCase))
                {
                    if (!trimmed.Contains(':')) inNote = true;
                    continue;
                }
                if (StateSkip.IsMatch(trimmed) || trimmed is "}" or "--") continue;

                var alias = StateAlias.Match(line);
                if (alias.Success)
                {
                    builder.Declared(alias.Groups["id"].Value, alias.Groups["label"].Value, null, lineNumber);
                    continue;
                }

                var declaration = StateDeclaration.Match(line);
                if (declaration.Success)
                {
                    var id = declaration.Groups["id"].Value;
                    if (declaration.Groups["kind"].Success) builder.Declared(id, id, declaration.Groups["kind"].Value.ToLowerInvariant(), lineNumber);
                    else builder.Seen(id, lineNumber);
                    continue;
                }

                if (!trimmed.Contains("-->", StringComparison.Ordinal))
                {
                    var description = StateDescription.Match(line);
                    if (description.Success && description.Groups["label"].Length > 0)
                    {
                        builder.Declared(description.Groups["id"].Value, description.Groups["label"].Value, null, lineNumber);
                    }
                    continue;
                }

                var transition = StateTransition.Match(line);
                if (!transition.Success) continue;
                var from = transition.Groups["a"].Value == "[*]" ? StateStartId : transition.Groups["a"].Value;
                var to = transition.Groups["b"].Value == "[*]" ? StateEndId : transition.Groups["b"].Value;
                SeenState(builder, from, lineNumber);
                SeenState(builder, to, lineNumber);
                builder.Edge(from, to, "-->", transition.Groups["label"].Value.Trim(), lineNumber);
            }
        }

        private static void SeenState(GraphBuilder builder, string id, int line)
        {
            if (id == StateStartId) builder.Declared(id, "[*]", "start", line);
            else if (id == StateEndId) builder.Declared(id, "[*]", "end", line);
            else builder.Seen(id, line);
        }

        #endregion

        #region ER

        private const string ErEntityPattern = @"(?<{0}>[\w\-]+)(?:\[\s*(?:""(?<{0}q>[^""]*)""|(?<{0}l>[^\]""]*?))\s*\])?";

        private static readonly Regex ErRelation = new(
            "^\\s*" + string.Format(ErEntityPattern, "a") + @"\s*(?<card>[|}o{]{2}(?:--|\.\.)[|}o{]{2})\s*" + string.Format(ErEntityPattern, "b")
            + @"\s*(?::\s*(?<label>.*?))?\s*$", RegexOptions.Compiled);

        private static readonly Regex ErStandalone = new(
            "^\\s*" + string.Format(ErEntityPattern, "a") + @"\s*(?<brace>\{)?\s*$", RegexOptions.Compiled);

        private static readonly Regex ErSkip = new(@"^(direction|classDef|class|style|accTitle|accDescr|title)\b", RegexOptions.Compiled);

        private static void ParseEr(string[] lines, DiagramBlock block, GraphBuilder builder)
        {
            var inBlock = false;
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (IsSkippable(trimmed)) continue;

                if (inBlock)
                {
                    if (trimmed.StartsWith('}')) inBlock = false;
                    continue;
                }
                if (ErSkip.IsMatch(trimmed)) continue;

                var relation = ErRelation.Match(line);
                if (relation.Success)
                {
                    var a = AddErEntity(relation, "a", lineNumber, builder);
                    var b = AddErEntity(relation, "b", lineNumber, builder);
                    var label = relation.Groups["label"].Value.Trim();
                    if (label.Length >= 2 && label[0] == '"' && label[^1] == '"') label = label.Substring(1, label.Length - 2);
                    builder.Edge(a, b, relation.Groups["card"].Value, label, lineNumber);
                    continue;
                }

                var standalone = ErStandalone.Match(line);
                if (standalone.Success)
                {
                    AddErEntity(standalone, "a", lineNumber, builder);
                    if (standalone.Groups["brace"].Success) inBlock = true;
                }
            }
        }

        private static string AddErEntity(Match match, string side, int line, GraphBuilder builder)
        {
            var id = match.Groups[side].Value;
            var label = match.Groups[side + "q"].Success ? match.Groups[side + "q"] : match.Groups[side + "l"];
            if (label.Success && label.Value.Trim().Length > 0) builder.Declared(id, label.Value.Trim(), null, line);
            else builder.Seen(id, line);
            return id;
        }

        #endregion

        #endregion

        #region Compare

        /// <summary>
        /// Compares two versions of one diagram. Null/blank on one side means the diagram was
        /// added or removed (every element is Added / Removed). Different diagram types, or a type
        /// without a graph parser, give a non-structural result with only <see cref="DiagramDiffResult.TextDiff"/>.
        /// </summary>
        public static DiagramDiffResult Compare(string? beforeCode, string? afterCode)
        {
            var beforeEmpty = string.IsNullOrWhiteSpace(beforeCode);
            var afterEmpty = string.IsNullOrWhiteSpace(afterCode);
            var before = ParseGraph(beforeCode);
            var after = ParseGraph(afterCode);
            var textDiff = MarkdownDiffService.ComputeDiff(beforeCode ?? string.Empty, afterCode ?? string.Empty, "Before", "After");
            return CompareGraphsCore(before, after, beforeEmpty, afterEmpty, textDiff);
        }

        /// <summary>
        /// Compares two already-parsed graphs (v1.7: used with label-keyed graphs from
        /// <see cref="PrDiagramDiffService.RekeyByLabel"/>). A graph counts as an absent side when
        /// it is the empty, non-structural graph <see cref="ParseGraph"/> returns for blank code.
        /// <see cref="DiagramDiffResult.TextDiff"/> is null (there is no source text).
        /// <see cref="Compare"/> gives identical node, edge and summary results for the parsed graphs.
        /// </summary>
        public static DiagramDiffResult CompareGraphs(DiagramGraph before, DiagramGraph after)
        {
            if (before == null) throw new ArgumentNullException(nameof(before));
            if (after == null) throw new ArgumentNullException(nameof(after));
            return CompareGraphsCore(before, after, IsAbsentGraph(before), IsAbsentGraph(after), textDiff: null);
        }

        private static bool IsAbsentGraph(DiagramGraph graph) =>
            !graph.IsStructural && graph.Nodes.Count == 0 && graph.Edges.Count == 0
            && string.Equals(graph.DiagramType, "diagram", StringComparison.Ordinal);

        private static DiagramDiffResult CompareGraphsCore(DiagramGraph before, DiagramGraph after, bool beforeEmpty, bool afterEmpty, DiffResult? textDiff)
        {
            var type = !afterEmpty ? after.DiagramType : before.DiagramType;

            var structural = (beforeEmpty || before.IsStructural) && (afterEmpty || after.IsStructural) && !(beforeEmpty && afterEmpty)
                && (beforeEmpty || afterEmpty || string.Equals(before.DiagramType, after.DiagramType, StringComparison.Ordinal));
            if (!structural)
            {
                var empty = new DiagramDiffSummary(0, 0, 0, 0, 0, 0, 0, 0);
                return new DiagramDiffResult(type, false, Array.Empty<NodeDiff>(), Array.Empty<EdgeDiff>(), empty, textDiff);
            }

            var nodes = CompareNodes(before, after);
            var edges = CompareEdges(before, after);
            var summary = new DiagramDiffSummary(
                nodes.Count(n => n.Kind == DiagramChangeKind.Added), nodes.Count(n => n.Kind == DiagramChangeKind.Removed),
                nodes.Count(n => n.Kind == DiagramChangeKind.Modified),
                edges.Count(e => e.Kind == DiagramChangeKind.Added), edges.Count(e => e.Kind == DiagramChangeKind.Removed),
                edges.Count(e => e.Kind == DiagramChangeKind.Modified),
                nodes.Count(n => n.Kind == DiagramChangeKind.Unchanged), edges.Count(e => e.Kind == DiagramChangeKind.Unchanged));
            return new DiagramDiffResult(type, true, nodes, edges, summary, textDiff);
        }

        private static List<NodeDiff> CompareNodes(DiagramGraph before, DiagramGraph after)
        {
            var result = new List<NodeDiff>();
            foreach (var (id, old) in before.Nodes)
            {
                if (!after.Nodes.TryGetValue(id, out var current))
                {
                    result.Add(new NodeDiff(id, DiagramChangeKind.Removed, old, null, null));
                    continue;
                }

                var changes = new List<string>(2);
                if (NormalizeLabel(old.Label) != NormalizeLabel(current.Label)) changes.Add("label");
                if (!string.Equals(old.Shape, current.Shape, StringComparison.Ordinal)) changes.Add("shape");
                result.Add(changes.Count == 0
                    ? new NodeDiff(id, DiagramChangeKind.Unchanged, old, current, null)
                    : new NodeDiff(id, DiagramChangeKind.Modified, old, current, string.Join(", ", changes)));
            }
            foreach (var (id, current) in after.Nodes)
            {
                if (!before.Nodes.ContainsKey(id)) result.Add(new NodeDiff(id, DiagramChangeKind.Added, null, current, null));
            }

            return result
                .OrderBy(n => KindOrder(n.Kind))
                .ThenBy(n => (n.Kind == DiagramChangeKind.Removed ? n.Before : n.After)?.Line ?? 0)
                .ThenBy(n => n.Id, StringComparer.Ordinal)
                .ToList();
        }

        private static List<EdgeDiff> CompareEdges(DiagramGraph before, DiagramGraph after)
        {
            var afterByKey = new Dictionary<string, DiagramGraphEdge>(StringComparer.Ordinal);
            foreach (var edge in after.Edges) afterByKey[edge.Key] = edge;
            var beforeKeys = new HashSet<string>(StringComparer.Ordinal);

            var result = new List<EdgeDiff>();
            foreach (var old in before.Edges)
            {
                beforeKeys.Add(old.Key);
                if (!afterByKey.TryGetValue(old.Key, out var current))
                {
                    // Also when its endpoints were removed
                    result.Add(new EdgeDiff(old.From, old.To, old.Occurrence, DiagramChangeKind.Removed, old, null, null));
                    continue;
                }

                var changes = new List<string>(2);
                if (!string.Equals(old.Style, current.Style, StringComparison.Ordinal)) changes.Add("style");
                if (NormalizeLabel(old.Label) != NormalizeLabel(current.Label)) changes.Add("label");
                result.Add(changes.Count == 0
                    ? new EdgeDiff(old.From, old.To, old.Occurrence, DiagramChangeKind.Unchanged, old, current, null)
                    : new EdgeDiff(old.From, old.To, old.Occurrence, DiagramChangeKind.Modified, old, current, string.Join(", ", changes)));
            }
            foreach (var current in after.Edges)
            {
                if (!beforeKeys.Contains(current.Key))
                {
                    result.Add(new EdgeDiff(current.From, current.To, current.Occurrence, DiagramChangeKind.Added, null, current, null));
                }
            }

            return result
                .OrderBy(e => KindOrder(e.Kind))
                .ThenBy(e => (e.Kind == DiagramChangeKind.Removed ? e.Before : e.After)?.Line ?? 0)
                .ThenBy(e => e.From, StringComparer.Ordinal)
                .ThenBy(e => e.To, StringComparer.Ordinal)
                .ThenBy(e => e.Occurrence)
                .ToList();
        }

        /// <summary>Removed, Modified, Added, Unchanged.</summary>
        private static int KindOrder(DiagramChangeKind kind) => kind switch
        {
            DiagramChangeKind.Removed => 0,
            DiagramChangeKind.Modified => 1,
            DiagramChangeKind.Added => 2,
            _ => 3
        };

        /// <summary>Whitespace runs collapse to one space, <c>#quot;</c> reads as <c>"</c>; null reads as empty.</summary>
        internal static string NormalizeLabel(string? label)
        {
            if (string.IsNullOrEmpty(label)) return string.Empty;
            var text = label.Replace("#quot;", "\"", StringComparison.Ordinal);
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        #endregion

        #region Pairing

        /// <summary>
        /// Pairs the diagrams of two document versions by index. Extra diagrams on either side get
        /// a null partner. Titles come from the nearest preceding Markdown heading (after side
        /// first), else "Diagram N".
        /// </summary>
        public static IReadOnlyList<DiagramPair> PairDiagrams(string? beforeDocument, string? afterDocument, bool isMarkdown)
        {
            var before = ExtractDiagrams(beforeDocument, isMarkdown);
            var after = ExtractDiagrams(afterDocument, isMarkdown);
            var count = System.Math.Max(before.Count, after.Count);

            var pairs = new List<DiagramPair>(count);
            for (var i = 0; i < count; i++)
            {
                var b = i < before.Count ? before[i] : default;
                var a = i < after.Count ? after[i] : default;
                var title = a.Title ?? b.Title ?? $"Diagram {i + 1}";
                pairs.Add(new DiagramPair(i, i < before.Count ? b.Code : null, i < after.Count ? a.Code : null, title));
            }
            return pairs;
        }

        private static readonly Regex AtxHeading = new(@"^ {0,3}#{1,6}[ \t]+(?<text>.*?)(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled);

        private static List<(string Code, string? Title)> ExtractDiagrams(string? document, bool isMarkdown)
        {
            var result = new List<(string Code, string? Title)>();
            if (string.IsNullOrEmpty(document)) return result;

            var lines = MarkdownFenceScanner.SplitLines(document);
            var blocks = MermaidElementLocator.EnumerateBlocks(document, isMarkdown);
            if (blocks.Count == 0) return result;

            // Lines inside any fenced block (mermaid or not) can't be headings
            var inFence = new bool[lines.Length + 2];
            if (isMarkdown)
            {
                foreach (var fence in MarkdownFenceScanner.Scan(lines))
                {
                    var last = fence.CloseLine ?? lines.Length;
                    for (var line = fence.OpenLine; line <= last && line <= lines.Length; line++) inFence[line] = true;
                }
            }

            foreach (var block in blocks)
            {
                var code = new StringBuilder();
                for (var line = block.ContentStartLine; line <= block.ContentEndLine && line <= lines.Length; line++)
                {
                    if (line > block.ContentStartLine) code.Append('\n');
                    code.Append(lines[line - 1]);
                }

                string? title = null;
                if (isMarkdown)
                {
                    for (var line = block.FenceLine - 1; line >= 1; line--)
                    {
                        if (inFence[line]) continue;
                        var heading = AtxHeading.Match(lines[line - 1]);
                        if (!heading.Success) continue;
                        var text = heading.Groups["text"].Value.Trim();
                        if (text.Length > 0) { title = text; break; }
                    }
                }
                result.Add((code.ToString(), title));
            }
            return result;
        }

        #endregion

        #region Highlight payload

        /// <summary>
        /// JSON for the page's <c>enterDiagramDiff</c>/<c>updateDiagramDiff</c> highlights:
        /// <c>{"type","structural","before":{"nodes":{id:status},"edges":[{from,to,occ,status}]},"after":{…},"summary":{…}}</c>.
        /// Removed elements appear on the before side, added on the after side, modified on both;
        /// unchanged ones are omitted. Uses the default (HTML-safe) encoder, so <c>&lt;/script&gt;</c>
        /// in an id is escaped and the JSON can be spliced into script.
        /// </summary>
        public static string BuildHighlightPayload(DiagramDiffResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("type", result.DiagramType);
                writer.WriteBoolean("structural", result.IsStructural);
                WriteSide(writer, "before", result, DiagramChangeKind.Removed);
                WriteSide(writer, "after", result, DiagramChangeKind.Added);

                var s = result.Summary;
                writer.WriteStartObject("summary");
                writer.WriteNumber("addedNodes", s.AddedNodes);
                writer.WriteNumber("removedNodes", s.RemovedNodes);
                writer.WriteNumber("modifiedNodes", s.ModifiedNodes);
                writer.WriteNumber("addedEdges", s.AddedEdges);
                writer.WriteNumber("removedEdges", s.RemovedEdges);
                writer.WriteNumber("modifiedEdges", s.ModifiedEdges);
                writer.WriteNumber("unchangedNodes", s.UnchangedNodes);
                writer.WriteNumber("unchangedEdges", s.UnchangedEdges);
                writer.WriteBoolean("hasChanges", s.HasChanges);
                writer.WriteEndObject();

                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WriteSide(Utf8JsonWriter writer, string name, DiagramDiffResult result, DiagramChangeKind sideKind)
        {
            writer.WriteStartObject(name);
            writer.WriteStartObject("nodes");
            foreach (var node in result.Nodes)
            {
                if (node.Kind == sideKind || node.Kind == DiagramChangeKind.Modified) writer.WriteString(node.Id, StatusName(node.Kind));
            }
            writer.WriteEndObject();

            writer.WriteStartArray("edges");
            foreach (var edge in result.Edges)
            {
                if (edge.Kind != sideKind && edge.Kind != DiagramChangeKind.Modified) continue;
                writer.WriteStartObject();
                writer.WriteString("from", edge.From);
                writer.WriteString("to", edge.To);
                writer.WriteNumber("occ", edge.Occurrence);
                writer.WriteString("status", StatusName(edge.Kind));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        /// <summary>"added" / "removed" / "modified" / "unchanged" (the page's <c>mdd-diff-*</c> class suffix).</summary>
        public static string StatusName(DiagramChangeKind kind) => kind switch
        {
            DiagramChangeKind.Added => "added",
            DiagramChangeKind.Removed => "removed",
            DiagramChangeKind.Modified => "modified",
            _ => "unchanged"
        };

        #endregion
    }
}
