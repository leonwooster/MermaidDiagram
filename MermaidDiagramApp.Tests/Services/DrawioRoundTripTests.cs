using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.DrawioConversionTestHelper;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Round-trip guarantees (a)–(d) of spec §5.5.</summary>
public class DrawioRoundTripTests
{
    public static IEnumerable<object[]> Sources()
    {
        yield return new object[] { "flowchart TD\n    A --> B" };
        yield return new object[] { "flowchart LR\n    A[Start] --> B{Decide}\n    B -->|yes| C((Done))\n    B -. no .-> D[(Store)]\n    classDef hot fill:#f96\n    class A hot" };
        yield return new object[] { "graph TD\n    subgraph one [Group one]\n        direction LR\n        a1 --> a2\n    end\n    subgraph two\n        b1\n    end\n    one --> two\n    %% a comment\n    click a1 href \"https://example.com\"" };
        yield return new object[] { "---\ntitle: With front matter\n---\n%%{init: {\"theme\": \"forest\"}}%%\nflowchart TB\n    x@{ shape: doc, label: \"Doc\" } ==> y>Flag]\n    linkStyle 0 stroke:#f00" };
        yield return new object[] { "flowchart TD\n    A[\"`**bold** label`\"] --- B[\"quote #quot;q#quot;\"]\n    %% @icon A aws:lambda\n    A ~~~ B" };
        yield return new object[] { "sequenceDiagram\n    autonumber\n    participant A as Alice\n    actor B\n    A->>+B: Hello\n    loop every minute\n        B-->>-A: Hi\n    end\n    Note over A,B: done" };
        yield return new object[] { "erDiagram\n    CUSTOMER ||--o{ ORDER : places\n    CUSTOMER {\n        string name PK \"the name\"\n    }" };
        yield return new object[] { "classDiagram\n    class Animal {\n        +String name\n        +eat() void\n    }\n    Animal <|-- Duck\n    Duck \"1\" --> \"*\" Egg : lays" };
        yield return new object[] { "stateDiagram-v2\n    [*] --> Idle\n    state Busy {\n        [*] --> Work\n        Work --> [*]\n    }\n    Idle --> Busy : start\n    Busy --> [*]" };
        yield return new object[] { "flowchart TD\n\n    A --> B\n\n\n    B --> C   \n" .TrimEnd('\n') };
    }

    private static string Reexport(DrawioPage page) => DrawioXmlWriter.Write(page);

    #region (a) export → import without edits = original

    [Theory]
    [MemberData(nameof(Sources))]
    public void A_ExportThenImport_IsByteForByte(string source)
    {
        var export = ExportOk(source);
        var import = DrawioToMermaidConverter.Convert(export.Xml);
        Assert.True(import.Success, import.Error);
        Assert.True(import.UsedRoundTripSource);
        Assert.Equal(source, import.Mermaid);
    }

    [Fact]
    public void A_CompressedExport_RoundTrips()
    {
        const string source = "flowchart TD\n    A --> B";
        var export = ExportOk(source, new DrawioExportOptions { Compressed = true });
        Assert.Equal(source, DrawioToMermaidConverter.Convert(export.Content).Mermaid);
    }

    [Fact]
    public void A_DrawioSvgExport_RoundTrips()
    {
        const string source = "flowchart TD\n    A --> B";
        var export = ExportOk(source, new DrawioExportOptions { Format = "drawio-svg" });
        var import = DrawioToMermaidConverter.Convert(export.Content);
        Assert.True(import.UsedRoundTripSource);
        Assert.Equal(source, import.Mermaid);
    }

    [Fact]
    public void A_MarkdownBlock_RoundTripsItsBlockText()
    {
        const string md = "# Title\n\n```mermaid\nflowchart TD\n    A --> B\n```\n";
        var export = MermaidToDrawioConverter.Convert(md, true, 0);
        Assert.Equal("flowchart TD\n    A --> B", DrawioToMermaidConverter.Convert(export.Xml).Mermaid);
    }

    #endregion

    #region (b) move/resize/reroute → same source

