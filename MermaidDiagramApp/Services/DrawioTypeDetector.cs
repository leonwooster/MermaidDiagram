using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Read-only view of one draw.io page for the import writers: semantic vertices (structural root/layer cells
    /// and edge-label children excluded), containers, plain labels, absolute boxes and endpoint resolution.
    /// </summary>
    internal sealed class DrawioGraph
    {
        private readonly Dictionary<string, DrawioCell> _byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DrawioRect> _absolute = new(StringComparer.Ordinal);
        private readonly HashSet<string> _parents = new(StringComparer.Ordinal);

        public DrawioGraph(DrawioPage page)
        {
            Page = page;
            foreach (var cell in page.Cells) _byId.TryAdd(cell.Id, cell);
            foreach (var cell in page.Cells)
            {
                if (cell.ParentId != null && cell.IsVertex) _parents.Add(cell.ParentId);
            }
            Vertices = page.Cells.Where(c => c.IsVertex && !page.IsStructural(c) && !IsEdgeChild(c)).ToList();
            Edges = page.Cells.Where(c => c.IsEdge).ToList();
        }

        public DrawioPage Page { get; }

        /// <summary>Vertices in document order, excluding edge labels (children of edges).</summary>
        public List<DrawioCell> Vertices { get; }

        public List<DrawioCell> Edges { get; }

        public DrawioCell? Find(string? id) => id != null && _byId.TryGetValue(id, out var cell) ? cell : null;

        public static string Kind(DrawioCell cell) => cell.GetAttribute(DrawioRoundTripMetadata.KindAttribute) ?? string.Empty;

        /// <summary>Plain label text (HTML stripped per <c>html=1</c>).</summary>
        public static string Label(DrawioCell cell) => DrawioLabelText.ToPlainText(cell.Value, cell.Style);

        /// <summary>True when the cell's parent is an edge (edge labels, cardinalities).</summary>
        public bool IsEdgeChild(DrawioCell cell) => Find(cell.ParentId)?.IsEdge == true;

        /// <summary>A container: <c>container=1</c>, <c>swimlane</c>, <c>group</c>, or any vertex that is another vertex's parent.</summary>
        public bool IsContainer(DrawioCell cell)
        {
            if (!cell.IsVertex) return false;
            var style = cell.Style;
            return style.IsTrue("container") || style.HasBaseStyle("swimlane") || style.Get("shape") == "swimlane"
                || style.HasBaseStyle("group") || _parents.Contains(cell.Id);
        }

        /// <summary>The parent vertex (null when the parent is a layer or missing).</summary>
        public DrawioCell? ParentVertex(DrawioCell cell)
        {
            var parent = Find(cell.ParentId);
            return parent != null && parent.IsVertex ? parent : null;
        }

        /// <summary>Children vertices of <paramref name="cell"/> in document order.</summary>
        public IEnumerable<DrawioCell> ChildVertices(DrawioCell cell) => Vertices.Where(v => v.ParentId == cell.Id);

        /// <summary>Label children of an edge (edge labels and cardinalities).</summary>
        public IEnumerable<DrawioCell> EdgeChildren(DrawioCell edge) => Page.Cells.Where(c => c.IsVertex && c.ParentId == edge.Id);

        /// <summary>Absolute box (parent offsets accumulated; parent chain capped at the reader's depth limit).</summary>
        public DrawioRect AbsoluteBox(DrawioCell cell)
        {
            if (_absolute.TryGetValue(cell.Id, out var known)) return known;
            var box = cell.Geometry?.Bounds ?? default;
            var current = cell;
            for (var depth = 0; depth < DrawioXmlReader.MaxParentDepth; depth++)
            {
                var parent = ParentVertex(current);
                if (parent == null || parent.Geometry == null) break;
                box = box.Offset(parent.Geometry.X, parent.Geometry.Y);
                current = parent;
            }
            _absolute[cell.Id] = box;
            return box;
        }

        /// <summary>
        /// The nearest cell in <paramref name="candidates"/> at or above <paramref name="id"/> (so an edge attached to a
        /// port/child resolves to its shape); null when none.
        /// </summary>
        public DrawioCell? Resolve(string? id, ISet<string> candidates)
        {
            var current = Find(id);
            for (var depth = 0; current != null && depth <= DrawioXmlReader.MaxParentDepth; depth++)
            {
                if (candidates.Contains(current.Id)) return current;
                current = Find(current.ParentId);
            }
            return null;
        }

        /// <summary>Edge text: its value plus plain edge-label children (cardinalities excluded), joined by line breaks.</summary>
        public string EdgeLabel(DrawioCell edge)
        {
            var parts = new List<string>();
            var own = Label(edge);
            if (own.Length > 0) parts.Add(own);
            foreach (var child in EdgeChildren(edge))
            {
                if (Kind(child) == "cardinality") continue;
                var text = Label(child);
                if (text.Length > 0) parts.Add(text);
            }
            return string.Join("\n", parts);
        }
    }

    /// <summary>
    /// Diagram type of a draw.io page (spec §5.5 step 3): <c>mdd-type</c> when present, else heuristics —
    /// ≥ 2 <c>umlLifeline</c> → sequence; ER arrows → ER; stack-layout swimlanes with a separator line or UML
    /// arrows → class; start/end state shapes → state; otherwise flowchart (always possible).
    /// </summary>
    internal static class DrawioTypeDetector
    {
        public static DrawioDiagramKind Detect(DrawioPage page)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            var fromMetadata = FromTypeName(DrawioRoundTripMetadata.Read(page)?.Type);
            if (fromMetadata != DrawioDiagramKind.Unknown) return fromMetadata;
            return Heuristic(page);
        }

        public static DrawioDiagramKind FromTypeName(string? type) => type switch
        {
            "flowchart" => DrawioDiagramKind.Flowchart,
            "sequence" => DrawioDiagramKind.Sequence,
            "er" => DrawioDiagramKind.Er,
            "class" => DrawioDiagramKind.Class,
            "state" => DrawioDiagramKind.State,
            _ => DrawioDiagramKind.Unknown
        };

        public static string TypeName(DrawioDiagramKind kind) => kind switch
        {
            DrawioDiagramKind.Sequence => "sequence",
            DrawioDiagramKind.Er => "er",
            DrawioDiagramKind.Class => "class",
            DrawioDiagramKind.State => "state",
            _ => "flowchart"
        };

        /// <summary>The heuristic alone (ignores metadata).</summary>
        public static DrawioDiagramKind Heuristic(DrawioPage page)
        {
            var vertices = page.Cells.Where(c => c.IsVertex).ToList();
            var edges = page.Cells.Where(c => c.IsEdge).ToList();

            if (vertices.Count(v => v.Style.ShapeName == "umlLifeline") >= 2) return DrawioDiagramKind.Sequence;

            bool IsEr(string? arrow) => arrow != null && arrow.StartsWith("ER", StringComparison.Ordinal);
            if (edges.Any(e => IsEr(e.Style.Get("startArrow")) || IsEr(e.Style.Get("endArrow")))) return DrawioDiagramKind.Er;

            var stacks = vertices.Where(v => v.Style.Get("childLayout") == "stackLayout").Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
            var hasSeparator = vertices.Any(v => v.ParentId != null && stacks.Contains(v.ParentId) && (v.Style.HasBaseStyle("line") || v.Style.Get("shape") == "line"));
            var umlArrows = edges.Any(e =>
            {
                var end = e.Style.Get("endArrow") ?? e.Style.Get("startArrow");
                return end is "diamondThin" or "diamond" || (end == "block" && e.Style.Get("endFill") == "0");
            });
            if (stacks.Count > 0 && (hasSeparator || umlArrows)) return DrawioDiagramKind.Class;

            if (vertices.Any(v => v.Style.Get("shape") is "startState" or "endState")) return DrawioDiagramKind.State;
            return DrawioDiagramKind.Flowchart;
        }
    }
}
