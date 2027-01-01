using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidToDrawioStateTests
{
    private const string Machine = "stateDiagram-v2\n    [*] --> Still\n    Still --> Moving : push\n    Moving --> Still\n    Moving --> Crash\n    Crash --> [*]\n";

    [Fact]
    public void States_AreRoundedBoxes()
    {
        var still = Cell(ExportPage(Machine), "Still");
        Assert.Equal("1", still.Style.Get("rounded"));
        Assert.Equal("30", still.Style.Get("arcSize"));
        Assert.Equal("Still", still.Value);
        Assert.Equal("state", still.GetAttribute("mdd-kind"));
    }

    [Fact]
    public void Start_IsAFilledStartState()
    {
        var start = CellsOfKind(ExportPage(Machine), "start").Single();
        Assert.Equal("startState", start.Style.Get("shape"));
        Assert.Equal("#000000", start.Style.Get("fillColor"));
        Assert.Equal(30, start.Geometry!.Width);
        Assert.Equal(30, start.Geometry.Height);
        Assert.Equal(string.Empty, start.Value);
    }

    [Fact]
    public void End_IsAnEndState()
    {
        var end = CellsOfKind(ExportPage(Machine), "end").Single();
        Assert.Equal("endState", end.Style.Get("shape"));
    }

    [Fact]
    public void Transitions_AreOpenArrows_WithLabels()
    {
        var edges = ExportPage(Machine).Edges.ToList();
        Assert.Equal(5, edges.Count);
        Assert.All(edges, e => Assert.Equal("open", e.Style.Get("endArrow")));
        Assert.Equal("push", edges[1].Value);
        Assert.All(edges, e => Assert.Equal("transition", e.GetAttribute("mdd-kind")));
    }

    [Fact]
    public void Transitions_ConnectTheRightCells()
    {
        var page = ExportPage(Machine);
        var first = page.Edges.First();
        Assert.Equal("start", page.FindCell(first.SourceId)!.GetAttribute("mdd-kind"));
        Assert.Equal("n-Still", first.TargetId);
    }

    [Theory]
    [InlineData("choice", "rhombus", 40, 40)]
    [InlineData("fork", "line", 80, 10)]
    [InlineData("join", "line", 80, 10)]
    public void Pseudostates_MapToShapes(string keyword, string shape, double w, double h)
    {
        var page = ExportPage("stateDiagram-v2\n    state X <<" + keyword + ">>\n    A --> X\n");
        var cell = Cell(page, "X");
        Assert.Equal(keyword, cell.GetAttribute("mdd-kind"));
        Assert.Equal(shape, cell.Style.ShapeName);
        Assert.Equal(w, cell.Geometry!.Width);
        Assert.Equal(h, cell.Geometry.Height);
    }

    [Fact]
    public void Fork_HasThickStroke()
    {
        Assert.Equal("6", Cell(ExportPage("stateDiagram-v2\n    state F <<fork>>\n"), "F").Style.Get("strokeWidth"));
    }

    [Fact]
    public void Composite_IsAContainer_WithScopedStartEnd()
    {
        var page = ExportPage("stateDiagram-v2\n    [*] --> Outer\n    state Outer {\n        [*] --> Inner\n        Inner --> [*]\n    }\n");
        var outer = Cell(page, "Outer");
        Assert.Equal("composite", outer.GetAttribute("mdd-kind"));
        Assert.Equal("1", outer.Style.Get("container"));
        Assert.Equal(outer.Id, Cell(page, "Inner").ParentId);
        var starts = CellsOfKind(page, "start");
        Assert.Equal(2, starts.Length);
        Assert.Contains(starts, s => s.ParentId == outer.Id);
        Assert.Contains(starts, s => s.ParentId == "1");
    }

    [Fact]
    public void NestedComposites_Nest()
    {
        var page = ExportPage("stateDiagram-v2\n    state A {\n        state B {\n            C\n        }\n    }\n");
        Assert.Equal("n-A", Cell(page, "B").ParentId);
        Assert.Equal("n-B", Cell(page, "C").ParentId);
    }

    [Fact]
    public void Description_IsAddedToLabel()
    {
        var page = ExportPage("stateDiagram-v2\n    S : waiting for input\n");
        var cell = Cell(page, "S");
        Assert.Equal("S<br>waiting for input", cell.Value);
        Assert.Equal("waiting for input", cell.GetAttribute("mdd-desc"));
    }

    [Fact]
    public void AliasedState_ShowsDisplayName()
    {
        var cell = Cell(ExportPage("stateDiagram-v2\n    state \"Long display name\" as L\n"), "L");
        Assert.Equal("Long display name", cell.Value);
        Assert.Equal("Long display name", cell.GetAttribute("mdd-name"));
    }

    [Fact]
    public void Concurrency_AddsDividers_AndRegions()
    {
        var page = ExportPage("stateDiagram-v2\n    state P {\n        A --> B\n        --\n        C --> D\n    }\n");
        var divider = CellsOfKind(page, "concurrency").Single();
        Assert.Equal("n-P", divider.ParentId);
        Assert.True(divider.Style.IsTrue("dashed"));
        Assert.Equal("0", Cell(page, "A").GetAttribute("mdd-region"));
        Assert.Equal("1", Cell(page, "C").GetAttribute("mdd-region"));
    }

    [Fact]
    public void Notes_AreSkipped_WithWarning()
    {
        var result = ExportOk("stateDiagram-v2\n    A --> B\n    note right of A : hello\n");
        Assert.Contains(result.Warnings, w => w.Code == "W-NOTE-SKIPPED");
        Assert.DoesNotContain(Page(result).Vertices, v => v.Value.Contains("hello"));
    }

    [Fact]
    public void ClassDef_ColoursTheState()
    {
        var page = ExportPage("stateDiagram-v2\n    A --> B\n    classDef bad fill:#f00,color:white\n    class B bad\n");
        Assert.Equal("#ff0000", Cell(page, "B").Style.Get("fillColor"));
        Assert.Equal("bad", Cell(page, "B").GetAttribute("mdd-class"));
        Assert.Equal("bad fill:#f00,color:white", DrawioRoundTripMetadata.Read(page)!.ClassDefs);
    }

    [Fact]
    public void V1Header_IsSupported()
    {
        var page = ExportPage("stateDiagram\n    A --> B\n");
        Assert.Equal("stateDiagram", DrawioRoundTripMetadata.Read(page)!.Header);
        Assert.Equal(2, CellsOfKind(page, "state").Length);
    }

    [Fact]
    public void Counts_And_Kind()
    {
        var result = ExportOk(Machine);
        Assert.Equal(5, result.Shapes);
        Assert.Equal(5, result.Connectors);
        Assert.Equal(DrawioDiagramKind.State, result.Kind);
    }

    [Fact]
    public void States_DoNotOverlap()
    {
        var boxes = ExportPage(Machine).Vertices.Select(v => v.Geometry!.Bounds).ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
                Assert.False(boxes[i].Intersects(boxes[j]));
    }

    [Fact]
    public void Direction_IsPassedToLayout()
    {
        var page = ExportPage("stateDiagram-v2\n    direction LR\n    A --> B\n");
        Assert.True(Cell(page, "B").Geometry!.X > Cell(page, "A").Geometry!.X);
    }

    [Fact]
    public void Composite_ContainsItsChildren()
    {
        var page = ExportPage("stateDiagram-v2\n    state Outer {\n        A --> B\n    }\n");
        var outer = Cell(page, "Outer").Geometry!;
        foreach (var id in new[] { "A", "B" })
        {
            var child = Cell(page, id).Geometry!;
            Assert.True(child.X >= 0 && child.X + child.Width <= outer.Width + 0.01);
            Assert.True(child.Y >= 0 && child.Y + child.Height <= outer.Height + 0.01);
        }
    }

    [Fact]
    public void Metadata_TypeIsState()
    {
        Assert.Equal("state", DrawioRoundTripMetadata.Read(ExportPage(Machine))!.Type);
    }
    [Fact]
    public void TransitionIds_FollowOrdinals()
    {
        Assert.Equal(new[] { "e-0", "e-1", "e-2", "e-3", "e-4" }, ExportPage(Machine).Edges.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void StartAndEnd_HaveNoMermaidLabel_ButKeepIds()
    {
        var page = ExportPage(Machine);
        Assert.Equal("__start", CellsOfKind(page, "start").Single().GetAttribute("mdd-id"));
        Assert.Equal("__end", CellsOfKind(page, "end").Single().GetAttribute("mdd-id"));
    }

    [Fact]
    public void CompositeDirection_IsStored()
    {
        Assert.Equal("LR", Cell(ExportPage("stateDiagram-v2\n    state C {\n        direction LR\n        A --> B\n    }\n"), "C").GetAttribute("mdd-direction"));
    }

    [Fact]
    public void LabelEntities_AreEscaped()
    {
        Assert.Equal("a &amp; b", ExportPage("stateDiagram-v2\n    A --> B : a & b\n").Edges.Single().Value);
    }

    [Fact]
    public void StyleLine_AppliesToState()
    {
        Assert.Equal("#00ff00", Cell(ExportPage("stateDiagram-v2\n    A --> B\n    style A fill:#0f0\n"), "A").Style.Get("fillColor"));
    }
}
