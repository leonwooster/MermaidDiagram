using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>A node (or container when <see cref="IsContainer"/>) to lay out; <see cref="ParentId"/> is its container (null = top level).</summary>
    public sealed record DrawioLayoutNode(string Id, double Width, double Height, string? ParentId = null, bool IsContainer = false);

    /// <summary>A directed edge between two node/container ids (source order matters for determinism).</summary>
    public sealed record DrawioLayoutLink(string From, string To);

    /// <summary>Spacing options of <see cref="DrawioLayoutEngine"/> (spec §5.6).</summary>
    public sealed class DrawioLayoutOptions
    {
        /// <summary><c>TB</c> (also <c>TD</c>), <c>BT</c>, <c>LR</c> or <c>RL</c>.</summary>
        public string Direction { get; set; } = "TB";

        public double RankSpacing { get; set; } = 80;

        public double NodeSpacing { get; set; } = 40;

        /// <summary>Offset of the top-level drawing from the page origin.</summary>
        public double Margin { get; set; } = 40;

        public double ContainerHeader { get; set; } = 24;

        public double ContainerPadding { get; set; } = 16;

        /// <summary>Size of a container without children.</summary>
        public double EmptyContainerWidth { get; set; } = 120;

        public double EmptyContainerHeight { get; set; } = 60;

        /// <summary>Barycentric ordering sweeps.</summary>
        public int Sweeps { get; set; } = 4;
    }

    /// <summary>
    /// Layout output: <see cref="Absolute"/> boxes (page coordinates) and <see cref="Relative"/> boxes (relative to the
    /// containing container, as draw.io geometry expects; equal to absolute for top-level nodes), plus the drawing bounds.
    /// </summary>
    public sealed class DrawioLayoutResult
    {
        public Dictionary<string, DrawioRect> Absolute { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, DrawioRect> Relative { get; } = new(StringComparer.Ordinal);

        /// <summary>Rank (layer index within its container) of each node.</summary>
        public Dictionary<string, int> Ranks { get; } = new(StringComparer.Ordinal);

        /// <summary>Union of all top-level boxes (empty rect at the margin when there are no nodes).</summary>
        public DrawioRect Bounds { get; set; }

        /// <summary>Edges reversed to break cycles (as From→To pairs in the original direction).</summary>
        public List<DrawioLayoutLink> ReversedLinks { get; } = new();
    }

    /// <summary>
    /// Pure layered layout (spec §5.6) used when the renderer gives no layout hint: cycle breaking by DFS back-edge
    /// reversal, longest-path ranking, barycentric ordering (<see cref="DrawioLayoutOptions.Sweeps"/> sweeps), rank
    /// spacing 80 / node spacing 40, directions TB/BT/LR/RL, containers sized to their children (+ header + padding),
    /// nested recursively. Deterministic: ties keep source order. Sequence diagrams use <see cref="LayoutColumns"/>.
    /// </summary>
    public static class DrawioLayoutEngine
    {
        /// <summary>
        /// Lays out <paramref name="nodes"/> (leaves and containers) connected by <paramref name="links"/>. Links to unknown
        /// ids and self loops are ignored; a link between nodes of different containers ranks their ancestors inside the
        /// nearest common container. Unknown/non-container/cyclic parent ids put a node at the top level. Never throws for
        /// malformed input (duplicate ids keep the first).
        /// </summary>
        public static DrawioLayoutResult Layout(IReadOnlyList<DrawioLayoutNode> nodes, IReadOnlyList<DrawioLayoutLink> links, DrawioLayoutOptions? options = null)
        {
            if (nodes == null) throw new ArgumentNullException(nameof(nodes));
            options ??= new DrawioLayoutOptions();
            var direction = NormalizeDirection(options.Direction);

            var byId = new Dictionary<string, DrawioLayoutNode>(StringComparer.Ordinal);
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                if (node == null || string.IsNullOrEmpty(node.Id) || byId.ContainsKey(node.Id)) continue;
                order[node.Id] = order.Count;
                byId[node.Id] = node;
            }

            // Effective parents: must exist, be a container and not form a cycle.
            var parent = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var node in byId.Values)
            {
                var p = node.ParentId;
                if (p != null && (!byId.TryGetValue(p, out var container) || !container.IsContainer || p == node.Id)) p = null;
                parent[node.Id] = p;
            }
            foreach (var id in byId.Keys.ToList())
            {
                var seen = new HashSet<string>(StringComparer.Ordinal) { id };
                var current = parent[id];
                var depth = 0;
                while (current != null)
                {
                    if (!seen.Add(current) || ++depth > 64)
                    {
                        parent[id] = null;
                        break;
                    }
                    current = parent[current];
                }
            }

            var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var topLevel = new List<string>();
            foreach (var id in byId.Keys.OrderBy(k => order[k]))
            {
                var p = parent[id];
                if (p == null) topLevel.Add(id);
                else
                {
                    if (!children.TryGetValue(p, out var list)) children[p] = list = new List<string>();
                    list.Add(id);
                }
            }

            var validLinks = (links ?? Array.Empty<DrawioLayoutLink>())
                .Where(l => l != null && l.From != null && l.To != null && byId.ContainsKey(l.From) && byId.ContainsKey(l.To) && l.From != l.To)
                .ToList();

            var result = new DrawioLayoutResult();
            var sizes = new Dictionary<string, (double W, double H)>(StringComparer.Ordinal);
            var relative = new Dictionary<string, DrawioPoint>(StringComparer.Ordinal);

            (double W, double H) LayoutScope(string? scope, IReadOnlyList<string> members)
            {
                foreach (var member in members)
                {
                    var node = byId[member];
                    if (node.IsContainer)
                    {
                        var inner = children.TryGetValue(member, out var list) ? list : new List<string>();
                        var content = LayoutScope(member, inner);
                        double width, height;
                        if (inner.Count == 0)
                        {
                            width = options.EmptyContainerWidth;
                            height = options.EmptyContainerHeight;
                        }
                        else
                        {
                            width = content.W + 2 * options.ContainerPadding;
                            height = content.H + 2 * options.ContainerPadding + options.ContainerHeader;
                            foreach (var child in inner)
                            {
                                var point = relative[child];
                                relative[child] = new DrawioPoint(point.X + options.ContainerPadding, point.Y + options.ContainerPadding + options.ContainerHeader);
                            }
                        }
                        sizes[member] = (System.Math.Max(width, SafeSize(node.Width)), System.Math.Max(height, SafeSize(node.Height)));
                    }
                    else
                    {
                        sizes[member] = (System.Math.Max(1, SafeSize(node.Width)), System.Math.Max(1, SafeSize(node.Height)));
                    }
                }
                if (members.Count == 0) return (0, 0);

                var memberSet = new HashSet<string>(members, StringComparer.Ordinal);
                string? AncestorIn(string id)
                {
                    var current = id;
                    var guard = 0;
                    while (current != null && guard++ < 80)
                    {
                        if (memberSet.Contains(current) && parent[current] == scope) return current;
                        current = parent[current];
                    }
                    return null;
                }

                var scopeLinks = new List<DrawioLayoutLink>();
                foreach (var link in validLinks)
                {
                    var from = AncestorIn(link.From);
                    var to = AncestorIn(link.To);
                    if (from != null && to != null && from != to) scopeLinks.Add(new DrawioLayoutLink(from, to));
                }

                var ranked = RankAndOrder(members, scopeLinks, order, options.Sweeps, result.ReversedLinks);
                foreach (var pair in ranked.Rank) result.Ranks[pair.Key] = pair.Value;
                return Place(ranked.Layers, sizes, relative, direction, options);
            }

            var total = LayoutScope(null, topLevel);

            // Absolute boxes: top level offset by the margin, children by their container.
            void Resolve(string id, double offsetX, double offsetY)
            {
                var rel = relative[id];
                var size = sizes[id];
                result.Relative[id] = new DrawioRect(rel.X, rel.Y, size.W, size.H);
                var abs = new DrawioRect(rel.X + offsetX, rel.Y + offsetY, size.W, size.H);
                result.Absolute[id] = abs;
                if (children.TryGetValue(id, out var list))
                {
                    foreach (var child in list) Resolve(child, abs.X, abs.Y);
                }
            }
            foreach (var id in topLevel)
            {
                var rel = relative[id];
                relative[id] = new DrawioPoint(rel.X + options.Margin, rel.Y + options.Margin);
                Resolve(id, 0, 0);
            }

            result.Bounds = topLevel.Count == 0
                ? new DrawioRect(options.Margin, options.Margin, 0, 0)
                : new DrawioRect(options.Margin, options.Margin, total.W, total.H);
            return result;
        }

        /// <summary>Places boxes left to right in one row (sequence participants), top-aligned at the margin.</summary>
        public static DrawioLayoutResult LayoutColumns(IReadOnlyList<DrawioLayoutNode> columns, double spacing = 40, double margin = 40)
        {
            if (columns == null) throw new ArgumentNullException(nameof(columns));
            var result = new DrawioLayoutResult();
            var x = margin;
            var maxHeight = 0.0;
            var rank = 0;
            foreach (var column in columns)
            {
                if (column == null || string.IsNullOrEmpty(column.Id) || result.Absolute.ContainsKey(column.Id)) continue;
                var width = System.Math.Max(1, SafeSize(column.Width));
                var height = System.Math.Max(1, SafeSize(column.Height));
                var box = new DrawioRect(x, margin, width, height);
                result.Absolute[column.Id] = box;
                result.Relative[column.Id] = box;
                result.Ranks[column.Id] = rank++;
                maxHeight = System.Math.Max(maxHeight, height);
                x += width + spacing;
            }
            var totalWidth = result.Absolute.Count == 0 ? 0 : x - spacing - margin;
            result.Bounds = new DrawioRect(margin, margin, totalWidth, maxHeight);
            return result;
        }

        private sealed record Ranking(List<List<string>> Layers, Dictionary<string, int> Rank);

        private static Ranking RankAndOrder(IReadOnlyList<string> members, List<DrawioLayoutLink> links, Dictionary<string, int> order, int sweeps,
                                            List<DrawioLayoutLink> reversedOut)
        {
            var outgoing = members.ToDictionary(m => m, _ => new List<string>(), StringComparer.Ordinal);
            foreach (var link in links) outgoing[link.From].Add(link.To);

            // 1. Cycle breaking: DFS in source order; an edge to a node on the stack is reversed.
            var state = members.ToDictionary(m => m, _ => 0, StringComparer.Ordinal); // 0 new, 1 on stack, 2 done
            var dag = new List<(string From, string To)>();
            var reversed = new HashSet<(string, string)>();
            foreach (var start in members)
            {
                if (state[start] != 0) continue;
                var stack = new Stack<(string Node, int Next)>();
                stack.Push((start, 0));
                state[start] = 1;
                while (stack.Count > 0)
                {
                    var (node, next) = stack.Pop();
                    var targets = outgoing[node];
                    if (next < targets.Count)
                    {
                        stack.Push((node, next + 1));
                        var target = targets[next];
                        if (state[target] == 1)
                        {
                            dag.Add((target, node));
                            reversed.Add((node, target));
                        }
                        else
                        {
                            dag.Add((node, target));
                            if (state[target] == 0)
                            {
                                state[target] = 1;
                                stack.Push((target, 0));
                            }
                        }
                    }
                    else
                    {
                        state[node] = 2;
                    }
                }
            }
            foreach (var pair in reversed)
            {
                if (!reversedOut.Any(l => l.From == pair.Item1 && l.To == pair.Item2)) reversedOut.Add(new DrawioLayoutLink(pair.Item1, pair.Item2));
            }

            // 2. Longest-path ranking over the DAG (Kahn, ties by source order).
            var indegree = members.ToDictionary(m => m, _ => 0, StringComparer.Ordinal);
            var succ = members.ToDictionary(m => m, _ => new List<string>(), StringComparer.Ordinal);
            var pred = members.ToDictionary(m => m, _ => new List<string>(), StringComparer.Ordinal);
            foreach (var (from, to) in dag)
            {
                succ[from].Add(to);
                pred[to].Add(from);
                indegree[to]++;
            }
            var rank = members.ToDictionary(m => m, _ => 0, StringComparer.Ordinal);
            var ready = new SortedSet<(int, string)>(members.Where(m => indegree[m] == 0).Select(m => (order[m], m)));
            while (ready.Count > 0)
            {
                var first = ready.Min;
                ready.Remove(first);
                var node = first.Item2;
                foreach (var next in succ[node])
                {
                    rank[next] = System.Math.Max(rank[next], rank[node] + 1);
                    if (--indegree[next] == 0) ready.Add((order[next], next));
                }
            }

            var maxRank = members.Count == 0 ? 0 : rank.Values.Max();
            var layers = new List<List<string>>();
            for (var r = 0; r <= maxRank; r++) layers.Add(new List<string>());
            foreach (var member in members.OrderBy(m => order[m])) layers[rank[member]].Add(member);

            // 3. Barycentric ordering sweeps (down, up, …); ties keep the current order.
            var position = new Dictionary<string, double>(StringComparer.Ordinal);
            void Index()
            {
                foreach (var layer in layers)
                {
                    for (var i = 0; i < layer.Count; i++) position[layer[i]] = layer.Count == 1 ? 0.5 : (double)i / (layer.Count - 1);
                }
            }
            Index();
            for (var sweep = 0; sweep < sweeps; sweep++)
            {
                var down = sweep % 2 == 0;
                var range = down ? Enumerable.Range(1, System.Math.Max(0, layers.Count - 1)) : Enumerable.Range(0, System.Math.Max(0, layers.Count - 1)).Reverse();
                foreach (var r in range)
                {
                    var layer = layers[r];
                    var keyed = layer.Select((node, i) =>
                    {
                        var neighbours = down ? pred[node] : succ[node];
                        var bary = neighbours.Count == 0 ? position[node] : neighbours.Average(n => position[n]);
                        return (node, bary, i);
                    }).OrderBy(t => t.bary).ThenBy(t => t.i).Select(t => t.node).ToList();
                    layers[r] = keyed;
                    for (var i = 0; i < keyed.Count; i++) position[keyed[i]] = keyed.Count == 1 ? 0.5 : (double)i / (keyed.Count - 1);
                }
            }

            return new Ranking(layers, rank);
        }

        private static (double W, double H) Place(List<List<string>> layers, Dictionary<string, (double W, double H)> sizes,
                                                  Dictionary<string, DrawioPoint> relative, string direction, DrawioLayoutOptions options)
        {
            var horizontal = direction is "LR" or "RL";
            double Main((double W, double H) s) => horizontal ? s.W : s.H;
            double Cross((double W, double H) s) => horizontal ? s.H : s.W;

            var layerMain = layers.Select(l => l.Count == 0 ? 0 : l.Max(n => Main(sizes[n]))).ToList();
            var layerCross = layers.Select(l => l.Sum(n => Cross(sizes[n])) + options.NodeSpacing * System.Math.Max(0, l.Count - 1)).ToList();
            var totalCross = layerCross.Count == 0 ? 0 : layerCross.Max();
            var totalMain = layerMain.Sum() + options.RankSpacing * System.Math.Max(0, layers.Count(l => l.Count > 0) - 1);

            var mainOffset = 0.0;
            for (var r = 0; r < layers.Count; r++)
            {
                var layer = layers[r];
                if (layer.Count == 0) continue;
                var cross = (totalCross - layerCross[r]) / 2;
                foreach (var node in layer)
                {
                    var size = sizes[node];
                    // Centre each box on its layer's axis.
                    var main = mainOffset + (layerMain[r] - Main(size)) / 2;
                    if (direction is "BT" or "RL") main = totalMain - main - Main(size);
                    relative[node] = horizontal ? new DrawioPoint(main, cross) : new DrawioPoint(cross, main);
                    cross += Cross(size) + options.NodeSpacing;
                }
                mainOffset += layerMain[r] + options.RankSpacing;
            }
            return horizontal ? (totalMain, totalCross) : (totalCross, totalMain);
        }

        private static double SafeSize(double value) => double.IsFinite(value) && value > 0 ? value : 0;

        /// <summary>Normalizes a Mermaid direction token (<c>TD</c> → <c>TB</c>; unknown → <c>TB</c>).</summary>
        public static string NormalizeDirection(string? direction)
        {
            var d = (direction ?? string.Empty).Trim().ToUpperInvariant();
            return d switch { "TD" or "TB" => "TB", "BT" => "BT", "LR" => "LR", "RL" => "RL", _ => "TB" };
        }

        /// <summary>
        /// Default box size for a label (spec §5.4): <c>max(80, 8 × longest line + 24) × max(40, 20 × lines + 20)</c>;
        /// <paramref name="square"/> (rhombus/circle) uses the larger side for both.
        /// </summary>
        public static (double Width, double Height) SizeForLabel(string? label, bool square = false)
        {
            var lines = (label ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            var longest = lines.Max(l => l.Length);
            var width = System.Math.Max(80, 8 * longest + 24);
            var height = System.Math.Max(40, 20 * lines.Length + 20);
            if (square)
            {
                var side = System.Math.Max(width, height);
                return (side, side);
            }
            return (width, height);
        }
    }
}
