using System;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioXmlReaderTests
{
    private static DrawioDocument ReadOk(string text)
    {
        var result = DrawioXmlReader.Read(text);
        Assert.True(result.Success, result.Detail);
        return result.Document!;
    }

    private static DrawioDocument ReadFixture(string name) => ReadOk(DrawioTestData.Read(name));

    private static string Model(string cells) =>
        "<mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/>" + cells + "</root></mxGraphModel>";

    private static string MxFile(params string[] models) =>
        "<mxfile host=\"test\">" + string.Concat(models.Select((m, i) => $"<diagram id=\"d{i}\" name=\"P{i + 1}\">{m}</diagram>")) + "</mxfile>";

    private static void AssertDamaged(DrawioReadResult result)
    {
        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.Equal(DrawioXmlReader.DamagedMessage, result.Error);
    }

    // ---- mxfile / pages ----

    [Fact]
    public void MxFile_SinglePlainPage()
    {
        var doc = ReadOk(MxFile(Model("<mxCell id=\"a\" value=\"A\" vertex=\"1\" parent=\"1\"/>")));
        Assert.Equal(DrawioSourceKind.MxFile, doc.SourceKind);
        Assert.Single(doc.Pages);
        Assert.Equal("P1", doc.Pages[0].Name);
        Assert.Equal("d0", doc.Pages[0].Id);
        Assert.False(doc.Pages[0].WasCompressed);
        Assert.Equal(3, doc.Pages[0].Cells.Count);
    }

    [Fact]
    public void MxFile_MultiplePlainPages_KeepOrder()
    {
        var doc = ReadOk(MxFile(Model(""), Model("<mxCell id=\"x\" vertex=\"1\" parent=\"1\"/>"), Model("")));
        Assert.Equal(new[] { "P1", "P2", "P3" }, doc.Pages.Select(p => p.Name).ToArray());
        Assert.NotNull(doc.Pages[1].FindCell("x"));
    }

    [Fact]
    public void MxFile_FileAttributes_AreKept()
    {
        var doc = ReadFixture("architecture-diagram.drawio");
        Assert.Equal("app.diagrams.net", doc.FileAttributes["host"]);
        Assert.Equal("24.0.0", doc.FileAttributes["version"]);
    }

    [Fact]
    public void MxFile_MissingDiagramNameAndId_GetDefaults()
    {
        var doc = ReadOk("<mxfile><diagram>" + Model("") + "</diagram><diagram>" + Model("") + "</diagram></mxfile>");
        Assert.Equal(new[] { "Page-1", "Page-2" }, doc.Pages.Select(p => p.Name).ToArray());
        Assert.Equal("page-2", doc.Pages[1].Id);
    }

    [Fact]
    public void MxFile_EmptyDiagram_IsAnEmptyPage()
    {
        var doc = ReadOk("<mxfile><diagram id=\"e\" name=\"Blank\"></diagram></mxfile>");
        Assert.Single(doc.Pages);
        Assert.Equal(2, doc.Pages[0].Cells.Count);
        Assert.Empty(doc.Pages[0].Vertices);
    }

    [Fact]
    public void MxFile_WithoutDiagrams_IsDamaged()
    {
        AssertDamaged(DrawioXmlReader.Read("<mxfile host=\"x\"></mxfile>"));
    }

    [Fact]
    public void MxFile_ModelAttributes_AreKeptInOrder()
    {
        var page = ReadFixture("architecture-diagram.drawio").Pages[0];
        Assert.Equal("1434", page.ModelAttributes["dx"]);
        Assert.Equal("1600", page.ModelAttributes["pageWidth"]);
        Assert.Equal("dx", page.ModelAttributes.Keys.First());
    }

    [Fact]
    public void MxFile_ModelWithoutRoot_IsDamaged()
    {
        AssertDamaged(DrawioXmlReader.Read(MxFile("<mxGraphModel></mxGraphModel>")));
    }

    // ---- compressed ----

    [Fact]
    public void Compressed_SinglePage_IsInflated()
    {
        var doc = ReadFixture("compressed-single.drawio");
        var page = Assert.Single(doc.Pages);
        Assert.True(page.WasCompressed);
        Assert.Equal("Start (it's *here*)!", page.FindCell("a")!.Value);
        Assert.Equal("Décision → ✓", page.FindCell("b")!.Value);
        Assert.Equal("End 🎉", page.FindCell("c")!.Value);
        Assert.Equal(2, page.Edges.Count());
    }

    [Fact]
    public void Compressed_ThreePages()
    {
        var doc = ReadFixture("compressed-3pages.drawio");
        Assert.Equal(new[] { "Overview", "Details", "Empty-ish" }, doc.Pages.Select(p => p.Name).ToArray());
        Assert.All(doc.Pages, p => Assert.True(p.WasCompressed));
        Assert.Equal(new[] { 2, 3, 1 }, doc.Pages.Select(p => p.Vertices.Count()).ToArray());
    }

    [Fact]
    public void Compressed_OurOwnCompressedOutput_ReadsBack()
    {
        var page = DrawioPage.CreateEmpty("x", "Mine");
        page.Cells.Add(new DrawioCell("v") { ParentId = "1", IsVertex = true, Value = "Hello & <bye>" });
        var doc = ReadOk(DrawioXmlWriter.Write(page, new DrawioWriteOptions { Compressed = true }));
        Assert.True(doc.Pages[0].WasCompressed);
        Assert.Equal("Hello & <bye>", doc.Pages[0].FindCell("v")!.Value);
    }

    [Fact]
    public void Compressed_GarbagePayload_IsDamaged()
    {
        AssertDamaged(DrawioXmlReader.Read("<mxfile><diagram id=\"a\" name=\"b\">bm90IGRlZmxhdGU=</diagram></mxfile>"));
    }

    [Fact]
    public void Compressed_PayloadThatIsNotAGraphModel_IsDamaged()
    {
        var payload = DrawioCompression.Compress("<somethingElse/>");
        AssertDamaged(DrawioXmlReader.Read($"<mxfile><diagram id=\"a\" name=\"b\">{payload}</diagram></mxfile>"));
    }

    [Fact]
    public void Compressed_PayloadThatIsNotXml_IsDamaged()
    {
        var payload = DrawioCompression.Compress("just words");
        AssertDamaged(DrawioXmlReader.Read($"<mxfile><diagram id=\"a\" name=\"b\">{payload}</diagram></mxfile>"));
    }

    // ---- bare model ----

    [Fact]
    public void BareModel_IsOnePage()
    {
        var doc = ReadFixture("bare-model.xml");
        Assert.Equal(DrawioSourceKind.Model, doc.SourceKind);
        var page = Assert.Single(doc.Pages);
        Assert.Equal("Page-1", page.Name);
        Assert.Equal(2, page.Vertices.Count());
        Assert.Equal("v1", page.FindCell("x1")!.SourceId);
    }

    // ---- svg ----

    [Fact]
    public void Svg_PlainEmbeddedModel()
    {
        var doc = ReadFixture("svg-plain.drawio.svg");
        Assert.Equal(DrawioSourceKind.Svg, doc.SourceKind);
        var page = Assert.Single(doc.Pages);
        Assert.False(page.WasCompressed);
        Assert.Equal("In SVG", page.FindCell("s1")!.Value);
        Assert.Equal("Also <b>in</b> SVG", page.FindCell("s2")!.Value);
    }

    [Fact]
    public void Svg_CompressedEmbeddedModel()
    {
        var doc = ReadFixture("svg-compressed.drawio.svg");
        var page = Assert.Single(doc.Pages);
        Assert.True(page.WasCompressed);
        Assert.Equal(DrawioSourceKind.Svg, doc.SourceKind);
        Assert.Single(page.Edges);
    }

    [Fact]
    public void Svg_WithoutContent_IsNotDrawio()
    {
        var result = DrawioXmlReader.Read("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect/></svg>");
        Assert.False(result.Success);
        Assert.Equal(DrawioXmlReader.NotDrawioMessage, result.Error);
    }

    [Fact]
    public void Svg_ContentThatIsWholeCompressedMxFile_IsAccepted()
    {
        var inner = MxFile(Model("<mxCell id=\"q\" value=\"Q\" vertex=\"1\" parent=\"1\"/>"));
        var svg = $"<svg content=\"{DrawioCompression.Compress(inner)}\"/>";
        Assert.Equal("Q", ReadOk(svg).Pages[0].FindCell("q")!.Value);
    }

    [Fact]
    public void Svg_ContentWithBareModel_IsAccepted()
    {
        var svg = "<svg content=\"" + System.Security.SecurityElement.Escape(Model("<mxCell id=\"m\" vertex=\"1\" parent=\"1\"/>")) + "\"/>";
        var doc = ReadOk(svg);
        Assert.Equal(DrawioSourceKind.Svg, doc.SourceKind);
        Assert.NotNull(doc.Pages[0].FindCell("m"));
    }

    [Fact]
    public void Svg_ContentGarbage_IsDamaged()
    {
        var result = DrawioXmlReader.Read("<svg content=\"&lt;mxfile&gt;&lt;diagram\"/>");
        Assert.False(result.Success);
        Assert.Equal(DrawioSourceKind.Svg, result.Kind);
        Assert.Equal(DrawioXmlReader.DamagedMessage, result.Error);
    }

    // ---- entity-escaped / wrappers ----

    [Fact]
    public void EntityEscapedLabels_AreDecodedOnce()
    {
        var page = ReadFixture("wrapped-objects.drawio").Pages[0];
        Assert.Equal("Tom &amp; <b>Jerry</b>", page.FindCell("n-A")!.Value);
        Assert.Equal("Wrapped & escaped", page.Name);
    }

    [Fact]
    public void ObjectWrapper_LabelIdAndAttributes()
    {
        var cell = ReadFixture("wrapped-objects.drawio").Pages[0].FindCell("n-A")!;
        Assert.True(cell.IsWrapped);
        Assert.Equal("object", cell.WrapperElement);
        Assert.True(cell.IsVertex);
        Assert.Equal("1", cell.ParentId);
        Assert.Equal("A", cell.GetAttribute("mdd-id"));
        Assert.Equal("node", cell.GetAttribute("mdd-kind"));
        Assert.Equal("https://example.com/?a=1&b=2", cell.GetAttribute("link"));
        Assert.False(cell.Attributes.ContainsKey("id"));
        Assert.False(cell.Attributes.ContainsKey("label"));
        Assert.Equal("rounded", cell.Style.Keys.First());
    }

    [Fact]
    public void UserObjectWrapper_IsReadLikeObject()
    {
        var cell = ReadFixture("wrapped-objects.drawio").Pages[0].FindCell("n-B")!;
        Assert.Equal("UserObject", cell.WrapperElement);
        Assert.Equal("Line 1<br>Line 2", cell.Value);
        Assert.Equal("tip \"quoted\"", cell.GetAttribute("tooltip"));
        Assert.Equal("ellipse", cell.Style.BaseStyle);
    }

    [Fact]
    public void ObjectWrapper_OnRoot_CarriesMetadata()
    {
        var page = ReadFixture("wrapped-objects.drawio").Pages[0];
        var root = page.RootCell!;
        Assert.Equal("0", root.Id);
        Assert.Null(root.ParentId);
        Assert.Equal("flowchart TD\n    A --> B", root.GetAttribute("mdd-source"));
        Assert.Equal("flowchart", DrawioRoundTripMetadata.Read(page)!.Type);
    }

    [Fact]
    public void Edge_GeometryPointsAndRoles()
    {
        var edge = ReadFixture("wrapped-objects.drawio").Pages[0].FindCell("e-0")!;
        Assert.True(edge.IsEdge);
        Assert.False(edge.IsVertex);
        Assert.Equal("n-A", edge.SourceId);
        Assert.Equal("n-B", edge.TargetId);
        Assert.Equal("plain\ntwo lines", edge.Value);
        var g = edge.Geometry!;
        Assert.True(g.Relative);
        Assert.Equal(new[] { new DrawioPoint(100, 120), new DrawioPoint(110.5, 130) }, g.Points.ToArray());
        Assert.Equal(new DrawioPoint(100, 110), g.SourcePoint);
        Assert.Equal(new DrawioPoint(100, 150), g.TargetPoint);
        Assert.Equal(new DrawioPoint(-5, 3), g.Offset);
    }

    [Fact]
    public void EdgeLabelChild_IsAVertexParentedToTheEdge()
    {
        var label = ReadFixture("wrapped-objects.drawio").Pages[0].FindCell("lbl")!;
        Assert.Equal("e-0", label.ParentId);
        Assert.False(label.Connectable);
        Assert.Equal(-0.2, label.Geometry!.X, 3);
    }

    [Fact]
    public void Geometry_MissingOrBadNumbers_AreZero()
    {
        var page = ReadOk(Model("<mxCell id=\"a\" vertex=\"1\" parent=\"1\"><mxGeometry x=\"abc\" width=\"NaN\" height=\"1e400\" as=\"geometry\"/></mxCell>")).Pages[0];
        var g = page.FindCell("a")!.Geometry!;
        Assert.Equal(0, g.X);
        Assert.Equal(0, g.Width);
        Assert.Equal(0, g.Height);
    }

    [Fact]
    public void Structure_RootLayerAndStructuralCells()
    {
        var page = ReadFixture("architecture-diagram.drawio").Pages[0];
        Assert.Equal("0", page.RootCell!.Id);
        Assert.Equal("1", page.DefaultLayer!.Id);
        Assert.True(page.IsStructural(page.FindCell("1")!));
        Assert.False(page.IsStructural(page.FindCell("title")!));
    }

    [Fact]
    public void Cells_WithoutId_AreSkipped_UnknownElementsIgnored()
    {
        var page = ReadOk(Model("<mxCell value=\"no id\" vertex=\"1\" parent=\"1\"/><foo id=\"bar\"/><object label=\"x\"><mxCell vertex=\"1\"/></object>")).Pages[0];
        Assert.Equal(2, page.Cells.Count);
    }

    [Fact]
    public void DuplicateIds_KeepFirst_AndWarn()
    {
        var doc = ReadOk(MxFile(Model("<mxCell id=\"a\" value=\"first\" vertex=\"1\" parent=\"1\"/><mxCell id=\"a\" value=\"second\" vertex=\"1\" parent=\"1\"/>")));
        Assert.Equal("first", doc.Pages[0].FindCell("a")!.Value);
        Assert.Contains(doc.Warnings, w => w.Code == "W-DUPLICATE-ID");
    }

    [Fact]
    public void MissingParent_IsReparentedToLayer_WithWarning()
    {
        var doc = ReadOk(MxFile(Model("<mxCell id=\"a\" vertex=\"1\" parent=\"ghost\"/>")));
        Assert.Equal("1", doc.Pages[0].FindCell("a")!.ParentId);
        Assert.Contains(doc.Warnings, w => w.Code == "W-MISSING-PARENT");
    }

    [Fact]
    public void DanglingEdgeEnds_AreCleared()
    {
        var page = ReadOk(Model("<mxCell id=\"a\" vertex=\"1\" parent=\"1\"/><mxCell id=\"e\" edge=\"1\" parent=\"1\" source=\"a\" target=\"nowhere\"/>")).Pages[0];
        var edge = page.FindCell("e")!;
        Assert.Equal("a", edge.SourceId);
        Assert.Null(edge.TargetId);
    }

    [Fact]
    public void VertexAndEdgeFlags_AreExclusive()
    {
        var cell = ReadOk(Model("<mxCell id=\"a\" vertex=\"1\" edge=\"1\" parent=\"1\"/>")).Pages[0].FindCell("a")!;
        Assert.True(cell.IsVertex);
        Assert.False(cell.IsEdge);
    }

    [Fact]
    public void WhitespaceAndCommentsAroundRoot_AreIgnored()
    {
        var doc = ReadOk("﻿<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- saved -->\n" + MxFile(Model("")) + "\n<!-- end -->\n");
        Assert.Single(doc.Pages);
    }

    // ---- real-world fixtures ----

    [Fact]
    public void DocsFixture_ArchitectureDiagram_Has103Cells()
    {
        var page = Assert.Single(ReadFixture("architecture-diagram.drawio").Pages);
        Assert.Equal(103, page.Cells.Count);
        Assert.Equal(81, page.Vertices.Count());
        Assert.Equal(20, page.Edges.Count());
        Assert.Equal("presentation-layer", page.FindCell("mainwindow")!.ParentId);
        Assert.Equal("swimlane", page.FindCell("presentation-layer")!.Style.BaseStyle);
    }

    [Fact]
    public void DocsFixture_ArchitectureDiagramWithIcons_IsTruncated_AndReportedAsDamaged()
    {
        // The committed docs file stops after its 12th <mxCell> without closing tags: a real-world damaged file.
        var text = DrawioTestData.Read("architecture-diagram-with-icons.drawio");
        Assert.Equal(12, System.Text.RegularExpressions.Regex.Matches(text, "<mxCell").Count);
        var result = DrawioXmlReader.Read(text);
        AssertDamaged(result);
    }

    [Fact]
    public void DocsFixture_EmojiLabels_AreKept()
    {
        var page = ReadFixture("architecture-diagram.drawio").Pages[0];
        Assert.Equal("🖥️ Mermaid Diagram App - Architecture", page.FindCell("title")!.Value);
    }

    [Theory]
    [InlineData("desktop-roundtrip.drawio")]
    [InlineData("desktop-compressed.drawio")]
    [InlineData("desktop-edited.drawio.svg")]
    public void RealDesktopFiles_ReadWhenPresent(string name)
    {
        var path = "real-desktop/" + name;
        if (!DrawioTestData.Exists(path)) return; // placeholder until the manual Windows check M8 adds the file
        Assert.NotEmpty(ReadFixture(path).Pages);
    }

    // ---- sniff / detection ----

    [Theory]
    [InlineData("<mxfile><diagram/></mxfile>", DrawioSourceKind.MxFile)]
    [InlineData("<mxGraphModel><root/></mxGraphModel>", DrawioSourceKind.Model)]
    [InlineData("<svg content=\"x\"/>", DrawioSourceKind.Svg)]
    [InlineData("<svg/>", DrawioSourceKind.None)]
    [InlineData("<html/>", DrawioSourceKind.None)]
    [InlineData("flowchart TD", DrawioSourceKind.None)]
    [InlineData("", DrawioSourceKind.None)]
    [InlineData(null, DrawioSourceKind.None)]
    public void Sniff_RecognizesRootElements(string? text, DrawioSourceKind expected)
    {
        Assert.Equal(expected, DrawioXmlReader.Sniff(text));
    }

    [Fact]
    public void Sniff_DoesNotProcessDtd()
    {
        Assert.Equal(DrawioSourceKind.None, DrawioXmlReader.Sniff(DrawioTestData.Read("hostile-xxe.drawio")));
    }

    [Fact]
    public void IsPng_DetectsSignature()
    {
        Assert.True(DrawioXmlReader.IsPng(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }));
        Assert.False(DrawioXmlReader.IsPng(Encoding.ASCII.GetBytes("<mxfile>")));
    }

    [Fact]
    public void PngText_GivesPngMessage()
    {
        Assert.Equal(DrawioXmlReader.PngNotSupportedMessage, DrawioXmlReader.Read("\u0089PNG\r\n\u001a\n....").Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("flowchart TD\n A --> B")]
    [InlineData("<html><body/></html>")]
    public void NotDrawio_GivesNotDrawioMessage(string? text)
    {
        var result = DrawioXmlReader.Read(text);
        Assert.False(result.Success);
        Assert.Equal(DrawioXmlReader.NotDrawioMessage, result.Error);
    }

    [Theory]
    [InlineData("<mxfile><diagram>")]
    [InlineData("<mxfile></mxfile><mxfile></mxfile>")]
    [InlineData("<mxfile>\u0001</mxfile>")]
    public void MalformedXml_IsDamaged(string text)
    {
        AssertDamaged(DrawioXmlReader.Read(text));
    }

    // ---- hostile (T17) ----

    [Fact]
    public void Hostile_Settings_ProhibitDtdAndResolver()
    {
        var settings = DrawioXmlReader.CreateSettings();
        Assert.Equal(System.Xml.DtdProcessing.Prohibit, settings.DtdProcessing);
        Assert.Equal(0, settings.MaxCharactersFromEntities);
        Assert.Equal(20_000_000, settings.MaxCharactersInDocument);
        Assert.True(settings.IgnoreProcessingInstructions);
        Assert.True(settings.IgnoreComments);
    }

    [Fact]
    public void Hostile_Xxe_IsRejected()
    {
        var result = DrawioXmlReader.Read(DrawioTestData.Read("hostile-xxe.drawio"));
        AssertDamaged(result);
        Assert.DoesNotContain("root:", result.Detail ?? string.Empty);
    }

    [Fact]
    public void Hostile_BillionLaughs_IsRejectedQuickly()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        AssertDamaged(DrawioXmlReader.Read(DrawioTestData.Read("hostile-billion-laughs.drawio")));
        Assert.True(watch.ElapsedMilliseconds < 5000);
    }

    [Fact]
    public void Hostile_InflateBomb_IsRejected()
    {
        AssertDamaged(DrawioXmlReader.Read(DrawioTestData.Read("hostile-inflate-bomb.drawio")));
    }

    [Fact]
    public void Hostile_OversizedInput_IsRejectedWithoutParsing()
    {
        var text = "<mxfile><diagram>" + new string('A', 30 * 1024 * 1024) + "</diagram></mxfile>";
        AssertDamaged(DrawioXmlReader.Read(text));
    }

    [Fact]
    public void Hostile_ThirtyMegabyteBase64InSvg_IsRejected()
    {
        var text = "<svg content=\"" + new string('A', 30 * 1000 * 1000) + "\"/>";
        var result = DrawioXmlReader.Read(text);
        Assert.False(result.Success);
    }

    [Fact]
    public void Hostile_ParentCycle_IsRejected()
    {
        var result = DrawioXmlReader.Read(DrawioTestData.Read("hostile-parent-cycle.drawio"));
        AssertDamaged(result);
        Assert.Contains("cycle", result.Detail);
    }

    [Fact]
    public void Hostile_SelfParent_IsRejected()
    {
        AssertDamaged(DrawioXmlReader.Read(MxFile(Model("<mxCell id=\"a\" vertex=\"1\" parent=\"a\"/>"))));
    }

    [Fact]
    public void Hostile_DeepNesting_IsRejected()
    {
        var result = DrawioXmlReader.Read(DrawioTestData.Read("hostile-deep-nesting.drawio"));
        AssertDamaged(result);
        Assert.Contains("deeper", result.Detail);
    }

    [Fact]
    public void Hostile_NestingAtTheCap_IsAccepted()
    {
        var cells = new StringBuilder();
        // Root (depth 0) → layer (1) → 63 containers: deepest depth is 64.
        for (var i = 0; i < 63; i++)
            cells.Append($"<mxCell id=\"d{i}\" vertex=\"1\" parent=\"{(i == 0 ? "1" : "d" + (i - 1))}\"/>");
        Assert.True(DrawioXmlReader.Read(MxFile(Model(cells.ToString()))).Success);
    }

    [Fact]
    public void Hostile_25000Cells_IsRejected()
    {
        var cells = new StringBuilder();
        for (var i = 0; i < 25_000; i++) cells.Append("<mxCell id=\"c").Append(i).Append("\" vertex=\"1\" parent=\"1\"/>");
        var result = DrawioXmlReader.Read(MxFile(Model(cells.ToString())));
        AssertDamaged(result);
        Assert.Contains("20000", result.Detail);
    }

    [Fact]
    public void Hostile_TooManyPages_IsRejected()
    {
        var pages = Enumerable.Repeat(Model(""), DrawioXmlReader.MaxPages + 1).ToArray();
        AssertDamaged(DrawioXmlReader.Read(MxFile(pages)));
    }

    [Fact]
    public void Hostile_FiftyPages_IsAccepted()
    {
        var pages = Enumerable.Repeat(Model(""), DrawioXmlReader.MaxPages).ToArray();
        Assert.Equal(50, ReadOk(MxFile(pages)).Pages.Count);
    }

    [Fact]
    public void Hostile_ProcessingInstructionsAreIgnored()
    {
        var doc = ReadOk("<?xml-stylesheet href=\"evil.xsl\"?>" + MxFile(Model("")));
        Assert.Single(doc.Pages);
    }

    [Fact]
    public void Hostile_ScriptInLabel_IsJustData()
    {
        var page = ReadOk(Model("<mxCell id=\"a\" value=\"&lt;script&gt;alert(1)&lt;/script&gt;\" style=\"html=1;\" vertex=\"1\" parent=\"1\"/>")).Pages[0];
        var cell = page.FindCell("a")!;
        Assert.Equal("<script>alert(1)</script>", cell.Value);
        Assert.Equal(string.Empty, DrawioLabelText.ToPlainText(cell.Value, cell.Style));
    }

    [Fact]
    public void Read_NeverThrows_OnRandomInputs()
    {
        var random = new Random(1234);
        for (var i = 0; i < 200; i++)
        {
            var bytes = new byte[random.Next(1, 200)];
            random.NextBytes(bytes);
            var text = (i % 2 == 0 ? "<mxfile><diagram>" : "<") + Encoding.Latin1.GetString(bytes);
            var result = DrawioXmlReader.Read(text);
            Assert.False(result.Success && result.Document == null);
        }
    }
}
