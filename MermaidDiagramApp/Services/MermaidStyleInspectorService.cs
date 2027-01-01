using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The Visual Style Inspector's source model (spec §3.2.4): reads the styling directives of a
    /// flowchart, computes the effective style of a node / edge / subgraph / class with provenance,
    /// and writes <c>style</c>, <c>classDef</c>, <c>class</c>, <c>linkStyle</c> and <c>%% @icon</c>
    /// lines. Flowcharts only. Every mutation is a pure function of the text that returns a
    /// <see cref="CanvasEditResult"/> with exactly one contiguous <see cref="SourceEdit"/> (one undo
    /// step). When the requested style is already in place the result is a success with
    /// <see cref="CanvasEditResult.Edit"/> null, <see cref="CanvasEditResult.ModifiedLine"/> 0, the
    /// text unchanged and <see cref="NoChangesSummary"/> (the host shows the note and pushes no undo step).
    /// Bad input gives a failed result, never an exception.
    /// </summary>
    /// <remarks>
    /// <see cref="ApplyStyle"/> conventions: a null field keeps the existing pair, an empty string
    /// field removes it, <see cref="double.NaN"/> removes a numeric pair. <see cref="MermaidStyle.IconId"/>
    /// is written as a <c>%% @icon Id pack:name</c> line for node targets only (empty removes it) in
    /// the same edit; it is ignored for other targets. Edge targets carry the ordinal in
    /// <see cref="StyleTarget.EdgeOrdinal"/> (authoritative) and <c>From--&gt;To</c> as their id.
    /// </remarks>
    public static class MermaidStyleInspectorService
    {
        public const string NotFlowchartMessage = "Visual styling supports flowcharts in this version";
        public const string StaleDiagramMessage = MermaidCanvasEditService.StaleDiagramMessage;
        public const string NoChangesSummary = "No changes: the style is already applied";
        public const string NothingToResetSummary = "Nothing to reset";

        private static readonly Regex StyleFamily = new(@"^\s*(classDef|class|style|linkStyle)\b", RegexOptions.Compiled);

        private static readonly Regex SimpleId = new(@"^[^\s,;:{}""'`<>%]+\z", RegexOptions.Compiled);

        #region Reading

        /// <summary>The styling directives of diagram <paramref name="diagramIndex"/>; null when the block is missing or not a flowchart.</summary>
        public static StyleDocument? Parse(string? text, bool isMarkdown, int diagramIndex)
        {
            return TryPrepare(text, isMarkdown, diagramIndex, out var context, out _) ? context.Doc : null;
        }

        /// <summary>
        /// Everything the target dropdown lists: nodes (<c>NodeIds</c> minus subgraphs, first-seen
        /// order), subgraphs (source order), class definitions (first definition order, including
        /// <c>default</c>) and edges <c>0..EdgeCount-1</c> (id <c>From--&gt;To</c>; <c>#N</c> when
        /// <paramref name="text"/> no longer matches the document).
        /// </summary>
        public static IReadOnlyList<StyleTarget> ListTargets(StyleDocument doc, string? text)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            var targets = new List<StyleTarget>();
            var lines = MarkdownFenceScanner.SplitLines(text);
            FlowchartModel? model = null;
            try { model = FlowchartStatementParser.Parse(lines, doc.Block); }
            catch (Exception) { model = null; }

            if (model != null)
            {
                targets.AddRange(model.NodeIds.Where(id => !model.SubgraphIds.Contains(id)).Select(id => new StyleTarget(StyleTargetKind.Node, id)));
                targets.AddRange(OrderedSubgraphs(model).Select(id => new StyleTarget(StyleTargetKind.Subgraph, id)));
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var def in doc.ClassDefs)
            {
                foreach (var name in def.Names)
                {
                    if (seen.Add(name)) targets.Add(new StyleTarget(StyleTargetKind.ClassDef, name));
                }
            }

            for (var ordinal = 0; ordinal < doc.EdgeCount; ordinal++)
            {
                var edge = model != null && ordinal < model.Edges.Count ? model.Edges[ordinal] : null;
                var id = edge != null ? edge.From + "-->" + edge.To : "#" + ordinal.ToString(CultureInfo.InvariantCulture);
                targets.Add(new StyleTarget(StyleTargetKind.Edge, id, ordinal));
            }
            return targets;
        }

        private static IEnumerable<string> OrderedSubgraphs(FlowchartModel model)
        {
            var starts = model.Lines.Where(l => l.Kind == FlowchartLineKind.SubgraphStart).ToList();
            int FirstLine(string id)
            {
                for (var i = 0; i < starts.Count; i++)
                {
                    if (starts[i].Text.Contains(id, StringComparison.Ordinal)) return i;
                }
                return int.MaxValue;
            }
            return model.SubgraphIds.OrderBy(FirstLine).ThenBy(id => id, StringComparer.Ordinal);
        }

        /// <summary>
        /// The effective style of <paramref name="target"/> with the provenance of every set field
        /// (keys <c>fill</c>, <c>stroke</c>, <c>stroke-width</c>, <c>stroke-dasharray</c>, <c>color</c>,
        /// <c>font-weight</c>, <c>rx</c>, <c>icon</c> and extra CSS keys; a missing key = Mermaid's
        /// default). Node: <c>classDef default</c> &lt; classes in assignment order (later
        /// <c>class</c> lines and inline <c>:::</c> win) &lt; <c>style Id</c>; icon from <c>%% @icon</c>
        /// (reported as <see cref="StyleValueSource.NodeStyle"/>). Edge: <c>linkStyle default</c> &lt;
        /// <c>linkStyle N</c>. Subgraph: <c>style Id</c>. ClassDef: its own definition(s).
        /// </summary>
        public static EffectiveStyle GetEffectiveStyle(StyleDocument doc, StyleTarget target)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (target == null) throw new ArgumentNullException(nameof(target));
            var acc = new StyleAccumulator();

            switch (target.Kind)
            {
                case StyleTargetKind.Node:
                {
                    foreach (var def in doc.ClassDefs.Where(d => d.Names.Contains("default", StringComparer.Ordinal)))
                        acc.Apply(def.Style, StyleValueSource.ClassDefDefault, def.Line, "default");

                    var uses = doc.ClassAssignments.Where(a => a.Ids.Contains(target.Id, StringComparer.Ordinal)).Select(a => (a.Line, a.ClassName))
                        .Concat(doc.InlineClasses.Where(u => u.Id == target.Id).Select(u => (u.Line, u.ClassName)))
                        .OrderBy(u => u.Line).ToList();
                    foreach (var (_, className) in uses)
                    {
                        foreach (var def in doc.ClassDefs.Where(d => d.Names.Contains(className, StringComparer.Ordinal)))
                            acc.Apply(def.Style, StyleValueSource.ClassDef, def.Line, className);
                    }
                    foreach (var style in doc.NodeStyles.Where(s => s.Id == target.Id))
                        acc.Apply(style.Style, StyleValueSource.NodeStyle, style.Line, null);

                    var icon = doc.Icons.LastOrDefault(i => i.Id == target.Id);
                    if (icon != null) acc.SetIcon(icon.IconId, icon.Line);
                    break;
                }
                case StyleTargetKind.Subgraph:
                    foreach (var style in doc.NodeStyles.Where(s => s.Id == target.Id))
                        acc.Apply(style.Style, StyleValueSource.NodeStyle, style.Line, null);
                    break;

                case StyleTargetKind.ClassDef:
                {
                    var source = target.Id == "default" ? StyleValueSource.ClassDefDefault : StyleValueSource.ClassDef;
                    foreach (var def in doc.ClassDefs.Where(d => d.Names.Contains(target.Id, StringComparer.Ordinal)))
                        acc.Apply(def.Style, source, def.Line, target.Id);
                    break;
                }
                case StyleTargetKind.Edge:
                {
                    var ordinal = EdgeOrdinalOf(target);
                    foreach (var link in doc.LinkStyles.Where(l => l.Ordinals == null))
                        acc.Apply(link.Style, StyleValueSource.LinkStyleDefault, link.Line, null);
                    if (ordinal != null)
                    {
                        foreach (var link in doc.LinkStyles.Where(l => l.Ordinals != null && l.Ordinals.Contains(ordinal.Value)))
                            acc.Apply(link.Style, StyleValueSource.LinkStyle, link.Line, null);
                    }
                    break;
                }
            }
            return acc.Build();
        }

        /// <summary>
        /// Index in <c>FlowchartModel.Edges</c> (what <c>linkStyle N</c> refers to) of the
        /// <paramref name="occurrence"/>-th (0-based) <paramref name="fromId"/> → <paramref name="toId"/>
        /// edge of the diagram; null when the diagram, the edge or the occurrence is absent (C24).
        /// </summary>
        public static int? ResolveLinkOrdinal(string? text, bool isMarkdown, int diagramIndex, string fromId, string toId, int occurrence)
        {
            if (fromId == null || toId == null || occurrence < 0) return null;
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var context, out _)) return null;
            var edge = context.Model.Edges.FirstOrDefault(e => e.From == fromId && e.To == toId && e.Occurrence == occurrence);
            return edge?.Ordinal;
        }

        /// <summary>
        /// The canonical style string: <c>fill</c>, <c>stroke</c>, <c>stroke-width:Npx</c>,
        /// <c>stroke-dasharray:a b</c>, <c>color</c>, <c>font-weight</c>, <c>rx:N</c>, <c>ry:N</c>, then
        /// the extra pairs verbatim; <c>,</c> separated without spaces. <see cref="MermaidStyle.IconId"/> is not CSS and is skipped.
        /// </summary>
        public static string SerializeStyle(MermaidStyle style)
        {
            if (style == null) throw new ArgumentNullException(nameof(style));
            var pairs = new List<string>();
            if (!string.IsNullOrEmpty(style.FillColor)) pairs.Add("fill:" + style.FillColor);
            if (!string.IsNullOrEmpty(style.StrokeColor)) pairs.Add("stroke:" + style.StrokeColor);
            if (IsNumber(style.StrokeWidth)) pairs.Add("stroke-width:" + FormatNumber(style.StrokeWidth!.Value) + "px");
            if (!string.IsNullOrEmpty(style.StrokeDashArray)) pairs.Add("stroke-dasharray:" + style.StrokeDashArray);
            if (!string.IsNullOrEmpty(style.TextColor)) pairs.Add("color:" + style.TextColor);
            if (!string.IsNullOrEmpty(style.FontWeight)) pairs.Add("font-weight:" + style.FontWeight);
            if (IsNumber(style.BorderRadius))
            {
                var radius = FormatNumber(style.BorderRadius!.Value);
                pairs.Add("rx:" + radius);
                pairs.Add("ry:" + radius);
            }
            foreach (var pair in style.Extra) pairs.Add(pair.Value.Length == 0 ? pair.Key : pair.Key + ":" + pair.Value);
            return string.Join(",", pairs);
        }

        /// <summary>
        /// The directive <see cref="ApplyStyle"/> would write for <paramref name="style"/> alone (the
        /// panel's monospace preview), e.g. <c>style Pay fill:#1f6feb</c>, <c>classDef critical …</c>,
        /// <c>linkStyle 3 …</c>. Empty when the style has no CSS value.
        /// </summary>
        public static string PreviewDirective(StyleTarget target, MermaidStyle style, StyleApplyMode mode, string? className = null)
        {
            if (target == null || style == null) return string.Empty;
            var css = SerializeStyle(style);
            if (css.Length == 0) return string.Empty;
            return target.Kind switch
            {
                StyleTargetKind.Edge => "linkStyle " + (EdgeOrdinalOf(target)?.ToString(CultureInfo.InvariantCulture) ?? "?") + " " + css,
                StyleTargetKind.ClassDef => "classDef " + target.Id + " " + css,
                StyleTargetKind.Node when mode == StyleApplyMode.ClassDefinition => "classDef " + (className ?? "?") + " " + css,
                _ => "style " + target.Id + " " + css
            };
        }

        #endregion

        #region Writing

        /// <summary>
        /// Validates <paramref name="style"/> (<see cref="MermaidStyleValueValidator"/>) and writes it.
        /// <b>NodeOverride</b> (nodes, subgraphs): merges into the last <c>style Id</c> line or appends one.
        /// <b>ClassDefinition</b> (nodes): updates/creates <c>classDef className</c> (a multi-name
        /// definition is split) and makes sure <c>class Id className</c> exists (appending the id to an
        /// existing <c>class … className</c> line). <b>ClassDef</b> targets update their definition.
        /// <b>Edge</b>: merges into the last <c>linkStyle N</c> (a multi-ordinal line loses N, which
        /// gets its own line) or appends one. All touched lines form one contiguous <see cref="SourceEdit"/>.
        /// </summary>
        public static CanvasEditResult ApplyStyle(string? text, bool isMarkdown, int diagramIndex, StyleTarget target, MermaidStyle style, StyleApplyMode mode, string? className = null)
        {
            if (target == null || string.IsNullOrEmpty(target.Id) && target.Kind != StyleTargetKind.Edge) return CanvasEditResult.Fail(text, "Pick an element to style.");
            if (style == null) return CanvasEditResult.Fail(text, "Nothing to apply.");
            if (!Enum.IsDefined(mode)) return CanvasEditResult.Fail(text, "Pick how the style applies.");
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var context, out var failure)) return failure!;

            var validation = MermaidStyleValueValidator.Validate(style);
            if (!validation.IsValid) return CanvasEditResult.Fail(text, string.Join(" ", validation.Errors.Select(e => e.Message)));

            var plan = new SingleSourceEditPlan(context.Lines);
            var anchor = FindPlacementAnchor(context);
            var css = style with { IconId = null };
            string summary;
            string? error = null;

            switch (target.Kind)
            {
                case StyleTargetKind.Node:
                {
                    if (!context.Model.NodeIds.Contains(target.Id, StringComparer.Ordinal) && !context.Model.SubgraphIds.Contains(target.Id))
                        return CanvasEditResult.Fail(text, $"Node {Short(target.Id)} isn't in this diagram.");
                    if (mode == StyleApplyMode.ClassDefinition)
                    {
                        var nameError = MermaidStyleValueValidator.ValidateClassName(className, forAssignment: true);
                        if (nameError != null) return CanvasEditResult.Fail(text, nameError);
                        error = UpsertClassDef(plan, context, anchor, className!, css);
                        if (error == null) EnsureAssigned(plan, context, anchor, className!, new[] { target.Id });
                        summary = $"Styled node {target.Id} with class {className}";
                    }
                    else
                    {
                        error = UpsertStyleLine(plan, context, anchor, target.Id, css);
                        summary = $"Styled node {target.Id}";
                    }
                    if (error == null && style.IconId != null) UpsertIcon(plan, context, anchor, target.Id, style.IconId);
                    break;
                }
                case StyleTargetKind.Subgraph:
                {
                    if (!context.Model.SubgraphIds.Contains(target.Id)) return CanvasEditResult.Fail(text, $"Subgraph {Short(target.Id)} isn't in this diagram.");
                    if (mode == StyleApplyMode.ClassDefinition) return CanvasEditResult.Fail(text, "Subgraphs are styled directly (This node only).");
                    error = UpsertStyleLine(plan, context, anchor, target.Id, css);
                    summary = $"Styled subgraph {target.Id}";
                    break;
                }
                case StyleTargetKind.ClassDef:
                {
                    var nameError = MermaidStyleValueValidator.ValidateClassName(target.Id, forAssignment: false);
                    if (nameError != null) return CanvasEditResult.Fail(text, nameError);
                    error = UpsertClassDef(plan, context, anchor, target.Id, css);
                    summary = $"Styled class {target.Id}";
                    break;
                }
                case StyleTargetKind.Edge:
                {
                    if (context.Doc.EdgeStylingUnsupportedReason != null) return CanvasEditResult.Fail(text, context.Doc.EdgeStylingUnsupportedReason);
                    if (mode == StyleApplyMode.ClassDefinition) return CanvasEditResult.Fail(text, "Edges are styled directly (This edge only).");
                    var ordinal = EdgeOrdinalOf(target);
                    if (ordinal == null || ordinal < 0 || ordinal >= context.Model.Edges.Count) return CanvasEditResult.Fail(text, StaleDiagramMessage);
                    var edge = context.Model.Edges[ordinal.Value];
                    error = UpsertLinkStyle(plan, context, anchor, ordinal.Value, css);
                    summary = $"Styled edge #{ordinal} {edge.From} → {edge.To}";
                    break;
                }
                default:
                    return CanvasEditResult.Fail(text, "Pick an element to style.");
            }

            return error != null ? CanvasEditResult.Fail(text, error) : Finish(context, plan, summary, NoChangesSummary);
        }

        /// <summary>
        /// Removes the target's own styling: every <c>style Id</c> line (nodes, subgraphs) or ordinal N
        /// from every <c>linkStyle</c> list (edges; a line left empty is deleted). With
        /// <paramref name="alsoRemoveClasses"/> the node id is also removed from <c>class</c> lines (a
        /// line left without ids is deleted; inline <c>:::</c> uses are kept, with a warning).
        /// <c>classDef</c>s are never deleted here (use <see cref="RemoveClassDef"/>).
        /// </summary>
        public static CanvasEditResult ResetStyle(string? text, bool isMarkdown, int diagramIndex, StyleTarget target, bool alsoRemoveClasses)
        {
            if (target == null) return CanvasEditResult.Fail(text, "Pick an element to reset.");
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var context, out var failure)) return failure!;
            var plan = new SingleSourceEditPlan(context.Lines);
            var warnings = new List<string>();
            string summary;

            switch (target.Kind)
            {
                case StyleTargetKind.Node:
                case StyleTargetKind.Subgraph:
                {
                    foreach (var style in context.Doc.NodeStyles.Where(s => s.Id == target.Id)) plan.Delete(style.Line);
                    if (alsoRemoveClasses && target.Kind == StyleTargetKind.Node)
                    {
                        RemoveFromClassLines(plan, context, target.Id, null);
                        if (context.Doc.InlineClasses.Any(u => u.Id == target.Id)) warnings.Add($"Inline :::class uses of {target.Id} were kept");
                    }
                    summary = $"Reset the style of {(target.Kind == StyleTargetKind.Node ? "node" : "subgraph")} {target.Id}";
                    break;
                }
                case StyleTargetKind.Edge:
                {
                    var ordinal = EdgeOrdinalOf(target);
                    if (ordinal == null || ordinal < 0 || ordinal >= context.Model.Edges.Count) return CanvasEditResult.Fail(text, StaleDiagramMessage);
                    foreach (var link in context.Doc.LinkStyles.Where(l => l.Ordinals != null && l.Ordinals.Contains(ordinal.Value)))
                    {
                        RemoveOrdinal(plan, context, link, ordinal.Value);
                    }
                    summary = $"Reset the style of edge #{ordinal}";
                    break;
                }
                case StyleTargetKind.ClassDef:
                    return CanvasEditResult.Fail(text, "Reset Style doesn't delete class definitions. Use Remove Class instead.");
                default:
                    return CanvasEditResult.Fail(text, "Pick an element to reset.");
            }

            var result = Finish(context, plan, summary, NothingToResetSummary);
            return warnings.Count > 0 && result.Success ? result with { Warnings = warnings } : result;
        }

        /// <summary>
        /// Assigns <paramref name="className"/> to <paramref name="nodeIds"/> (nodes or subgraphs of the
        /// diagram): ids not yet assigned are appended to the last <c>class … className</c> line, or a
        /// new <c>class A,B className</c> line is placed (§3.2.4 placement). Warns when the class has no <c>classDef</c>.
        /// </summary>
        public static CanvasEditResult AssignClass(string? text, bool isMarkdown, int diagramIndex, string className, IReadOnlyList<string> nodeIds)
        {
            var nameError = MermaidStyleValueValidator.ValidateClassName(className, forAssignment: true);
            if (nameError != null) return CanvasEditResult.Fail(text, nameError);
            if (nodeIds == null || nodeIds.Count == 0) return CanvasEditResult.Fail(text, "Pick at least one node.");
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var context, out var failure)) return failure!;

            foreach (var id in nodeIds)
            {
                if (id == null || !context.Model.NodeIds.Contains(id, StringComparer.Ordinal) && !context.Model.SubgraphIds.Contains(id))
                    return CanvasEditResult.Fail(text, $"Node {Short(id ?? string.Empty)} isn't in this diagram.");
                if (!SimpleId.IsMatch(id)) return CanvasEditResult.Fail(text, $"{Short(id)} has no id that a class line can name.");
            }

            var plan = new SingleSourceEditPlan(context.Lines);
            EnsureAssigned(plan, context, FindPlacementAnchor(context), className, nodeIds);
            var result = Finish(context, plan, $"Assigned class {className} to {string.Join(", ", nodeIds.Distinct())}", NoChangesSummary);
            var defined = context.Doc.ClassDefs.Any(d => d.Names.Contains(className, StringComparer.Ordinal));
            return !defined && result.Success ? result with { Warnings = new[] { $"Class {className} has no classDef yet" } } : result;
        }

        /// <summary>Creates or updates <c>classDef className</c> (merge rules of <see cref="ApplyStyle"/>).</summary>
        public static CanvasEditResult DefineClass(string? text, bool isMarkdown, int diagramIndex, string className, MermaidStyle style) =>
            ApplyStyle(text, isMarkdown, diagramIndex, new StyleTarget(StyleTargetKind.ClassDef, className ?? string.Empty), style, StyleApplyMode.ClassDefinition);

        /// <summary>
        /// Deletes the definition of <paramref name="className"/> (removing just the name from a
        /// multi-name <c>classDef</c>) — only when no <c>class</c> line or inline <c>:::</c> uses it.
        /// </summary>
        public static CanvasEditResult RemoveClassDef(string? text, bool isMarkdown, int diagramIndex, string className)
        {
            var nameError = MermaidStyleValueValidator.ValidateClassName(className, forAssignment: false);
            if (nameError != null) return CanvasEditResult.Fail(text, nameError);
            if (!TryPrepare(text, isMarkdown, diagramIndex, out var context, out var failure)) return failure!;

            var users = context.Doc.ClassAssignments.Where(a => a.ClassName == className).SelectMany(a => a.Ids)
                .Concat(context.Doc.InlineClasses.Where(u => u.ClassName == className).Select(u => u.Id))
                .Distinct(StringComparer.Ordinal).ToList();
            if (users.Count > 0) return CanvasEditResult.Fail(text, $"Class {className} is still used by {Short(string.Join(", ", users))}.");

            var defs = context.Doc.ClassDefs.Where(d => d.Names.Contains(className, StringComparer.Ordinal)).ToList();
            if (defs.Count == 0) return CanvasEditResult.Fail(text, $"Class {className} isn't defined in this diagram.");

            var plan = new SingleSourceEditPlan(context.Lines);
            foreach (var def in defs)
            {
                var lineText = context.Lines[def.Line - 1];
                if (def.Names.Count == 1 || !MermaidStyleDirectiveParser.TryParseClassDef(lineText, out var parts))
                {
                    plan.Delete(def.Line);
                    continue;
                }
                var rest = parts.Names.Where(n => n != className).ToList();
                plan.Replace(def.Line, ClassDefText(parts.Indent, rest, parts.StyleText, parts.Comment));
            }
            return Finish(context, plan, $"Removed class {className}", NoChangesSummary);
        }

        #endregion

        #region Directive writers

        /// <summary>Merges <paramref name="css"/> into the node's last <c>style</c> line or places a new one.</summary>
        private static string? UpsertStyleLine(SingleSourceEditPlan plan, Context context, Anchor anchor, string id, MermaidStyle css)
        {
            if (!SimpleId.IsMatch(id)) return $"{Short(id)} has no id that a style line can name. Give it one (subgraph id [Title]).";
            var existing = context.Doc.NodeStyles.LastOrDefault(s => s.Id == id);
            if (existing != null)
            {
                var merged = Merge(existing.Style, css);
                if (StyleEquals(merged, existing.Style)) return null;
                var lineText = context.Lines[existing.Line - 1];
                MermaidStyleDirectiveParser.TryParseStyle(lineText, out var parts);
                if (merged.IsEmpty) plan.Delete(existing.Line);
                else plan.Replace(existing.Line, WithComment(parts.Indent + "style " + id + " " + SerializeStyle(merged), parts.Comment));
                return null;
            }

            var created = Merge(new MermaidStyle(), css);
            if (!created.IsEmpty) plan.InsertAfter(anchor.Line, anchor.Indent + "style " + id + " " + SerializeStyle(created));
            return null;
        }

        /// <summary>Merges <paramref name="css"/> into the last <c>classDef name</c> (splitting a multi-name line) or places a new one.</summary>
        private static string? UpsertClassDef(SingleSourceEditPlan plan, Context context, Anchor anchor, string name, MermaidStyle css)
        {
            var existing = context.Doc.ClassDefs.LastOrDefault(d => d.Names.Contains(name, StringComparer.Ordinal));
            if (existing != null)
            {
                var merged = Merge(existing.Style, css);
                if (StyleEquals(merged, existing.Style)) return null;
                if (merged.IsEmpty) return $"Class {name} needs at least one style value. Use Remove Class to delete it.";
                var lineText = context.Lines[existing.Line - 1];
                MermaidStyleDirectiveParser.TryParseClassDef(lineText, out var parts);
                if (parts.Names.Count <= 1)
                {
                    plan.Replace(existing.Line, ClassDefText(parts.Indent, new[] { name }, SerializeStyle(merged), parts.Comment));
                }
                else
                {
                    var rest = parts.Names.Where(n => n != name).ToList();
                    plan.Replace(existing.Line, ClassDefText(parts.Indent, rest, parts.StyleText, parts.Comment));
                    plan.InsertAfter(existing.Line, ClassDefText(parts.Indent, new[] { name }, SerializeStyle(merged), null));
                }
                return null;
            }

            var created = Merge(new MermaidStyle(), css);
            if (created.IsEmpty) return $"Class {name} needs at least one style value.";
            plan.InsertAfter(anchor.Line, ClassDefText(anchor.Indent, new[] { name }, SerializeStyle(created), null));
            return null;
        }

        /// <summary>Makes sure every id has <paramref name="className"/> (class line or inline use).</summary>
        private static void EnsureAssigned(SingleSourceEditPlan plan, Context context, Anchor anchor, string className, IEnumerable<string> ids)
        {
            var missing = ids.Distinct(StringComparer.Ordinal)
                .Where(id => !context.Doc.ClassAssignments.Any(a => a.ClassName == className && a.Ids.Contains(id, StringComparer.Ordinal))
                          && !context.Doc.InlineClasses.Any(u => u.ClassName == className && u.Id == id))
                .ToList();
            if (missing.Count == 0) return;

            var existing = context.Doc.ClassAssignments.LastOrDefault(a => a.ClassName == className);
            if (existing != null && MermaidStyleDirectiveParser.TryParseClass(plan.Current(existing.Line) ?? context.Lines[existing.Line - 1], out var parts))
            {
                var all = parts.Ids.Concat(missing).ToList();
                plan.Replace(existing.Line, WithComment(parts.Indent + "class " + string.Join(",", all) + " " + className, parts.Comment));
                return;
            }
            plan.InsertAfter(anchor.Line, anchor.Indent + "class " + string.Join(",", missing) + " " + className);
        }

        /// <summary>Merges <paramref name="css"/> into the last <c>linkStyle</c> naming <paramref name="ordinal"/> or places a new line.</summary>
        private static string? UpsertLinkStyle(SingleSourceEditPlan plan, Context context, Anchor anchor, int ordinal, MermaidStyle css)
        {
            var ordinalText = ordinal.ToString(CultureInfo.InvariantCulture);
            var existing = context.Doc.LinkStyles.LastOrDefault(l => l.Ordinals != null && l.Ordinals.Contains(ordinal));
            if (existing != null)
            {
                var merged = Merge(existing.Style, css);
                if (StyleEquals(merged, existing.Style)) return null;
                var lineText = context.Lines[existing.Line - 1];
                MermaidStyleDirectiveParser.TryParseLinkStyle(lineText, out var parts);
                if (existing.Ordinals!.Count == 1)
                {
                    if (merged.IsEmpty) plan.Delete(existing.Line);
                    else plan.Replace(existing.Line, WithComment(parts.Indent + "linkStyle " + ordinalText + " " + SerializeStyle(merged), parts.Comment));
                }
                else
                {
                    var rest = existing.Ordinals.Where(o => o != ordinal).Select(o => o.ToString(CultureInfo.InvariantCulture));
                    plan.Replace(existing.Line, WithComment(JoinNonEmpty(parts.Indent + "linkStyle " + string.Join(",", rest), parts.StyleText), parts.Comment));
                    if (!merged.IsEmpty) plan.InsertAfter(existing.Line, parts.Indent + "linkStyle " + ordinalText + " " + SerializeStyle(merged));
                }
                return null;
            }

            var created = Merge(new MermaidStyle(), css);
            if (!created.IsEmpty) plan.InsertAfter(anchor.Line, anchor.Indent + "linkStyle " + ordinalText + " " + SerializeStyle(created));
            return null;
        }

        /// <summary>Writes, replaces or (empty id) removes the node's <c>%% @icon</c> line.</summary>
        private static void UpsertIcon(SingleSourceEditPlan plan, Context context, Anchor anchor, string nodeId, string iconId)
        {
            var existing = context.Doc.Icons.Where(i => i.Id == nodeId).ToList();
            if (iconId.Length == 0)
            {
                foreach (var icon in existing) plan.Delete(icon.Line);
                return;
            }
            var last = existing.LastOrDefault();
            if (last != null)
            {
                if (last.IconId == iconId) return;
                var indent = MermaidSourceEditService.LeadingWhitespace(context.Lines[last.Line - 1]);
                plan.Replace(last.Line, indent + "%% @icon " + nodeId + " " + iconId);
                return;
            }
            plan.InsertAfter(anchor.Line, anchor.Indent + "%% @icon " + nodeId + " " + iconId);
        }

        /// <summary>Removes <paramref name="id"/> from <c>class</c> lines (optionally only those of one class).</summary>
        private static void RemoveFromClassLines(SingleSourceEditPlan plan, Context context, string id, string? onlyClass)
        {
            foreach (var assign in context.Doc.ClassAssignments.Where(a => a.Ids.Contains(id, StringComparer.Ordinal) && (onlyClass == null || a.ClassName == onlyClass)))
            {
                if (!MermaidStyleDirectiveParser.TryParseClass(context.Lines[assign.Line - 1], out var parts)) continue;
                var rest = parts.Ids.Where(i => i != id).ToList();
                if (rest.Count == 0) plan.Delete(assign.Line);
                else plan.Replace(assign.Line, WithComment(parts.Indent + "class " + string.Join(",", rest) + " " + parts.ClassName, parts.Comment));
            }
        }

        private static void RemoveOrdinal(SingleSourceEditPlan plan, Context context, LinkStyleDirective link, int ordinal)
        {
            if (!MermaidStyleDirectiveParser.TryParseLinkStyle(context.Lines[link.Line - 1], out var parts) || parts.Ordinals == null) return;
            var rest = parts.Ordinals.Where(o => o != ordinal).Select(o => o.ToString(CultureInfo.InvariantCulture)).ToList();
            if (rest.Count == 0) plan.Delete(link.Line);
            else plan.Replace(link.Line, WithComment(JoinNonEmpty(parts.Indent + "linkStyle " + string.Join(",", rest), parts.StyleText), parts.Comment));
        }

        private static string ClassDefText(string indent, IEnumerable<string> names, string styleText, string? comment) =>
            WithComment(JoinNonEmpty(indent + "classDef " + string.Join(",", names), styleText), comment);

        private static string JoinNonEmpty(string head, string tail) => tail.Length == 0 ? head : head + " " + tail;

        private static string WithComment(string code, string? comment) => comment == null ? code : code + " " + comment;

        #endregion

        #region Style arithmetic

        /// <summary>Fields of <paramref name="update"/>: null keeps, empty / NaN removes, a value overwrites. Extra pairs replace same-key pairs or append.</summary>
        internal static MermaidStyle Merge(MermaidStyle current, MermaidStyle update)
        {
            static string? Pick(string? cur, string? upd) => upd == null ? cur : upd.Length == 0 ? null : upd;
            static double? PickNumber(double? cur, double? upd) => upd == null ? cur : double.IsNaN(upd.Value) ? null : upd;

            var extra = current.Extra.ToList();
            foreach (var pair in update.Extra)
            {
                var index = extra.FindIndex(p => p.Key == pair.Key);
                if (pair.Value.Length == 0)
                {
                    if (index >= 0) extra.RemoveAt(index);
                }
                else if (index >= 0) extra[index] = pair;
                else extra.Add(pair);
            }

            return new MermaidStyle(
                Pick(current.FillColor, update.FillColor),
                Pick(current.StrokeColor, update.StrokeColor),
                PickNumber(current.StrokeWidth, update.StrokeWidth),
                Pick(current.StrokeDashArray, update.StrokeDashArray),
                Pick(current.TextColor, update.TextColor),
                Pick(current.FontWeight, update.FontWeight),
                PickNumber(current.BorderRadius, update.BorderRadius),
                null)
            { Extra = extra };
        }

        /// <summary>Value equality of the CSS fields and extra pairs (the icon is ignored).</summary>
        internal static bool StyleEquals(MermaidStyle a, MermaidStyle b)
        {
            static bool Num(double? x, double? y) => x == null ? y == null : y != null && System.Math.Abs(x.Value - y.Value) < 1e-9;
            return a.FillColor == b.FillColor && a.StrokeColor == b.StrokeColor && Num(a.StrokeWidth, b.StrokeWidth)
                && a.StrokeDashArray == b.StrokeDashArray && a.TextColor == b.TextColor && a.FontWeight == b.FontWeight
                && Num(a.BorderRadius, b.BorderRadius)
                && a.Extra.Count == b.Extra.Count
                && a.Extra.Zip(b.Extra).All(p => p.First.Key == p.Second.Key && p.First.Value == p.Second.Value);
        }

        private static bool IsNumber(double? value) => value != null && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);

        private static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static int? EdgeOrdinalOf(StyleTarget target)
        {
            if (target.EdgeOrdinal != null) return target.EdgeOrdinal;
            var id = target.Id?.TrimStart('#');
            return int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        }

        private static string Short(string value) => value.Length > 40 ? value.Substring(0, 39) + "…" : value;

        /// <summary>Builds the effective style and its provenance layer by layer.</summary>
        private sealed class StyleAccumulator
        {
            private string? _fill, _stroke, _dash, _color, _weight, _icon;
            private double? _width, _radius;
            private readonly List<KeyValuePair<string, string>> _extra = new();
            private readonly Dictionary<string, (StyleValueSource Source, int Line, string? ClassName)> _provenance = new(StringComparer.Ordinal);

            public void Apply(MermaidStyle style, StyleValueSource source, int line, string? className)
            {
                var origin = (source, line, className);
                if (style.FillColor != null) { _fill = style.FillColor; _provenance["fill"] = origin; }
                if (style.StrokeColor != null) { _stroke = style.StrokeColor; _provenance["stroke"] = origin; }
                if (style.StrokeWidth != null) { _width = style.StrokeWidth; _provenance["stroke-width"] = origin; }
                if (style.StrokeDashArray != null) { _dash = style.StrokeDashArray; _provenance["stroke-dasharray"] = origin; }
                if (style.TextColor != null) { _color = style.TextColor; _provenance["color"] = origin; }
                if (style.FontWeight != null) { _weight = style.FontWeight; _provenance["font-weight"] = origin; }
                if (style.BorderRadius != null) { _radius = style.BorderRadius; _provenance["rx"] = origin; }
                foreach (var pair in style.Extra)
                {
                    var index = _extra.FindIndex(p => p.Key == pair.Key);
                    if (index >= 0) _extra[index] = pair;
                    else _extra.Add(pair);
                    _provenance[pair.Key] = origin;
                }
            }

            public void SetIcon(string iconId, int line)
            {
                _icon = iconId;
                _provenance["icon"] = (StyleValueSource.NodeStyle, line, null);
            }

            public EffectiveStyle Build() =>
                new(new MermaidStyle(_fill, _stroke, _width, _dash, _color, _weight, _radius, _icon) { Extra = _extra.ToList() }, _provenance);
        }

        #endregion

        #region Context and placement

        private sealed record Context(string Source, string[] Lines, DiagramBlock Block, FlowchartModel Model, StyleDocument Doc);

        /// <summary>Where appended directives go: after <see cref="Line"/>, indented with <see cref="Indent"/>.</summary>
        private sealed record Anchor(int Line, string Indent);

        private static bool TryPrepare(string? text, bool isMarkdown, int diagramIndex, out Context context, out CanvasEditResult? failure)
        {
            context = null!;
            failure = null;
            var source = text ?? string.Empty;
            var lines = MarkdownFenceScanner.SplitLines(source);
            var blocks = MermaidElementLocator.EnumerateBlocks(source, isMarkdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count)
            {
                failure = CanvasEditResult.Fail(text, StaleDiagramMessage);
                return false;
            }
            var block = blocks[diagramIndex];
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null)
            {
                failure = CanvasEditResult.Fail(text, NotFlowchartMessage);
                return false;
            }
            context = new Context(source, lines, block, model, MermaidStyleDirectiveParser.Parse(model));
            return true;
        }

        /// <summary>
        /// §3.2.4 placement: after the last <c>classDef|class|style|linkStyle</c> line of the block,
        /// else after the last content line (the closing fence is outside the block); moved past the
        /// <c>end</c> of an enclosing (outermost) subgraph. Indentation is copied from the anchor line
        /// (the body indentation when the anchor is the header).
        /// </summary>
        private static Anchor FindPlacementAnchor(Context context)
        {
            var model = context.Model;
            var block = context.Block;
            var anchor = model.Lines.LastOrDefault(l => l.Kind == FlowchartLineKind.Directive && StyleFamily.IsMatch(l.Text))?.Line ?? 0;
            if (anchor == 0)
            {
                anchor = block.HeaderLine;
                for (var line = System.Math.Min(block.ContentEndLine, context.Lines.Length); line > block.HeaderLine; line--)
                {
                    if (!string.IsNullOrWhiteSpace(context.Lines[line - 1])) { anchor = line; break; }
                }
            }

            // Inside subgraph … end? Move to the end of the outermost enclosing subgraph.
            var open = 0;
            var inside = false;
            foreach (var line in model.Lines)
            {
                if (line.Kind == FlowchartLineKind.SubgraphStart) open++;
                if (line.Line == anchor && open > 0) inside = true;
                if (line.Kind == FlowchartLineKind.SubgraphEnd && open > 0)
                {
                    open--;
                    if (inside && open == 0)
                    {
                        anchor = line.Line;
                        break;
                    }
                }
            }

            var indent = anchor == block.HeaderLine
                ? MermaidSourceEditService.BodyIndent(context.Lines, block)
                : MermaidSourceEditService.LeadingWhitespace(context.Lines[anchor - 1]);
            return new Anchor(anchor, indent);
        }

        private static CanvasEditResult Finish(Context context, SingleSourceEditPlan plan, string summary, string noChangeSummary)
        {
            var edit = plan.BuildEdit();
            if (edit == null) return new CanvasEditResult(true, context.Source, 0, noChangeSummary, null);
            if (!MermaidSourceEditService.TryApply(context.Source, edit, out var updated)) return CanvasEditResult.Fail(context.Source, StaleDiagramMessage);
            return new CanvasEditResult(true, updated, edit.StartLine, summary, null) { Edit = edit };
        }

        #endregion
    }

    /// <summary>
    /// Line operations keyed by original 1-based line numbers (replace, delete, insert before/after),
    /// materialized into one minimal contiguous <see cref="SourceEdit"/>: the common prefix and
    /// suffix of the old and new lines are trimmed and unchanged lines in between are reproduced
    /// verbatim. A pure insertion is widened to include its neighbouring line so the edit always
    /// replaces at least one line (the host's <c>MatchesExpected</c> check always applies).
    /// Shared by the style inspector and the layout config writer.
    /// </summary>
    internal sealed class SingleSourceEditPlan
    {
        private readonly string[] _lines;
        private readonly Dictionary<int, string?> _replacements = new();
        private readonly Dictionary<int, List<string>> _before = new();
        private readonly Dictionary<int, List<string>> _after = new();

        public SingleSourceEditPlan(string[] lines) => _lines = lines ?? throw new ArgumentNullException(nameof(lines));

        /// <summary>The planned text of <paramref name="line"/> (null when deleted), else the original.</summary>
        public string? Current(int line) => _replacements.TryGetValue(line, out var text) ? text : _lines[line - 1];

        public void Replace(int line, string text) => _replacements[line] = text;

        public void Delete(int line) => _replacements[line] = null;

        public void InsertAfter(int line, string text) => Add(_after, line, text);

        public void InsertBefore(int line, string text) => Add(_before, line, text);

        private static void Add(Dictionary<int, List<string>> map, int line, string text)
        {
            if (!map.TryGetValue(line, out var list)) map[line] = list = new List<string>();
            list.Add(text);
        }

        /// <summary>The document lines after every planned operation.</summary>
        public List<string> Materialize()
        {
            var result = new List<string>(_lines.Length + 8);
            if (_after.TryGetValue(0, out var top)) result.AddRange(top);
            for (var line = 1; line <= _lines.Length; line++)
            {
                if (_before.TryGetValue(line, out var before)) result.AddRange(before);
                var text = Current(line);
                if (text != null) result.Add(text);
                if (_after.TryGetValue(line, out var after)) result.AddRange(after);
            }
            return result;
        }

        /// <summary>The single minimal edit, or null when the plan changes nothing.</summary>
        public SourceEdit? BuildEdit()
        {
            var oldLines = _lines;
            var newLines = Materialize();
            var prefix = 0;
            var max = System.Math.Min(oldLines.Length, newLines.Count);
            while (prefix < max && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal)) prefix++;
            var suffix = 0;
            while (suffix < max - prefix && string.Equals(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Count - 1 - suffix], StringComparison.Ordinal)) suffix++;

            var removed = oldLines.Length - prefix - suffix;
            var inserted = newLines.Count - prefix - suffix;
            if (removed == 0 && inserted == 0) return null;
            if (removed == 0)
            {
                if (prefix > 0) prefix--;
                else suffix--;
                removed = 1;
                inserted++;
            }
            return new SourceEdit(prefix + 1, removed,
                newLines.GetRange(prefix, inserted).ToArray(),
                oldLines.Skip(prefix).Take(removed).ToArray());
        }
    }
}
