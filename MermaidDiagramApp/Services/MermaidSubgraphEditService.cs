using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Structural hybrid-canvas edits (spec §6.5): move a flowchart node into / out of a subgraph, wrap nodes in a
    /// new subgraph, move a state into / out of a composite, plus the flowchart "add connected node" and "set edge
    /// style" actions. Every change is composed by <see cref="MermaidSourcePatcher"/> into ONE
    /// <see cref="SourceEdit"/>, then re-parsed and <b>verified</b>: if Mermaid's membership rule (C13) would not give
    /// exactly the requested result, with every other node unchanged, the edit is refused. Never throws.
    /// </summary>
    public static class MermaidSubgraphEditService
    {
        public const int MaxNodeIds = 200;
        public const int MaxTitleLength = 200;

        public const string AlreadyThereSummary = "Already there";

        private const RegexOptions Options = RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex TextLink = new(
            @"^(?<open>--|==|-\.)(?<sp1>\s*)(?<text>.+?)(?<sp2>\s*)(?<tail>(?:-{2,}|={2,}|\.+-)(?:>|[ox])?)$", Options, Timeout);

        /// <summary>"Can't move {node} without changing other nodes" (the verify step failed).</summary>
        public static string CantMoveMessage(string node) => $"Can't move {node} without changing other nodes";

        /// <summary>"{node} is linked inside {subgraph}; move that link first." (an edge line can't leave its subgraph).</summary>
        public static string LinkedInsideMessage(string node, string subgraph) => $"{node} is linked inside {subgraph}; move that link first.";

        /// <summary>"Can't move {state} without changing other states" (state composites).</summary>
        public static string CantMoveStateMessage(string state) => $"Can't move {state} without changing other states";

        /// <summary>"{state} has transitions in {scope}; move or delete them first."</summary>
        public static string TransitionsElsewhereMessage(string state, string scope) => $"{state} has transitions in {scope}; move or delete them first.";

        #region Flowchart: move to subgraph

        /// <summary>
        /// Moves node <paramref name="nodeId"/> into subgraph <paramref name="targetSubgraphId"/> (null = top level).
        /// Standalone mentions in other subgraphs are deleted (the first one's shape and label are carried over);
        /// an edge line whose subgraph would still claim the node moves verbatim to the top level after its
        /// outermost <c>end</c>; the node ref (or bare id) is inserted as the target's first body line.
        /// </summary>
        public static CanvasEditResult MoveToSubgraph(string? source, int diagramIndex, string nodeId, string? targetSubgraphId, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepareFlow(source, diagramIndex, isMarkdown, out var flow, out var failure)) return failure!;
                var model = flow.Model;
                var index = flow.Index;
                if (!model.IsNode(nodeId)) return CanvasEditResult.Fail(source, $"Node '{nodeId}' not found");
                if (string.IsNullOrEmpty(targetSubgraphId)) targetSubgraphId = null;
                var target = index.Find(targetSubgraphId);
                if (targetSubgraphId != null && target == null) return CanvasEditResult.Fail(source, $"Subgraph '{targetSubgraphId}' not found");
                if (target != null && !target.IsClosed) return CanvasEditResult.Fail(source, $"Close subgraph {target.Id} with 'end' first");

                if (index.SubgraphOf(nodeId) == target?.Id)
                {
                    return new CanvasEditResult(true, flow.Doc.Source, 0, AlreadyThereSummary, null) { NodeId = nodeId };
                }

                var plan = new MovePlan();
                PlanRemovals(flow, nodeId, target, plan);
                var text = plan.Carried.TryGetValue(nodeId, out var carried) ? carried : null;

                if (target != null)
                {
                    var alreadyMentioned = index.DirectMentions.TryGetValue(target.Id, out var mentions) && mentions.Contains(nodeId, StringComparer.Ordinal);
                    if (!alreadyMentioned || text != null)
                    {
                        plan.Inserts.Add(SourcePatch.After(target.StartLine, MermaidSourcePatcher.IndentFor(flow.Doc.Lines, target.StartLine, true) + (text ?? nodeId)));
                    }
                }
                else
                {
                    var remainsAtTop = plan.MovedLines.Count > 0 || model.Statements.Any(s =>
                        !plan.Actions.ContainsKey(s.Line) && index.InnermostAt(s.Line) == null && s.Groups.Any(g => g.Any(n => n.Id == nodeId)));
                    if (!remainsAtTop || text != null)
                    {
                        var lastTop = index.Subgraphs.Where(s => s.ParentId == null).OrderBy(s => s.EndLine).LastOrDefault();
                        if (lastTop == null) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                        plan.Inserts.Add(SourcePatch.After(lastTop.EndLine, MermaidSourcePatcher.IndentFor(flow.Doc.Lines, lastTop.StartLine, false) + (text ?? nodeId)));
                    }
                }

                var where = target == null ? "the top level" : DisplayName(target);
                return Verify(flow, plan, new Dictionary<string, string?>(StringComparer.Ordinal) { [nodeId] = target?.Id }, null,
                    nodeId, $"Moved {nodeId} to {where}") with { NodeId = nodeId };
            });

        /// <summary>
        /// Wraps <paramref name="nodeIds"/> (1–200 existing nodes) in a new top-level <c>subgraph gN ["title"]</c> …
        /// <c>end</c> block at the end of the diagram body, moving them out of other subgraphs like
        /// <see cref="MoveToSubgraph"/>. <see cref="CanvasEditResult.NodeId"/> is the new subgraph id.
        /// </summary>
        public static CanvasEditResult AddSubgraph(string? source, int diagramIndex, string title, IReadOnlyList<string> nodeIds, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepareFlow(source, diagramIndex, isMarkdown, out var flow, out var failure)) return failure!;
                var text = title?.Trim() ?? string.Empty;
                if (text.Length == 0) return CanvasEditResult.Fail(source, "Enter a subgraph title");
                if (text.IndexOf('\n') >= 0 || text.IndexOf('\r') >= 0) return CanvasEditResult.Fail(source, MermaidLabelEditService.LineBreakMessage);
                if (text.Length > MaxTitleLength) return CanvasEditResult.Fail(source, $"Subgraph titles are limited to {MaxTitleLength} characters");
                if (nodeIds == null || nodeIds.Count == 0) return CanvasEditResult.Fail(source, "Pick at least one node");
                if (nodeIds.Count > MaxNodeIds) return CanvasEditResult.Fail(source, $"A subgraph can take at most {MaxNodeIds} nodes at once");

                var nodes = new List<string>();
                foreach (var id in nodeIds)
                {
                    if (!flow.Model.IsNode(id)) return CanvasEditResult.Fail(source, $"Node '{id}' not found");
                    if (!nodes.Contains(id, StringComparer.Ordinal)) nodes.Add(id);
                }

                var taken = new HashSet<string>(flow.Model.AllIds, StringComparer.OrdinalIgnoreCase);
                foreach (var span in flow.Index.Subgraphs) taken.Add(span.Id);
                var newId = "g1";
                for (var n = 1; taken.Contains(newId = "g" + n); n++) { }

                var plan = new MovePlan();
                foreach (var node in nodes) PlanRemovals(flow, node, null, plan);

                var anchor = flow.Doc.InsertionAnchor;
                var indent = flow.Doc.BodyIndent;
                var unit = MermaidSourcePatcher.Unit(indent);
                plan.Inserts.Add(SourcePatch.After(anchor, indent + "subgraph " + newId + " " + MermaidSourceEditService.EscapeLabel(text, "[", "]", forceQuotes: true)));
                foreach (var node in nodes)
                {
                    plan.Inserts.Add(SourcePatch.After(anchor, indent + unit + (plan.Carried.TryGetValue(node, out var carried) ? carried : node)));
                }
                plan.Inserts.Add(SourcePatch.After(anchor, indent + "end"));

                var expected = nodes.ToDictionary(n => n, n => (string?)newId, StringComparer.Ordinal);
                return Verify(flow, plan, expected, newId, nodes[0], $"Added subgraph {newId} \"{text}\" with {nodes.Count} node{(nodes.Count == 1 ? string.Empty : "s")}")
                    with { NodeId = newId };
            });

        private sealed class FlowContext
        {
            public FlowContext(CanvasDocument doc, FlowchartModel model, FlowchartSubgraphIndex index)
            {
                Doc = doc;
                Model = model;
                Index = index;
            }

            public CanvasDocument Doc { get; }
            public FlowchartModel Model { get; }
            public FlowchartSubgraphIndex Index { get; }
        }

        private enum LineAction { Delete, Move }

        private sealed class MovePlan
        {
            public readonly Dictionary<int, LineAction> Actions = new();
            public readonly Dictionary<string, string> Carried = new(StringComparer.Ordinal);
            /// <summary>Moved edge line → the subgraph it came from.</summary>
            public readonly Dictionary<int, FlowSubgraphSpan> MovedLines = new();
            public readonly List<SourcePatch> Inserts = new();
        }

        private static bool TryPrepareFlow(string? source, int diagramIndex, bool? isMarkdown, out FlowContext flow, out CanvasEditResult? failure)
        {
            flow = null!;
            if (!CanvasDocument.TryPrepare(source, diagramIndex, isMarkdown, out var doc, out failure)) return false;
            var model = FlowchartStatementParser.Parse(doc.Lines, doc.Block);
            if (model == null)
            {
                failure = CanvasEditResult.Fail(source, MermaidCanvasEditService.NotFlowchartMessage);
                return false;
            }
            flow = new FlowContext(doc, model, FlowchartSubgraphIndex.Build(model, doc.Lines));
            return true;
        }

        /// <summary>
        /// Plans the removal of <paramref name="nodeId"/>'s mentions from subgraphs other than <paramref name="target"/>
        /// (null: every subgraph). Standalone lines are deleted; edge lines move to the top level when their subgraph
        /// would claim the node before the target does.
        /// </summary>
        private static void PlanRemovals(FlowContext flow, string nodeId, FlowSubgraphSpan? target, MovePlan plan)
        {
            var model = flow.Model;
            var index = flow.Index;
            foreach (var group in model.Statements.GroupBy(s => s.Line))
            {
                var line = group.Key;
                var onLine = group.ToList();
                var refs = onLine.SelectMany(s => s.Groups.SelectMany(g => g)).Where(n => n.Id == nodeId).ToList();
                if (refs.Count == 0) continue;
                var span = index.InnermostAt(line);
                if (span == null || span.Id == target?.Id) continue;
                if (plan.Actions.ContainsKey(line)) continue;

                var lineText = flow.Doc.Lines[line - 1];
                if (IsStandalone(lineText, onLine, nodeId))
                {
                    plan.Actions[line] = LineAction.Delete;
                    var node = refs[0];
                    if (!plan.Carried.ContainsKey(nodeId) && node.IsDecorated && node.End <= lineText.Length)
                    {
                        plan.Carried[nodeId] = lineText.Substring(node.IdStart, node.End - node.IdStart);
                    }
                    continue;
                }

                if (target != null && CloseKey(span).CompareTo(CloseKey(target)) > 0) continue; // the target claims first
                plan.Actions[line] = LineAction.Move;
                plan.MovedLines[line] = span;
            }
        }

        private static (int, int) CloseKey(FlowSubgraphSpan span) => (span.EndLine, -span.Depth);

        /// <summary>The line holds only one statement, a lone reference to <paramref name="nodeId"/> (± <c>;</c> ± <c>%%</c> comment).</summary>
        private static bool IsStandalone(string lineText, List<FlowStatement> onLine, string nodeId)
        {
            if (onLine.Count != 1) return false;
            var statement = onLine[0];
            if (statement.Groups.Count != 1 || statement.Groups[0].Count != 1 || statement.Groups[0][0].Id != nodeId) return false;
            if (statement.Start > lineText.Length || statement.End > lineText.Length) return false;
            if (lineText.Substring(0, statement.Start).Trim().Length != 0) return false;
            var rest = lineText.Substring(statement.End).Trim();
            if (rest.StartsWith(";", StringComparison.Ordinal)) rest = rest.Substring(1).TrimStart();
            return rest.Length == 0 || rest.StartsWith("%%", StringComparison.Ordinal);
        }

        /// <summary>Builds the patches, applies them, re-parses and checks the memberships; one edit or a refusal.</summary>
        private static CanvasEditResult Verify(FlowContext flow, MovePlan plan, IReadOnlyDictionary<string, string?> expected, string? newSubgraphId,
                                               string subject, string summary)
        {
            var patches = new List<SourcePatch>();
            foreach (var pair in plan.Actions.OrderBy(p => p.Key))
            {
                patches.Add(SourcePatch.Delete(pair.Key));
                if (pair.Value != LineAction.Move) continue;
                var outermost = flow.Index.Outermost(plan.MovedLines[pair.Key].Id)!;
                var indent = MermaidSourcePatcher.IndentFor(flow.Doc.Lines, outermost.StartLine, false);
                patches.Add(SourcePatch.After(outermost.EndLine, indent + flow.Doc.Lines[pair.Key - 1].TrimStart()));
            }
            patches.AddRange(plan.Inserts);

            if (!flow.Doc.TryCompose(patches, out var edit, out var updated, out var error))
            {
                return CanvasEditResult.Fail(flow.Doc.Source, error == MermaidSourcePatcher.ConflictMessage ? CantMoveMessage(subject) : MermaidCanvasEditService.StaleDiagramMessage);
            }
            if (edit == null) return new CanvasEditResult(true, flow.Doc.Source, 0, CanvasDocument.NoChangeSummary, null);

            if (!flow.Doc.TryReload(updated, out var reloaded)) return CanvasEditResult.Fail(flow.Doc.Source, CantMoveMessage(subject));
            var newModel = FlowchartStatementParser.Parse(reloaded.Lines, reloaded.Block);
            if (newModel == null) return CanvasEditResult.Fail(flow.Doc.Source, CantMoveMessage(subject));
            var newIndex = FlowchartSubgraphIndex.Build(newModel, reloaded.Lines);

            // Subgraph tree unchanged (plus the new one at top level)
            var oldTree = flow.Index.Subgraphs.Select(s => (s.Id, s.ParentId)).ToList();
            if (newSubgraphId != null) oldTree.Add((newSubgraphId, null));
            var newTree = newIndex.Subgraphs.Select(s => (s.Id, s.ParentId)).OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
            if (!oldTree.OrderBy(s => s.Id, StringComparer.Ordinal).SequenceEqual(newTree)) return CanvasEditResult.Fail(flow.Doc.Source, CantMoveMessage(subject));

            var changed = new List<string>();
            var ok = true;
            foreach (var pair in newIndex.Membership)
            {
                if (flow.Index.Membership.ContainsKey(pair.Key)) continue;
                // only the requested new nodes may appear
                if (!expected.TryGetValue(pair.Key, out var wanted) || !string.Equals(wanted, pair.Value, StringComparison.Ordinal)) ok = false;
            }
            foreach (var key in expected.Keys)
            {
                if (!newIndex.Membership.ContainsKey(key)) ok = false;
            }
            foreach (var pair in flow.Index.Membership)
            {
                var want = expected.TryGetValue(pair.Key, out var requested) ? requested : pair.Value;
                if (!newIndex.Membership.TryGetValue(pair.Key, out var actual))
                {
                    ok = false;
                    continue;
                }
                if (!string.Equals(actual, want, StringComparison.Ordinal))
                {
                    ok = false;
                    if (!expected.ContainsKey(pair.Key)) changed.Add(pair.Key);
                }
            }
            if (!ok)
            {
                foreach (var moved in plan.MovedLines.OrderBy(p => p.Key))
                {
                    var others = flow.Model.Statements.Where(s => s.Line == moved.Key).SelectMany(s => s.Groups.SelectMany(g => g)).Select(n => n.Id);
                    if (others.Any(changed.Contains)) return CanvasEditResult.Fail(flow.Doc.Source, LinkedInsideMessage(subject, DisplayName(moved.Value)));
                }
                return CanvasEditResult.Fail(flow.Doc.Source, CantMoveMessage(subject));
            }

            var first = edit.StartLine;
            return new CanvasEditResult(true, updated, first, summary, null) { Edit = edit };
        }

        private static string DisplayName(FlowSubgraphSpan span) => string.IsNullOrWhiteSpace(span.Title) ? span.Id : span.Title;

        #endregion

        #region Flowchart: add connected node, edge style

        /// <summary>
        /// Adds a new node (id <c>N1</c>, <c>N2</c>, …) linked from <paramref name="fromId"/> in one line
        /// <c>{from} {arrow}[|edgeLabel|] {new}{shape(label)}</c>, placed inside the subgraph that holds
        /// <paramref name="fromId"/> (before its <c>end</c>) or at the end of the body. <see cref="CanvasEditResult.NodeId"/> is the new id.
        /// </summary>
        public static CanvasEditResult AddConnectedNode(string? source, int diagramIndex, string fromId, string label, CanvasNodeShape shape,
                                                        CanvasEdgeStyle edgeStyle = CanvasEdgeStyle.Arrow, string? edgeLabel = null, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepareFlow(source, diagramIndex, isMarkdown, out var flow, out var failure)) return failure!;
                if (!Enum.IsDefined(shape)) return CanvasEditResult.Fail(source, "Pick a node shape");
                if (!Enum.IsDefined(edgeStyle)) return CanvasEditResult.Fail(source, "Pick an edge style");
                if (fromId != null && flow.Model.SubgraphIds.Contains(fromId)) return CanvasEditResult.Fail(source, "Connect nodes, not subgraphs");
                if (!flow.Model.IsNode(fromId)) return CanvasEditResult.Fail(source, $"Node '{fromId}' not found");

                var text = label?.Trim();
                var error = MermaidSourceEditService.ValidateLabel(text);
                if (error != null) return CanvasEditResult.Fail(source, error);

                var labelPart = string.Empty;
                var edgeText = edgeLabel?.Trim();
                if (!string.IsNullOrEmpty(edgeText))
                {
                    error = MermaidSourceEditService.ValidateLabel(edgeText);
                    if (error != null) return CanvasEditResult.Fail(source, error);
                    if (edgeText.Contains('|')) return CanvasEditResult.Fail(source, MermaidLabelEditService.PipeInLabelMessage);
                    labelPart = "|" + (MermaidSourceEditService.NeedsQuoting(edgeText) ? "\"" + MermaidLabelEditService.EncodeQuotes(edgeText) + "\"" : edgeText) + "|";
                }

                var newId = MermaidCanvasEditService.GenerateNodeId(flow.Model.AllIds);
                var (open, close) = MermaidCanvasEditService.GetDelimiters(shape);
                var body = fromId + " " + MermaidCanvasEditService.GetArrow(edgeStyle) + labelPart + " " + newId + MermaidSourceEditService.EscapeLabel(text!, open, close);

                var container = flow.Index.Find(flow.Index.SubgraphOf(fromId));
                var plan = new MovePlan();
                string? placedIn = null;
                if (container != null && container.IsClosed)
                {
                    plan.Inserts.Add(SourcePatch.Before(container.EndLine, MermaidSourcePatcher.IndentFor(flow.Doc.Lines, container.StartLine, true) + body));
                    placedIn = container.Id;
                }
                else
                {
                    plan.Inserts.Add(SourcePatch.After(flow.Doc.InsertionAnchor, flow.Doc.BodyIndent + body));
                }

                // the new node must land next to the source node, every other node stays where it is
                var expected = new Dictionary<string, string?>(StringComparer.Ordinal) { [newId] = placedIn };
                return Verify(flow, plan, expected, null, fromId!, $"Added node {newId} \"{text}\" after {fromId}") with { NodeId = newId };
            });

        /// <summary>
        /// Rewrites the arrow of edge <paramref name="fromId"/> → <paramref name="toId"/> (occurrence
        /// <paramref name="occurrence"/>) to <paramref name="style"/>, keeping its label and a <c>&lt;</c> start head.
        /// The whole link token changes, so every edge of a chained <c>A &amp; B --> C</c> link changes with it.
        /// </summary>
        public static CanvasEditResult SetEdgeStyle(string? source, int diagramIndex, string fromId, string toId, int occurrence, CanvasEdgeStyle style, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!TryPrepareFlow(source, diagramIndex, isMarkdown, out var flow, out var failure)) return failure!;
                if (!Enum.IsDefined(style)) return CanvasEditResult.Fail(source, "Pick an edge style");
                var edge = flow.Model.Edges.FirstOrDefault(e => e.From == fromId && e.To == toId && e.Occurrence == occurrence);
                if (edge == null) return CanvasEditResult.Fail(source, $"Edge {fromId} → {toId} not found");

                var statement = flow.Model.Statements[edge.StatementIndex];
                var link = statement.Links[edge.LinkIndex];
                var lineText = flow.Doc.Lines[statement.Line - 1];
                if (link.End > lineText.Length || string.CompareOrdinal(lineText, link.Start, link.Text, 0, link.Text.Length) != 0)
                {
                    return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                }

                var styleName = MermaidCanvasEditService.GetEdgeStyleName(style);
                if (link.Style == style) return new CanvasEditResult(true, flow.Doc.Source, 0, $"Already {styleName}", null) { NodeId = fromId };

                var arrow = (link.Bidirectional ? "<" : string.Empty) + MermaidCanvasEditService.GetArrow(style);
                string newText;
                var pipe = link.Text.IndexOf('|');
                var textLink = pipe < 0 && link.Label != null ? MermaidLabelEditService.SafeMatch(TextLink, link.Text) : Match.Empty;
                if (pipe >= 0)
                {
                    var arrowEnd = pipe;
                    while (arrowEnd > 0 && char.IsWhiteSpace(link.Text[arrowEnd - 1])) arrowEnd--;
                    newText = arrow + link.Text.Substring(arrowEnd);
                }
                else if (textLink.Success)
                {
                    var (open, tail) = style switch
                    {
                        CanvasEdgeStyle.Dotted => ("-.", ".->"),
                        CanvasEdgeStyle.Thick => ("==", "==>"),
                        _ => ("--", "-->")
                    };
                    newText = open + textLink.Groups["sp1"].Value + textLink.Groups["text"].Value + textLink.Groups["sp2"].Value + tail;
                }
                else
                {
                    newText = arrow;
                }

                var doc = flow.Doc;
                return doc.Finish(new[] { SourcePatch.Span(statement.Line, link.Start, link.Text.Length, newText) }, $"Changed {fromId} → {toId} to {styleName}") with { NodeId = fromId };
            });

        #endregion

        #region State: move to composite

        /// <summary>
        /// Moves state <paramref name="stateId"/> into composite <paramref name="compositeId"/> (null = top level). Only
        /// standalone declaration lines (<c>state X</c>, <c>state "L" as X</c>, <c>X : desc</c>, <c>X</c>) move; a
        /// transition that references the state from another scope refuses the move. Verified by re-parsing.
        /// </summary>
        public static CanvasEditResult MoveToComposite(string? source, int diagramIndex, string stateId, string? compositeId, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (!CanvasDocument.TryPrepare(source, diagramIndex, isMarkdown, out var doc, out var failure)) return failure!;
                var model = StateStatementParser.Parse(doc.Lines, doc.Block);
                if (model == null) return CanvasEditResult.Fail(source, MermaidStateCanvasEditService.NotStateMessage);
                var node = model.Find(stateId);
                if (node == null) return CanvasEditResult.Fail(source, $"State '{stateId}' not found");
                if (node.IsPseudo) return CanvasEditResult.Fail(source, "Start and end states can't be moved");
                if (node.Kind == StateNodeKind.Composite) return CanvasEditResult.Fail(source, "Composite states can't be moved here. Edit the source.");
                if (string.IsNullOrEmpty(compositeId)) compositeId = null;

                StateNode? target = null;
                if (compositeId != null)
                {
                    target = model.Find(compositeId);
                    if (target == null || target.Kind != StateNodeKind.Composite) return CanvasEditResult.Fail(source, $"Composite state '{compositeId}' not found");
                    if (target.BlockStartLine <= 0 || target.BlockEndLine <= target.BlockStartLine) return CanvasEditResult.Fail(source, $"Composite state {compositeId} has no open block to move into");
                }
                if (node.ParentId == compositeId) return new CanvasEditResult(true, doc.Source, 0, AlreadyThereSummary, null) { NodeId = stateId };

                var elsewhere = model.Transitions.FirstOrDefault(t => (t.From == node.Id || t.To == node.Id) && t.ParentId != compositeId);
                if (elsewhere != null) return CanvasEditResult.Fail(source, TransitionsElsewhereMessage(node.Id, elsewhere.ParentId ?? "the top level"));

                var declaration = new Regex(
                    @"^\s*(?:state\s+(?:""[^""]*""\s+as\s+)?" + Regex.Escape(node.Id) + @"(?:\s+as\s+""[^""]*"")?|" + Regex.Escape(node.Id) + @")(?![\w.-])(?::::[\w-]+)?\s*(?::(?!:).*|<<\w+>>)?\s*$",
                    Options, Timeout);
                var composites = model.States.Where(s => s.Kind == StateNodeKind.Composite && s.BlockStartLine > 0 && s.BlockEndLine > s.BlockStartLine).ToList();
                string? ScopeAt(int line) => composites.Where(c => line > c.BlockStartLine && line < c.BlockEndLine)
                    .OrderByDescending(c => c.BlockStartLine).FirstOrDefault()?.Id;

                var patches = new List<SourcePatch>();
                var moved = new List<string>();
                foreach (var line in MermaidLabelEditService.StateBodyLines(doc, model))
                {
                    var text = doc.Lines[line - 1];
                    if (!MermaidLabelEditService.SafeMatch(declaration, text).Success) continue;
                    if (ScopeAt(line) == compositeId) continue;
                    patches.Add(SourcePatch.Delete(line));
                    moved.Add(text.Trim());
                }
                if (moved.Count == 0) moved.Add(node.Id);

                int anchor;
                string indent;
                if (target != null)
                {
                    anchor = target.BlockStartLine;
                    indent = MermaidSourcePatcher.IndentFor(doc.Lines, anchor, true);
                }
                else
                {
                    var outer = model.Find(node.ParentId);
                    var guard = 0;
                    while (outer?.ParentId != null && guard++ < 100) outer = model.Find(outer.ParentId);
                    if (outer == null || outer.BlockEndLine <= 0) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                    anchor = outer.BlockEndLine;
                    indent = MermaidSourcePatcher.IndentFor(doc.Lines, outer.BlockStartLine, false);
                }
                foreach (var text in moved) patches.Add(SourcePatch.After(anchor, indent + text));

                if (!doc.TryCompose(patches, out var edit, out var updated, out var error) || edit == null)
                {
                    return CanvasEditResult.Fail(source, error == MermaidSourcePatcher.ConflictMessage ? CantMoveStateMessage(node.Id) : MermaidCanvasEditService.StaleDiagramMessage);
                }

                if (!doc.TryReload(updated, out var reloaded)) return CanvasEditResult.Fail(source, CantMoveStateMessage(node.Id));
                var newModel = StateStatementParser.Parse(reloaded.Lines, reloaded.Block);
                if (newModel == null || newModel.States.Count != model.States.Count) return CanvasEditResult.Fail(source, CantMoveStateMessage(node.Id));
                foreach (var state in model.States)
                {
                    var after = newModel.Find(state.Id);
                    var want = state.Id == node.Id ? compositeId : state.ParentId;
                    if (after == null || after.ParentId != want || after.Kind != state.Kind) return CanvasEditResult.Fail(source, CantMoveStateMessage(node.Id));
                }

                var where = compositeId ?? "the top level";
                return new CanvasEditResult(true, updated, edit.StartLine, $"Moved {node.Id} to {where}", null) { Edit = edit, NodeId = node.Id };
            });

        #endregion
    }
}
