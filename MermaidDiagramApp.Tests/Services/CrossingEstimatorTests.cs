using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class CrossingEstimatorTests
{
    private static List<(int, int)> Complete(int left, int right)
    {
        var edges = new List<(int, int)>();
        for (var a = 0; a < left; a++)
            for (var b = 0; b < right; b++) edges.Add((a, left + b));
        return edges;
    }

    [Theory]
    [InlineData(2, 2, 1)]
    [InlineData(3, 3, 9)]
    [InlineData(2, 3, 3)]
    [InlineData(1, 5, 0)]
    public void CompleteBipartite_TwoLayers_HasTheKnownCount(int left, int right, int expected)
    {
        // K(m,n) drawn on two layers always has C(m,2)·C(n,2) crossings
        Assert.Equal(expected, CrossingEstimator.Estimate(left + right, Complete(left, right)).Crossings);
    }

    [Fact]
    public void Chain_And_Tree_HaveNoCrossings()
    {
        Assert.Equal(0, CrossingEstimator.Estimate(5, new[] { (0, 1), (1, 2), (2, 3), (3, 4) }).Crossings);
        Assert.Equal(0, CrossingEstimator.Estimate(7, new[] { (0, 1), (0, 2), (1, 3), (1, 4), (2, 5), (2, 6) }).Crossings);
    }

    [Fact]
    public void BarycenterSweeps_UntangleAnAvoidableCrossing()
    {
        // 0→3, 1→2: source order would cross, barycenter ordering removes it
        Assert.Equal(0, CrossingEstimator.Estimate(4, new[] { (0, 3), (1, 2) }).Crossings);
    }

    [Fact]
    public void Cycles_And_SelfLoops_DoNotThrow()
    {
        var result = CrossingEstimator.Estimate(3, new[] { (0, 1), (1, 2), (2, 0), (1, 1) });
        Assert.True(result.Crossings >= 0);
    }

    [Fact]
    public void LongEdges_UseDummies_AndAttributeCrossingsToTheOriginalEdge()
    {
        var edges = Complete(3, 3);
        var result = CrossingEstimator.Estimate(6, edges);
        Assert.Equal(edges.Count, result.PerEdge.Count);
        Assert.Equal(2 * result.Crossings, result.PerEdge.Sum());
    }

    [Fact]
    public void IsDeterministic()
    {
        var rnd = new Random(7);
        var edges = Enumerable.Range(0, 80).Select(_ => (rnd.Next(30), rnd.Next(30))).ToList();
        var a = CrossingEstimator.Estimate(30, edges);
        var b = CrossingEstimator.Estimate(30, edges);
        Assert.Equal(a.Crossings, b.Crossings);
        Assert.Equal(a.PerEdge, b.PerEdge);
    }

    [Fact]
    public void Cap_LimitsTheEdgesConsidered()
    {
        var edges = Enumerable.Range(0, CrossingEstimator.MaxEdges + 10).Select(i => (i % 50, 50 + (i * 7) % 50)).ToList();
        var result = CrossingEstimator.Estimate(100, edges);
        Assert.True(result.Capped);
        Assert.Equal(edges.Count, result.PerEdge.Count);
        Assert.All(result.PerEdge.Skip(CrossingEstimator.MaxEdges), c => Assert.Equal(0, c));
    }

    [Fact]
    public void LayoutHint_CountsRealSegmentIntersections()
    {
        var layout = new LintLayoutHint(new Dictionary<string, LintRect>(), new[]
        {
            new LintEdgePolyline("A", "B", 0, new[] { (0.0, 0.0), (10.0, 10.0) }),
            new LintEdgePolyline("C", "D", 0, new[] { (0.0, 10.0), (10.0, 0.0) }),
            new LintEdgePolyline("E", "F", 0, new[] { (20.0, 0.0), (20.0, 10.0) }),
            // shares node A with the first edge: never counted
            new LintEdgePolyline("A", "G", 0, new[] { (0.0, 0.0), (10.0, 5.0), (0.0, 10.0) })
        });
        var result = CrossingEstimator.CountFromLayout(layout);
        Assert.True(result.FromLayout);
        // A→G's second segment crosses C→D once
        Assert.Equal(2, result.Crossings);
        Assert.Equal(1, result.PerEdge[0]);
        Assert.Equal(0, result.PerEdge[2]);
    }

    [Fact]
    public void SegmentsTouchingAtEndpoints_DoNotCount()
    {
        Assert.False(CrossingEstimator.SegmentsIntersect((0, 0), (5, 5), (5, 5), (10, 0)));
        Assert.True(CrossingEstimator.SegmentsIntersect((0, 0), (10, 10), (0, 10), (10, 0)));
        Assert.False(CrossingEstimator.SegmentsIntersect((0, 0), (10, 0), (0, 1), (10, 1)));
    }

    [Fact]
    public void FromContext_UsesTheLayoutWhenPresent()
    {
        var text = "flowchart TD\n  A --> B\n  C --> D";
        var block = MermaidElementLocator.EnumerateBlocks(text, false)[0];
        var layout = new LintLayoutHint(new Dictionary<string, LintRect>(), new[]
        {
            new LintEdgePolyline("A", "B", 0, new[] { (0.0, 0.0), (10.0, 10.0) }),
            new LintEdgePolyline("C", "D", 0, new[] { (0.0, 10.0), (10.0, 0.0) })
        });
        var ctx = LintContextBuilder.Build(block, MarkdownFenceScanner.SplitLines(text), LintEffectiveConfig.Default, layout)!;
        var result = CrossingEstimator.Estimate(ctx);
        Assert.True(result.FromLayout);
        Assert.Equal(1, result.Crossings);
        Assert.Equal(new[] { 1, 1 }, result.PerEdge);
    }
}
