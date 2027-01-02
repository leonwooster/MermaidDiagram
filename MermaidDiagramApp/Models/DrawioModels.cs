using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models;

/// <summary>The Mermaid diagram type a draw.io page maps to (spec §5.4/§5.5).</summary>
public enum DrawioDiagramKind { Unknown, Flowchart, Sequence, Er, Class, State }

/// <summary>What a piece of text is, as far as draw.io is concerned (spec §5.3, host method <c>detect</c>).</summary>
public enum DrawioSourceKind { None, MxFile, Model, Svg }

/// <summary>A point in draw.io user units.</summary>
public readonly record struct DrawioPoint(double X, double Y);

/// <summary>An axis-aligned box in draw.io user units.</summary>
public readonly record struct DrawioRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double CenterX => X + Width / 2;

    public double CenterY => Y + Height / 2;

    /// <summary>True when the two boxes share interior area (touching edges do not count).</summary>
    public bool Intersects(DrawioRect other) =>
        X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    public DrawioRect Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);
}

/// <summary>A conversion warning: a stable <see cref="Code"/> (e.g. <c>W-SHAPE-APPROX</c>) and a user-facing message.</summary>
public sealed record DrawioWarning(string Code, string Message)
{
    public override string ToString() => Message;
}

/// <summary>
/// <c>&lt;mxGeometry&gt;</c>: position and size (relative to the parent cell), <c>relative="1"</c> for edge labels,
/// edge waypoints (<c>&lt;Array as="points"&gt;</c>) and the optional source/target/offset points.
/// </summary>
public sealed class DrawioGeometry
{
    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool Relative { get; set; }

    public List<DrawioPoint> Points { get; } = new();

    public DrawioPoint? SourcePoint { get; set; }

    public DrawioPoint? TargetPoint { get; set; }

    public DrawioPoint? Offset { get; set; }

    public DrawioRect Bounds => new(X, Y, Width, Height);

    public DrawioGeometry Clone()
    {
        var copy = new DrawioGeometry
        {
            X = X, Y = Y, Width = Width, Height = Height, Relative = Relative,
            SourcePoint = SourcePoint, TargetPoint = TargetPoint, Offset = Offset
        };
        copy.Points.AddRange(Points);
        return copy;
    }
}

/// <summary>
/// One <c>&lt;mxCell&gt;</c> (possibly wrapped in <c>&lt;object&gt;</c>/<c>&lt;UserObject&gt;</c>).
/// <see cref="Value"/> is the label (the <c>value</c> attribute, or the wrapper's <c>label</c>).
/// <see cref="Attributes"/> are the wrapper's custom attributes (everything except <c>id</c>, <c>label</c>),
/// in document order; a non-empty dictionary makes <see cref="DrawioXmlWriter"/> emit an <c>&lt;object&gt;</c> wrapper.
/// </summary>
public sealed class DrawioCell
{
    public DrawioCell(string id)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
    }

    public string Id { get; set; }

    public string? ParentId { get; set; }

    public bool IsVertex { get; set; }

    public bool IsEdge { get; set; }

    public string? SourceId { get; set; }

    public string? TargetId { get; set; }

    public string Value { get; set; } = string.Empty;

    public DrawioStyle Style { get; set; } = new();

    public DrawioGeometry? Geometry { get; set; }

    /// <summary><c>connectable="0"</c> on the mxCell.</summary>
    public bool? Connectable { get; set; }

    /// <summary>Wrapper attributes (<c>mdd-id</c>, <c>mdd-kind</c>, <c>link</c>, <c>tooltip</c>, …) in document order.</summary>
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);

    /// <summary>True when the cell is (or must be written) inside an <c>&lt;object&gt;</c>/<c>&lt;UserObject&gt;</c> wrapper.</summary>
    public bool IsWrapped { get; set; }

    /// <summary>The wrapper's element name as read (<c>object</c> or <c>UserObject</c>); the writer always emits <c>object</c>.</summary>
    public string? WrapperElement { get; set; }

    /// <summary>A wrapper attribute value, or null.</summary>
    public string? GetAttribute(string name) => Attributes.TryGetValue(name, out var value) ? value : null;

    /// <summary>Sets a wrapper attribute (null removes it) and marks the cell as wrapped.</summary>
    public DrawioCell SetAttribute(string name, string? value)
    {
        if (value == null)
        {
            Attributes.Remove(name);
        }
        else
        {
            Attributes[name] = value;
            IsWrapped = true;
        }
        return this;
    }
}

