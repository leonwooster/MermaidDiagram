using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>A flowchart shape: its canonical Mermaid 11 name (<c>mdd-shape</c>), draw.io style and sizing rule.</summary>
    internal sealed record DrawioFlowShape(string Name, string Style, bool Square = false, double? FixedWidth = null, double? FixedHeight = null, bool Approximate = false);

    /// <summary>
    /// The flowchart shape table (spec §5.4), shared by export (Mermaid delimiters / <c>@{ shape }</c> names →
    /// draw.io style) and import (<see cref="FromDrawioStyle"/> and <see cref="ToMermaidNode"/>).
    /// </summary>
    internal static class DrawioFlowShapes
    {
        private const string Box = "whiteSpace=wrap;html=1;";

        public static readonly DrawioFlowShape Rect = new("rect", "rounded=0;" + Box);

        private static readonly Dictionary<string, DrawioFlowShape> Canonical = new(StringComparer.Ordinal)
        {
            ["rect"] = Rect,
            ["rounded"] = new("rounded", "rounded=1;" + Box + "arcSize=20;"),
            ["stadium"] = new("stadium", "rounded=1;" + Box + "arcSize=50;"),
            ["subproc"] = new("subproc", "shape=process;" + Box + "backgroundOutline=1;"),
            ["cyl"] = new("cyl", "shape=cylinder3;" + Box + "boundedLbl=1;backgroundOutline=1;size=12;"),
            ["circle"] = new("circle", "ellipse;" + Box + "aspect=fixed;", Square: true),
            ["dbl-circ"] = new("dbl-circ", "ellipse;shape=doubleEllipse;" + Box + "aspect=fixed;", Square: true),
            ["asymmetric"] = new("asymmetric", "shape=step;perimeter=stepPerimeter;" + Box + "fixedSize=1;size=12;flipH=1;"),
            ["diam"] = new("diam", "rhombus;" + Box, Square: true),
            ["hex"] = new("hex", "shape=hexagon;perimeter=hexagonPerimeter2;" + Box + "fixedSize=1;size=12;"),
            ["lean-r"] = new("lean-r", "shape=parallelogram;perimeter=parallelogramPerimeter;" + Box + "fixedSize=1;size=12;"),
            ["lean-l"] = new("lean-l", "shape=parallelogram;perimeter=parallelogramPerimeter;" + Box + "fixedSize=1;size=12;flipH=1;"),
            ["trap-b"] = new("trap-b", "shape=trapezoid;perimeter=trapezoidPerimeter;" + Box + "fixedSize=1;size=12;"),
            ["trap-t"] = new("trap-t", "shape=trapezoid;perimeter=trapezoidPerimeter;" + Box + "fixedSize=1;size=12;flipV=1;"),
            ["doc"] = new("doc", "shape=document;" + Box + "boundedLbl=1;"),
            ["docs"] = new("docs", "shape=mxgraph.flowchart.multi-document;" + Box),
            ["notch-rect"] = new("notch-rect", "shape=card;" + Box),
            ["text"] = new("text", "text;strokeColor=none;fillColor=none;html=1;align=center;verticalAlign=middle;whiteSpace=wrap;"),
            ["fork"] = new("fork", "rounded=0;html=1;fillColor=#000000;strokeColor=none;", FixedWidth: 80, FixedHeight: 10),
            ["sm-circ"] = new("sm-circ", "ellipse;html=1;aspect=fixed;fillColor=#000000;strokeColor=#000000;", FixedWidth: 14, FixedHeight: 14),
            ["fr-circ"] = new("fr-circ", "ellipse;shape=endState;html=1;fillColor=#000000;strokeColor=#000000;aspect=fixed;", FixedWidth: 30, FixedHeight: 30),
            ["delay"] = new("delay", "shape=delay;" + Box),
            ["h-cyl"] = new("h-cyl", "shape=cylinder3;" + Box + "boundedLbl=1;backgroundOutline=1;size=12;direction=south;"),
            ["lin-cyl"] = new("lin-cyl", "shape=datastore;" + Box),
            ["curv-trap"] = new("curv-trap", "shape=display;" + Box),
            ["div-rect"] = new("div-rect", "shape=internalStorage;" + Box + "backgroundOutline=1;dx=0;dy=14;"),
            ["tri"] = new("tri", "triangle;direction=north;" + Box),
            ["flag"] = new("flag", "shape=tape;" + Box),
            ["hourglass"] = new("hourglass", "shape=collate;" + Box),
            ["brace"] = new("brace", "shape=curlyBracket;rounded=1;" + Box + "labelPosition=right;align=left;"),
            ["bolt"] = new("bolt", "shape=mxgraph.basic.flash;" + Box, Approximate: true)
        };

        private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["rectangle"] = "rect", ["proc"] = "rect", ["process"] = "rect",
            ["event"] = "rounded",
            ["pill"] = "stadium", ["terminal"] = "stadium",
            ["subroutine"] = "subproc", ["framed-rectangle"] = "subproc", ["fr-rect"] = "subproc",
            ["cylinder"] = "cyl", ["database"] = "cyl", ["db"] = "cyl",
            ["circ"] = "circle",
            ["double-circle"] = "dbl-circ",
            ["odd"] = "asymmetric",
            ["diamond"] = "diam", ["decision"] = "diam", ["question"] = "diam", ["rhombus"] = "diam",
            ["hexagon"] = "hex", ["prepare"] = "hex",
            ["lean-right"] = "lean-r", ["in-out"] = "lean-r",
            ["lean-left"] = "lean-l", ["out-in"] = "lean-l",
            ["trapezoid-bottom"] = "trap-b", ["priority"] = "trap-b", ["trapezoid"] = "trap-b",
            ["trapezoid-top"] = "trap-t", ["manual"] = "trap-t", ["inv-trapezoid"] = "trap-t",
            ["document"] = "doc",
            ["documents"] = "docs", ["st-doc"] = "docs", ["stacked-document"] = "docs",
            ["card"] = "notch-rect", ["notched-rectangle"] = "notch-rect",
            ["join"] = "fork",
            ["small-circle"] = "sm-circ", ["start"] = "sm-circ",
            ["framed-circle"] = "fr-circ", ["stop"] = "fr-circ",
            ["half-rounded-rectangle"] = "delay",
            ["das"] = "h-cyl", ["horizontal-cylinder"] = "h-cyl",
            ["disk"] = "lin-cyl", ["lined-cylinder"] = "lin-cyl",
            ["curved-trapezoid"] = "curv-trap", ["display"] = "curv-trap",
            ["div-proc"] = "div-rect", ["divided-rectangle"] = "div-rect", ["divided-process"] = "div-rect",
            ["triangle"] = "tri", ["extract"] = "tri",
            ["paper-tape"] = "flag",
            ["collate"] = "hourglass",
            ["comment"] = "brace", ["brace-l"] = "brace",
            ["com-link"] = "bolt", ["lightning-bolt"] = "bolt"
        };

        /// <summary>Canonical names with a classic delimiter form (the import writer prefers those).</summary>
        private static readonly Dictionary<string, (string Open, string Close)> Delimiters = new(StringComparer.Ordinal)
        {
            ["rect"] = ("[", "]"), ["rounded"] = ("(", ")"), ["stadium"] = ("([", "])"), ["subproc"] = ("[[", "]]"),
            ["cyl"] = ("[(", ")]"), ["circle"] = ("((", "))"), ["dbl-circ"] = ("(((", ")))"), ["asymmetric"] = (">", "]"),
            ["diam"] = ("{", "}"), ["hex"] = ("{{", "}}"), ["lean-r"] = ("[/", "/]"), ["lean-l"] = ("[\\", "\\]"),
            ["trap-b"] = ("[/", "\\]"), ["trap-t"] = ("[\\", "/]")
        };

        /// <summary>The canonical shape names (for tests and the linter list).</summary>
        public static IEnumerable<string> Names => Canonical.Keys;

        /// <summary>Canonical name for a Mermaid 11 shape name or alias; null when unknown.</summary>
        public static string? Canonicalize(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var key = name.Trim().ToLowerInvariant();
            if (Canonical.ContainsKey(key)) return key;
            return Aliases.TryGetValue(key, out var canonical) ? canonical : null;
        }

        public static DrawioFlowShape? Get(string? canonicalName) =>
            canonicalName != null && Canonical.TryGetValue(canonicalName, out var shape) ? shape : null;

        /// <summary>Shape of a classic delimiter pair (<c>[</c>…<c>]</c>, <c>[/</c>…<c>\]</c>, …).</summary>
        public static DrawioFlowShape FromDelimiters(string? open, string? close)
        {
            if (open == null) return Rect;
            var name = open switch
            {
                "[" => "rect",
                "(" => "rounded",
                "([" => "stadium",
                "[[" => "subproc",
                "[(" => "cyl",
                "((" => "circle",
                "(((" => "dbl-circ",
                ">" => "asymmetric",
                "{" => "diam",
                "{{" => "hex",
                "[/" => close == "\\]" ? "trap-b" : "lean-r",
                "[\\" => close == "/]" ? "trap-t" : "lean-l",
                _ => "rect"
            };
            return Canonical[name];
        }

        /// <summary>
        /// Canonical shape of a draw.io vertex (inverse of the table): <c>mdd-shape</c> wins, then the style's shape
        /// keys. <paramref name="known"/> is false when the style was not recognised (written as a rectangle + warning).
        /// </summary>
        public static string FromDrawioStyle(DrawioStyle style, string? mddShape, out bool known)
        {
            known = true;
            var fromAttribute = Canonicalize(mddShape);
            if (fromAttribute != null) return fromAttribute;

            var shape = style.Get("shape");
            var flipH = style.IsTrue("flipH");
            var flipV = style.IsTrue("flipV");
            switch (shape)
            {
                case "doubleEllipse": return "dbl-circ";
                case "endState": return "fr-circ";
                case "startState": return "sm-circ";
                case "ellipse": return "circle";
                case "rhombus": return "diam";
                case "hexagon": return "hex";
                case "cylinder3":
                case "cylinder":
                    return style.Get("direction") is "south" or "north" ? "h-cyl" : "cyl";
                case "datastore": return "lin-cyl";
                case "process": return "subproc";
                case "parallelogram": return flipH ? "lean-l" : "lean-r";
                case "trapezoid": return flipV ? "trap-t" : "trap-b";
                case "step": return "asymmetric";
                case "document": return "doc";
                case "mxgraph.flowchart.multi-document": return "docs";
                case "card": return "notch-rect";
                case "delay": return "delay";
                case "display": return "curv-trap";
                case "internalStorage": return "div-rect";
                case "tape": return "flag";
                case "collate": return "hourglass";
                case "triangle": return "tri";
                case "curlyBracket": return "brace";
                case "mxgraph.flowchart.decision": return "diam";
                case "mxgraph.flowchart.terminator": return "stadium";
                case "mxgraph.flowchart.database": return "cyl";
                case "mxgraph.flowchart.document": return "doc";
                case "mxgraph.flowchart.predefined_process": return "subproc";
                case "mxgraph.flowchart.start_1":
                case "mxgraph.flowchart.on-page_reference":
                    return "circle";
                case "label":
                case "rect":
                case "rectangle":
                case null or "":
                    break;
                default:
                    known = false;
                    return "rect";
            }

            if (style.HasBaseStyle("ellipse")) return "circle";
            if (style.HasBaseStyle("rhombus")) return "diam";
            if (style.HasBaseStyle("triangle")) return "tri";
            if (style.HasBaseStyle("text")) return "text";
            if (style.HasBaseStyle("swimlane")) return "rect";
            var unknownBase = style.BaseStyles.FirstOrDefault(b => b is not ("rounded" or "whiteSpace" or "html" or "label" or "group"));
            if (unknownBase != null && !unknownBase.Contains('='))
            {
                known = false;
                return "rect";
            }
            if (style.IsTrue("rounded"))
            {
                var arc = style.GetNumber("arcSize");
                return arc is >= 40 ? "stadium" : "rounded";
            }
            return "rect";
        }

        /// <summary>
        /// The Mermaid node token for <paramref name="id"/> with shape <paramref name="canonical"/> and plain
        /// <paramref name="label"/>: a bare id for a rectangle labelled with its id, a delimiter form when one exists,
        /// else <c>id@{ shape: name, label: "…" }</c>.
        /// </summary>
        public static string ToMermaidNode(string id, string canonical, string label)
        {
            if (Delimiters.TryGetValue(canonical, out var delimiters))
            {
                if (canonical == "rect" && label == id) return id;
                var text = DrawioMermaidText.EscapeLabel(label.Length == 0 ? " " : label);
                if (canonical is "lean-r" or "lean-l" or "trap-b" or "trap-t" && !text.StartsWith('"')) text = "\"" + text + "\"";
                return id + delimiters.Open + text + delimiters.Close;
            }
            var body = DrawioMermaidText.NeutralizeLabel(label).Replace("{", "#123;", StringComparison.Ordinal).Replace("}", "#125;", StringComparison.Ordinal);
            return label == id || label.Length == 0
                ? id + "@{ shape: " + canonical + " }"
                : id + "@{ shape: " + canonical + ", label: \"" + body + "\" }";
        }
    }

    /// <summary>Flowchart → draw.io cells (spec §5.4 flowchart table).</summary>
    internal static class DrawioFlowchartMapper
    {
        public const string ContainerStyle = "swimlane;startSize=24;html=1;whiteSpace=wrap;collapsible=0;container=1;";

        public const string EdgeBaseStyle = "endArrow=classic;html=1;rounded=0;edgeStyle=orthogonalEdgeStyle;";

        public static bool Map(string[] lines, DiagramBlock block, DrawioMapContext context)
        {
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null) return false;
            var structure = DrawioFlowchartStructure.Build(model, lines);
            var styles = MermaidStyleDirectiveParser.Parse(model);
            CollectClassDefs(model, context);

            // Cell ids
            var cellIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var subgraph in structure.Subgraphs) cellIds[subgraph.Id] = context.AllocateId("c", subgraph.Id);
            var nodeIds = model.NodeIds.Where(id => !model.SubgraphIds.Contains(id)).ToList();
            foreach (var id in nodeIds) cellIds[id] = context.AllocateId("n", id);

            // Labels, shapes, sizes
            var info = new Dictionary<string, (DrawioExportLabel Label, DrawioFlowShape Shape, string? UnknownName)>(StringComparer.Ordinal);
            foreach (var id in nodeIds)
            {
                model.Declarations.TryGetValue(id, out var declaration);
                var attributed = model.Statements.SelectMany(s => s.Groups).SelectMany(g => g).FirstOrDefault(n => n.Id == id && n.Attributes != null);
                var (attrShape, attrLabel) = DrawioFlowchartStructure.ParseAttributes(attributed?.Attributes);
                string? unknown = null;
                DrawioFlowShape shape;
                if (attrShape != null)
                {
                    var canonical = DrawioFlowShapes.Canonicalize(attrShape);
                    if (canonical == null)
                    {
                        unknown = attrShape;
                        shape = DrawioFlowShapes.Rect;
                    }
                    else
                    {
                        shape = DrawioFlowShapes.Get(canonical)!;
                    }
                }
                else
                {
                    shape = DrawioFlowShapes.FromDelimiters(declaration?.ShapeOpen, declaration?.ShapeClose);
                }
                var raw = attrLabel ?? declaration?.Label ?? id;
                info[id] = (DrawioMermaidText.ToDrawioLabel(raw), shape, unknown);
            }

            var layoutNodes = new List<DrawioLayoutNode>();
            foreach (var subgraph in structure.Subgraphs)
            {
                layoutNodes.Add(new DrawioLayoutNode(subgraph.Id, 120, 60, subgraph.ParentId, true));
            }
            foreach (var id in nodeIds)
            {
                var (label, shape, _) = info[id];
                var size = DrawioLayoutEngine.SizeForLabel(label.PlainText, shape.Square);
                var width = shape.FixedWidth ?? size.Width;
                var height = shape.FixedHeight ?? size.Height;
                structure.Membership.TryGetValue(id, out var parent);
                layoutNodes.Add(new DrawioLayoutNode(id, width, height, parent));
            }
            var leafIds = new HashSet<string>(nodeIds, StringComparer.Ordinal);
            var links = model.Edges.Where(e => leafIds.Contains(e.From) && leafIds.Contains(e.To) && e.From != e.To)
                .Select(e => new DrawioLayoutLink(e.From, e.To)).ToList();
            var boxes = MermaidToDrawioConverter.LayoutBoxes(context, layoutNodes, links, structure.Direction, out var usedHint, out var hintShift);

            // Containers
            var icons = styles.Icons.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.Last().IconId, StringComparer.Ordinal);
            foreach (var subgraph in structure.Subgraphs)
            {
                var title = DrawioMermaidText.ToDrawioLabel(subgraph.Title);
                var style = DrawioStyle.Parse(ContainerStyle);
                MermaidToDrawioConverter.ApplyLabelFlags(context, style, title);
                MermaidToDrawioConverter.ApplyMermaidStyle(style, EffectiveNodeStyle(styles, subgraph.Id), isEdge: false);
                var parent = subgraph.ParentId == null ? null : cellIds[subgraph.ParentId];
                var cell = context.AddVertex(cellIds[subgraph.Id], parent, title.Html, style, boxes[subgraph.Id], subgraph.Id, "cluster");
                if (subgraph.Direction != null) cell.SetAttribute(DrawioRoundTripMetadata.DirectionAttribute, subgraph.Direction);
            }

            // Nodes
            foreach (var id in nodeIds)
            {
                var (label, shape, unknown) = info[id];
                var style = DrawioStyle.Parse(shape.Style);
                MermaidToDrawioConverter.ApplyLabelFlags(context, style, label);
                MermaidToDrawioConverter.ApplyMermaidStyle(style, EffectiveNodeStyle(styles, id), isEdge: false);
                structure.Membership.TryGetValue(id, out var member);
                var parent = member == null ? null : cellIds[member];
                var cell = context.AddVertex(cellIds[id], parent, label.Html, style, boxes[id], id, "node");
                cell.SetAttribute(DrawioRoundTripMetadata.ShapeAttribute, unknown ?? shape.Name);
                if (unknown != null) context.Warn("W-SHAPE-APPROX", $"Shape '{unknown}' became a rectangle in draw.io.");
                else if (shape.Approximate) context.Warn("W-SHAPE-APPROX", $"Shape '{shape.Name}' is approximated in draw.io.");
                if (icons.TryGetValue(id, out var icon))
                {
                    cell.SetAttribute(DrawioRoundTripMetadata.IconAttribute, icon);
                    context.Warn("W-ICON", "Icon-pack icons aren't drawn in draw.io (kept for the round trip).");
                }
            }

            ApplyClicks(structure, cellIds, context);

            // Edges
            var statements = model.Statements;
            foreach (var edge in model.Edges)
            {
                if (!cellIds.TryGetValue(edge.From, out var source) || !cellIds.TryGetValue(edge.To, out var target)) continue;
                var linkText = statements[edge.StatementIndex].Links[edge.LinkIndex].Text;
                var link = DrawioFlowchartStructure.ParseLink(linkText);
                var style = EdgeStyle(link);
                MermaidToDrawioConverter.ApplyMermaidStyle(style, EffectiveLinkStyle(styles, edge.Ordinal), isEdge: true);
                var label = DrawioMermaidText.ToDrawioLabel(edge.Label ?? string.Empty);
                MermaidToDrawioConverter.ApplyLabelFlags(context, style, label);
                var kind = link.Line == "invisible" ? "invisible-edge" : "edge";
                var cell = context.AddEdge(context.AllocateId("e", edge.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    null, source, target, label.Html, style, null, kind);
                cell.SetAttribute(DrawioRoundTripMetadata.IdAttribute, edge.From + ">" + edge.To + "#" + edge.Occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (usedHint) AddHintPoints(context.Hint!, edge.Ordinal, hintShift, cell);
            }

            foreach (var linkStyle in styles.LinkStyles)
            {
                if (linkStyle.Style.Extra.Any(p => p.Key.StartsWith("interpolate", StringComparison.Ordinal))) context.Warn("W-CURVE", "Curve styles aren't exported.");
            }
            return true;
        }

        /// <summary>draw.io edge style for a link shape (spec §5.4 edge rows).</summary>
        internal static DrawioStyle EdgeStyle(FlowLinkShape link)
        {
            var style = DrawioStyle.Parse(EdgeBaseStyle);
            if (link.Line == "invisible")
            {
                style.Set("endArrow", "none");
                style.Set("strokeColor", "none");
                return style;
            }
            switch (link.EndHead)
            {
                case null: style.Set("endArrow", "none"); break;
                case "circle": style.Set("endArrow", "oval"); style.Set("endFill", "0"); break;
                case "cross": style.Set("endArrow", "cross"); break;
            }
            if (link.StartHead == "arrow") style.Set("startArrow", "classic");
            if (link.Line == "dotted") style.Set("dashed", "1");
            if (link.Line == "thick") style.Set("strokeWidth", "3");
            return style;
        }

        private static void AddHintPoints(DrawioLayoutHint hint, int ordinal, DrawioPoint shift, DrawioCell cell)
        {
            var edge = hint.Edges.FirstOrDefault(e => e.Ordinal == ordinal);
            if (edge == null || edge.Points.Count <= 2) return;
            for (var i = 1; i < edge.Points.Count - 1; i++)
            {
                cell.Geometry!.Points.Add(new DrawioPoint(edge.Points[i].X + shift.X, edge.Points[i].Y + shift.Y));
            }
        }

        private static void ApplyClicks(DrawioFlowchartStructure structure, Dictionary<string, string> cellIds, DrawioMapContext context)
        {
            foreach (var click in structure.Clicks)
            {
                if (!cellIds.TryGetValue(click.NodeId, out var cellId)) continue;
                var cell = context.Page.FindCell(cellId);
                if (cell == null) continue;
                if (click.IsCallback)
                {
                    context.Warn("W-CLICK-CALLBACK", "Click callbacks are dropped in draw.io.");
                    continue;
                }
                if (click.Href != null && MermaidSourceEditService.IsAllowedLinkTarget(click.Href))
                {
                    cell.SetAttribute("link", click.Href);
                    if (!string.IsNullOrEmpty(click.Tooltip)) cell.SetAttribute("tooltip", click.Tooltip);
                }
                else
                {
                    context.Warn("W-LINK-DROPPED", "A click link that isn't http(s) or a relative file link was dropped.");
                }
            }
        }

        /// <summary>classDef default → class assignments (lines and <c>:::</c>, in order) → <c>style</c> lines.</summary>
        internal static MermaidStyle EffectiveNodeStyle(StyleDocument styles, string id)
        {
            var layers = new List<MermaidStyle?>();
            MermaidStyle? ClassStyle(string name)
            {
                var defs = styles.ClassDefs.Where(d => d.Names.Contains(name, StringComparer.Ordinal)).Select(d => d.Style).ToList();
                return defs.Count == 0 ? null : MermaidToDrawioConverter.MergeStyles(defs);
            }
            layers.Add(ClassStyle("default"));
            var assigned = styles.ClassAssignments.Where(a => a.Ids.Contains(id, StringComparer.Ordinal)).Select(a => (a.Line, a.ClassName))
                .Concat(styles.InlineClasses.Where(i => i.Id == id).Select(i => (i.Line, i.ClassName)))
                .OrderBy(a => a.Line);
            foreach (var (_, name) in assigned) layers.Add(ClassStyle(name));
            layers.AddRange(styles.NodeStyles.Where(s => s.Id == id).Select(s => s.Style));
            return MermaidToDrawioConverter.MergeStyles(layers);
        }

        internal static MermaidStyle EffectiveLinkStyle(StyleDocument styles, int ordinal)
        {
            var layers = styles.LinkStyles.Where(l => l.Ordinals == null).Select(l => l.Style)
                .Concat(styles.LinkStyles.Where(l => l.Ordinals != null && l.Ordinals.Contains(ordinal)).Select(l => l.Style))
                .Cast<MermaidStyle?>();
            return MermaidToDrawioConverter.MergeStyles(layers);
        }

        private static void CollectClassDefs(FlowchartModel model, DrawioMapContext context)
        {
            foreach (var line in model.Lines)
            {
                if (line.Kind != FlowchartLineKind.Directive) continue;
                if (!MermaidStyleDirectiveParser.TryParseClassDef(line.Text, out var parts)) continue;
                foreach (var name in parts.Names)
                {
                    context.ClassDefs.RemoveAll(p => p.Key == name);
                    context.ClassDefs.Add(new KeyValuePair<string, string>(name, parts.StyleText.Trim()));
                }
            }
        }
    }
}