    [Theory]
    [MemberData(nameof(Sources))]
    public void B_MovingAndResizingShapes_KeepsTheSource(string source)
    {
        var page = Page(ExportOk(source));
        foreach (var cell in page.Vertices)
        {
            cell.Geometry!.X += 37;
            cell.Geometry.Y += 11;
            cell.Geometry.Width += 20;
            cell.Geometry.Height += 5;
        }
        var import = DrawioToMermaidConverter.Convert(Reexport(page));
        Assert.True(import.UsedRoundTripSource);
        Assert.Equal(source, import.Mermaid);
    }

    [Fact]
    public void B_ReroutingConnectors_KeepsTheSource()
    {
        const string source = "flowchart TD\n    A --> B\n    B --> C";
        var page = Page(ExportOk(source));
        foreach (var edge in page.Edges)
        {
            edge.Style.Set("exitX", "1").Set("exitY", "0.5").Set("entryX", "0").Set("entryY", "0.5");
            edge.Geometry!.Points.Add(new DrawioPoint(500, 500));
        }
        Assert.Equal(source, DrawioToMermaidConverter.Convert(Reexport(page)).Mermaid);
    }

    [Fact]
    public void B_DrawioRewritingFileAttributes_KeepsTheSource()
    {
        const string source = "flowchart TD\n    A --> B";
        var xml = ExportOk(source).Xml.Replace("host=\"MermaidDiagram\"", "host=\"Electron\"").Replace("version=\"24.7.0\"", "version=\"26.0.4\"");
        Assert.Equal(source, DrawioToMermaidConverter.Convert(xml).Mermaid);
    }

    #endregion

    #region (c) edits → regenerated, node ids preserved

    private static IReadOnlyList<string> NodeIds(string mermaid)
    {
        var model = ParseFlowchart(mermaid);
        return model.NodeIds.Where(id => !model.SubgraphIds.Contains(id)).ToList();
    }

    [Fact]
    public void C_LabelEdit_Regenerates_WithIdsPreserved()
    {
        const string source = "flowchart LR\n    apiGateway[API Gateway] --> authSvc(Auth)\n    authSvc --> userDb[(Users)]";
        var page = Page(ExportOk(source));
        Cell(page, "authSvc").Value = "Authentication service";
        var import = DrawioToMermaidConverter.Convert(Reexport(page));
        Assert.False(import.UsedRoundTripSource);
        Assert.Contains("authSvc(Authentication service)", import.Mermaid);
        Assert.Equal(new[] { "apiGateway", "authSvc", "userDb" }, NodeIds(import.Mermaid).OrderBy(x => x).ToArray());
        Assert.StartsWith("flowchart LR\n", import.Mermaid);
    }

    [Fact]
    public void C_ColourEdit_Regenerates_WithClassDef()
    {
        const string source = "flowchart TD\n    A --> B";
        var page = Page(ExportOk(source));
        Cell(page, "B").Style.Set("fillColor", "#d5e8d4");
        var text = DrawioToMermaidConverter.Convert(Reexport(page)).Mermaid;
        Assert.Contains("classDef s1 fill:#d5e8d4", text);
        Assert.Contains("class B s1", text);
        Assert.Contains("A --> B", text);
    }

    [Fact]
    public void C_AddedNode_IsPresent_AndOriginalIdsKept()
    {
        const string source = "flowchart TD\n    first[First] --> second[Second]";
        var page = Page(ExportOk(source));
        page.Cells.Add(Vertex("new-cell", "Third step", "rounded=1;whiteSpace=wrap;html=1;", 0, 300));
        page.Cells.Add(Edge("new-edge", "n-second", "new-cell"));
        var text = DrawioToMermaidConverter.Convert(Reexport(page)).Mermaid;
        var ids = NodeIds(text);
        Assert.Contains("first", ids);
        Assert.Contains("second", ids);
        Assert.Contains("Third_step(Third step)", text);
        Assert.Contains("second --> Third_step", text);
    }

    [Fact]
    public void C_IdsSurviveEvenWhenRootMetadataIsLost()
    {
        const string source = "flowchart TD\n    alpha --> beta";
        var page = Page(ExportOk(source));
        page.RootCell!.Attributes.Clear();
        var text = DrawioToMermaidConverter.Convert(Reexport(page)).Mermaid;
        Assert.Equal(new[] { "alpha", "beta" }, NodeIds(text).ToArray());
    }

