using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 engine graph helpers over integer node ids 0..n-1 (callers map their keys).
    /// Everything is iterative (no recursion), so 20k-node chains can't overflow the stack,
    /// and deterministic: results depend only on node order and adjacency order.
    /// </summary>
    public static class GraphAlgorithms
    {
        /// <summary>
        /// Strongly connected components (iterative Tarjan). Each component lists its nodes in
        /// ascending order; components are ordered by their smallest node.
        /// </summary>
        public static IReadOnlyList<IReadOnlyList<int>> StronglyConnectedComponents(int nodeCount, IReadOnlyList<IReadOnlyList<int>> adjacency)
        {
            if (nodeCount < 0) throw new ArgumentOutOfRangeException(nameof(nodeCount));
            var index = new int[nodeCount];
            var low = new int[nodeCount];
            var onStack = new bool[nodeCount];
            for (var i = 0; i < nodeCount; i++) index[i] = -1;
            var stack = new Stack<int>();
            var result = new List<IReadOnlyList<int>>();
            var next = 0;
            var work = new Stack<(int Node, int Edge)>();

            for (var root = 0; root < nodeCount; root++)
            {
                if (index[root] != -1) continue;
                work.Push((root, 0));
                while (work.Count > 0)
                {
                    var (v, e) = work.Pop();
                    if (e == 0)
                    {
                        index[v] = low[v] = next++;
                        stack.Push(v);
                        onStack[v] = true;
                    }

                    var edges = v < adjacency.Count ? adjacency[v] : Array.Empty<int>();
                    var descended = false;
                    while (e < edges.Count)
                    {
                        var w = edges[e++];
                        if (w < 0 || w >= nodeCount) continue;
                        if (index[w] == -1)
                        {
                            work.Push((v, e));
                            work.Push((w, 0));
                            descended = true;
                            break;
                        }

                        if (onStack[w]) low[v] = System.Math.Min(low[v], index[w]);
                    }

                    if (descended) continue;

                    if (low[v] == index[v])
                    {
                        var component = new List<int>();
                        int w;
                        do
                        {
                            w = stack.Pop();
                            onStack[w] = false;
                            component.Add(w);
                        }
                        while (w != v);
                        component.Sort();
                        result.Add(component);
                    }

                    if (work.Count > 0)
                    {
                        var (parent, pe) = work.Peek();
                        low[parent] = System.Math.Min(low[parent], low[v]);
                    }
                }
            }

            result.Sort((a, b) => a[0].CompareTo(b[0]));
            return result;
        }

        /// <summary>Weakly connected components (edges treated as undirected); same ordering rules as SCCs.</summary>
        public static IReadOnlyList<IReadOnlyList<int>> WeakComponents(int nodeCount, IReadOnlyList<IReadOnlyList<int>> adjacency)
        {
            var parent = new int[nodeCount];
            for (var i = 0; i < nodeCount; i++) parent[i] = i;

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }

                return x;
            }

            for (var v = 0; v < nodeCount && v < adjacency.Count; v++)
            {
                foreach (var w in adjacency[v])
                {
                    if (w < 0 || w >= nodeCount) continue;
                    var a = Find(v);
                    var b = Find(w);
                    if (a != b) parent[System.Math.Max(a, b)] = System.Math.Min(a, b);
                }
            }

            var groups = new SortedDictionary<int, List<int>>();
            for (var v = 0; v < nodeCount; v++)
            {
                var r = Find(v);
                if (!groups.TryGetValue(r, out var list)) groups[r] = list = new List<int>();
                list.Add(v);
            }

            return groups.Values.Select(g => (IReadOnlyList<int>)g).OrderBy(g => g[0]).ToList();
        }

        /// <summary>
        /// The shortest directed cycle through <paramref name="start"/> using only nodes in
        /// <paramref name="allowed"/> (BFS). Returns the path starting and ending at start
        /// (e.g. [a, b, a]), or null when there is none. A self-loop gives [a, a].
        /// </summary>
        public static IReadOnlyList<int>? ShortestCycleThrough(int start, IReadOnlyList<IReadOnlyList<int>> adjacency, ISet<int>? allowed = null)
        {
            if (start < 0 || start >= adjacency.Count) return null;
            var previous = new Dictionary<int, int>();
            var queue = new Queue<int>();
            foreach (var w in adjacency[start])
            {
                if (w == start) return new[] { start, start };
            }

            queue.Enqueue(start);
            var seen = new HashSet<int> { start };
            while (queue.Count > 0)
            {
                var v = queue.Dequeue();
                if (v >= adjacency.Count) continue;
                foreach (var w in adjacency[v])
                {
                    if (allowed != null && !allowed.Contains(w)) continue;
                    if (w == start && v != start)
                    {
                        var path = new List<int> { start };
                        var cur = v;
                        var back = new List<int>();
                        while (cur != start)
                        {
                            back.Add(cur);
                            cur = previous[cur];
                        }

                        back.Reverse();
                        path.AddRange(back);
                        path.Add(start);
                        return path;
                    }

                    if (seen.Add(w))
                    {
                        previous[w] = v;
                        queue.Enqueue(w);
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// The shortest cycle inside one strongly connected component: BFS from each member
        /// (smallest member first), keeping the first shortest path found. Null for a trivial
        /// component without a self-loop.
        /// </summary>
        public static IReadOnlyList<int>? ShortestCycleInComponent(IReadOnlyList<int> component, IReadOnlyList<IReadOnlyList<int>> adjacency, int maxStarts = 64)
        {
            var allowed = new HashSet<int>(component);
            IReadOnlyList<int>? best = null;
            foreach (var start in component.OrderBy(x => x).Take(System.Math.Max(1, maxStarts)))
            {
                var cycle = ShortestCycleThrough(start, adjacency, allowed);
                if (cycle != null && (best == null || cycle.Count < best.Count)) best = cycle;
                if (best != null && best.Count <= 2) break;
            }

            return best;
        }

        /// <summary>
        /// Longest-path layering after breaking cycles: DFS back edges (in node/adjacency order)
        /// are reversed. Returns the layer of every node (sources are layer 0) and the reversed edges.
        /// </summary>
        public static (int[] Layers, IReadOnlyList<(int From, int To)> ReversedEdges) LongestPathLayers(int nodeCount, IReadOnlyList<IReadOnlyList<int>> adjacency)
        {
            var state = new byte[nodeCount]; // 0 new, 1 on stack, 2 done
            var reversed = new List<(int, int)>();
            var reversedSet = new HashSet<(int, int)>();
            var order = new List<int>(nodeCount); // post-order
            var work = new Stack<(int Node, int Edge)>();
            for (var root = 0; root < nodeCount; root++)
            {
                if (state[root] != 0) continue;
                work.Push((root, 0));
                state[root] = 1;
                while (work.Count > 0)
                {
                    var (v, e) = work.Pop();
                    var edges = v < adjacency.Count ? adjacency[v] : Array.Empty<int>();
                    var descended = false;
                    while (e < edges.Count)
                    {
                        var w = edges[e++];
                        if (w < 0 || w >= nodeCount) continue;
                        if (w == v)
                        {
                            continue; // self-loops don't affect layering
                        }

                        if (state[w] == 1)
                        {
                            if (reversedSet.Add((v, w))) reversed.Add((v, w));
                            continue;
                        }

                        if (state[w] == 0)
                        {
                            work.Push((v, e));
                            state[w] = 1;
                            work.Push((w, 0));
                            descended = true;
                            break;
                        }
                    }

                    if (descended) continue;
                    state[v] = 2;
                    order.Add(v);
                }
            }

            // DAG edges: originals minus back edges (reversed), plus reversed back edges
            var dag = new List<int>[nodeCount];
            for (var i = 0; i < nodeCount; i++) dag[i] = new List<int>();
            for (var v = 0; v < nodeCount && v < adjacency.Count; v++)
            {
                foreach (var w in adjacency[v])
                {
                    if (w < 0 || w >= nodeCount || w == v) continue;
                    if (reversedSet.Contains((v, w))) dag[w].Add(v);
                    else dag[v].Add(w);
                }
            }

            // Topological order = reverse post-order of a DFS over the DAG
            var topo = TopologicalOrder(nodeCount, dag);
            var layers = new int[nodeCount];
            foreach (var v in topo)
            {
                foreach (var w in dag[v])
                {
                    if (layers[w] < layers[v] + 1) layers[w] = layers[v] + 1;
                }
            }

            return (layers, reversed);
        }

        private static List<int> TopologicalOrder(int nodeCount, IReadOnlyList<List<int>> dag)
        {
            var indegree = new int[nodeCount];
            foreach (var edges in dag)
            {
                foreach (var w in edges) indegree[w]++;
            }

            var ready = new SortedSet<int>();
            for (var i = 0; i < nodeCount; i++) if (indegree[i] == 0) ready.Add(i);
            var order = new List<int>(nodeCount);
            while (ready.Count > 0)
            {
                var v = ready.Min;
                ready.Remove(v);
                order.Add(v);
                foreach (var w in dag[v])
                {
                    if (--indegree[w] == 0) ready.Add(w);
                }
            }

            // Defensive: any leftovers (shouldn't happen after back-edge reversal) keep index order
            if (order.Count < nodeCount)
            {
                var placed = new HashSet<int>(order);
                for (var i = 0; i < nodeCount; i++) if (!placed.Contains(i)) order.Add(i);
            }

            return order;
        }

        /// <summary>Builds an adjacency list from edges over keys, mapping keys to ids in first-seen order.</summary>
        public static (IReadOnlyList<string> Keys, IReadOnlyList<IReadOnlyList<int>> Adjacency) BuildAdjacency(
            IEnumerable<string> nodes, IEnumerable<(string From, string To)> edges, StringComparer? comparer = null)
        {
            comparer ??= StringComparer.Ordinal;
            var ids = new Dictionary<string, int>(comparer);
            var keys = new List<string>();
            int Id(string k)
            {
                if (!ids.TryGetValue(k, out var id))
                {
                    id = keys.Count;
                    ids[k] = id;
                    keys.Add(k);
                }

                return id;
            }

            foreach (var n in nodes) Id(n);
            var adjacency = new List<List<int>>();
            foreach (var (from, to) in edges)
            {
                var a = Id(from);
                var b = Id(to);
                while (adjacency.Count < keys.Count) adjacency.Add(new List<int>());
                adjacency[a].Add(b);
            }

            while (adjacency.Count < keys.Count) adjacency.Add(new List<int>());
            return (keys, adjacency.Select(l => (IReadOnlyList<int>)l).ToList());
        }
    }
}
