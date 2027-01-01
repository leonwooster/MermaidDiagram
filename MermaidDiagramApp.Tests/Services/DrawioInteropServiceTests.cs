using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioInteropServiceTests
{
    private const string Markdown = "# Doc\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\nText\n\n```mermaid\npie\n    \"a\" : 1\n```\n\n```mermaid\nsequenceDiagram\n    A->>B: hi\n```\n";

    private readonly DrawioInteropService _service = new();

    [Fact]
    public void Export_Mermaid_Succeeds()
    {
        var result = _service.Export("flowchart TD\n    A --> B", false, 0);
        Assert.True(result.Success);
        Assert.Equal(2, result.Shapes);
        Assert.Equal(1, result.Connectors);
    }

    [Fact]
    public void Export_MarkdownIndex_SelectsTheFence()
    {
        var result = _service.Export(Markdown, true, 2);
        Assert.True(result.Success);
        Assert.Equal(DrawioDiagramKind.Sequence, result.Kind);
    }

    [Fact]
    public void Export_UnsupportedType_ReportsMessage()
    {
        var result = _service.Export(Markdown, true, 1);
        Assert.False(result.Success);
        Assert.Equal("draw.io export supports flowchart, sequence, ER, class and state diagrams", result.Error);
    }

    [Fact]
    public void Export_UsesLayoutHintAndSvg()
    {
        DrawioLayoutHint.TryParse("{\"nodes\":[{\"id\":\"A\",\"x\":0,\"y\":0,\"width\":111,\"height\":40}]}", out var hint);
        var result = _service.Export("flowchart TD\n    A", false, 0, hint, "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 5 5\"/>",
            new DrawioExportOptions { Format = "drawio-svg" });
        Assert.True(result.Success);
        Assert.Contains("viewBox=\"0 0 5 5\"", result.Content);
        Assert.Contains("width=\"111\"", result.Xml);
    }

    [Fact]
    public void Export_AppVersion_IsWritten()
    {
        var service = new DrawioInteropService { AppVersion = "9.9.9" };
        Assert.Contains("agent=\"MermaidDiagram 9.9.9\"", service.Export("flowchart TD\n    A", false, 0).Xml);
    }

    [Fact]
    public void Import_ReturnsMermaid()
    {
        var xml = _service.Export("flowchart TD\n    A --> B", false, 0).Xml;
        var result = _service.Import(xml, "x.drawio");
        Assert.True(result.Success);
        Assert.Equal("flowchart TD\n    A --> B", result.Mermaid);
        Assert.Equal(1, result.PageCount);
    }

    [Fact]
    public void Import_Png_IsRefused()
    {
        var result = _service.Import("\u0089PNG....", "diagram.drawio.png");
        Assert.False(result.Success);
        Assert.Equal("Save as .drawio or .drawio.svg in draw.io", result.Error);
    }

    [Fact]
    public void Import_TooLarge_IsRefused()
    {
        var result = _service.Import(new string('x', DrawioInteropService.MaxImportChars + 1), "big.drawio");
        Assert.False(result.Success);
        Assert.Equal(DrawioInteropService.TooLargeMessage, result.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    public void Import_NotDrawio_IsAnError(string? text)
    {
        Assert.False(_service.Import(text, "x.drawio").Success);
    }

    [Fact]
    public void Import_MultiPage_ReportsPages_AndWarns()
    {
        var xml = "<mxfile><diagram id=\"1\" name=\"First\"><mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/></root></mxGraphModel></diagram>" +
                  "<diagram id=\"2\" name=\"Second\"><mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/><mxCell id=\"a\" value=\"X\" vertex=\"1\" parent=\"1\"><mxGeometry width=\"80\" height=\"40\" as=\"geometry\"/></mxCell></root></mxGraphModel></diagram></mxfile>";
        var result = _service.Import(xml, "m.drawio", new DrawioImportOptions { PageIndex = 1 });
        Assert.True(result.Success);
        Assert.Equal(2, result.PageCount);
        Assert.Equal(new[] { "First", "Second" }, result.PageNames);
        Assert.Contains("    X\n", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == "W-MULTI-PAGE");
    }

    [Fact]
    public void Import_AllPages_IsMarkdownWithOneFencePerPage()
    {
        var xml = "<mxfile><diagram id=\"1\" name=\"First\"><mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/></root></mxGraphModel></diagram>" +
                  "<diagram id=\"2\" name=\"Second\"><mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/></root></mxGraphModel></diagram></mxfile>";
        var result = _service.Import(xml, "m.drawio", new DrawioImportOptions { AllPages = true });
        Assert.True(result.Success);
        Assert.Equal("## First\n\n```mermaid\nflowchart TD\n```\n\n## Second\n\n```mermaid\nflowchart TD\n```\n", result.Mermaid);
        Assert.Equal(2, MermaidElementLocator.EnumerateBlocks(result.Mermaid, true).Count);
    }

    [Fact]
    public void Import_PageOutOfRange_IsAnError()
    {
        var xml = _service.Export("flowchart TD\n    A", false, 0).Xml;
        var result = _service.Import(xml, "x.drawio", new DrawioImportOptions { PageIndex = 3 });
        Assert.False(result.Success);
        Assert.Contains("1 page", result.Error);
    }

    [Fact]
    public void Detect_RecognisesAllKinds()
    {
        var xml = _service.Export("flowchart TD\n    A", false, 0).Xml;
        Assert.Equal(new DrawioDetectResult(true, DrawioSourceKind.MxFile, 1), _service.Detect(xml));
        Assert.Equal("model", _service.Detect("<mxGraphModel><root><mxCell id=\"0\"/></root></mxGraphModel>").KindName);
        var svg = _service.Export("flowchart TD\n    A", false, 0, options: new DrawioExportOptions { Format = "drawio-svg" }).Content;
        Assert.Equal("svg", _service.Detect(svg).KindName);
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<root/>")]
    [InlineData("plain text")]
    [InlineData(null)]
    public void Detect_NonDrawio_IsNone(string? text)
    {
        var result = _service.Detect(text);
        Assert.False(result.IsDrawio);
        Assert.Equal("none", result.KindName);
    }

    [Fact]
    public void ListDiagrams_MarksExportable()
    {
        var list = _service.ListDiagrams(Markdown, true);
        Assert.Equal(new[] { true, false, true }, list.Select(d => d.IsExportable).ToArray());
        Assert.Equal("flowchart TD", list[0].Header);
        Assert.Equal("pie", list[1].Type);
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(8, 0)]
    [InlineData(12, 1)]
    [InlineData(17, 2)]
    [InlineData(1, -1)]
    public void FindDiagramAt_UsesBlockAtOrAboveCaret(int caretLine, int expected)
    {
        Assert.Equal(expected, _service.FindDiagramAt(Markdown, true, caretLine));
    }

    [Fact]
    public void FindDiagramAt_SingleBlock_AlwaysZero()
    {
        Assert.Equal(0, _service.FindDiagramAt("flowchart TD\n    A", false, 99));
        Assert.Equal(-1, _service.FindDiagramAt("", false, 1));
    }

    [Fact]
    public void GetBlockText_ReturnsTheContent()
    {
        Assert.Equal("sequenceDiagram\n    A->>B: hi", DrawioInteropService.GetBlockText(Markdown, true, 2));
        Assert.Null(DrawioInteropService.GetBlockText(Markdown, true, 5));
    }

    [Theory]
    [InlineData("a.drawio", true, false)]
    [InlineData("A.DRAWIO.SVG", true, false)]
    [InlineData("a.drawio.xml", true, false)]
    [InlineData("a.xml", false, true)]
    [InlineData("a.svg", false, true)]
    [InlineData("a.md", false, false)]
    [InlineData(null, false, false)]
    public void FileNameRules(string? name, bool isDrawio, bool needsSniff)
    {
        Assert.Equal(isDrawio, DrawioInteropService.IsDrawioFileName(name));
        Assert.Equal(needsSniff, DrawioInteropService.NeedsSniff(name));
    }

    [Theory]
    [InlineData("C:\\docs\\architecture.drawio", false, "architecture.mmd")]
    [InlineData("/home/u/arch.drawio.svg", false, "arch.mmd")]
    [InlineData("pages.drawio", true, "pages.md")]
    [InlineData("weird:name?.drawio", false, "weird_name_.mmd")]
    [InlineData(null, false, "diagram.mmd")]
    [InlineData("...drawio", false, "diagram.mmd")]
    public void SuggestImportName(string? file, bool allPages, string expected)
    {
        Assert.Equal(expected, DrawioInteropService.SuggestImportName(file, allPages));
    }

    [Fact]
    public void ExportSummary_MatchesTheToastText()
    {
        var result = _service.Export("flowchart TD\n    A --> B", false, 0);
        Assert.Equal("Exported to architecture.drawio (2 shapes, 1 connector)", DrawioInteropService.ExportSummary("architecture.drawio", result));
    }
}