    [Fact]
    public void C_SequenceLabelEdit_IsRegenerated()
    {
        var page = Page(ExportOk("sequenceDiagram\n    A->>B: hello"));
        page.Edges.Single().Value = "good morning";
        var text = DrawioToMermaidConverter.Convert(Reexport(page)).Mermaid;
        Assert.Equal("sequenceDiagram\n    participant A\n    participant B\n    A->>B: good morning\n", text);
    }

    [Fact]
    public void C_DeletedEdge_IsGone()
    {
        var page = Page(ExportOk("flowchart TD\n    A --> B\n    B --> C"));
        page.Cells.Remove(page.Edges.Last());
        var text = DrawioToMermaidConverter.Convert(Reexport(page)).Mermaid;
        Assert.Contains("A --> B", text);
        Assert.DoesNotContain("B --> C", text);
        Assert.Contains("    C\n", text);
    }

    #endregion

    #region (d) arbitrary draw.io → import → export → import is stable

    /// <summary>
    /// Stable = same Mermaid after export/import. The shortcut returns the block text (which never ends with a newline,
    /// as block boundaries drop trailing blank lines) while regenerated output ends with one, so compare modulo that.
    /// </summary>
    private static void AssertStable(string drawioXml)
    {
        var first = DrawioToMermaidConverter.Convert(drawioXml);
        Assert.True(first.Success, first.Error);
        var exported = ExportOk(first.Mermaid);
        var viaShortcut = DrawioToMermaidConverter.Convert(exported.Xml);
        Assert.True(viaShortcut.UsedRoundTripSource);
        Assert.Equal(first.Mermaid.TrimEnd('\n'), viaShortcut.Mermaid);
        var regenerated = Regenerate(exported.Xml);
        Assert.Equal(first.Mermaid, regenerated.Mermaid);
    }

    [Fact]
    public void D_HandBuiltFlowchart_IsStable()
    {
        AssertStable(Xml(NewPage(
            Vertex("a", "Load <b>balancer</b>", "rounded=1;whiteSpace=wrap;html=1;fillColor=#dae8fc;strokeColor=#6c8ebf;"),
            Vertex("g", "Web tier", "swimlane;container=1;", 200, 0, 300, 200),
            Vertex("b", "Server 1", "shape=cylinder3;", 10, 40, 80, 60, "g"),
            Vertex("c", "Is ok?", "rhombus;", 150, 40, 80, 80, "g"),
            Edge("e1", "a", "b", "endArrow=classic;dashed=1;", "http"),
            Edge("e2", "b", "c", "endArrow=none;strokeColor=#ff0000;strokeWidth=2;"),
            Edge("e3", "c", "a", "startArrow=classic;endArrow=classic;strokeWidth=3;"))));
    }

    [Fact]
    public void D_HandBuiltSequence_IsStable()
    {
        var a = Vertex("a", "Client", "shape=umlLifeline;", 0, 0, 100, 300);
        var b = Vertex("b", "Server", "shape=umlLifeline;", 200, 0, 100, 300);
        var m = Edge("m", "a", "b", "endArrow=block;endFill=1;", "GET /");
        m.Geometry!.SourcePoint = new DrawioPoint(50, 100);
        AssertStable(Xml(NewPage(a, b, m)));
    }

