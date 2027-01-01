using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioRoundTripMetadataTests
{
    private const string Source = "flowchart TD\n    A[\"Start\"] --> B{Ok?}\n    B -->|yes| C";

    private static DrawioPage SamplePage()
    {
        var page = DrawioPage.CreateEmpty("p", "Page");
        page.Cells.Add(Vertex("n-A", "Start", "rounded=0;whiteSpace=wrap;html=1;", 40, 40));
        page.Cells.Add(Vertex("n-B", "Ok?", "rhombus;whiteSpace=wrap;html=1;", 40, 160));
        page.Cells.Add(Vertex("n-C", "C", "rounded=0;whiteSpace=wrap;html=1;", 40, 280));
        page.Cells.Add(new DrawioCell("e-0") { ParentId = "1", IsEdge = true, SourceId = "n-A", TargetId = "n-B", Style = DrawioStyle.Parse("endArrow=classic;html=1;") });
        page.Cells.Add(new DrawioCell("e-1") { ParentId = "1", IsEdge = true, SourceId = "n-B", TargetId = "n-C", Value = "yes", Style = DrawioStyle.Parse("endArrow=classic;html=1;") });
        return page;
    }

    private static DrawioCell Vertex(string id, string label, string style, double x, double y)
    {
        var cell = new DrawioCell(id)
        {
            ParentId = "1", IsVertex = true, Value = label, Style = DrawioStyle.Parse(style),
            Geometry = new DrawioGeometry { X = x, Y = y, Width = 120, Height = 60 }
        };
        cell.SetAttribute(DrawioRoundTripMetadata.IdAttribute, id.Substring(2));
        cell.SetAttribute(DrawioRoundTripMetadata.KindAttribute, "node");
        return cell;
    }

    private static DrawioPage Reread(DrawioPage page)
    {
        var result = DrawioXmlReader.Read(DrawioXmlWriter.Write(page));
        Assert.True(result.Success, result.Detail);
        return result.Document!.Pages[0];
    }

    [Fact]
    public void Fingerprint_IsStableHex()
    {
        var fp = DrawioRoundTripMetadata.Fingerprint(SamplePage());
        Assert.Matches("^[0-9a-f]{64}$", fp);
        Assert.Equal(fp, DrawioRoundTripMetadata.Fingerprint(SamplePage()));
    }

    [Fact]
    public void Fingerprint_IgnoresGeometry()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("n-A")!.Geometry = new DrawioGeometry { X = 500, Y = 900, Width = 300, Height = 10 };
        page.FindCell("e-0")!.Geometry = new DrawioGeometry { Relative = true };
        page.FindCell("e-0")!.Geometry!.Points.Add(new DrawioPoint(1, 2));
        Assert.Equal(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_IgnoresPositionStyleKeys_AndStyleOrder()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("e-0")!.Style.Set("exitX", "1").Set("exitY", "0.5").Set("entryX", "0").Set("entryDx", "0");
        page.FindCell("n-A")!.Style = DrawioStyle.Parse("html=1;whiteSpace=wrap;rounded=0;");
        Assert.Equal(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_IgnoresCellOrder_AndWrapperAttributes()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.Cells.Reverse();
        page.FindCell("n-A")!.SetAttribute("tooltip", "added in draw.io");
        Assert.Equal(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_IgnoresEquivalentHtmlLabelMarkup()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("n-A")!.Value = "<span>Start</span>";
        Assert.Equal(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_ChangesOnLabelEdit()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("n-A")!.Value = "Begin";
        Assert.NotEqual(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_ChangesOnStyleEdit()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("n-B")!.Style.Set("fillColor", "#dae8fc");
        Assert.NotEqual(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_ChangesOnShapeFlip()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("n-A")!.Style.Set("flipH", "1");
        Assert.NotEqual(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_ChangesOnEdgeReconnect()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("e-1")!.TargetId = "n-A";
        Assert.NotEqual(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_ChangesOnAddedOrRemovedCell()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.Cells.Add(Vertex("n-D", "New", "rounded=0;", 0, 0));
        var added = DrawioRoundTripMetadata.Fingerprint(page);
        Assert.NotEqual(before, added);
        page.Cells.RemoveAll(c => c.Id is "n-D" or "e-1");
        Assert.NotEqual(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_ChangesOnReparent()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        page.FindCell("n-C")!.ParentId = "n-B";
        Assert.NotEqual(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Fingerprint_FieldBoundariesCannotBeForged()
    {
        var a = DrawioPage.CreateEmpty("p", "P");
        a.Cells.Add(new DrawioCell("x") { ParentId = "1", IsVertex = true, Value = "ab" });
        var b = DrawioPage.CreateEmpty("p", "P");
        b.Cells.Add(new DrawioCell("x") { ParentId = "1", IsVertex = true, Value = "a", Style = DrawioStyle.Parse("b") });
        Assert.NotEqual(DrawioRoundTripMetadata.Fingerprint(a), DrawioRoundTripMetadata.Fingerprint(b));
    }

    [Fact]
    public void Fingerprint_ExcludesRootMetadata()
    {
        var page = SamplePage();
        var before = DrawioRoundTripMetadata.Fingerprint(page);
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Type = "flowchart", Source = Source });
        Assert.Equal(before, DrawioRoundTripMetadata.Fingerprint(page));
    }

    [Fact]
    public void Apply_WritesRootAttributes_AndReadReturnsThem()
    {
        var page = SamplePage();
        var fp = DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo
        {
            Type = "flowchart", Source = Source, Header = "flowchart TD", ClassDefs = "s1 fill:#f9f"
        });
        var root = page.RootCell!;
        Assert.True(root.IsWrapped);
        Assert.Equal("1", root.GetAttribute("mdd-version"));
        Assert.Equal(fp, root.GetAttribute("mdd-fingerprint"));
        var info = DrawioRoundTripMetadata.Read(page)!;
        Assert.Equal("flowchart", info.Type);
        Assert.Equal(Source, info.Source);
        Assert.Equal("flowchart TD", info.Header);
        Assert.Equal("s1 fill:#f9f", info.ClassDefs);
    }

    [Fact]
    public void Apply_CreatesRootWhenMissing()
    {
        var page = new DrawioPage("p", "P");
        page.Cells.Add(new DrawioCell("v") { ParentId = "0", IsVertex = true });
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Type = "flowchart", Source = "flowchart TD" });
        Assert.Equal("0", page.Cells[0].Id);
        Assert.NotNull(DrawioRoundTripMetadata.Read(page));
    }

    [Fact]
    public void Apply_OversizedSource_IsOmitted()
    {
        var page = SamplePage();
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Type = "flowchart", Source = new string('x', DrawioRoundTripMetadata.MaxSourceChars + 1) });
        Assert.Null(page.RootCell!.GetAttribute("mdd-source"));
        Assert.Null(DrawioRoundTripMetadata.TryGetUnchangedSource(page));
    }

    [Fact]
    public void Read_WithoutMetadata_ReturnsNull()
    {
        Assert.Null(DrawioRoundTripMetadata.Read(SamplePage()));
    }

    [Fact]
    public void AttributeEscaping_SourceSurvivesWriteAndRead_ByteForByte()
    {
        const string tricky = "flowchart LR\n\tA[\"<b>&amp; 'quotes' \\\"x\\\"\"] --> B\r\n    %% comment with ]]> and &#xa;\n    B --> C[日本 🎉]";
        var page = SamplePage();
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Type = "flowchart", Source = tricky });
        var reread = Reread(page);
        Assert.Equal(tricky, DrawioRoundTripMetadata.Read(reread)!.Source);
        Assert.Equal(tricky, DrawioRoundTripMetadata.TryGetUnchangedSource(reread));
    }

    [Fact]
    public void TryGetUnchangedSource_AfterMove_ReturnsSource()
    {
        var page = SamplePage();
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Type = "flowchart", Source = Source });
        var reread = Reread(page);
        reread.FindCell("n-B")!.Geometry!.X = 777;
        reread.FindCell("n-B")!.Geometry!.Width = 10;
        Assert.True(DrawioRoundTripMetadata.IsUnchanged(reread));
        Assert.Equal(Source, DrawioRoundTripMetadata.TryGetUnchangedSource(reread));
    }

    [Fact]
    public void TryGetUnchangedSource_AfterLabelEdit_ReturnsNull()
    {
        var page = SamplePage();
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Type = "flowchart", Source = Source });
        var reread = Reread(page);
        reread.FindCell("n-C")!.Value = "Changed";
        Assert.Null(DrawioRoundTripMetadata.TryGetUnchangedSource(reread));
        Assert.False(DrawioRoundTripMetadata.IsUnchanged(reread));
    }

    [Fact]
    public void TryGetUnchangedSource_UnknownVersion_ReturnsNull()
    {
        var page = SamplePage();
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Version = "2", Type = "flowchart", Source = Source });
        Assert.Null(DrawioRoundTripMetadata.TryGetUnchangedSource(page));
    }

    [Fact]
    public void TryGetUnchangedSource_TamperedFingerprint_ReturnsNull()
    {
        var page = SamplePage();
        DrawioRoundTripMetadata.Apply(page, new DrawioRoundTripInfo { Type = "flowchart", Source = Source });
        page.RootCell!.SetAttribute("mdd-fingerprint", new string('0', 64));
        Assert.Null(DrawioRoundTripMetadata.TryGetUnchangedSource(page));
    }

    [Fact]
    public void ClassDefs_EncodeDecode_RoundTrip()
    {
        var defs = new List<KeyValuePair<string, string>>
        {
            new("s1", "fill:#dae8fc,stroke:#6c8ebf,color:#333"),
            new("important", "stroke-width:4px"),
            new("bad name", "x"),
            new("nl", "a\nb")
        };
        var encoded = DrawioRoundTripMetadata.EncodeClassDefs(defs);
        Assert.Equal("s1 fill:#dae8fc,stroke:#6c8ebf,color:#333\nimportant stroke-width:4px", encoded);
        var decoded = DrawioRoundTripMetadata.DecodeClassDefs(encoded);
        Assert.Equal(defs.Take(2), decoded);
    }

    [Fact]
    public void ClassDefs_Decode_LaterDuplicatesWin_AndBlankIsEmpty()
    {
        Assert.Empty(DrawioRoundTripMetadata.DecodeClassDefs(null));
        var decoded = DrawioRoundTripMetadata.DecodeClassDefs("a x:1\r\n\nb\na y:2");
        Assert.Equal(new[] { new KeyValuePair<string, string>("a", "y:2"), new KeyValuePair<string, string>("b", "") }, decoded);
    }

    [Fact]
    public void ShortHash_IsEightHexDigits_AndDeterministic()
    {
        Assert.Matches("^[0-9a-f]{8}$", DrawioRoundTripMetadata.ShortHash("flowchart TD"));
        Assert.Equal(DrawioRoundTripMetadata.ShortHash("x"), DrawioRoundTripMetadata.ShortHash("x"));
        Assert.NotEqual(DrawioRoundTripMetadata.ShortHash("x"), DrawioRoundTripMetadata.ShortHash("y"));
    }
}
