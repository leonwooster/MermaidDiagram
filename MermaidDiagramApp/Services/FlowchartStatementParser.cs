using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>What a line of a flowchart block is (see <see cref="FlowchartStatementParser"/>).</summary>
    internal enum FlowchartLineKind
    {
        Blank,
        /// <summary><c>%%</c> comment; also front matter and <c>%%{init}%%</c> lines before the header.</summary>
        Comment,
        Header,
        Statement,
        SubgraphStart,
        SubgraphEnd,
        /// <summary><c>classDef|class|style|linkStyle|click|direction|accTitle|accDescr|title</c> (including an <c>accDescr { … }</c> block).</summary>
        Directive
    }

    /// <summary>One line of a flowchart block: 1-based document <paramref name="Line"/>, its kind and its raw text.</summary>
    internal sealed record FlowchartLine(int Line, FlowchartLineKind Kind, string Text);

    /// <summary>
    /// One node token of a statement. Columns are 0-based on the statement's line:
    /// <paramref name="IdStart"/> is the id, <paramref name="End"/> the column after the whole token
    /// (shape, <c>@{…}</c> and <c>:::cls</c> included). <paramref name="ShapeStart"/> /
    /// <paramref name="ShapeEnd"/> span the shape delimiters (-1 when there is no shape);
    /// <paramref name="Label"/> is the text inside them (unquoted), null without a shape.
    /// </summary>
    internal sealed record FlowNodeRef(string Id, int IdStart, int End, string? ShapeOpen, string? ShapeClose,
                                       int ShapeStart, int ShapeEnd, string? Label, bool Quoted, string? ClassSuffix)
    {
        /// <summary>The Mermaid 11 <c>@{ … }</c> attribute block, verbatim (e.g. <c>@{ shape: cyl }</c>); null when absent.</summary>
        public string? Attributes { get; init; }

        /// <summary>True when the token carries more than its id (a shape, attributes or a class suffix).</summary>
        public bool IsDecorated => ShapeOpen != null || Attributes != null || ClassSuffix != null;
    }

    /// <summary>
    /// One link token: columns <paramref name="Start"/>..<paramref name="End"/> (exclusive) of the raw
    /// <paramref name="Text"/> (e.g. <c>-->|yes|</c> or <c>-- yes --></c>). <paramref name="Style"/> is
    /// Arrow (<c>--></c>), Dotted (<c>-.-></c>) or Thick (<c>==></c>); null for links without an
    /// arrowhead or with another one (<c>---</c>, <c>--o</c>, <c>--x</c>, <c>~~~</c>).
    /// <paramref name="Label"/> is the edge text with surrounding quotes removed (null when absent).
    /// </summary>
    internal sealed record FlowLink(int Start, int End, string Text, CanvasEdgeStyle? Style, string? Label, bool Bidirectional);

    /// <summary>
    /// A statement: a chain <c>G0 L1 G1 L2 G2 …</c> where each <c>Gi</c> is an <c>&amp;</c>-separated
    /// node group and each <c>Li</c> a link, so <c>Links.Count == Groups.Count - 1</c>. Edges are every
    /// <c>(a in G[i-1]) × (b in G[i])</c>. A single group is a standalone node statement.
    /// <paramref name="Start"/>/<paramref name="End"/> are the columns of its first and after its last token.
    /// </summary>
    internal sealed record FlowStatement(int Line, int Start, int End, IReadOnlyList<IReadOnlyList<FlowNodeRef>> Groups, IReadOnlyList<FlowLink> Links);

    /// <summary>
    /// One edge in Mermaid's order. <paramref name="Ordinal"/> is the 0-based global edge index of
    /// the block (what <c>linkStyle N</c> refers to); <paramref name="Occurrence"/> counts earlier
    /// edges with the same <paramref name="From"/> → <paramref name="To"/>.
    /// </summary>
    internal sealed record FlowEdge(string From, string To, CanvasEdgeStyle? Style, string? Label, int Line,
                                    int StatementIndex, int LinkIndex, int Ordinal, int Occurrence);

    /// <summary>
    /// A parsed flowchart block. <paramref name="Declarations"/> maps an id to its first shaped
    /// occurrence; <paramref name="AllIds"/> holds node ids, subgraph ids and every id named by
    /// <c>class</c>, <c>classDef</c>, <c>style</c> and <c>click</c> lines (what a new id must avoid).
    /// </summary>
    internal sealed record FlowchartModel(DiagramBlock Block, IReadOnlyList<FlowchartLine> Lines,
                                          IReadOnlyList<FlowStatement> Statements, IReadOnlyList<FlowEdge> Edges,
                                          IReadOnlyDictionary<string, FlowNodeRef> Declarations,
                                          IReadOnlySet<string> AllIds)
    {
        /// <summary>Ids used as nodes in statements, in first-seen order (may include subgraph ids used as edge ends).</summary>
        public IReadOnlyList<string> NodeIds { get; init; } = Array.Empty<string>();

        /// <summary>Ids of the block's subgraphs (<c>subgraph id [Title]</c>, or the title itself).</summary>
        public IReadOnlySet<string> SubgraphIds { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>True when <paramref name="id"/> is used as a node and is not a subgraph.</summary>
        public bool IsNode(string? id) => id != null && !SubgraphIds.Contains(id) && NodeIds.Contains(id, StringComparer.Ordinal);

        /// <summary>The line record for 1-based document <paramref name="line"/>; null outside the block.</summary>
        public FlowchartLine? GetLine(int line) => Lines.FirstOrDefault(l => l.Line == line);
    }

    /// <summary>
    /// Line-based flowchart tokenizer with an edge model, shared by the canvas editor and the
    /// diagram diff. It uses the same shape table and link regexes as the private tokenizer of
    /// <see cref="MermaidElementLocator"/> (kept in sync; a test checks both find the same node
    /// ids). Statements split on <c>;</c> (outside shapes and link labels), <c>%%</c> ends a line,
    /// <c>A@{ … }</c> is a node without a shape and <c>:::cls</c> is part of the node token.
    /// </summary>
    internal static class FlowchartStatementParser
    {
        // Keep in sync with MermaidElementLocator (FlowchartSkip, SubgraphLine, LinkWithText, LinkPlain, Shapes)
        private static readonly Regex DirectiveLine = new(
            @"^(classDef|class|style|linkStyle|click|direction|accTitle|accDescr|title)\b", RegexOptions.Compiled);

        private static readonly Regex SubgraphLine = new(@"^(?<lead>\s*subgraph\s+)(?<rest>.*?)\s*$", RegexOptions.Compiled);

        private static readonly Regex LinkWithText = new(
            @"\G(?:--|==|-\.)(?![-=.>])\s*(?<text>[^|]+?)\s*(?:-{2,}|={2,}|\.+-)(?:>|[ox](?!\w))?", RegexOptions.Compiled);

        private static readonly Regex LinkPlain = new(
            @"\G<?(?:-{2,}|={2,}|-\.+-|~{3,})(?:>|[ox](?!\w))?(?:\s*\|[^|]*\|)?", RegexOptions.Compiled);

        private static readonly (string Open, string[] Close)[] Shapes =
        {
            ("(((", new[] { ")))" }), ("((", new[] { "))" }), ("([", new[] { "])" }), ("[[", new[] { "]]" }),
            ("[(", new[] { ")]" }), ("{{", new[] { "}}" }), ("[/", new[] { "/]", "\\]" }), ("[\\", new[] { "\\]", "/]" }),
            ("[", new[] { "]" }), ("(", new[] { ")" }), ("{", new[] { "}" }), (">", new[] { "]" })
        };

        private static readonly Regex AccDescrBlock = new(@"^accDescr\s*\{", RegexOptions.Compiled);

        private static readonly Regex DirectiveIds = new(@"^(?<kw>classDef|class|style|click)\s+(?<list>[^\s]+)(?:\s+(?<rest>\S+))?", RegexOptions.Compiled);

        /// <summary>
        /// Parses <paramref name="block"/> of <paramref name="lines"/> (the document split with
        /// <see cref="MarkdownFenceScanner.SplitLines(string?)"/>). Null when the block is not a
        /// flowchart or has no header line.
        /// </summary>
        public static FlowchartModel? Parse(string[] lines, DiagramBlock block)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            if (block == null) throw new ArgumentNullException(nameof(block));
            if (block.Type != "flowchart" || block.HeaderLine <= 0 || block.HeaderLine > lines.Length) return null;

            var builder = new Builder();
            var lastLine = System.Math.Min(block.ContentEndLine, lines.Length);
            var inAccDescr = false;

            for (var lineNumber = block.ContentStartLine; lineNumber <= lastLine; lineNumber++)
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();

                if (lineNumber < block.HeaderLine)
                {
                    builder.Lines.Add(new FlowchartLine(lineNumber, trimmed.Length == 0 ? FlowchartLineKind.Blank : FlowchartLineKind.Comment, line));
                    continue;
                }

                if (lineNumber == block.HeaderLine)
                {
                    builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.Header, line));
                    // "graph TD; A-->B": statements after the header on the same line
                    var semicolon = line.IndexOf(';');
                    if (semicolon >= 0) ParseStatements(line, semicolon + 1, lineNumber, builder);
                    continue;
                }

                if (inAccDescr)
                {
                    builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.Directive, line));
                    if (trimmed.Contains('}')) inAccDescr = false;
                    continue;
                }

                if (trimmed.Length == 0) { builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.Blank, line)); continue; }
                if (trimmed.StartsWith("%%", StringComparison.Ordinal)) { builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.Comment, line)); continue; }

                var code = StripComment(trimmed).TrimEnd();
                if (code == "end" || code.StartsWith("end;", StringComparison.Ordinal))
                {
                    builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.SubgraphEnd, line));
                    continue;
                }

                if (DirectiveLine.IsMatch(trimmed))
                {
                    builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.Directive, line));
                    if (AccDescrBlock.IsMatch(trimmed) && !trimmed.Contains('}')) inAccDescr = true;
                    CollectDirectiveIds(code, builder);
                    continue;
                }

                if (code == "subgraph" || Regex.IsMatch(trimmed, @"^subgraph\s"))
                {
                    builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.SubgraphStart, line));
                    var subgraph = SubgraphLine.Match(line);
                    if (subgraph.Success) ParseSubgraph(line, subgraph, builder);
                    continue;
                }

                builder.Lines.Add(new FlowchartLine(lineNumber, FlowchartLineKind.Statement, line));
                ParseStatements(line, 0, lineNumber, builder);
            }

            return builder.Build(block);
        }

        /// <summary>Column of the <c>%%</c> comment that ends a statement line (outside shapes and link labels); -1 when none.</summary>
        internal static int FindCommentStart(string line, IEnumerable<FlowStatement> statementsOnLine)
        {
            if (line == null) return -1;
            var from = 0;
            foreach (var statement in statementsOnLine) from = System.Math.Max(from, statement.End);
            return from <= line.Length ? line.IndexOf("%%", from, StringComparison.Ordinal) : -1;
        }

        #region Statements

        private static void ParseStatements(string line, int start, int lineNumber, Builder builder)
        {
            var chain = new ChainBuilder(lineNumber);
            var pos = start;
            var pendingAmp = false;

            while (pos < line.Length)
            {
                var c = line[pos];
                if (char.IsWhiteSpace(c)) { pos++; continue; }
                if (c == ';') { chain.Flush(builder); pendingAmp = false; pos++; continue; }
                if (c == '&') { pendingAmp = true; pos++; continue; }
                if (c == '%' && pos + 1 < line.Length && line[pos + 1] == '%') break;

                if (c is '-' or '=' or '.' or '~' or '<')
                {
                    var withText = true;
                    var link = LinkWithText.Match(line, pos);
                    if (!link.Success) { link = LinkPlain.Match(line, pos); withText = false; }
                    if (link.Success && link.Length > 0)
                    {
                        chain.AddLink(ToLink(link, withText));
                        pendingAmp = false;
                        pos += link.Length;
                    }
                    else
                    {
                        pos++;
                    }
                    continue;
                }

                if (!IsIdChar(c)) { pos++; continue; }

                var node = ReadNode(line, ref pos);
                // "A B": two nodes without & or a link start a new statement
                if (chain.HasCurrentNodes && !pendingAmp) chain.Flush(builder);
                chain.AddNode(node);
                builder.SeeNode(node);
                pendingAmp = false;
            }
            chain.Flush(builder);
        }

        private static FlowNodeRef ReadNode(string line, ref int pos)
        {
            var idStart = pos;
            while (pos < line.Length && (IsIdChar(line[pos])
                || ((line[pos] == '-' || line[pos] == '.') && pos + 1 < line.Length && IsIdChar(line[pos + 1]) && pos > idStart)))
            {
                pos++;
            }
            var id = line.Substring(idStart, pos - idStart);

            string? attributes = null;
            string? shapeOpen = null, shapeClose = null, label = null;
            int shapeStart = -1, shapeEnd = -1;
            var quoted = false;

            // Mermaid 11 "A@{ shape: … }": kept verbatim, no shape delimiters
            if (pos + 1 < line.Length && line[pos] == '@' && line[pos + 1] == '{')
            {
                var close = line.IndexOf('}', pos);
                var end = close < 0 ? line.Length : close + 1;
                attributes = line.Substring(pos, end - pos);
                pos = end;
            }
            else
            {
                foreach (var (open, closes) in Shapes)
                {
                    if (string.CompareOrdinal(line, pos, open, 0, open.Length) != 0) continue;
                    if (TryReadShapeLabel(line, pos, open, closes, out var shape))
                    {
                        shapeOpen = open;
                        shapeClose = shape.Close;
                        shapeStart = pos;
                        shapeEnd = shape.End;
                        label = shape.Label;
                        quoted = shape.Quoted;
                        pos = shape.End;
                    }
                    break;
                }
            }

            string? classSuffix = null;
            if (pos + 2 < line.Length && line[pos] == ':' && line[pos + 1] == ':' && line[pos + 2] == ':')
            {
                var suffixStart = pos;
                pos += 3;
                while (pos < line.Length && (IsIdChar(line[pos]) || line[pos] == '-')) pos++;
                classSuffix = line.Substring(suffixStart, pos - suffixStart);
            }

            return new FlowNodeRef(id, idStart, pos, shapeOpen, shapeClose, shapeStart, shapeEnd, label, quoted, classSuffix)
            {
                Attributes = attributes
            };
        }

        private static FlowLink ToLink(Match match, bool withText)
        {
            var text = match.Value;
            if (withText)
            {
                var label = Unquote(match.Groups["text"].Value.Trim());
                var arrowhead = text.EndsWith('>');
                CanvasEdgeStyle? style = !arrowhead ? null
                    : text.StartsWith("==", StringComparison.Ordinal) ? CanvasEdgeStyle.Thick
                    : text.StartsWith("-.", StringComparison.Ordinal) ? CanvasEdgeStyle.Dotted
                    : CanvasEdgeStyle.Arrow;
                return new FlowLink(match.Index, match.Index + match.Length, text, style, label.Length == 0 ? null : label, false);
            }

            var pipe = text.IndexOf('|');
            var arrow = (pipe < 0 ? text : text.Substring(0, pipe)).Trim();
            string? pipeLabel = null;
            if (pipe >= 0)
            {
                var closePipe = text.LastIndexOf('|');
                var inner = Unquote(text.Substring(pipe + 1, System.Math.Max(0, closePipe - pipe - 1)).Trim());
                pipeLabel = inner.Length == 0 ? null : inner;
            }

            CanvasEdgeStyle? plainStyle = null;
            if (!arrow.Contains('~') && arrow.EndsWith('>'))
            {
                plainStyle = arrow.Contains('=') ? CanvasEdgeStyle.Thick
                    : arrow.Contains('.') ? CanvasEdgeStyle.Dotted
                    : CanvasEdgeStyle.Arrow;
            }
            var bidirectional = arrow.StartsWith('<') && arrow.EndsWith('>');
            return new FlowLink(match.Index, match.Index + match.Length, text, plainStyle, pipeLabel, bidirectional);
        }

        private static string Unquote(string value) =>
            value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value.Substring(1, value.Length - 2) : value;

        private readonly record struct ShapeLabel(int LabelStart, int LabelLength, string Label, bool Quoted, string Close, int End);

        /// <summary>Reads the label of a shape that opens at <paramref name="openCol"/>; End is the column after the closer.</summary>
        private static bool TryReadShapeLabel(string line, int openCol, string open, string[] closes, out ShapeLabel shape)
        {
            shape = default;
            var inner = openCol + open.Length;
            var probe = inner;
            while (probe < line.Length && line[probe] == ' ') probe++;

            if (probe < line.Length && line[probe] == '"')
            {
                var endQuote = line.IndexOf('"', probe + 1);
                if (endQuote < 0) return false;
                var after = endQuote + 1;
                while (after < line.Length && line[after] == ' ') after++;
                foreach (var close in closes)
                {
                    if (string.CompareOrdinal(line, after, close, 0, close.Length) == 0)
                    {
                        var label = line.Substring(probe + 1, endQuote - probe - 1);
                        shape = new ShapeLabel(probe + 1, label.Length, label, true, close, after + close.Length);
                        return true;
                    }
                }
                return false;
            }

            var best = -1;
            string? bestClose = null;
            foreach (var close in closes)
            {
                var index = line.IndexOf(close, inner, StringComparison.Ordinal);
                if (index >= 0 && (best < 0 || index < best)) { best = index; bestClose = close; }
            }
            if (best < 0 || bestClose == null) return false;

            var start = inner;
            var end = best;
            while (start < end && char.IsWhiteSpace(line[start])) start++;
            while (end > start && char.IsWhiteSpace(line[end - 1])) end--;
            shape = new ShapeLabel(start, end - start, line.Substring(start, end - start), false, bestClose, best + bestClose.Length);
            return true;
        }

        private static bool IsIdChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        #endregion

        #region Subgraphs and directives

        private static void ParseSubgraph(string line, Match match, Builder builder)
        {
            var restStart = match.Groups["rest"].Index;
            var rest = StripComment(match.Groups["rest"].Value).TrimEnd();
            if (rest.Length == 0) return;

            var bracket = Regex.Match(rest, @"^(?<id>[^\s\[""]+)\s*(?<open>\[)");
            if (bracket.Success && TryReadShapeLabel(line, restStart + bracket.Groups["open"].Index, "[", new[] { "]" }, out _))
            {
                builder.AddSubgraph(bracket.Groups["id"].Value);
                return;
            }

            // "subgraph Title words" / subgraph "Title": the title is also the id
            var title = rest;
            if (title.Length >= 2 && title[0] == '"' && title[^1] == '"') title = title.Substring(1, title.Length - 2);
            builder.AddSubgraph(title);
        }

        private static void CollectDirectiveIds(string code, Builder builder)
        {
            var match = DirectiveIds.Match(code);
            if (!match.Success) return;
            foreach (var id in match.Groups["list"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                builder.AllIds.Add(id);
            }
            // "class A,B cssName": the class name is reserved too, so a new node never shadows it
            if (match.Groups["kw"].Value == "class" && match.Groups["rest"].Success) builder.AllIds.Add(match.Groups["rest"].Value);
        }

        private static string StripComment(string text)
        {
            var index = text.IndexOf("%%", StringComparison.Ordinal);
            return index < 0 ? text : text.Substring(0, index);
        }

        #endregion

        #region Builders

        /// <summary>Collects the chain of one statement; flushing closes it (dropping a dangling trailing link).</summary>
        private sealed class ChainBuilder
        {
            private readonly int _line;
            private List<FlowNodeRef> _current = new();
            private List<IReadOnlyList<FlowNodeRef>> _groups = new();
            private List<FlowLink> _links = new();

            public ChainBuilder(int line) => _line = line;

            public bool HasCurrentNodes => _current.Count > 0;

            public void AddNode(FlowNodeRef node) => _current.Add(node);

            public void AddLink(FlowLink link)
            {
                // A link needs a left-hand group; a leading link or a second link in a row is ignored
                if (_current.Count == 0) return;
                _groups.Add(_current);
                _current = new List<FlowNodeRef>();
                _links.Add(link);
            }

            public void Flush(Builder builder)
            {
                if (_current.Count > 0) _groups.Add(_current);
                while (_links.Count > 0 && _links.Count >= _groups.Count) _links.RemoveAt(_links.Count - 1);

                if (_groups.Count > 0)
                {
                    var start = _groups[0][0].IdStart;
                    var end = _groups[^1][^1].End;
                    builder.AddStatement(new FlowStatement(_line, start, end, _groups, _links));
                }
                _current = new List<FlowNodeRef>();
                _groups = new List<IReadOnlyList<FlowNodeRef>>();
                _links = new List<FlowLink>();
            }
        }

        private sealed class Builder
        {
            public readonly List<FlowchartLine> Lines = new();
            public readonly List<FlowStatement> Statements = new();
            public readonly List<FlowEdge> Edges = new();
            public readonly Dictionary<string, FlowNodeRef> Declarations = new(StringComparer.Ordinal);
            public readonly HashSet<string> AllIds = new(StringComparer.Ordinal);
            public readonly List<string> NodeIds = new();
            private readonly HashSet<string> _nodeIdSet = new(StringComparer.Ordinal);
            public readonly HashSet<string> SubgraphIds = new(StringComparer.Ordinal);
            private readonly Dictionary<(string, string), int> _pairCounts = new();

            public void SeeNode(FlowNodeRef node)
            {
                AllIds.Add(node.Id);
                if (_nodeIdSet.Add(node.Id)) NodeIds.Add(node.Id);
                if (node.ShapeOpen != null && !Declarations.ContainsKey(node.Id)) Declarations[node.Id] = node;
            }

            public void AddSubgraph(string id)
            {
                SubgraphIds.Add(id);
                AllIds.Add(id);
            }

            public void AddStatement(FlowStatement statement)
            {
                var statementIndex = Statements.Count;
                Statements.Add(statement);
                for (var link = 0; link < statement.Links.Count; link++)
                {
                    var flowLink = statement.Links[link];
                    foreach (var from in statement.Groups[link])
                    {
                        foreach (var to in statement.Groups[link + 1])
                        {
                            _pairCounts.TryGetValue((from.Id, to.Id), out var occurrence);
                            _pairCounts[(from.Id, to.Id)] = occurrence + 1;
                            Edges.Add(new FlowEdge(from.Id, to.Id, flowLink.Style, flowLink.Label, statement.Line,
                                statementIndex, link, Edges.Count, occurrence));
                        }
                    }
                }
            }

            public FlowchartModel Build(DiagramBlock block) =>
                new(block, Lines, Statements, Edges, Declarations, AllIds)
                {
                    NodeIds = NodeIds,
                    SubgraphIds = SubgraphIds
                };
        }

        #endregion
    }
}
