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
    /// draw.io → <c>sequenceDiagram</c>: lifelines in x order, messages/notes/frames sorted by y, arrow inverse
    /// mapping, frames → <c>loop</c>/<c>alt</c>/… with <c>else</c> dividers. Returns null when the page has no lifelines.
    /// </summary>
    internal static class DrawioSequenceWriter
    {
        private static readonly HashSet<string> FrameKeywords = new(StringComparer.Ordinal) { "loop", "alt", "opt", "par", "critical", "break", "rect" };
        private static readonly HashSet<string> DividerKeywords = new(StringComparer.Ordinal) { "else", "and", "option" };

        private sealed record Event(double Y, int Order, int Kind, string Text);

        public static string? Write(DrawioGraph graph, List<DrawioWarning> warnings)
        {
            var lifelines = graph.Vertices.Where(v => v.Style.ShapeName == "umlLifeline").OrderBy(v => graph.AbsoluteBox(v).X).ToList();
            if (lifelines.Count == 0) return null;
            var lifelineSet = lifelines.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
            var ids = DrawioToMermaidConverter.AssignIds(lifelines, DrawioGraph.Label, "P");

            var sb = new StringBuilder("sequenceDiagram\n");
            foreach (var lifeline in lifelines)
            {
                var id = ids[lifeline.Id];
                var label = DrawioMermaidText.EscapeFreeText(DrawioToMermaidConverter.CapLabel(DrawioGraph.Label(lifeline), warnings)).Replace("<br>", " ", StringComparison.Ordinal);
                var keyword = lifeline.Style.Get("participant") == "umlActor" || DrawioGraph.Kind(lifeline) == "actor" ? "actor" : "participant";
                sb.Append("    ").Append(keyword).Append(' ').Append(id);
                if (label.Length > 0 && label != id) sb.Append(" as ").Append(label);
                sb.Append('\n');
            }

            var events = new List<Event>();
            var order = 0;
            var autonumber = false;
            foreach (var edge in graph.Edges)
            {
                var from = graph.Resolve(edge.SourceId, lifelineSet);
                var to = graph.Resolve(edge.TargetId, lifelineSet);
                order++;
                if (from == null || to == null)
                {
                    DrawioFlowchartWriter.Warn(warnings, "W-DANGLING-EDGE", "Connectors without both ends were skipped.");
                    continue;
                }
                var text = DrawioToMermaidConverter.CapLabel(graph.EdgeLabel(edge), warnings);
                var number = edge.GetAttribute(DrawioRoundTripMetadata.AutonumberAttribute);
                if (number != null)
                {
                    autonumber = true;
                    var prefix = number + ". ";
                    if (text.StartsWith(prefix, StringComparison.Ordinal)) text = text.Substring(prefix.Length);
                }
                var activation = edge.GetAttribute("mdd-activation") is "+" or "-" ? edge.GetAttribute("mdd-activation") : string.Empty;
                var line = ids[from.Id] + Arrow(edge.Style) + activation + ids[to.Id] + ": " + DrawioMermaidText.EscapeFreeText(text);
                events.Add(new Event(MessageY(graph, edge, from), order, 1, line));
            }

            foreach (var note in graph.Vertices.Where(v => v.Style.ShapeName == "note"))
            {
                var box = graph.AbsoluteBox(note);
                var placement = NotePlacement(graph, note, box, lifelines, ids);
                if (placement == null) continue;
                var text = DrawioMermaidText.EscapeFreeText(DrawioToMermaidConverter.CapLabel(DrawioGraph.Label(note), warnings));
                events.Add(new Event(box.CenterY, ++order, 1, "Note " + placement + ": " + text));
            }

            foreach (var frame in graph.Vertices.Where(v => v.Style.ShapeName == "umlFrame"))
            {
                var box = graph.AbsoluteBox(frame);
                var label = DrawioGraph.Label(frame).Replace('\n', ' ');
                var keyword = frame.GetAttribute("mdd-frame");
                var first = label.Split(' ', 2)[0];
                string rest;
                if (keyword != null && FrameKeywords.Contains(keyword))
                {
                    rest = first == keyword ? (label.Length > first.Length ? label.Substring(first.Length).Trim() : string.Empty) : label;
                }
                else if (FrameKeywords.Contains(first))
                {
                    keyword = first;
                    rest = label.Substring(first.Length).Trim();
                }
                else
                {
                    keyword = "opt";
                    rest = label;
                }
                var header = keyword + (rest.Length > 0 ? " " + DrawioMermaidText.EscapeFreeText(rest) : string.Empty);
                events.Add(new Event(box.Y, ++order, 0, header));
                events.Add(new Event(box.Bottom, ++order, 3, "end"));
                foreach (var divider in graph.ChildVertices(frame).Where(c => DrawioGraph.Kind(c) == "frame-divider" || c.Style.HasBaseStyle("line")))
                {
                    var dividerLabel = DrawioGraph.Label(divider).Replace('\n', ' ');
                    var word = divider.GetAttribute("mdd-frame") ?? dividerLabel.Split(' ', 2)[0];
                    if (!DividerKeywords.Contains(word)) word = "else";
                    var dividerRest = dividerLabel.StartsWith(word, StringComparison.Ordinal) ? dividerLabel.Substring(word.Length).Trim() : dividerLabel;
                    events.Add(new Event(graph.AbsoluteBox(divider).Y, ++order, 2,
                        word + (dividerRest.Length > 0 ? " " + DrawioMermaidText.EscapeFreeText(dividerRest) : string.Empty)));
                }
            }

            if (autonumber) sb.Append("    autonumber\n");
            var depth = 1;
            foreach (var item in events.OrderBy(e => e.Y).ThenBy(e => e.Kind == 3 ? 1 : 0).ThenBy(e => e.Order))
            {
                if (item.Kind == 3) depth = System.Math.Max(1, depth - 1);
                var indent = item.Kind == 2 ? System.Math.Max(1, depth - 1) : depth;
                sb.Append(' ', 4 * indent).Append(item.Text).Append('\n');
                if (item.Kind == 0) depth++;
            }
            return sb.ToString();
        }

        /// <summary>Arrow token from an edge style (inverse of <see cref="DrawioSequenceMapper.ArrowOf"/>).</summary>
        internal static string Arrow(DrawioStyle style)
        {
            var dashed = style.IsTrue("dashed");
            var end = style.Get("endArrow") ?? "classic";
            var filled = style.Get("endFill") != "0";
            var head = end switch
            {
                "cross" => "x",
                "openAsync" or "async" => ")",
                "open" or "openThin" => ">",
                "block" or "classic" or "blockThin" or "classicThin" => filled ? ">>" : ">",
                "none" => ">",
                _ => ">>"
            };
            var both = style.Get("startArrow") is { } start && start != "none" && head == ">>";
            if (both) return dashed ? "<<-->>" : "<<->>";
            return (dashed ? "--" : "-") + head;
        }

        private static double MessageY(DrawioGraph graph, DrawioCell edge, DrawioCell from)
        {
            if (edge.Geometry?.SourcePoint is { } point) return point.Y;
            var exitY = edge.Style.GetNumber("exitY");
            var box = graph.AbsoluteBox(from);
            if (exitY != null) return box.Y + exitY.Value * box.Height;
            if (edge.Geometry != null && edge.Geometry.Points.Count > 0) return edge.Geometry.Points[0].Y;
            return box.Bottom + graph.Edges.IndexOf(edge);
        }

        private static string? NotePlacement(DrawioGraph graph, DrawioCell note, DrawioRect box, List<DrawioCell> lifelines, Dictionary<string, string> ids)
        {
            var stored = note.GetAttribute("mdd-placement");
            if (stored != null)
            {
                var match = Regex.Match(stored, @"^(?<p>left of|right of|over) (?<ps>.+)$");
                if (match.Success)
                {
                    var names = match.Groups["ps"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    if (names.Length > 0 && names.All(n => ids.ContainsValue(n))) return match.Groups["p"].Value + " " + string.Join(",", names);
                }
            }
            var centers = lifelines.Select(l => (Id: ids[l.Id], X: graph.AbsoluteBox(l).CenterX)).ToList();
            var covered = centers.Where(c => c.X >= box.X && c.X <= box.Right).ToList();
            if (covered.Count >= 2) return "over " + covered.First().Id + "," + covered.Last().Id;
            if (covered.Count == 1) return "over " + covered[0].Id;
            var nearest = centers.OrderBy(c => System.Math.Min(System.Math.Abs(c.X - box.X), System.Math.Abs(c.X - box.Right))).First();
            return (box.Right <= nearest.X ? "left of " : "right of ") + nearest.Id;
        }
    }

    /// <summary>draw.io → <c>erDiagram</c>: stack-layout entities with attribute rows, ER arrows → cardinality symbols.</summary>
    internal static class DrawioErWriter
    {
        private static readonly Regex Row = new(@"^(?<type>[A-Za-z_][\w\-\[\]\(\)]*)\s+(?<name>[A-Za-z_*][\w\-\[\]\(\)]*)(?:\s+(?<keys>(?:PK|FK|UK)(?:\s*,\s*(?:PK|FK|UK))*))?(?:\s+""(?<comment>[^""]*)"")?\s*$", RegexOptions.Compiled);
        private static readonly Regex EntityName = new(@"^[A-Za-z_][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);
        private static readonly Regex Cardinality = new(@"^(?<l>\|o|\|\||\}o|\}\|)(?<line>--|\.\.)(?<r>o\||\|\||o\{|\|\{)$", RegexOptions.Compiled);

        public static string? Write(DrawioGraph graph, List<DrawioWarning> warnings)
        {
            var erEdges = graph.Edges.Where(e => (e.Style.Get("startArrow") ?? string.Empty).StartsWith("ER", StringComparison.Ordinal)
                                                || (e.Style.Get("endArrow") ?? string.Empty).StartsWith("ER", StringComparison.Ordinal)
                                                || DrawioGraph.Kind(e) == "relationship").ToList();
            var topLevel = graph.Vertices.Where(v => graph.ParentVertex(v) == null).ToList();
            var topSet = topLevel.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
            var entities = topLevel.Where(v => v.Style.Get("childLayout") == "stackLayout" || v.Style.HasBaseStyle("swimlane") || DrawioGraph.Kind(v) == "entity"
                                               || erEdges.Any(e => graph.Resolve(e.SourceId, topSet) == v || graph.Resolve(e.TargetId, topSet) == v)).ToList();
            if (entities.Count == 0) return null;
            var entitySet = entities.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            var ids = DrawioToMermaidConverter.AssignIds(entities, e => DrawioGraph.Label(e).Split('\n')[0], "E", id => EntityName.IsMatch(id) && !DrawioMermaidText.ReservedIds.Contains(id));

            var sb = new StringBuilder("erDiagram\n");
            var related = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in erEdges)
            {
                var source = graph.Resolve(edge.SourceId, entitySet);
                var target = graph.Resolve(edge.TargetId, entitySet);
                if (source == null || target == null)
                {
                    DrawioFlowchartWriter.Warn(warnings, "W-DANGLING-EDGE", "Connectors without both ends were skipped.");
                    continue;
                }
                string symbols;
                var stored = edge.GetAttribute("mdd-cardinality");
                if (stored != null && Cardinality.IsMatch(stored))
                {
                    symbols = stored;
                }
                else
                {
                    var line = edge.Style.IsTrue("dashed") ? ".." : "--";
                    symbols = Symbol(edge.Style.Get("startArrow"), left: true) + line + Symbol(edge.Style.Get("endArrow"), left: false);
                }
                var label = DrawioToMermaidConverter.CapLabel(graph.EdgeLabel(edge), warnings).Replace('\n', ' ').Replace('"', '\'').Trim();
                var labelText = label.Length == 0 ? "\"\"" : Regex.IsMatch(label, @"^[\w-]+$") ? label : "\"" + label + "\"";
                sb.Append("    ").Append(ids[source.Id]).Append(' ').Append(symbols).Append(' ').Append(ids[target.Id]).Append(" : ").Append(labelText).Append('\n');
                related.Add(source.Id);
                related.Add(target.Id);
            }

            foreach (var entity in entities)
            {
                var rows = graph.ChildVertices(entity).OrderBy(r => r.Geometry?.Y ?? 0).Select(DrawioGraph.Label).Where(t => t.Length > 0).ToList();
                if (rows.Count == 0)
                {
                    if (!related.Contains(entity.Id)) sb.Append("    ").Append(ids[entity.Id]).Append('\n');
                    continue;
                }
                sb.Append("    ").Append(ids[entity.Id]).Append(" {\n");
                var k = 0;
                foreach (var text in rows)
                {
                    sb.Append("        ").Append(AttributeLine(DrawioToMermaidConverter.CapLabel(text.Replace('\n', ' '), warnings), ref k)).Append('\n');
                }
                sb.Append("    }\n");
            }
            return sb.ToString();
        }

        /// <summary>A Mermaid attribute line for a row text (unparseable text becomes <c>string attrN "text"</c>).</summary>
        internal static string AttributeLine(string text, ref int fallbackCounter)
        {
            var match = Row.Match(text.Trim());
            if (match.Success)
            {
                var line = match.Groups["type"].Value + " " + match.Groups["name"].Value;
                if (match.Groups["keys"].Success) line += " " + Regex.Replace(match.Groups["keys"].Value, @"\s*,\s*", ", ");
                if (match.Groups["comment"].Success) line += " \"" + match.Groups["comment"].Value + "\"";
                return line;
            }
            var name = DrawioMermaidText.SlugFromLabel(text) ?? "attr" + (++fallbackCounter).ToString(CultureInfo.InvariantCulture);
            return "string " + name + " \"" + text.Replace('"', '\'') + "\"";
        }

        /// <summary>ER arrow → Mermaid symbol for the left (source) or right (target) side.</summary>
        internal static string Symbol(string? arrow, bool left) => arrow switch
        {
            "ERzeroToOne" => left ? "|o" : "o|",
            "ERoneToMany" or "ERmany" => left ? "}|" : "|{",
            "ERzeroToMany" => left ? "}o" : "o{",
            _ => "||"
        };
    }

    /// <summary>draw.io → <c>classDiagram</c>: stack-layout classes (rows above/below the separator), namespaces, UML arrows.</summary>
    internal static class DrawioClassWriter
    {
        private static readonly Regex ClassName = new(@"^[A-Za-z_][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);

        public static string? Write(DrawioGraph graph, List<DrawioWarning> warnings)
        {
            var classes = graph.Vertices.Where(v => v.Style.Get("childLayout") == "stackLayout" || DrawioGraph.Kind(v) == "class").ToList();
            if (classes.Count == 0) return null;
            var classSet = classes.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            var namespaces = graph.Vertices.Where(v => !classSet.Contains(v.Id) && graph.IsContainer(v) && graph.ChildVertices(v).Any(c => classSet.Contains(c.Id))).ToList();

            string HeaderName(DrawioCell cell)
            {
                var lines = DrawioGraph.Label(cell).Split('\n').Where(l => !(l.StartsWith("<<", StringComparison.Ordinal) && l.EndsWith(">>", StringComparison.Ordinal))).ToList();
                var display = lines.Count == 0 ? string.Empty : lines[^1];
                return Regex.Replace(display, "<[^>]*>", string.Empty).Trim();
            }
            var ids = DrawioToMermaidConverter.AssignIds(classes, HeaderName, "C", id => ClassName.IsMatch(id) && !DrawioMermaidText.ReservedIds.Contains(id));
            var nsIds = DrawioToMermaidConverter.AssignIds(namespaces, DrawioGraph.Label, "NS", id => Regex.IsMatch(id, @"^[A-Za-z_][A-Za-z0-9_.-]{0,63}$"));

            var sb = new StringBuilder("classDiagram\n");
            void WriteClass(DrawioCell cell, int depth)
            {
                var pad = new string(' ', 4 * depth);
                var id = ids[cell.Id];
                var headerLines = DrawioGraph.Label(cell).Split('\n').ToList();
                var annotations = headerLines.Where(l => l.StartsWith("<<", StringComparison.Ordinal) && l.EndsWith(">>", StringComparison.Ordinal)).ToList();
                var display = headerLines.Except(annotations).LastOrDefault() ?? id;
                var generic = Regex.Match(display, "<(?<g>[^<>]+)>");
                var genericText = generic.Success ? "~" + Regex.Replace(generic.Groups["g"].Value, @"[^\w, ]", string.Empty) + "~" : string.Empty;
                var bareDisplay = Regex.Replace(display, "<[^>]*>", string.Empty).Trim();

                var rows = new List<(string Text, bool Method)>();
                var afterSeparator = false;
                var hasSeparator = false;
                foreach (var child in graph.ChildVertices(cell).OrderBy(c => c.Geometry?.Y ?? 0))
                {
                    if (child.Style.HasBaseStyle("line") || DrawioGraph.Kind(child) == "separator")
                    {
                        afterSeparator = true;
                        hasSeparator = true;
                        continue;
                    }
                    var text = DrawioToMermaidConverter.CapLabel(DrawioGraph.Label(child), warnings).Replace('\n', ' ').Trim();
                    if (text.Length == 0) continue;
                    var member = child.GetAttribute("mdd-member");
                    var isMethod = member == "method" || (member == null && (hasSeparator ? afterSeparator : text.Contains('(')));
                    rows.Add((Member(text), isMethod));
                }

                sb.Append(pad).Append("class ").Append(id).Append(genericText);
                if (bareDisplay.Length > 0 && bareDisplay != id) sb.Append("[\"").Append(DrawioMermaidText.NeutralizeLabel(bareDisplay).Replace("<br>", " ", StringComparison.Ordinal)).Append("\"]");
                if (rows.Count == 0 && annotations.Count == 0)
                {
                    sb.Append('\n');
                    return;
                }
                sb.Append(" {\n");
                foreach (var annotation in annotations) sb.Append(pad).Append("    ").Append(Member(annotation)).Append('\n');
                foreach (var row in rows.Where(r => !r.Method)) sb.Append(pad).Append("    ").Append(row.Text).Append('\n');
                foreach (var row in rows.Where(r => r.Method)) sb.Append(pad).Append("    ").Append(row.Text).Append('\n');
                sb.Append(pad).Append("}\n");
            }

            foreach (var ns in namespaces)
            {
                sb.Append("    namespace ").Append(nsIds[ns.Id]).Append(" {\n");
                foreach (var child in graph.ChildVertices(ns).Where(c => classSet.Contains(c.Id))) WriteClass(child, 2);
                sb.Append("    }\n");
            }
            var nsSet = namespaces.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var cls in classes.Where(c => c.ParentId == null || !nsSet.Contains(c.ParentId))) WriteClass(cls, 1);

            foreach (var edge in graph.Edges)
            {
                var source = graph.Resolve(edge.SourceId, classSet);
                var target = graph.Resolve(edge.TargetId, classSet);
                if (source == null || target == null)
                {
                    DrawioFlowchartWriter.Warn(warnings, "W-DANGLING-EDGE", "Connectors without both ends were skipped.");
                    continue;
                }
                var kind = edge.GetAttribute("mdd-relation") ?? RelationOf(edge.Style);
                string? sourceCard = null, targetCard = null;
                foreach (var child in graph.EdgeChildren(edge))
                {
                    if (DrawioGraph.Kind(child) != "cardinality" && !child.Style.HasBaseStyle("edgeLabel")) continue;
                    var text = DrawioGraph.Label(child).Replace('\n', ' ').Replace('"', '\'').Trim();
                    if (text.Length == 0) continue;
                    var isSource = child.GetAttribute("mdd-end") is { } end ? end == "source" : (child.Geometry?.X ?? 0) < 0;
                    if (isSource) sourceCard = text; else targetCard = text;
                }
                var label = DrawioMermaidText.EscapeFreeText(DrawioToMermaidConverter.CapLabel(Label(graph, edge), warnings));
                var s = ids[source.Id];
                var t = ids[target.Id];
                string Card(string? c) => c == null ? string.Empty : "\"" + c + "\" ";
                string line = kind switch
                {
                    "inheritance" => t + " " + Card(targetCard) + "<|-- " + Card(sourceCard) + s,
                    "realization" => t + " " + Card(targetCard) + "<|.. " + Card(sourceCard) + s,
                    "composition" => t + " " + Card(targetCard) + "*-- " + Card(sourceCard) + s,
                    "aggregation" => t + " " + Card(targetCard) + "o-- " + Card(sourceCard) + s,
                    "association" => s + " " + Card(sourceCard) + "--> " + Card(targetCard) + t,
                    "dependency" => s + " " + Card(sourceCard) + "..> " + Card(targetCard) + t,
                    "link-dashed" => s + " " + Card(sourceCard) + ".. " + Card(targetCard) + t,
                    _ => s + " " + Card(sourceCard) + "-- " + Card(targetCard) + t
                };
                sb.Append("    ").Append(line);
                if (label.Length > 0) sb.Append(" : ").Append(label);
                sb.Append('\n');
            }
            return sb.ToString();
        }

        private static string Label(DrawioGraph graph, DrawioCell edge)
        {
            var own = DrawioGraph.Label(edge);
            if (own.Length > 0) return own.Replace('\n', ' ');
            var child = graph.EdgeChildren(edge).FirstOrDefault(c => DrawioGraph.Kind(c) != "cardinality" && !c.Style.HasBaseStyle("edgeLabel"));
            return child == null ? string.Empty : DrawioGraph.Label(child).Replace('\n', ' ');
        }

        /// <summary>UML relation name from an edge style (inverse of <see cref="DrawioClassMapper.ArrowInfo"/>).</summary>
        internal static string RelationOf(DrawioStyle style)
        {
            var dashed = style.IsTrue("dashed");
            var end = style.Get("endArrow") ?? "classic";
            var filled = style.Get("endFill") != "0";
            return end switch
            {
                "block" when !filled => dashed ? "realization" : "inheritance",
                "diamondThin" or "diamond" => filled ? "composition" : "aggregation",
                "none" => dashed ? "link-dashed" : "link",
                _ => dashed ? "dependency" : "association"
            };
        }

        /// <summary>A member line: generics <c>&lt;T&gt;</c> → <c>~T~</c>, braces removed.</summary>
        internal static string Member(string text) =>
            Regex.Replace(text, "<(?!<)([^<>]*)>(?!>)", "~$1~").Replace("{", string.Empty, StringComparison.Ordinal).Replace("}", string.Empty, StringComparison.Ordinal).Trim();
    }

    /// <summary>draw.io → <c>stateDiagram-v2</c>: start/end → <c>[*]</c>, choice/fork/join, composites, regions, transitions.</summary>
    internal static class DrawioStateWriter
    {
        private enum Kind { State, Start, End, Choice, Fork, Join, Composite, Divider }

        public static string? Write(DrawioGraph graph, List<DrawioWarning> warnings)
        {
            var kinds = new Dictionary<string, Kind>(StringComparer.Ordinal);
            foreach (var v in graph.Vertices) kinds[v.Id] = KindOf(graph, v);
            var states = graph.Vertices.Where(v => kinds[v.Id] != Kind.Divider).ToList();
            if (states.Count == 0) return null;
            var stateSet = states.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var named = states.Where(s => kinds[s.Id] is not (Kind.Start or Kind.End)).ToList();
            string Name(DrawioCell c) => c.GetAttribute("mdd-name") ?? DrawioGraph.Label(c).Split('\n')[0];
            var ids = DrawioToMermaidConverter.AssignIds(named, Name, "S",
                id => DrawioMermaidText.IsValidMermaidId(id) && !id.Contains("__", StringComparison.Ordinal));

            var info = DrawioRoundTripMetadata.Read(graph.Page);
            var header = info?.Header != null && info.Header.StartsWith("stateDiagram", StringComparison.Ordinal) ? info.Header.Split(' ')[0] : "stateDiagram-v2";
            var sb = new StringBuilder(header).Append('\n');

            DrawioCell? Scope(DrawioCell cell)
            {
                var parent = graph.ParentVertex(cell);
                return parent != null && kinds.TryGetValue(parent.Id, out var k) && k == Kind.Composite ? parent : null;
            }
            string Ref(DrawioCell cell) => kinds[cell.Id] is Kind.Start or Kind.End ? "[*]" : ids[cell.Id];

            var transitions = new List<(DrawioCell? Scope, string Text)>();
            foreach (var edge in graph.Edges)
            {
                var source = graph.Resolve(edge.SourceId, stateSet);
                var target = graph.Resolve(edge.TargetId, stateSet);
                if (source == null || target == null)
                {
                    DrawioFlowchartWriter.Warn(warnings, "W-DANGLING-EDGE", "Connectors without both ends were skipped.");
                    continue;
                }
                var scope = kinds[source.Id] is Kind.Start or Kind.End ? Scope(source)
                    : kinds[target.Id] is Kind.Start or Kind.End ? Scope(target)
                    : CommonScope(source, target, Scope);
                var label = DrawioMermaidText.EscapeFreeText(DrawioToMermaidConverter.CapLabel(graph.EdgeLabel(edge).Replace('\n', ' '), warnings));
                transitions.Add((scope, Ref(source) + " --> " + Ref(target) + (label.Length > 0 ? " : " + label : string.Empty)));
            }

            void WriteScope(DrawioCell? scope, int depth)
            {
                var pad = new string(' ', 4 * depth);
                var members = states.Where(s => Scope(s) == scope && (scope == null || s.ParentId == scope.Id)).ToList();
                var regions = members.GroupBy(m => m.GetAttribute("mdd-region") ?? "0").OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
                for (var r = 0; r < regions.Count; r++)
                {
                    if (r > 0) sb.Append(pad).Append("--\n");
                    foreach (var state in regions[r]) WriteState(state, depth);
                    var regionIds = regions[r].Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var t in transitions.Where(t => t.Scope == scope && (regions.Count == 1 || TransitionInRegion(t.Text, regions[r], ids, kinds))))
                    {
                        sb.Append(pad).Append(t.Text).Append('\n');
                    }
                }
                if (regions.Count == 0)
                {
                    foreach (var t in transitions.Where(t => t.Scope == scope)) sb.Append(pad).Append(t.Text).Append('\n');
                }
            }

            void WriteState(DrawioCell state, int depth)
            {
                var pad = new string(' ', 4 * depth);
                var kind = kinds[state.Id];
                if (kind is Kind.Start or Kind.End) return;
                var id = ids[state.Id];
                var lines = DrawioGraph.Label(state).Split('\n').Where(l => l.Length > 0).ToList();
                var name = state.GetAttribute("mdd-name") ?? (lines.Count > 0 ? lines[0] : id);
                var descriptions = state.GetAttribute(DrawioRoundTripMetadata.DescriptionAttribute)?.Split('\n').ToList() ?? lines.Skip(1).ToList();
                switch (kind)
                {
                    case Kind.Choice: sb.Append(pad).Append("state ").Append(id).Append(" <<choice>>\n"); return;
                    case Kind.Fork: sb.Append(pad).Append("state ").Append(id).Append(" <<fork>>\n"); return;
                    case Kind.Join: sb.Append(pad).Append("state ").Append(id).Append(" <<join>>\n"); return;
                }
                name = DrawioToMermaidConverter.CapLabel(name, warnings);
                if (name.Length > 0 && name != id) sb.Append(pad).Append("state \"").Append(DrawioMermaidText.NeutralizeLabel(name).Replace("<br>", " ", StringComparison.Ordinal)).Append("\" as ").Append(id).Append('\n');
                else if (kind != Kind.Composite && descriptions.Count == 0) sb.Append(pad).Append(id).Append('\n');
                foreach (var description in descriptions.Where(d => d.Length > 0))
                {
                    sb.Append(pad).Append(id).Append(" : ").Append(DrawioMermaidText.EscapeFreeText(DrawioToMermaidConverter.CapLabel(description, warnings))).Append('\n');
                }
                if (kind == Kind.Composite)
                {
                    sb.Append(pad).Append("state ").Append(id).Append(" {\n");
                    var direction = state.GetAttribute(DrawioRoundTripMetadata.DirectionAttribute);
                    if (direction != null && Regex.IsMatch(direction, "^(TB|TD|BT|LR|RL)$")) sb.Append(pad).Append("    direction ").Append(direction).Append('\n');
                    WriteScope(state, depth + 1);
                    sb.Append(pad).Append("}\n");
                }
            }

            WriteScope(null, 1);

            var classDefs = DrawioRoundTripMetadata.DecodeClassDefs(info?.ClassDefs);
            foreach (var pair in classDefs.Where(p => Regex.IsMatch(p.Key, @"^[A-Za-z_][A-Za-z0-9_-]{0,63}$") && MermaidStyleValueValidator.IsSafeValue(p.Value.Replace(",", string.Empty).Replace(":", string.Empty))))
            {
                sb.Append("    classDef ").Append(pair.Key).Append(' ').Append(pair.Value).Append('\n');
            }
            foreach (var state in named)
            {
                var classes = state.GetAttribute("mdd-class");
                if (string.IsNullOrWhiteSpace(classes)) continue;
                foreach (var cls in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(c => classDefs.Any(p => p.Key == c)))
                {
                    sb.Append("    class ").Append(ids[state.Id]).Append(' ').Append(cls).Append('\n');
                }
            }
            return sb.ToString();
        }

        private static bool TransitionInRegion(string text, IEnumerable<DrawioCell> region, Dictionary<string, string> ids, Dictionary<string, Kind> kinds)
        {
            var names = region.Where(r => ids.ContainsKey(r.Id)).Select(r => ids[r.Id]).ToHashSet(StringComparer.Ordinal);
            var parts = text.Split(new[] { " --> ", " : " }, StringSplitOptions.None);
            return parts.Length >= 2 && (names.Contains(parts[0]) || names.Contains(parts[1])
                || (parts[0] == "[*]" && region.Any(r => kinds[r.Id] == Kind.Start)) || (parts[1] == "[*]" && region.Any(r => kinds[r.Id] == Kind.End)));
        }

        private static DrawioCell? CommonScope(DrawioCell a, DrawioCell b, Func<DrawioCell, DrawioCell?> scope)
        {
            var chain = new List<DrawioCell?>();
            for (var s = scope(a); s != null && chain.Count < 64; s = scope(s)) chain.Add(s);
            for (var s = scope(b); s != null; s = scope(s))
            {
                if (chain.Contains(s)) return s;
                if (chain.Count > 128) break;
            }
            return null;
        }

        private static Kind KindOf(DrawioGraph graph, DrawioCell cell)
        {
            switch (DrawioGraph.Kind(cell))
            {
                case "start": return Kind.Start;
                case "end": return Kind.End;
                case "choice": return Kind.Choice;
                case "fork": return Kind.Fork;
                case "join": return Kind.Join;
                case "composite": return Kind.Composite;
                case "concurrency": return Kind.Divider;
                case "state": return Kind.State;
            }
            var style = cell.Style;
            var shape = style.Get("shape");
            if (shape == "startState") return Kind.Start;
            if (shape == "endState") return Kind.End;
            if (style.HasBaseStyle("rhombus") || shape == "rhombus") return Kind.Choice;
            if (shape == "line" && (style.GetNumber("strokeWidth") ?? 1) >= 4) return Kind.Fork;
            if (style.HasBaseStyle("line") && graph.ParentVertex(cell) != null) return Kind.Divider;
            if (graph.IsContainer(cell)) return Kind.Composite;
            return Kind.State;
        }
    }
}
