using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Editable SVG for draw.io (<c>.drawio.svg</c>, spec §5.3): a browser-viewable SVG whose root carries
    /// <c>content="&lt;escaped mxfile XML&gt;"</c> (uncompressed), which draw.io opens as the diagram. The picture
    /// is the renderer's SVG after <see cref="SvgSanitizer"/> (Snapshot profile) when available; otherwise a minimal
    /// drawing of the page (rectangles/ellipses, connector polylines, plain text) is generated.
    /// </summary>
    internal static class DrawioSvgWriter
    {
        private const string SvgNamespace = "http://www.w3.org/2000/svg";

        /// <summary>The <c>.drawio.svg</c> text for <paramref name="mxfileXml"/>. Never throws for valid XML input.</summary>
        public static string Write(string mxfileXml, DrawioPage? page, string? rendererSvg = null)
        {
            if (mxfileXml == null) throw new ArgumentNullException(nameof(mxfileXml));
            if (!string.IsNullOrWhiteSpace(rendererSvg))
            {
                var embedded = TryEmbed(rendererSvg, mxfileXml);
                if (embedded != null) return embedded;
            }
            return Draw(mxfileXml, page);
        }

        /// <summary>Sanitizes the renderer SVG and adds the <c>content</c> attribute; null when it can't be sanitized.</summary>
        internal static string? TryEmbed(string rendererSvg, string mxfileXml)
        {
            var sanitized = SvgSanitizer.Sanitize(rendererSvg, SvgSanitizeProfile.Snapshot);
            if (!sanitized.Success || string.IsNullOrEmpty(sanitized.Svg)) return null;
            try
            {
                XElement root;
                using (var reader = XmlReader.Create(new StringReader(sanitized.Svg), DrawioXmlReader.CreateSettings()))
                {
                    root = XElement.Load(reader);
                }
                if (root.Name.LocalName != "svg") return null;
                root.SetAttributeValue("content", DrawioXmlWriter.Clean(mxfileXml));
                return root.ToString(SaveOptions.DisableFormatting);
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>A minimal SVG of <paramref name="page"/> (absolute boxes, edges between centres) with the <c>content</c> attribute.</summary>
        internal static string Draw(string mxfileXml, DrawioPage? page)
        {
            var boxes = new Dictionary<string, DrawioRect>(StringComparer.Ordinal);
            if (page != null)
            {
                foreach (var cell in page.Vertices) AbsoluteBox(page, cell, boxes, 0);
            }
            var right = boxes.Count == 0 ? 200 : System.Math.Max(200, boxes.Values.Max(b => b.Right) + 40);
            var bottom = boxes.Count == 0 ? 100 : System.Math.Max(100, boxes.Values.Max(b => b.Bottom) + 40);

            var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false, Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize };
            var sb = new StringBuilder();
            using (var stringWriter = new StringWriter(sb, CultureInfo.InvariantCulture))
            using (var writer = XmlWriter.Create(stringWriter, settings))
            {
                writer.WriteStartElement("svg", SvgNamespace);
                writer.WriteAttributeString("version", "1.1");
                writer.WriteAttributeString("width", Num(right) + "px");
                writer.WriteAttributeString("height", Num(bottom) + "px");
                writer.WriteAttributeString("viewBox", "0 0 " + Num(right) + " " + Num(bottom));
                writer.WriteAttributeString("content", DrawioXmlWriter.Clean(mxfileXml));
                writer.WriteStartElement("rect", SvgNamespace);
                writer.WriteAttributeString("width", "100%");
                writer.WriteAttributeString("height", "100%");
                writer.WriteAttributeString("fill", "#ffffff");
                writer.WriteEndElement();

                if (page != null)
                {
                    foreach (var edge in page.Edges) WriteEdge(writer, page, edge, boxes);
                    foreach (var cell in page.Vertices)
                    {
                        if (boxes.TryGetValue(cell.Id, out var box)) WriteVertex(writer, cell, box);
                    }
                }
                writer.WriteEndElement();
            }
            return sb.ToString();
        }

        private static DrawioRect? AbsoluteBox(DrawioPage page, DrawioCell cell, Dictionary<string, DrawioRect> boxes, int depth)
        {
            if (boxes.TryGetValue(cell.Id, out var known)) return known;
            if (cell.Geometry == null || cell.Geometry.Relative || depth > DrawioXmlReader.MaxParentDepth) return null;
            var box = cell.Geometry.Bounds;
            var parent = page.FindCell(cell.ParentId);
            if (parent != null && parent.IsVertex)
            {
                var parentBox = AbsoluteBox(page, parent, boxes, depth + 1);
                if (parentBox == null) return null;
                box = box.Offset(parentBox.Value.X, parentBox.Value.Y);
            }
            boxes[cell.Id] = box;
            return box;
        }

        private static void WriteVertex(XmlWriter writer, DrawioCell cell, DrawioRect box)
        {
            var style = cell.Style;
            var fill = DrawioColorMap.FromDrawio(style.Get("fillColor")) ?? (style.Get("fillColor") == "none" || style.HasBaseStyle("text") || style.HasBaseStyle("line") ? "none" : "#ffffff");
            var stroke = DrawioColorMap.FromDrawio(style.Get("strokeColor")) ?? (style.Get("strokeColor") == "none" || style.HasBaseStyle("text") ? "none" : "#000000");
            var shape = style.ShapeName;
            if (shape is "ellipse" or "doubleEllipse" or "startState" or "endState")
            {
                writer.WriteStartElement("ellipse", SvgNamespace);
                writer.WriteAttributeString("cx", Num(box.CenterX));
                writer.WriteAttributeString("cy", Num(box.CenterY));
                writer.WriteAttributeString("rx", Num(box.Width / 2));
                writer.WriteAttributeString("ry", Num(box.Height / 2));
            }
            else if (shape == "rhombus")
            {
                writer.WriteStartElement("polygon", SvgNamespace);
                writer.WriteAttributeString("points", string.Join(" ",
                    Pt(box.CenterX, box.Y), Pt(box.Right, box.CenterY), Pt(box.CenterX, box.Bottom), Pt(box.X, box.CenterY)));
            }
            else
            {
                writer.WriteStartElement("rect", SvgNamespace);
                writer.WriteAttributeString("x", Num(box.X));
                writer.WriteAttributeString("y", Num(box.Y));
                writer.WriteAttributeString("width", Num(box.Width));
                writer.WriteAttributeString("height", Num(box.Height));
                if (style.IsTrue("rounded")) writer.WriteAttributeString("rx", Num(System.Math.Min(box.Height / 2, 10)));
            }
            writer.WriteAttributeString("fill", fill);
            writer.WriteAttributeString("stroke", stroke);
            writer.WriteEndElement();

            var text = DrawioLabelText.ToPlainText(cell.Value, cell.Style);
            if (text.Length == 0) return;
            var lines = text.Split('\n');
            var isContainer = style.HasBaseStyle("swimlane") || style.IsTrue("container");
            var fontColor = DrawioColorMap.FromDrawio(style.Get("fontColor")) ?? "#000000";
            var startY = isContainer ? box.Y + 16 : box.CenterY - (lines.Length - 1) * 7;
            writer.WriteStartElement("text", SvgNamespace);
            writer.WriteAttributeString("x", Num(box.CenterX));
            writer.WriteAttributeString("y", Num(startY));
            writer.WriteAttributeString("text-anchor", "middle");
            writer.WriteAttributeString("dominant-baseline", "middle");
            writer.WriteAttributeString("font-family", "Helvetica, Arial, sans-serif");
            writer.WriteAttributeString("font-size", "12");
            writer.WriteAttributeString("fill", fontColor);
            for (var i = 0; i < lines.Length; i++)
            {
                writer.WriteStartElement("tspan", SvgNamespace);
                writer.WriteAttributeString("x", Num(box.CenterX));
                if (i > 0) writer.WriteAttributeString("dy", "14");
                writer.WriteString(DrawioXmlWriter.Clean(lines[i]));
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        private static void WriteEdge(XmlWriter writer, DrawioPage page, DrawioCell edge, Dictionary<string, DrawioRect> boxes)
        {
            if (edge.SourceId == null || edge.TargetId == null) return;
            if (!boxes.TryGetValue(edge.SourceId, out var source) || !boxes.TryGetValue(edge.TargetId, out var target)) return;
            if (edge.Style.Get("strokeColor") == "none") return;
            var points = new List<string> { Pt(source.CenterX, source.CenterY) };
            if (edge.Geometry != null) points.AddRange(edge.Geometry.Points.Select(p => Pt(p.X, p.Y)));
            points.Add(Pt(target.CenterX, target.CenterY));
            writer.WriteStartElement("polyline", SvgNamespace);
            writer.WriteAttributeString("points", string.Join(" ", points));
            writer.WriteAttributeString("fill", "none");
            writer.WriteAttributeString("stroke", DrawioColorMap.FromDrawio(edge.Style.Get("strokeColor")) ?? "#000000");
            if (edge.Style.IsTrue("dashed")) writer.WriteAttributeString("stroke-dasharray", "4 3");
            writer.WriteEndElement();
        }

        private static string Pt(double x, double y) => Num(x) + "," + Num(y);

        private static string Num(double value) => DrawioStyle.FormatNumber(value);
    }
}
