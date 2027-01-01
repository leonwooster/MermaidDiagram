using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Shared state of one Mermaid → draw.io mapping: the page being built, deterministic cell ids
    /// (<c>n-&lt;id&gt;</c>, <c>c-&lt;id&gt;</c>, <c>e-&lt;ordinal&gt;</c>, … sanitized to <c>[A-Za-z0-9_-]</c>,
    /// collisions suffixed <c>~2</c>), de-duplicated warnings and the optional layout hint.
    /// Every cell added through it is wrapped in <c>&lt;object&gt;</c> with <c>mdd-id</c>/<c>mdd-kind</c> (C25).
    /// </summary>
    internal sealed class DrawioMapContext
    {
        public const string LayerId = "1";

        private readonly HashSet<string> _ids = new(StringComparer.Ordinal) { "0", LayerId };
        private readonly HashSet<string> _warningKeys = new(StringComparer.Ordinal);

        public DrawioMapContext(DrawioPage page, DrawioLayoutHint? hint)
        {
            Page = page;
            Hint = hint;
        }

        public DrawioPage Page { get; }

        public DrawioLayoutHint? Hint { get; }

        public List<DrawioWarning> Warnings { get; } = new();

        /// <summary>Header line for <c>mdd-header</c> (set by the mapper).</summary>
        public string? Header { get; set; }

        /// <summary>Original <c>classDef</c>s for <c>mdd-classdefs</c>.</summary>
        public List<KeyValuePair<string, string>> ClassDefs { get; } = new();

        /// <summary>A unique cell id <c>&lt;prefix&gt;-&lt;sanitized raw&gt;</c> (<c>~2</c>, <c>~3</c>… on collision).</summary>
        public string AllocateId(string prefix, string raw)
        {
            var baseId = prefix + "-" + DrawioMermaidText.CellIdPart(raw);
            var id = baseId;
            var n = 2;
            while (!_ids.Add(id)) id = baseId + "~" + n++;
            return id;
        }

        public void Warn(string code, string message)
        {
            if (_warningKeys.Add(code + "\n" + message)) Warnings.Add(new DrawioWarning(code, message));
        }

        /// <summary>Adds a wrapped vertex.</summary>
        public DrawioCell AddVertex(string id, string? parentId, string html, DrawioStyle style, DrawioRect box, string? mddId, string kind)
        {
            var cell = new DrawioCell(id)
            {
                ParentId = parentId ?? LayerId,
                IsVertex = true,
                Value = html ?? string.Empty,
                Style = style,
                Geometry = new DrawioGeometry { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height }
            };
            Wrap(cell, mddId, kind);
            Page.Cells.Add(cell);
            return cell;
        }

        /// <summary>Adds a wrapped edge (relative geometry).</summary>
        public DrawioCell AddEdge(string id, string? parentId, string? sourceId, string? targetId, string html, DrawioStyle style, string? mddId, string kind)
        {
            var cell = new DrawioCell(id)
            {
                ParentId = parentId ?? LayerId,
                IsEdge = true,
                SourceId = sourceId,
                TargetId = targetId,
                Value = html ?? string.Empty,
                Style = style,
                Geometry = new DrawioGeometry { Relative = true }
            };
            Wrap(cell, mddId, kind);
            Page.Cells.Add(cell);
            return cell;
        }

        private static void Wrap(DrawioCell cell, string? mddId, string kind)
        {
            cell.IsWrapped = true;
            if (!string.IsNullOrEmpty(mddId)) cell.SetAttribute(DrawioRoundTripMetadata.IdAttribute, mddId);
            cell.SetAttribute(DrawioRoundTripMetadata.KindAttribute, kind);
        }
    }

    /// <summary>
    /// Mermaid → draw.io (spec §5.4). Selects the diagram block (Markdown: the n-th fenced block),
    /// dispatches to the per-type mapper (<see cref="DrawioFlowchartMapper"/>, <see cref="DrawioSequenceMapper"/>,
    /// <see cref="DrawioErMapper"/>, <see cref="DrawioClassMapper"/>, <see cref="DrawioStateMapper"/>), writes the
    /// round-trip metadata (root <c>mdd-source</c> = the exact block text, fingerprint, header, classDefs) and
    /// serializes uncompressed <c>&lt;mxfile&gt;</c> XML (or compressed / <c>.drawio.svg</c>). Never throws.
    /// </summary>
    internal static class MermaidToDrawioConverter
    {
        public const string UnsupportedTypeMessage = "draw.io export supports flowchart, sequence, ER, class and state diagrams";

        public const string NoDiagramMessage = "There is no diagram to export.";

        public const string FailedMessage = "The diagram couldn't be converted to draw.io.";

        public const int MaxSourceChars = 2 * 1024 * 1024;

        /// <summary>Kinds of helper cells that are not counted as shapes.</summary>
        private static readonly HashSet<string> HelperKinds = new(StringComparer.Ordinal)
        {
            "row", "separator", "cardinality", "activation", "frame-divider", "concurrency", "edge-label"
        };

        /// <summary>Mermaid block types this converter exports.</summary>
        public static readonly IReadOnlyList<string> SupportedTypes = new[] { "flowchart", "sequence", "er", "class", "state" };

        public static bool IsSupportedType(string? type) => type != null && SupportedTypes.Contains(type, StringComparer.Ordinal);

        public static DrawioDiagramKind KindOf(string? type) => type switch
        {
            "flowchart" => DrawioDiagramKind.Flowchart,
            "sequence" => DrawioDiagramKind.Sequence,
            "er" => DrawioDiagramKind.Er,
            "class" => DrawioDiagramKind.Class,
            "state" => DrawioDiagramKind.State,
            _ => DrawioDiagramKind.Unknown
        };

        /// <summary>Converts diagram <paramref name="diagramIndex"/> of <paramref name="text"/>.</summary>
        public static DrawioExportResult Convert(string? text, bool isMarkdown, int diagramIndex, DrawioExportOptions? options = null)
        {
            options ??= new DrawioExportOptions();
            if (string.IsNullOrWhiteSpace(text)) return DrawioExportResult.Fail(NoDiagramMessage);
            if (text.Length > MaxSourceChars) return DrawioExportResult.Fail("The document is too large to export to draw.io.");

            var lines = MarkdownFenceScanner.SplitLines(text);
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count) return DrawioExportResult.Fail(NoDiagramMessage);
            return Convert(lines, blocks[diagramIndex], options);
        }

        /// <summary>Converts <paramref name="block"/> of <paramref name="lines"/>.</summary>
        public static DrawioExportResult Convert(string[] lines, DiagramBlock block, DrawioExportOptions? options = null)
        {
            options ??= new DrawioExportOptions();
            if (lines == null || block == null || block.HeaderLine <= 0) return DrawioExportResult.Fail(NoDiagramMessage);
            if (!IsSupportedType(block.Type)) return DrawioExportResult.Fail(UnsupportedTypeMessage);

            try
            {
                var source = BlockSource(lines, block);
                var pageName = string.IsNullOrWhiteSpace(options.Title) ? block.Type : options.Title!.Trim();
                var page = DrawioPage.CreateEmpty("mdd-" + DrawioRoundTripMetadata.ShortHash(source), pageName);
                var context = new DrawioMapContext(page, options.Layout)
                {
                    Header = lines[block.HeaderLine - 1].Trim()
                };

                var mapped = block.Type switch
                {
                    "flowchart" => DrawioFlowchartMapper.Map(lines, block, context),
                    "sequence" => DrawioSequenceMapper.Map(lines, block, context),
                    "er" => DrawioErMapper.Map(lines, block, context),
                    "class" => DrawioClassMapper.Map(lines, block, context),
                    "state" => DrawioStateMapper.Map(lines, block, context),
                    _ => false
                };
                if (!mapped) return DrawioExportResult.Fail(FailedMessage, context.Warnings);

                DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo
                {
                    Type = block.Type,
                    Source = source,
                    Header = context.Header,
                    ClassDefs = context.ClassDefs.Count == 0 ? null : DrawioRoundTripMetadata.EncodeClassDefs(context.ClassDefs)
                });
                SetPageSize(page);

                var document = new DrawioDocument();
                document.Pages.Add(page);
                var xml = DrawioXmlWriter.Write(document, new DrawioWriteOptions { AppVersion = options.AppVersion });
                var content = xml;
                var format = (options.Format ?? "drawio").Trim().ToLowerInvariant();
                if (options.Compressed && format != "drawio-svg")
                {
                    content = DrawioXmlWriter.Write(document, new DrawioWriteOptions { AppVersion = options.AppVersion, Compressed = true, Indent = false });
                }
                if (format == "drawio-svg") content = DrawioSvgWriter.Write(xml, page, options.Svg);

                var shapes = page.Vertices.Count(c => !HelperKinds.Contains(c.GetAttribute(DrawioRoundTripMetadata.KindAttribute) ?? string.Empty));
                var connectors = page.Edges.Count(c => c.GetAttribute(DrawioRoundTripMetadata.KindAttribute) != "invisible-edge");
                return new DrawioExportResult
                {
                    Success = true,
                    Content = content,
                    Xml = xml,
                    Kind = KindOf(block.Type),
                    Shapes = shapes,
                    Connectors = connectors,
                    Warnings = context.Warnings,
                    Document = document
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return DrawioExportResult.Fail(FailedMessage);
            }
        }

        /// <summary>The exact text of the block's content lines (front matter and directives included), joined with <c>\n</c>.</summary>
        internal static string BlockSource(string[] lines, DiagramBlock block)
        {
            var last = System.Math.Min(block.ContentEndLine, lines.Length);
            var first = System.Math.Max(1, block.ContentStartLine);
            if (last < first) return string.Empty;
            return string.Join("\n", lines, first - 1, last - first + 1);
        }

        /// <summary>Page size = drawing bounds + 40 margin (and <c>dx</c>/<c>dy</c>), rounded up to 10.</summary>
        private static void SetPageSize(DrawioPage page)
        {
            double right = 0, bottom = 0;
            foreach (var cell in page.Vertices)
            {
                if (cell.ParentId != DrawioMapContext.LayerId || cell.Geometry == null) continue;
                right = System.Math.Max(right, cell.Geometry.X + cell.Geometry.Width);
                bottom = System.Math.Max(bottom, cell.Geometry.Y + cell.Geometry.Height);
            }
            var width = System.Math.Max(200, System.Math.Ceiling((right + 40) / 10) * 10);
            var height = System.Math.Max(200, System.Math.Ceiling((bottom + 40) / 10) * 10);
            page.ModelAttributes["dx"] = DrawioStyle.FormatNumber(width);
            page.ModelAttributes["dy"] = DrawioStyle.FormatNumber(height);
            page.ModelAttributes["pageWidth"] = DrawioStyle.FormatNumber(width);
            page.ModelAttributes["pageHeight"] = DrawioStyle.FormatNumber(height);
        }

        #region Style mapping (shared by the mappers)

        /// <summary>
        /// Applies a Mermaid style (classDef/style/linkStyle) to a draw.io style (spec §5.4): <c>fill→fillColor</c>,
        /// <c>stroke→strokeColor</c>, <c>color→fontColor</c>, <c>stroke-width→strokeWidth</c>,
        /// <c>stroke-dasharray→dashed=1;dashPattern</c>, <c>font-weight:bold→fontStyle=1</c>, <c>font-size→fontSize</c>.
        /// Only validator-accepted values are used; colours are normalised to hex.
        /// </summary>
        internal static void ApplyMermaidStyle(DrawioStyle target, MermaidStyle? style, bool isEdge)
        {
            if (style == null) return;
            if (!isEdge)
            {
                var fill = DrawioColorMap.ToDrawio(style.FillColor);
                if (fill != null) target.Set("fillColor", fill);
            }
            var stroke = DrawioColorMap.ToDrawio(style.StrokeColor);
            if (stroke != null) target.Set("strokeColor", stroke);
            var color = DrawioColorMap.ToDrawio(style.TextColor);
            if (color != null && color != "none") target.Set("fontColor", color);
            if (style.StrokeWidth is { } width && MermaidStyleValueValidator.ValidateStrokeWidth(width) == null) target.Set("strokeWidth", width);
            if (!string.IsNullOrWhiteSpace(style.StrokeDashArray) && MermaidStyleValueValidator.ValidateDashArray(style.StrokeDashArray) == null)
            {
                var pattern = string.Join(" ", style.StrokeDashArray.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => v.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? v.Substring(0, v.Length - 2) : v));
                target.Set("dashed", "1");
                if (pattern.Length > 0) target.Set("dashPattern", pattern);
            }
            if (string.Equals(style.FontWeight, "bold", StringComparison.OrdinalIgnoreCase) || style.FontWeight is "600" or "700" or "800" or "900" or "bolder")
            {
                target.Set("fontStyle", "1");
            }
            foreach (var pair in style.Extra)
            {
                if (pair.Key == "font-size" && MermaidStyleDirectiveParser.TryParsePixels(pair.Value, out var size) && size > 0 && size <= 200)
                {
                    target.Set("fontSize", size);
                }
            }
        }

        /// <summary>Merges Mermaid styles (later non-null values win; extra pairs appended).</summary>
        internal static MermaidStyle MergeStyles(IEnumerable<MermaidStyle?> styles)
        {
            string? fill = null, stroke = null, dash = null, color = null, weight = null;
            double? width = null, radius = null;
            var extra = new List<KeyValuePair<string, string>>();
            foreach (var style in styles)
            {
                if (style == null) continue;
                fill = style.FillColor ?? fill;
                stroke = style.StrokeColor ?? stroke;
                width = style.StrokeWidth ?? width;
                dash = style.StrokeDashArray ?? dash;
                color = style.TextColor ?? color;
                weight = style.FontWeight ?? weight;
                radius = style.BorderRadius ?? radius;
                foreach (var pair in style.Extra)
                {
                    extra.RemoveAll(p => p.Key == pair.Key);
                    extra.Add(pair);
                }
            }
            return new MermaidStyle(fill, stroke, width, dash, color, weight, radius) { Extra = extra };
        }

        /// <summary>Applies the label flags (<c>fontStyle=1</c> for bold Markdown labels) and adds the label warnings.</summary>
        internal static void ApplyLabelFlags(DrawioMapContext context, DrawioStyle style, DrawioExportLabel label)
        {
            if (label.Bold) style.Set("fontStyle", "1");
            if (label.WasMarkdown) context.Warn("W-MARKDOWN-LABEL", "Markdown formatting in labels became plain text.");
            if (label.HasFontAwesome) context.Warn("W-FA-ICON", "Font Awesome icons became text.");
        }

        /// <summary>Invariant string of a number.</summary>
        internal static string Num(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        #endregion

        #region Layout helpers

        /// <summary>
        /// Positions boxes: the hint's boxes when every id has one (shifted so the drawing starts at the 40 margin),
        /// otherwise <see cref="DrawioLayoutEngine.Layout"/>. Returns relative boxes per id (relative to the parent container).
        /// </summary>
        internal static Dictionary<string, DrawioRect> LayoutBoxes(DrawioMapContext context, IReadOnlyList<DrawioLayoutNode> nodes,
                                                                  IReadOnlyList<DrawioLayoutLink> links, string direction, out bool usedHint)
            => LayoutBoxes(context, nodes, links, direction, out usedHint, out _);

        /// <summary>As above; <paramref name="hintShift"/> is the offset added to hint (SVG) coordinates when the hint was used.</summary>
        internal static Dictionary<string, DrawioRect> LayoutBoxes(DrawioMapContext context, IReadOnlyList<DrawioLayoutNode> nodes,
                                                                  IReadOnlyList<DrawioLayoutLink> links, string direction, out bool usedHint,
                                                                  out DrawioPoint hintShift)
        {
            usedHint = false;
            hintShift = default;
            var hint = context.Hint;
            if (hint != null && !hint.IsEmpty && nodes.Count > 0)
            {
                var absolute = TryHintBoxes(hint, nodes, out var shift);
                if (absolute != null)
                {
                    usedHint = true;
                    hintShift = shift;
                    return ToRelative(absolute, nodes);
                }
            }

            var result = DrawioLayoutEngine.Layout(nodes, links, new DrawioLayoutOptions { Direction = DrawioLayoutEngine.NormalizeDirection(direction) });
            var relative = new Dictionary<string, DrawioRect>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                if (result.Relative.TryGetValue(node.Id, out var box)) relative[node.Id] = box;
                else relative[node.Id] = new DrawioRect(40, 40, node.Width, node.Height);
            }
            return relative;
        }

        /// <summary>Absolute boxes from the hint (nodes by id; containers from clusters or their children), or null when a leaf is missing.</summary>
        private static Dictionary<string, DrawioRect>? TryHintBoxes(DrawioLayoutHint hint, IReadOnlyList<DrawioLayoutNode> nodes, out DrawioPoint shift)
        {
            shift = default;
            var absolute = new Dictionary<string, DrawioRect>(StringComparer.Ordinal);
            foreach (var node in nodes.Where(n => !n.IsContainer))
            {
                var box = hint.FindNode(node.Id);
                if (box == null || box.Width <= 0 || box.Height <= 0) return null;
                absolute[node.Id] = box.Rect;
            }

            // Containers deepest first, so a parent can wrap its child containers
            var depth = new Dictionary<string, int>(StringComparer.Ordinal);
            int DepthOf(DrawioLayoutNode n)
            {
                if (depth.TryGetValue(n.Id, out var d)) return d;
                var parent = n.ParentId == null ? null : nodes.FirstOrDefault(p => p.Id == n.ParentId);
                d = parent == null || depth.Count > nodes.Count ? 0 : DepthOf(parent) + 1;
                depth[n.Id] = d;
                return d;
            }
            foreach (var container in nodes.Where(n => n.IsContainer).OrderByDescending(DepthOf))
            {
                var cluster = hint.FindCluster(container.Id);
                if (cluster != null && cluster.Width > 0 && cluster.Height > 0)
                {
                    absolute[container.Id] = cluster.Rect;
                    continue;
                }
                var children = nodes.Where(n => n.ParentId == container.Id && absolute.ContainsKey(n.Id)).Select(n => absolute[n.Id]).ToList();
                if (children.Count == 0)
                {
                    absolute[container.Id] = new DrawioRect(0, 0, container.Width, container.Height);
                    continue;
                }
                var x = children.Min(r => r.X) - 16;
                var y = children.Min(r => r.Y) - 16 - 24;
                var right = children.Max(r => r.Right) + 16;
                var bottom = children.Max(r => r.Bottom) + 16;
                absolute[container.Id] = new DrawioRect(x, y, right - x, bottom - y);
            }

            var minX = absolute.Values.Min(r => r.X);
            var minY = absolute.Values.Min(r => r.Y);
            shift = new DrawioPoint(40 - minX, 40 - minY);
            var shifted = new Dictionary<string, DrawioRect>(StringComparer.Ordinal);
            foreach (var pair in absolute) shifted[pair.Key] = pair.Value.Offset(40 - minX, 40 - minY);
            return shifted;
        }

        private static Dictionary<string, DrawioRect> ToRelative(Dictionary<string, DrawioRect> absolute, IReadOnlyList<DrawioLayoutNode> nodes)
        {
            var relative = new Dictionary<string, DrawioRect>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                var box = absolute[node.Id];
                if (node.ParentId != null && absolute.TryGetValue(node.ParentId, out var parent)) box = box.Offset(-parent.X, -parent.Y);
                relative[node.Id] = box;
            }
            return relative;
        }

        #endregion
    }
}
