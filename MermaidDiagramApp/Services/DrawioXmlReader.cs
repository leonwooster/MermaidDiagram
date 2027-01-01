using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Result of <see cref="DrawioXmlReader.Read"/>: a document, or a user-facing <see cref="Error"/> (never an exception).</summary>
    public sealed class DrawioReadResult
    {
        public bool Success => Document != null;

        public DrawioDocument? Document { get; init; }

        /// <summary>What the text looked like (also set on failure when the root element was recognized).</summary>
        public DrawioSourceKind Kind { get; init; }

        /// <summary>User message (<see cref="DrawioXmlReader.DamagedMessage"/> or <see cref="DrawioXmlReader.NotDrawioMessage"/>).</summary>
        public string? Error { get; init; }

        /// <summary>Technical detail for logs (never shown as is).</summary>
        public string? Detail { get; init; }

        public int PageCount => Document?.Pages.Count ?? 0;

        internal static DrawioReadResult Fail(string error, string detail, DrawioSourceKind kind = DrawioSourceKind.None) =>
            new() { Error = error, Detail = detail, Kind = kind };
    }

    /// <summary>
    /// Reads draw.io files (spec §5.3): <c>&lt;mxfile&gt;</c> with plain or compressed <c>&lt;diagram&gt;</c> pages, a bare
    /// <c>&lt;mxGraphModel&gt;</c>, and <c>.drawio.svg</c> (<c>&lt;svg content="…"&gt;</c>). Cells may be wrapped in
    /// <c>&lt;object&gt;</c>/<c>&lt;UserObject&gt;</c>. Hostile input (T17) is contained: DTDs prohibited, no resolver,
    /// no entity expansion, character/inflate/page/cell/depth caps, parent cycles rejected; every failure is a
    /// <see cref="DrawioReadResult"/> error.
    /// </summary>
    public static class DrawioXmlReader
    {
        public const int MaxInputChars = 20_000_000;
        public const int MaxPages = 50;
        public const int MaxCellsPerPage = 20_000;
        public const int MaxParentDepth = 64;

        public const string DamagedMessage = DrawioCompression.DamagedMessage;
        public const string NotDrawioMessage = "This file isn't a draw.io diagram";
        public const string PngNotSupportedMessage = "Save as .drawio or .drawio.svg in draw.io";

        /// <summary>The hardened reader settings (DTD prohibited, no resolver, no entity expansion, caps).</summary>
        public static XmlReaderSettings CreateSettings() => new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxInputChars,
            MaxCharactersFromEntities = 0,
            IgnoreProcessingInstructions = true,
            IgnoreComments = true,
            IgnoreWhitespace = false,
            CloseInput = true
        };

        /// <summary>Cheap sniff of the root element (no full parse): <c>mxfile</c>, <c>mxGraphModel</c>, <c>svg</c> with a <c>content</c> attribute.</summary>
        public static DrawioSourceKind Sniff(string? text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxInputChars) return DrawioSourceKind.None;
            text = StripBom(text);
            try
            {
                using var reader = XmlReader.Create(new StringReader(text), CreateSettings());
                if (reader.MoveToContent() != XmlNodeType.Element) return DrawioSourceKind.None;
                return reader.LocalName switch
                {
                    "mxfile" => DrawioSourceKind.MxFile,
                    "mxGraphModel" => DrawioSourceKind.Model,
                    "svg" => string.IsNullOrWhiteSpace(reader.GetAttribute("content")) ? DrawioSourceKind.None : DrawioSourceKind.Svg,
                    _ => DrawioSourceKind.None
                };
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                return DrawioSourceKind.None;
            }
        }

        /// <summary>True when the bytes start with the PNG signature (<c>.drawio.png</c> is not supported in v1.9).</summary>
        public static bool IsPng(ReadOnlySpan<byte> bytes) =>
            bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;

        /// <summary>Parses <paramref name="text"/>. Never throws.</summary>
        public static DrawioReadResult Read(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return DrawioReadResult.Fail(NotDrawioMessage, "empty input");
            if (text.Length > MaxInputChars) return DrawioReadResult.Fail(DamagedMessage, "input exceeds " + MaxInputChars + " characters");
            if (text.StartsWith("\u0089PNG", StringComparison.Ordinal)) return DrawioReadResult.Fail(PngNotSupportedMessage, "PNG input");
            text = StripBom(text);

            XElement root;
            try
            {
                root = ParseElement(text);
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
            {
                var looksXml = text.TrimStart().StartsWith("<", StringComparison.Ordinal);
                return DrawioReadResult.Fail(looksXml ? DamagedMessage : NotDrawioMessage, ex.Message);
            }

            try
            {
                return root.Name.LocalName switch
                {
                    "mxfile" => ReadMxFile(root, DrawioSourceKind.MxFile, depth: 0),
                    "mxGraphModel" => ReadBareModel(root),
                    "svg" => ReadSvg(root),
                    _ => DrawioReadResult.Fail(NotDrawioMessage, "root element <" + root.Name.LocalName + ">")
                };
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException or FormatException)
            {
                return DrawioReadResult.Fail(DamagedMessage, ex.Message);
            }
        }

        /// <summary>Parses a single root element with the hardened settings (no <c>XDocument.Load</c>).</summary>
        private static XElement ParseElement(string text)
        {
            using var reader = XmlReader.Create(new StringReader(text), CreateSettings());
            if (reader.MoveToContent() != XmlNodeType.Element) throw new XmlException("no root element");
            var node = XNode.ReadFrom(reader) as XElement ?? throw new XmlException("no root element");
            // Reject trailing garbage / second root (XmlReader throws while reading on).
            while (reader.Read())
            {
            }
            return node;
        }

        private static DrawioReadResult ReadSvg(XElement svg)
        {
            var content = svg.Attribute("content")?.Value;
            if (string.IsNullOrWhiteSpace(content)) return DrawioReadResult.Fail(NotDrawioMessage, "svg without content attribute", DrawioSourceKind.None);

            var trimmed = content.Trim();
            if (!trimmed.StartsWith("<", StringComparison.Ordinal))
            {
                // Some older exports embed the whole <mxfile> compressed.
                if (!DrawioCompression.TryDecompress(trimmed, out var inflated, out _))
                    return DrawioReadResult.Fail(DamagedMessage, "svg content is neither XML nor a compressed payload", DrawioSourceKind.Svg);
                trimmed = inflated.Trim();
            }

            XElement inner;
            try
            {
                inner = ParseElement(trimmed);
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                return DrawioReadResult.Fail(DamagedMessage, "svg content: " + ex.Message, DrawioSourceKind.Svg);
            }

            var result = inner.Name.LocalName switch
            {
                "mxfile" => ReadMxFile(inner, DrawioSourceKind.Svg, depth: 1),
                "mxGraphModel" => ReadBareModel(inner),
                _ => DrawioReadResult.Fail(DamagedMessage, "svg content root <" + inner.Name.LocalName + ">", DrawioSourceKind.Svg)
            };
            if (result.Document != null) result.Document.SourceKind = DrawioSourceKind.Svg;
            return result.Document != null ? result : new DrawioReadResult { Error = result.Error, Detail = result.Detail, Kind = DrawioSourceKind.Svg };
        }

        private static DrawioReadResult ReadBareModel(XElement model)
        {
            var document = new DrawioDocument { SourceKind = DrawioSourceKind.Model };
            var page = new DrawioPage("page-1", "Page-1");
            var error = ReadModel(model, page, document);
            if (error != null) return DrawioReadResult.Fail(DamagedMessage, error, DrawioSourceKind.Model);
            document.Pages.Add(page);
            return new DrawioReadResult { Document = document, Kind = DrawioSourceKind.Model };
        }

        private static DrawioReadResult ReadMxFile(XElement mxfile, DrawioSourceKind kind, int depth)
        {
            var document = new DrawioDocument { SourceKind = kind };
            foreach (var attribute in mxfile.Attributes())
            {
                if (!attribute.IsNamespaceDeclaration) document.FileAttributes[attribute.Name.LocalName] = attribute.Value;
            }

            var diagrams = mxfile.Elements().Where(e => e.Name.LocalName == "diagram").ToList();
            if (diagrams.Count == 0) return DrawioReadResult.Fail(DamagedMessage, "mxfile without diagram pages", kind);
            if (diagrams.Count > MaxPages) return DrawioReadResult.Fail(DamagedMessage, "more than " + MaxPages + " pages", kind);

            var index = 0;
            foreach (var diagram in diagrams)
            {
                index++;
                var id = diagram.Attribute("id")?.Value ?? "page-" + index.ToString(CultureInfo.InvariantCulture);
                var name = diagram.Attribute("name")?.Value ?? "Page-" + index.ToString(CultureInfo.InvariantCulture);
                var page = new DrawioPage(id, name);

                var model = diagram.Elements().FirstOrDefault(e => e.Name.LocalName == "mxGraphModel");
                if (model == null)
                {
                    var payload = string.Concat(diagram.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
                    if (payload.Length == 0)
                    {
                        // An empty page: keep it (draw.io writes these for blank pages).
                        page.Cells.AddRange(DrawioPage.CreateEmpty(id, name).Cells);
                        document.Pages.Add(page);
                        continue;
                    }
                    if (!DrawioCompression.TryDecompress(payload, out var xml, out _))
                        return DrawioReadResult.Fail(DamagedMessage, "page " + index + ": compressed payload could not be decoded", kind);
                    try
                    {
                        model = ParseElement(xml);
                    }
                    catch (Exception ex) when (ex is XmlException or InvalidOperationException)
                    {
                        return DrawioReadResult.Fail(DamagedMessage, "page " + index + ": " + ex.Message, kind);
                    }
                    if (model.Name.LocalName != "mxGraphModel")
                        return DrawioReadResult.Fail(DamagedMessage, "page " + index + ": decompressed root <" + model.Name.LocalName + ">", kind);
                    page.WasCompressed = true;
                }

                var error = ReadModel(model, page, document);
                if (error != null) return DrawioReadResult.Fail(DamagedMessage, "page " + index + ": " + error, kind);
                document.Pages.Add(page);
            }
            return new DrawioReadResult { Document = document, Kind = kind };
        }

        /// <summary>Fills <paramref name="page"/> from an <c>&lt;mxGraphModel&gt;</c>; returns an error detail or null.</summary>
        private static string? ReadModel(XElement model, DrawioPage page, DrawioDocument document)
        {
            foreach (var attribute in model.Attributes())
            {
                if (!attribute.IsNamespaceDeclaration) page.ModelAttributes[attribute.Name.LocalName] = attribute.Value;
            }
            var root = model.Elements().FirstOrDefault(e => e.Name.LocalName == "root");
            if (root == null) return "mxGraphModel without root";

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var duplicates = 0;
            foreach (var element in root.Elements())
            {
                var cell = ReadCell(element);
                if (cell == null) continue;
                if (!seen.Add(cell.Id))
                {
                    duplicates++;
                    continue;
                }
                if (page.Cells.Count >= MaxCellsPerPage) return "more than " + MaxCellsPerPage + " cells";
                page.Cells.Add(cell);
            }
            if (duplicates > 0)
            {
                document.Warnings.Add(new DrawioWarning("W-DUPLICATE-ID",
                    duplicates == 1 ? "1 cell with a duplicate id was skipped" : duplicates + " cells with duplicate ids were skipped"));
            }

            return ValidateParents(page, document);
        }

        private static DrawioCell? ReadCell(XElement element)
        {
            var name = element.Name.LocalName;
            XElement mxCell;
            DrawioCell cell;
            if (name == "mxCell")
            {
                mxCell = element;
                var id = element.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) return null;
                cell = new DrawioCell(id) { Value = element.Attribute("value")?.Value ?? string.Empty };
            }
            else if (name is "object" or "UserObject")
            {
                var id = element.Attribute("id")?.Value;
                if (string.IsNullOrEmpty(id)) return null;
                cell = new DrawioCell(id)
                {
                    Value = element.Attribute("label")?.Value ?? string.Empty,
                    IsWrapped = true,
                    WrapperElement = name
                };
                foreach (var attribute in element.Attributes())
                {
                    if (attribute.IsNamespaceDeclaration) continue;
                    var key = attribute.Name.LocalName;
                    if (key is "id" or "label") continue;
                    cell.Attributes[key] = attribute.Value;
                }
                var inner = element.Elements().FirstOrDefault(e => e.Name.LocalName == "mxCell");
                if (inner == null)
                {
                    // A wrapper without an mxCell is a data-only root/layer (draw.io writes <object id="0"> for the root).
                    return cell;
                }
                mxCell = inner;
            }
            else
            {
                return null;
            }

            cell.ParentId = mxCell.Attribute("parent")?.Value;
            cell.IsVertex = mxCell.Attribute("vertex")?.Value == "1";
            cell.IsEdge = !cell.IsVertex && mxCell.Attribute("edge")?.Value == "1";
            cell.SourceId = NullIfEmpty(mxCell.Attribute("source")?.Value);
            cell.TargetId = NullIfEmpty(mxCell.Attribute("target")?.Value);
            cell.Style = DrawioStyle.Parse(mxCell.Attribute("style")?.Value);
            var connectable = mxCell.Attribute("connectable")?.Value;
            if (connectable != null) cell.Connectable = connectable != "0";

            var geometry = mxCell.Elements().FirstOrDefault(e => e.Name.LocalName == "mxGeometry");
            if (geometry != null) cell.Geometry = ReadGeometry(geometry);
            return cell;
        }

        private static DrawioGeometry ReadGeometry(XElement element)
        {
            var geometry = new DrawioGeometry
            {
                X = Number(element, "x"),
                Y = Number(element, "y"),
                Width = Number(element, "width"),
                Height = Number(element, "height"),
                Relative = element.Attribute("relative")?.Value == "1"
            };
            foreach (var child in element.Elements())
            {
                var role = child.Attribute("as")?.Value;
                if (child.Name.LocalName == "mxPoint")
                {
                    var point = new DrawioPoint(Number(child, "x"), Number(child, "y"));
                    switch (role)
                    {
                        case "sourcePoint": geometry.SourcePoint = point; break;
                        case "targetPoint": geometry.TargetPoint = point; break;
                        case "offset": geometry.Offset = point; break;
                    }
                }
                else if (child.Name.LocalName == "Array" && role == "points")
                {
                    foreach (var p in child.Elements().Where(e => e.Name.LocalName == "mxPoint").Take(1000))
                        geometry.Points.Add(new DrawioPoint(Number(p, "x"), Number(p, "y")));
                }
            }
            return geometry;
        }

        /// <summary>
        /// Parent references: cycles and chains deeper than <see cref="MaxParentDepth"/> are errors; a parent id that does
        /// not exist re-parents the cell to the default layer with a warning; edge ends that do not exist are cleared.
        /// </summary>
        private static string? ValidateParents(DrawioPage page, DrawioDocument document)
        {
            var byId = new Dictionary<string, DrawioCell>(StringComparer.Ordinal);
            foreach (var cell in page.Cells) byId[cell.Id] = cell;

            var layer = page.DefaultLayer?.Id ?? page.RootCell?.Id;
            var orphans = 0;
            foreach (var cell in page.Cells)
            {
                if (cell.ParentId != null && !byId.ContainsKey(cell.ParentId))
                {
                    orphans++;
                    cell.ParentId = layer != null && layer != cell.Id ? layer : null;
                }
                if (cell.IsEdge)
                {
                    if (cell.SourceId != null && !byId.ContainsKey(cell.SourceId)) cell.SourceId = null;
                    if (cell.TargetId != null && !byId.ContainsKey(cell.TargetId)) cell.TargetId = null;
                }
            }
            if (orphans > 0)
            {
                document.Warnings.Add(new DrawioWarning("W-MISSING-PARENT",
                    orphans == 1 ? "1 shape referred to a missing container" : orphans + " shapes referred to missing containers"));
            }

            // Depth / cycle check with memoized depths.
            var depth = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var cell in page.Cells)
            {
                var chain = new List<string>();
                var onChain = new HashSet<string>(StringComparer.Ordinal);
                var current = cell;
                var baseDepth = 0;
                while (current != null)
                {
                    if (depth.TryGetValue(current.Id, out var known))
                    {
                        baseDepth = known;
                        break;
                    }
                    if (!onChain.Add(current.Id)) return "parent cycle at cell '" + current.Id + "'";
                    chain.Add(current.Id);
                    if (chain.Count > MaxParentDepth + 1) return "parent chain deeper than " + MaxParentDepth;
                    current = current.ParentId != null && byId.TryGetValue(current.ParentId, out var parent) ? parent : null;
                    if (current == null) baseDepth = -1;
                }
                for (var i = chain.Count - 1; i >= 0; i--)
                {
                    baseDepth++;
                    depth[chain[i]] = baseDepth;
                    if (baseDepth > MaxParentDepth) return "parent chain deeper than " + MaxParentDepth;
                }
            }
            return null;
        }

        private static double Number(XElement element, string name)
        {
            var text = element.Attribute(name)?.Value;
            if (text != null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
                return value;
            return 0;
        }

        /// <summary>A byte-order mark decoded as U+FEFF (text read without BOM detection) is not XML content.</summary>
        private static string StripBom(string text) => text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;

        private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }
}
