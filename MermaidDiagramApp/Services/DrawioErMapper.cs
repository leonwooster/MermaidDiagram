using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// ER diagram → draw.io (spec §5.4 "ER"): each entity is a stack-layout swimlane with one text row per
    /// attribute (<c>type name PK, FK "comment"</c>); relationships use <c>entityRelationEdgeStyle</c> with
    /// cardinality arrows (<c>ERmandOne</c>, <c>ERzeroToOne</c>, <c>ERoneToMany</c>, <c>ERzeroToMany</c>).
    /// </summary>
    internal static class DrawioErMapper
    {
        public const string EntityStyle = "swimlane;fontStyle=1;childLayout=stackLayout;horizontal=1;startSize=26;horizontalStack=0;resizeParent=1;resizeParentMax=0;resizeLast=0;collapsible=1;marginBottom=0;html=1;";

        public const string RowStyle = "text;strokeColor=none;fillColor=none;align=left;verticalAlign=middle;spacingLeft=4;spacingRight=4;overflow=hidden;rotatable=0;points=[[0,0.5],[1,0.5]];portConstraint=eastwest;html=1;";

        public const string RelationshipStyle = "edgeStyle=entityRelationEdgeStyle;fontSize=12;html=1;endFill=0;startFill=0;";

        public const double HeaderHeight = 26;

        public const double RowHeight = 26;

        /// <summary>Mermaid cardinality symbol (either side) → draw.io ER arrow.</summary>
        internal static string ArrowFor(string symbol) => symbol switch
        {
            "||" => "ERmandOne",
            "|o" or "o|" => "ERzeroToOne",
            "}|" or "|{" => "ERoneToMany",
            "}o" or "o{" => "ERzeroToMany",
            _ => "ERmandOne"
        };

        /// <summary>The row text of an attribute.</summary>
        internal static string RowText(ErDiagramAttribute attribute)
        {
            var text = attribute.Type + " " + attribute.Name;
            if (!string.IsNullOrWhiteSpace(attribute.Keys)) text += " " + string.Join(", ", attribute.Keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            if (attribute.Comment != null) text += " \"" + attribute.Comment + "\"";
            return text;
        }

        public static bool Map(string[] lines, DiagramBlock block, DrawioMapContext context)
        {
            var model = ErStatementParser.Parse(lines, block);
            if (model == null) return false;

            var sizes = new Dictionary<string, (double Width, double Height, List<string> Rows)>(StringComparer.Ordinal);
            foreach (var entity in model.Entities)
            {
                var rows = entity.Attributes.Select(RowText).ToList();
                var width = System.Math.Max(120, System.Math.Max(8 * entity.Name.Length + 40, rows.Count == 0 ? 0 : rows.Max(r => 7 * r.Length + 24)));
                var height = rows.Count == 0 ? HeaderHeight + RowHeight : HeaderHeight + RowHeight * rows.Count;
                sizes[entity.Name] = (width, height, rows);
            }

            var nodes = model.Entities.Select(e => new DrawioLayoutNode(e.Name, sizes[e.Name].Width, sizes[e.Name].Height)).ToList();
            var links = model.Relationships.Where(r => r.Left != r.Right && sizes.ContainsKey(r.Left) && sizes.ContainsKey(r.Right))
                .Select(r => new DrawioLayoutLink(r.Left, r.Right)).ToList();
            var boxes = MermaidToDrawioConverter.LayoutBoxes(context, nodes, links, "TB", out _);

            var cellIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entity in model.Entities)
            {
                var (width, _, rows) = sizes[entity.Name];
                var box = boxes[entity.Name];
                box = new DrawioRect(box.X, box.Y, width, box.Height);
                var cellId = context.AllocateId("n", entity.Name);
                cellIds[entity.Name] = cellId;
                context.AddVertex(cellId, null, WebUtility.HtmlEncode(entity.Name), DrawioStyle.Parse(EntityStyle), box, entity.Name, "entity");
                for (var i = 0; i < rows.Count; i++)
                {
                    context.AddVertex(context.AllocateId("r", entity.Name + "-" + i.ToString(CultureInfo.InvariantCulture)), cellId,
                        WebUtility.HtmlEncode(rows[i]), DrawioStyle.Parse(RowStyle),
                        new DrawioRect(0, HeaderHeight + RowHeight * i, width, RowHeight), null, "row");
                }
            }

            var ordinal = 0;
            foreach (var relationship in model.Relationships)
            {
                if (!cellIds.TryGetValue(relationship.Left, out var source) || !cellIds.TryGetValue(relationship.Right, out var target)) continue;
                var style = DrawioStyle.Parse(RelationshipStyle);
                style.Set("startArrow", ArrowFor(relationship.LeftSymbol));
                style.Set("endArrow", ArrowFor(relationship.RightSymbol));
                if (!relationship.Identifying) style.Set("dashed", "1");
                var label = DrawioMermaidText.ToDrawioLabel(relationship.Label);
                var cell = context.AddEdge(context.AllocateId("e", ordinal.ToString(CultureInfo.InvariantCulture)), null, source, target,
                    label.Html, style, null, "relationship");
                cell.SetAttribute("mdd-cardinality", relationship.LeftSymbol + (relationship.Identifying ? "--" : "..") + relationship.RightSymbol);
                ordinal++;
            }

            if (model.Lines.Any(l => l.Kind == ErDiagramLineKind.Directive && l.Text.TrimStart().StartsWith("style", StringComparison.Ordinal)))
            {
                context.Warn("W-STYLE-DROPPED", "ER styles aren't exported to draw.io.");
            }
            return true;
        }
    }

    /// <summary>
    /// Class diagram → draw.io (spec §5.4 "Class"): stack-layout swimlanes with attribute rows, a separator line and
    /// method rows; annotations prefixed to the header; generics <c>~T~</c> → <c>&lt;T&gt;</c>; namespaces as
    /// containers; UML relationship arrows with the head normalised to the edge target; cardinalities as edge labels.
    /// </summary>
    internal static class DrawioClassMapper
    {
        public const string ClassStyle = "swimlane;fontStyle=1;align=center;verticalAlign=top;childLayout=stackLayout;horizontal=1;startSize=26;horizontalStack=0;resizeParent=1;resizeParentMax=0;resizeLast=0;collapsible=0;marginBottom=0;html=1;";

        public const string MemberStyle = "text;strokeColor=none;fillColor=none;align=left;verticalAlign=top;spacingLeft=4;spacingRight=4;overflow=hidden;rotatable=0;points=[[0,0.5],[1,0.5]];portConstraint=eastwest;whiteSpace=wrap;html=1;";

        public const string SeparatorStyle = "line;strokeWidth=1;fillColor=none;align=left;verticalAlign=middle;spacingTop=-1;spacingLeft=3;spacingRight=3;rotatable=0;labelPosition=right;points=[];portConstraint=eastwest;";

        public const string NamespaceStyle = "swimlane;startSize=24;html=1;whiteSpace=wrap;collapsible=0;container=1;";

        public const string CardinalityStyle = "edgeLabel;resizable=0;html=1;align=left;verticalAlign=bottom;";

        private const double Header = 26;
        private const double Row = 26;
        private const double SeparatorHeight = 8;

        /// <summary>Relationship arrow → (head on the left?, draw.io end style, kind name).</summary>
        internal static (bool HeadLeft, string Style, string Kind) ArrowInfo(string arrow) => arrow switch
        {
            "<|--" => (true, "endArrow=block;endFill=0;", "inheritance"),
            "--|>" => (false, "endArrow=block;endFill=0;", "inheritance"),
            "*--" => (true, "endArrow=diamondThin;endFill=1;endSize=14;", "composition"),
            "--*" => (false, "endArrow=diamondThin;endFill=1;endSize=14;", "composition"),
            "o--" => (true, "endArrow=diamondThin;endFill=0;endSize=14;", "aggregation"),
            "--o" => (false, "endArrow=diamondThin;endFill=0;endSize=14;", "aggregation"),
            "-->" => (false, "endArrow=open;endFill=0;", "association"),
            "<--" => (true, "endArrow=open;endFill=0;", "association"),
            "..>" => (false, "dashed=1;endArrow=open;endFill=0;", "dependency"),
            "<.." => (true, "dashed=1;endArrow=open;endFill=0;", "dependency"),
            "..|>" => (false, "dashed=1;endArrow=block;endFill=0;", "realization"),
            "<|.." => (true, "dashed=1;endArrow=block;endFill=0;", "realization"),
            ".." => (false, "dashed=1;endArrow=none;", "link-dashed"),
            _ => (false, "endArrow=none;", "link")
        };

        /// <summary><c>~T~</c> → <c>&lt;T&gt;</c>.</summary>
        internal static string Generic(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text ?? string.Empty, "~([^~]*)~", "<$1>");

        /// <summary>True for a method row (has parentheses).</summary>
        internal static bool IsMethod(string member) => member.Contains('(');

        public static bool Map(string[] lines, DiagramBlock block, DrawioMapContext context)
        {
            var model = ClassStatementParser.Parse(lines, block);
            if (model == null) return false;

            var layout = new List<DrawioLayoutNode>();
            var nsIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var ns in model.Namespaces)
            {
                if (nsIds.ContainsKey(ns.Name)) continue;
                nsIds[ns.Name] = context.AllocateId("ns", ns.Name);
                layout.Add(new DrawioLayoutNode("ns:" + ns.Name, 160, 80, null, true));
            }

            var info = new Dictionary<string, (string Header, List<string> Attributes, List<string> Methods, double Width, double Height, string? Ns)>(StringComparer.Ordinal);
            foreach (var cls in model.Classes)
            {
                var declaration = cls.Declarations.FirstOrDefault();
                var name = cls.Name + (cls.Generic != null ? Generic(cls.Generic) : string.Empty);
                var display = declaration?.Label ?? name;
                var headerLines = cls.Stereotypes.Select(s => "<<" + s.Trim() + ">>").ToList();
                headerLines.Add(display);
                var members = cls.Members.Select(m => Generic(m.Text.Trim())).Where(m => m.Length > 0).ToList();
                var attributes = members.Where(m => !IsMethod(m)).ToList();
                var methods = members.Where(IsMethod).ToList();
                var longest = headerLines.Concat(members).Max(t => t.Length);
                var width = System.Math.Max(160, 7 * longest + 24);
                var height = Header + Row * System.Math.Max(0, attributes.Count) + SeparatorHeight + Row * System.Math.Max(0, methods.Count);
                if (attributes.Count == 0 && methods.Count == 0) height = Header + SeparatorHeight + 8;
                var ns = declaration?.Namespace ?? model.Lines.FirstOrDefault(l => l.Target == cls.Name && l.Namespace != null)?.Namespace;
                info[cls.Name] = (string.Join("\n", headerLines), attributes, methods, width, height, ns != null && nsIds.ContainsKey(ns) ? ns : null);
                layout.Add(new DrawioLayoutNode(cls.Name, width, height, info[cls.Name].Ns == null ? null : "ns:" + info[cls.Name].Ns));
            }

            var links = model.Relationships.Where(r => r.Left != r.Right && info.ContainsKey(r.Left) && info.ContainsKey(r.Right))
                .Select(r => new DrawioLayoutLink(r.Left, r.Right)).ToList();
            var direction = model.Lines.Select(l => System.Text.RegularExpressions.Regex.Match(l.Text, @"^\s*direction\s+(TB|TD|BT|LR|RL)\b")).FirstOrDefault(m => m.Success)?.Groups[1].Value ?? "TB";
            var boxes = MermaidToDrawioConverter.LayoutBoxes(context, layout, links, direction, out _);

            foreach (var pair in nsIds)
            {
                var label = DrawioMermaidText.ToDrawioLabel(pair.Key);
                context.AddVertex(pair.Value, null, label.Html, DrawioStyle.Parse(NamespaceStyle), boxes["ns:" + pair.Key], pair.Key, "namespace");
            }

            var cellIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var cls in model.Classes)
            {
                var (header, attributes, methods, width, _, ns) = info[cls.Name];
                var box = boxes[cls.Name];
                box = new DrawioRect(box.X, box.Y, width, box.Height);
                var cellId = context.AllocateId("n", cls.Name);
                cellIds[cls.Name] = cellId;
                context.AddVertex(cellId, ns == null ? null : nsIds[ns], DrawioLabelText.ToHtml(header), DrawioStyle.Parse(ClassStyle), box, cls.Name, "class");
                var y = Header;
                var index = 0;
                foreach (var attribute in attributes)
                {
                    context.AddVertex(context.AllocateId("r", cls.Name + "-" + index++.ToString(CultureInfo.InvariantCulture)), cellId,
                        DrawioLabelText.ToHtml(attribute), DrawioStyle.Parse(MemberStyle), new DrawioRect(0, y, width, Row), null, "row")
                        .SetAttribute("mdd-member", "attribute");
                    y += Row;
                }
                context.AddVertex(context.AllocateId("s", cls.Name), cellId, string.Empty, DrawioStyle.Parse(SeparatorStyle),
                    new DrawioRect(0, y, width, SeparatorHeight), null, "separator");
                y += SeparatorHeight;
                foreach (var method in methods)
                {
                    context.AddVertex(context.AllocateId("r", cls.Name + "-" + index++.ToString(CultureInfo.InvariantCulture)), cellId,
                        DrawioLabelText.ToHtml(method), DrawioStyle.Parse(MemberStyle), new DrawioRect(0, y, width, Row), null, "row")
                        .SetAttribute("mdd-member", "method");
                    y += Row;
                }
            }

            var ordinal = 0;
            foreach (var relationship in model.Relationships)
            {
                if (!cellIds.ContainsKey(relationship.Left) || !cellIds.ContainsKey(relationship.Right)) continue;
                var (headLeft, endStyle, kind) = ArrowInfo(relationship.Arrow);
                var sourceName = headLeft ? relationship.Right : relationship.Left;
                var targetName = headLeft ? relationship.Left : relationship.Right;
                var style = DrawioStyle.Parse("html=1;rounded=0;edgeStyle=orthogonalEdgeStyle;");
                style.Merge(DrawioStyle.Parse(endStyle));
                var label = DrawioMermaidText.ToDrawioLabel(relationship.Label ?? string.Empty);
                var edgeId = context.AllocateId("e", ordinal.ToString(CultureInfo.InvariantCulture));
                var edge = context.AddEdge(edgeId, null, cellIds[sourceName], cellIds[targetName], label.Html, style, null, "relationship");
                edge.SetAttribute("mdd-relation", kind);
                var sourceCard = headLeft ? relationship.RightCardinality : relationship.LeftCardinality;
                var targetCard = headLeft ? relationship.LeftCardinality : relationship.RightCardinality;
                AddCardinality(context, edgeId, sourceCard, -1, "source");
                AddCardinality(context, edgeId, targetCard, 1, "target");
                ordinal++;
            }

            if (model.Lines.Any(l => l.Kind == ClassLineKind.Note)) context.Warn("W-NOTE-SKIPPED", "Notes aren't exported to draw.io.");
            return true;
        }

        private static void AddCardinality(DrawioMapContext context, string edgeId, string? text, double x, string end)
        {
            if (string.IsNullOrEmpty(text)) return;
            var cell = context.AddVertex(context.AllocateId("k", edgeId + "-" + end), edgeId, DrawioLabelText.ToHtml(text),
                DrawioStyle.Parse(CardinalityStyle), new DrawioRect(x, 0, 0, 0), null, "cardinality");
            cell.Connectable = false;
            cell.Geometry!.Relative = true;
            cell.Geometry.Offset = new DrawioPoint(x < 0 ? 4 : -24, -4);
            cell.SetAttribute("mdd-end", end);
        }
    }

    /// <summary>
    /// State diagram → draw.io (spec §5.4 "State", C24): rounded states, start/end pseudo-states, choice/fork/join,
    /// composite containers, concurrency dividers, transitions with labels; notes skipped with a warning.
    /// </summary>
    internal static class DrawioStateMapper
    {
        public const string StateStyle = "rounded=1;whiteSpace=wrap;html=1;arcSize=30;";
        public const string StartStyle = "ellipse;html=1;shape=startState;fillColor=#000000;strokeColor=none;";
        public const string EndStyle = "ellipse;html=1;shape=endState;fillColor=#000000;strokeColor=#000000;";
        public const string ChoiceStyle = "rhombus;whiteSpace=wrap;html=1;";
        public const string ForkStyle = "shape=line;strokeWidth=6;html=1;direction=east;";
        public const string CompositeStyle = "swimlane;rounded=1;startSize=24;container=1;collapsible=0;html=1;whiteSpace=wrap;";
        public const string TransitionStyle = "endArrow=open;html=1;rounded=0;";
        public const string ConcurrencyStyle = "line;strokeWidth=1;dashed=1;html=1;fillColor=none;";

        public static bool Map(string[] lines, DiagramBlock block, DrawioMapContext context)
        {
            var model = StateStatementParser.Parse(lines, block);
            if (model == null) return false;
            foreach (var pair in model.ClassDefs) context.ClassDefs.Add(pair);

            var layout = new List<DrawioLayoutNode>();
            foreach (var state in model.States)
            {
                var (w, h) = state.Kind switch
                {
                    StateNodeKind.Start or StateNodeKind.End => (30.0, 30.0),
                    StateNodeKind.Choice => (40.0, 40.0),
                    StateNodeKind.Fork or StateNodeKind.Join => (80.0, 10.0),
                    _ => DrawioLayoutEngine.SizeForLabel(DrawioLabelText.FromMermaidLabel(state.Label))
                };
                layout.Add(new DrawioLayoutNode(state.Id, w, h, state.ParentId, state.Kind == StateNodeKind.Composite));
            }
            var containers = new HashSet<string>(model.States.Where(s => s.Kind == StateNodeKind.Composite).Select(s => s.Id), StringComparer.Ordinal);
            var links = model.Transitions.Where(t => t.From != t.To && !containers.Contains(t.From) && !containers.Contains(t.To)
                                                     && model.Find(t.From) != null && model.Find(t.To) != null)
                .Select(t => new DrawioLayoutLink(t.From, t.To)).ToList();
            var boxes = MermaidToDrawioConverter.LayoutBoxes(context, layout, links, model.Direction ?? "TB", out _);

            var classStyles = model.ClassDefs.ToDictionary(p => p.Key, p => MermaidStyleDirectiveParser.ParseStyle(p.Value), StringComparer.Ordinal);
            var cellIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var state in OrderParentsFirst(model))
            {
                cellIds[state.Id] = context.AllocateId("n", state.Id);
            }
            foreach (var state in OrderParentsFirst(model))
            {
                var style = DrawioStyle.Parse(state.Kind switch
                {
                    StateNodeKind.Start => StartStyle,
                    StateNodeKind.End => EndStyle,
                    StateNodeKind.Choice => ChoiceStyle,
                    StateNodeKind.Fork or StateNodeKind.Join => ForkStyle,
                    StateNodeKind.Composite => CompositeStyle,
                    _ => StateStyle
                });
                var head = DrawioMermaidText.ToDrawioLabel(state.IsPseudo || state.Kind is StateNodeKind.Choice or StateNodeKind.Fork or StateNodeKind.Join
                    ? string.Empty : state.DisplayName ?? state.Id);
                var html = head.Html;
                if (state.Descriptions.Count > 0 && !state.IsPseudo)
                {
                    html += "<br>" + string.Join("<br>", state.Descriptions.Select(d => DrawioMermaidText.ToDrawioLabel(d).Html));
                }
                var layers = state.CssClasses.Where(classStyles.ContainsKey).Select(c => (MermaidStyle?)classStyles[c])
                    .Concat(model.Styles.Where(s => s.Id == state.Id).Select(s => (MermaidStyle?)MermaidStyleDirectiveParser.ParseStyle(s.Style)));
                MermaidToDrawioConverter.ApplyMermaidStyle(style, MermaidToDrawioConverter.MergeStyles(layers), isEdge: false);

                var kind = state.Kind switch
                {
                    StateNodeKind.Start => "start",
                    StateNodeKind.End => "end",
                    StateNodeKind.Choice => "choice",
                    StateNodeKind.Fork => "fork",
                    StateNodeKind.Join => "join",
                    StateNodeKind.Composite => "composite",
                    _ => "state"
                };
                var parent = state.ParentId != null && cellIds.TryGetValue(state.ParentId, out var p) ? p : null;
                var cell = context.AddVertex(cellIds[state.Id], parent, html, style, boxes[state.Id], state.Id, kind);
                if (state.DisplayName != null) cell.SetAttribute("mdd-name", state.DisplayName);
                if (state.Descriptions.Count > 0) cell.SetAttribute(DrawioRoundTripMetadata.DescriptionAttribute, string.Join("\n", state.Descriptions));
                if (state.CssClasses.Count > 0) cell.SetAttribute("mdd-class", string.Join(" ", state.CssClasses));
                var parentNode = model.Find(state.ParentId);
                if (parentNode != null && parentNode.RegionCount > 1) cell.SetAttribute("mdd-region", state.RegionIndex.ToString(CultureInfo.InvariantCulture));
                if (state.Kind == StateNodeKind.Composite && state.Direction != null) cell.SetAttribute(DrawioRoundTripMetadata.DirectionAttribute, state.Direction);

                if (state.Kind == StateNodeKind.Composite && state.RegionCount > 1)
                {
                    var box = boxes[state.Id];
                    for (var region = 1; region < state.RegionCount; region++)
                    {
                        var y = 24 + (box.Height - 24) * region / state.RegionCount;
                        context.AddVertex(context.AllocateId("cc", state.Id + "-" + region.ToString(CultureInfo.InvariantCulture)), cellIds[state.Id], string.Empty,
                            DrawioStyle.Parse(ConcurrencyStyle), new DrawioRect(0, y, box.Width, 4), null, "concurrency");
                    }
                }
            }

            foreach (var transition in model.Transitions)
            {
                if (!cellIds.TryGetValue(transition.From, out var source) || !cellIds.TryGetValue(transition.To, out var target)) continue;
                var label = DrawioMermaidText.ToDrawioLabel(transition.Label ?? string.Empty);
                context.AddEdge(context.AllocateId("e", transition.Ordinal.ToString(CultureInfo.InvariantCulture)), null, source, target,
                    label.Html, DrawioStyle.Parse(TransitionStyle), null, "transition");
            }

            if (model.Notes.Count > 0) context.Warn("W-NOTE-SKIPPED", "Notes aren't exported to draw.io.");
            return true;
        }

        /// <summary>States with every composite before its children (first-seen order otherwise).</summary>
        private static IEnumerable<StateNode> OrderParentsFirst(StateDiagramModel model)
        {
            var emitted = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<StateNode>();
            void Emit(StateNode node, int depth)
            {
                if (emitted.Contains(node.Id) || depth > 64) return;
                var parent = model.Find(node.ParentId);
                if (parent != null) Emit(parent, depth + 1);
                if (emitted.Add(node.Id)) result.Add(node);
            }
            foreach (var state in model.States) Emit(state, 0);
            return result;
        }
    }
}
