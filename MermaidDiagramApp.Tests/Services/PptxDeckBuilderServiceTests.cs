using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.6 PowerPoint export: package structure (entries, content types, relationships), the
/// PresentationML/DrawingML content, image fitting, text sanitizing, determinism, and an
/// independent schema check with the Open XML SDK validator.
/// </summary>
public sealed class PptxDeckBuilderServiceTests
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Ct = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";
    private static readonly XNamespace Ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";

    private static readonly DateTimeOffset Fixed = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    private static readonly PptxDeckOptions FixedOptions = new() { Created = Fixed };

    /// <summary>A real 1×1 PNG with IHDR claiming <paramref name="width"/> × <paramref name="height"/>.</summary>
    internal static byte[] FakePng(int width, int height, byte marker = 0)
    {
        var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width,
            (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height,
            8, 6, 0, 0, 0, 0, 0, 0, 0, marker };
        return bytes;
    }

    private static PptxDeckContent TwoDiagrams(string? notes = null) => new("My Deck", new[]
    {
        new PptxSlideContent("Flow", FakePng(800, 400, 1), 800, 400) { AltText = "A flowchart", Notes = notes },
        new PptxSlideContent("Sequence", FakePng(300, 600, 2), 300, 600) { AltText = "A sequence" }
    });

    private static Dictionary<string, byte[]> Entries(byte[] pptx)
    {
        using var zip = new ZipArchive(new MemoryStream(pptx), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var s = e.Open();
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        });
    }

    private static List<string> EntryNames(byte[] pptx)
    {
        using var zip = new ZipArchive(new MemoryStream(pptx), ZipArchiveMode.Read);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    private static XDocument Xml(Dictionary<string, byte[]> entries, string name) =>
        XDocument.Parse(Encoding.UTF8.GetString(entries[name]));

    private static string RelsPathFor(string part)
    {
        if (part.Length == 0) return "_rels/.rels";
        var dir = Path.GetDirectoryName(part)!.Replace('\\', '/');
        return (dir.Length == 0 ? "" : dir + "/") + "_rels/" + Path.GetFileName(part) + ".rels";
    }

    private static string ResolveTarget(string sourcePart, string target)
    {
        var baseDir = sourcePart == "" ? "" : Path.GetDirectoryName(sourcePart)!.Replace('\\', '/');
        var segments = (baseDir.Length == 0 ? new List<string>() : baseDir.Split('/').ToList());
        foreach (var s in target.Split('/'))
        {
            if (s == "..") segments.RemoveAt(segments.Count - 1);
            else if (s != ".") segments.Add(s);
        }
        return string.Join("/", segments);
    }

    private static Dictionary<string, string> RelTargets(Dictionary<string, byte[]> entries, string part)
    {
        var rels = Xml(entries, RelsPathFor(part));
        return rels.Root!.Elements(Rels + "Relationship").ToDictionary(r => (string)r.Attribute("Id")!, r => ResolveTarget(part, (string)r.Attribute("Target")!));
    }

    #region Package structure

    [Fact]
    public void EntryList_IsExactAndOrdered()
    {
        var names = EntryNames(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions));
        Assert.Equal(new[]
        {
            "[Content_Types].xml",
            "_rels/.rels",
            "docProps/core.xml",
            "docProps/app.xml",
            "ppt/presentation.xml",
            "ppt/_rels/presentation.xml.rels",
            "ppt/presProps.xml",
            "ppt/viewProps.xml",
            "ppt/tableStyles.xml",
            "ppt/theme/theme1.xml",
            "ppt/slideMasters/slideMaster1.xml",
            "ppt/slideMasters/_rels/slideMaster1.xml.rels",
            "ppt/slideLayouts/slideLayout1.xml",
            "ppt/slideLayouts/_rels/slideLayout1.xml.rels",
            "ppt/slideLayouts/slideLayout2.xml",
            "ppt/slideLayouts/_rels/slideLayout2.xml.rels",
            "ppt/slides/slide1.xml",
            "ppt/slides/_rels/slide1.xml.rels",
            "ppt/slides/slide2.xml",
            "ppt/slides/_rels/slide2.xml.rels",
            "ppt/slides/slide3.xml",
            "ppt/slides/_rels/slide3.xml.rels",
            "ppt/media/image1.png",
            "ppt/media/image2.png",
        }, names);
    }

    [Fact]
    public void EntryList_WithNotes_AddsNotesMasterThemeAndNotesSlides()
    {
        var names = EntryNames(PptxDeckBuilderService.Build(TwoDiagrams("Say hi"), FixedOptions));
        Assert.Contains("ppt/notesMasters/notesMaster1.xml", names);
        Assert.Contains("ppt/notesMasters/_rels/notesMaster1.xml.rels", names);
        Assert.Contains("ppt/theme/theme2.xml", names);
        Assert.Contains("ppt/notesSlides/notesSlide1.xml", names);
        Assert.Contains("ppt/notesSlides/_rels/notesSlide1.xml.rels", names);
        Assert.DoesNotContain("ppt/notesSlides/notesSlide2.xml", names);
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Fact]
    public void NoNotes_NoNotesParts()
    {
        var names = EntryNames(PptxDeckBuilderService.Build(TwoDiagrams("   "), FixedOptions));
        Assert.DoesNotContain(names, n => n.Contains("notes", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("ppt/theme/theme2.xml", names);
        var presentation = Xml(Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions)), "ppt/presentation.xml");
        Assert.Null(presentation.Root!.Element(P + "notesMasterIdLst"));
    }

    [Fact]
    public void ContentTypes_IsFirstAndCoversEveryPart()
    {
        var bytes = PptxDeckBuilderService.Build(TwoDiagrams("n"), FixedOptions);
        var names = EntryNames(bytes);
        Assert.Equal("[Content_Types].xml", names[0]);

        var types = Xml(Entries(bytes), "[Content_Types].xml").Root!;
        Assert.Equal(Ct + "Types", types.Name);
        var defaults = types.Elements(Ct + "Default").ToDictionary(d => (string)d.Attribute("Extension")!, d => (string)d.Attribute("ContentType")!);
        Assert.Equal("application/vnd.openxmlformats-package.relationships+xml", defaults["rels"]);
        Assert.Equal("application/xml", defaults["xml"]);
        Assert.Equal("image/png", defaults["png"]);

        var overrides = types.Elements(Ct + "Override").ToDictionary(o => (string)o.Attribute("PartName")!, o => (string)o.Attribute("ContentType")!);
        foreach (var name in names.Skip(1))
        {
            var ext = Path.GetExtension(name).TrimStart('.');
            if (ext is "rels" or "png")
            {
                Assert.False(overrides.ContainsKey("/" + name), name);
                continue;
            }
            Assert.True(overrides.ContainsKey("/" + name), $"no Override for {name}");
        }
        Assert.All(overrides.Keys, k => Assert.Contains(k.TrimStart('/'), names));
    }

    [Theory]
    [InlineData("/ppt/presentation.xml", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml")]
    [InlineData("/ppt/slides/slide1.xml", "application/vnd.openxmlformats-officedocument.presentationml.slide+xml")]
    [InlineData("/ppt/slideLayouts/slideLayout2.xml", "application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml")]
    [InlineData("/ppt/slideMasters/slideMaster1.xml", "application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml")]
    [InlineData("/ppt/theme/theme1.xml", "application/vnd.openxmlformats-officedocument.theme+xml")]
    [InlineData("/ppt/theme/theme2.xml", "application/vnd.openxmlformats-officedocument.theme+xml")]
    [InlineData("/ppt/notesMasters/notesMaster1.xml", "application/vnd.openxmlformats-officedocument.presentationml.notesMaster+xml")]
    [InlineData("/ppt/notesSlides/notesSlide1.xml", "application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml")]
    [InlineData("/ppt/presProps.xml", "application/vnd.openxmlformats-officedocument.presentationml.presProps+xml")]
    [InlineData("/ppt/viewProps.xml", "application/vnd.openxmlformats-officedocument.presentationml.viewProps+xml")]
    [InlineData("/ppt/tableStyles.xml", "application/vnd.openxmlformats-officedocument.presentationml.tableStyles+xml")]
    [InlineData("/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml")]
    [InlineData("/docProps/app.xml", "application/vnd.openxmlformats-officedocument.extended-properties+xml")]
    public void ContentTypes_OverridesHaveTheRightTypes(string part, string contentType)
    {
        var types = Xml(Entries(PptxDeckBuilderService.Build(TwoDiagrams("n"), FixedOptions)), "[Content_Types].xml").Root!;
        var match = types.Elements(Ct + "Override").Single(o => (string)o.Attribute("PartName")! == part);
        Assert.Equal(contentType, (string)match.Attribute("ContentType")!);
    }

    [Fact]
    public void EveryRelationshipTargetExists_AndIdsAreSequential()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams("notes"), FixedOptions));
        var relsParts = entries.Keys.Where(k => k.EndsWith(".rels", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(relsParts);
        foreach (var relsPart in relsParts)
        {
            var source = relsPart == "_rels/.rels" ? "" : relsPart.Replace("_rels/", "").Replace(".rels", "");
            if (source.Length > 0) Assert.True(entries.ContainsKey(source), $"rels without source part: {relsPart}");

            var relationships = Xml(entries, relsPart).Root!.Elements(Rels + "Relationship").ToList();
            var ids = relationships.Select(r => (string)r.Attribute("Id")!).ToList();
            Assert.Equal(Enumerable.Range(1, ids.Count).Select(i => "rId" + i), ids);
            foreach (var relationship in relationships)
            {
                var target = ResolveTarget(source, (string)relationship.Attribute("Target")!);
                Assert.True(entries.ContainsKey(target), $"{relsPart}: missing target {target}");
            }
        }
    }

    [Fact]
    public void RootRels_PointAtPresentationAndProperties()
    {
        var targets = RelTargets(Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions)), "");
        Assert.Equal("ppt/presentation.xml", targets["rId1"]);
        Assert.Equal("docProps/core.xml", targets["rId2"]);
        Assert.Equal("docProps/app.xml", targets["rId3"]);
    }

    [Fact]
    public void PresentationRels_FollowTheSpecOrder()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams("n"), FixedOptions));
        var targets = RelTargets(entries, "ppt/presentation.xml");
        Assert.Equal(new[]
        {
            "ppt/slideMasters/slideMaster1.xml", "ppt/slides/slide1.xml", "ppt/slides/slide2.xml", "ppt/slides/slide3.xml",
            "ppt/notesMasters/notesMaster1.xml", "ppt/presProps.xml", "ppt/viewProps.xml", "ppt/theme/theme1.xml", "ppt/tableStyles.xml"
        }, targets.OrderBy(t => int.Parse(t.Key.Substring(3))).Select(t => t.Value));
    }

    [Fact]
    public void EveryXmlPart_ParsesWithTheExpectedRoot()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams("n"), FixedOptions));
        var expected = new Dictionary<string, XName>
        {
            ["ppt/presentation.xml"] = P + "presentation",
            ["ppt/presProps.xml"] = P + "presentationPr",
            ["ppt/viewProps.xml"] = P + "viewPr",
            ["ppt/tableStyles.xml"] = A + "tblStyleLst",
            ["ppt/theme/theme1.xml"] = A + "theme",
            ["ppt/theme/theme2.xml"] = A + "theme",
            ["ppt/slideMasters/slideMaster1.xml"] = P + "sldMaster",
            ["ppt/slideLayouts/slideLayout1.xml"] = P + "sldLayout",
            ["ppt/slideLayouts/slideLayout2.xml"] = P + "sldLayout",
            ["ppt/slides/slide1.xml"] = P + "sld",
            ["ppt/slides/slide2.xml"] = P + "sld",
            ["ppt/notesMasters/notesMaster1.xml"] = P + "notesMaster",
            ["ppt/notesSlides/notesSlide1.xml"] = P + "notes",
            ["docProps/core.xml"] = XName.Get("coreProperties", "http://schemas.openxmlformats.org/package/2006/metadata/core-properties"),
            ["docProps/app.xml"] = Ep + "Properties",
            ["_rels/.rels"] = Rels + "Relationships",
        };
        foreach (var (name, root) in expected) Assert.Equal(root, Xml(entries, name).Root!.Name);

        foreach (var name in entries.Keys.Where(k => k.EndsWith(".xml") || k.EndsWith(".rels")))
        {
            var text = Encoding.UTF8.GetString(entries[name]);
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>", text, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(XDocument.Parse(text).Root);
        }
    }

    #endregion

    #region Presentation, master, layouts, theme

    [Fact]
    public void Presentation_SizesAndIds()
    {
        var p = Xml(Entries(PptxDeckBuilderService.Build(TwoDiagrams("n"), FixedOptions)), "ppt/presentation.xml").Root!;
        var size = p.Element(P + "sldSz")!;
        Assert.Equal("12192000", (string)size.Attribute("cx")!);
        Assert.Equal("6858000", (string)size.Attribute("cy")!);
        var notes = p.Element(P + "notesSz")!;
        Assert.Equal("6858000", (string)notes.Attribute("cx")!);
        Assert.Equal("9144000", (string)notes.Attribute("cy")!);

        var master = p.Element(P + "sldMasterIdLst")!.Element(P + "sldMasterId")!;
        Assert.Equal("2147483648", (string)master.Attribute("id")!);
        Assert.Equal("rId1", (string)master.Attribute(R + "id")!);

        var slideIds = p.Element(P + "sldIdLst")!.Elements(P + "sldId").ToList();
        Assert.Equal(new[] { "256", "257", "258" }, slideIds.Select(s => (string)s.Attribute("id")!));
        Assert.Equal(new[] { "rId2", "rId3", "rId4" }, slideIds.Select(s => (string)s.Attribute(R + "id")!));
        Assert.Equal("rId5", (string)p.Element(P + "notesMasterIdLst")!.Element(P + "notesMasterId")!.Attribute(R + "id")!);

        Assert.Equal(12192000, PptxDeckBuilderService.SlideWidthEmu);
        Assert.Equal(6858000, PptxDeckBuilderService.SlideHeightEmu);
    }

    [Fact]
    public void Master_HasPlaceholdersClrMapLayoutsAndTextStyles()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions));
        var master = Xml(entries, "ppt/slideMasters/slideMaster1.xml").Root!;
        var phTypes = master.Descendants(P + "ph").Select(ph => (string)ph.Attribute("type")!).ToList();
        Assert.Contains("title", phTypes);
        Assert.Contains("body", phTypes);
        var clrMap = master.Element(P + "clrMap")!;
        Assert.Equal("lt1", (string)clrMap.Attribute("bg1")!);
        Assert.Equal("dk1", (string)clrMap.Attribute("tx1")!);
        Assert.Equal(12, clrMap.Attributes().Count());
        var layoutIds = master.Element(P + "sldLayoutIdLst")!.Elements(P + "sldLayoutId").ToList();
        Assert.Equal(new[] { "2147483649", "2147483650" }, layoutIds.Select(l => (string)l.Attribute("id")!));
        var targets = RelTargets(entries, "ppt/slideMasters/slideMaster1.xml");
        Assert.Equal("ppt/slideLayouts/slideLayout1.xml", targets[(string)layoutIds[0].Attribute(R + "id")!]);
        Assert.Equal("ppt/slideLayouts/slideLayout2.xml", targets[(string)layoutIds[1].Attribute(R + "id")!]);
        Assert.Contains("ppt/theme/theme1.xml", targets.Values);
        Assert.NotNull(master.Element(P + "txStyles")!.Element(P + "titleStyle"));
    }

    [Fact]
    public void Layouts_TitleAndTitleOnly_ReferenceTheMaster()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions));
        var title = Xml(entries, "ppt/slideLayouts/slideLayout1.xml").Root!;
        Assert.Equal("title", (string)title.Attribute("type")!);
        Assert.Equal(new[] { "ctrTitle", "subTitle" }, title.Descendants(P + "ph").Select(ph => (string)ph.Attribute("type")!));
        var titleOnly = Xml(entries, "ppt/slideLayouts/slideLayout2.xml").Root!;
        Assert.Equal("titleOnly", (string)titleOnly.Attribute("type")!);
        Assert.Equal(new[] { "title" }, titleOnly.Descendants(P + "ph").Select(ph => (string)ph.Attribute("type")!));
        Assert.Equal("ppt/slideMasters/slideMaster1.xml", RelTargets(entries, "ppt/slideLayouts/slideLayout1.xml")["rId1"]);
        Assert.Equal("ppt/slideMasters/slideMaster1.xml", RelTargets(entries, "ppt/slideLayouts/slideLayout2.xml")["rId1"]);
    }

    [Theory]
    [InlineData("CF222E", "CF222E")]
    [InlineData("abcdef", "ABCDEF")]
    [InlineData("#123456", "0969DA")]
    [InlineData("12345", "0969DA")]
    [InlineData("GGGGGG", "0969DA")]
    [InlineData("", "0969DA")]
    public void Theme_FullColorScheme_Accent1FromOptions(string accent, string expected)
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions with { AccentHex = accent }));
        var theme = Xml(entries, "ppt/theme/theme1.xml").Root!;
        var scheme = theme.Descendants(A + "clrScheme").Single();
        Assert.Equal(new[] { "dk1", "lt1", "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink" },
            scheme.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(expected, (string)scheme.Element(A + "accent1")!.Element(A + "srgbClr")!.Attribute("val")!);
    }

    [Fact]
    public void Theme_FontAndFormatScheme()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions with { LatinFont = "Inter" }));
        var theme = Xml(entries, "ppt/theme/theme1.xml").Root!;
        var fonts = theme.Descendants(A + "fontScheme").Single();
        Assert.Equal("Inter", (string)fonts.Element(A + "majorFont")!.Element(A + "latin")!.Attribute("typeface")!);
        Assert.Equal("Inter", (string)fonts.Element(A + "minorFont")!.Element(A + "latin")!.Attribute("typeface")!);
        var fmt = theme.Descendants(A + "fmtScheme").Single();
        Assert.Equal(3, fmt.Element(A + "fillStyleLst")!.Elements().Count());
        Assert.Equal(3, fmt.Element(A + "lnStyleLst")!.Elements().Count());
        Assert.Equal(3, fmt.Element(A + "effectStyleLst")!.Elements().Count());
        Assert.Equal(3, fmt.Element(A + "bgFillStyleLst")!.Elements().Count());
    }

    [Fact]
    public void TableStyles_HaveTheDefaultStyleId()
    {
        var tbl = Xml(Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions)), "ppt/tableStyles.xml").Root!;
        Assert.Equal("{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}", (string)tbl.Attribute("def")!);
    }

    #endregion

    #region Slides

    [Fact]
    public void TitleSlide_HasDeckTitleAndDefaultSubtitle()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions));
        var slide = Xml(entries, "ppt/slides/slide1.xml").Root!;
        var shapes = slide.Descendants(P + "sp").ToList();
        string TextOf(string type) => string.Concat(shapes.Single(s => s.Descendants(P + "ph").Any(ph => (string)ph.Attribute("type")! == type)).Descendants(A + "t").Select(t => t.Value));
        Assert.Equal("My Deck", TextOf("ctrTitle"));
        Assert.Equal("Generated with MermaidDiagram", TextOf("subTitle"));
        Assert.Equal("ppt/slideLayouts/slideLayout1.xml", RelTargets(entries, "ppt/slides/slide1.xml")["rId1"]);
    }

    [Fact]
    public void TitleSlide_UsesSubtitle_AndCanBeOmitted()
    {
        var deck = TwoDiagrams() with { Subtitle = "Q3 review" };
        var slide = Xml(Entries(PptxDeckBuilderService.Build(deck, FixedOptions)), "ppt/slides/slide1.xml");
        Assert.Contains("Q3 review", slide.Descendants(A + "t").Select(t => t.Value));

        var names = EntryNames(PptxDeckBuilderService.Build(deck, FixedOptions with { IncludeTitleSlide = false }));
        Assert.Equal(2, names.Count(n => n.StartsWith("ppt/slides/slide", StringComparison.Ordinal)));
        var app = Xml(Entries(PptxDeckBuilderService.Build(deck, FixedOptions with { IncludeTitleSlide = false })), "docProps/app.xml").Root!;
        Assert.Equal("2", app.Element(Ep + "Slides")!.Value);
    }

    [Fact]
    public void SlideCount_IsDiagramsPlusOne()
    {
        var deck = new PptxDeckContent("D", Enumerable.Range(1, 5).Select(i => new PptxSlideContent($"S{i}", FakePng(10, 10), 10, 10)).ToList());
        var names = EntryNames(PptxDeckBuilderService.Build(deck, FixedOptions));
        Assert.Equal(6, names.Count(n => n.StartsWith("ppt/slides/slide", StringComparison.Ordinal)));
        Assert.Equal(5, names.Count(n => n.StartsWith("ppt/media/", StringComparison.Ordinal)));
    }

    [Fact]
    public void DiagramSlide_PictureEmbedsTheInputBytes_WithFittedTransformAndAltText()
    {
        var content = TwoDiagrams();
        var entries = Entries(PptxDeckBuilderService.Build(content, FixedOptions));
        for (var k = 0; k < 2; k++)
        {
            var part = $"ppt/slides/slide{k + 2}.xml";
            var slide = Xml(entries, part).Root!;
            Assert.Equal(new[] { "title" }, slide.Descendants(P + "ph").Select(ph => (string)ph.Attribute("type")!));
            Assert.Equal(content.Slides[k].Title, string.Concat(slide.Descendants(P + "sp").First().Descendants(A + "t").Select(t => t.Value)));

            var pic = slide.Descendants(P + "pic").Single();
            var embed = (string)pic.Descendants(A + "blip").Single().Attribute(R + "embed")!;
            var targets = RelTargets(entries, part);
            Assert.Equal("ppt/slideLayouts/slideLayout2.xml", targets["rId1"]);
            Assert.Equal($"ppt/media/image{k + 1}.png", targets[embed]);
            Assert.Equal(content.Slides[k].Png, entries[targets[embed]]);
            Assert.NotNull(pic.Descendants(A + "stretch").Single().Element(A + "fillRect"));

            var expected = PptxDeckBuilderService.FitImage(content.Slides[k].PixelWidth, content.Slides[k].PixelHeight, PptxDeckBuilderService.ContentBox);
            var xfrm = pic.Element(P + "spPr")!.Element(A + "xfrm")!;
            Assert.Equal(expected.X, (long)xfrm.Element(A + "off")!.Attribute("x")!);
            Assert.Equal(expected.Y, (long)xfrm.Element(A + "off")!.Attribute("y")!);
            Assert.Equal(expected.Cx, (long)xfrm.Element(A + "ext")!.Attribute("cx")!);
            Assert.Equal(expected.Cy, (long)xfrm.Element(A + "ext")!.Attribute("cy")!);
            Assert.Equal(content.Slides[k].AltText, (string)pic.Descendants(P + "cNvPr").Single().Attribute("descr")!);
        }
    }

    [Fact]
    public void DiagramSlide_ZeroPixelSize_IsReadFromThePngHeader()
    {
        var deck = new PptxDeckContent("D", new[] { new PptxSlideContent("S", FakePng(200, 100), 0, 0) });
        var pic = Xml(Entries(PptxDeckBuilderService.Build(deck, FixedOptions)), "ppt/slides/slide2.xml").Descendants(P + "pic").Single();
        var expected = PptxDeckBuilderService.FitImage(200, 100, PptxDeckBuilderService.ContentBox);
        Assert.Equal(expected.Cx, (long)pic.Descendants(A + "ext").Single().Attribute("cx")!);
    }

    [Fact]
    public void DiagramSlide_AltTextDefaultsToTitle()
    {
        var deck = new PptxDeckContent("D", new[] { new PptxSlideContent("Only title", FakePng(10, 10), 10, 10) });
        var pic = Xml(Entries(PptxDeckBuilderService.Build(deck, FixedOptions)), "ppt/slides/slide2.xml").Descendants(P + "pic").Single();
        Assert.Equal("Only title", (string)pic.Descendants(P + "cNvPr").Single().Attribute("descr")!);
    }

    [Fact]
    public void DiagramSlide_WithoutPng_ShowsFallbackTextBox()
    {
        var deck = new PptxDeckContent("D", new[]
        {
            new PptxSlideContent("Broken", null, 0, 0) { FallbackText = "Parse error on line 3" },
            new PptxSlideContent("Default", null, 0, 0)
        });
        var bytes = PptxDeckBuilderService.Build(deck, FixedOptions);
        var entries = Entries(bytes);
        Assert.DoesNotContain(entries.Keys, k => k.StartsWith("ppt/media/", StringComparison.Ordinal));

        var slide = Xml(entries, "ppt/slides/slide2.xml").Root!;
        Assert.Empty(slide.Descendants(P + "pic"));
        var box = slide.Descendants(P + "sp").Single(s => s.Descendants(P + "cNvSpPr").Any(c => (string?)c.Attribute("txBox") == "1"));
        Assert.Equal("Parse error on line 3", string.Concat(box.Descendants(A + "t").Select(t => t.Value)));
        Assert.Single(RelTargets(entries, "ppt/slides/slide2.xml"));

        var second = Xml(entries, "ppt/slides/slide3.xml");
        Assert.Contains(PptxDeckBuilderService.DefaultFallbackText, second.Descendants(A + "t").Select(t => t.Value));
    }

    [Fact]
    public void NotesSlide_PointsAtMasterAndSlide_WithParagraphs()
    {
        var entries = Entries(PptxDeckBuilderService.Build(TwoDiagrams("First line\r\nSecond line"), FixedOptions));
        var slideTargets = RelTargets(entries, "ppt/slides/slide2.xml");
        Assert.Equal("ppt/notesSlides/notesSlide1.xml", slideTargets["rId3"]);

        var notesTargets = RelTargets(entries, "ppt/notesSlides/notesSlide1.xml");
        Assert.Equal("ppt/notesMasters/notesMaster1.xml", notesTargets["rId1"]);
        Assert.Equal("ppt/slides/slide2.xml", notesTargets["rId2"]);
        Assert.Equal("ppt/theme/theme2.xml", RelTargets(entries, "ppt/notesMasters/notesMaster1.xml")["rId1"]);

        var notes = Xml(entries, "ppt/notesSlides/notesSlide1.xml").Root!;
        Assert.Contains(notes.Descendants(P + "ph"), ph => (string)ph.Attribute("type")! == "sldImg");
        var body = notes.Descendants(P + "sp").Single(s => s.Descendants(P + "ph").Any(ph => (string)ph.Attribute("type")! == "body"));
        Assert.Equal(new[] { "First line", "Second line" }, body.Descendants(A + "p").Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value))));
    }

    #endregion

    #region Document properties

    [Fact]
    public void CoreAndAppProperties()
    {
        var deck = TwoDiagrams() with { Author = "Ada" };
        var entries = Entries(PptxDeckBuilderService.Build(deck, FixedOptions));
        var core = Xml(entries, "docProps/core.xml").Root!;
        Assert.Equal("My Deck", core.Element(Dc + "title")!.Value);
        Assert.Equal("Ada", core.Element(Dc + "creator")!.Value);
        var created = core.Element(DcTerms + "created")!;
        Assert.Equal("2026-03-04T05:06:07Z", created.Value);
        Assert.Equal("dcterms:W3CDTF", (string)created.Attribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance"))!);
        Assert.Equal("2026-03-04T05:06:07Z", core.Element(DcTerms + "modified")!.Value);

        var app = Xml(entries, "docProps/app.xml").Root!;
        Assert.Equal("MermaidDiagram", app.Element(Ep + "Application")!.Value);
        Assert.Equal("3", app.Element(Ep + "Slides")!.Value);
        Assert.Equal("Widescreen", app.Element(Ep + "PresentationFormat")!.Value);

        var defaultAuthor = Xml(Entries(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions)), "docProps/core.xml").Root!;
        Assert.Equal("MermaidDiagram", defaultAuthor.Element(Dc + "creator")!.Value);
    }

    #endregion

    #region Text, determinism

    [Fact]
    public void SanitizeXmlText_DropsInvalidCharacters()
    {
        Assert.Equal("ab\tc\nd", PptxDeckBuilderService.SanitizeXmlText("a\u0001b\t\u0000c\n\u001Fd￾"));
        Assert.Equal("x😀y", PptxDeckBuilderService.SanitizeXmlText("x😀y"));
        Assert.Equal("xy", PptxDeckBuilderService.SanitizeXmlText("x\uD800y"));
        Assert.Equal(string.Empty, PptxDeckBuilderService.SanitizeXmlText(null));
    }

    [Fact]
    public void InvalidCharactersInUserText_AreStripped_AndThePackageStillParses()
    {
        var deck = new PptxDeckContent("Deck\u0001", new[]
        {
            new PptxSlideContent("Ti\u0002tle", FakePng(10, 10), 10, 10) { AltText = "al\u0003t", Notes = "no\u0004tes" }
        });
        var entries = Entries(PptxDeckBuilderService.Build(deck, FixedOptions));
        Assert.Contains("Deck", Xml(entries, "ppt/slides/slide1.xml").Descendants(A + "t").Select(t => t.Value));
        var slide = Xml(entries, "ppt/slides/slide2.xml");
        Assert.Contains("Title", slide.Descendants(A + "t").Select(t => t.Value));
        Assert.Equal("alt", (string)slide.Descendants(P + "cNvPr").Last().Attribute("descr")!);
        Assert.Contains("notes", Xml(entries, "ppt/notesSlides/notesSlide1.xml").Descendants(A + "t").Select(t => t.Value));
    }

    [Fact]
    public void SpecialCharacters_RoundTrip()
    {
        const string tricky = "A <b> & \"quoted\" 'x' </p:sld>";
        var deck = new PptxDeckContent(tricky, new[] { new PptxSlideContent(tricky, FakePng(10, 10), 10, 10) { AltText = tricky } });
        var entries = Entries(PptxDeckBuilderService.Build(deck, FixedOptions));
        var slide = Xml(entries, "ppt/slides/slide2.xml");
        Assert.Contains(tricky, slide.Descendants(A + "t").Select(t => t.Value));
        Assert.Equal(tricky, (string)slide.Descendants(P + "pic").Single().Descendants(P + "cNvPr").Single().Attribute("descr")!);
        Assert.Equal(tricky, Xml(entries, "docProps/core.xml").Root!.Element(Dc + "title")!.Value);
    }

    [Fact]
    public void Build_IsDeterministic_WithFixedCreated()
    {
        var a = PptxDeckBuilderService.Build(TwoDiagrams("n"), FixedOptions);
        var b = PptxDeckBuilderService.Build(TwoDiagrams("n"), FixedOptions);
        Assert.Equal(a, b);

        using var zip = new ZipArchive(new MemoryStream(a), ZipArchiveMode.Read);
        Assert.All(zip.Entries, e => Assert.Equal(new DateTime(1980, 1, 1), e.LastWriteTime.DateTime));
    }

    [Fact]
    public void Write_MatchesBuild_AndLeavesTheStreamOpen()
    {
        using var stream = new MemoryStream();
        PptxDeckBuilderService.Write(TwoDiagrams(), stream, FixedOptions);
        Assert.True(stream.CanWrite);
        Assert.Equal(PptxDeckBuilderService.Build(TwoDiagrams(), FixedOptions), stream.ToArray());
    }

    [Fact]
    public void Build_NullDeck_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => PptxDeckBuilderService.Build(null!));
    }

    #endregion

    #region FitImage

    [Fact]
    public void FitImage_Wide_FillsWidthAndCentresVertically()
    {
        var box = PptxDeckBuilderService.ContentBox;
        var r = PptxDeckBuilderService.FitImage(2000, 500, box);
        Assert.Equal(box.X, r.X);
        Assert.Equal(box.Cx, r.Cx);
        Assert.Equal((long)System.Math.Round(box.Cx / 4.0), r.Cy);
        Assert.Equal(box.Y + (box.Cy - r.Cy) / 2, r.Y);
    }

    [Fact]
    public void FitImage_Tall_FillsHeightAndCentresHorizontally()
    {
        var box = PptxDeckBuilderService.ContentBox;
        var r = PptxDeckBuilderService.FitImage(300, 900, box);
        Assert.Equal(box.Y, r.Y);
        Assert.Equal(box.Cy, r.Cy);
        Assert.Equal((long)System.Math.Round(box.Cy / 3.0, MidpointRounding.AwayFromZero), r.Cx);
        Assert.Equal(box.X + (box.Cx - r.Cx) / 2, r.X);
    }

    [Fact]
    public void FitImage_Square_InBox()
    {
        var box = new PptxRect(100, 200, 1000, 500);
        Assert.Equal(new PptxRect(350, 200, 500, 500), PptxDeckBuilderService.FitImage(64, 64, box));
    }

    [Fact]
    public void FitImage_Tiny_IsUpscaledToTheBox()
    {
        var box = PptxDeckBuilderService.ContentBox;
        var r = PptxDeckBuilderService.FitImage(1, 1, box);
        Assert.Equal(box.Cy, r.Cy);
        Assert.Equal(box.Cy, r.Cx);
        Assert.True(r.X >= box.X && r.X + r.Cx <= box.X + box.Cx);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(-1, 10)]
    public void FitImage_NonPositiveSize_Throws(int w, int h)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PptxDeckBuilderService.FitImage(w, h, PptxDeckBuilderService.ContentBox));
    }

    #endregion

    #region Schema validation (Open XML SDK, test-only)

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void OpenXmlValidator_ReportsNoErrors(bool withNotes, bool titleSlide)
    {
        var deck = new PptxDeckContent("Deck & <Title>", new[]
        {
            new PptxSlideContent("Flow", FakePng(800, 400), 800, 400) { AltText = "A flowchart", Notes = withNotes ? "Line 1\nLine 2" : null },
            new PptxSlideContent("Broken", null, 0, 0) { FallbackText = "Could not render" },
            new PptxSlideContent("Seq", FakePng(300, 600), 300, 600) { Notes = withNotes ? "Only this" : null }
        }) { Subtitle = "Sub", Author = "Ada" };
        var bytes = PptxDeckBuilderService.Build(deck, FixedOptions with { IncludeTitleSlide = titleSlide });

        using var stream = new MemoryStream(bytes);
        using var doc = PresentationDocument.Open(stream, false);
        var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator(FileFormatVersions.Office2016).Validate(doc).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}")));

        Assert.Equal(titleSlide ? 4 : 3, doc.PresentationPart!.SlideParts.Count());
        Assert.Equal(withNotes, doc.PresentationPart.NotesMasterPart != null);
    }

    #endregion
}