/// <summary>
/// One <c>&lt;diagram&gt;</c> page: its cells in document order (including the root <c>0</c> and layer <c>1</c> cells)
/// and the <c>&lt;mxGraphModel&gt;</c> attributes (<c>dx</c>, <c>grid</c>, <c>pageWidth</c>, …) in document order.
/// </summary>
public sealed class DrawioPage
{
    public DrawioPage(string id, string name)
    {
        Id = id ?? string.Empty;
        Name = name ?? string.Empty;
    }

    public string Id { get; set; }

    public string Name { get; set; }

    public List<DrawioCell> Cells { get; } = new();

    public Dictionary<string, string> ModelAttributes { get; } = new(StringComparer.Ordinal);

    /// <summary>True when the page was read from a compressed <c>&lt;diagram&gt;</c> payload.</summary>
    public bool WasCompressed { get; set; }

    /// <summary>The cell with <paramref name="id"/> (ordinal); null when absent.</summary>
    public DrawioCell? FindCell(string? id)
    {
        if (id == null) return null;
        foreach (var cell in Cells)
        {
            if (string.Equals(cell.Id, id, StringComparison.Ordinal)) return cell;
        }
        return null;
    }

    /// <summary>The root cell (no parent; <c>id="0"</c> in every draw.io file); null when the page has none.</summary>
    public DrawioCell? RootCell => Cells.FirstOrDefault(c => c.ParentId == null && !c.IsVertex && !c.IsEdge);

    /// <summary>The default layer (first child of the root); null when the page has none.</summary>
    public DrawioCell? DefaultLayer
    {
        get
        {
            var root = RootCell;
            return root == null ? null : Cells.FirstOrDefault(c => c.ParentId == root.Id && !c.IsVertex && !c.IsEdge);
        }
    }

    /// <summary>True for the root cell and the layer cells (children of the root that are neither vertex nor edge).</summary>
    public bool IsStructural(DrawioCell cell)
    {
        if (cell.IsVertex || cell.IsEdge) return false;
        if (cell.ParentId == null) return true;
        var parent = FindCell(cell.ParentId);
        return parent != null && parent.ParentId == null;
    }

    public IEnumerable<DrawioCell> Vertices => Cells.Where(c => c.IsVertex);

    public IEnumerable<DrawioCell> Edges => Cells.Where(c => c.IsEdge);

    /// <summary>Direct children of <paramref name="parentId"/> in document order.</summary>
    public IEnumerable<DrawioCell> ChildrenOf(string parentId) =>
        Cells.Where(c => string.Equals(c.ParentId, parentId, StringComparison.Ordinal));

    /// <summary>A page holding only the root cell <c>0</c> and the default layer <c>1</c>.</summary>
    public static DrawioPage CreateEmpty(string id, string name)
    {
        var page = new DrawioPage(id, name);
        page.Cells.Add(new DrawioCell("0"));
        page.Cells.Add(new DrawioCell("1") { ParentId = "0" });
        return page;
    }
}

/// <summary>A parsed draw.io document: the pages plus the <c>&lt;mxfile&gt;</c> attributes and non-fatal reader warnings.</summary>
public sealed class DrawioDocument
{
    public List<DrawioPage> Pages { get; } = new();

    public Dictionary<string, string> FileAttributes { get; } = new(StringComparer.Ordinal);

    public DrawioSourceKind SourceKind { get; set; } = DrawioSourceKind.MxFile;

    public List<DrawioWarning> Warnings { get; } = new();
}

/// <summary>Round-trip metadata stored on the root <c>&lt;object id="0"&gt;</c> (C25).</summary>
public sealed record DrawioRoundTripInfo
{
    public string Version { get; init; } = DrawioRoundTripMetadata.CurrentVersion;

    /// <summary>Mermaid block type (<c>flowchart</c>, <c>sequence</c>, <c>er</c>, <c>class</c>, <c>state</c>).</summary>
    public string? Type { get; init; }

    /// <summary>The exact Mermaid source of the diagram block.</summary>
    public string? Source { get; init; }

    public string? Fingerprint { get; init; }

    /// <summary>The Mermaid header line (e.g. <c>flowchart LR</c>).</summary>
    public string? Header { get; init; }

    /// <summary>Encoded <c>classDef</c> list (see <see cref="DrawioRoundTripMetadata.EncodeClassDefs"/>).</summary>
    public string? ClassDefs { get; init; }
}

/// <summary>Options for Mermaid → draw.io (spec §5.3/§5.7).</summary>
public sealed class DrawioExportOptions
{
    /// <summary><c>drawio</c>, <c>drawio-svg</c> or <c>xml</c>.</summary>
    public string Format { get; set; } = "drawio";

    /// <summary>Compress each <c>&lt;diagram&gt;</c> payload (used for the web link).</summary>
    public bool Compressed { get; set; }

