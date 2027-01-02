using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Crossing count and per-edge involvement (index = edge index of the input).</summary>
    public sealed record CrossingEstimate(int Crossings, IReadOnlyList<int> PerEdge, bool FromLayout, bool Capped);

    /// <summary>
    /// Deterministic edge-crossing estimate (spec §4.2): longest-path layering after DFS back-edge
    /// reversal, dummy nodes for long edges, 4 barycenter sweeps (stable by source order) and
    /// inversion counting between adjacent layers. O(E²), capped at <see cref="MaxEdges"/> edges.
    /// With a <see cref="LintLayoutHint"/>, real polyline segment intersections are counted instead.
    /// </summary>
    public static class CrossingEstimator
    {
        public const int MaxEdges = 2000;
        public const int Sweeps = 4;

        /// <summary>Estimate over nodes (in source order) and edges (by node index).</summary>
        public static CrossingEstimate Estimate(int nodeCount, IReadOnlyList<(int From, int To)> edges)
        {
            var capped = edges.Count > MaxEdges;
            var used = capped ? edges.Take(MaxEdges).ToList() : edges.ToList();
            var perEdge = new int[edges.Count];
            if (nodeCount <= 1 || used.Count <= 1) return new CrossingEstimate(0, perEdge, false, capped);

            var adjacency = new List<int>[nodeCount];
            for (var i = 0; i < nodeCount; i++) adjacency[i] = new List<int>();
            foreach (var (f, t) in used)
            {
                if (f >= 0 && f < nodeCount && t >= 0 && t < nodeCount) adjacency[f].Add(t);
            }

            var (layers, reversed) = GraphAlgorithms.LongestPathLayers(nodeCount, adjacency);
            var reversedSet = new HashSet<(int, int)>(reversed);

            // Vertices: real nodes then dummies. Segments between layer L and L+1 tagged with their edge index.
            var layerOf = new List<int>(layers);
            var segments = new List<(int Upper, int Lower, int Edge)>();
            for (var ei = 0; ei < used.Count; ei++)
            {
                var (f, t) = used[ei];
                if (f < 0 || t < 0 || f >= nodeCount || t >= nodeCount || f == t) continue;
                int a = f, b = t;
                if (reversedSet.Contains((f, t)) || layers[f] > layers[t]) { a = t; b = f; }
                if (layers[a] == layers[b]) continue;
                var prev = a;
                for (var l = layers[a] + 1; l < layers[b]; l++)
                {
                    var dummy = layerOf.Count;
                    layerOf.Add(l);
                    segments.Add((prev, dummy, ei));
                    prev = dummy;
                }

                segments.Add((prev, b, ei));
            }

            var vertexCount = layerOf.Count;
            var maxLayer = vertexCount == 0 ? 0 : layerOf.Max();
            var order = new List<int>[maxLayer + 1];
            for (var l = 0; l <= maxLayer; l++) order[l] = new List<int>();
            for (var v = 0; v < vertexCount; v++) order[layerOf[v]].Add(v);
            var pos = new double[vertexCount];
            void Renumber()
            {
                foreach (var list in order)
                {
                    for (var i = 0; i < list.Count; i++) pos[list[i]] = i;
                }
            }

            Renumber();
            var up = new List<int>[vertexCount];
            var down = new List<int>[vertexCount];
            for (var v = 0; v < vertexCount; v++) { up[v] = new List<int>(); down[v] = new List<int>(); }
            foreach (var (u, w, _) in segments) { down[u].Add(w); up[w].Add(u); }

            for (var sweep = 0; sweep < Sweeps; sweep++)
            {
                var downward = sweep % 2 == 0;
                if (downward)
                {
                    for (var l = 1; l <= maxLayer; l++) Reorder(order[l], up, pos);
                }
                else
                {
                    for (var l = maxLayer - 1; l >= 0; l--) Reorder(order[l], down, pos);
                }

                Renumber();
            }

            var total = 0;
            var byLayer = segments.GroupBy(s => layerOf[s.Upper]).OrderBy(g => g.Key);
            foreach (var group in byLayer)
            {
                var segs = group.ToList();
                for (var i = 0; i < segs.Count; i++)
                {
                    for (var j = i + 1; j < segs.Count; j++)
                    {
                        var s1 = segs[i];
                        var s2 = segs[j];
                        if (s1.Upper == s2.Upper || s1.Lower == s2.Lower) continue;
                        if ((pos[s1.Upper] - pos[s2.Upper]) * (pos[s1.Lower] - pos[s2.Lower]) < 0)
                        {
                            total++;
                            perEdge[s1.Edge]++;
                            perEdge[s2.Edge]++;
                        }
                    }
                }
            }

            return new CrossingEstimate(total, perEdge, false, capped);
        }

        private static void Reorder(List<int> layer, List<int>[] neighbours, double[] pos)
        {
            var keyed = layer.Select((v, i) => (V: v, Index: i, Bary: neighbours[v].Count == 0 ? pos[v] : neighbours[v].Average(n => pos[n]))).ToList();
            keyed.Sort((a, b) =>
            {
                var c = a.Bary.CompareTo(b.Bary);
                return c != 0 ? c : a.Index.CompareTo(b.Index);
            });
            layer.Clear();
            layer.AddRange(keyed.Select(k => k.V));
        }

        /// <summary>Estimate for a lint context (nodes plus edge endpoints that are subgraphs).</summary>
        public static CrossingEstimate Estimate(LintContext context)
        {
            if (context.Layout != null && context.Layout.Edges.Count > 0) return CountFromLayout(context.Layout, context.Edges);
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var n in context.Nodes) ids.TryAdd(n.Id, ids.Count);
            foreach (var e in context.Edges) { ids.TryAdd(e.From, ids.Count); ids.TryAdd(e.To, ids.Count); }
            var edges = context.Edges.Select(e => (ids[e.From], ids[e.To])).ToList();
            return Estimate(ids.Count, edges);
        }

        /// <summary>
        /// Exact count from rendered polylines: proper segment intersections between edges that
        /// share no endpoint node. PerEdge is indexed like <paramref name="edges"/> when given (matched by From/To/Occurrence),
        /// otherwise like the layout's edges.
        /// </summary>
        public static CrossingEstimate CountFromLayout(LintLayoutHint layout, IReadOnlyList<LintEdge>? edges = null)
        {
            var polys = layout.Edges.Take(MaxEdges).ToList();
            var capped = layout.Edges.Count > MaxEdges;
            var perPoly = new int[polys.Count];
            var total = 0;
            for (var i = 0; i < polys.Count; i++)
            {
                for (var j = i + 1; j < polys.Count; j++)
                {
                    var a = polys[i];
                    var b = polys[j];
                    if (a.From == b.From || a.From == b.To || a.To == b.From || a.To == b.To) continue;
                    var count = 0;
                    for (var p = 0; p + 1 < a.Points.Count; p++)
                    {
                        for (var q = 0; q + 1 < b.Points.Count; q++)
                        {
                            if (SegmentsIntersect(a.Points[p], a.Points[p + 1], b.Points[q], b.Points[q + 1])) count++;
                        }
                    }

                    if (count > 0)
                    {
                        total += count;
                        perPoly[i] += count;
                        perPoly[j] += count;
                    }
                }
            }

            if (edges == null) return new CrossingEstimate(total, perPoly, true, capped);
            var perEdge = new int[edges.Count];
            for (var i = 0; i < polys.Count; i++)
            {
                for (var k = 0; k < edges.Count; k++)
                {
                    if (edges[k].From == polys[i].From && edges[k].To == polys[i].To && edges[k].Occurrence == polys[i].Occurrence)
                    {
                        perEdge[k] += perPoly[i];
                        break;
                    }
                }
            }

            return new CrossingEstimate(total, perEdge, true, capped);
        }

        /// <summary>Proper intersection (interiors cross; touching endpoints or collinear overlap don't count).</summary>
        public static bool SegmentsIntersect((double X, double Y) p1, (double X, double Y) p2, (double X, double Y) p3, (double X, double Y) p4)
        {
            static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
                (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
            var d1 = Cross(p3, p4, p1);
            var d2 = Cross(p3, p4, p2);
            var d3 = Cross(p1, p2, p3);
            var d4 = Cross(p1, p2, p4);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }
    }
}
