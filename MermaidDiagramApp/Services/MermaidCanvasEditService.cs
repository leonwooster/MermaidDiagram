using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>Node shapes the canvas editor can write.</summary>
    public enum CanvasNodeShape { Rect, Rounded, Diamond, Database, Circle }

    /// <summary>Edge styles the canvas editor can write: <c>--></c>, <c>-.-></c>, <c>==></c>.</summary>
    public enum CanvasEdgeStyle { Arrow, Dotted, Thick }

    /// <summary>
    /// Outcome of a canvas edit. <paramref name="UpdatedSource"/> is the whole text after the edit
    /// (CRLF kept; the input text on failure). <paramref name="ModifiedLine"/> is the 1-based line to
    /// reveal (0 on failure or when nothing changed). <paramref name="Summary"/> is the status note.
    /// </summary>
    public sealed record CanvasEditResult(bool Success, string UpdatedSource, int ModifiedLine, string Summary, string? ErrorMessage)
    {
        /// <summary>The single line-range edit (one editor undo step); null on failure or when nothing changed.</summary>
        public SourceEdit? Edit { get; init; }

        /// <summary>AddNode: the id written (generated or given). Delete / change operations: the node id acted on.</summary>
        public string? NodeId { get; init; }

        public int RemovedEdgeCount { get; init; }

        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

        public static CanvasEditResult Fail(string? source, string error) => new(false, source ?? string.Empty, 0, string.Empty, error);
    }

    /// <summary>
    /// Source edits behind Canvas Edit mode and the Inspector quick actions: add a node, connect two
    /// nodes, change a node's shape, delete a node or an edge. Flowcharts only. Every operation is a
    /// pure function of the text that returns the updated text and one <see cref="SourceEdit"/> (one
    /// undo step in the editor); bad input gives a failed result, never an exception.
    /// </summary>
    public static class MermaidCanvasEditService
    {
        public const int MaxIdLength = 64;

        public const string StaleDiagramMessage = "The diagram changed. Click it again.";
        public const string NotFlowchartMessage = "Canvas editing supports flowchart diagrams";
        public const string LinkStyleRenumberedWarning = "linkStyle indices were renumbered";

        private static readonly string[] Reserved =
        {
            "end", "graph", "flowchart", "subgraph", "style", "class", "classDef", "click", "linkStyle", "direction", "default", "call", "href"
        };

        /// <summary>Words that can't be node ids (compared case-insensitively).</summary>
        public static IReadOnlyList<string> ReservedIds { get; } = Array.AsReadOnly(Reserved);

        private static readonly Regex ValidId = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

        private static readonly Regex StylingDirective = new(@"^(classDef|class|style|linkStyle|click)\b", RegexOptions.Compiled);

        private static readonly Regex ClickOrStyleLine = new(@"^\s*(?:click|style)\s+(?<id>[^\s]+)", RegexOptions.Compiled);

        private static readonly Regex ClassLine = new(@"^(?<lead>\s*class\s+)(?<list>[^\s]+)(?<rest>\s+.*)$", RegexOptions.Compiled);

        private static readonly Regex LinkStyleLine = new(@"^(?<lead>\s*linkStyle\s+)(?<list>\d+(?:\s*,\s*\d+)*)(?<rest>(?:\s.*)?)$", RegexOptions.Compiled);

        private static readonly Regex AttributeShape = new(@"\bshape\s*:", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        #region Helpers

        /// <summary>Rect <c>[ ]</c>, Rounded <c>( )</c>, Diamond <c>{ }</c>, Database <c>[( )]</c>, Circle <c>(( ))</c>.</summary>
        public static (string Open, string Close) GetDelimiters(CanvasNodeShape shape) => shape switch
        {
            CanvasNodeShape.Rect => ("[", "]"),
            CanvasNodeShape.Rounded => ("(", ")"),
            CanvasNodeShape.Diamond => ("{", "}"),
            CanvasNodeShape.Database => ("[(", ")]"),
            CanvasNodeShape.Circle => ("((", "))"),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };

        /// <summary><c>--></c>, <c>-.-></c> or <c>==></c>.</summary>
        public static string GetArrow(CanvasEdgeStyle style) => style switch
        {
            CanvasEdgeStyle.Arrow => "-->",
            CanvasEdgeStyle.Dotted => "-.->",
            CanvasEdgeStyle.Thick => "==>",
            _ => throw new ArgumentOutOfRangeException(nameof(style))
        };

        /// <summary>The settings / page name of a shape: <c>rect|rounded|diamond|database|circle</c>.</summary>
        public static string GetShapeName(CanvasNodeShape shape) => shape.ToString().ToLowerInvariant();

        /// <summary>The settings / page name of an edge style: <c>arrow|dotted|thick</c>.</summary>
        public static string GetEdgeStyleName(CanvasEdgeStyle style) => style.ToString().ToLowerInvariant();

        /// <summary>Parses <c>rect|rounded|diamond|database|circle</c> (any case, surrounding whitespace ignored).</summary>
        public static bool TryParseShape(string? value, out CanvasNodeShape shape)
        {
            shape = CanvasNodeShape.Rect;
            switch (value?.Trim().ToLowerInvariant())
            {
                case "rect": shape = CanvasNodeShape.Rect; return true;
                case "rounded": shape = CanvasNodeShape.Rounded; return true;
                case "diamond": shape = CanvasNodeShape.Diamond; return true;
                case "database": shape = CanvasNodeShape.Database; return true;
                case "circle": shape = CanvasNodeShape.Circle; return true;
                default: return false;
            }
        }

        /// <summary>Parses <c>arrow|dotted|thick</c> (any case, surrounding whitespace ignored).</summary>
        public static bool TryParseEdgeStyle(string? value, out CanvasEdgeStyle style)
        {
            style = CanvasEdgeStyle.Arrow;
            switch (value?.Trim().ToLowerInvariant())
            {
                case "arrow": style = CanvasEdgeStyle.Arrow; return true;
                case "dotted": style = CanvasEdgeStyle.Dotted; return true;
                case "thick": style = CanvasEdgeStyle.Thick; return true;
                default: return false;
            }
        }

        /// <summary>The first free id of <c>N1</c>, <c>N2</c>, … (compared case-insensitively).</summary>
        public static string GenerateNodeId(IReadOnlySet<string> existingIds)
        {
            var taken = new HashSet<string>(existingIds ?? (IEnumerable<string>)Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            for (var n = 1; ; n++)
            {
                var candidate = "N" + n;
                if (!taken.Contains(candidate)) return candidate;
            }
        }

        /// <summary>
        /// Null when <paramref name="id"/> can be used for a new node: letters, digits and <c>_</c>,
        /// starting with a letter or <c>_</c>, at most <see cref="MaxIdLength"/> characters, not
        /// reserved and not already used (case-insensitive). Otherwise the inline error.
        /// </summary>
        public static string? ValidateNodeId(string? id, IReadOnlySet<string> existingIds)
        {
            if (string.IsNullOrEmpty(id) || !ValidId.IsMatch(id)) return "Use letters, digits and _ (start with a letter)";
            if (id.Length > MaxIdLength) return $"Node IDs are limited to {MaxIdLength} characters";
            if (Reserved.Contains(id, StringComparer.OrdinalIgnoreCase)) return $"'{id}' is a reserved word in Mermaid";
            if (existingIds != null && existingIds.Any(e => string.Equals(e, id, StringComparison.OrdinalIgnoreCase))) return $"Node ID '{id}' already exists";
            return null;
        }

        /// <summary>
        /// The render payload's <c>edgeMap</c> for every flowchart of the document:
        /// <c>[{"d":0,"from":"A","to":"B","occ":0,"ord":0,"line":3}, …]</c> (default System.Text.Json
        /// encoder, safe to splice into a script).
        /// </summary>
        public static string SerializeEdgeMap(string? text, bool isMarkdown)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            var items = new List<EdgeMapItem>();
            foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
            {
                var model = FlowchartStatementParser.Parse(lines, block);
                if (model == null) continue;
                items.AddRange(model.Edges.Select(e => new EdgeMapItem(block.Index, e.From, e.To, e.Occurrence, e.Ordinal, e.Line)));
            }
            return JsonSerializer.Serialize(items);
        }

        private sealed record EdgeMapItem(
            [property: JsonPropertyName("d")] int D,
            [property: JsonPropertyName("from")] string From,
            [property: JsonPropertyName("to")] string To,
            [property: JsonPropertyName("occ")] int Occ,
            [property: JsonPropertyName("ord")] int Ord,
            [property: JsonPropertyName("line")] int Line);

        /// <summary>
        /// The current shape of node <paramref name="nodeId"/> (from its first shaped declaration), so
        /// a shape menu can check it. Null when the node is bare, uses another shape, or is not found.
        /// </summary>
        public static CanvasNodeShape? GetNodeShape(string? source, int diagramIndex, string? nodeId, bool? isMarkdown = null)
        {
            if (nodeId == null || !TryPrepare(source, diagramIndex, isMarkdown, out var context, out _)) return null;
            return context.Model.Declarations.TryGetValue(nodeId, out var declaration) ? ShapeOf(declaration) : null;
        }

        #endregion

        #region Operations

        /// <summary>
        /// Adds a node line <c>{indent}{id}{shape(label)}</c> at the end of the diagram body (before a
        /// trailing run of styling lines). The id is generated (<c>N1</c>, …) unless <paramref name="id"/> is given.
        /// </summary>
        public static CanvasEditResult AddNode(string? source, int diagramIndex, string label, CanvasNodeShape shape, string? id = null, bool? isMarkdown = null)
        {
            if (!TryPrepare(source, diagramIndex, isMarkdown, out var context, out var failure)) return failure!;
            if (!Enum.IsDefined(shape)) return CanvasEditResult.Fail(source, "Pick a node shape");

            var text = label?.Trim();
            var error = MermaidSourceEditService.ValidateLabel(text);
            if (error != null) return CanvasEditResult.Fail(source, error);

            string nodeId;
            if (string.IsNullOrWhiteSpace(id))
            {
                nodeId = GenerateNodeId(context.Model.AllIds);
            }
            else
            {
                error = ValidateNodeId(id, context.Model.AllIds);
                if (error != null) return CanvasEditResult.Fail(source, error);
                nodeId = id;
            }

            var (open, close) = GetDelimiters(shape);
            var newLine = Indent(context) + nodeId + MermaidSourceEditService.EscapeLabel(text!, open, close);
            return Insert(context, newLine, $"Added node {nodeId} \"{text}\"") with { NodeId = nodeId };
        }

        /// <summary>
        /// Adds an edge line <c>{indent}{from} {arrow}[|label|] {to}</c> at the end of the diagram body.
        /// Both ends must be existing nodes (not subgraphs); self-loops are allowed.
        /// </summary>
        public static CanvasEditResult ConnectNodes(string? source, int diagramIndex, string fromId, string toId, CanvasEdgeStyle style = CanvasEdgeStyle.Arrow, string? label = null, bool? isMarkdown = null)
        {
            if (!TryPrepare(source, diagramIndex, isMarkdown, out var context, out var failure)) return failure!;
            if (!Enum.IsDefined(style)) return CanvasEditResult.Fail(source, "Pick an edge style");

            var model = context.Model;
            if ((fromId != null && model.SubgraphIds.Contains(fromId)) || (toId != null && model.SubgraphIds.Contains(toId)))
            {
                return CanvasEditResult.Fail(source, "Connect nodes, not subgraphs");
            }
            foreach (var endpoint in new[] { fromId, toId })
            {
                if (!model.IsNode(endpoint)) return CanvasEditResult.Fail(source, $"Node '{endpoint}' not found");
            }

            var labelPart = string.Empty;
            var text = label?.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                var error = MermaidSourceEditService.ValidateLabel(text);
                if (error != null) return CanvasEditResult.Fail(source, error);
                if (text.Contains('|')) return CanvasEditResult.Fail(source, "Edge labels can't contain |");
                labelPart = MermaidSourceEditService.NeedsQuoting(text)
                    ? "|\"" + text.Replace("\"", "#quot;", StringComparison.Ordinal) + "\"|"
                    : "|" + text + "|";
            }

            var newLine = Indent(context) + fromId + " " + GetArrow(style) + labelPart + " " + toId;
            var details = new List<string>();
            if (style != CanvasEdgeStyle.Arrow) details.Add(GetEdgeStyleName(style));
            if (!string.IsNullOrEmpty(text)) details.Add("\"" + text + "\"");
            var summary = $"Connected {fromId} → {toId}" + (details.Count > 0 ? " (" + string.Join(", ", details) + ")" : string.Empty);
            return Insert(context, newLine, summary) with { NodeId = fromId };
        }

        /// <summary>
        /// Changes the delimiters of the node's first shaped declaration, keeping the text between them
        /// verbatim (quoted when it would clash with the new delimiters). A bare node gets a declaration
        /// line <c>{id}{open}{id}{close}</c> after the header. Nodes shaped with <c>@{ shape }</c> are refused.
        /// </summary>
        public static CanvasEditResult ChangeNodeShape(string? source, int diagramIndex, string nodeId, CanvasNodeShape newShape, bool? isMarkdown = null)
        {
            if (!TryPrepare(source, diagramIndex, isMarkdown, out var context, out var failure)) return failure!;
            if (!Enum.IsDefined(newShape)) return CanvasEditResult.Fail(source, "Pick a node shape");

            var model = context.Model;
            if (nodeId != null && model.SubgraphIds.Contains(nodeId)) return CanvasEditResult.Fail(source, "Subgraphs have no node shape");
            if (!model.IsNode(nodeId)) return CanvasEditResult.Fail(source, $"Node '{nodeId}' not found");

            var hasShapeAttribute = model.Statements
                .SelectMany(s => s.Groups.SelectMany(g => g))
                .Any(n => n.Id == nodeId && n.Attributes != null && AttributeShape.IsMatch(n.Attributes));
            if (hasShapeAttribute) return CanvasEditResult.Fail(source, "Nodes declared with @{ shape } can't be reshaped here. Edit the source.");

            var (open, close) = GetDelimiters(newShape);
            var shapeName = DescribeShape(newShape);
            var lines = context.Lines;

            if (model.Declarations.TryGetValue(nodeId, out var declaration))
            {
                var statement = model.Statements.First(s => s.Groups.Any(g => g.Any(n => ReferenceEquals(n, declaration))));
                var lineText = lines[statement.Line - 1];
                if (declaration.ShapeOpen == open && declaration.ShapeClose == close)
                {
                    return new CanvasEditResult(true, context.Source, 0, $"Already a {shapeName}", null) { NodeId = nodeId };
                }

                var innerStart = declaration.ShapeStart + declaration.ShapeOpen!.Length;
                var innerEnd = declaration.ShapeEnd - declaration.ShapeClose!.Length;
                if (innerStart > innerEnd || declaration.ShapeEnd > lineText.Length) return CanvasEditResult.Fail(source, StaleDiagramMessage);
                var inner = lineText.Substring(innerStart, innerEnd - innerStart);

                var clashes = !declaration.Quoted && inner.IndexOfAny((open + close).ToCharArray()) >= 0;
                var shape = clashes
                    ? MermaidSourceEditService.EscapeLabel(declaration.Label ?? inner.Trim(), open, close, forceQuotes: true)
                    : open + inner + close;
                var newText = lineText.Substring(0, declaration.ShapeStart) + shape + lineText.Substring(declaration.ShapeEnd);
                var edit = new SourceEdit(statement.Line, 1, new[] { newText }, new[] { lineText });
                return Succeed(context, edit, statement.Line, $"Changed {nodeId} to a {shapeName}") with { NodeId = nodeId };
            }

            // Bare / implicit node: declare it right after the header (like the Inspector's rename)
            var header = context.Block.HeaderLine;
            var headerText = lines[header - 1];
            var declarationLine = Indent(context) + nodeId + MermaidSourceEditService.EscapeLabel(nodeId, open, close);
            var insert = new SourceEdit(header, 1, new[] { headerText, declarationLine }, new[] { headerText });
            return Succeed(context, insert, header + 1, $"Changed {nodeId} to a {shapeName}") with { NodeId = nodeId };
        }

        /// <summary>
        /// Removes node <paramref name="nodeId"/> from every statement (splitting chains where it was
        /// the only node of a group; neighbours left alone stay as standalone nodes), deletes its
        /// <c>click</c> / <c>style</c> lines, drops it from <c>class</c> lists and renumbers
        /// <c>linkStyle</c> indices. One edit spans every touched line.
        /// </summary>
        public static CanvasEditResult DeleteNode(string? source, int diagramIndex, string nodeId, bool? isMarkdown = null)
        {
            if (!TryPrepare(source, diagramIndex, isMarkdown, out var context, out var failure)) return failure!;

            var model = context.Model;
            if (nodeId != null && model.SubgraphIds.Contains(nodeId)) return CanvasEditResult.Fail(source, "Delete subgraphs in the editor");
            if (!model.IsNode(nodeId)) return CanvasEditResult.Fail(source, $"Node '{nodeId}' not found");

            var replacements = new Dictionary<int, List<string>>();
            for (var index = 0; index < model.Statements.Count; index++)
            {
                var statement = model.Statements[index];
                if (!statement.Groups.Any(g => g.Any(n => n.Id == nodeId))) continue;

                var lineText = context.Lines[statement.Line - 1];
                var pieces = new List<string>();
                Chain? current = null;
                for (var g = 0; g < statement.Groups.Count; g++)
                {
                    var group = statement.Groups[g].Where(n => n.Id != nodeId).ToList();
                    if (group.Count == 0)
                    {
                        if (current != null) pieces.Add(current.Render(lineText));
                        current = null;
                        continue;
                    }
                    if (current == null) current = new Chain(group);
                    else current.Add(statement.Links[g - 1], group);
                }
                if (current != null) pieces.Add(current.Render(lineText));
                replacements[index] = pieces;
            }

            var removed = model.Edges.Where(e => e.From == nodeId || e.To == nodeId).Select(e => e.Ordinal).ToHashSet();
            var lineEdits = RebuildStatementLines(context, replacements);

            foreach (var line in DirectiveLines(context))
            {
                var lineText = context.Lines[line - 1];
                var clickOrStyle = ClickOrStyleLine.Match(lineText);
                if (clickOrStyle.Success && clickOrStyle.Groups["id"].Value == nodeId)
                {
                    lineEdits[line] = new List<string>();
                    continue;
                }

                var classLine = ClassLine.Match(lineText);
                if (classLine.Success)
                {
                    var ids = classLine.Groups["list"].Value.Split(',');
                    if (!ids.Contains(nodeId, StringComparer.Ordinal)) continue;
                    var kept = ids.Where(i => i != nodeId).ToList();
                    lineEdits[line] = kept.Count == 0
                        ? new List<string>()
                        : new List<string> { classLine.Groups["lead"].Value + string.Join(",", kept) + classLine.Groups["rest"].Value };
                }
            }

            var renumbered = RenumberLinkStyles(context, removed, lineEdits);
            var count = removed.Count;
            var summary = $"Deleted node {nodeId}" + (count == 0 ? string.Empty : $" and {count} edge{(count == 1 ? string.Empty : "s")}");
            return BuildSpanResult(context, lineEdits, summary, renumbered) with { NodeId = nodeId, RemovedEdgeCount = count };
        }

        /// <summary>
        /// Removes the <paramref name="occurrenceIndex"/>-th edge <paramref name="fromId"/> → <paramref name="toId"/>
        /// (document order; a bidirectional link also matches the reverse pair). The rest of the
        /// statement is kept in Mermaid's edge order; an end node left without any other mention stays
        /// as a standalone node so it doesn't vanish.
        /// </summary>
        public static CanvasEditResult DeleteEdge(string? source, int diagramIndex, string fromId, string toId, int occurrenceIndex = 0, bool? isMarkdown = null)
        {
            if (!TryPrepare(source, diagramIndex, isMarkdown, out var context, out var failure)) return failure!;

            var model = context.Model;
            var forward = model.Edges.Where(e => e.From == fromId && e.To == toId);
            var reverse = model.Edges.Where(e => e.From == toId && e.To == fromId && e.From != e.To
                && model.Statements[e.StatementIndex].Links[e.LinkIndex].Bidirectional);
            var candidates = forward.Concat(reverse).ToList();
            if (occurrenceIndex < 0 || occurrenceIndex >= candidates.Count) return CanvasEditResult.Fail(source, "That edge no longer exists. Click it again.");

            var edge = candidates[occurrenceIndex];
            var statement = model.Statements[edge.StatementIndex];
            var lineText = context.Lines[statement.Line - 1];
            var k = edge.LinkIndex;
            var left = statement.Groups[k];
            var right = statement.Groups[k + 1];
            var firstOrdinal = model.Edges.First(e => e.StatementIndex == edge.StatementIndex && e.LinkIndex == k).Ordinal;
            var position = edge.Ordinal - firstOrdinal;
            var ai = position / right.Count;
            var bi = position % right.Count;
            var link = statement.Links[k];
            var lastGroup = statement.Groups.Count - 1;

            // Part 1: the chain up to the left group; part 3: from the right group on
            var part1 = k > 0 ? Chain.Slice(statement, 0, k) : null;
            var part3 = k + 1 < lastGroup ? Chain.Slice(statement, k + 1, lastGroup) : null;

            // Part 2: the remaining pairs of link k, in Mermaid's order (left-major)
            var rows = new List<Chain>();
            var pre = left.Take(ai).ToList();
            var keptRight = right.Where((_, i) => i != bi).ToList();
            var post = left.Skip(ai + 1).ToList();
            if (pre.Count > 0) rows.Add(new Chain(pre).With(link, right.ToList()));
            if (keptRight.Count > 0) rows.Add(new Chain(new List<FlowNodeRef> { left[ai] }).With(link, keptRight));
            if (post.Count > 0) rows.Add(new Chain(post).With(link, right.ToList()));

            var pieces = new List<string>();
            if (part1 != null) pieces.Add(part1.Render(lineText));
            // Nodes already written with their full token in part 1 / part 3 appear in part 2 by id only
            pieces.AddRange(rows.Select(r => r.Render(lineText, bareFirstGroup: part1 != null, bareLastGroup: part3 != null)));
            if (part3 != null) pieces.Add(part3.Render(lineText));

            // Standalone ends: kept when the node is mentioned nowhere else, or this token carries its shape / class
            var inRows = rows.SelectMany(r => r.Nodes).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            var elsewhere = model.Statements.Where((_, i) => i != edge.StatementIndex)
                .SelectMany(s => s.Groups.SelectMany(g => g)).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            var inParts = (part1?.Nodes ?? Enumerable.Empty<FlowNodeRef>()).Concat(part3?.Nodes ?? Enumerable.Empty<FlowNodeRef>())
                .Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var group in new[] { part1 == null ? left : null, part3 == null ? right : null })
            {
                if (group == null) continue;
                var keep = group.Where(n => !inRows.Contains(n.Id) && !inParts.Contains(n.Id) && (!elsewhere.Contains(n.Id) || n.IsDecorated))
                    .GroupBy(n => n.Id).Select(g => g.First()).ToList();
                if (keep.Count > 0) pieces.Add(new Chain(keep).Render(lineText));
            }

            var lineEdits = RebuildStatementLines(context, new Dictionary<int, List<string>> { [edge.StatementIndex] = pieces });
            var renumbered = RenumberLinkStyles(context, new HashSet<int> { edge.Ordinal }, lineEdits);
            return BuildSpanResult(context, lineEdits, $"Deleted edge {edge.From} → {edge.To}", renumbered) with { RemovedEdgeCount = 1 };
        }

        #endregion

        #region Building edits

        private sealed record Context(string Source, string[] Lines, DiagramBlock Block, FlowchartModel Model);

        private static bool TryPrepare(string? source, int diagramIndex, bool? isMarkdown, out Context context, out CanvasEditResult? failure)
        {
            context = null!;
            failure = null;
            var text = source ?? string.Empty;
            var lines = MarkdownFenceScanner.SplitLines(text);
            var markdown = isMarkdown ?? MarkdownFenceScanner.Scan(lines).Any(f => f.IsMermaid);

            var blocks = MermaidElementLocator.EnumerateBlocks(text, markdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count)
            {
                failure = CanvasEditResult.Fail(source, StaleDiagramMessage);
                return false;
            }

            var block = blocks[diagramIndex];
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null)
            {
                failure = CanvasEditResult.Fail(source, NotFlowchartMessage);
                return false;
            }
            context = new Context(text, lines, block, model);
            return true;
        }

        private static string Indent(Context context) => MermaidSourceEditService.BodyIndent(context.Lines, context.Block);

        private static CanvasEditResult Succeed(Context context, SourceEdit edit, int modifiedLine, string summary)
        {
            if (!MermaidSourceEditService.TryApply(context.Source, edit, out var updated)) return CanvasEditResult.Fail(context.Source, StaleDiagramMessage);
            return new CanvasEditResult(true, updated, modifiedLine, summary, null) { Edit = edit };
        }

        /// <summary>Inserts <paramref name="newLine"/> after the insertion anchor (§ rule 1).</summary>
        private static CanvasEditResult Insert(Context context, string newLine, string summary)
        {
            var anchor = FindInsertionAnchor(context);
            var anchorText = context.Lines[anchor - 1];
            var edit = new SourceEdit(anchor, 1, new[] { anchorText, newLine }, new[] { anchorText });
            return Succeed(context, edit, anchor + 1, summary);
        }

        /// <summary>
        /// The last non-blank line of the block before its trailing run of styling lines
        /// (<c>classDef|class|style|linkStyle|click</c>); the header when there is nothing else.
        /// Never past the closing fence (the block ends before it).
        /// </summary>
        private static int FindInsertionAnchor(Context context)
        {
            var end = System.Math.Min(context.Block.ContentEndLine, context.Lines.Length);
            for (var line = end; line > context.Block.HeaderLine; line--)
            {
                var trimmed = context.Lines[line - 1].Trim();
                if (trimmed.Length == 0 || StylingDirective.IsMatch(trimmed)) continue;
                return line;
            }
            return context.Block.HeaderLine;
        }

        private static IEnumerable<int> DirectiveLines(Context context) =>
            context.Model.Lines.Where(l => l.Kind == FlowchartLineKind.Directive).Select(l => l.Line);

        /// <summary>
        /// New text for every line holding a replaced statement: each remaining piece on its own line
        /// with the line's indentation (the body indentation for the header line, which keeps its
        /// <c>graph TD</c> part), a trailing <c>%%</c> comment kept on the last piece.
        /// </summary>
        private static Dictionary<int, List<string>> RebuildStatementLines(Context context, Dictionary<int, List<string>> replacements)
        {
            var result = new Dictionary<int, List<string>>();
            var statements = context.Model.Statements;
            foreach (var lineNumber in replacements.Keys.Select(i => statements[i].Line).Distinct())
            {
                var lineText = context.Lines[lineNumber - 1];
                var onLine = Enumerable.Range(0, statements.Count).Where(i => statements[i].Line == lineNumber).ToList();
                var isHeader = lineNumber == context.Block.HeaderLine;
                var indent = isHeader ? Indent(context) : MermaidSourceEditService.LeadingWhitespace(lineText);

                var newLines = new List<string>();
                if (isHeader)
                {
                    var semicolon = lineText.IndexOf(';');
                    newLines.Add(semicolon < 0 ? lineText : lineText.Substring(0, semicolon).TrimEnd());
                }
                foreach (var index in onLine)
                {
                    var s = statements[index];
                    var pieces = replacements.TryGetValue(index, out var replaced) ? replaced : new List<string> { lineText.Substring(s.Start, s.End - s.Start) };
                    newLines.AddRange(pieces.Select(p => indent + p));
                }

                var commentStart = FlowchartStatementParser.FindCommentStart(lineText, onLine.Select(i => statements[i]));
                if (commentStart >= 0)
                {
                    var comment = lineText.Substring(commentStart).TrimEnd();
                    if (newLines.Count > 0) newLines[^1] += " " + comment;
                    else newLines.Add(indent + comment);
                }
                result[lineNumber] = newLines;
            }
            return result;
        }

        /// <summary>
        /// Drops the removed edge ordinals from every <c>linkStyle</c> list and shifts the later ones
        /// down (removing lines whose list empties); <c>linkStyle default</c> is untouched. True when
        /// any line changed.
        /// </summary>
        private static bool RenumberLinkStyles(Context context, ISet<int> removed, Dictionary<int, List<string>> lineEdits)
        {
            if (removed.Count == 0) return false;
            var changed = false;
            foreach (var line in DirectiveLines(context))
            {
                var lineText = context.Lines[line - 1];
                var match = LinkStyleLine.Match(lineText);
                if (!match.Success) continue;

                var indices = match.Groups["list"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => int.TryParse(v, out var n) ? n : -1).ToList();
                if (indices.Any(i => i < 0)) continue;

                var renumbered = indices.Where(i => !removed.Contains(i)).Select(i => i - removed.Count(r => r < i)).ToList();
                if (renumbered.SequenceEqual(indices)) continue;
                changed = true;
                lineEdits[line] = renumbered.Count == 0
                    ? new List<string>()
                    : new List<string> { match.Groups["lead"].Value + string.Join(",", renumbered) + match.Groups["rest"].Value };
            }
            return changed;
        }

        /// <summary>One edit from the first to the last touched line; untouched lines in between are copied.</summary>
        private static CanvasEditResult BuildSpanResult(Context context, Dictionary<int, List<string>> lineEdits, string summary, bool linkStylesRenumbered)
        {
            var first = lineEdits.Keys.Min();
            var last = lineEdits.Keys.Max();
            var oldLines = new List<string>();
            var newLines = new List<string>();
            for (var line = first; line <= last; line++)
            {
                oldLines.Add(context.Lines[line - 1]);
                if (lineEdits.TryGetValue(line, out var replacement)) newLines.AddRange(replacement);
                else newLines.Add(context.Lines[line - 1]);
            }

            var edit = new SourceEdit(first, oldLines.Count, newLines, oldLines);
            var result = Succeed(context, edit, first, summary);
            return linkStylesRenumbered && result.Success ? result with { Warnings = new[] { LinkStyleRenumberedWarning } } : result;
        }

        /// <summary>A rewritten chain: node groups joined by the original link text.</summary>
        private sealed class Chain
        {
            private readonly List<List<FlowNodeRef>> _groups = new();
            private readonly List<FlowLink> _links = new();

            public Chain(List<FlowNodeRef> first) => _groups.Add(first);

            public IEnumerable<FlowNodeRef> Nodes => _groups.SelectMany(g => g);

            public void Add(FlowLink link, List<FlowNodeRef> group)
            {
                _links.Add(link);
                _groups.Add(group);
            }

            public Chain With(FlowLink link, List<FlowNodeRef> group)
            {
                Add(link, group);
                return this;
            }

            /// <summary>Groups <paramref name="from"/>..<paramref name="to"/> (inclusive) of a statement with their links.</summary>
            public static Chain Slice(FlowStatement statement, int from, int to)
            {
                var chain = new Chain(statement.Groups[from].ToList());
                for (var g = from + 1; g <= to; g++) chain.Add(statement.Links[g - 1], statement.Groups[g].ToList());
                return chain;
            }

            public string Render(string line, bool bareFirstGroup = false, bool bareLastGroup = false)
            {
                var parts = new List<string>();
                for (var g = 0; g < _groups.Count; g++)
                {
                    if (g > 0) parts.Add(_links[g - 1].Text);
                    var bare = (g == 0 && bareFirstGroup) || (g == _groups.Count - 1 && g > 0 && bareLastGroup);
                    parts.Add(string.Join(" & ", _groups[g].Select(n => bare ? n.Id : line.Substring(n.IdStart, n.End - n.IdStart))));
                }
                return string.Join(" ", parts);
            }
        }

        private static CanvasNodeShape? ShapeOf(FlowNodeRef node)
        {
            foreach (var shape in Enum.GetValues<CanvasNodeShape>())
            {
                var (open, close) = GetDelimiters(shape);
                if (node.ShapeOpen == open && node.ShapeClose == close) return shape;
            }
            return null;
        }

        private static string DescribeShape(CanvasNodeShape shape) => shape switch
        {
            CanvasNodeShape.Rect => "rectangle",
            CanvasNodeShape.Rounded => "rounded box",
            CanvasNodeShape.Diamond => "diamond",
            CanvasNodeShape.Database => "database",
            _ => "circle"
        };

        #endregion
    }
}
