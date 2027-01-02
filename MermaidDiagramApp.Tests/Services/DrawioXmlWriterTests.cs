using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioXmlWriterTests
{
    private static DrawioPage Sample()
    {
        var page = DrawioPage.CreateEmpty("mdd-12345678", "flowchart");
        var a = new DrawioCell("n-A")
        {
            ParentId = "1", IsVertex = true, Value = "A & <B>", Style = DrawioStyle.Parse("rounded=0;whiteSpace=wrap;html=1;"),
            Geometry = new DrawioGeometry { X = 40, Y = 40.5, Width = 120, Height = 60 }
        };
        a.SetAttribute("mdd-id", "A").SetAttribute("mdd-kind", "node");
        page.Cells.Add(a);
        page.Cells.Add(new DrawioCell("n-B") { ParentId = "1", IsVertex = true, Value = "B", Geometry = new DrawioGeometry { X = 40, Y = 160, Width = 80, Height = 40 } });
        var edge = new DrawioCell("e-0") { ParentId = "1", IsEdge = true, SourceId = "n-A", TargetId = "n-B", Style = DrawioStyle.Parse("endArrow=classic;html=1;") };
        edge.Geometry = new DrawioGeometry { Relative = true };
        edge.Geometry.Points.Add(new DrawioPoint(100, 130));
        page.Cells.Add(edge);
        return page;
    }

    [Fact]
    public void Write_MxFileHeader_MatchesSpec()
    {
        var xml = DrawioXmlWriter.Write(Sample());
        Assert.StartsWith("<mxfile host=\"MermaidDiagram\" agent=\"MermaidDiagram 2.1.0\" version=\"24.7.0\" type=\"device\">", xml);
        Assert.Contains("<diagram id=\"mdd-12345678\" name=\"flowchart\">", xml);
        Assert.DoesNotContain("<?xml", xml);
    }

    [Fact]
    public void Write_DefaultModelAttributes_InSpecOrder()
    {
        var xml = DrawioXmlWriter.Write(Sample());
        Assert.Contains("<mxGraphModel dx=\"1000\" dy=\"800\" grid=\"1\" gridSize=\"10\" guides=\"1\" tooltips=\"1\" connect=\"1\" arrows=\"1\" fold=\"1\" page=\"1\" pageScale=\"1\" pageWidth=\"850\" pageHeight=\"1100\" math=\"0\" shadow=\"0\">", xml);
    }

    [Fact]
    public void Write_PageModelAttributes_OverrideDefaults_AndExtrasFollow()
    {
        var page = Sample();
        page.ModelAttributes["pageWidth"] = "1234";
        page.ModelAttributes["background"] = "#ffffff";
        page.ModelAttributes["bad name"] = "x";
        var xml = DrawioXmlWriter.WriteModel(page);
        Assert.Contains("pageWidth=\"1234\"", xml);
        Assert.Contains("shadow=\"0\" background=\"#ffffff\">", xml);
        Assert.DoesNotContain("bad name", xml);
    }

    [Fact]
    public void Write_WrappedCell_UsesObjectWithLabelAttrsThenId()
    {
        var xml = DrawioXmlWriter.Write(Sample(), new DrawioWriteOptions { Indent = false });
        Assert.Contains("<object label=\"A &amp; &lt;B&gt;\" mdd-id=\"A\" mdd-kind=\"node\" id=\"n-A\"><mxCell style=\"rounded=0;whiteSpace=wrap;html=1;\" vertex=\"1\" parent=\"1\">", xml);
    }

    [Fact]
    public void Write_PlainCell_AttributeOrder()
    {
        var xml = DrawioXmlWriter.Write(Sample(), new DrawioWriteOptions { Indent = false });
        Assert.Contains("<mxCell id=\"n-B\" value=\"B\" vertex=\"1\" parent=\"1\">", xml);
        Assert.Contains("<mxCell id=\"e-0\" style=\"endArrow=classic;html=1;\" edge=\"1\" parent=\"1\" source=\"n-A\" target=\"n-B\">", xml);
        Assert.Contains("<mxCell id=\"0\" />", xml);
        Assert.Contains("<mxCell id=\"1\" parent=\"0\" />", xml);
    }

    [Fact]
    public void Write_Geometry_OmitsZeros_AndWritesPoints()
    {
        var xml = DrawioXmlWriter.Write(Sample(), new DrawioWriteOptions { Indent = false });
        Assert.Contains("<mxGeometry x=\"40\" y=\"40.5\" width=\"120\" height=\"60\" as=\"geometry\" />", xml);
        Assert.Contains("<mxGeometry relative=\"1\" as=\"geometry\"><Array as=\"points\"><mxPoint x=\"100\" y=\"130\" /></Array></mxGeometry>", xml);
    }

    [Fact]
    public void Write_VertexWithoutGeometry_GetsEmptyGeometry()
    {
        var page = DrawioPage.CreateEmpty("p", "P");
        page.Cells.Add(new DrawioCell("v") { ParentId = "1", IsVertex = true });
        Assert.Contains("<mxGeometry as=\"geometry\" />", DrawioXmlWriter.WriteModel(page));
    }

    [Fact]
    public void Write_NewlinesAndTabsInAttributes_AreEntitized_AndSurviveRead()
    {
        var page = Sample();
        page.FindCell("n-A")!.SetAttribute("mdd-source", "line1\n\tline2\r\nline3");
        var xml = DrawioXmlWriter.Write(page);
        Assert.Contains("line1&#xA;", xml);
        var reread = DrawioXmlReader.Read(xml).Document!.Pages[0];
        Assert.Equal("line1\n\tline2\r\nline3", reread.FindCell("n-A")!.GetAttribute("mdd-source"));
    }

    [Fact]
    public void Write_InvalidXmlCharacters_AreDropped()
    {
        var page = Sample();
        page.FindCell("n-B")!.Value = "bad\u0001\u0008char￿ \uD800lone";
        var xml = DrawioXmlWriter.Write(page);
        Assert.Equal("badchar lone", DrawioXmlReader.Read(xml).Document!.Pages[0].FindCell("n-B")!.Value);
    }

    [Fact]
    public void Clean_KeepsSurrogatePairs()
    {
        Assert.Equal("🎉ok", DrawioXmlWriter.Clean("🎉ok"));
        Assert.Equal(string.Empty, DrawioXmlWriter.Clean(null));
    }

    [Fact]
    public void Write_IsDeterministic()
    {
        Assert.Equal(DrawioXmlWriter.Write(Sample()), DrawioXmlWriter.Write(Sample()));
    }

    [Fact]
    public void Write_Compressed_PayloadIsTheCompressedModel()
    {
        var page = Sample();
        var xml = DrawioXmlWriter.Write(page, new DrawioWriteOptions { Compressed = true, Indent = false });
        Assert.DoesNotContain("<mxGraphModel", xml);
        var start = xml.IndexOf("name=\"flowchart\">") + "name=\"flowchart\">".Length;
        var payload = xml.Substring(start, xml.IndexOf("</diagram>") - start);
        Assert.Equal(DrawioXmlWriter.WriteModel(page), DrawioCompression.Decompress(payload));
    }

    [Fact]
    public void WriteThenRead_PreservesEverything()
    {
        var doc = DrawioXmlReader.Read(DrawioXmlWriter.Write(Sample())).Document!;
        var page = doc.Pages[0];
        Assert.Equal(new[] { "0", "1", "n-A", "n-B", "e-0" }, page.Cells.Select(c => c.Id).ToArray());
        var a = page.FindCell("n-A")!;
        Assert.Equal("A & <B>", a.Value);
        Assert.Equal("A", a.GetAttribute("mdd-id"));
        Assert.Equal(40.5, a.Geometry!.Y);
        Assert.Equal("rounded=0;whiteSpace=wrap;html=1;", a.Style.ToString());
        var e = page.FindCell("e-0")!;
        Assert.Equal(("n-A", "n-B"), (e.SourceId, e.TargetId));
        Assert.Single(e.Geometry!.Points);
    }

    [Fact]
    public void ReadThenWrite_DocsFixture_IsAFixpoint()
    {
        var first = DrawioXmlWriter.Write(DrawioXmlReader.Read(DrawioTestData.Read("architecture-diagram.drawio")).Document!);
        var second = DrawioXmlWriter.Write(DrawioXmlReader.Read(first).Document!);
        Assert.Equal(first, second);
    }

    [Fact]
    public void ReadThenWrite_WrappedFixture_KeepsWrappersAndConnectable()
    {
        var xml = DrawioXmlWriter.Write(DrawioXmlReader.Read(DrawioTestData.Read("wrapped-objects.drawio")).Document!);
        Assert.Contains("<object label=\"Line 1&lt;br&gt;Line 2\" tooltip=\"tip &quot;quoted&quot;\" placeholders=\"1\" id=\"n-B\">", xml);
        Assert.Contains("connectable=\"0\"", xml);
        Assert.Contains("as=\"sourcePoint\"", xml);
        Assert.Contains("as=\"offset\"", xml);
    }

    [Fact]
    public void Write_MultiplePages()
    {
        var doc = new DrawioDocument();
        doc.Pages.Add(DrawioPage.CreateEmpty("a", "One"));
        doc.Pages.Add(DrawioPage.CreateEmpty("b", "Two"));
        var reread = DrawioXmlReader.Read(DrawioXmlWriter.Write(doc)).Document!;
        Assert.Equal(new[] { "One", "Two" }, reread.Pages.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Write_CustomHostAndVersion()
    {
        var xml = DrawioXmlWriter.Write(Sample(), new DrawioWriteOptions { Host = "Cli", AppVersion = "2.0.0", DrawioVersion = "25.0.0" });
        Assert.StartsWith("<mxfile host=\"Cli\" agent=\"Cli 2.0.0\" version=\"25.0.0\" type=\"device\">", xml);
    }

    [Fact]
    public void Write_ReservedOrInvalidAttributeNames_AreSkipped()
    {
        var page = Sample();
        var cell = page.FindCell("n-A")!;
        cell.Attributes["id"] = "spoof";
        cell.Attributes["label"] = "spoof";
        cell.Attributes["1bad"] = "x";
        cell.Attributes["ns:attr"] = "x";
        var xml = DrawioXmlWriter.Write(page, new DrawioWriteOptions { Indent = false });
        Assert.DoesNotContain("spoof", xml);
        Assert.DoesNotContain("1bad", xml);
        Assert.DoesNotContain("ns:attr", xml);
    }
}
