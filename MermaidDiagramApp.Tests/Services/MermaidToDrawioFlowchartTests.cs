using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidToDrawioFlowchartTests
{
    [Theory]
    [InlineData("A[text]", "rounded=0;", "rect")]
    [InlineData("A(text)", "rounded=1;whiteSpace=wrap;html=1;arcSize=20;", "rounded")]
    [InlineData("A([text])", "arcSize=50;", "stadium")]
    [InlineData("A[[text]]", "shape=process;", "subproc")]
    [InlineData("A[(text)]", "shape=cylinder3;", "cyl")]
    [InlineData("A((text))", "ellipse;whiteSpace=wrap;html=1;aspect=fixed;", "circle")]
    [InlineData("A(((text)))", "shape=doubleEllipse;", "dbl-circ")]
    [InlineData("A>text]", "shape=step;perimeter=stepPerimeter;", "asymmetric")]
    [InlineData("A{text}", "rhombus;", "diam")]
    [InlineData("A{{text}}", "shape=hexagon;perimeter=hexagonPerimeter2;", "hex")]
    [InlineData("A[/text/]", "shape=parallelogram;", "lean-r")]
    [InlineData("A[\\text\\]", "flipH=1;", "lean-l")]
    [InlineData("A[/text\\]", "shape=trapezoid;", "trap-b")]
    [InlineData("A[\\text/]", "flipV=1;", "trap-t")]
    public void Shapes_MapToDrawioStyles(string node, string expectedStyle, string mddShape)
    {
        var cell = Cell(ExportPage("flowchart TD\n    " + node + "\n"), "A");
        Assert.Contains(expectedStyle, cell.Style.ToString());
        Assert.Equal(mddShape, cell.GetAttribute("mdd-shape"));
        Assert.Equal("text", cell.Value);
        Assert.True(cell.IsVertex);
    }

    [Fact]
    public void Asymmetric_KeepsSpecShapeAttribute()
    {
        Assert.Equal("asymmetric", Cell(ExportPage("flowchart TD\n    A>flag]\n"), "A").GetAttribute("mdd-shape"));
    }

    [Theory]
    [InlineData("doc", "shape=document;")]
    [InlineData("docs", "shape=mxgraph.flowchart.multi-document;")]
    [InlineData("text", "strokeColor=none;fillColor=none;")]
    [InlineData("delay", "shape=delay;")]
    [InlineData("tri", "direction=north;")]
    [InlineData("flag", "shape=tape;")]
    [InlineData("brace", "shape=curlyBracket;")]
    [InlineData("cyl", "shape=cylinder3;")]
    [InlineData("database", "shape=cylinder3;")]
    [InlineData("diamond", "rhombus;")]
    [InlineData("sm-circ", "ellipse;")]
    [InlineData("fr-circ", "shape=endState;")]
    [InlineData("fork", "fillColor=#000000;")]
    [InlineData("hourglass", "shape=collate;")]
    [InlineData("notch-rect", "shape=card;")]
    [InlineData("curv-trap", "shape=display;")]
    [InlineData("lin-cyl", "shape=datastore;")]
    [InlineData("h-cyl", "direction=south;")]
    public void Mermaid11ShapeNames_MapWhereDrawioHasAnEquivalent(string name, string expectedStyle)
    {
        var page = ExportPage("flowchart TD\n    A@{ shape: " + name + ", label: \"Lbl\" }\n");
        var cell = Cell(page, "A");
        Assert.Contains(expectedStyle, cell.Style.ToString());
        Assert.Equal("Lbl", cell.Value);
    }

    [Fact]
    public void SmallCircle_HasFixedSize()
    {
        var geometry = Cell(ExportPage("flowchart TD\n    A@{ shape: sm-circ }\n"), "A").Geometry!;
        Assert.Equal(14, geometry.Width);
        Assert.Equal(14, geometry.Height);
    }

    [Fact]
    public void UnknownShapeName_BecomesRect_WithWarning()
    {
        var result = ExportOk("flowchart TD\n    A@{ shape: wobbly }\n");
        var cell = Cell(Page(result), "A");
        Assert.Contains("rounded=0;", cell.Style.ToString());
        Assert.Equal("wobbly", cell.GetAttribute("mdd-shape"));
        Assert.Contains(result.Warnings, w => w.Code == "W-SHAPE-APPROX" && w.Message.Contains("wobbly"));
    }

    [Fact]
    public void BareNode_UsesIdAsLabel()
    {
        var cell = Cell(ExportPage("flowchart TD\n    Alpha --> Beta\n"), "Alpha");
        Assert.Equal("Alpha", cell.Value);
        Assert.Equal("n-Alpha", cell.Id);
    }

    [Fact]
    public void Subgraph_BecomesContainer_WithRelativeChildGeometry()
    {
        var page = ExportPage("flowchart TD\n    subgraph one [First]\n        A --> B\n    end\n");
        var container = Cell(page, "one");
        Assert.Equal("c-one", container.Id);
        Assert.Contains("swimlane;", container.Style.ToString());
        Assert.Contains("container=1;", container.Style.ToString());
        Assert.Equal("First", container.Value);
        Assert.Equal("cluster", container.GetAttribute("mdd-kind"));
        var a = Cell(page, "A");
        Assert.Equal("c-one", a.ParentId);
        Assert.True(a.Geometry!.X >= 0 && a.Geometry.X + a.Geometry.Width <= container.Geometry!.Width + 0.01);
        Assert.True(a.Geometry.Y >= 24);
    }

    [Fact]
    public void NestedSubgraphs_NestViaParent()
    {
        var page = ExportPage("flowchart TD\n    subgraph outer\n        subgraph inner\n            X\n        end\n    end\n");
        Assert.Equal("c-outer", Cell(page, "inner").ParentId);
        Assert.Equal("c-inner", Cell(page, "X").ParentId);
        Assert.Equal("1", Cell(page, "outer").ParentId);
    }

    [Fact]
    public void SubgraphDirection_IsStoredAsAttribute()
    {
        var page = ExportPage("flowchart TD\n    subgraph s\n        direction LR\n        A --> B\n    end\n");
        Assert.Equal("LR", Cell(page, "s").GetAttribute("mdd-direction"));
    }

    [Fact]
    public void Subgraph_ContainerPrecedesChildren_InDocumentOrder()
    {
        var page = ExportPage("flowchart TD\n    subgraph s\n        A\n    end\n");
        var ids = page.Cells.Select(c => c.Id).ToList();
        Assert.True(ids.IndexOf("c-s") < ids.IndexOf("n-A"));
    }

    [Fact]
    public void EdgeToSubgraph_TargetsTheContainer()
    {
        var page = ExportPage("flowchart TD\n    subgraph s\n        A\n    end\n    B --> s\n");
        var edge = page.Edges.Single();
        Assert.Equal("n-B", edge.SourceId);
        Assert.Equal("c-s", edge.TargetId);
    }

    [Theory]
    [InlineData("A --> B", "endArrow=classic;", null)]
    [InlineData("A --- B", "endArrow=none;", null)]
    [InlineData("A -.-> B", "dashed=1;", null)]
    [InlineData("A ==> B", "strokeWidth=3;", null)]
    [InlineData("A --o B", "endArrow=oval;", null)]
    [InlineData("A --x B", "endArrow=cross;", null)]
    [InlineData("A <--> B", "startArrow=classic;", null)]
    [InlineData("A ~~~ B", "strokeColor=none;", "invisible-edge")]
    [InlineData("A -->|yes| B", "endArrow=classic;", null)]
    [InlineData("A -- yes --> B", "endArrow=classic;", null)]
    public void EdgeRows_MapToDrawioStyles(string statement, string expectedStyle, string? kind)
    {
        var edge = ExportPage("flowchart TD\n    " + statement + "\n").Edges.Single();
        Assert.Contains(expectedStyle, edge.Style.ToString());
        Assert.Equal(kind ?? "edge", edge.GetAttribute("mdd-kind"));
        Assert.Equal("e-0", edge.Id);
    }

    [Fact]
    public void CircleHead_IsUnfilled()
    {
        Assert.Equal("0", ExportPage("flowchart TD\n    A --o B\n").Edges.Single().Style.Get("endFill"));
    }

    [Fact]
    public void EdgeLabel_IsTheValue()
    {
        var edges = ExportPage("flowchart TD\n    A -->|yes| B\n    B -- no --> C\n").Edges.ToList();
        Assert.Equal("yes", edges[0].Value);
        Assert.Equal("no", edges[1].Value);
    }

    [Fact]
    public void EdgeIds_FollowMermaidOrdinals_IncludingChains()
    {
        var edges = ExportPage("flowchart TD\n    A --> B --> C\n    A & B --> D\n").Edges.Select(e => e.Id).ToList();
        Assert.Equal(new[] { "e-0", "e-1", "e-2", "e-3" }, edges);
    }

    [Fact]
    public void Labels_AreHtmlEscaped_AndBreaksKept()
    {
        var cell = Cell(ExportPage("flowchart TD\n    A[\"a < b & c<br/>next\"]\n"), "A");
        Assert.Equal("a &lt; b &amp; c<br>next", cell.Value);
        Assert.Contains("html=1", cell.Style.ToString());
    }

    [Fact]
    public void Labels_DecodeMermaidEntities()
    {
        Assert.Equal("say \"hi\" #1 \u2665", Cell(ExportPage("flowchart TD\n    A[\"say #quot;hi#quot; #35;1 #9829;\"]\n"), "A").Value.Replace("&quot;", "\""));
    }

    [Fact]
    public void MarkdownLabel_FullyBold_SetsFontStyle()
    {
        var result = ExportOk("flowchart TD\n    A[\"`**Bold**`\"]\n");
        var cell = Cell(Page(result), "A");
        Assert.Equal("Bold", cell.Value);
        Assert.Equal("1", cell.Style.Get("fontStyle"));
        Assert.DoesNotContain(result.Warnings, w => w.Code == "W-MARKDOWN-LABEL");
    }

    [Fact]
    public void MarkdownLabel_Mixed_IsPlainWithWarning()
    {
        var result = ExportOk("flowchart TD\n    A[\"`some **bold**`\"]\n");
        Assert.Equal("some bold", Cell(Page(result), "A").Value);
        Assert.Contains(result.Warnings, w => w.Code == "W-MARKDOWN-LABEL");
    }

    [Fact]
    public void FontAwesome_IsKeptAsText_WithWarning()
    {
        var result = ExportOk("flowchart TD\n    A[fa:fa-car Car]\n");
        Assert.Equal("fa:fa-car Car", Cell(Page(result), "A").Value);
        Assert.Contains(result.Warnings, w => w.Code == "W-FA-ICON");
    }

    [Fact]
    public void ClassDef_AndClass_ColourTheNode()
    {
        var style = Cell(ExportPage("flowchart TD\n    A\n    classDef hot fill:#f96,stroke:#333,color:white,stroke-width:4px\n    class A hot\n"), "A").Style;
        Assert.Equal("#ff9966", style.Get("fillColor"));
        Assert.Equal("#333333", style.Get("strokeColor"));
        Assert.Equal("#ffffff", style.Get("fontColor"));
        Assert.Equal("4", style.Get("strokeWidth"));
    }

    [Fact]
    public void InlineClass_AndStyleLine_Apply_StyleWins()
    {
        var style = Cell(ExportPage("flowchart TD\n    A:::hot --> B\n    classDef hot fill:#ff0000\n    style A fill:rgb(0,0,255)\n"), "A").Style;
        Assert.Equal("#0000ff", style.Get("fillColor"));
    }

    [Fact]
    public void DefaultClassDef_AppliesToEveryNode()
    {
        var page = ExportPage("flowchart TD\n    A --> B\n    classDef default fill:#eeeeee\n");
        Assert.Equal("#eeeeee", Cell(page, "A").Style.Get("fillColor"));
        Assert.Equal("#eeeeee", Cell(page, "B").Style.Get("fillColor"));
    }

    [Fact]
    public void DashArray_AndBold_AndFontSize_Map()
    {
        var style = Cell(ExportPage("flowchart TD\n    A\n    style A stroke-dasharray:5 5,font-weight:bold,font-size:18px\n"), "A").Style;
        Assert.Equal("1", style.Get("dashed"));
        Assert.Equal("5 5", style.Get("dashPattern"));
        Assert.Equal("1", style.Get("fontStyle"));
        Assert.Equal("18", style.Get("fontSize"));
    }

    [Fact]
    public void InvalidColours_AreIgnored()
    {
        var style = Cell(ExportPage("flowchart TD\n    A\n    style A fill:notacolour,stroke:hsl(1,2%,3%)\n"), "A").Style;
        Assert.Null(style.Get("fillColor"));
        Assert.Null(style.Get("strokeColor"));
    }

    [Fact]
    public void NoExplicitColours_UseDrawioDefaults()
    {
        var style = Cell(ExportPage("flowchart TD\n    A --> B\n"), "A").Style;
        Assert.Null(style.Get("fillColor"));
        Assert.Null(style.Get("strokeColor"));
    }

    [Fact]
    public void LinkStyle_AppliesToTheOrdinal()
    {
        var edges = ExportPage("flowchart TD\n    A --> B\n    B --> C\n    linkStyle 1 stroke:#00ff00,stroke-width:2px\n").Edges.ToList();
        Assert.Null(edges[0].Style.Get("strokeColor"));
        Assert.Equal("#00ff00", edges[1].Style.Get("strokeColor"));
        Assert.Equal("2", edges[1].Style.Get("strokeWidth"));
    }

    [Fact]
    public void LinkStyleDefault_AppliesToAll()
    {
        var edges = ExportPage("flowchart TD\n    A --> B\n    B --> C\n    linkStyle default stroke:#123456\n").Edges.ToList();
        Assert.All(edges, e => Assert.Equal("#123456", e.Style.Get("strokeColor")));
    }

    [Fact]
    public void LinkStyleInterpolate_Warns()
    {
        Assert.Contains(ExportOk("flowchart TD\n    A --> B\n    linkStyle default interpolate basis\n").Warnings, w => w.Code == "W-CURVE");
    }

    [Theory]
    [InlineData("click A href \"https://example.com\"", "https://example.com")]
    [InlineData("click A \"docs/readme.md\"", "docs/readme.md")]
    [InlineData("click A href \"http://x.y/z\" \"tip\"", "http://x.y/z")]
    public void ClickLinks_Allowed_AreWrittenAsLink(string line, string expected)
    {
        Assert.Equal(expected, Cell(ExportPage("flowchart TD\n    A\n    " + line + "\n"), "A").GetAttribute("link"));
    }

    [Theory]
    [InlineData("click A href \"javascript:alert(1)\"")]
    [InlineData("click A \"data:text/html,x\"")]
    [InlineData("click A href \"file:///c:/x\"")]
    public void ClickLinks_Dangerous_AreDropped(string line)
    {
        var result = ExportOk("flowchart TD\n    A\n    " + line + "\n");
        Assert.Null(Cell(Page(result), "A").GetAttribute("link"));
        Assert.Contains(result.Warnings, w => w.Code == "W-LINK-DROPPED");
    }

    [Fact]
    public void ClickCallback_IsDropped_WithWarning()
    {
        var result = ExportOk("flowchart TD\n    A\n    click A call doIt()\n");
        Assert.Null(Cell(Page(result), "A").GetAttribute("link"));
        Assert.Contains(result.Warnings, w => w.Code == "W-CLICK-CALLBACK");
    }

    [Fact]
    public void ClickTooltip_IsWritten()
    {
        Assert.Equal("tip", Cell(ExportPage("flowchart TD\n    A\n    click A href \"https://x.y\" \"tip\"\n"), "A").GetAttribute("tooltip"));
    }

    [Fact]
    public void IconDirective_SetsAttribute_AndWarns()
    {
        var result = ExportOk("flowchart TD\n    %% @icon A aws:lambda\n    A --> B\n");
        Assert.Equal("aws:lambda", Cell(Page(result), "A").GetAttribute("mdd-icon"));
        Assert.Contains(result.Warnings, w => w.Code == "W-ICON");
        Assert.Contains("@icon A aws:lambda", DrawioRoundTripMetadata.Read(Page(result))!.Source);
    }

    [Fact]
    public void Markdown_SelectsTheRequestedFence()
    {
        const string md = "# Doc\n\n```mermaid\nflowchart TD\n    A --> B\n```\n\ntext\n\n```mermaid\nflowchart LR\n    X --> Y\n```\n";
        var result = MermaidToDrawioConverter.Convert(md, true, 1);
        Assert.True(result.Success);
        var page = Page(result);
        Assert.Equal("X", Cell(page, "X").Value);
        Assert.Equal("flowchart LR\n    X --> Y", DrawioRoundTripMetadata.Read(page)!.Source);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void Markdown_IndexOutOfRange_Fails(int index)
    {
        var result = MermaidToDrawioConverter.Convert("```mermaid\nflowchart TD\nA\n```\n", true, index);
        Assert.False(result.Success);
        Assert.Equal(MermaidToDrawioConverter.NoDiagramMessage, result.Error);
    }

    [Theory]
    [InlineData("pie\n    \"a\" : 1\n")]
    [InlineData("gantt\n    title x\n")]
    [InlineData("mindmap\n  root\n")]
    public void UnsupportedTypes_FailWithMessage(string source)
    {
        var result = MermaidToDrawioConverter.Convert(source, false, 0);
        Assert.False(result.Success);
        Assert.Equal(MermaidToDrawioConverter.UnsupportedTypeMessage, result.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n")]
    public void EmptyInput_Fails(string? source)
    {
        Assert.False(MermaidToDrawioConverter.Convert(source, false, 0).Success);
    }

    [Fact]
    public void CellIds_AreSanitized()
    {
        var page = ExportPage("flowchart TD\n    a.b --> c\n");
        Assert.Contains(page.Cells, c => c.Id == "n-a_b");
        Assert.Equal("a.b", page.FindCell("n-a_b")!.GetAttribute("mdd-id"));
    }

    [Fact]
    public void CellIds_CollisionsGetSuffix()
    {
        var context = new DrawioMapContext(DrawioPage.CreateEmpty("p", "p"), null);
        Assert.Equal("n-a_b", context.AllocateId("n", "a.b"));
        Assert.Equal("n-a_b~2", context.AllocateId("n", "a_b"));
        Assert.Equal("n-a_b~3", context.AllocateId("n", "a-b".Replace('-', '_')));
    }

    [Fact]
    public void EveryCell_IsWrappedWithIdAndKind()
    {
        var page = ExportPage("flowchart TD\n    subgraph s\n        A --> B\n    end\n");
        foreach (var cell in page.Cells.Where(c => c.IsVertex || c.IsEdge))
        {
            Assert.True(cell.IsWrapped);
            Assert.NotNull(cell.GetAttribute("mdd-kind"));
        }
        Assert.All(page.Vertices, v => Assert.NotNull(v.GetAttribute("mdd-id")));
    }

    [Fact]
    public void RootMetadata_HasTypeSourceHeaderFingerprint()
    {
        const string source = "flowchart LR\n    A --> B\n    classDef c1 fill:#fff";
        var page = ExportPage(source);
        var info = DrawioRoundTripMetadata.Read(page)!;
        Assert.Equal("flowchart", info.Type);
        Assert.Equal(source, info.Source);
        Assert.Equal("flowchart LR", info.Header);
        Assert.Equal(DrawioRoundTripMetadata.Fingerprint(page), info.Fingerprint);
        Assert.Equal("c1 fill:#fff", info.ClassDefs);
    }

    [Fact]
    public void Document_HasMxfileHeader_AndDeterministicDiagramId()
    {
        var first = ExportOk("flowchart TD\n    A --> B\n");
        var second = ExportOk("flowchart TD\n    A --> B\n");
        Assert.Equal(first.Xml, second.Xml);
        Assert.StartsWith("<mxfile host=\"MermaidDiagram\" agent=\"MermaidDiagram 2.0.2\"", first.Xml);
        Assert.Matches("<diagram id=\"mdd-[0-9a-f]{8}\" name=\"flowchart\"", first.Xml);
    }

    [Fact]
    public void Title_NamesThePage()
    {
        Assert.Contains("name=\"Architecture\"", ExportOk("flowchart TD\n    A\n", new DrawioExportOptions { Title = "Architecture" }).Xml);
    }

    [Fact]
    public void ShapesAndConnectors_AreCounted()
    {
        var result = ExportOk("flowchart TD\n    subgraph s\n        A --> B\n    end\n    B --> C\n    C ~~~ A\n");
        Assert.Equal(4, result.Shapes);
        Assert.Equal(2, result.Connectors);
        Assert.Equal(DrawioDiagramKind.Flowchart, result.Kind);
    }

    [Fact]
    public void FallbackSizes_FollowTheLabelRule()
    {
        var page = ExportPage("flowchart TD\n    A[\"a very long label text\"] --> B{?}\n");
        var a = Cell(page, "A").Geometry!;
        Assert.Equal(8 * 22 + 24, a.Width);
        Assert.Equal(40, a.Height);
        var b = Cell(page, "B").Geometry!;
        Assert.Equal(b.Width, b.Height);
    }

    [Fact]
    public void FallbackLayout_HasNoOverlaps()
    {
        var page = ExportPage("flowchart TD\n    A --> B\n    A --> C\n    B --> D\n    C --> D\n    D --> E\n");
        var boxes = page.Vertices.Select(v => v.Geometry!.Bounds).ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
                Assert.False(boxes[i].Intersects(boxes[j]));
    }

    [Fact]
    public void LayoutHint_IsUsedWhenEveryNodeHasABox()
    {
        DrawioLayoutHint.TryParse("{\"nodes\":[{\"id\":\"A\",\"x\":100,\"y\":50,\"width\":90,\"height\":44},{\"id\":\"B\",\"x\":300,\"y\":50,\"width\":70,\"height\":30}],\"edges\":[{\"ordinal\":0,\"points\":[[190,72],[240,60],[300,65]]}]}", out var hint);
        var page = ExportPage("flowchart LR\n    A --> B\n", new DrawioExportOptions { Layout = hint });
        var a = Cell(page, "A").Geometry!;
        var b = Cell(page, "B").Geometry!;
        Assert.Equal((40d, 40d, 90d, 44d), (a.X, a.Y, a.Width, a.Height));
        Assert.Equal((240d, 40d, 70d, 30d), (b.X, b.Y, b.Width, b.Height));
        var edge = page.Edges.Single();
        Assert.Single(edge.Geometry!.Points);
        Assert.Equal(new DrawioPoint(180, 50), edge.Geometry.Points[0]);
    }

    [Fact]
    public void LayoutHint_MissingNode_FallsBackToEngine()
    {
        DrawioLayoutHint.TryParse("{\"nodes\":[{\"id\":\"A\",\"x\":1000,\"y\":1000,\"width\":90,\"height\":44}]}", out var hint);
        var a = Cell(ExportPage("flowchart LR\n    A --> B\n", new DrawioExportOptions { Layout = hint }), "A").Geometry!;
        Assert.NotEqual(90, a.Width);
    }

    [Fact]
    public void LayoutHint_ClusterBox_IsRelativeForChildren()
    {
        DrawioLayoutHint.TryParse("{\"nodes\":[{\"id\":\"A\",\"x\":20,\"y\":40,\"width\":80,\"height\":40}],\"clusters\":[{\"id\":\"s\",\"x\":0,\"y\":0,\"width\":120,\"height\":100}]}", out var hint);
        var page = ExportPage("flowchart TD\n    subgraph s\n        A\n    end\n", new DrawioExportOptions { Layout = hint });
        var s = Cell(page, "s").Geometry!;
        var a = Cell(page, "A").Geometry!;
        Assert.Equal((40d, 40d), (s.X, s.Y));
        Assert.Equal((20d, 40d), (a.X, a.Y));
    }

    [Fact]
    public void PageSize_CoversTheDrawing()
    {
        var result = ExportOk("flowchart LR\n    A --> B --> C --> D\n");
        var page = Page(result);
        var right = page.Vertices.Max(v => v.Geometry!.X + v.Geometry.Width);
        Assert.True(double.Parse(page.ModelAttributes["pageWidth"], System.Globalization.CultureInfo.InvariantCulture) >= right + 40);
    }

    [Fact]
    public void Compressed_ProducesDecompressibleDiagram()
    {
        var result = ExportOk("flowchart TD\n    A --> B\n", new DrawioExportOptions { Compressed = true });
        Assert.DoesNotContain("<mxGraphModel", result.Content);
        var read = DrawioXmlReader.Read(result.Content);
        Assert.True(read.Success);
        Assert.True(read.Document!.Pages[0].WasCompressed);
        Assert.Contains("<mxGraphModel", result.Xml);
    }

    [Fact]
    public void FrontMatterAndInit_AreKeptInSource()
    {
        const string source = "---\ntitle: T\n---\n%%{init: {\"theme\":\"dark\"}}%%\nflowchart TD\n    A --> B";
        var page = ExportPage(source);
        Assert.Equal(source, DrawioRoundTripMetadata.Read(page)!.Source);
        Assert.Equal("flowchart TD", DrawioRoundTripMetadata.Read(page)!.Header);
    }

    [Fact]
    public void GraphKeyword_IsSupported()
    {
        Assert.Equal(2, ExportPage("graph LR; A-->B").Vertices.Count());
    }
}
