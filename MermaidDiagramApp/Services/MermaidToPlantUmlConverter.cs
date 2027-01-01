using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Mermaid → PlantUML (spec §7.4 "Reverse conversion"), built on the existing statement parsers: flowchart (as an
    /// activity diagram when it is acyclic with a single start, otherwise component style <c>[A] --&gt; [B]</c>), sequence,
    /// class, state and ER. Output is wrapped in <c>@startuml</c>/<c>@enduml</c> with <c>\n</c> line ends and a trailing
    /// newline. Styling (<c>classDef</c>, <c>style</c>, <c>linkStyle</c>, <c>click</c>…) is dropped with warnings.
    /// Pure and deterministic (ordinal, invariant culture, no I/O); never throws.
    /// </summary>
    internal static class MermaidToPlantUmlConverter
    {
        public const string NoDiagramMessage = "There is no diagram at that index.";
        public const string UnsupportedTypeMessage = "PlantUML export supports flowchart, sequence, class, state and ER diagrams.";
        public const string FailedMessage = "The diagram couldn't be converted to PlantUML.";
        public const string TooLargeMessage = "The document is too large to export to PlantUML.";

        /// <summary>Document text cap (same as the PlantUML import cap, 2 MB).</summary>
        public const int MaxSourceChars = PlantUmlLexer.MaxInputChars;

        /// <summary>Flowcharts with more nodes than this are always written in component style.</summary>
        internal const int MaxActivityNodes = 500;

        private const string Indent = "  ";

        /// <summary>True for the Mermaid block types this converter handles (<c>flowchart</c>, <c>sequence</c>, <c>class</c>, <c>state</c>, <c>er</c>).</summary>
        public static bool IsSupportedType(string? type) =>
            type is "flowchart" or "sequence" or "class" or "state" or "er";

        /// <summary>Converts diagram <paramref name="diagramIndex"/> of a document (Markdown fences or a bare .mmd). Never throws.</summary>
        public static PlantUmlExportResult Convert(string? text, bool isMarkdown, int diagramIndex)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return PlantUmlExportResult.Fail(NoDiagramMessage);
                if (text.Length > MaxSourceChars) return PlantUmlExportResult.Fail(TooLargeMessage);
                var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
                if (diagramIndex < 0 || diagramIndex >= blocks.Count) return PlantUmlExportResult.Fail(NoDiagramMessage);
                return Convert(MarkdownFenceScanner.SplitLines(text), blocks[diagramIndex]);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return PlantUmlExportResult.Fail(FailedMessage);
            }
        }

        /// <summary>Converts <paramref name="block"/> of <paramref name="lines"/>. Never throws.</summary>
        public static PlantUmlExportResult Convert(string[] lines, DiagramBlock block)
        {
            if (lines == null || block == null || block.HeaderLine <= 0 || block.HeaderLine > lines.Length) return PlantUmlExportResult.Fail(NoDiagramMessage);
            if (!IsSupportedType(block.Type)) return PlantUmlExportResult.Fail(UnsupportedTypeMessage);
            var ctx = new Ctx();
            try
            {
                var title = FrontMatterTitle(lines, block);
                string style;
                List<string>? body;
                switch (block.Type)
                {
                    case "flowchart":
                        body = ConvertFlowchart(lines, block, ctx, out style);
                        break;
                    case "sequence":
                        style = "sequence";
                        body = ConvertSequence(lines, block, ctx, ref title);
                        break;
                    case "class":
                        style = "class";
                        body = ConvertClass(lines, block, ctx);
                        break;
                    case "state":
                        style = "state";
                        body = ConvertState(lines, block, ctx, ref title);
                        break;
                    default:
                        style = "er";
                        body = ConvertEr(lines, block, ctx);
                        break;
                }
                if (body == null) return PlantUmlExportResult.Fail(FailedMessage, ctx.Warnings);

                var sb = new StringBuilder("@startuml\n");
                if (!string.IsNullOrWhiteSpace(title)) sb.Append("title ").Append(Text(title)).Append('\n');
                foreach (var line in body) sb.Append(line).Append('\n');
                sb.Append("@enduml\n");
                return new PlantUmlExportResult
                {
                    Success = true, PlantUml = sb.ToString(), DiagramType = block.Type, Style = style, Warnings = ctx.Warnings
                };
            }
            catch (RegexMatchTimeoutException)
            {
                ctx.Warn(PlantUmlWarningCodes.Timeout, 0, "the diagram is too complex to convert.");
                return PlantUmlExportResult.Fail(FailedMessage, ctx.Warnings);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return PlantUmlExportResult.Fail(FailedMessage, ctx.Warnings);
            }
        }

        /// <summary>Converts one bare Mermaid diagram source (the whole text is one diagram). Never throws.</summary>
        public static PlantUmlExportResult ConvertSource(string? mermaidSource) =>
            Convert(mermaidSource, isMarkdown: false, diagramIndex: 0);

        #region Shared

        private sealed class Ctx
        {
            public List<PlantUmlWarning> Warnings { get; } = new();

            public void Warn(string code, int line, string message)
            {
                if (Warnings.Count >= PlantUmlLexer.MaxWarnings) return;
                Warnings.Add(new PlantUmlWarning(code, line,
                    line > 0 ? $"Line {line.ToString(CultureInfo.InvariantCulture)}: {message}" : char.ToUpperInvariant(message[0]) + message.Substring(1)));
            }

            public void Dropped(int line, string what) => Warn(PlantUmlWarningCodes.Dropped, line, $"{what} has no PlantUML equivalent and was dropped.");
        }

        /// <summary>Mermaid id → PlantUML-safe name (kept when simple and not a keyword, otherwise sanitised and made unique).</summary>
        private sealed class Aliases
        {
            private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
            private readonly HashSet<string> _used = new(StringComparer.Ordinal);

            public string Get(string id)
            {
                if (_map.TryGetValue(id, out var alias)) return alias;
                alias = IsSafe(id) ? id : Sanitize(id);
                if (_used.Contains(alias))
                {
                    var n = 2;
                    while (_used.Contains(alias + "_" + n.ToString(CultureInfo.InvariantCulture))) n++;
                    alias = alias + "_" + n.ToString(CultureInfo.InvariantCulture);
                }
                _map[id] = alias;
                _used.Add(alias);
                return alias;
            }

            public bool IsRenamed(string id) => Get(id) != id;

            private static string Sanitize(string id)
            {
                var sb = new StringBuilder();
                foreach (var c in id) sb.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
                var s = sb.ToString();
                if (s.Length == 0 || !(char.IsAsciiLetter(s[0]) || s[0] == '_')) s = "n_" + s;
                if (Reserved.Contains(s)) s += "_";
                return s.Length > 64 ? s.Substring(0, 64) : s;
            }
        }

        private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
        {
            "start", "stop", "end", "note", "as", "if", "else", "elseif", "endif", "while", "endwhile", "repeat", "fork", "detach",
            "kill", "package", "class", "participant", "actor", "state", "entity", "title", "skinparam", "autonumber", "activate",
            "deactivate", "alt", "opt", "loop", "par", "break", "critical", "group", "box", "namespace", "interface", "enum",
            "abstract", "usecase", "component", "database", "rectangle", "left", "right", "over", "of", "return", "destroy",
            "create", "hide", "show", "together", "split", "partition", "switch", "case", "endswitch", "then", "is", "not"
        };

        private static readonly Regex SafeId = PlantUmlLexer.Create(@"^[A-Za-z_][A-Za-z0-9_]{0,63}$");

        private static bool IsSafe(string id) => SafeId.IsMatch(id) && !Reserved.Contains(id);

        private static readonly Regex FrontMatterTitleLine = PlantUmlLexer.Create(@"^\s*title\s*:\s*(?<t>.*?)\s*$");

        /// <summary>The <c>title:</c> of the block's YAML front matter; null when none.</summary>
        private static string? FrontMatterTitle(string[] lines, DiagramBlock block)
        {
            var first = System.Math.Max(1, block.ContentStartLine);
            var last = System.Math.Min(block.HeaderLine - 1, lines.Length);
            var i = first;
            while (i <= last && lines[i - 1].Trim().Length == 0) i++;
            if (i > last || lines[i - 1].Trim() != "---") return null;
            for (i++; i <= last; i++)
            {
                var line = lines[i - 1];
                if (line.Trim() == "---") break;
                var m = FrontMatterTitleLine.Match(line);
                if (m.Success)
                {
                    var t = m.Groups["t"].Value;
                    if (t.Length >= 2 && (t[0] == '"' || t[0] == '\'') && t[^1] == t[0]) t = t.Substring(1, t.Length - 2);
                    return t.Length == 0 ? null : t;
                }
            }
            return null;
        }

        /// <summary>Mermaid label → PlantUML text: markdown backticks removed, <c>&lt;br/&gt;</c> → <c>\n</c>, entity codes decoded.</summary>
        private static string Text(string? value)
        {
            var v = (value ?? string.Empty).Trim();
            if (v.Length >= 2 && v[0] == '`' && v[^1] == '`') v = v.Substring(1, v.Length - 2);
            return PlantUmlLexer.ToPlantUmlText(v);
        }

        /// <summary>Text safe inside PlantUML double quotes.</summary>
        private static string Quoted(string? value) => "\"" + Text(value).Replace("\"", "'", StringComparison.Ordinal) + "\"";

        private static string Pad(int depth) => string.Concat(Enumerable.Repeat(Indent, System.Math.Max(0, depth)));

        private static readonly Regex KeywordOf = PlantUmlLexer.Create(@"^\s*(?<kw>[A-Za-z]+)");

        private static string Keyword(string line)
        {
            var m = KeywordOf.Match(line);
            return m.Success ? m.Groups["kw"].Value : line.Trim();
        }

        #endregion

        #region Flowchart

        private enum FlowShape { Rect, Circle, Stadium, Cylinder, Decision, Other }

        private static List<string>? ConvertFlowchart(string[] lines, DiagramBlock block, Ctx ctx, out string style)
        {
            style = "component";
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null) return null;
            var structure = DrawioFlowchartStructure.Build(model, lines);
            var index = FlowchartSubgraphIndex.Build(model, lines);

            foreach (var line in model.Lines)
            {
                if (line.Kind != FlowchartLineKind.Directive) continue;
                var kw = Keyword(line.Text);
                if (kw == "direction") ctx.Dropped(line.Line, "a subgraph direction");
                else ctx.Dropped(line.Line, $"'{kw}'");
            }

            var nodeIds = model.NodeIds.Where(id => !model.SubgraphIds.Contains(id)).ToList();
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            var shapes = new Dictionary<string, FlowShape>(StringComparer.Ordinal);
            var styled = new HashSet<string>(StringComparer.Ordinal);
            var allRefs = model.Statements.SelectMany(s => s.Groups).SelectMany(g => g).ToList();
            foreach (var id in nodeIds)
            {
                model.Declarations.TryGetValue(id, out var declaration);
                var attributed = allRefs.FirstOrDefault(n => n.Id == id && n.Attributes != null);
                var (attrShape, attrLabel) = DrawioFlowchartStructure.ParseAttributes(attributed?.Attributes);
                labels[id] = attrLabel ?? declaration?.Label ?? id;
                shapes[id] = attrShape != null ? ShapeFromName(attrShape) : ShapeFromDelimiters(declaration?.ShapeOpen);
                var withClass = allRefs.FirstOrDefault(n => n.Id == id && n.ClassSuffix != null);
                if (withClass != null && styled.Add(id)) ctx.Dropped(0, $"the ':::' class on '{id}'");
            }

            var edges = new List<(FlowEdge Edge, FlowLinkShape Shape, string? Label)>();
            foreach (var edge in model.Edges)
            {
                var link = model.Statements[edge.StatementIndex].Links[edge.LinkIndex];
                var shape = DrawioFlowchartStructure.ParseLink(link.Text);
                if (shape.Line == "invisible")
                {
                    ctx.Dropped(edge.Line, "an invisible link (~~~)");
                    continue;
                }
                edges.Add((edge, shape, edge.Label ?? link.Label));
            }

            if (model.SubgraphIds.Count == 0 && nodeIds.Count > 0 && nodeIds.Count <= MaxActivityNodes)
            {
                var activity = TryActivity(nodeIds, labels, shapes, edges);
                if (activity != null)
                {
                    style = "activity";
                    return activity;
                }
            }

            // Component style
            var aliases = new Aliases();
            var body = new List<string>();
            if (structure.Direction is "LR" or "RL") body.Add("left to right direction");
            foreach (var id in nodeIds)
            {
                if (index.SubgraphOf(id) != null) continue;
                body.Add(ComponentDecl(id, labels[id], shapes[id], aliases, ctx));
            }
            void EmitGroup(FlowSubgraphInfo group, int depth)
            {
                var title = string.IsNullOrEmpty(group.Title) ? group.Id : group.Title;
                body.Add($"{Pad(depth)}package {Quoted(title)} as {aliases.Get(group.Id)} {{");
                foreach (var id in nodeIds.Where(n => index.SubgraphOf(n) == group.Id))
                {
                    body.Add(Pad(depth + 1) + ComponentDecl(id, labels[id], shapes[id], aliases, ctx));
                }
                foreach (var child in structure.Subgraphs.Where(s => s.ParentId == group.Id)) EmitGroup(child, depth + 1);
                body.Add(Pad(depth) + "}");
            }
            foreach (var group in structure.Subgraphs.Where(s => s.ParentId == null)) EmitGroup(group, 0);
            foreach (var (edge, shape, label) in edges)
            {
                var line = shape.Line switch { "thick" => "==", "dotted" => "..", _ => "--" };
                var head = shape.EndHead switch { "arrow" => ">", "circle" => "o", "cross" => "x", _ => string.Empty };
                var start = shape.StartHead == "arrow" ? "<" : string.Empty;
                var text = $"{aliases.Get(edge.From)} {start}{line}{head} {aliases.Get(edge.To)}";
                if (!string.IsNullOrWhiteSpace(label)) text += " : " + Text(label);
                body.Add(text);
            }
            return body;
        }

        private static string ComponentDecl(string id, string label, FlowShape shape, Aliases aliases, Ctx ctx)
        {
            var alias = aliases.Get(id);
            var text = Text(label.Length == 0 ? id : label);
            switch (shape)
            {
                case FlowShape.Circle: return $"actor {Quoted(text)} as {alias}";
                case FlowShape.Stadium: return $"usecase {Quoted(text)} as {alias}";
                case FlowShape.Cylinder: return $"database {Quoted(text)} as {alias}";
                case FlowShape.Rect: break;
                default:
                    ctx.Warn(PlantUmlWarningCodes.Approximated, 0, $"the shape of '{id}' became a component.");
                    break;
            }
            return $"[{text.Replace("[", "(", StringComparison.Ordinal).Replace("]", ")", StringComparison.Ordinal)}] as {alias}";
        }

        private static FlowShape ShapeFromDelimiters(string? open) => open switch
        {
            null or "[" => FlowShape.Rect,
            "((" or "(((" => FlowShape.Circle,
            "([" => FlowShape.Stadium,
            "[(" => FlowShape.Cylinder,
            "{" => FlowShape.Decision,
            _ => FlowShape.Other
        };

        private static FlowShape ShapeFromName(string name) => name switch
        {
            "rect" or "rectangle" or "proc" or "process" => FlowShape.Rect,
            "circle" or "circ" or "sm-circ" or "small-circle" or "start" or "stop" or "dbl-circ" or "double-circle" or "fr-circ" or "framed-circle" => FlowShape.Circle,
            "stadium" or "pill" or "terminal" => FlowShape.Stadium,
            "cyl" or "cylinder" or "database" or "db" => FlowShape.Cylinder,
            "diam" or "diamond" or "decision" or "question" or "rhombus" => FlowShape.Decision,
            _ => FlowShape.Other
        };

        /// <summary>
        /// Activity style: acyclic, one start reaching every node, ≤ 1 outgoing edge per node except decisions with exactly
        /// two (if/else closed at the immediate post-dominator). Null when the graph isn't structured that way.
        /// </summary>
        private static List<string>? TryActivity(List<string> nodeIds, Dictionary<string, string> labels, Dictionary<string, FlowShape> shapes,
                                                 List<(FlowEdge Edge, FlowLinkShape Shape, string? Label)> edges)
        {
            var nodes = new HashSet<string>(nodeIds, StringComparer.Ordinal);
            var succ = nodeIds.ToDictionary(n => n, _ => new List<(string To, string? Label)>(), StringComparer.Ordinal);
            var indeg = nodeIds.ToDictionary(n => n, _ => 0, StringComparer.Ordinal);
            foreach (var (edge, shape, label) in edges)
            {
                if (!nodes.Contains(edge.From) || !nodes.Contains(edge.To) || edge.From == edge.To) return null;
                if (shape.StartHead != null || shape.EndHead != "arrow") return null;
                succ[edge.From].Add((edge.To, label));
                indeg[edge.To]++;
            }
            var starts = nodeIds.Where(n => indeg[n] == 0).ToList();
            if (starts.Count != 1) return null;
            foreach (var n in nodeIds)
            {
                var decision = shapes[n] == FlowShape.Decision;
                if (decision ? succ[n].Count != 2 : succ[n].Count > 1) return null;
                if (decision && succ[n][0].To == succ[n][1].To) return null;
            }

            // Topological order (Kahn); a cycle fails
            var order = new List<string>();
            var remaining = new Dictionary<string, int>(indeg, StringComparer.Ordinal);
            var queue = new Queue<string>(starts);
            while (queue.Count > 0)
            {
                var n = queue.Dequeue();
                order.Add(n);
                foreach (var (to, _) in succ[n])
                {
                    if (--remaining[to] == 0) queue.Enqueue(to);
                }
            }
            if (order.Count != nodeIds.Count) return null;

            // Post-dominator chains (reverse topological order); "" is the virtual exit
            const string Exit = "";
            var pdom = new Dictionary<string, List<string>>(StringComparer.Ordinal) { [Exit] = new List<string> { Exit } };
            for (var i = order.Count - 1; i >= 0; i--)
            {
                var n = order[i];
                List<string> common;
                if (succ[n].Count == 0) common = pdom[Exit];
                else
                {
                    common = pdom[succ[n][0].To];
                    for (var k = 1; k < succ[n].Count; k++)
                    {
                        var other = new HashSet<string>(pdom[succ[n][k].To], StringComparer.Ordinal);
                        common = common.Where(other.Contains).ToList();
                    }
                }
                var chain = new List<string>(common.Count + 1) { n };
                chain.AddRange(common);
                pdom[n] = chain;
            }

            var start = starts[0];
            var emitted = new HashSet<string>(StringComparer.Ordinal);
            var body = new List<string>();
            var failed = false;

            bool IsCircle(string n, params string[] words) =>
                shapes[n] == FlowShape.Circle && words.Contains(Text(labels[n]).Trim().ToLowerInvariant(), StringComparer.Ordinal);

            void Emit(string node, string stop, int depth)
            {
                var cur = node;
                while (!failed && cur != stop && cur != Exit)
                {
                    if (!emitted.Add(cur))
                    {
                        failed = true;
                        return;
                    }
                    var pad = Pad(depth);
                    if (shapes[cur] == FlowShape.Decision)
                    {
                        var merge = pdom[cur][1];
                        var (yes, yesLabel) = succ[cur][0];
                        var (no, noLabel) = succ[cur][1];
                        var cond = Text(labels[cur]).Replace("(", "[", StringComparison.Ordinal).Replace(")", "]", StringComparison.Ordinal);
                        body.Add($"{pad}if ({cond}) then" + (string.IsNullOrWhiteSpace(yesLabel) ? string.Empty : $" ({BranchText(yesLabel)})"));
                        Emit(yes, merge, depth + 1);
                        body.Add($"{pad}else" + (string.IsNullOrWhiteSpace(noLabel) ? string.Empty : $" ({BranchText(noLabel)})"));
                        Emit(no, merge, depth + 1);
                        body.Add($"{pad}endif");
                        cur = merge;
                        continue;
                    }
                    if (cur == start && IsCircle(cur, "start", "begin", "")) body.Add(pad + "start");
                    else if (succ[cur].Count == 0 && IsCircle(cur, "end", "stop", "finish")) body.Add(pad + "stop");
                    else body.Add($"{pad}:{ActionText(labels[cur].Length == 0 ? cur : labels[cur])};");
                    if (succ[cur].Count == 0)
                    {
                        cur = Exit;
                        continue;
                    }
                    var (to, label) = succ[cur][0];
                    if (!string.IsNullOrWhiteSpace(label)) body.Add($"{pad}-> {ActionText(label)};");
                    cur = to;
                }
            }

            Emit(start, Exit, 0);
            if (failed || emitted.Count != nodeIds.Count) return null;
            return body;
        }

        private static string ActionText(string value) => Text(value).Replace(";", ",", StringComparison.Ordinal);

        private static string BranchText(string value) => Text(value).Replace("(", "[", StringComparison.Ordinal).Replace(")", "]", StringComparison.Ordinal);

        #endregion

        #region Sequence

        private static readonly Regex BoxColor = PlantUmlLexer.Create(@"^(?:rgba?\([^)]*\)|#[0-9A-Fa-f]{3,8}|transparent)\s*");
        private static readonly Regex TitleDirective = PlantUmlLexer.Create(@"^\s*title\s*:?\s*(?<t>.*?)\s*$");

        private static List<string>? ConvertSequence(string[] lines, DiagramBlock block, Ctx ctx, ref string? title)
        {
            var model = SequenceStatementParser.Parse(lines, block);
            if (model == null) return null;
            var aliases = new Aliases();
            var messages = model.Messages.ToDictionary(m => m.Line);
            var declarations = model.Declarations.GroupBy(d => d.Line).ToDictionary(g => g.Key, g => g.First());
            var notes = model.Notes.ToDictionary(n => n.Line);
            var stack = new List<string>();
            var body = new List<string>();

            foreach (var line in model.Lines)
            {
                if (line.Line <= block.HeaderLine) continue;
                var pad = Pad(stack.Count(k => k != "rect"));
                var trimmed = line.Text.Trim();
                switch (line.Kind)
                {
                    case SequenceLineKind.Blank:
                    case SequenceLineKind.Comment:
                        break;
                    case SequenceLineKind.Declaration:
                        if (!declarations.TryGetValue(line.Line, out var d)) break;
                        var kw = d.Kind == SequenceParticipantKind.Actor ? "actor" : "participant";
                        if (d.IsCreate) ctx.Warn(PlantUmlWarningCodes.Approximated, line.Line, $"'create' was dropped; '{d.Id}' is declared normally.");
                        var alias = aliases.Get(d.Id);
                        if (d.Alias != null) body.Add($"{pad}{kw} {Quoted(d.Alias)} as {alias}");
                        else if (alias != d.Id) body.Add($"{pad}{kw} {Quoted(d.Id)} as {alias}");
                        else body.Add($"{pad}{kw} {alias}");
                        break;
                    case SequenceLineKind.Message:
                        if (!messages.TryGetValue(line.Line, out var m)) break;
                        var arrow = m.Arrow switch
                        {
                            "->>" => "->",
                            "-->>" => "-->",
                            "-x" => "->x",
                            "--x" => "-->x",
                            "-)" => "->>",
                            "--)" => "-->>",
                            "<<->>" => "<->",
                            "<<-->>" => "<-->",
                            _ => null
                        };
                        if (arrow == null)
                        {
                            arrow = m.Arrow == "-->" ? "-->" : "->";
                            ctx.Warn(PlantUmlWarningCodes.Approximated, line.Line, $"the open arrow '{m.Arrow}' became '{arrow}'.");
                        }
                        var from = aliases.Get(m.From);
                        var to = aliases.Get(m.To);
                        var label = Text(m.Label);
                        body.Add($"{pad}{from} {arrow} {to}" + (label.Length > 0 ? " : " + label : string.Empty));
                        if (m.Activation == "+") body.Add($"{pad}activate {to}");
                        else if (m.Activation == "-") body.Add($"{pad}deactivate {from}");
                        break;
                    case SequenceLineKind.Note:
                        if (!notes.TryGetValue(line.Line, out var note)) break;
                        var placement = Regex.Replace(note.Placement.ToLowerInvariant(), @"\s+", " ", RegexOptions.None, PlantUmlLexer.RegexTimeout);
                        body.Add($"{pad}note {placement} {string.Join(", ", note.Participants.Select(p => aliases.Get(p.Trim())))} : {Text(note.Text)}");
                        break;
                    case SequenceLineKind.BlockStart:
                    {
                        var blockKw = Keyword(trimmed);
                        var rest = trimmed.Substring(System.Math.Min(trimmed.Length, blockKw.Length)).Trim();
                        stack.Add(blockKw);
                        if (blockKw == "rect")
                        {
                            ctx.Dropped(line.Line, "a 'rect' highlight");
                        }
                        else if (blockKw == "box")
                        {
                            var boxLabel = BoxColor.Replace(rest, string.Empty).Trim();
                            body.Add(pad + "box" + (boxLabel.Length > 0 ? " " + Quoted(boxLabel) : string.Empty));
                        }
                        else
                        {
                            body.Add(pad + blockKw + (rest.Length > 0 ? " " + Text(rest) : string.Empty));
                        }
                        break;
                    }
                    case SequenceLineKind.BlockContinuation:
                    {
                        var contKw = Keyword(trimmed);
                        var rest = trimmed.Substring(System.Math.Min(trimmed.Length, contKw.Length)).Trim();
                        body.Add(Pad(System.Math.Max(0, stack.Count(k => k != "rect") - 1)) + "else" + (rest.Length > 0 ? " " + Text(rest) : string.Empty));
                        break;
                    }
                    case SequenceLineKind.BlockEnd:
                        if (stack.Count == 0) break;
                        var closed = stack[^1];
                        stack.RemoveAt(stack.Count - 1);
                        var endPad = Pad(stack.Count(k => k != "rect"));
                        if (closed == "box") body.Add(endPad + "end box");
                        else if (closed != "rect") body.Add(endPad + "end");
                        break;
                    case SequenceLineKind.Directive:
                        if (trimmed.StartsWith("autonumber", StringComparison.Ordinal)) body.Add(pad + trimmed);
                        else if (trimmed.StartsWith("title", StringComparison.Ordinal))
                        {
                            var t = TitleDirective.Match(trimmed);
                            if (t.Success && t.Groups["t"].Value.Length > 0) title = t.Groups["t"].Value;
                        }
                        else ctx.Dropped(line.Line, $"'{Keyword(trimmed)}'");
                        break;
                    case SequenceLineKind.Activation:
                        if (line.Target != null) body.Add($"{pad}{Keyword(trimmed)} {aliases.Get(line.Target)}");
                        break;
                    case SequenceLineKind.Destroy:
                        if (line.Target != null) body.Add($"{pad}destroy {aliases.Get(line.Target)}");
                        break;
                    case SequenceLineKind.Link:
                        ctx.Dropped(line.Line, "a participant link");
                        break;
                    default:
                        ctx.Dropped(line.Line, $"'{PlantUmlLexer.Shorten(trimmed)}'");
                        break;
                }
            }
            while (stack.Count > 0)
            {
                var closed = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                if (closed == "box") body.Add(Pad(stack.Count(k => k != "rect")) + "end box");
                else if (closed != "rect") body.Add(Pad(stack.Count(k => k != "rect")) + "end");
            }
            return body;
        }

        #endregion

        #region Class

        private static readonly Regex GenericPart = PlantUmlLexer.Create(@"~(?<g>[^~]*)~");
        private static readonly Regex MethodModifier = PlantUmlLexer.Create(@"\)\s*(?<mod>[$*])");
        private static readonly Regex NoteFor = PlantUmlLexer.Create(@"^\s*note\s+for\s+(?<name>[A-Za-z0-9_\-]+)\s+""(?<text>[^""]*)""\s*$");
        private static readonly Regex NoteFree = PlantUmlLexer.Create(@"^\s*note\s+""(?<text>[^""]*)""\s*$");
        private static readonly Regex DirectionDirective = PlantUmlLexer.Create(@"^\s*direction\s+(?<d>TB|TD|BT|LR|RL)\s*$");

        private static List<string>? ConvertClass(string[] lines, DiagramBlock block, Ctx ctx)
        {
            var model = ClassStatementParser.Parse(lines, block);
            if (model == null) return null;
            var aliases = new Aliases();
            var body = new List<string>();
            var trailer = new List<string>();
            var noteCount = 0;

            foreach (var line in model.Lines)
            {
                switch (line.Kind)
                {
                    case ClassLineKind.Directive:
                        var dir = DirectionDirective.Match(line.Text);
                        if (dir.Success)
                        {
                            if (dir.Groups["d"].Value is "LR" or "RL") body.Add("left to right direction");
                        }
                        else ctx.Dropped(line.Line, $"'{Keyword(line.Text)}'");
                        break;
                    case ClassLineKind.Note:
                        var nf = NoteFor.Match(line.Text);
                        var free = NoteFree.Match(line.Text);
                        if (nf.Success) trailer.Add($"note right of {aliases.Get(nf.Groups["name"].Value)} : {Text(nf.Groups["text"].Value)}");
                        else if (free.Success) trailer.Add($"note {Quoted(free.Groups["text"].Value)} as N{(++noteCount).ToString(CultureInfo.InvariantCulture)}");
                        else ctx.Dropped(line.Line, "a note");
                        break;
                    case ClassLineKind.Other:
                        ctx.Dropped(line.Line, $"'{PlantUmlLexer.Shorten(line.Text.Trim())}'");
                        break;
                }
            }

            string? NamespaceOf(ClassInfo c) => c.Declarations.Select(d => d.Namespace).FirstOrDefault(n => n != null);

            foreach (var c in model.Classes.Where(c => NamespaceOf(c) == null)) body.AddRange(ClassText(c, aliases, 0));
            foreach (var ns in model.Namespaces.Select(n => n.Name).Distinct(StringComparer.Ordinal))
            {
                body.Add($"namespace {ns} {{");
                foreach (var c in model.Classes.Where(c => NamespaceOf(c) == ns)) body.AddRange(ClassText(c, aliases, 1));
                body.Add("}");
            }
            foreach (var r in model.Relationships)
            {
                var text = aliases.Get(r.Left)
                    + (r.LeftCardinality != null ? " " + Quoted(r.LeftCardinality) : string.Empty)
                    + " " + r.Arrow
                    + (r.RightCardinality != null ? " " + Quoted(r.RightCardinality) : string.Empty)
                    + " " + aliases.Get(r.Right);
                if (!string.IsNullOrWhiteSpace(r.Label)) text += " : " + Text(r.Label);
                body.Add(text);
            }
            body.AddRange(trailer);
            return body;
        }

        private static IEnumerable<string> ClassText(ClassInfo c, Aliases aliases, int depth)
        {
            var pad = Pad(depth);
            var alias = aliases.Get(c.Name);
            var label = c.Declarations.Select(d => d.Label).FirstOrDefault(l => l != null);
            var stereotypes = c.Stereotypes.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            var keyword = "class";
            var kind = stereotypes.FirstOrDefault(s => s.ToLowerInvariant() is "interface" or "abstract" or "enumeration" or "enum");
            if (kind != null)
            {
                stereotypes.Remove(kind);
                keyword = kind.ToLowerInvariant() switch { "interface" => "interface", "abstract" => "abstract class", _ => "enum" };
            }
            var generic = c.Generic != null ? "<" + c.Generic.Trim('~') + ">" : string.Empty;
            var name = label != null ? $"{Quoted(label)} as {alias}{generic}"
                : alias != c.Name ? $"{Quoted(c.Name)} as {alias}{generic}"
                : alias + generic;
            var head = $"{pad}{keyword} {name}" + string.Concat(stereotypes.Select(s => " <<" + s + ">>"));
            if (c.Members.Count == 0)
            {
                yield return head;
                yield break;
            }
            yield return head + " {";
            foreach (var member in c.Members) yield return pad + Indent + MemberText(member.Text);
            yield return pad + "}";
        }

        private static string MemberText(string member)
        {
            var text = GenericPart.Replace(member.Trim(), m => "<" + m.Groups["g"].Value + ">");
            string? modifier = null;
            var method = MethodModifier.Match(text);
            if (method.Success)
            {
                modifier = method.Groups["mod"].Value;
                text = text.Remove(method.Groups["mod"].Index, 1);
            }
            else if (text.EndsWith('$') || text.EndsWith('*'))
            {
                modifier = text[^1].ToString();
                text = text.Substring(0, text.Length - 1).TrimEnd();
            }
            text = text.Replace("  ", " ", StringComparison.Ordinal);
            return modifier switch { "$" => "{static} " + text, "*" => "{abstract} " + text, _ => text };
        }

        #endregion

        #region State

        private static readonly Regex CssSuffix = PlantUmlLexer.Create(@":::[\w-]+");
        private static readonly Regex StateAliasAfter = PlantUmlLexer.Create(@"^state\s+(?<id>[\w.\-]+)\s+as\s+""(?<label>[^""]*)""(?<rest>.*)$");
        private static readonly Regex StyleDirective = PlantUmlLexer.Create(@"^(?:classDef|class|style)\s");
        private static readonly Regex NoteOpen = PlantUmlLexer.Create(@"^note\s+(?:left of|right of|over)\s+[\w.\-]+\s*$", RegexOptions.IgnoreCase);

        private static List<string>? ConvertState(string[] lines, DiagramBlock block, Ctx ctx, ref string? title)
        {
            var model = StateStatementParser.Parse(lines, block);
            if (model == null) return null;
            var unparsed = new HashSet<int>(model.UnparsedLines.Select(p => p.Key));
            var body = new List<string>();
            var depth = 0;
            var inNote = false;
            var inAccDescr = false;
            var last = System.Math.Min(block.ContentEndLine, lines.Length);
            for (var n = block.HeaderLine + 1; n <= last; n++)
            {
                var trimmed = lines[n - 1].Trim();
                if (inAccDescr)
                {
                    if (trimmed.Contains('}')) inAccDescr = false;
                    continue;
                }
                if (inNote)
                {
                    if (trimmed.StartsWith("end note", StringComparison.OrdinalIgnoreCase))
                    {
                        inNote = false;
                        body.Add(Pad(depth) + "end note");
                    }
                    else body.Add(Pad(depth + 1) + Text(trimmed));
                    continue;
                }
                if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal)) continue;
                if (trimmed.StartsWith("accDescr", StringComparison.Ordinal))
                {
                    if (trimmed.Contains('{') && !trimmed.Contains('}')) inAccDescr = true;
                    ctx.Dropped(n, "'accDescr'");
                    continue;
                }
                if (trimmed.StartsWith("accTitle", StringComparison.Ordinal))
                {
                    ctx.Dropped(n, "'accTitle'");
                    continue;
                }
                if (StyleDirective.IsMatch(trimmed))
                {
                    ctx.Dropped(n, $"'{Keyword(trimmed)}'");
                    continue;
                }
                var direction = DirectionDirective.Match(trimmed);
                if (direction.Success)
                {
                    if (depth > 0) ctx.Dropped(n, "a composite state direction");
                    else if (direction.Groups["d"].Value is "LR" or "RL") body.Add("left to right direction");
                    continue;
                }
                var t = TitleDirective.Match(trimmed);
                if (trimmed.StartsWith("title", StringComparison.Ordinal) && t.Success)
                {
                    if (t.Groups["t"].Value.Length > 0) title = t.Groups["t"].Value;
                    continue;
                }
                if (trimmed == "}")
                {
                    depth = System.Math.Max(0, depth - 1);
                    body.Add(Pad(depth) + "}");
                    continue;
                }
                if (unparsed.Contains(n))
                {
                    ctx.Dropped(n, $"'{PlantUmlLexer.Shorten(trimmed)}'");
                    continue;
                }
                if (CssSuffix.IsMatch(trimmed))
                {
                    trimmed = CssSuffix.Replace(trimmed, string.Empty);
                    ctx.Dropped(n, "a ':::' class");
                }
                var after = StateAliasAfter.Match(trimmed);
                if (after.Success) trimmed = $"state \"{after.Groups["label"].Value}\" as {after.Groups["id"].Value}{after.Groups["rest"].Value}";
                if (NoteOpen.IsMatch(trimmed)) inNote = true;
                if (!trimmed.StartsWith("note", StringComparison.OrdinalIgnoreCase) && trimmed.Contains("<br", StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = PlantUmlLexer.ToPlantUmlText(trimmed);
                }
                body.Add(Pad(depth) + trimmed);
                if (trimmed.EndsWith('{')) depth++;
            }
            while (depth > 0)
            {
                depth--;
                body.Add(Pad(depth) + "}");
            }
            if (inNote) body.Add("end note");
            return body;
        }

        #endregion

        #region ER

        private static List<string>? ConvertEr(string[] lines, DiagramBlock block, Ctx ctx)
        {
            var model = ErStatementParser.Parse(lines, block);
            if (model == null) return null;
            var aliases = new Aliases();
            var body = new List<string>();
            foreach (var line in model.Lines)
            {
                if (line.Kind == ErDiagramLineKind.Directive) ctx.Dropped(line.Line, $"'{Keyword(line.Text)}'");
                else if (line.Kind == ErDiagramLineKind.Other) ctx.Dropped(line.Line, $"'{PlantUmlLexer.Shorten(line.Text.Trim())}'");
            }
            foreach (var entity in model.Entities)
            {
                var alias = aliases.Get(entity.Name);
                var head = alias != entity.Name ? $"entity {Quoted(entity.Name)} as {alias}" : $"entity {alias}";
                var attributes = entity.Attributes.ToList();
                if (attributes.Count == 0)
                {
                    body.Add(head);
                    continue;
                }
                body.Add(head + " {");
                bool IsPk(ErDiagramAttribute a) => Keys(a).Contains("PK");
                var pk = attributes.Where(IsPk).ToList();
                var rest = attributes.Where(a => !IsPk(a)).ToList();
                foreach (var a in pk) body.Add(Indent + AttributeText(a, true, ctx));
                if (pk.Count > 0 && rest.Count > 0) body.Add(Indent + "--");
                foreach (var a in rest) body.Add(Indent + AttributeText(a, false, ctx));
                body.Add("}");
            }
            foreach (var r in model.Relationships)
            {
                var text = $"{aliases.Get(r.Left)} {r.LeftSymbol}{(r.Identifying ? "--" : "..")}{r.RightSymbol} {aliases.Get(r.Right)}";
                if (!string.IsNullOrWhiteSpace(r.Label)) text += " : " + Text(r.Label);
                body.Add(text);
            }
            return body;
        }

        private static List<string> Keys(ErDiagramAttribute a) =>
            (a.Keys ?? string.Empty).Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).ToList();

        private static string AttributeText(ErDiagramAttribute a, bool pk, Ctx ctx)
        {
            if (a.Comment != null) ctx.Dropped(a.Line, "an attribute comment");
            var keys = Keys(a);
            var sb = new StringBuilder();
            if (pk) sb.Append('*');
            sb.Append(a.Name).Append(" : ").Append(a.Type);
            foreach (var k in keys) sb.Append(" <<").Append(k).Append(">>");
            return sb.ToString();
        }

        #endregion
    }
}
