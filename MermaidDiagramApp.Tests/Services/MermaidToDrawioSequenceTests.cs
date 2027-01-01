using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidToDrawioSequenceTests
{
    private const string Basic = "sequenceDiagram\n    participant A as Alice\n    actor B\n    A->>B: Hello\n    B-->>A: Hi\n";

    [Fact]
    public void Participants_BecomeLifelines()
    {
        var page = ExportPage(Basic);
        var alice = Cell(page, "A");
        Assert.Equal("umlLifeline", alice.Style.Get("shape"));
        Assert.Equal("lifelinePerimeter", alice.Style.Get("perimeter"));
        Assert.Equal("Alice", alice.Value);
        Assert.Equal("p-A", alice.Id);
        Assert.Equal("participant", alice.GetAttribute("mdd-kind"));
    }

    [Fact]
    public void Actors_GetTheActorParticipantStyle()
    {
        var bob = Cell(ExportPage(Basic), "B");
        Assert.Equal("umlActor", bob.Style.Get("participant"));
        Assert.Equal("actor", bob.GetAttribute("mdd-kind"));
    }

    [Fact]
    public void Lifelines_AreOrderedLeftToRight_WithoutOverlap()
    {
        var page = ExportPage("sequenceDiagram\n    A->>B: x\n    B->>C: y\n");
        var xs = new[] { "A", "B", "C" }.Select(id => Cell(page, id).Geometry!).ToList();
        Assert.True(xs[0].X + xs[0].Width < xs[1].X);
        Assert.True(xs[1].X + xs[1].Width < xs[2].X);
    }

    [Fact]
    public void ImplicitParticipants_AreCreated()
    {
        var page = ExportPage("sequenceDiagram\n    X->>Y: hi\n");
        Assert.Equal(2, CellsOfKind(page, "participant").Length);
    }

    [Theory]
    [InlineData("->>", "block", "1", false)]
    [InlineData("-->>", "block", "1", true)]
    [InlineData("->", "open", "0", false)]
    [InlineData("-->", "open", "0", true)]
    [InlineData("-x", "cross", "0", false)]
    [InlineData("--x", "cross", "0", true)]
    [InlineData("-)", "openAsync", "0", false)]
    [InlineData("--)", "openAsync", "0", true)]
    public void Arrows_MapToDrawioEnds(string arrow, string endArrow, string endFill, bool dashed)
    {
        var edge = ExportPage("sequenceDiagram\n    A" + arrow + "B: m\n").Edges.Single();
        Assert.Equal(endArrow, edge.Style.Get("endArrow"));
        Assert.Equal(endFill, edge.Style.Get("endFill"));
        Assert.Equal(dashed, edge.Style.IsTrue("dashed"));
    }

    [Fact]
    public void BidirectionalArrow_HasBothEnds()
    {
        var edge = ExportPage("sequenceDiagram\n    A<<->>B: m\n").Edges.Single();
        Assert.Equal("block", edge.Style.Get("startArrow"));
        Assert.Equal("block", edge.Style.Get("endArrow"));
    }

    [Fact]
    public void Messages_AreInOrder_OneRowApart()
    {
        var edges = ExportPage(Basic).Edges.ToList();
        Assert.Equal("m-0", edges[0].Id);
        Assert.Equal("m-1", edges[1].Id);
        var y0 = edges[0].Geometry!.SourcePoint!.Value.Y;
        var y1 = edges[1].Geometry!.SourcePoint!.Value.Y;
        Assert.Equal(40, y1 - y0);
        Assert.Equal("Hello", edges[0].Value);
        Assert.Equal("p-A", edges[0].SourceId);
        Assert.Equal("p-B", edges[0].TargetId);
    }

    [Fact]
    public void Messages_CarryOrderAttribute()
    {
        var edges = ExportPage(Basic).Edges.ToList();
        Assert.Equal("0", edges[0].GetAttribute("mdd-order"));
        Assert.Equal("message", edges[0].GetAttribute("mdd-kind"));
    }

    [Fact]
    public void SelfMessage_IsALoop()
    {
        var edge = ExportPage("sequenceDiagram\n    A->>A: think\n").Edges.Single();
        Assert.Equal(edge.SourceId, edge.TargetId);
        Assert.Equal(2, edge.Geometry!.Points.Count);
    }

    [Fact]
    public void Activations_FromPlusMinus_BecomeBars()
    {
        var page = ExportPage("sequenceDiagram\n    A->>+B: call\n    B-->>-A: return\n");
        var bar = CellsOfKind(page, "activation").Single();
        Assert.Equal("p-B", bar.ParentId);
        Assert.Equal(10, bar.Geometry!.Width);
        Assert.True(bar.Geometry.Height >= 20);
    }

    [Fact]
    public void Activations_FromActivateLines_BecomeBars()
    {
        var page = ExportPage("sequenceDiagram\n    A->>B: call\n    activate B\n    B->>A: x\n    deactivate B\n");
        Assert.Single(CellsOfKind(page, "activation"));
    }

    [Fact]
    public void UnclosedActivation_ExtendsToTheEnd()
    {
        Assert.Single(CellsOfKind(ExportPage("sequenceDiagram\n    A->>+B: call\n    A->>B: more\n"), "activation"));
    }

    [Fact]
    public void ActivationMarker_IsKeptOnTheMessage()
    {
        Assert.Equal("+", ExportPage("sequenceDiagram\n    A->>+B: call\n").Edges.Single().GetAttribute("mdd-activation"));
    }

    [Theory]
    [InlineData("Note over A: n", "over A")]
    [InlineData("Note over A,B: n", "over A,B")]
    [InlineData("Note left of A: n", "left of A")]
    [InlineData("Note right of B: n", "right of B")]
    public void Notes_BecomeNoteShapes(string line, string placement)
    {
        var page = ExportPage("sequenceDiagram\n    A->>B: m\n    " + line + "\n");
        var note = CellsOfKind(page, "note").Single();
        Assert.Equal("note", note.Style.Get("shape"));
        Assert.Equal("n", note.Value);
        Assert.Equal(placement, note.GetAttribute("mdd-placement"));
    }

    [Fact]
    public void NoteLeftOf_IsLeftOfTheLifelineCenter()
    {
        var page = ExportPage("sequenceDiagram\n    A->>B: m\n    Note left of B: n\n");
        var note = CellsOfKind(page, "note").Single().Geometry!;
        var b = Cell(page, "B").Geometry!;
        Assert.True(note.X + note.Width <= b.X + b.Width / 2);
    }

    [Theory]
    [InlineData("loop")]
    [InlineData("alt")]
    [InlineData("opt")]
    [InlineData("par")]
    [InlineData("critical")]
    [InlineData("break")]
    public void Blocks_BecomeFrames(string keyword)
    {
        var page = ExportPage("sequenceDiagram\n    " + keyword + " label\n        A->>B: m\n    end\n");
        var frame = CellsOfKind(page, "frame").Single();
        Assert.Equal("umlFrame", frame.Style.Get("shape"));
        Assert.Equal(keyword + " label", frame.Value);
        Assert.Equal(keyword, frame.GetAttribute("mdd-frame"));
    }

    [Fact]
    public void Frame_SpansItsMessages()
    {
        var page = ExportPage("sequenceDiagram\n    loop x\n        A->>B: m\n    end\n");
        var frame = CellsOfKind(page, "frame").Single().Geometry!;
        var y = page.Edges.Single().Geometry!.SourcePoint!.Value.Y;
        Assert.True(frame.Y < y && frame.Y + frame.Height > y);
    }

    [Fact]
    public void Else_BecomesADividerInsideTheFrame()
    {
        var page = ExportPage("sequenceDiagram\n    alt ok\n        A->>B: a\n    else bad\n        A->>B: b\n    end\n");
        var frame = CellsOfKind(page, "frame").Single();
        var divider = CellsOfKind(page, "frame-divider").Single();
        Assert.Equal(frame.Id, divider.ParentId);
        Assert.Equal("else bad", divider.Value);
        Assert.True(divider.Style.IsTrue("dashed"));
    }

    [Fact]
    public void Autonumber_PrefixesLabels()
    {
        var edges = ExportPage("sequenceDiagram\n    autonumber\n    A->>B: one\n    B->>A: two\n").Edges.ToList();
        Assert.Equal("1. one", edges[0].Value);
        Assert.Equal("2. two", edges[1].Value);
        Assert.Equal("2", edges[1].GetAttribute("mdd-autonumber"));
    }

    [Fact]
    public void Box_AndCreate_AreApproximated_WithWarnings()
    {
        var result = ExportOk("sequenceDiagram\n    box Aqua Group\n    participant A\n    end\n    create participant B\n    A->>B: hi\n");
        Assert.Contains(result.Warnings, w => w.Code == "W-SEQ-APPROX");
    }

    [Fact]
    public void Labels_AreEscaped()
    {
        Assert.Equal("a &lt;b&gt;", ExportPage("sequenceDiagram\n    A->>B: a <b>\n").Edges.Single().Value);
    }

    [Fact]
    public void Counts_And_Kind()
    {
        var result = ExportOk(Basic);
        Assert.Equal(2, result.Shapes);
        Assert.Equal(2, result.Connectors);
        Assert.Equal(DrawioDiagramKind.Sequence, result.Kind);
        Assert.Equal("sequence", DrawioRoundTripMetadata.Read(Page(result))!.Type);
    }

    [Fact]
    public void Lifelines_AreTallEnoughForAllRows()
    {
        var page = ExportPage("sequenceDiagram\n    A->>B: 1\n    A->>B: 2\n    A->>B: 3\n    A->>B: 4\n");
        var lifeline = Cell(page, "A").Geometry!;
        var lastY = page.Edges.Last().Geometry!.SourcePoint!.Value.Y;
        Assert.True(lifeline.Y + lifeline.Height > lastY);
    }

    [Fact]
    public void MessageExit_PointsAreOnTheLifelines()
    {
        var page = ExportPage(Basic);
        var edge = page.Edges.First();
        Assert.Equal("0.5", edge.Style.Get("exitX"));
        var exitY = edge.Style.GetNumber("exitY")!.Value;
        Assert.InRange(exitY, 0, 1);
    }
}
