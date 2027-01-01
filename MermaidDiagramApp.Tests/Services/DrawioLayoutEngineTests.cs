using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioLayoutEngineTests
{
    private static DrawioLayoutNode N(string id, double w = 80, double h = 40, string? parent = null, bool container = false) => new(id, w, h, parent, container);

    private static DrawioLayoutLink L(string from, string to) => new(from, to);

    private static DrawioLayoutResult Chain(string direction) =>
        DrawioLayoutEngine.Layout(new[] { N("A"), N("B"), N("C") }, new[] { L("A", "B"), L("B", "C") }, new DrawioLayoutOptions { Direction = direction });

    private static void AssertNoOverlaps(DrawioLayoutResult result, IEnumerable<string> ids)
    {
        var list = ids.ToList();
        for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count; j++)
                Assert.False(result.Absolute[list[i]].Intersects(result.Absolute[list[j]]), $"{list[i]} overlaps {list[j]}");
    }

    [Fact]
    public void Ranks_FollowLongestPath()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("A"), N("B"), N("C"), N("D") },
            new[] { L("A", "B"), L("B", "C"), L("A", "C"), L("A", "D") });
        Assert.Equal(0, result.Ranks["A"]);
        Assert.Equal(1, result.Ranks["B"]);
        Assert.Equal(2, result.Ranks["C"]);
        Assert.Equal(1, result.Ranks["D"]);
    }

    [Fact]
    public void TopToBottom_RanksGoDown_WithRankSpacing()
    {
        var r = Chain("TB");
        Assert.Equal(40, r.Absolute["A"].Y);
        Assert.Equal(40 + 40 + 80, r.Absolute["B"].Y);
        Assert.Equal(r.Absolute["A"].X, r.Absolute["C"].X);
    }

    [Fact]
    public void TD_IsTreatedAsTB()
    {
        Assert.Equal(Chain("TB").Absolute["C"], Chain("TD").Absolute["C"]);
    }

    [Fact]
    public void BottomToTop_IsMirrored()
    {
        var r = Chain("BT");
        Assert.True(r.Absolute["A"].Y > r.Absolute["B"].Y);
        Assert.True(r.Absolute["B"].Y > r.Absolute["C"].Y);
        Assert.Equal(40, r.Absolute["C"].Y);
    }

    [Fact]
    public void LeftToRight_RanksGoRight()
    {
        var r = Chain("LR");
        Assert.Equal(40, r.Absolute["A"].X);
        Assert.Equal(40 + 80 + 80, r.Absolute["B"].X);
        Assert.Equal(r.Absolute["A"].Y, r.Absolute["B"].Y);
    }

    [Fact]
    public void RightToLeft_IsMirrored()
    {
        var r = Chain("RL");
        Assert.True(r.Absolute["A"].X > r.Absolute["B"].X);
        Assert.Equal(40, r.Absolute["C"].X);
    }

    [Theory]
    [InlineData("td", "TB")]
    [InlineData(" LR ", "LR")]
    [InlineData("bt", "BT")]
    [InlineData("RL", "RL")]
    [InlineData("diagonal", "TB")]
    [InlineData(null, "TB")]
    public void NormalizeDirection(string? input, string expected)
    {
        Assert.Equal(expected, DrawioLayoutEngine.NormalizeDirection(input));
    }

    [Fact]
    public void Cycle_IsBrokenByReversingABackEdge()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("A"), N("B"), N("C") }, new[] { L("A", "B"), L("B", "C"), L("C", "A") });
        Assert.Equal(new[] { 0, 1, 2 }, new[] { result.Ranks["A"], result.Ranks["B"], result.Ranks["C"] });
        var reversed = Assert.Single(result.ReversedLinks);
        Assert.Equal(("C", "A"), (reversed.From, reversed.To));
    }

    [Fact]
    public void TwoNodeCycle_AndSelfLoop_DoNotHang()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("A"), N("B") }, new[] { L("A", "B"), L("B", "A"), L("A", "A") });
        Assert.NotEqual(result.Ranks["A"], result.Ranks["B"]);
    }

    [Fact]
    public void SiblingsInOneRank_AreSpacedByNodeSpacing()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("R"), N("X"), N("Y") }, new[] { L("R", "X"), L("R", "Y") });
        Assert.Equal(result.Absolute["X"].Y, result.Absolute["Y"].Y);
        Assert.Equal(40, result.Absolute["Y"].X - result.Absolute["X"].Right);
    }

    [Fact]
    public void Layers_AreCentredOnTheWidestLayer()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("R"), N("X"), N("Y") }, new[] { L("R", "X"), L("R", "Y") });
        var row = result.Absolute["X"].X + (result.Absolute["Y"].Right - result.Absolute["X"].X) / 2;
        Assert.Equal(row, result.Absolute["R"].CenterX, 3);
    }

    [Fact]
    public void Barycentre_ReducesCrossings()
    {
        // A→D, B→C written in an order that crosses without reordering.
        var result = DrawioLayoutEngine.Layout(new[] { N("A"), N("B"), N("C"), N("D") }, new[] { L("A", "D"), L("B", "C") });
        Assert.True(result.Absolute["D"].X < result.Absolute["C"].X);
    }

    [Fact]
    public void DifferentSizes_AreCentredInTheirRank()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("Big", 200, 100), N("Small", 80, 40) }, Array.Empty<DrawioLayoutLink>());
        Assert.Equal(result.Absolute["Big"].CenterY, result.Absolute["Small"].CenterY, 3);
    }

    [Fact]
    public void NoOverlaps_InAMediumGraph()
    {
        var nodes = Enumerable.Range(0, 30).Select(i => N("n" + i, 60 + i % 5 * 20, 40 + i % 3 * 10)).ToList();
        var links = Enumerable.Range(1, 29).Select(i => L("n" + (i / 3), "n" + i)).Concat(new[] { L("n29", "n0"), L("n5", "n17") }).ToList();
        var result = DrawioLayoutEngine.Layout(nodes, links);
        AssertNoOverlaps(result, nodes.Select(n => n.Id));
    }

    [Fact]
    public void Container_IsSizedToChildren_PlusHeaderAndPadding()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("G", container: true), N("A", parent: "G"), N("B", parent: "G") }, new[] { L("A", "B") });
        var g = result.Absolute["G"];
        Assert.Equal(80 + 2 * 16, g.Width);
        Assert.Equal(40 + 80 + 40 + 2 * 16 + 24, g.Height);
        Assert.Equal(new DrawioRect(16, 24 + 16, 80, 40), result.Relative["A"]);
        Assert.Equal(g.X + 16, result.Absolute["A"].X);
    }

    [Fact]
    public void NestedContainers_AreRecursive_AndContainChildren()
    {
        var result = DrawioLayoutEngine.Layout(new[]
        {
            N("Outer", container: true), N("Inner", parent: "Outer", container: true), N("A", parent: "Inner"), N("B", parent: "Outer"), N("C")
        }, new[] { L("A", "B"), L("B", "C") });
        bool Inside(DrawioRect inner, DrawioRect outer) => inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;
        Assert.True(Inside(result.Absolute["A"], result.Absolute["Inner"]));
        Assert.True(Inside(result.Absolute["Inner"], result.Absolute["Outer"]));
        Assert.True(Inside(result.Absolute["B"], result.Absolute["Outer"]));
        Assert.False(result.Absolute["C"].Intersects(result.Absolute["Outer"]));
        AssertNoOverlaps(result, new[] { "Inner", "B" });
    }

    [Fact]
    public void LinksAcrossContainers_RankTheContainers()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("G1", container: true), N("A", parent: "G1"), N("G2", container: true), N("B", parent: "G2") }, new[] { L("A", "B") });
        Assert.True(result.Absolute["G2"].Y >= result.Absolute["G1"].Bottom);
    }

    [Fact]
    public void EmptyContainer_GetsDefaultSize()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("G", 10, 10, container: true) }, Array.Empty<DrawioLayoutLink>());
        Assert.Equal(new DrawioRect(40, 40, 120, 60), result.Absolute["G"]);
    }

    [Fact]
    public void Container_RespectsLargerRequestedSize()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("G", 500, 300, container: true), N("A", parent: "G") }, Array.Empty<DrawioLayoutLink>());
        Assert.Equal(500, result.Absolute["G"].Width);
        Assert.Equal(300, result.Absolute["G"].Height);
    }

    [Fact]
    public void IsDeterministic()
    {
        var nodes = Enumerable.Range(0, 20).Select(i => N("n" + i)).ToList();
        var links = Enumerable.Range(0, 19).Select(i => L("n" + i, "n" + (i * 7 % 20))).ToList();
        var a = DrawioLayoutEngine.Layout(nodes, links);
        var b = DrawioLayoutEngine.Layout(nodes, links);
        Assert.Equal(a.Absolute.OrderBy(p => p.Key).ToList(), b.Absolute.OrderBy(p => p.Key).ToList());
    }

    [Fact]
    public void TopLevelRelative_EqualsAbsolute()
    {
        var r = Chain("TB");
        Assert.Equal(r.Absolute["B"], r.Relative["B"]);
    }

    [Fact]
    public void Bounds_CoverAllTopLevelBoxes()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("R"), N("X", 200), N("Y") }, new[] { L("R", "X"), L("R", "Y") });
        foreach (var box in result.Absolute.Values)
        {
            Assert.True(box.X >= result.Bounds.X && box.Right <= result.Bounds.Right + 0.001);
            Assert.True(box.Y >= result.Bounds.Y && box.Bottom <= result.Bounds.Bottom + 0.001);
        }
    }

    [Fact]
    public void MalformedInput_IsTolerated()
    {
        var result = DrawioLayoutEngine.Layout(new[]
        {
            N("A"), N("A", 999), N("B", parent: "missing"), N("C", parent: "A"), N("D", double.NaN, -5),
            N("E", parent: "F", container: true), N("F", parent: "E", container: true)
        }, new[] { L("A", "ghost"), L("B", "C") });
        Assert.Equal(80, result.Absolute["A"].Width);
        // Unknown and non-container parents put the node at the top level (relative == absolute).
        Assert.Equal(result.Absolute["B"], result.Relative["B"]);
        Assert.Equal(result.Absolute["C"], result.Relative["C"]);
        Assert.Equal(1, result.Absolute["D"].Width);
        Assert.True(result.Absolute.ContainsKey("E") && result.Absolute.ContainsKey("F"));
    }

    [Fact]
    public void Empty_GivesEmptyBoundsAtMargin()
    {
        var result = DrawioLayoutEngine.Layout(Array.Empty<DrawioLayoutNode>(), Array.Empty<DrawioLayoutLink>());
        Assert.Empty(result.Absolute);
        Assert.Equal(new DrawioRect(40, 40, 0, 0), result.Bounds);
    }

    [Fact]
    public void CustomSpacing_IsApplied()
    {
        var result = DrawioLayoutEngine.Layout(new[] { N("A"), N("B") }, new[] { L("A", "B") },
            new DrawioLayoutOptions { RankSpacing = 10, Margin = 0 });
        Assert.Equal(0, result.Absolute["A"].Y);
        Assert.Equal(50, result.Absolute["B"].Y);
    }

    [Fact]
    public void LargeGraph_CompletesQuickly()
    {
        var nodes = Enumerable.Range(0, 2000).Select(i => N("n" + i)).ToList();
        var links = Enumerable.Range(1, 1999).Select(i => L("n" + ((i - 1) / 2), "n" + i)).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = DrawioLayoutEngine.Layout(nodes, links);
        Assert.Equal(2000, result.Absolute.Count);
        Assert.True(watch.ElapsedMilliseconds < 10_000, watch.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public void LayoutColumns_PlacesLeftToRight()
    {
        var result = DrawioLayoutEngine.LayoutColumns(new[] { N("Alice", 100), N("Bob", 60), N("Alice", 5) });
        Assert.Equal(new DrawioRect(40, 40, 100, 40), result.Absolute["Alice"]);
        Assert.Equal(new DrawioRect(180, 40, 60, 40), result.Absolute["Bob"]);
        Assert.Equal(new DrawioRect(40, 40, 200, 40), result.Bounds);
    }

    [Theory]
    [InlineData("A", false, 80, 40)]
    [InlineData("A much longer label here", false, 216, 40)]
    [InlineData("one\ntwo\nthree", false, 80, 80)]
    [InlineData("Decision?", true, 96, 96)]
    [InlineData(null, false, 80, 40)]
    public void SizeForLabel_FollowsSpecFormula(string? label, bool square, double w, double h)
    {
        Assert.Equal((w, h), DrawioLayoutEngine.SizeForLabel(label, square));
    }
}
