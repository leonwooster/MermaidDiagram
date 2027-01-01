using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Models;

public class DrawioModelsTests
{
    [Fact]
    public void LayoutHint_ParsesFullShape()
    {
        const string json = @"{ ""type"": ""flowchart"", ""viewBox"": [0, 0, 400, 300],
            ""nodes"": [ { ""id"": ""A"", ""x"": 10, ""y"": 20, ""width"": 80, ""height"": 40 } ],
            ""clusters"": [ { ""id"": ""sub"", ""x"": 0, ""y"": 0, ""width"": 200, ""height"": 120 } ],
            ""edges"": [ { ""id"": ""e0"", ""from"": ""A"", ""to"": ""B"", ""ordinal"": 0, ""points"": [[1, 2], {""x"": 3, ""y"": 4}] } ] }";
        Assert.True(DrawioLayoutHint.TryParse(json, out var hint));
        Assert.Equal("flowchart", hint!.Type);
        Assert.Equal(new DrawioRect(0, 0, 400, 300), hint.ViewBox);
        Assert.Equal(new DrawioRect(10, 20, 80, 40), hint.FindNode("A")!.Rect);
        Assert.NotNull(hint.FindCluster("sub"));
        var edge = Assert.Single(hint.Edges);
        Assert.Equal(0, edge.Ordinal);
        Assert.Equal(new[] { new DrawioPoint(1, 2), new DrawioPoint(3, 4) }, edge.Points.ToArray());
        Assert.False(hint.IsEmpty);
    }

    [Theory]
    [InlineData("\"-0.5 -0.5 100 50\"")]
    [InlineData("\"-0.5,-0.5,100,50\"")]
    [InlineData("{\"x\": -0.5, \"y\": -0.5, \"width\": 100, \"height\": 50}")]
    public void LayoutHint_ViewBoxForms(string viewBox)
    {
        Assert.True(DrawioLayoutHint.TryParse("{\"viewBox\": " + viewBox + "}", out var hint));
        Assert.Equal(new DrawioRect(-0.5, -0.5, 100, 50), hint!.ViewBox);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{\"nodes\": [")]
    public void LayoutHint_Invalid_ReturnsFalse(string? json)
    {
        Assert.False(DrawioLayoutHint.TryParse(json, out var hint));
        Assert.Null(hint);
    }

    [Fact]
    public void LayoutHint_Oversized_ReturnsFalse()
    {
        Assert.False(DrawioLayoutHint.TryParse("{\"type\":\"" + new string('x', DrawioLayoutHint.MaxJsonChars) + "\"}", out _));
    }

    [Fact]
    public void LayoutHint_SkipsBadBoxes()
    {
        const string json = @"{ ""nodes"": [ { ""x"": 1, ""y"": 1, ""width"": 1, ""height"": 1 }, { ""id"": ""neg"", ""x"": 0, ""y"": 0, ""width"": -1, ""height"": 1 },
            { ""id"": ""str"", ""x"": ""5"", ""y"": ""6"", ""w"": 7, ""h"": 8 }, 42, { ""id"": ""missing"", ""x"": 0 } ] }";
        Assert.True(DrawioLayoutHint.TryParse(json, out var hint));
        var node = Assert.Single(hint!.Nodes);
        Assert.Equal(new DrawioLayoutBox("str", 5, 6, 7, 8), node);
        Assert.Null(hint.ViewBox);
    }

    [Fact]
    public void LayoutHint_EdgeWithoutIdentity_IsSkipped_PointsCapped()
    {
        var points = string.Join(",", Enumerable.Range(0, 100).Select(i => $"[{i},{i}]"));
        var json = "{\"edges\": [ {\"points\": [[0,0]]}, {\"from\": \"A\", \"points\": [" + points + "]} ] }";
        Assert.True(DrawioLayoutHint.TryParse(json, out var hint));
        var edge = Assert.Single(hint!.Edges);
        Assert.Equal(-1, edge.Ordinal);
        Assert.Equal(DrawioLayoutHint.MaxPointsPerEdge, edge.Points.Count);
        Assert.True(hint.IsEmpty);
    }

    [Fact]
    public void Rect_IntersectsAndHelpers()
    {
        var a = new DrawioRect(0, 0, 10, 10);
        Assert.True(a.Intersects(new DrawioRect(5, 5, 10, 10)));
        Assert.False(a.Intersects(new DrawioRect(10, 0, 10, 10)));
        Assert.Equal((5.0, 5.0, 10.0, 10.0), (a.CenterX, a.CenterY, a.Right, a.Bottom));
        Assert.Equal(new DrawioRect(1, 2, 10, 10), a.Offset(1, 2));
    }

    [Fact]
    public void Page_CreateEmpty_AndNavigation()
    {
        var page = DrawioPage.CreateEmpty("p", "Page");
        page.Cells.Add(new DrawioCell("g") { ParentId = "1", IsVertex = true });
        page.Cells.Add(new DrawioCell("c") { ParentId = "g", IsVertex = true });
        page.Cells.Add(new DrawioCell("e") { ParentId = "1", IsEdge = true, SourceId = "g", TargetId = "c" });
        Assert.Equal("0", page.RootCell!.Id);
        Assert.Equal("1", page.DefaultLayer!.Id);
        Assert.Equal(new[] { "c" }, page.ChildrenOf("g").Select(c => c.Id).ToArray());
        Assert.Equal(2, page.Vertices.Count());
        Assert.Single(page.Edges);
        Assert.Null(page.FindCell(null));
        Assert.Null(page.FindCell("zzz"));
    }

    [Fact]
    public void Cell_SetAttribute_WrapsAndRemoves()
    {
        var cell = new DrawioCell("x");
        Assert.False(cell.IsWrapped);
        cell.SetAttribute("mdd-id", "X");
        Assert.True(cell.IsWrapped);
        Assert.Equal("X", cell.GetAttribute("mdd-id"));
        cell.SetAttribute("mdd-id", null);
        Assert.Null(cell.GetAttribute("mdd-id"));
    }

    [Fact]
    public void Geometry_Clone_IsDeep()
    {
        var g = new DrawioGeometry { X = 1, Width = 2 };
        g.Points.Add(new DrawioPoint(1, 1));
        var copy = g.Clone();
        copy.Points.Add(new DrawioPoint(2, 2));
        copy.X = 9;
        Assert.Single(g.Points);
        Assert.Equal(1, g.X);
        Assert.Equal(new DrawioRect(1, 0, 2, 0), g.Bounds);
    }

    [Fact]
    public void Results_FailFactories()
    {
        var export = DrawioExportResult.Fail("nope");
        Assert.False(export.Success);
        Assert.Equal("nope", export.Error);
        Assert.Empty(export.Warnings);
        var import = DrawioImportResult.Fail("bad", 3, new[] { "a", "b", "c" });
        Assert.Equal(3, import.PageCount);
        Assert.Equal("bad", import.Error);
        Assert.Equal("msg", new DrawioWarning("W-X", "msg").ToString());
        Assert.Equal("1", new DrawioRoundTripInfo().Version);
        Assert.Equal("drawio", new DrawioExportOptions().Format);
    }
}
