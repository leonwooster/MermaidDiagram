using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Output of one page writer.</summary>
    internal sealed record DrawioPageConversion(string Mermaid, DrawioDiagramKind Kind, bool UsedRoundTripSource);

    /// <summary>
    /// draw.io → Mermaid (spec §5.5). Reads the file (<see cref="DrawioXmlReader"/>, never throws), picks the page,
    /// returns <c>mdd-source</c> verbatim when the fingerprint is unchanged (moving/resizing keeps the Mermaid), otherwise
    /// regenerates with the typed writer for <c>mdd-type</c> or the detected type (falling back to the flowchart writer
    /// with a warning). Labels/ids can't inject Mermaid (T18); links only when allowed (T19). Limits: 2,000 shapes +
    /// connectors, labels 500 chars, output 2 MB.
    /// </summary>
    internal static class DrawioToMermaidConverter
    {
        public const int MaxElements = 2000;
        public const int MaxLabelChars = 500;
        public const int MaxOutputChars = 2 * 1024 * 1024;
        public const string TypedFallbackMessage = "Imported as a flowchart";

        /// <summary>Reads <paramref name="text"/> and converts the selected page (or all pages into Markdown).</summary>
        public static DrawioImportResult Convert(string? text, DrawioImportOptions? options = null)
        {
            options ??= new DrawioImportOptions();
            var read = DrawioXmlReader.Read(text);
            if (!read.Success || read.Document == null) return DrawioImportResult.Fail(read.Error ?? DrawioXmlReader.DamagedMessage);
            return Convert(read.Document, options);
        }

        public static DrawioImportResult Convert(DrawioDocument document, DrawioImportOptions? options = null)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            options ??= new DrawioImportOptions();
            var names = document.Pages.Select((p, i) => string.IsNullOrWhiteSpace(p.Name) ? "Page-" + (i + 1).ToString(CultureInfo.InvariantCulture) : p.Name).ToList();
            var pageCount = document.Pages.Count;
            if (pageCount == 0) return DrawioImportResult.Fail("This draw.io file has no pages.", 0, names);

            var warnings = new List<DrawioWarning>(document.Warnings);
            try
            {
                if (options.AllPages)
                {
                    var sb = new StringBuilder();
                    var usedAll = true;
                    for (var i = 0; i < pageCount; i++)
                    {
                        var pageWarnings = new List<DrawioWarning>();
                        var conversion = ConvertPage(document.Pages[i], options, pageWarnings, out var error);
                        if (conversion == null) return DrawioImportResult.Fail(error ?? DrawioXmlReader.DamagedMessage, pageCount, names);
                        usedAll &= conversion.UsedRoundTripSource;
                        foreach (var w in pageWarnings) warnings.Add(new DrawioWarning(w.Code, names[i] + ": " + w.Message));
                        if (i > 0) sb.Append('\n');
                        sb.Append("## ").Append(SingleLine(names[i])).Append("\n\n```mermaid\n").Append(conversion.Mermaid.TrimEnd('\n')).Append("\n```\n");
                        if (sb.Length > MaxOutputChars) return DrawioImportResult.Fail(TooLargeOutput, pageCount, names);
                    }
                    return new DrawioImportResult
                    {
                        Success = true,
                        Mermaid = sb.ToString(),
                        Kind = DrawioDiagramKind.Unknown,
                        PageCount = pageCount,
                        PageNames = names,
                        UsedRoundTripSource = usedAll,
                        Warnings = warnings
                    };
                }

                if (options.PageIndex < 0 || options.PageIndex >= pageCount)
                {
                    return DrawioImportResult.Fail($"This file has {pageCount} page{(pageCount == 1 ? string.Empty : "s")}; page {options.PageIndex + 1} doesn't exist.", pageCount, names);
                }
                var single = ConvertPage(document.Pages[options.PageIndex], options, warnings, out var singleError);
                if (single == null) return DrawioImportResult.Fail(singleError ?? DrawioXmlReader.DamagedMessage, pageCount, names);
                if (pageCount > 1) warnings.Add(new DrawioWarning("W-MULTI-PAGE", $"This file has {pageCount} pages; imported '{names[options.PageIndex]}'."));
                return new DrawioImportResult
                {
                    Success = true,
                    Mermaid = single.Mermaid,
                    Kind = single.Kind,
                    PageCount = pageCount,
                    PageNames = names,
                    UsedRoundTripSource = single.UsedRoundTripSource,
                    Warnings = warnings
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return DrawioImportResult.Fail(DrawioXmlReader.DamagedMessage, pageCount, names);
            }
        }

        private const string TooLargeOutput = "The converted diagram is too large (over 2 MB).";

        /// <summary>One page → Mermaid; null with <paramref name="error"/> on a hard limit.</summary>
        internal static DrawioPageConversion? ConvertPage(DrawioPage page, DrawioImportOptions options, List<DrawioWarning> warnings, out string? error)
        {
            error = null;
            if (!options.IgnoreRoundTripSource)
            {
                var unchanged = DrawioRoundTripMetadata.TryGetUnchangedSource(page);
                if (unchanged != null)
                {
                    var type = DrawioTypeDetector.FromTypeName(DrawioRoundTripMetadata.Read(page)?.Type);
                    return new DrawioPageConversion(unchanged, type == DrawioDiagramKind.Unknown ? DrawioDiagramKind.Flowchart : type, true);
                }
            }

            var graph = new DrawioGraph(page);
            var count = graph.Vertices.Count + graph.Edges.Count;
            if (count > MaxElements)
            {
                error = $"This page is too large to convert ({count.ToString(CultureInfo.InvariantCulture)} shapes).";
                return null;
            }

            var kind = DrawioTypeDetector.Detect(page);
            string? mermaid = null;
            if (kind != DrawioDiagramKind.Flowchart)
            {
                var typedWarnings = new List<DrawioWarning>();
                try
                {
                    mermaid = kind switch
                    {
                        DrawioDiagramKind.Sequence => DrawioSequenceWriter.Write(graph, typedWarnings),
                        DrawioDiagramKind.Er => DrawioErWriter.Write(graph, typedWarnings),
                        DrawioDiagramKind.Class => DrawioClassWriter.Write(graph, typedWarnings),
                        DrawioDiagramKind.State => DrawioStateWriter.Write(graph, typedWarnings),
                        _ => null
                    };
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    mermaid = null;
                }
                if (mermaid == null)
                {
                    warnings.Add(new DrawioWarning("W-TYPED-FALLBACK", TypedFallbackMessage));
                    kind = DrawioDiagramKind.Flowchart;
                }
                else
                {
                    warnings.AddRange(typedWarnings);
                }
            }
            mermaid ??= DrawioFlowchartWriter.Write(graph, warnings);

            if (mermaid.Length > MaxOutputChars)
            {
                error = TooLargeOutput;
                return null;
            }
            return new DrawioPageConversion(mermaid, kind, false);
        }

        private static string SingleLine(string text) => Regex.Replace(text ?? string.Empty, @"[\r\n]+", " ").Trim();

        /// <summary>Label text cut to <see cref="MaxLabelChars"/> (adds the truncation warning once).</summary>
        internal static string CapLabel(string text, List<DrawioWarning> warnings)
        {
            var result = DrawioMermaidText.Truncate(text, MaxLabelChars, out var truncated);
            if (truncated && !warnings.Any(w => w.Code == "W-LABEL-TRUNCATED"))
            {
                warnings.Add(new DrawioWarning("W-LABEL-TRUNCATED", "Labels longer than 500 characters were cut."));
            }
            return result;
        }

        /// <summary>Assigns unique Mermaid ids: valid <c>mdd-id</c>s first (document order), then label slugs, then <c>&lt;fallback&gt;&lt;k&gt;</c>.</summary>
        internal static Dictionary<string, string> AssignIds(IEnumerable<DrawioCell> cells, Func<DrawioCell, string> label, string fallback,
                                                             Func<string, bool>? isValid = null, ISet<string>? taken = null)
        {
            isValid ??= DrawioMermaidText.IsValidMermaidId;
            var list = cells.ToList();
            var used = taken ?? new HashSet<string>(StringComparer.Ordinal);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var cell in list)
            {
                var mdd = cell.GetAttribute(DrawioRoundTripMetadata.IdAttribute);
                if (mdd != null && isValid(mdd) && used.Add(mdd)) result[cell.Id] = mdd;
            }
            var counter = 0;
            foreach (var cell in list)
            {
                if (result.ContainsKey(cell.Id)) continue;
                var slug = DrawioMermaidText.SlugFromLabel(label(cell));
                string id;
                if (slug != null && isValid(slug))
                {
                    id = slug;
                    var n = 2;
                    while (!used.Add(id)) id = slug + "_" + n++.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    do id = fallback + (++counter).ToString(CultureInfo.InvariantCulture);
                    while (!used.Add(id));
                }
                result[cell.Id] = id;
            }
            return result;
        }
    }

    /// <summary>The style tuple that survives into Mermaid <c>classDef</c>/<c>linkStyle</c> (spec §5.5 "Styles").</summary>
    internal sealed record DrawioStyleTuple(string? Fill, string? Stroke, string? Font, double? StrokeWidth, string? Dash, bool Bold)
    {
        public bool IsEmpty => Fill == null && Stroke == null && Font == null && StrokeWidth == null && Dash == null && !Bold;

        /// <summary>Mermaid style text (<c>fill:#…,stroke:#…,color:#…,stroke-width:2px,stroke-dasharray:5 5,font-weight:bold</c>).</summary>
        public string ToMermaid(bool isEdge)
        {
            var parts = new List<string>();
            if (Fill != null && !isEdge) parts.Add("fill:" + Fill);
            if (Stroke != null) parts.Add("stroke:" + Stroke);
            if (Font != null) parts.Add("color:" + Font);
            if (StrokeWidth != null) parts.Add("stroke-width:" + DrawioStyle.FormatNumber(StrokeWidth.Value) + "px");
            if (Dash != null) parts.Add("stroke-dasharray:" + Dash);
            if (Bold) parts.Add("font-weight:bold");
            return string.Join(",", parts);
        }

        /// <summary>
        /// The tuple of a vertex style; keys equal to <paramref name="shapeDefaults"/> (intrinsic shape colours) and draw.io
        /// defaults (<c>#ffffff</c> fill, <c>#000000</c> stroke/font, <c>none</c>, <c>default</c>, width 1) are dropped.
        /// </summary>
        public static DrawioStyleTuple ForVertex(DrawioStyle style, DrawioStyle? shapeDefaults)
        {
            string? Color(string key, string dropped)
            {
                var raw = style.Get(key);
                if (raw == null || (shapeDefaults != null && shapeDefaults.Get(key) == raw)) return null;
                var value = DrawioColorMap.FromDrawio(raw);
                return value == dropped ? null : value;
            }
            var width = style.GetNumber("strokeWidth");
            if (width is <= 0 or 1 || (width != null && shapeDefaults?.GetNumber("strokeWidth") == width)) width = null;
            if (width != null) width = System.Math.Min(width.Value, MermaidStyleValueValidator.MaxStrokeWidth);
            string? dash = null;
            if (style.IsTrue("dashed") && !(shapeDefaults?.IsTrue("dashed") ?? false)) dash = DashOf(style) ?? "5 5";
            var bold = ((int)(style.GetNumber("fontStyle") ?? 0) & 1) == 1;
            return new DrawioStyleTuple(Color("fillColor", "#ffffff"), Color("strokeColor", "#000000"), Color("fontColor", "#000000"), width, dash, bold);
        }

        /// <summary>
        /// The tuple of an edge style beyond what the link token carries: stroke/font colour, width other than the
        /// token's (1, or 3 for thick), dash pattern only when explicit.
        /// </summary>
        public static DrawioStyleTuple ForEdge(DrawioStyle style, bool thick)
        {
            var strokeRaw = style.Get("strokeColor");
            var stroke = strokeRaw == "none" ? null : DrawioColorMap.FromDrawio(strokeRaw);
            if (stroke == "#000000") stroke = null;
            var font = DrawioColorMap.FromDrawio(style.Get("fontColor"));
            if (font == "#000000") font = null;
            var width = style.GetNumber("strokeWidth");
            if (width != null && (width <= 0 || width == (thick ? 3 : 1))) width = null;
            if (width != null) width = System.Math.Min(width.Value, MermaidStyleValueValidator.MaxStrokeWidth);
            var dash = style.IsTrue("dashed") ? DashOf(style) : null;
            return new DrawioStyleTuple(null, stroke, font, width, dash, false);
        }

        private static string? DashOf(DrawioStyle style)
        {
            var pattern = style.Get("dashPattern");
            if (string.IsNullOrWhiteSpace(pattern)) return null;
            var parts = pattern.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => double.TryParse(p, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v <= MermaidStyleValueValidator.MaxDashValue)
                .Take(MermaidStyleValueValidator.MaxDashValues).ToList();
            return parts.Count == 0 ? null : string.Join(" ", parts);
        }
    }

    /// <summary>The generic flowchart writer (spec §5.5 step 4): works for any draw.io page.</summary>
    internal static class DrawioFlowchartWriter
    {
        private const string Indent = "    ";

        private static readonly Regex HeaderDirection = new(@"^\s*(?:graph|flowchart|flowchart-elk)\s+(?<dir>TB|TD|BT|LR|RL)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string Write(DrawioGraph graph, List<DrawioWarning> warnings)
        {
            var info = DrawioRoundTripMetadata.Read(graph.Page);
            var containers = graph.Vertices.Where(graph.IsContainer).ToList();
            var containerSet = containers.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            var leaves = graph.Vertices.Where(v => !containerSet.Contains(v.Id)).ToList();

            // Ids: nodes and subgraphs share one namespace
            var taken = new HashSet<string>(StringComparer.Ordinal);
            var ids = DrawioToMermaidConverter.AssignIds(containers.Concat(leaves).ToList(), DrawioGraph.Label, "n", null, taken);
            foreach (var container in containers)
            {
                // Containers without a usable name get "sg<k>" instead of "n<k>"
                var assigned = ids[container.Id];
                if (Regex.IsMatch(assigned, @"^n\d+$") && container.GetAttribute(DrawioRoundTripMetadata.IdAttribute) != assigned)
                {
                    var k = 1;
                    string id;
                    do id = "sg" + (k++).ToString(CultureInfo.InvariantCulture);
                    while (!taken.Add(id));
                    ids[container.Id] = id;
                }
            }

            var direction = DirectionFrom(info?.Header) ?? InferDirection(graph, leaves);
            var sb = new StringBuilder();
            sb.Append("flowchart ").Append(direction).Append('\n');

            var styleDropped = false;
            var nodeTuples = new List<(string Id, DrawioStyleTuple Tuple)>();

            void WriteNode(DrawioCell cell, int depth)
            {
                var label = DrawioToMermaidConverter.CapLabel(DrawioGraph.Label(cell), warnings);
                var canonical = DrawioFlowShapes.FromDrawioStyle(cell.Style, cell.GetAttribute(DrawioRoundTripMetadata.ShapeAttribute), out var known);
                if (!known) Warn(warnings, "W-SHAPE-RECT", "Some draw.io shapes became rectangles.");
                var id = ids[cell.Id];
                if (label.Length == 0) label = id;
                sb.Append(' ', 4 * depth).Append(DrawioFlowShapes.ToMermaidNode(id, canonical, label)).Append('\n');
                var shapeDefaults = DrawioFlowShapes.Get(canonical) is { } shape ? DrawioStyle.Parse(shape.Style) : null;
                nodeTuples.Add((id, DrawioStyleTuple.ForVertex(cell.Style, shapeDefaults)));
                styleDropped |= HasDroppedStyle(cell.Style);
            }

            void WriteContainer(DrawioCell container, int depth)
            {
                var id = ids[container.Id];
                var title = DrawioToMermaidConverter.CapLabel(DrawioGraph.Label(container), warnings);
                sb.Append(' ', 4 * depth).Append("subgraph ").Append(id);
                if (title.Length > 0 && title != id) sb.Append(" [\"").Append(DrawioMermaidText.NeutralizeLabel(title)).Append("\"]");
                sb.Append('\n');
                var innerDirection = container.GetAttribute(DrawioRoundTripMetadata.DirectionAttribute);
                if (innerDirection != null && Regex.IsMatch(innerDirection, "^(TB|TD|BT|LR|RL)$")) sb.Append(' ', 4 * (depth + 1)).Append("direction ").Append(innerDirection).Append('\n');
                foreach (var child in graph.ChildVertices(container).Where(c => !containerSet.Contains(c.Id))) WriteNode(child, depth + 1);
                foreach (var child in graph.ChildVertices(container).Where(c => containerSet.Contains(c.Id))) WriteContainer(child, depth + 1);
                sb.Append(' ', 4 * depth).Append("end\n");
                nodeTuples.Add((id, DrawioStyleTuple.ForVertex(container.Style, DrawioStyle.Parse(DrawioFlowchartMapper.ContainerStyle))));
            }

            foreach (var container in containers.Where(c => graph.ParentVertex(c) == null || !containerSet.Contains(c.ParentId!))) WriteContainer(container, 1);
            foreach (var leaf in leaves.Where(l => graph.ParentVertex(l) == null || !containerSet.Contains(l.ParentId!))) WriteNode(leaf, 1);

            // Edges
            var endpoints = graph.Vertices.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
            var linkTuples = new List<(int Ordinal, DrawioStyleTuple Tuple)>();
            var ordinal = 0;
            foreach (var edge in graph.Edges)
            {
                var source = graph.Resolve(edge.SourceId, endpoints);
                var target = graph.Resolve(edge.TargetId, endpoints);
                if (source == null || target == null)
                {
                    Warn(warnings, "W-DANGLING-EDGE", "Connectors without both ends were skipped.");
                    continue;
                }
                var (token, thick, reverse) = LinkToken(edge);
                if (reverse) (source, target) = (target, source);
                var label = DrawioToMermaidConverter.CapLabel(graph.EdgeLabel(edge), warnings);
                sb.Append(Indent).Append(ids[source.Id]).Append(' ').Append(token);
                if (label.Length > 0 && token != "~~~") sb.Append('|').Append(DrawioMermaidText.EscapeEdgeLabel(label)).Append('|');
                sb.Append(' ').Append(ids[target.Id]).Append('\n');
                if (token != "~~~") linkTuples.Add((ordinal, DrawioStyleTuple.ForEdge(edge.Style, thick)));
                styleDropped |= HasDroppedStyle(edge.Style);
                ordinal++;
            }

            WriteClassDefs(sb, nodeTuples, info?.ClassDefs);
            WriteLinkStyles(sb, linkTuples);
            WriteClicks(sb, graph, ids, warnings);

            if (styleDropped) Warn(warnings, "W-STYLE-DROPPED", "Gradients, shadows and sketch styles were dropped.");
            return sb.ToString();
        }

        /// <summary>Mermaid link token for an edge style; <c>reverse</c> when only a start arrow is drawn.</summary>
        internal static (string Token, bool Thick, bool Reverse) LinkToken(DrawioCell edge)
        {
            var style = edge.Style;
            if (DrawioGraph.Kind(edge) == "invisible-edge" || style.Get("strokeColor") == "none") return ("~~~", false, false);
            string? Head(string? arrow) => arrow switch
            {
                null => "arrow",
                "none" or "" => null,
                "oval" or "circle" or "ERzeroToOne" => "circle",
                "cross" => "cross",
                _ => "arrow"
            };
            var end = Head(style.Get("endArrow"));
            var startRaw = style.Get("startArrow");
            var start = startRaw == null ? null : Head(startRaw);
            var reverse = false;
            if (end == null && start != null)
            {
                end = start;
                start = null;
                reverse = true;
            }
            var dotted = style.IsTrue("dashed");
            var thick = !dotted && (style.GetNumber("strokeWidth") ?? 1) >= 3;
            var body = dotted ? "-.-" : thick ? "==" : "--";
            string token;
            if (end == null)
            {
                token = dotted ? "-.-" : thick ? "===" : "---";
            }
            else
            {
                var head = end switch { "circle" => "o", "cross" => "x", _ => ">" };
                token = dotted ? (head == ">" ? "-.->" : "-.-" + head) : body + head;
                if (start == "arrow" && head == ">") token = "<" + token;
            }
            return (token, thick, reverse);
        }

        private static bool HasDroppedStyle(DrawioStyle style) =>
            (style.Get("gradientColor") is { } g && g != "none") || style.IsTrue("shadow") || style.IsTrue("sketch");

        private static void WriteClassDefs(StringBuilder sb, List<(string Id, DrawioStyleTuple Tuple)> tuples, string? encodedClassDefs)
        {
            var originals = DrawioRoundTripMetadata.DecodeClassDefs(encodedClassDefs)
                .Select(p => (Name: p.Key, Tuple: TupleOfMermaid(p.Value)))
                .Where(p => Regex.IsMatch(p.Name, @"^[A-Za-z_][A-Za-z0-9_-]{0,63}$"))
                .ToList();
            var styled = tuples.Where(t => !t.Tuple.IsEmpty).ToList();
            if (styled.Count == 0) return;

            var names = new List<(string Name, DrawioStyleTuple Tuple)>();
            var used = new HashSet<string>(originals.Select(o => o.Name), StringComparer.Ordinal);
            var k = 1;
            foreach (var (_, tuple) in styled)
            {
                if (names.Any(n => n.Tuple == tuple)) continue;
                var original = originals.FirstOrDefault(o => o.Tuple == tuple && o.Name != "default");
                string name;
                if (original.Name != null)
                {
                    name = original.Name;
                }
                else
                {
                    do name = "s" + (k++).ToString(CultureInfo.InvariantCulture);
                    while (used.Contains(name) || names.Any(n => n.Name == name));
                }
                names.Add((name, tuple));
            }
            foreach (var (name, tuple) in names) sb.Append(Indent).Append("classDef ").Append(name).Append(' ').Append(tuple.ToMermaid(false)).Append('\n');
            foreach (var (name, tuple) in names)
            {
                var members = styled.Where(s => s.Tuple == tuple).Select(s => s.Id).Distinct().ToList();
                sb.Append(Indent).Append("class ").Append(string.Join(",", members)).Append(' ').Append(name).Append('\n');
            }
        }

        private static void WriteLinkStyles(StringBuilder sb, List<(int Ordinal, DrawioStyleTuple Tuple)> tuples)
        {
            var groups = tuples.Where(t => !t.Tuple.IsEmpty).GroupBy(t => t.Tuple).ToList();
            foreach (var group in groups)
            {
                sb.Append(Indent).Append("linkStyle ").Append(string.Join(",", group.Select(g => g.Ordinal.ToString(CultureInfo.InvariantCulture))))
                  .Append(' ').Append(group.Key.ToMermaid(true)).Append('\n');
            }
        }

        private static void WriteClicks(StringBuilder sb, DrawioGraph graph, Dictionary<string, string> ids, List<DrawioWarning> warnings)
        {
            foreach (var cell in graph.Vertices)
            {
                var link = cell.GetAttribute("link");
                if (string.IsNullOrWhiteSpace(link) || !ids.TryGetValue(cell.Id, out var id)) continue;
                if (!MermaidSourceEditService.IsAllowedLinkTarget(link) || link.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                {
                    Warn(warnings, "W-LINK-DROPPED", "Links that aren't http(s) or relative file links were dropped.");
                    continue;
                }
                sb.Append(Indent).Append("click ").Append(id).Append(" href \"").Append(link.Replace("\"", "%22", StringComparison.Ordinal)).Append('"');
                var tooltip = cell.GetAttribute("tooltip");
                if (!string.IsNullOrWhiteSpace(tooltip))
                {
                    sb.Append(" \"").Append(DrawioMermaidText.NeutralizeLabel(Regex.Replace(tooltip, @"[\r\n]+", " ").Trim()).Replace("<br>", " ", StringComparison.Ordinal)).Append('"');
                }
                sb.Append('\n');
            }
        }

        /// <summary>The tuple a Mermaid classDef style text produces after export (so names match on re-import).</summary>
        internal static DrawioStyleTuple TupleOfMermaid(string styleText)
        {
            var style = new DrawioStyle();
            MermaidToDrawioConverter.ApplyMermaidStyle(style, MermaidStyleDirectiveParser.ParseStyle(styleText), isEdge: false);
            return DrawioStyleTuple.ForVertex(style, null);
        }

        internal static string? DirectionFrom(string? header)
        {
            if (string.IsNullOrEmpty(header)) return null;
            var match = HeaderDirection.Match(header);
            return match.Success ? match.Groups["dir"].Value.ToUpperInvariant() : null;
        }

        /// <summary><c>LR</c> when the median horizontal distance between connected shapes is ≥ 1.2 × the vertical one, else <c>TD</c>.</summary>
        internal static string InferDirection(DrawioGraph graph, IReadOnlyList<DrawioCell> leaves)
        {
            var set = leaves.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
            var dx = new List<double>();
            var dy = new List<double>();
            foreach (var edge in graph.Edges)
            {
                var source = graph.Resolve(edge.SourceId, set);
                var target = graph.Resolve(edge.TargetId, set);
                if (source == null || target == null || source == target) continue;
                var a = graph.AbsoluteBox(source);
                var b = graph.AbsoluteBox(target);
                dx.Add(System.Math.Abs(a.CenterX - b.CenterX));
                dy.Add(System.Math.Abs(a.CenterY - b.CenterY));
            }
            if (dx.Count == 0) return "TD";
            return Median(dx) >= 1.2 * Median(dy) && Median(dx) > 0 ? "LR" : "TD";
        }

        private static double Median(List<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            var mid = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        }

        internal static void Warn(List<DrawioWarning> warnings, string code, string message)
        {
            if (!warnings.Any(w => w.Code == code && w.Message == message)) warnings.Add(new DrawioWarning(code, message));
        }
    }
}
