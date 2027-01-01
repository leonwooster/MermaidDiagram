using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioSvgWriterTests
{
    private const string Source = "flowchart TD\n    A[Start] --> B((End))";

    private static XElement Parse(string svg)
    {
        using var reader = XmlReader.Create(new StringReader(svg), DrawioXmlReader.CreateSettings());
        return XElement.Load(reader);
    }

    private static DrawioExportResult SvgExport(string? rendererSvg = null) =>
        ExportOk(Source, new DrawioExportOptions { Format = "drawio-svg", Svg = rendererSvg });

    [Fact]
    public void Fallback_IsAnSvgRoot_WithContentAttribute()
    {
        var root = Parse(SvgExport().Content);
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("http://www.w3.org/2000/svg", root.Name.NamespaceName);
        Assert.NotNull(root.Attribute("content"));
    }

    [Fact]
    public void ContentAttribute_IsTheUncompressedMxfile()
    {
        var export = SvgExport();
        var content = Parse(export.Content).Attribute("content")!.Value;
        Assert.Equal(export.Xml, content);
        Assert.StartsWith("<mxfile", content);
        Assert.Contains("<mxGraphModel", content);
    }

    [Fact]
    public void Reader_SniffsTheSvgAsDrawio()
    {
        Assert.Equal(DrawioSourceKind.Svg, DrawioXmlReader.Sniff(SvgExport().Content));
    }

    [Fact]
    public void Fallback_DrawsEveryVertexAndEdge()
    {
        var root = Parse(SvgExport().Content);
        var ns = root.Name.Namespace;
        Assert.Single(root.Elements(ns + "ellipse"));
        Assert.Equal(2, root.Elements(ns + "rect").Count());
        Assert.Single(root.Elements(ns + "polyline"));
    }

    [Fact]
    public void Fallback_WritesLabelsAsText()
    {
        var texts = Parse(SvgExport().Content).Descendants().Where(e => e.Name.LocalName == "tspan").Select(e => e.Value).ToList();
        Assert.Contains("Start", texts);
        Assert.Contains("End", texts);
    }

    [Fact]
    public void Fallback_HasSizeAndViewBox()
    {
        var root = Parse(SvgExport().Content);
        Assert.EndsWith("px", root.Attribute("width")!.Value);
        Assert.StartsWith("0 0 ", root.Attribute("viewBox")!.Value);
    }

    [Fact]
    public void Fallback_MultilineLabels_UseTspans()
    {
        var export = ExportOk("flowchart TD\n    A[\"one<br>two\"]", new DrawioExportOptions { Format = "drawio-svg" });
        Assert.Equal(2, Parse(export.Content).Descendants().Count(e => e.Name.LocalName == "tspan"));
    }

    [Fact]
    public void Fallback_UsesFillColours()
    {
        var export = ExportOk("flowchart TD\n    A\n    style A fill:#ff0000", new DrawioExportOptions { Format = "drawio-svg" });
        Assert.Contains(Parse(export.Content).Descendants(), e => e.Attribute("fill")?.Value == "#ff0000");
    }

    [Fact]
    public void Fallback_NestedShapes_UseAbsolutePositions()
    {
        var page = Page(ExportOk("flowchart TD\n    subgraph s\n        A\n    end"));
        var svg = DrawioSvgWriter.Draw("<mxfile/>", page);
        var container = page.Cells.Single(c => c.Id == "c-s").Geometry!;
        var child = page.Cells.Single(c => c.Id == "n-A").Geometry!;
        var rects = Parse(svg).Elements().Where(e => e.Name.LocalName == "rect" && e.Attribute("x") != null).ToList();
        Assert.Contains(rects, r => r.Attribute("x")!.Value == DrawioStyle.FormatNumber(container.X + child.X));
    }

    [Fact]
    public void Fallback_InvisibleEdges_AreNotDrawn()
    {
        var export = ExportOk("flowchart TD\n    A ~~~ B", new DrawioExportOptions { Format = "drawio-svg" });
        Assert.Empty(Parse(export.Content).Descendants().Where(e => e.Name.LocalName == "polyline"));
    }

    [Fact]
    public void RendererSvg_IsEmbedded_WithContent()
    {
        var export = SvgExport("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect id=\"r1\" width=\"10\" height=\"10\" fill=\"#123456\"/></svg>");
        var root = Parse(export.Content);
        Assert.Equal("0 0 10 10", root.Attribute("viewBox")!.Value);
        Assert.Equal(export.Xml, root.Attribute("content")!.Value);
        Assert.Contains(root.Descendants(), e => e.Attribute("fill")?.Value == "#123456");
    }

    [Fact]
    public void RendererSvg_IsSanitized()
    {
        var export = SvgExport("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script><rect width=\"5\" height=\"5\" onload=\"evil()\"/></svg>");
        Assert.DoesNotContain("<script", export.Content);
        Assert.DoesNotContain("onload", export.Content);
        Assert.NotNull(Parse(export.Content).Attribute("content"));
    }

    [Fact]
    public void RendererSvg_Invalid_FallsBackToDrawing()
    {
        var root = Parse(SvgExport("<html>not svg</html>").Content);
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Contains(root.Descendants(), e => e.Name.LocalName == "tspan" && e.Value == "Start");
    }

    [Fact]
    public void RendererSvg_WithDoctype_FallsBack()
    {
        var export = SvgExport("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg xmlns=\"http://www.w3.org/2000/svg\"><text>&x;</text></svg>");
        Assert.DoesNotContain("DOCTYPE", export.Content);
        Assert.NotNull(Parse(export.Content).Attribute("content"));
    }

    [Fact]
    public void Write_WithoutPage_StillProducesAValidSvg()
    {
        var root = Parse(DrawioSvgWriter.Write("<mxfile/>", null));
        Assert.Equal("<mxfile/>", root.Attribute("content")!.Value);
    }

    [Fact]
    public void ContentAttribute_EscapesMarkup()
    {
        var svg = SvgExport().Content;
        Assert.Contains("content=\"&lt;mxfile", svg);
    }

    [Fact]
    public void SvgExport_ImportsBackThroughTheReader()
    {
        var read = DrawioXmlReader.Read(SvgExport().Content);
        Assert.True(read.Success, read.Error);
        Assert.Equal(DrawioSourceKind.Svg, read.Kind);
        Assert.Single(read.Document!.Pages);
    }
}
