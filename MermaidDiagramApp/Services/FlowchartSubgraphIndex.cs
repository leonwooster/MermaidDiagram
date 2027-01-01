using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A flowchart subgraph and its source span: <paramref name="StartLine"/> is the <c>subgraph …</c> line,
    /// <paramref name="EndLine"/> its <c>end</c> (the block's last line when never closed). Ids repeated in one
    /// block get a <c>~2</c>, <c>~3</c> … suffix (as the draw.io export does). <paramref name="Depth"/> is 0 at top level.
    /// </summary>
    internal sealed record FlowSubgraphSpan(string Id, string Title, string? ParentId, int StartLine, int EndLine, int Depth)
    {
        /// <summary>The last <c>direction</c> line directly inside the subgraph; null when none.</summary>
        public string? Direction { get; init; }

        /// <summary>0-based source order.</summary>
        public int Order { get; init; }

        /// <summary>False when the block ends before the subgraph's <c>end</c>.</summary>
        public bool IsClosed { get; init; } = true;
    }

    /// <summary>
    /// Subgraph spans, nesting and node membership of one flowchart block (spec §6.5, C13).
    /// <see cref="Membership"/> follows Mermaid's <c>makeUniq</c> rule: subgraphs claim the nodes their
    /// statements mention when they <b>close</b>, inner before outer and earlier before later, and a node
    /// goes to the first subgraph that claims it; top-level mentions claim nothing.
    /// <see cref="FirstMentionMembership"/> is the draw.io export's historical rule (the innermost subgraph
    /// around a node's first in-subgraph mention), kept so <see cref="DrawioFlowchartStructure"/> output is unchanged.
    /// </summary>
    internal sealed class FlowchartSubgraphIndex
    {
        private static readonly Regex DirectionLine = new(@"^\s*direction\s+(?<dir>TB|TD|BT|LR|RL)\s*;?\s*(?:%%.*)?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

        private readonly Dictionary<string, FlowSubgraphSpan> _byId;

        private FlowchartSubgraphIndex(List<FlowSubgraphSpan> subgraphs, Dictionary<string, string?> membership,
                                       Dictionary<string, string> firstMention, Dictionary<string, List<string>> mentions)
        {
            Subgraphs = subgraphs;
            Membership = membership;
            FirstMentionMembership = firstMention;
            DirectMentions = mentions.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal);
            _byId = subgraphs.ToDictionary(s => s.Id, StringComparer.Ordinal);
        }

        /// <summary>Subgraphs in source order.</summary>
        public IReadOnlyList<FlowSubgraphSpan> Subgraphs { get; }

        /// <summary>Every node id of the block (subgraph ids excluded) → its subgraph id (makeUniq), null at top level.</summary>
        public IReadOnlyDictionary<string, string?> Membership { get; }

        /// <summary>Node id → subgraph id under the draw.io export's first-mention rule (only nodes inside a subgraph).</summary>
        public IReadOnlyDictionary<string, string> FirstMentionMembership { get; }

        /// <summary>Subgraph id → node ids its own statements mention (not its nested subgraphs'), first-seen order.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> DirectMentions { get; }

        public FlowSubgraphSpan? Find(string? id) => id != null && _byId.TryGetValue(id, out var span) ? span : null;

        /// <summary>The makeUniq subgraph of <paramref name="nodeId"/>; null at top level or when unknown.</summary>
        public string? SubgraphOf(string? nodeId) => nodeId != null && Membership.TryGetValue(nodeId, out var id) ? id : null;

        /// <summary>The innermost subgraph whose span strictly contains 1-based <paramref name="line"/> (between its start and end lines); null at top level.</summary>
        public FlowSubgraphSpan? InnermostAt(int line)
        {
            FlowSubgraphSpan? best = null;
            foreach (var span in Subgraphs)
            {
                if (line > span.StartLine && line < span.EndLine + (span.IsClosed ? 0 : 1) && (best == null || span.Depth > best.Depth)) best = span;
            }
            return best;
        }

        /// <summary>The top-level ancestor of <paramref name="id"/> (itself when it has no parent).</summary>
        public FlowSubgraphSpan? Outermost(string? id)
        {
            var span = Find(id);
            var guard = 0;
            while (span?.ParentId != null && guard++ < 1000) span = Find(span.ParentId);
            return span;
        }

        /// <summary>True when <paramref name="id"/> is <paramref name="ancestorId"/> or nested (at any depth) inside it.</summary>
        public bool IsWithin(string? id, string? ancestorId)
        {
            if (id == null || ancestorId == null) return false;
            var span = Find(id);
            var guard = 0;
            while (span != null && guard++ < 1000)
            {
                if (span.Id == ancestorId) return true;
                span = Find(span.ParentId);
            }
            return false;
        }

        /// <summary>
        /// Builds the index of <paramref name="model"/>. Never throws for a parsed model; <paramref name="lines"/>
        /// is the document split with <see cref="MarkdownFenceScanner.SplitLines(string?)"/>.
        /// </summary>
        public static FlowchartSubgraphIndex Build(FlowchartModel model, string[] lines)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            lines ??= Array.Empty<string>();

            var raw = new List<Frame>();
            var stack = new Stack<Frame>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var statementsByLine = model.Statements.GroupBy(s => s.Line).ToDictionary(g => g.Key, g => g.ToList());
            var claimed = new Dictionary<string, string?>(StringComparer.Ordinal);
            var firstMention = new Dictionary<string, string>(StringComparer.Ordinal);
            var mentions = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            void Close(Frame frame, int endLine, bool closed)
            {
                frame.EndLine = endLine;
                frame.Closed = closed;
                foreach (var node in frame.Mentions)
                {
                    if (!claimed.ContainsKey(node)) claimed[node] = frame.Id;
                }
            }

            foreach (var line in model.Lines)
            {
                switch (line.Kind)
                {
                    case FlowchartLineKind.SubgraphStart:
                    {
                        var (id, title) = DrawioFlowchartStructure.ParseSubgraph(line.Text);
                        if (id.Length == 0) id = "subgraph" + (raw.Count + 1);
                        var unique = id;
                        var n = 2;
                        while (!seenIds.Add(unique)) unique = id + "~" + n++;
                        var frame = new Frame(unique, title, stack.Count > 0 ? stack.Peek().Id : null, line.Line, stack.Count, raw.Count);
                        raw.Add(frame);
                        mentions[unique] = frame.Mentions;
                        stack.Push(frame);
                        break;
                    }
                    case FlowchartLineKind.SubgraphEnd:
                        if (stack.Count > 0) Close(stack.Pop(), line.Line, true);
                        break;
                    case FlowchartLineKind.Directive:
                        if (stack.Count > 0)
                        {
                            Match direction;
                            try { direction = DirectionLine.Match(line.Text); }
                            catch (RegexMatchTimeoutException) { direction = Match.Empty; }
                            if (direction.Success) stack.Peek().Direction = DrawioFlowchartStructure.NormalizeDirection(direction.Groups["dir"].Value);
                        }
                        break;
                }

                if (stack.Count > 0 && statementsByLine.TryGetValue(line.Line, out var statements))
                {
                    var top = stack.Peek();
                    foreach (var statement in statements)
                    {
                        foreach (var node in statement.Groups.SelectMany(g => g))
                        {
                            // draw.io rule (unchanged): skip subgraph ids seen so far
                            if (!model.SubgraphIds.Contains(node.Id) && !seenIds.Contains(node.Id) && !firstMention.ContainsKey(node.Id))
                            {
                                firstMention[node.Id] = top.Id;
                            }
                            if (model.SubgraphIds.Contains(node.Id)) continue;
                            if (!top.MentionSet.Contains(node.Id))
                            {
                                top.MentionSet.Add(node.Id);
                                top.Mentions.Add(node.Id);
                            }
                        }
                    }
                }
            }

            var lastLine = System.Math.Min(model.Block.ContentEndLine, lines.Length);
            if (lastLine <= 0) lastLine = model.Lines.Count > 0 ? model.Lines[^1].Line : 0;
            while (stack.Count > 0) Close(stack.Pop(), lastLine, false);

            var membership = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var id in model.NodeIds)
            {
                if (model.SubgraphIds.Contains(id)) continue;
                membership[id] = claimed.TryGetValue(id, out var sub) ? sub : null;
            }

            var spans = raw.Select(f => new FlowSubgraphSpan(f.Id, f.Title, f.ParentId, f.StartLine, f.EndLine, f.Depth)
            {
                Direction = f.Direction,
                Order = f.Order,
                IsClosed = f.Closed
            }).ToList();
            return new FlowchartSubgraphIndex(spans, membership, firstMention, mentions);
        }

        private sealed class Frame
        {
            public Frame(string id, string title, string? parentId, int startLine, int depth, int order)
            {
                Id = id;
                Title = title;
                ParentId = parentId;
                StartLine = startLine;
                Depth = depth;
                Order = order;
            }

            public string Id { get; }
            public string Title { get; }
            public string? ParentId { get; }
            public int StartLine { get; }
            public int Depth { get; }
            public int Order { get; }
            public int EndLine { get; set; }
            public bool Closed { get; set; }
            public string? Direction { get; set; }
            public List<string> Mentions { get; } = new();
            public HashSet<string> MentionSet { get; } = new(StringComparer.Ordinal);
        }
    }
}