    /// <summary>Page name; defaults to the diagram type.</summary>
    public string? Title { get; set; }

    public DrawioLayoutHint? Layout { get; set; }

    /// <summary>The renderer's SVG for <c>.drawio.svg</c> (sanitized by the caller/SVG writer).</summary>
    public string? Svg { get; set; }

    public string AppVersion { get; set; } = "2.0.2";
}

/// <summary>Result of Mermaid → draw.io. On failure <see cref="Error"/> is a user message and <see cref="Content"/> is empty.</summary>
public sealed class DrawioExportResult
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    /// <summary>The file content in the requested format.</summary>
    public string Content { get; init; } = string.Empty;

    /// <summary>The uncompressed <c>&lt;mxfile&gt;</c> XML (same as <see cref="Content"/> for <c>drawio</c>/<c>xml</c>).</summary>
    public string Xml { get; init; } = string.Empty;

    public DrawioDiagramKind Kind { get; init; }

    public int Shapes { get; init; }

    public int Connectors { get; init; }

    public IReadOnlyList<DrawioWarning> Warnings { get; init; } = Array.Empty<DrawioWarning>();

    public DrawioDocument? Document { get; init; }

    public static DrawioExportResult Fail(string error, IReadOnlyList<DrawioWarning>? warnings = null) =>
        new() { Success = false, Error = error, Warnings = warnings ?? Array.Empty<DrawioWarning>() };
}

/// <summary>Options for draw.io → Mermaid.</summary>
public sealed class DrawioImportOptions
{
    /// <summary>Zero-based page to import (ignored when <see cref="AllPages"/>).</summary>
    public int PageIndex { get; set; }

    /// <summary>Import every page into one Markdown document (one fenced diagram per page).</summary>
    public bool AllPages { get; set; }

    /// <summary>Ignore <c>mdd-source</c> even when the fingerprint matches.</summary>
    public bool IgnoreRoundTripSource { get; set; }
}

/// <summary>Result of draw.io → Mermaid. Never thrown: every failure is <see cref="Error"/> (a user message).</summary>
public sealed class DrawioImportResult
{
    public bool Success { get; init; }

    public string? Error { get; init; }

    public string Mermaid { get; init; } = string.Empty;

    public DrawioDiagramKind Kind { get; init; }

    public int PageCount { get; init; }

    public IReadOnlyList<string> PageNames { get; init; } = Array.Empty<string>();

    public bool UsedRoundTripSource { get; init; }

    public IReadOnlyList<DrawioWarning> Warnings { get; init; } = Array.Empty<DrawioWarning>();

    public static DrawioImportResult Fail(string error, int pageCount = 0, IReadOnlyList<string>? pageNames = null) =>
        new() { Success = false, Error = error, PageCount = pageCount, PageNames = pageNames ?? Array.Empty<string>() };
}

/// <summary>A box of the renderer's laid-out diagram (node, cluster, participant, …), keyed by the Mermaid id.</summary>
public sealed record DrawioLayoutBox(string Id, double X, double Y, double Width, double Height)
{
    public DrawioRect Rect => new(X, Y, Width, Height);
}

/// <summary>An edge polyline of the laid-out diagram; <see cref="Ordinal"/> is the Mermaid link ordinal (−1 when unknown).</summary>
public sealed record DrawioLayoutEdge(string Id, string? From, string? To, int Ordinal, IReadOnlyList<DrawioPoint> Points);

/// <summary>
/// Layout hint returned by the page hook <c>window.getDiagramLayoutAt(index)</c> (spec §5.6, C15), in SVG user units.
/// JSON shape (all members optional):
/// <code>{ "type": "flowchart", "viewBox": [x, y, w, h],
///   "nodes":    [ { "id": "A", "x": 0, "y": 0, "width": 80, "height": 40 } ],
///   "clusters": [ { "id": "sub1", "x": 0, "y": 0, "width": 200, "height": 120 } ],
///   "edges":    [ { "id": "e0", "from": "A", "to": "B", "ordinal": 0, "points": [[0, 0], [10, 10]] } ] }</code>
/// </summary>
public sealed class DrawioLayoutHint
{
    public const int MaxJsonChars = 2 * 1024 * 1024;
    public const int MaxItems = 20_000;
    public const int MaxPointsPerEdge = 64;

    public string? Type { get; init; }

    public DrawioRect? ViewBox { get; init; }

    public IReadOnlyList<DrawioLayoutBox> Nodes { get; init; } = Array.Empty<DrawioLayoutBox>();

    public IReadOnlyList<DrawioLayoutBox> Clusters { get; init; } = Array.Empty<DrawioLayoutBox>();

    public IReadOnlyList<DrawioLayoutEdge> Edges { get; init; } = Array.Empty<DrawioLayoutEdge>();

