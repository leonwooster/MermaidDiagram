using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>What an inline label edit targets (page <c>target.kind</c>).</summary>
    public enum CanvasLabelTargetKind { Node, Edge, Subgraph, State, Entity, Class, Message }

    /// <summary>
    /// The element whose label an inline edit changes. <paramref name="Id"/> names nodes, subgraphs, states,
    /// ER entities and classes; <paramref name="From"/>/<paramref name="To"/>/<paramref name="Occurrence"/>
    /// (0-based among edges with the same ends) name an edge (flowchart link, state transition, ER or class
    /// relationship); <paramref name="Index"/> is a sequence message index (0-based document order).
    /// </summary>
    public sealed record CanvasLabelTarget(CanvasLabelTargetKind Kind, string? Id = null, string? From = null, string? To = null,
                                           int Occurrence = 0, int Index = -1)
    {
        public static CanvasLabelTarget ForNode(string id) => new(CanvasLabelTargetKind.Node, id);

        public static CanvasLabelTarget ForSubgraph(string id) => new(CanvasLabelTargetKind.Subgraph, id);

        public static CanvasLabelTarget ForState(string id) => new(CanvasLabelTargetKind.State, id);

        public static CanvasLabelTarget ForEntity(string id) => new(CanvasLabelTargetKind.Entity, id);

        public static CanvasLabelTarget ForClass(string id) => new(CanvasLabelTargetKind.Class, id);

        public static CanvasLabelTarget ForEdge(string from, string to, int occurrence = 0) => new(CanvasLabelTargetKind.Edge, null, from, to, occurrence);

        public static CanvasLabelTarget ForMessage(int index) => new(CanvasLabelTargetKind.Message, Index: index);

        /// <summary>Page kind names: node, edge, subgraph, state, entity, class, message (case-insensitive).</summary>
        public static bool TryParseKind(string? value, out CanvasLabelTargetKind kind)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "node": kind = CanvasLabelTargetKind.Node; return true;
                case "edge": kind = CanvasLabelTargetKind.Edge; return true;
                case "subgraph": kind = CanvasLabelTargetKind.Subgraph; return true;
                case "state": kind = CanvasLabelTargetKind.State; return true;
                case "entity": kind = CanvasLabelTargetKind.Entity; return true;
                case "class": kind = CanvasLabelTargetKind.Class; return true;
                case "message": kind = CanvasLabelTargetKind.Message; return true;
                default: kind = CanvasLabelTargetKind.Node; return false;
            }
        }
    }

    /// <summary>
    /// Inline label editing for the hybrid canvas (spec §6.4): flowchart node / edge / subgraph title, state
    /// (alias, description or a new <c>state "Label" as Id</c>) and transition, ER entity alias and relationship,
    /// class label and relationship; sequence messages delegate to
    /// <see cref="MermaidExtendedCanvasEditService.EditSequenceMessageLabel"/>. Only the label columns change
    /// (ids, shapes, <c>:::class</c>, comments and indentation are kept) and every result is ONE
    /// <see cref="SourceEdit"/> composed by <see cref="MermaidSourcePatcher"/>. Never throws.
    /// </summary>
    public static class MermaidLabelEditService
    {
        public const int MaxLabelLength = MermaidSourceEditService.MaxLabelLength;
        public const string PipeInLabelMessage = "Edge labels can't contain |";
        public const string EnterLabelMessage = "Enter a label";
        public const string LineBreakMessage = "Use <br/> for line breaks";

        private const RegexOptions Options = RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

        private const string StateIdPattern = @"[\w.]+(?:-[\w.]+)*";

        private static readonly Regex TextLink = new(
            @"^(?<open>--|==|-\.)(?<sp1>\s*)(?<text>.+?)(?<sp2>\s*)(?<tail>(?:-{2,}|={2,}|\.+-)(?:>|[ox])?)$", Options, Timeout);

        private static readonly Regex SubgraphBracket = new(
            @"^(?<lead>\s*subgraph\s+)(?<id>[^\s\[""]+)\s*(?<shape>\[\s*(?:""(?<qt>[^""]*)""|(?<t>[^\]]*))\s*\])", Options, Timeout);

        private static readonly Regex SubgraphPlain = new(
            @"^(?<lead>\s*subgraph\s+)(?:""(?<qt>[^""]*)""|(?<t>[^%;]*?))\s*;?\s*(?:%%.*)?$", Options, Timeout);

        private static readonly Regex AttributeLabel = new(@"\blabel\s*:\s*(?:""(?<qv>[^""]*)""|(?<v>[^,}]*))", Options | RegexOptions.IgnoreCase, Timeout);

        private static readonly Regex TransitionHead = new(
            @"^(?<head>\s*(?:\[\*\]|" + StateIdPattern + @")(?::::[\w-]+)?\s*-->\s*(?:\[\*\]|" + StateIdPattern + @")(?::::[\w-]+)?)(?<rest>.*)$", Options, Timeout);

        private static readonly Regex TransitionLabel = new(@"^\s*:\s*(?<label>.*?)\s*$", Options, Timeout);

        private static readonly Regex SimpleErLabel = new(@"^[A-Za-z0-9_-]+$", Options, Timeout);

        /// <summary>
        /// Renames the label of <paramref name="target"/> in diagram <paramref name="diagramIndex"/>. The label is
        /// trimmed, at most 500 characters and single-line; an empty label removes an edge label (ER relationships
        /// get <c>""</c>, which Mermaid requires) and is refused for other elements.
        /// </summary>
        public static CanvasEditResult RenameLabel(string? source, int diagramIndex, CanvasLabelTarget target, string label, bool? isMarkdown = null) =>
            CanvasDocument.Guard(source, () =>
            {
                if (target == null) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                var raw = label ?? string.Empty;
                if (raw.IndexOf('\n') >= 0 || raw.IndexOf('\r') >= 0) return CanvasEditResult.Fail(source, LineBreakMessage);
                var text = raw.Trim();
                if (text.Length > MaxLabelLength) return CanvasEditResult.Fail(source, $"Labels are limited to {MaxLabelLength} characters");
                var removal = text.Length == 0;
                if (removal && target.Kind is not (CanvasLabelTargetKind.Edge or CanvasLabelTargetKind.Message))
                {
                    return CanvasEditResult.Fail(source, EnterLabelMessage);
                }

                if (target.Kind == CanvasLabelTargetKind.Message)
                {
                    return MermaidExtendedCanvasEditService.EditSequenceMessageLabel(source, diagramIndex, target.Index, text, isMarkdown);
                }

                if (!CanvasDocument.TryPrepare(source, diagramIndex, isMarkdown, out var doc, out var failure)) return failure!;
                var type = doc.Block.Type;
                switch (target.Kind)
                {
                    case CanvasLabelTargetKind.Node when type == "flowchart":
                        return RenameFlowNode(doc, target.Id, text);
                    case CanvasLabelTargetKind.Subgraph when type == "flowchart":
                        return RenameSubgraph(doc, target.Id, text);
                    case CanvasLabelTargetKind.State when type == "state":
                        return RenameState(doc, target.Id, text);
                    case CanvasLabelTargetKind.Entity when type == "er":
                        return RenameEntity(doc, target.Id, text);
                    case CanvasLabelTargetKind.Class when type == "class":
                        return RenameClass(doc, target.Id, text);
                    case CanvasLabelTargetKind.Edge:
                        return type switch
                        {
                            "flowchart" => RenameFlowEdge(doc, target, text),
                            "state" => RenameTransition(doc, target, text),
                            "er" => RenameErRelationship(doc, target, text),
                            "class" => RenameClassRelationship(doc, target, text),
                            _ => CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage)
                        };
                    default:
                        return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                }
            });

        #region Flowchart

        private static CanvasEditResult RenameFlowNode(CanvasDocument doc, string? id, string label)
        {
            var model = FlowchartStatementParser.Parse(doc.Lines, doc.Block);
            if (model == null) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.NotFlowchartMessage);
            if (id != null && model.SubgraphIds.Contains(id)) return RenameSubgraph(doc, id, label);
            if (!model.IsNode(id)) return CanvasEditResult.Fail(doc.Source, $"Node '{id}' not found");

            var summary = $"Renamed {id} to \"{label}\"";
            var refs = model.Statements.SelectMany(s => s.Groups.SelectMany(g => g).Select(n => (Statement: s, Node: n)))
                .Where(p => p.Node.Id == id).ToList();
            if (refs.Count == 0) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);

            if (model.Declarations.TryGetValue(id!, out var declaration))
            {
                var owner = refs.First(p => ReferenceEquals(p.Node, declaration));
                var lineText = doc.Lines[owner.Statement.Line - 1];
                if (declaration.ShapeOpen == null || declaration.ShapeClose == null || declaration.ShapeStart < 0 || declaration.ShapeEnd > lineText.Length)
                {
                    return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
                }
                var shape = MermaidSourceEditService.EscapeLabel(label, declaration.ShapeOpen, declaration.ShapeClose, declaration.Quoted);
                return doc.Finish(new[] { SourcePatch.Span(owner.Statement.Line, declaration.ShapeStart, declaration.ShapeEnd - declaration.ShapeStart, shape) }, summary)
                    with { NodeId = id };
            }

            var attributed = refs.FirstOrDefault(p => p.Node.Attributes != null);
            if (attributed.Node != null)
            {
                var lineText = doc.Lines[attributed.Statement.Line - 1];
                var attrStart = attributed.Node.IdStart + attributed.Node.Id.Length;
                var attributes = attributed.Node.Attributes!;
                if (attrStart + attributes.Length > lineText.Length || string.CompareOrdinal(lineText, attrStart, attributes, 0, attributes.Length) != 0)
                {
                    return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
                }
                var quoted = "\"" + EncodeQuotes(label) + "\"";
                var match = SafeMatch(AttributeLabel, attributes);
                if (match.Success)
                {
                    var group = match.Groups["qv"].Success ? match.Groups["qv"] : match.Groups["v"];
                    var start = match.Groups["qv"].Success ? group.Index - 1 : group.Index;
                    var length = match.Groups["qv"].Success ? group.Length + 2 : group.Length;
                    // keep the spacing before a bare value's following comma / brace
                    if (!match.Groups["qv"].Success)
                    {
                        var trimmed = group.Value.TrimEnd();
                        length = trimmed.Length;
                    }
                    return doc.Finish(new[] { SourcePatch.Span(attributed.Statement.Line, attrStart + start, length, quoted) }, summary) with { NodeId = id };
                }
                // "A@{ shape: cyl }" → "A@{ label: "…", shape: cyl }"
                var inner = 2;
                while (inner < attributes.Length && attributes[inner] == ' ') inner++;
                var insert = inner < attributes.Length && attributes[inner] == '}' ? "label: " + quoted + " " : "label: " + quoted + ", ";
                return doc.Finish(new[] { SourcePatch.Span(attributed.Statement.Line, attrStart + inner, 0, insert) }, summary) with { NodeId = id };
            }

            // Bare node: give its first mention the default shape
            var first = refs[0];
            var firstLine = doc.Lines[first.Statement.Line - 1];
            var idEnd = first.Node.IdStart + first.Node.Id.Length;
            if (idEnd > firstLine.Length) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            return doc.Finish(new[] { SourcePatch.Span(first.Statement.Line, idEnd, 0, MermaidSourceEditService.EscapeLabel(label, "[", "]")) }, summary)
                with { NodeId = id };
        }

        private static CanvasEditResult RenameFlowEdge(CanvasDocument doc, CanvasLabelTarget target, string label)
        {
            var model = FlowchartStatementParser.Parse(doc.Lines, doc.Block);
            if (model == null) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.NotFlowchartMessage);
            var edge = model.Edges.FirstOrDefault(e => e.From == target.From && e.To == target.To && e.Occurrence == target.Occurrence);
            if (edge == null) return CanvasEditResult.Fail(doc.Source, $"Edge {target.From} → {target.To} not found");

            var statement = model.Statements[edge.StatementIndex];
            var link = statement.Links[edge.LinkIndex];
            var lineNumber = statement.Line;
            var lineText = doc.Lines[lineNumber - 1];
            if (link.End > lineText.Length || string.CompareOrdinal(lineText, link.Start, link.Text, 0, link.Text.Length) != 0)
            {
                return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            }

            var removal = label.Length == 0;
            var summary = removal ? $"Removed the label of {edge.From} → {edge.To}" : $"Labeled {edge.From} → {edge.To} \"{label}\"";
            var pipe = link.Text.IndexOf('|');
            if (pipe >= 0)
            {
                var closePipe = link.Text.LastIndexOf('|');
                if (removal)
                {
                    var arrowEnd = pipe;
                    while (arrowEnd > 0 && char.IsWhiteSpace(link.Text[arrowEnd - 1])) arrowEnd--;
                    return doc.Finish(new[] { SourcePatch.Span(lineNumber, link.Start + arrowEnd, link.Text.Length - arrowEnd, string.Empty) }, summary) with { NodeId = edge.From };
                }
                if (label.Contains('|')) return CanvasEditResult.Fail(doc.Source, PipeInLabelMessage);
                if (closePipe <= pipe) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
                return doc.Finish(new[] { SourcePatch.Span(lineNumber, link.Start + pipe + 1, closePipe - pipe - 1, PipeLabel(label)) }, summary) with { NodeId = edge.From };
            }

            var textLink = link.Label != null ? SafeMatch(TextLink, link.Text) : Match.Empty;
            if (textLink.Success)
            {
                if (removal)
                {
                    var open = textLink.Groups["open"].Value;
                    var tail = textLink.Groups["tail"].Value;
                    var arrow = open == "-." ? "-" + tail : tail;
                    return doc.Finish(new[] { SourcePatch.Span(lineNumber, link.Start, link.Text.Length, arrow) }, summary) with { NodeId = edge.From };
                }
                var group = textLink.Groups["text"];
                var needsQuotes = MermaidSourceEditService.NeedsQuoting(label) || label.IndexOfAny(new[] { '-', '=', '.', '~', '|' }) >= 0;
                var value = needsQuotes ? "\"" + EncodeQuotes(label) + "\"" : label;
                return doc.Finish(new[] { SourcePatch.Span(lineNumber, link.Start + group.Index, group.Length, value) }, summary) with { NodeId = edge.From };
            }

            if (removal) return new CanvasEditResult(true, doc.Source, 0, "The edge has no label", null) { NodeId = edge.From };
            if (label.Contains('|')) return CanvasEditResult.Fail(doc.Source, PipeInLabelMessage);
            return doc.Finish(new[] { SourcePatch.Span(lineNumber, link.End, 0, "|" + PipeLabel(label) + "|") }, summary) with { NodeId = edge.From };
        }

        private static CanvasEditResult RenameSubgraph(CanvasDocument doc, string? id, string label)
        {
            var model = FlowchartStatementParser.Parse(doc.Lines, doc.Block);
            if (model == null) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.NotFlowchartMessage);
            var index = FlowchartSubgraphIndex.Build(model, doc.Lines);
            var span = index.Find(id);
            if (span == null) return CanvasEditResult.Fail(doc.Source, $"Subgraph '{id}' not found");

            var lineNumber = span.StartLine;
            var lineText = doc.Lines[lineNumber - 1];
            var summary = $"Renamed subgraph {span.Id} to \"{label}\"";

            var bracket = SafeMatch(SubgraphBracket, lineText);
            if (bracket.Success)
            {
                var shape = bracket.Groups["shape"];
                var replacement = MermaidSourceEditService.EscapeLabel(label, "[", "]", bracket.Groups["qt"].Success);
                return doc.Finish(new[] { SourcePatch.Span(lineNumber, shape.Index, shape.Length, replacement) }, summary) with { NodeId = span.Id };
            }

            var plain = SafeMatch(SubgraphPlain, lineText);
            if (!plain.Success) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            if (plain.Groups["qt"].Success)
            {
                var group = plain.Groups["qt"];
                return doc.Finish(new[] { SourcePatch.Span(lineNumber, group.Index, group.Length, EncodeQuotes(label)) }, summary) with { NodeId = span.Id };
            }

            var title = plain.Groups["t"];
            if (title.Length == 0) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            if (!title.Value.Any(char.IsWhiteSpace))
            {
                // "subgraph X" → "subgraph X [Label]" keeps the id
                return doc.Finish(new[] { SourcePatch.Span(lineNumber, title.Index + title.Length, 0, " " + MermaidSourceEditService.EscapeLabel(label, "[", "]")) }, summary)
                    with { NodeId = span.Id };
            }
            var value = MermaidSourceEditService.NeedsQuoting(label) ? "\"" + EncodeQuotes(label) + "\"" : label;
            return doc.Finish(new[] { SourcePatch.Span(lineNumber, title.Index, title.Length, value) }, summary) with { NodeId = span.Id };
        }

        private static string PipeLabel(string label) =>
            MermaidSourceEditService.NeedsQuoting(label) ? "\"" + EncodeQuotes(label) + "\"" : label;

        #endregion

        #region State

        private static CanvasEditResult RenameState(CanvasDocument doc, string? id, string label)
        {
            var model = StateStatementParser.Parse(doc.Lines, doc.Block);
            var node = model?.Find(id);
            if (model == null || node == null) return CanvasEditResult.Fail(doc.Source, $"State '{id}' not found");
            if (node.IsPseudo) return CanvasEditResult.Fail(doc.Source, "Start and end states have no label");

            var summary = $"Renamed {node.Id} to \"{label}\"";
            var escaped = Regex.Escape(node.Id);
            var aliasBefore = new Regex(@"^\s*state\s+""(?<label>[^""]*)""\s+as\s+" + escaped + @"(?![\w.-])", Options, Timeout);
            var aliasAfter = new Regex(@"^\s*state\s+" + escaped + @"\s+as\s+""(?<label>[^""]*)""", Options, Timeout);
            var description = new Regex(@"^\s*" + escaped + @"(?::::[\w-]+)?\s*:(?!:)\s*(?<label>.*?)\s*$", Options, Timeout);

            var lines = StateBodyLines(doc, model).ToList();
            foreach (var line in lines)
            {
                var text = doc.Lines[line - 1];
                var match = SafeMatch(aliasBefore, text);
                if (!match.Success) match = SafeMatch(aliasAfter, text);
                if (!match.Success) continue;
                var group = match.Groups["label"];
                return doc.Finish(new[] { SourcePatch.Span(line, group.Index, group.Length, EncodeQuotes(label)) }, summary) with { NodeId = node.Id };
            }
            foreach (var line in lines)
            {
                var text = doc.Lines[line - 1];
                if (SafeMatch(TransitionHead, text).Success && text.Contains("-->", StringComparison.Ordinal)) continue;
                var match = SafeMatch(description, text);
                if (!match.Success) continue;
                var group = match.Groups["label"];
                return doc.Finish(new[] { SourcePatch.Span(line, group.Index, group.Length, label) }, summary) with { NodeId = node.Id };
            }

            // No label yet: declare it right before its first mention (same scope, so the parent is unchanged)
            var anchor = node.FirstLine;
            if (anchor <= doc.Block.HeaderLine || anchor > doc.LastLine) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            var indent = MermaidSourceEditService.LeadingWhitespace(doc.Lines[anchor - 1]);
            return doc.Finish(new[] { SourcePatch.Before(anchor, indent + "state \"" + EncodeQuotes(label) + "\" as " + node.Id) }, summary, anchor) with { NodeId = node.Id };
        }

        private static CanvasEditResult RenameTransition(CanvasDocument doc, CanvasLabelTarget target, string label)
        {
            var model = StateStatementParser.Parse(doc.Lines, doc.Block);
            if (model == null) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            var transition = FindTransition(model, target.From, target.To, target.Occurrence);
            if (transition == null) return CanvasEditResult.Fail(doc.Source, $"Transition {target.From} → {target.To} not found");

            var lineText = doc.Lines[transition.Line - 1];
            var head = SafeMatch(TransitionHead, lineText);
            if (!head.Success) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            var rest = head.Groups["rest"];
            var removal = label.Length == 0;
            var summary = removal ? $"Removed the label of {transition.From} → {transition.To}" : $"Labeled {transition.From} → {transition.To} \"{label}\"";
            var existing = SafeMatch(TransitionLabel, rest.Value);

            if (removal)
            {
                if (!existing.Success) return new CanvasEditResult(true, doc.Source, 0, "The transition has no label", null) { NodeId = transition.From };
                return doc.Finish(new[] { SourcePatch.Span(transition.Line, rest.Index, rest.Length, string.Empty) }, summary) with { NodeId = transition.From };
            }
            if (existing.Success)
            {
                var group = existing.Groups["label"];
                return doc.Finish(new[] { SourcePatch.Span(transition.Line, rest.Index + group.Index, group.Length, label) }, summary) with { NodeId = transition.From };
            }
            return doc.Finish(new[] { SourcePatch.Span(transition.Line, rest.Index, rest.Length, " : " + label) }, summary) with { NodeId = transition.From };
        }

        /// <summary>Transition <paramref name="occurrence"/> (0-based) among those from <paramref name="from"/> to <paramref name="to"/>, in source order.</summary>
        internal static StateTransition? FindTransition(StateDiagramModel model, string? from, string? to, int occurrence)
        {
            if (occurrence < 0) return null;
            var count = 0;
            foreach (var transition in model.Transitions)
            {
                if (transition.From != from || transition.To != to) continue;
                if (count++ == occurrence) return transition;
            }
            return null;
        }

        /// <summary>Block body lines that are not inside a note.</summary>
        internal static IEnumerable<int> StateBodyLines(CanvasDocument doc, StateDiagramModel model)
        {
            for (var line = doc.Block.HeaderLine + 1; line <= doc.LastLine; line++)
            {
                var inNote = false;
                foreach (var note in model.Notes)
                {
                    var end = note.EndLine == 0 ? doc.LastLine : note.EndLine;
                    if (line >= note.StartLine && line <= end && note.EndLine != note.StartLine) { inNote = true; break; }
                }
                if (!inNote) yield return line;
            }
        }

        #endregion

        #region ER

        private static CanvasEditResult RenameEntity(CanvasDocument doc, string? id, string label)
        {
            var model = ErStatementParser.Parse(doc.Lines, doc.Block);
            var entity = model?.Find(id);
            if (model == null || entity == null) return CanvasEditResult.Fail(doc.Source, $"Entity '{id}' not found");

            var summary = $"Renamed {entity.Name} to \"{label}\"";
            var value = EncodeQuotes(label);
            var declaration = new Regex(@"^\s*(?<name>" + Regex.Escape(entity.Name) + @")(?![A-Za-z0-9_-])(?<alias>\[\s*""(?<label>[^""]*)""\s*\])?", Options, Timeout);
            var candidates = entity.Blocks.Select(b => b.StartLine).Concat(entity.BareLines).Where(l => l > 0 && l <= doc.Lines.Length).Distinct().OrderBy(l => l).ToList();

            foreach (var line in candidates)
            {
                var match = SafeMatch(declaration, doc.Lines[line - 1]);
                if (!match.Success || !match.Groups["alias"].Success) continue;
                var group = match.Groups["label"];
                return doc.Finish(new[] { SourcePatch.Span(line, group.Index, group.Length, value) }, summary) with { NodeId = entity.Name };
            }
            foreach (var line in candidates)
            {
                var match = SafeMatch(declaration, doc.Lines[line - 1]);
                if (!match.Success) continue;
                var name = match.Groups["name"];
                return doc.Finish(new[] { SourcePatch.Span(line, name.Index + name.Length, 0, "[\"" + value + "\"]") }, summary) with { NodeId = entity.Name };
            }

            // Implicit entity (relationships only): declare it with its alias after the header
            var header = doc.Block.HeaderLine;
            return doc.Finish(new[] { SourcePatch.After(header, doc.BodyIndent + entity.Name + "[\"" + value + "\"]") }, summary, header + 1) with { NodeId = entity.Name };
        }

        private static CanvasEditResult RenameErRelationship(CanvasDocument doc, CanvasLabelTarget target, string label)
        {
            var model = ErStatementParser.Parse(doc.Lines, doc.Block);
            var relationship = model?.Relationships.FirstOrDefault(r => r.Left == target.From && r.Right == target.To && r.Occurrence == target.Occurrence);
            if (model == null || relationship == null) return CanvasEditResult.Fail(doc.Source, $"Relationship {target.From} → {target.To} not found");

            var lineText = doc.Lines[relationship.Line - 1];
            var match = SafeMatch(ErStatementParser.RelationshipLine, lineText);
            if (!match.Success) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            var group = match.Groups["label"];
            var wasQuoted = group.Value.StartsWith("\"", StringComparison.Ordinal);
            var value = label.Length == 0 ? "\"\""
                : !wasQuoted && SafeMatch(SimpleErLabel, label).Success ? label
                : "\"" + EncodeQuotes(label) + "\"";
            var summary = label.Length == 0 ? $"Removed the label of {relationship.Left} → {relationship.Right}" : $"Labeled {relationship.Left} → {relationship.Right} \"{label}\"";
            return doc.Finish(new[] { SourcePatch.Span(relationship.Line, group.Index, group.Length, value) }, summary) with { NodeId = relationship.Left };
        }

        #endregion

        #region Class

        private static CanvasEditResult RenameClass(CanvasDocument doc, string? id, string label)
        {
            var model = ClassStatementParser.Parse(doc.Lines, doc.Block);
            var info = model?.Find(id);
            if (model == null || info == null) return CanvasEditResult.Fail(doc.Source, $"Class '{id}' not found");

            var summary = $"Renamed {info.Name} to \"{label}\"";
            var value = EncodeQuotes(label);
            var escaped = Regex.Escape(info.Name);
            var labeled = new Regex(@"^\s*class\s+" + escaped + @"(?:~[^~]+~)?\s*\[\s*""(?<label>[^""]*)""\s*\]", Options, Timeout);
            var plain = new Regex(@"^\s*class\s+" + escaped + @"(?<generic>~[^~]+~)?(?![A-Za-z0-9_\-~])", Options, Timeout);

            foreach (var declaration in info.Declarations.Where(d => d.Label != null))
            {
                if (declaration.StartLine < 1 || declaration.StartLine > doc.Lines.Length) continue;
                var match = SafeMatch(labeled, doc.Lines[declaration.StartLine - 1]);
                if (!match.Success) continue;
                var group = match.Groups["label"];
                return doc.Finish(new[] { SourcePatch.Span(declaration.StartLine, group.Index, group.Length, value) }, summary) with { NodeId = info.Name };
            }
            foreach (var declaration in info.Declarations)
            {
                if (declaration.StartLine < 1 || declaration.StartLine > doc.Lines.Length) continue;
                var match = SafeMatch(plain, doc.Lines[declaration.StartLine - 1]);
                if (!match.Success) continue;
                return doc.Finish(new[] { SourcePatch.Span(declaration.StartLine, match.Index + match.Length, 0, "[\"" + value + "\"]") }, summary) with { NodeId = info.Name };
            }

            var header = doc.Block.HeaderLine;
            return doc.Finish(new[] { SourcePatch.After(header, doc.BodyIndent + "class " + info.Name + "[\"" + value + "\"]") }, summary, header + 1) with { NodeId = info.Name };
        }

        private static CanvasEditResult RenameClassRelationship(CanvasDocument doc, CanvasLabelTarget target, string label)
        {
            var model = ClassStatementParser.Parse(doc.Lines, doc.Block);
            var relationship = model?.Relationships.FirstOrDefault(r => r.Left == target.From && r.Right == target.To && r.Occurrence == target.Occurrence);
            if (model == null || relationship == null) return CanvasEditResult.Fail(doc.Source, $"Relationship {target.From} → {target.To} not found");

            var line = relationship.Line;
            var lineText = doc.Lines[line - 1];
            var arrowAt = string.IsNullOrEmpty(relationship.Arrow) ? -1 : lineText.IndexOf(relationship.Arrow, StringComparison.Ordinal);
            if (arrowAt < 0) return CanvasEditResult.Fail(doc.Source, MermaidCanvasEditService.StaleDiagramMessage);
            var colon = -1;
            var inQuotes = false;
            for (var i = arrowAt + relationship.Arrow.Length; i < lineText.Length; i++)
            {
                if (lineText[i] == '"') inQuotes = !inQuotes;
                else if (lineText[i] == ':' && !inQuotes) { colon = i; break; }
            }

            var removal = label.Length == 0;
            var summary = removal ? $"Removed the label of {relationship.Left} → {relationship.Right}" : $"Labeled {relationship.Left} → {relationship.Right} \"{label}\"";
            var end = lineText.TrimEnd().Length;
            if (colon < 0)
            {
                if (removal) return new CanvasEditResult(true, doc.Source, 0, "The relationship has no label", null) { NodeId = relationship.Left };
                return doc.Finish(new[] { SourcePatch.Span(line, end, 0, " : " + label) }, summary) with { NodeId = relationship.Left };
            }
            if (removal)
            {
                var from = colon;
                while (from > 0 && char.IsWhiteSpace(lineText[from - 1])) from--;
                return doc.Finish(new[] { SourcePatch.Span(line, from, lineText.Length - from, string.Empty) }, summary) with { NodeId = relationship.Left };
            }
            var start = colon + 1;
            while (start < end && char.IsWhiteSpace(lineText[start])) start++;
            return doc.Finish(new[] { SourcePatch.Span(line, start, System.Math.Max(0, end - start), label) }, summary) with { NodeId = relationship.Left };
        }

        #endregion

        internal static string EncodeQuotes(string label) => label.Replace("\"", "#quot;", StringComparison.Ordinal);

        internal static Match SafeMatch(Regex regex, string input)
        {
            try
            {
                return regex.Match(input ?? string.Empty);
            }
            catch (RegexMatchTimeoutException)
            {
                return Match.Empty;
            }
        }
    }
}
