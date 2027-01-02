using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 engine graph helpers: iterative Tarjan (no stack overflow), weak components, shortest cycles, layering.</summary>
public class GraphAlgorithmsTests
{
    private static IReadOnlyList<IReadOnlyList<int>> Adj(int n, params (int From, int To)[] edges)
    {
        var lists = Enumerable.Range(0, n).Select(_ => new List<int>()).ToList();
        foreach (var (a, b) in edges) lists[a].Add(b);
        return lists.Select(l => (IReadOnlyList<int>)l).ToList();
    }

    [Fact]
    public void Scc_TwoCyclesAndASingleton()
    {
        var sccs = GraphAlgorithms.StronglyConnectedComponents(5, Adj(5, (0, 1), (1, 0), (1, 2), (2, 3), (3, 4), (4, 2)));
        Assert.Equal(new[] { new[] { 0, 1 }, new[] { 2, 3, 4 } }, sccs.Select(c => c.ToArray()));
    }

    [Fact]
    public void Scc_DagGivesSingletons()
    {
        var sccs = GraphAlgorithms.StronglyConnectedComponents(3, Adj(3, (0, 1), (1, 2), (0, 2)));
        Assert.Equal(3, sccs.Count);
        Assert.All(sccs, c => Assert.Single(c));
    }

    [Fact]
    public void Scc_20kChain_NoStackOverflow()
    {
        const int n = 20_000;
        var edges = Enumerable.Range(0, n - 1).Select(i => (i, i + 1)).ToArray();
        Assert.Equal(n, GraphAlgorithms.StronglyConnectedComponents(n, Adj(n, edges)).Count);

        var cyclic = edges.Append((n - 1, 0)).ToArray();
        var single = Assert.Single(GraphAlgorithms.StronglyConnectedComponents(n, Adj(n, cyclic)));
        Assert.Equal(n, single.Count);
    }

    [Fact]
    public void WeakComponents_IgnoresDirection()
    {
        var weak = GraphAlgorithms.WeakComponents(6, Adj(6, (1, 0), (2, 1), (4, 3)));
        Assert.Equal(new[] { new[] { 0, 1, 2 }, new[] { 3, 4 }, new[] { 5 } }, weak.Select(c => c.ToArray()));
    }

    [Fact]
    public void ShortestCycleThrough_PrefersTheShortest()
    {
        var adj = Adj(4, (0, 1), (1, 2), (2, 0), (0, 3), (3, 0));
        Assert.Equal(new[] { 0, 3, 0 }, GraphAlgorithms.ShortestCycleThrough(0, adj));
    }

    [Fact]
    public void ShortestCycleThrough_SelfLoopAndNone()
    {
        Assert.Equal(new[] { 0, 0 }, GraphAlgorithms.ShortestCycleThrough(0, Adj(1, (0, 0))));
        Assert.Null(GraphAlgorithms.ShortestCycleThrough(0, Adj(2, (0, 1))));
        Assert.Null(GraphAlgorithms.ShortestCycleThrough(5, Adj(2)));
    }

    [Fact]
    public void ShortestCycleInComponent_RespectsTheComponent()
    {
        var adj = Adj(4, (0, 1), (1, 2), (2, 0), (2, 3));
        Assert.Equal(new[] { 0, 1, 2, 0 }, GraphAlgorithms.ShortestCycleInComponent(new[] { 0, 1, 2 }, adj));
        Assert.Null(GraphAlgorithms.ShortestCycleInComponent(new[] { 3 }, adj));
    }

    [Fact]
    public void LongestPathLayers_ChainAndCycle()
    {
        var (layers, reversed) = GraphAlgorithms.LongestPathLayers(4, Adj(4, (0, 1), (1, 2), (0, 2), (2, 3)));
        Assert.Equal(new[] { 0, 1, 2, 3 }, layers);
        Assert.Empty(reversed);

        var (cycleLayers, cycleReversed) = GraphAlgorithms.LongestPathLayers(3, Adj(3, (0, 1), (1, 2), (2, 0)));
        Assert.Equal(new[] { (2, 0) }, cycleReversed);
        Assert.Equal(new[] { 0, 1, 2 }, cycleLayers);
    }

    [Fact]
    public void BuildAdjacency_MapsKeysInFirstSeenOrder()
    {
        var (keys, adj) = GraphAlgorithms.BuildAdjacency(new[] { "A" }, new[] { ("B", "C"), ("A", "B") });
        Assert.Equal(new[] { "A", "B", "C" }, keys);
        Assert.Equal(new[] { 1 }, adj[0]);
        Assert.Equal(new[] { 2 }, adj[1]);
        Assert.Empty(adj[2]);
    }

    private static bool Reaches(IReadOnlyList<IReadOnlyList<int>> adj, int from, int to)
    {
        var seen = new HashSet<int> { from };
        var queue = new Queue<int>(new[] { from });
        while (queue.Count > 0)
        {
            var v = queue.Dequeue();
            if (v == to) return true;
            foreach (var w in adj[v]) if (seen.Add(w)) queue.Enqueue(w);
        }
        return false;
    }

    [Property(MaxTest = 200)]
    public bool Scc_IsAPartitionOfMutuallyReachableNodes(byte size, int[] raw)
    {
        var n = size % 12 + 1;
        var edges = (raw ?? Array.Empty<int>()).Take(40).Select(x => (System.Math.Abs(x % n), System.Math.Abs((x / 7) % n))).ToArray();
        var adj = Adj(n, edges);
        var sccs = GraphAlgorithms.StronglyConnectedComponents(n, adj);

        var all = sccs.SelectMany(c => c).OrderBy(x => x).ToList();
        if (!all.SequenceEqual(Enumerable.Range(0, n))) return false;
        var component = new int[n];
        for (var c = 0; c < sccs.Count; c++) foreach (var v in sccs[c]) component[v] = c;
        for (var a = 0; a < n; a++)
        {
            for (var b = 0; b < n; b++)
            {
                var mutual = Reaches(adj, a, b) && Reaches(adj, b, a);
                if (mutual != (component[a] == component[b])) return false;
            }
        }
        return true;
    }
}