    public bool IsEmpty => Nodes.Count == 0 && Clusters.Count == 0;

    public DrawioLayoutBox? FindNode(string id) => Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    public DrawioLayoutBox? FindCluster(string id) => Clusters.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Parses the page hook's JSON. Lenient: unknown members are ignored, boxes with a missing id or non-finite /
    /// negative size are skipped. False (and <paramref name="hint"/> null) for null/oversized/malformed JSON or a
    /// non-object root.
    /// </summary>
    public static bool TryParse(string? json, out DrawioLayoutHint? hint)
    {
        hint = null;
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonChars) return false;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16, AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            string? type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            DrawioRect? viewBox = null;
            if (root.TryGetProperty("viewBox", out var vb)) viewBox = ReadViewBox(vb);

            hint = new DrawioLayoutHint
            {
                Type = type,
                ViewBox = viewBox,
                Nodes = ReadBoxes(root, "nodes"),
                Clusters = ReadBoxes(root, "clusters"),
                Edges = ReadEdges(root)
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static DrawioRect? ReadViewBox(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() == 4)
        {
            var values = element.EnumerateArray().Select(ReadNumber).ToArray();
            if (values.All(v => v.HasValue) && values[2] >= 0 && values[3] >= 0)
                return new DrawioRect(values[0]!.Value, values[1]!.Value, values[2]!.Value, values[3]!.Value);
            return null;
        }
        if (element.ValueKind == JsonValueKind.String)
        {
            var parts = (element.GetString() ?? string.Empty).Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4)
            {
                var values = new double[4];
                for (var i = 0; i < 4; i++)
                {
                    if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]))
                        return null;
                }
                if (values[2] >= 0 && values[3] >= 0) return new DrawioRect(values[0], values[1], values[2], values[3]);
            }
            return null;
        }
        if (element.ValueKind == JsonValueKind.Object)
        {
            var box = ReadBox(element, requireId: false);
            return box?.Rect;
        }
        return null;
    }

    private static IReadOnlyList<DrawioLayoutBox> ReadBoxes(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return Array.Empty<DrawioLayoutBox>();
        var list = new List<DrawioLayoutBox>();
        foreach (var item in array.EnumerateArray())
        {
            if (list.Count >= MaxItems) break;
            var box = ReadBox(item, requireId: true);
            if (box != null) list.Add(box);
        }
        return list;
    }

    private static DrawioLayoutBox? ReadBox(JsonElement item, bool requireId)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        var id = item.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : null;
        if (requireId && string.IsNullOrEmpty(id)) return null;
        var x = Member(item, "x");
        var y = Member(item, "y");
        var w = Member(item, "width") ?? Member(item, "w");
        var h = Member(item, "height") ?? Member(item, "h");
        if (x == null || y == null || w == null || h == null || w < 0 || h < 0) return null;
        return new DrawioLayoutBox(id ?? string.Empty, x.Value, y.Value, w.Value, h.Value);
    }

    private static IReadOnlyList<DrawioLayoutEdge> ReadEdges(JsonElement root)
    {
        if (!root.TryGetProperty("edges", out var array) || array.ValueKind != JsonValueKind.Array) return Array.Empty<DrawioLayoutEdge>();
        var list = new List<DrawioLayoutEdge>();
        foreach (var item in array.EnumerateArray())
        {
            if (list.Count >= MaxItems) break;
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = item.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() ?? string.Empty : string.Empty;
            var from = item.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            var to = item.TryGetProperty("to", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : null;
            var ordinal = Member(item, "ordinal");
            var points = new List<DrawioPoint>();
            if (item.TryGetProperty("points", out var pts) && pts.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pts.EnumerateArray())
                {
                    if (points.Count >= MaxPointsPerEdge) break;
                    double? px = null, py = null;
                    if (p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 2)
                    {
                        px = ReadNumber(p[0]);
                        py = ReadNumber(p[1]);
                    }
                    else if (p.ValueKind == JsonValueKind.Object)
                    {
                        px = Member(p, "x");
                        py = Member(p, "y");
                    }
                    if (px != null && py != null) points.Add(new DrawioPoint(px.Value, py.Value));
                }
            }
            var ord = ordinal.HasValue && ordinal.Value >= 0 && ordinal.Value <= int.MaxValue ? (int)ordinal.Value : -1;
            if (id.Length == 0 && from == null && to == null && ord < 0) continue;
            list.Add(new DrawioLayoutEdge(id, from, to, ord, points));
        }
        return list;
    }

    private static double? Member(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? ReadNumber(value) : null;

    private static double? ReadNumber(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d)) return d;
        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s)) return s;
        return null;
    }
}
