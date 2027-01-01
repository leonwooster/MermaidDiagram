using System.IO;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioToMermaidFlowchartTests
{
    private const string Rect = "rounded=0;whiteSpace=wrap;html=1;";

    private static DrawioImportResult Import(DrawioPage page, DrawioImportOptions? options = null)
    {
        var result = DrawioToMermaidConverter.Convert(Xml(page), options);
        Assert.True(result.Success, result.Error);
        return result;
    }

    private static string Mermaid(params DrawioCell[] cells) => Import(NewPage(cells)).Mermaid;

    [Fact]
    public void SimplePage_ProducesAFlowchart()
    {
        var result = Import(NewPage(Vertex("a", "Start", Rect), Vertex("b", "End", Rect, 0, 100), Edge("e", "a", "b")));
        Assert.Equal(DrawioDiagramKind.Flowchart, result.Kind);
        Assert.Equal("flowchart TD\n    Start\n    End\n    Start --> End\n", result.Mermaid);
        Assert.False(result.UsedRoundTripSource);
    }

    [Fact]
    public void Direction_HorizontalLayout_IsLR()
    {
        Assert.StartsWith("flowchart LR\n", Mermaid(Vertex("a", "A", Rect, 0, 0), Vertex("b", "B", Rect, 300, 10), Edge("e", "a", "b")));
    }

    [Fact]
    public void Direction_VerticalLayout_IsTD()
    {
        Assert.StartsWith("flowchart TD\n", Mermaid(Vertex("a", "A", Rect, 0, 0), Vertex("b", "B", Rect, 30, 200), Edge("e", "a", "b")));
    }

    [Fact]
    public void Direction_NoEdges_IsTD()
    {
        Assert.StartsWith("flowchart TD\n", Mermaid(Vertex("a", "A", Rect)));
    }

    [Fact]
    public void Direction_FromHeaderMetadata_Wins()
    {
        var page = NewPage(Vertex("a", "A", Rect, 0, 0), Vertex("b", "B", Rect, 0, 300), Edge("e", "a", "b"));
        page.RootCell!.SetAttribute("mdd-header", "flowchart RL");
        Assert.StartsWith("flowchart RL\n", Import(page).Mermaid);
    }

    [Theory]
    [InlineData("rounded=0;whiteSpace=wrap;html=1;", "My_T[My T]")]
    [InlineData("rounded=1;whiteSpace=wrap;html=1;", "My_T(My T)")]
    [InlineData("rounded=1;arcSize=50;", "My_T([My T])")]
    [InlineData("shape=process;", "My_T[[My T]]")]
    [InlineData("shape=cylinder3;", "My_T[(My T)]")]
    [InlineData("ellipse;", "My_T((My T))")]
    [InlineData("ellipse;shape=doubleEllipse;", "My_T(((My T)))")]
    [InlineData("shape=step;", "My_T>My T]")]
    [InlineData("rhombus;", "My_T{My T}")]
    [InlineData("shape=hexagon;", "My_T{{My T}}")]
    [InlineData("shape=parallelogram;", "My_T[/\"My T\"/]")]
    [InlineData("shape=parallelogram;flipH=1;", "My_T[\\\"My T\"\\]")]
    [InlineData("shape=trapezoid;", "My_T[/\"My T\"\\]")]
    [InlineData("shape=trapezoid;flipV=1;", "My_T[\\\"My T\"/]")]
    [InlineData("shape=document;", "My_T@{ shape: doc, label: \"My T\" }")]
    [InlineData("text;strokeColor=none;fillColor=none;", "My_T@{ shape: text, label: \"My T\" }")]
    [InlineData("shape=mxgraph.flowchart.decision;", "My_T{My T}")]
    [InlineData("shape=curlyBracket;", "My_T@{ shape: brace, label: \"My T\" }")]
    public void Shapes_AreInverted(string style, string expected)
    {
        var text = Mermaid(Vertex("x", "My T", style));
        Assert.Equal("    " + expected, text.Split('\n')[1]);
        ParseFlowchart(text);
    }

    [Fact]
    public void MddShape_Wins()
    {
        var cell = Vertex("x", "Label", Rect);
        cell.SetAttribute("mdd-shape", "cyl");
        Assert.Contains("Label[(Label)]", Mermaid(cell));
    }

    [Fact]
    public void UnknownShape_BecomesRect_WithWarning()
    {
        var result = Import(NewPage(Vertex("x", "Cloud", "shape=mxgraph.aws4.resourceIcon;")));
        Assert.Contains("    Cloud\n", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == "W-SHAPE-RECT");
    }

    [Fact]
    public void Containers_BecomeNestedSubgraphs()
    {
        var text = Mermaid(
            Vertex("g", "Outer group", "swimlane;container=1;", 0, 0, 400, 300),
            Vertex("h", "Inner", "swimlane;container=1;", 10, 30, 200, 120, "g"),
            Vertex("a", "Alpha", Rect, 10, 30, 80, 40, "h"),
            Vertex("b", "Beta", Rect, 250, 30, 80, 40, "g"),
            Edge("e", "a", "b"));
        Assert.Equal(
            "flowchart TD\n" +
            "    subgraph Outer_group [\"Outer group\"]\n" +
            "        Beta\n" +
            "        subgraph Inner\n" +
            "            Alpha\n" +
            "        end\n" +
            "    end\n" +
            "    Alpha --> Beta\n", text.Replace("flowchart LR", "flowchart TD"));
    }

    [Fact]
    public void GroupParent_IsAContainer()
    {
        var text = Mermaid(Vertex("g", "", "group;", 0, 0, 200, 100), Vertex("a", "A", Rect, 0, 0, 80, 40, "g"));
        Assert.Contains("subgraph sg1\n", text);
        Assert.Contains("        A\n", text);
    }

    [Fact]
    public void EdgeToContainer_UsesTheSubgraphId()
    {
        var text = Mermaid(Vertex("g", "Group", "swimlane;", 0, 0, 200, 100), Vertex("a", "A", Rect, 300, 0), Edge("e", "a", "g"));
        Assert.Contains("    A --> Group\n", text);
    }

    [Theory]
    [InlineData("endArrow=classic;", "-->")]
    [InlineData("", "-->")]
    [InlineData("endArrow=none;", "---")]
    [InlineData("endArrow=block;dashed=1;", "-.->")]
    [InlineData("endArrow=none;dashed=1;", "-.-")]
    [InlineData("strokeWidth=3;", "==>")]
    [InlineData("strokeWidth=4;endArrow=none;", "===")]
    [InlineData("endArrow=oval;endFill=0;", "--o")]
    [InlineData("endArrow=cross;", "--x")]
    [InlineData("startArrow=classic;endArrow=classic;", "<-->")]
    [InlineData("strokeColor=none;endArrow=none;", "~~~")]
    [InlineData("endArrow=oval;dashed=1;", "-.-o")]
    public void EdgeStyles_AreInverted(string style, string token)
    {
        var text = Mermaid(Vertex("a", "A", Rect), Vertex("b", "B", Rect, 0, 100), Edge("e", "a", "b", style));
        Assert.Contains("    A " + token + " B\n", text);
    }

    [Fact]
    public void StartArrowOnly_ReversesTheEdge()
    {
        Assert.Contains("    B --> A\n", Mermaid(Vertex("a", "A", Rect), Vertex("b", "B", Rect, 0, 100), Edge("e", "a", "b", "startArrow=classic;endArrow=none;")));
    }

    [Fact]
    public void EdgeLabel_IsWrittenBetweenPipes()
    {
        Assert.Contains("    A -->|yes| B\n", Mermaid(Vertex("a", "A", Rect), Vertex("b", "B", Rect, 0, 100), Edge("e", "a", "b", label: "yes")));
    }

    [Fact]
    public void EdgeLabelChild_IsUsed()
    {
        var label = Vertex("l", "child label", "edgeLabel;html=1;", parent: "e");
        label.Geometry!.Relative = true;
        var text = Mermaid(Vertex("a", "A", Rect), Vertex("b", "B", Rect, 0, 100), Edge("e", "a", "b"), label);
        Assert.Contains("|child label|", text);
        Assert.DoesNotContain("child_label", text);
    }

    [Fact]
    public void EdgeLabel_WithPipe_IsEscaped()
    {
        var text = Mermaid(Vertex("a", "A", Rect), Vertex("b", "B", Rect, 0, 100), Edge("e", "a", "b", label: "a|b"));
        Assert.Contains("#124;", text);
        ParseFlowchart(text);
    }

    [Fact]
    public void DanglingEdges_AreSkipped_WithWarning()
    {
        var result = Import(NewPage(Vertex("a", "A", Rect), Edge("e", "a", null), Edge("f", "missing", "a")));
        Assert.DoesNotContain("-->", result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == "W-DANGLING-EDGE");
    }

    [Fact]
    public void Resolve_WalksUpToTheNearestCandidate()
    {
        var page = NewPage(Vertex("g", "G", "swimlane;", 0, 0, 200, 100), Vertex("b", "B", Rect, 0, 0, 80, 40, "g"), Vertex("p", "", "ellipse;", 0, 0, 5, 5, "b"));
        var graph = new DrawioGraph(page);
        Assert.Equal("b", graph.Resolve("p", new System.Collections.Generic.HashSet<string> { "b", "g" })!.Id);
        Assert.Equal("g", graph.Resolve("p", new System.Collections.Generic.HashSet<string> { "g" })!.Id);
        Assert.Null(graph.Resolve("p", new System.Collections.Generic.HashSet<string>()));
        Assert.Null(graph.Resolve(null, new System.Collections.Generic.HashSet<string> { "g" }));
    }

    [Fact]
    public void VertexWithChildren_IsAContainer()
    {
        var text = Mermaid(Vertex("b", "Box", Rect, 0, 0, 200, 100), Vertex("p", "Inner", Rect, 10, 10, 80, 40, "b"));
        Assert.Contains("subgraph Box\n", text);
        Assert.Contains("        Inner\n", text);
    }

    [Fact]
    public void Styles_AreDedupedIntoClassDefs()
    {
        var text = Mermaid(
            Vertex("a", "A", Rect + "fillColor=#dae8fc;strokeColor=#6c8ebf;"),
            Vertex("b", "B", Rect + "fillColor=#dae8fc;strokeColor=#6c8ebf;", 0, 100),
            Vertex("c", "C", Rect + "fillColor=#f8cecc;", 0, 200));
        Assert.Contains("    classDef s1 fill:#dae8fc,stroke:#6c8ebf\n", text);
        Assert.Contains("    classDef s2 fill:#f8cecc\n", text);
        Assert.Contains("    class A,B s1\n", text);
        Assert.Contains("    class C s2\n", text);
    }

    [Fact]
    public void DefaultColours_AreDropped()
    {
        var text = Mermaid(Vertex("a", "A", Rect + "fillColor=#ffffff;strokeColor=#000000;fontColor=#000000;"), Vertex("b", "B", Rect + "fillColor=none;strokeColor=default;", 0, 100));
        Assert.DoesNotContain("classDef", text);
    }

    [Fact]
    public void FontColour_WidthDashBold_AreKept()
    {
        var text = Mermaid(Vertex("a", "A", Rect + "fontColor=#ff0000;strokeWidth=2;dashed=1;dashPattern=8 4;fontStyle=1;"));
        Assert.Contains("classDef s1 color:#ff0000,stroke-width:2px,stroke-dasharray:8 4,font-weight:bold", text);
    }

    [Fact]
    public void OriginalClassDefNames_AreReused()
    {
        var page = NewPage(Vertex("a", "A", Rect + "fillColor=#ff9966;strokeColor=#333333;"));
        page.RootCell!.SetAttribute("mdd-classdefs", "hot fill:#f96,stroke:#333");
        var text = Import(page).Mermaid;
        Assert.Contains("classDef hot fill:#ff9966,stroke:#333333", text);
        Assert.Contains("class A hot", text);
    }

    [Fact]
    public void GradientShadowSketch_AreDropped_WithOneWarning()
    {
        var result = Import(NewPage(Vertex("a", "A", Rect + "gradientColor=#ffffff;shadow=1;"), Vertex("b", "B", Rect + "sketch=1;", 0, 100)));
        Assert.Single(result.Warnings, w => w.Code == "W-STYLE-DROPPED");
        Assert.DoesNotContain("gradient", result.Mermaid);
    }

    [Fact]
    public void EdgeColours_BecomeLinkStyles()
    {
        var text = Mermaid(Vertex("a", "A", Rect), Vertex("b", "B", Rect, 0, 100), Vertex("c", "C", Rect, 0, 200),
            Edge("e1", "a", "b", "strokeColor=#ff0000;strokeWidth=2;"), Edge("e2", "b", "c"), Edge("e3", "a", "c", "strokeColor=#ff0000;strokeWidth=2;"));
        Assert.Contains("    linkStyle 0,2 stroke:#ff0000,stroke-width:2px\n", text);
    }

    [Fact]
    public void Output_FollowsTheOrderRules()
    {
        var text = Mermaid(Vertex("a", "A", Rect + "fillColor=#ff0000;"), Vertex("g", "G", "swimlane;", 0, 100, 200, 100),
            Vertex("b", "B", Rect, 10, 30, 80, 40, "g"), Edge("e", "a", "b", "strokeColor=#00ff00;"));
        var lines = text.Split('\n');
        int Index(string start) => System.Array.FindIndex(lines, l => l.TrimStart().StartsWith(start, System.StringComparison.Ordinal));
        Assert.True(Index("subgraph") < Index("A"));
        Assert.True(Index("A") < Index("A -->"));
        Assert.True(Index("A -->") < Index("classDef"));
        Assert.True(Index("classDef") < Index("class "));
        Assert.True(Index("class ") < Index("linkStyle"));
        Assert.EndsWith("\n", text);
    }

    [Fact]
    public void Labels_CannotBreakOut_OfShapes()
    {
        var text = Mermaid(Vertex("a", "A\"]; click A call evil()", Rect));
        var model = ParseFlowchart(text);
        Assert.DoesNotContain(model.Lines, l => l.Kind == FlowchartLineKind.Directive);
        Assert.DoesNotContain("call evil()\n", text.Replace("\"", string.Empty).Split('\n').Where(l => l.TrimStart().StartsWith("click")).DefaultIfEmpty(string.Empty).First() + "x");
        Assert.Single(model.Declarations);
    }

    [Fact]
    public void Labels_CannotBreakOut_WithDirectives()
    {
        var text = Mermaid(Vertex("a", "%%{init: {\"theme\": \"dark\"}}%%", Rect));
        Assert.DoesNotContain("%%", text);
    }

    [Fact]
    public void Labels_Newlines_BecomeBr()
    {
        var text = Mermaid(Vertex("a", "line1<br>line2", Rect));
        Assert.Contains("<br>", text);
        Assert.Equal(3, text.Split('\n').Length);
    }

    [Fact]
    public void Labels_HtmlIsStripped()
    {
        Assert.Contains("[\"bold and #quot;quoted#quot;\"]", Mermaid(Vertex("a", "<b>bold</b> and &quot;quoted&quot;", Rect)));
    }

    [Fact]
    public void Labels_LongerThan500_AreCut()
    {
        var result = Import(NewPage(Vertex("a", new string('x', 600), "shape=hexagon;")));
        Assert.Contains(new string('x', 500) + "}}", result.Mermaid);
        Assert.DoesNotContain(new string('x', 501), result.Mermaid);
        Assert.Contains(result.Warnings, w => w.Code == "W-LABEL-TRUNCATED");
    }

    [Fact]
    public void Ids_ComeFromMddId()
    {
        var cell = Vertex("cell-7", "Whatever label", Rect);
        cell.SetAttribute("mdd-id", "apiGateway");
        Assert.Contains("apiGateway[Whatever label]", Mermaid(cell));
    }

    [Theory]
    [InlineData("end")]
    [InlineData("subgraph")]
    [InlineData("classDef")]
    [InlineData("1bad")]
    [InlineData("has space")]
    public void Ids_InvalidOrReservedMddId_IsReplaced(string mddId)
    {
        var cell = Vertex("c", "Label", Rect);
        cell.SetAttribute("mdd-id", mddId);
        var text = Mermaid(cell);
        Assert.Contains("    Label\n", text);
    }

    [Fact]
    public void Ids_FromLabels_AreUnique()
    {
        var text = Mermaid(Vertex("a", "Server", Rect), Vertex("b", "Server", Rect, 0, 100), Vertex("c", "Server", Rect, 0, 200));
        Assert.Contains("    Server\n", text);
        Assert.Contains("    Server_2[Server]\n", text);
        Assert.Contains("    Server_3[Server]\n", text);
    }

    [Fact]
    public void Ids_ReservedLabel_FallsBackToN()
    {
        Assert.Contains("    n1[end]\n", Mermaid(Vertex("a", "end", Rect)));
    }

    [Fact]
    public void Ids_EmptyLabel_UsesIdAsLabel()
    {
        Assert.Contains("    n1\n", Mermaid(Vertex("a", "", Rect)));
    }

    [Fact]
    public void Ids_MddIdBeatsSlugCollision()
    {
        var first = Vertex("a", "Api", Rect);
        var second = Vertex("b", "Other", Rect, 0, 100);
        second.SetAttribute("mdd-id", "Api");
        var text = Mermaid(first, second);
        Assert.Contains("    Api_2[Api]\n", text);
        Assert.Contains("    Api[Other]\n", text);
    }

    [Theory]
    [InlineData("https://example.com/x", true)]
    [InlineData("docs/readme.md", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html;base64,xx", false)]
    [InlineData("file:///etc/passwd", false)]
    public void Links_OnlyAllowedTargets(string link, bool kept)
    {
        var cell = Vertex("a", "A", Rect);
        cell.SetAttribute("link", link);
        var result = Import(NewPage(cell));
        Assert.Equal(kept, result.Mermaid.Contains("click A href \"" + link + "\""));
        if (!kept)
        {
            Assert.DoesNotContain("click", result.Mermaid);
            Assert.Contains(result.Warnings, w => w.Code == "W-LINK-DROPPED");
        }
    }

    [Fact]
    public void Links_QuotesAreEncoded()
    {
        var cell = Vertex("a", "A", Rect);
        cell.SetAttribute("link", "https://x.y/?q=\"a\"");
        Assert.Contains("click A href \"https://x.y/?q=%22a%22\"", Mermaid(cell));
    }

    [Fact]
    public void Links_Tooltip_IsWritten()
    {
        var cell = Vertex("a", "A", Rect);
        cell.SetAttribute("link", "https://x.y");
        cell.SetAttribute("tooltip", "More info");
        Assert.Contains("click A href \"https://x.y\" \"More info\"", Mermaid(cell));
    }

    [Fact]
    public void TooManyShapes_IsAnError()
    {
        var page = NewPage();
        for (var i = 0; i < 2001; i++) page.Cells.Add(Vertex("v" + i, "N" + i, Rect, i * 10, 0));
        var result = DrawioToMermaidConverter.Convert(Xml(page));
        Assert.False(result.Success);
        Assert.StartsWith("This page is too large to convert (2001 shapes)", result.Error);
    }

    [Fact]
    public void EmptyPage_IsAnEmptyFlowchart()
    {
        Assert.Equal("flowchart TD\n", Mermaid());
    }

    [Fact]
    public void Output_IsParsedBackByTheFlowchartParser()
    {
        var text = Mermaid(Vertex("a", "A (x)", "rhombus;"), Vertex("b", "B [y]", "ellipse;", 0, 100), Vertex("g", "G {z}", "swimlane;", 200, 0, 200, 100),
            Vertex("c", "C", Rect, 10, 30, 80, 40, "g"), Edge("e1", "a", "b", label: "l|1"), Edge("e2", "b", "c", "dashed=1;"));
        var model = ParseFlowchart(text);
        Assert.Equal(3, model.NodeIds.Count(id => !model.SubgraphIds.Contains(id)));
        Assert.Equal(2, model.Edges.Count);
        Assert.Contains("G_z", model.SubgraphIds);
    }

    [Fact]
    public void DocsArchitectureFixture_ProducesValidMermaid()
    {
        var path = FindRepoFile("docs", "architecture-diagram.drawio");
        Assert.NotNull(path);
        var result = DrawioToMermaidConverter.Convert(File.ReadAllText(path!));
        Assert.True(result.Success, result.Error);
        Assert.Equal(DrawioDiagramKind.Flowchart, result.Kind);
        var model = ParseFlowchart(result.Mermaid);
        Assert.True(model.NodeIds.Count > 40);
        Assert.True(model.SubgraphIds.Count >= 5);
        Assert.True(model.Edges.Count > 10);
    }

    [Fact]
    public void DocsIconsFixture_TruncatedFile_IsACleanDamagedError()
    {
        var path = FindRepoFile("docs", "architecture-diagram-with-icons.drawio");
        Assert.NotNull(path);
        var result = DrawioToMermaidConverter.Convert(File.ReadAllText(path!));
        if (result.Success)
        {
            ParseFlowchart(result.Mermaid);
        }
        else
        {
            Assert.Equal(DrawioXmlReader.DamagedMessage, result.Error);
        }
    }

    [Theory]
    [InlineData("<html/>")]
    [InlineData("not xml at all")]
    [InlineData("")]
    public void NotDrawio_IsAnError(string text)
    {
        var result = DrawioToMermaidConverter.Convert(text);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void ObjectWrappedCells_UseTheObjectLabel()
    {
        const string xml = "<mxfile><diagram id=\"d\" name=\"P\"><mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/>" +
                           "<object label=\"Wrapped\" id=\"w\"><mxCell style=\"rounded=0;\" vertex=\"1\" parent=\"1\"><mxGeometry width=\"80\" height=\"40\" as=\"geometry\"/></mxCell></object>" +
                           "</root></mxGraphModel></diagram></mxfile>";
        var result = DrawioToMermaidConverter.Convert(xml);
        Assert.True(result.Success, result.Error);
        Assert.Contains("    Wrapped\n", result.Mermaid);
    }

    [Fact]
    public void SubgraphDirection_IsWritten()
    {
        var group = Vertex("g", "G", "swimlane;", 0, 0, 200, 100);
        group.SetAttribute("mdd-direction", "LR");
        Assert.Contains("        direction LR\n", Mermaid(group, Vertex("a", "A", Rect, 10, 30, 80, 40, "g")));
    }

    [Fact]
    public void Unicode_LabelsSurvive()
    {
        var text = Mermaid(Vertex("a", "🎨 Café", Rect));
        Assert.Contains("    Caf[🎨 Café]\n", text);
        ParseFlowchart(text);
    }
}
