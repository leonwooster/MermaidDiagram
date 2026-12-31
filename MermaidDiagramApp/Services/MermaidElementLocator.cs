using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One Mermaid diagram of a document. All line numbers are 1-based document lines.
    /// For a Markdown fence, <paramref name="FenceLine"/> is the opening fence line; for a
    /// <c>.mmd</c> file (the whole file is the diagram) it is 0. <paramref name="Type"/> is the
    /// normalised diagram type (<c>flowchart</c>, <c>sequence</c>, <c>class</c>, <c>state</c>,
    /// <c>er</c>, …, or <c>diagram</c> when unknown).
    /// </summary>
    public sealed record DiagramBlock(int Index, int FenceLine, int ContentStartLine, int ContentEndLine, string Type)
    {
        /// <summary>Line of the diagram keyword (<c>graph TD</c>, <c>sequenceDiagram</c>, …); 0 when the block has none.</summary>
        public int HeaderLine { get; init; }

        /// <summary>Closing fence line of a Markdown block; null for an unclosed fence or a <c>.mmd</c> file.</summary>
        public int? CloseFenceLine { get; init; }

        public bool IsMarkdownFence => FenceLine > 0;
    }

    /// <summary>
    /// An inspectable element of a diagram. <paramref name="Kind"/> is <c>node</c>, <c>subgraph</c>,
    /// <c>participant</c>, <c>actor</c>, <c>state</c>, <c>class</c> or <c>entity</c>;
    /// <paramref name="Line"/> is its declaration line (1-based); <paramref name="Label"/> is the
    /// displayed text (the id when there is no explicit label).
    /// </summary>
    public sealed record DiagramElement(int DiagramIndex, string Id, string Kind, int Line, string Label, string Type);

    /// <summary>
    /// Where an element is declared in the source. <paramref name="Line"/> is 1-based;
    /// <paramref name="LabelStart"/> is the 0-based column of the label text on that line (the id
    /// token when the element has no explicit label) and <paramref name="LabelLength"/> its length.
    /// <paramref name="DeclarationKind"/> says how it was declared (see the <c>Declaration*</c>
    /// constants of <see cref="MermaidElementLocator"/>); the edit service picks its rule from it.
    /// </summary>
    public sealed record ElementLocation(
        int Line,
        int LabelStart,
        int LabelLength,
        string DiagramType,
        DiagramBlock Block,
        string DeclarationKind)
    {
        public string Id { get; init; } = string.Empty;

        public string Kind { get; init; } = string.Empty;

        public string Label { get; init; } = string.Empty;

        /// <summary>False when the element only has its id (implicit / bare declaration).</summary>
        public bool HasExplicitLabel { get; init; }

        /// <summary>True when the label is written inside double quotes.</summary>
        public bool IsQuoted { get; init; }

        /// <summary>Shape delimiters of a flowchart node / bracketed subgraph title (e.g. <c>((</c> / <c>))</c>); null otherwise.</summary>
        public string? ShapeOpen { get; init; }

        public string? ShapeClose { get; init; }

        /// <summary>Column of <see cref="ShapeOpen"/> and the column just after <see cref="ShapeClose"/> (-1 when there is no shape).</summary>
        public int ShapeStart { get; init; } = -1;

        public int ShapeEnd { get; init; } = -1;

        /// <summary>0-based column of the id token on <see cref="Line"/> (-1 when the id is not on that line).</summary>
        public int IdStart { get; init; } = -1;

        /// <summary>
        /// Offset of the label start in the document as <c>string.Join("\n", lines)</c> (the editor
        /// convention used by Find &amp; Replace), for <c>SetSelection(offset, LabelLength)</c>.
        /// </summary>
        public int GetAbsoluteOffset(string? text) => MermaidElementLocator.GetLineStartOffset(text, Line) + LabelStart;
    }

    /// <summary>
    /// Finds the diagrams of a document and the source lines that declare their elements
    /// (flowchart nodes and subgraphs, sequence participants / actors, states, classes and ER
    /// entities) for the click-to-jump Diagram Inspector. Pure and line-based: CRLF, tilde fences,
    /// front matter and <c>%%{init}%%</c> directives are handled; unsupported diagram types simply
    /// have no elements.
    /// </summary>
    public static class MermaidElementLocator
    {
        public const string DeclarationShape = "shape";
        public const string DeclarationBare = "bare";
        public const string DeclarationSubgraphBracket = "subgraphBracket";
        public const string DeclarationSubgraphTitle = "subgraphTitle";
        public const string DeclarationParticipantAs = "participantAs";
        public const string DeclarationParticipant = "participant";
        public const string DeclarationImplicit = "implicit";
        public const string DeclarationStateAlias = "stateAlias";
        public const string DeclarationStateDescription = "stateDescription";
        public const string DeclarationClassLabel = "classLabel";
        public const string DeclarationEntityAlias = "entityAlias";

        private static readonly Dictionary<string, string> TypeKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            ["graph"] = "flowchart", ["flowchart"] = "flowchart", ["flowchart-elk"] = "flowchart",
            ["sequenceDiagram"] = "sequence",
            ["classDiagram"] = "class", ["classDiagram-v2"] = "class",
            ["stateDiagram"] = "state", ["stateDiagram-v2"] = "state",
            ["erDiagram"] = "er",
            ["gantt"] = "gantt", ["pie"] = "pie", ["mindmap"] = "mindmap", ["journey"] = "journey",
            ["gitGraph"] = "git", ["timeline"] = "timeline", ["quadrantChart"] = "quadrant",
            ["requirementDiagram"] = "requirement"
        };

        #region Blocks

        /// <summary>
        /// The diagrams of a document: every <c>```mermaid</c> / <c>~~~mermaid</c> fence of a Markdown
        /// document, or the whole text of a Mermaid file (when it has any non-blank line).
        /// </summary>
        public static IReadOnlyList<DiagramBlock> EnumerateBlocks(string? text, bool isMarkdown)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            return EnumerateBlocks(lines, isMarkdown);
        }

        private static List<DiagramBlock> EnumerateBlocks(string[] lines, bool isMarkdown)
        {
            var blocks = new List<DiagramBlock>();
            if (isMarkdown)
            {
                foreach (var fence in MarkdownFenceScanner.Scan(lines))
                {
                    if (!fence.IsMermaid) continue;
                    var header = FindHeaderLine(lines, fence.ContentStartLine, fence.ContentEndLine);
                    blocks.Add(new DiagramBlock(blocks.Count, fence.OpenLine, fence.ContentStartLine, fence.ContentEndLine, DetectType(lines, header))
                    {
                        HeaderLine = header,
                        CloseFenceLine = fence.CloseLine
                    });
                }
                return blocks;
            }

            if (lines.All(string.IsNullOrWhiteSpace)) return blocks;
            var last = lines.Length;
            while (last > 1 && string.IsNullOrWhiteSpace(lines[last - 1])) last--;
            var mmdHeader = FindHeaderLine(lines, 1, last);
            blocks.Add(new DiagramBlock(0, 0, 1, last, DetectType(lines, mmdHeader)) { HeaderLine = mmdHeader });
            return blocks;
        }

        /// <summary>
        /// First significant line in [<paramref name="start"/>, <paramref name="end"/>] (1-based):
        /// skips blank lines, <c>%%</c> comments, (multi-line) <c>%%{init}%%</c> directives and a
        /// leading <c>---</c> front matter block. 0 when there is none.
        /// </summary>
        private static int FindHeaderLine(string[] lines, int start, int end)
        {
            var i = start;
            var first = true;
            while (i <= end && i <= lines.Length)
            {
                var trimmed = lines[i - 1].Trim();
                if (trimmed.Length == 0) { i++; continue; }

                if (first && trimmed == "---")
                {
                    first = false;
                    var close = i + 1;
                    while (close <= end && lines[close - 1].Trim() != "---") close++;
                    i = close + 1;
                    continue;
                }
                first = false;

                if (trimmed.StartsWith("%%{", StringComparison.Ordinal) && !trimmed.Contains("}%%", StringComparison.Ordinal))
                {
                    while (i <= end && !lines[i - 1].Contains("}%%", StringComparison.Ordinal)) i++;
                    i++;
                    continue;
                }
                if (trimmed.StartsWith("%%", StringComparison.Ordinal)) { i++; continue; }
                return i;
            }
            return 0;
        }

        private static string DetectType(string[] lines, int headerLine)
        {
            if (headerLine <= 0) return "diagram";
            var keyword = Regex.Match(lines[headerLine - 1].Trim(), @"^[A-Za-z0-9\-]+").Value;
            if (TypeKeywords.TryGetValue(keyword, out var type)) return type;
            if (keyword.StartsWith("C4", StringComparison.Ordinal)) return "c4";
            var bare = Regex.Replace(keyword, "-(beta|v2)$", string.Empty, RegexOptions.IgnoreCase).ToLowerInvariant();
            return bare is "sankey" or "xychart" or "block" or "packet" or "architecture" or "kanban" or "radar" ? bare : "diagram";
        }

        #endregion

        #region Elements

        /// <summary>Every inspectable element of every diagram, in document order (per diagram, first-seen order).</summary>
        public static IReadOnlyList<DiagramElement> EnumerateElements(string? text, bool isMarkdown)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            var result = new List<DiagramElement>();
            foreach (var block in EnumerateBlocks(lines, isMarkdown))
            {
                foreach (var info in ParseBlock(lines, block))
                {
                    result.Add(new DiagramElement(block.Index, info.Id, info.Kind, info.DeclLine, info.Label, block.Type));
                }
            }
            return result;
        }

        /// <summary>
        /// Re-resolves an element against the current text: the declaration of
        /// <paramref name="id"/> in diagram <paramref name="diagramIndex"/> (0-based). The kind is
        /// a hint (participant and actor are interchangeable; null or empty matches any kind).
        /// Null when the diagram or element no longer exists.
        /// </summary>
        public static ElementLocation? Locate(string? text, int diagramIndex, string? id, string? kind)
        {
            if (string.IsNullOrEmpty(id) || diagramIndex < 0) return null;

            var lines = MarkdownFenceScanner.SplitLines(text);
            var blocks = EnumerateBlocks(lines, isMarkdown: true);
            if (blocks.Count == 0) blocks = EnumerateBlocks(lines, isMarkdown: false);
            return Locate(lines, blocks, diagramIndex, id, kind);
        }

        /// <summary>As <see cref="Locate(string?, int, string?, string?)"/>, with the document kind stated explicitly.</summary>
        public static ElementLocation? Locate(string? text, bool isMarkdown, int diagramIndex, string? id, string? kind)
        {
            if (string.IsNullOrEmpty(id) || diagramIndex < 0) return null;
            var lines = MarkdownFenceScanner.SplitLines(text);
            return Locate(lines, EnumerateBlocks(lines, isMarkdown), diagramIndex, id, kind);
        }

        private static ElementLocation? Locate(string[] lines, List<DiagramBlock> blocks, int diagramIndex, string id, string? kind)
        {
            if (diagramIndex >= blocks.Count) return null;
            var block = blocks[diagramIndex];
            var infos = ParseBlock(lines, block);
            var match = infos.FirstOrDefault(i => i.Id == id && KindMatches(i.Kind, kind))
                ?? infos.FirstOrDefault(i => i.Id == id);
            if (match == null) return null;

            return new ElementLocation(match.DeclLine, match.LabelStart, match.LabelLength, block.Type, block, match.DeclKind)
            {
                Id = match.Id,
                Kind = match.Kind,
                Label = match.Label,
                HasExplicitLabel = match.HasLabel,
                IsQuoted = match.Quoted,
                ShapeOpen = match.ShapeOpen,
                ShapeClose = match.ShapeClose,
                ShapeStart = match.ShapeStart,
                ShapeEnd = match.ShapeEnd,
                IdStart = match.IdStart
            };
        }

        private static bool KindMatches(string actual, string? wanted)
        {
            if (string.IsNullOrEmpty(wanted)) return true;
            if (string.Equals(actual, wanted, StringComparison.OrdinalIgnoreCase)) return true;
            return actual is "participant" or "actor" && wanted is "participant" or "actor";
        }

        /// <summary>
        /// The render payload's <c>inspectMap</c>:
        /// <c>[{"d":0,"id":"A","kind":"node","line":5,"label":"Start","type":"flowchart"}, …]</c>
        /// (default System.Text.Json encoder, safe to splice into a script).
        /// </summary>
        public static string SerializeInspectMap(string? text, bool isMarkdown)
        {
            var items = EnumerateElements(text, isMarkdown)
                .Select(e => new InspectMapItem(e.DiagramIndex, e.Id, e.Kind, e.Line, e.Label, e.Type))
                .ToList();
            return JsonSerializer.Serialize(items);
        }

        private sealed record InspectMapItem(
            [property: JsonPropertyName("d")] int D,
            [property: JsonPropertyName("id")] string Id,
            [property: JsonPropertyName("kind")] string Kind,
            [property: JsonPropertyName("line")] int Line,
            [property: JsonPropertyName("label")] string Label,
            [property: JsonPropertyName("type")] string Type);

        /// <summary>Offset of the start of 1-based <paramref name="line"/> in <c>string.Join("\n", lines)</c>.</summary>
        public static int GetLineStartOffset(string? text, int line)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            var offset = 0;
            for (var i = 0; i < line - 1 && i < lines.Length; i++) offset += lines[i].Length + 1;
            return offset;
        }

        #endregion

        #region Parsing

        private sealed class ElementInfo
        {
            public string Id = string.Empty;
            public string Kind = string.Empty;
            public int DeclLine;
            public int LabelStart;
            public int LabelLength;
            public string Label = string.Empty;
            public bool HasLabel;
            public bool Quoted;
            public string DeclKind = DeclarationBare;
            public string? ShapeOpen;
            public string? ShapeClose;
            public int ShapeStart = -1;
            public int ShapeEnd = -1;
            public int IdStart = -1;
        }

        /// <summary>Elements of one block in first-seen order; each id's declaration is its first labelled occurrence.</summary>
        private sealed class ElementCollector
        {
            private readonly List<ElementInfo> _items = new();
            private readonly Dictionary<string, ElementInfo> _byId = new(StringComparer.Ordinal);

            public List<ElementInfo> Items => _items;

            /// <summary>An occurrence without a label: registers the id the first time it is seen.</summary>
            public void Seen(string id, string kind, int line, int idStart)
            {
                if (_byId.ContainsKey(id)) return;
                var info = new ElementInfo
                {
                    Id = id, Kind = kind, DeclLine = line, LabelStart = System.Math.Max(0, idStart), LabelLength = id.Length,
                    Label = id, IdStart = idStart, DeclKind = DeclarationBare
                };
                _byId[id] = info;
                _items.Add(info);
            }

            /// <summary>A declaring occurrence; replaces an earlier unlabelled one, never an earlier labelled one.</summary>
            public void Declared(ElementInfo info)
            {
                if (_byId.TryGetValue(info.Id, out var existing))
                {
                    // The first labelled occurrence wins; an earlier explicit unlabelled declaration beats a later one
                    if (existing.HasLabel) return;
                    if (!info.HasLabel && existing.DeclKind != DeclarationBare) return;
                    var index = _items.IndexOf(existing);
                    _items[index] = info;
                    _byId[info.Id] = info;
                    return;
                }
                _byId[info.Id] = info;
                _items.Add(info);
            }
        }

        private static List<ElementInfo> ParseBlock(string[] lines, DiagramBlock block)
        {
            var collector = new ElementCollector();
            if (block.HeaderLine <= 0) return collector.Items;

            switch (block.Type)
            {
                case "flowchart": ParseFlowchart(lines, block, collector); break;
                case "sequence": ParseSequence(lines, block, collector); break;
                case "state": ParseState(lines, block, collector); break;
                case "class": ParseClass(lines, block, collector); break;
                case "er": ParseEr(lines, block, collector); break;
            }
            return collector.Items;
        }

        private static IEnumerable<int> BodyLines(DiagramBlock block)
        {
            for (var line = block.HeaderLine + 1; line <= block.ContentEndLine; line++) yield return line;
        }

        private static bool IsComment(string trimmed) => trimmed.StartsWith("%%", StringComparison.Ordinal);

        #region Flowchart

        private static readonly Regex FlowchartSkip = new(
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

        private static void ParseFlowchart(string[] lines, DiagramBlock block, ElementCollector collector)
        {
            // "graph TD; A-->B": statements after the header on the same line
            var headerText = lines[block.HeaderLine - 1];
            var semicolon = headerText.IndexOf(';');
            if (semicolon >= 0) ParseFlowchartStatement(headerText, semicolon + 1, block.HeaderLine, collector);

            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || IsComment(trimmed)) continue;
                if (trimmed == "end" || trimmed.StartsWith("end;", StringComparison.Ordinal) || FlowchartSkip.IsMatch(trimmed)) continue;

                var subgraph = SubgraphLine.Match(line);
                if (subgraph.Success && Regex.IsMatch(trimmed, @"^subgraph\s")) { ParseSubgraph(line, subgraph, lineNumber, collector); continue; }

                ParseFlowchartStatement(line, 0, lineNumber, collector);
            }
        }

        private static void ParseSubgraph(string line, Match match, int lineNumber, ElementCollector collector)
        {
            var restStart = match.Groups["rest"].Index;
            var rest = match.Groups["rest"].Value;
            if (rest.Length == 0) return;

            var bracket = Regex.Match(rest, @"^(?<id>[^\s\[""]+)\s*(?<open>\[)");
            if (bracket.Success)
            {
                var openCol = restStart + bracket.Groups["open"].Index;
                if (TryReadShapeLabel(line, openCol, "[", new[] { "]" }, out var shape))
                {
                    collector.Declared(new ElementInfo
                    {
                        Id = bracket.Groups["id"].Value, Kind = "subgraph", DeclLine = lineNumber,
                        LabelStart = shape.LabelStart, LabelLength = shape.LabelLength, Label = shape.Label,
                        HasLabel = true, Quoted = shape.Quoted, DeclKind = DeclarationSubgraphBracket,
                        ShapeOpen = "[", ShapeClose = shape.Close, ShapeStart = openCol, ShapeEnd = shape.End,
                        IdStart = restStart
                    });
                    return;
                }
            }

            // "subgraph Title words" / subgraph "Title": the title is also the id
            var title = rest;
            var titleStart = restStart;
            var quoted = false;
            if (title.Length >= 2 && title[0] == '"' && title[^1] == '"')
            {
                title = title.Substring(1, title.Length - 2);
                titleStart++;
                quoted = true;
            }
            collector.Declared(new ElementInfo
            {
                Id = title, Kind = "subgraph", DeclLine = lineNumber, LabelStart = titleStart, LabelLength = title.Length,
                Label = title, HasLabel = true, Quoted = quoted, DeclKind = DeclarationSubgraphTitle, IdStart = titleStart
            });
        }

        private static void ParseFlowchartStatement(string line, int start, int lineNumber, ElementCollector collector)
        {
            var pos = start;
            while (pos < line.Length)
            {
                var c = line[pos];
                if (char.IsWhiteSpace(c) || c == '&' || c == ';') { pos++; continue; }
                if (c == '%' && pos + 1 < line.Length && line[pos + 1] == '%') return;

                if (c is '-' or '=' or '.' or '~' or '<')
                {
                    var link = LinkWithText.Match(line, pos);
                    if (!link.Success) link = LinkPlain.Match(line, pos);
                    pos = link.Success && link.Length > 0 ? pos + link.Length : pos + 1;
                    continue;
                }

                if (!IsIdChar(c)) { pos++; continue; }

                var idStart = pos;
                while (pos < line.Length && (IsIdChar(line[pos])
                    || ((line[pos] == '-' || line[pos] == '.') && pos + 1 < line.Length && IsIdChar(line[pos + 1]) && pos > idStart)))
                {
                    pos++;
                }
                var id = line.Substring(idStart, pos - idStart);

                // Mermaid 11 "A@{ shape: … }": skip the attribute block
                if (pos + 1 < line.Length && line[pos] == '@' && line[pos + 1] == '{')
                {
                    var close = line.IndexOf('}', pos);
                    pos = close < 0 ? line.Length : close + 1;
                    collector.Seen(id, "node", lineNumber, idStart);
                    continue;
                }

                var declared = false;
                foreach (var (open, closes) in Shapes)
                {
                    if (string.CompareOrdinal(line, pos, open, 0, open.Length) != 0) continue;
                    if (TryReadShapeLabel(line, pos, open, closes, out var shape))
                    {
                        collector.Declared(new ElementInfo
                        {
                            Id = id, Kind = "node", DeclLine = lineNumber, LabelStart = shape.LabelStart,
                            LabelLength = shape.LabelLength, Label = shape.Label, HasLabel = true, Quoted = shape.Quoted,
                            DeclKind = DeclarationShape, ShapeOpen = open, ShapeClose = shape.Close,
                            ShapeStart = pos, ShapeEnd = shape.End, IdStart = idStart
                        });
                        pos = shape.End;
                        declared = true;
                    }
                    break;
                }
                if (!declared) collector.Seen(id, "node", lineNumber, idStart);

                // :::cssClass
                if (pos + 2 < line.Length && line[pos] == ':' && line[pos + 1] == ':' && line[pos + 2] == ':')
                {
                    pos += 3;
                    while (pos < line.Length && (IsIdChar(line[pos]) || line[pos] == '-')) pos++;
                }
            }
        }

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

        #region Sequence

        private static readonly Regex ParticipantLine = new(
            @"^\s*(?:create\s+)?(?<kw>participant|actor)\s+(?<id>[^\s@]+)(?:@\{[^}]*\})?(?:\s+as\s+(?<label>.*?))?\s*$", RegexOptions.Compiled);

        private static readonly Regex MessageLine = new(
            @"^\s*(?<from>[\p{L}\p{N}_.]+)\s*(?:<<)?-{1,2}(?:>>|>|x|\))\s*[+\-]?\s*(?<to>[\p{L}\p{N}_.]+)\s*:", RegexOptions.Compiled);

        private static void ParseSequence(string[] lines, DiagramBlock block, ElementCollector collector)
        {
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || IsComment(trimmed)) continue;

                var participant = ParticipantLine.Match(line);
                if (participant.Success)
                {
                    var kind = participant.Groups["kw"].Value;
                    var idGroup = participant.Groups["id"];
                    var labelGroup = participant.Groups["label"];
                    var hasLabel = labelGroup.Success && labelGroup.Length > 0;
                    collector.Declared(new ElementInfo
                    {
                        Id = idGroup.Value, Kind = kind, DeclLine = lineNumber,
                        LabelStart = hasLabel ? labelGroup.Index : idGroup.Index,
                        LabelLength = hasLabel ? labelGroup.Length : idGroup.Length,
                        Label = hasLabel ? labelGroup.Value : idGroup.Value,
                        HasLabel = hasLabel,
                        DeclKind = hasLabel ? DeclarationParticipantAs : DeclarationParticipant,
                        IdStart = idGroup.Index
                    });
                    continue;
                }

                var message = MessageLine.Match(line);
                if (message.Success)
                {
                    foreach (var name in new[] { "from", "to" })
                    {
                        var group = message.Groups[name];
                        collector.Seen(group.Value, "participant", lineNumber, group.Index);
                    }
                }
            }

            foreach (var item in collector.Items)
            {
                if (item.DeclKind == DeclarationBare) item.DeclKind = DeclarationImplicit;
            }
        }

        #endregion

        #region State

        private static readonly Regex StateAlias = new(@"^\s*state\s+""(?<label>[^""]*)""\s+as\s+(?<id>[\w.\-]+)", RegexOptions.Compiled);
        private static readonly Regex StateDeclaration = new(@"^\s*state\s+(?<id>[\w.\-]+)", RegexOptions.Compiled);
        private static readonly Regex StateDescription = new(@"^\s*(?<id>[\w.\-]+)\s*:\s*(?<label>.*?)\s*$", RegexOptions.Compiled);
        private static readonly Regex StateTransition = new(
            @"^\s*(?<a>\[\*\]|[\w.\-]+?)\s*-->\s*(?<b>\[\*\]|[\w.\-]+)\s*(?::.*)?$", RegexOptions.Compiled);

        private static void ParseState(string[] lines, DiagramBlock block, ElementCollector collector)
        {
            var inNote = false;
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || IsComment(trimmed)) continue;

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
                if (Regex.IsMatch(trimmed, @"^(direction|classDef|class|style|accTitle|accDescr|title)\b") || trimmed is "}" or "--") continue;

                var alias = StateAlias.Match(line);
                if (alias.Success)
                {
                    var label = alias.Groups["label"];
                    collector.Declared(new ElementInfo
                    {
                        Id = alias.Groups["id"].Value, Kind = "state", DeclLine = lineNumber, LabelStart = label.Index,
                        LabelLength = label.Length, Label = label.Value, HasLabel = true, Quoted = true,
                        DeclKind = DeclarationStateAlias, IdStart = alias.Groups["id"].Index
                    });
                    continue;
                }

                var declaration = StateDeclaration.Match(line);
                if (declaration.Success)
                {
                    var idGroup = declaration.Groups["id"];
                    collector.Seen(idGroup.Value, "state", lineNumber, idGroup.Index);
                    continue;
                }

                if (!trimmed.Contains("-->", StringComparison.Ordinal))
                {
                    var description = StateDescription.Match(line);
                    if (description.Success && description.Groups["label"].Length > 0)
                    {
                        var label = description.Groups["label"];
                        collector.Declared(new ElementInfo
                        {
                            Id = description.Groups["id"].Value, Kind = "state", DeclLine = lineNumber, LabelStart = label.Index,
                            LabelLength = label.Length, Label = label.Value, HasLabel = true,
                            DeclKind = DeclarationStateDescription, IdStart = description.Groups["id"].Index
                        });
                    }
                    continue;
                }

                var transition = StateTransition.Match(line);
                if (!transition.Success) continue;
                foreach (var name in new[] { "a", "b" })
                {
                    var group = transition.Groups[name];
                    if (group.Value == "[*]") continue;
                    collector.Seen(group.Value, "state", lineNumber, group.Index);
                }
            }
        }

        #endregion

        #region Class

        private static readonly Regex ClassDeclaration = new(
            @"^\s*class\s+(?<id>[\w.\-]+)(?:~[^~]*~)?(?:\s*\[\s*""(?<label>[^""]*)""\s*\])?", RegexOptions.Compiled);

        private static readonly Regex ClassRelationship = new(
            @"^\s*(?<a>[\w.]+)(?:~[^~]*~)?\s*(?:""[^""]*""\s*)?(?:<\||\*|o|<)?(?:--|\.\.)(?:\|>|\*|o|>)?\s*(?:""[^""]*""\s*)?(?<b>[\w.]+)", RegexOptions.Compiled);

        private static readonly Regex ClassMember = new(@"^\s*(?<id>[\w.]+)\s*:", RegexOptions.Compiled);

        private static void ParseClass(string[] lines, DiagramBlock block, ElementCollector collector)
        {
            var bodyDepth = 0;
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || IsComment(trimmed)) continue;

                if (bodyDepth > 0)
                {
                    if (trimmed.StartsWith('}')) bodyDepth--;
                    continue;
                }

                var declaration = ClassDeclaration.Match(line);
                if (declaration.Success)
                {
                    var idGroup = declaration.Groups["id"];
                    var label = declaration.Groups["label"];
                    if (label.Success)
                    {
                        collector.Declared(new ElementInfo
                        {
                            Id = idGroup.Value, Kind = "class", DeclLine = lineNumber, LabelStart = label.Index,
                            LabelLength = label.Length, Label = label.Value, HasLabel = true, Quoted = true,
                            DeclKind = DeclarationClassLabel, IdStart = idGroup.Index
                        });
                    }
                    else
                    {
                        collector.Seen(idGroup.Value, "class", lineNumber, idGroup.Index);
                    }
                    if (trimmed.EndsWith('{')) bodyDepth++;
                    continue;
                }

                if (Regex.IsMatch(trimmed, @"^(note|classDef|cssClass|style|click|link|callback|direction|namespace|accTitle|accDescr|title)\b")
                    || trimmed.StartsWith("<<", StringComparison.Ordinal) || trimmed == "}")
                {
                    continue;
                }

                var relationship = ClassRelationship.Match(line);
                if (relationship.Success)
                {
                    foreach (var name in new[] { "a", "b" })
                    {
                        var group = relationship.Groups[name];
                        collector.Seen(group.Value, "class", lineNumber, group.Index);
                    }
                    continue;
                }

                var member = ClassMember.Match(line);
                if (member.Success) collector.Seen(member.Groups["id"].Value, "class", lineNumber, member.Groups["id"].Index);
            }
        }

        #endregion

        #region ER

        private static readonly Regex ErEntityRef = new(
            @"(?<id>[\w\-]+)(?:\[\s*(?:""(?<qlabel>[^""]*)""|(?<label>[^\]""]*?))\s*\])?", RegexOptions.Compiled);

        private static readonly Regex ErRelationship = new(
            @"^\s*(?<left>[\w\-]+(?:\[[^\]]*\])?)\s*[|}o{]{2}(?:--|\.\.)[|}o{]{2}\s*(?<right>[\w\-]+(?:\[[^\]]*\])?)", RegexOptions.Compiled);

        private static readonly Regex ErBlockOrStandalone = new(
            @"^\s*(?<ref>[\w\-]+(?:\[[^\]]*\])?)\s*(?<brace>\{)?\s*$", RegexOptions.Compiled);

        private static void ParseEr(string[] lines, DiagramBlock block, ElementCollector collector)
        {
            var inBlock = false;
            foreach (var lineNumber in BodyLines(block))
            {
                var line = lines[lineNumber - 1];
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || IsComment(trimmed)) continue;

                if (inBlock)
                {
                    if (trimmed.StartsWith('}')) inBlock = false;
                    continue;
                }
                if (Regex.IsMatch(trimmed, @"^(direction|classDef|class|style|accTitle|accDescr|title)\b")) continue;

                var relationship = ErRelationship.Match(line);
                if (relationship.Success)
                {
                    AddErEntity(line, relationship.Groups["left"].Index, lineNumber, collector);
                    AddErEntity(line, relationship.Groups["right"].Index, lineNumber, collector);
                    continue;
                }

                var standalone = ErBlockOrStandalone.Match(line);
                if (standalone.Success)
                {
                    AddErEntity(line, standalone.Groups["ref"].Index, lineNumber, collector);
                    if (standalone.Groups["brace"].Success) inBlock = true;
                }
            }
        }

        private static void AddErEntity(string line, int index, int lineNumber, ElementCollector collector)
        {
            var match = ErEntityRef.Match(line, index);
            if (!match.Success || match.Index != index) return;

            var id = match.Groups["id"];
            var label = match.Groups["qlabel"].Success ? match.Groups["qlabel"] : match.Groups["label"];
            if (label.Success && label.Length > 0)
            {
                collector.Declared(new ElementInfo
                {
                    Id = id.Value, Kind = "entity", DeclLine = lineNumber, LabelStart = label.Index, LabelLength = label.Length,
                    Label = label.Value, HasLabel = true, Quoted = match.Groups["qlabel"].Success,
                    DeclKind = DeclarationEntityAlias, IdStart = id.Index
                });
            }
            else
            {
                collector.Seen(id.Value, "entity", lineNumber, id.Index);
            }
        }

        #endregion

        #endregion
    }
}
