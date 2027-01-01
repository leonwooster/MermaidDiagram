using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Options for <see cref="DrawioXmlWriter"/>.</summary>
    public sealed class DrawioWriteOptions
    {
        public string Host { get; set; } = "MermaidDiagram";

        public string AppVersion { get; set; } = "1.9.0";

        /// <summary>The draw.io format version written on <c>&lt;mxfile&gt;</c>.</summary>
        public string DrawioVersion { get; set; } = "24.7.0";

        /// <summary>Compress every <c>&lt;diagram&gt;</c> payload (<see cref="DrawioCompression.Compress"/>).</summary>
        public bool Compressed { get; set; }

        /// <summary>Indent the output (one element per line); off gives one compact line.</summary>
        public bool Indent { get; set; } = true;
    }

    /// <summary>
    /// Serializes a <see cref="DrawioDocument"/> as draw.io XML with <see cref="XmlWriter"/> (attribute escaping, line breaks
    /// in attributes entitized so <c>mdd-source</c> survives) in a deterministic attribute order:
    /// <c>mxfile</c> host/agent/version/type; <c>diagram</c> id/name; <c>mxGraphModel</c> in <see cref="DefaultModelAttributes"/>
    /// order (extra attributes after, in page order); <c>object</c> label, custom attributes (insertion order), id;
    /// <c>mxCell</c> id/value/style/vertex|edge/connectable/parent/source/target; <c>mxGeometry</c> x/y/width/height/relative/as.
    /// Characters that are invalid in XML 1.0 are dropped.
    /// </summary>
    public static class DrawioXmlWriter
    {
        /// <summary>Default <c>&lt;mxGraphModel&gt;</c> attributes (spec §5.3), in written order.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> DefaultModelAttributes = new[]
        {
            Pair("dx", "1000"), Pair("dy", "800"), Pair("grid", "1"), Pair("gridSize", "10"), Pair("guides", "1"),
            Pair("tooltips", "1"), Pair("connect", "1"), Pair("arrows", "1"), Pair("fold", "1"), Pair("page", "1"),
            Pair("pageScale", "1"), Pair("pageWidth", "850"), Pair("pageHeight", "1100"), Pair("math", "0"), Pair("shadow", "0")
        };

        /// <summary>The complete <c>&lt;mxfile&gt;</c> document.</summary>
        public static string Write(DrawioDocument document, DrawioWriteOptions? options = null)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            options ??= new DrawioWriteOptions();
            return WriteWith(options.Indent, writer =>
            {
                writer.WriteStartElement("mxfile");
                writer.WriteAttributeString("host", Clean(options.Host));
                writer.WriteAttributeString("agent", Clean(options.Host + " " + options.AppVersion));
                writer.WriteAttributeString("version", Clean(options.DrawioVersion));
                writer.WriteAttributeString("type", "device");
                foreach (var page in document.Pages)
                {
                    writer.WriteStartElement("diagram");
                    writer.WriteAttributeString("id", Clean(page.Id));
                    writer.WriteAttributeString("name", Clean(page.Name));
                    if (options.Compressed)
                    {
                        writer.WriteString(DrawioCompression.Compress(WriteModel(page, indent: false)));
                    }
                    else
                    {
                        WriteModelElement(writer, page);
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            });
        }

        /// <summary>A single-page document for <paramref name="page"/>.</summary>
        public static string Write(DrawioPage page, DrawioWriteOptions? options = null)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            var document = new DrawioDocument();
            document.Pages.Add(page);
            return Write(document, options);
        }

        /// <summary>Only the <c>&lt;mxGraphModel&gt;</c> element of <paramref name="page"/> (no XML declaration).</summary>
        public static string WriteModel(DrawioPage page, bool indent = false)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            return WriteWith(indent, writer => WriteModelElement(writer, page));
        }

        /// <summary>Removes characters that are not allowed in XML 1.0 (control characters other than tab/CR/LF, lone surrogates, U+FFFE/FFFF).</summary>
        public static string Clean(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            StringBuilder? sb = null;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var valid = true;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        sb?.Append(c).Append(text[i + 1]);
                        i++;
                        continue;
                    }
                    valid = false;
                }
                else if (char.IsLowSurrogate(c))
                {
                    valid = false;
                }
                else if (c < 0x20 && c != '\t' && c != '\n' && c != '\r')
                {
                    valid = false;
                }
                else if (c == '￾' || c == '￿')
                {
                    valid = false;
                }

                if (!valid)
                {
                    sb ??= new StringBuilder(text, 0, i, text.Length);
                    continue;
                }
                sb?.Append(c);
            }
            return sb?.ToString() ?? text;
        }

        private static string WriteWith(bool indent, Action<XmlWriter> body)
        {
            var settings = new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                Indent = indent,
                IndentChars = "  ",
                NewLineChars = "\n",
                NewLineHandling = NewLineHandling.Entitize,
                Encoding = new UTF8Encoding(false),
                CheckCharacters = true
            };
            var sb = new StringBuilder();
            using (var stringWriter = new StringWriter(sb))
            using (var writer = XmlWriter.Create(stringWriter, settings))
            {
                body(writer);
            }
            return sb.ToString();
        }

        private static void WriteModelElement(XmlWriter writer, DrawioPage page)
        {
            writer.WriteStartElement("mxGraphModel");
            foreach (var pair in DefaultModelAttributes)
            {
                writer.WriteAttributeString(pair.Key, Clean(page.ModelAttributes.TryGetValue(pair.Key, out var v) ? v : pair.Value));
            }
            foreach (var pair in page.ModelAttributes)
            {
                if (DefaultModelAttributes.Any(d => d.Key == pair.Key) || !IsXmlName(pair.Key)) continue;
                writer.WriteAttributeString(pair.Key, Clean(pair.Value));
            }
            writer.WriteStartElement("root");
            foreach (var cell in page.Cells) WriteCell(writer, cell);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        private static void WriteCell(XmlWriter writer, DrawioCell cell)
        {
            var wrapped = cell.IsWrapped || cell.Attributes.Count > 0;
            if (wrapped)
            {
                writer.WriteStartElement("object");
                writer.WriteAttributeString("label", Clean(cell.Value));
                foreach (var pair in cell.Attributes)
                {
                    if (pair.Key is "id" or "label" || !IsXmlName(pair.Key)) continue;
                    writer.WriteAttributeString(pair.Key, Clean(pair.Value));
                }
                writer.WriteAttributeString("id", Clean(cell.Id));
            }

            writer.WriteStartElement("mxCell");
            if (!wrapped)
            {
                writer.WriteAttributeString("id", Clean(cell.Id));
                if (cell.Value.Length > 0) writer.WriteAttributeString("value", Clean(cell.Value));
            }
            var style = cell.Style?.ToString() ?? string.Empty;
            if (style.Length > 0) writer.WriteAttributeString("style", Clean(style));
            if (cell.IsVertex) writer.WriteAttributeString("vertex", "1");
            if (cell.IsEdge) writer.WriteAttributeString("edge", "1");
            if (cell.Connectable.HasValue) writer.WriteAttributeString("connectable", cell.Connectable.Value ? "1" : "0");
            if (cell.ParentId != null) writer.WriteAttributeString("parent", Clean(cell.ParentId));
            if (cell.SourceId != null) writer.WriteAttributeString("source", Clean(cell.SourceId));
            if (cell.TargetId != null) writer.WriteAttributeString("target", Clean(cell.TargetId));

            var geometry = cell.Geometry;
            if (geometry == null && (cell.IsVertex || cell.IsEdge))
            {
                geometry = cell.IsEdge ? new DrawioGeometry { Relative = true } : new DrawioGeometry();
            }
            if (geometry != null) WriteGeometry(writer, geometry);

            writer.WriteEndElement();
            if (wrapped) writer.WriteEndElement();
        }

        private static void WriteGeometry(XmlWriter writer, DrawioGeometry geometry)
        {
            writer.WriteStartElement("mxGeometry");
            if (geometry.X != 0) writer.WriteAttributeString("x", DrawioStyle.FormatNumber(geometry.X));
            if (geometry.Y != 0) writer.WriteAttributeString("y", DrawioStyle.FormatNumber(geometry.Y));
            if (geometry.Width != 0) writer.WriteAttributeString("width", DrawioStyle.FormatNumber(geometry.Width));
            if (geometry.Height != 0) writer.WriteAttributeString("height", DrawioStyle.FormatNumber(geometry.Height));
            if (geometry.Relative) writer.WriteAttributeString("relative", "1");
            writer.WriteAttributeString("as", "geometry");
            if (geometry.SourcePoint is { } source) WritePoint(writer, source, "sourcePoint");
            if (geometry.TargetPoint is { } target) WritePoint(writer, target, "targetPoint");
            if (geometry.Points.Count > 0)
            {
                writer.WriteStartElement("Array");
                writer.WriteAttributeString("as", "points");
                foreach (var point in geometry.Points) WritePoint(writer, point, null);
                writer.WriteEndElement();
            }
            if (geometry.Offset is { } offset) WritePoint(writer, offset, "offset");
            writer.WriteEndElement();
        }

        private static void WritePoint(XmlWriter writer, DrawioPoint point, string? role)
        {
            writer.WriteStartElement("mxPoint");
            if (point.X != 0) writer.WriteAttributeString("x", DrawioStyle.FormatNumber(point.X));
            if (point.Y != 0) writer.WriteAttributeString("y", DrawioStyle.FormatNumber(point.Y));
            if (role != null) writer.WriteAttributeString("as", role);
            writer.WriteEndElement();
        }

        private static bool IsXmlName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            try
            {
                XmlConvert.VerifyName(name);
                return name.IndexOf(':') < 0;
            }
            catch (XmlException)
            {
                return false;
            }
        }

        private static KeyValuePair<string, string> Pair(string key, string value) => new(key, value);
    }
}