    [Fact]
    public void D_DocsArchitectureFixture_IsStable()
    {
        var path = FindRepoFile("docs", "architecture-diagram.drawio");
        Assert.NotNull(path);
        AssertStable(File.ReadAllText(path!));
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void D_RegeneratedSource_IsAFixpoint(string source)
    {
        var m1 = Regenerate(ExportOk(source).Xml).Mermaid;
        var m2 = Regenerate(ExportOk(m1).Xml).Mermaid;
        Assert.Equal(m1, m2);
    }

    /// <summary>A random but valid flowchart (ids, shapes, labels, links, optional subgraph and styles) from a seed.</summary>
    internal static string RandomFlowchart(int seed)
    {
        var random = new Random(seed);
        string[] shapes = { "[{0}]", "({0})", "([{0}])", "[[{0}]]", "[({0})]", "(({0}))", "{{{0}}}", "{{{{{0}}}}}", ">{0}]", "[/{0}/]", "[\\{0}\\]" };
        string[] words = { "Start", "Load data", "Check", "Save", "Retry", "Done", "API", "Queue", "Worker 2", "Cache" };
        string[] links = { "-->", "---", "-.->", "==>", "--o", "--x", "<-->", "-.-" };
        string[] dirs = { "TD", "LR", "BT", "RL" };
        var count = random.Next(1, 8);
        var ids = Enumerable.Range(0, count).Select(i => "n" + i + (random.Next(3) == 0 ? "_x" : string.Empty)).ToList();
        var sb = new StringBuilder("flowchart ").Append(dirs[random.Next(dirs.Length)]).Append('\n');
        var grouped = count > 2 && random.Next(2) == 0 ? ids.Take(2).ToList() : new List<string>();
        if (grouped.Count > 0)
        {
            sb.Append("    subgraph grp [Group ").Append(seed % 10).Append("]\n");
            foreach (var id in grouped) sb.Append("        ").Append(id).Append(string.Format(shapes[random.Next(shapes.Length)], words[random.Next(words.Length)])).Append('\n');
            sb.Append("    end\n");
        }
        foreach (var id in ids.Except(grouped)) sb.Append("    ").Append(id).Append(string.Format(shapes[random.Next(shapes.Length)], words[random.Next(words.Length)])).Append('\n');
        var edges = random.Next(0, count + 2);
        for (var i = 0; i < edges; i++)
        {
            var from = ids[random.Next(count)];
            var to = random.Next(5) == 0 && grouped.Count > 0 ? "grp" : ids[random.Next(count)];
            var link = links[random.Next(links.Length)];
            var label = random.Next(3) == 0 ? "|" + words[random.Next(words.Length)] + "|" : string.Empty;
            sb.Append("    ").Append(from).Append(' ').Append(link).Append(label).Append(' ').Append(to).Append('\n');
        }
        if (random.Next(2) == 0)
        {
            sb.Append("    classDef c1 fill:#").Append(random.Next(0x1000000).ToString("x6")).Append(",stroke:#333\n");
            sb.Append("    class ").Append(ids[0]).Append(" c1\n");
        }
        if (edges > 0 && random.Next(2) == 0) sb.Append("    linkStyle 0 stroke:#ff0000\n");
        return sb.ToString().TrimEnd('\n');
    }

    [Property(MaxTest = 60)]
    public bool Property_ExportImport_IsIdentity(int seed)
    {
        var source = RandomFlowchart(seed);
        var export = MermaidToDrawioConverter.Convert(source, false, 0);
        return export.Success && DrawioToMermaidConverter.Convert(export.Xml).Mermaid == source;
    }

    [Property(MaxTest = 60)]
    public bool Property_Regeneration_IsIdempotent_AndKeepsIds(int seed)
    {
        var source = RandomFlowchart(seed);
        var m1 = DrawioToMermaidConverter.Convert(MermaidToDrawioConverter.Convert(source, false, 0).Xml, new DrawioImportOptions { IgnoreRoundTripSource = true }).Mermaid;
        var m2 = DrawioToMermaidConverter.Convert(MermaidToDrawioConverter.Convert(m1, false, 0).Xml, new DrawioImportOptions { IgnoreRoundTripSource = true }).Mermaid;
        var original = ParseFlowchart(source);
        var regenerated = ParseFlowchart(m1);
        var idsKept = original.NodeIds.Where(id => !original.SubgraphIds.Contains(id)).All(id => regenerated.NodeIds.Contains(id));
        return m1 == m2 && idsKept && original.Edges.Count == regenerated.Edges.Count;
    }

    [Fact]
    public void RandomFlowchart_IsParseable()
    {
        for (var seed = 0; seed < 50; seed++) ParseFlowchart(RandomFlowchart(seed));
    }

    #endregion
}
