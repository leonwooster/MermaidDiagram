using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.1 additive PPTX extensions (§5.1): SVG blip + content type only when used, callout / step badge /
/// subtitle on layout 3 (only when used), dark theme, custom properties, intro slide, source text, schema
/// validity of every combination, and a golden content hash proving the v2.0 option set is unchanged.
/// </summary>
public sealed class PptxDeckBuilderV210Tests
{
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Ct = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Asvg = "http://schemas.microsoft.com/office/drawing/2016/SVG/main";
    private static readonly XNamespace Cust = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";

    private static readonly DateTimeOffset Fixed = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    private static readonly PptxDeckOptions FixedOptions = new() { Created = Fixed };
    private const string SafeSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect width=\"10\" height=\"10\" fill=\"#0969da\"/></svg>";

    private static byte[] Png(int w, int h, byte marker = 0) => PptxDeckBuilderServiceTests.FakePng(w, h, marker);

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

    private static List<string> Names(byte[] pptx)
    {
        using var zip = new ZipArchive(new MemoryStream(pptx), ZipArchiveMode.Read);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    private static XDocument Xml(Dictionary<string, byte[]> entries, string name) => XDocument.Parse(Encoding.UTF8.GetString(entries[name]));

    /// <summary>SHA-256 over every entry name + uncompressed bytes in order (independent of the platform's deflate).</summary>
    private static string ContentHash(byte[] pptx)
    {
        using var zip = new ZipArchive(new MemoryStream(pptx), ZipArchiveMode.Read);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in zip.Entries)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(entry.FullName + "\n"));
            using var s = entry.Open();
            using var m = new MemoryStream();
            s.CopyTo(m);
            sha.AppendData(m.ToArray());
            Assert.Equal(new DateTime(1980, 1, 1), entry.LastWriteTime.DateTime);
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private static PptxDeckContent GoldenDeck() => new("Golden Deck", new[]
    {
        new PptxSlideContent("Flow", Png(800, 400, 1), 800, 400) { AltText = "A flowchart", Notes = "Say hi\nLine 2" },
        new PptxSlideContent("Broken", null, 0, 0) { FallbackText = "Could not render" },
        new PptxSlideContent("Seq", Png(300, 600, 2), 300, 600)
    }) { Subtitle = "Sub", Author = "Ada" };

    private static readonly PptxDeckOptions GoldenOptions = new() { Created = Fixed, AccentHex = "1A7F37", LatinFont = "Calibri" };

    #region v2.0 output unchanged

    // Computed from the v2.0 code path (55f868a PptxDeckBuilderService.cs); the raw archives were also
    // verified byte-identical between the v2.0 and v2.1 builders when Pass 1 was written.
    private const string GoldenWithTitle = "0aa38597248157957d7e2c3d6a3287365c6b0a829961007e74af29260c32e668";
    private const string GoldenWithoutTitle = "f38f606153a35e710377531f1df73336c9647bf5cbb45e8b4c331a8d90460a4e";

    [Fact]
    public void V20OptionSet_ContentIsUnchanged()
    {
        Assert.Equal(GoldenWithTitle, ContentHash(PptxDeckBuilderService.Build(GoldenDeck(), GoldenOptions)));
        Assert.Equal(GoldenWithoutTitle, ContentHash(PptxDeckBuilderService.Build(GoldenDeck(), GoldenOptions with { IncludeTitleSlide = false })));
    }

    [Fact]
    public void V20OptionSet_HasNoV21Parts()
    {
        var bytes = PptxDeckBuilderService.Build(GoldenDeck(), GoldenOptions);
        var names = Names(bytes);
        Assert.DoesNotContain("docProps/custom.xml", names);
        Assert.DoesNotContain("ppt/slideLayouts/slideLayout3.xml", names);
        Assert.DoesNotContain(names, n => n.EndsWith(".svg", StringComparison.Ordinal));
        var ct = Xml(Entries(bytes), "[Content_Types].xml");
        Assert.DoesNotContain(ct.Root!.Elements(Ct + "Default"), d => (string?)d.Attribute("Extension") == "svg");
    }

    [Fact]
    public void EmptyV21Options_AreTheSameAsV20()
    {
        var v21 = FixedOptions with { CustomProperties = new Dictionary<string, string>(), IntroTitle = " ", IntroNotes = null, ThemeStyle = PptxThemeStyle.Light };
        var deck = new PptxDeckContent("D", new[] { new PptxSlideContent("S", Png(10, 10), 10, 10) { Subtitle = "  ", StepBadge = "", Svg = null } });
        Assert.Equal(PptxDeckBuilderService.Build(deck, FixedOptions), PptxDeckBuilderService.Build(deck, v21));
    }

    #endregion

    #region SVG blip

    private static byte[] SvgDeck(string? svg = SafeSvg, byte[]? png = null) =>
        PptxDeckBuilderService.Build(new PptxDeckContent("D", new[]
        {
            new PptxSlideContent("A", Png(200, 100, 1), 200, 100) { Svg = svg },
            new PptxSlideContent("B", png, 0, 0) { Svg = svg }
        }), FixedOptions);

    [Fact]
    public void Svg_IsEmbeddedAfterThePngs_WithTheSvgBlipExtension()
    {
        var bytes = SvgDeck();
        var entries = Entries(bytes);
        Assert.Contains("ppt/media/image1.png", entries.Keys);
        Assert.Contains("ppt/media/image2.svg", entries.Keys);
        Assert.Equal(SafeSvg, Encoding.UTF8.GetString(entries["ppt/media/image2.svg"]));

        var slide = Xml(entries, "ppt/slides/slide2.xml");
        var blip = slide.Descendants(A + "blip").Single();
        Assert.Equal("rId2", (string?)blip.Attribute(R + "embed"));
        var ext = blip.Element(A + "extLst")!.Element(A + "ext")!;
        Assert.Equal(PptxSvgBlip.ExtensionUri, (string?)ext.Attribute("uri"));
        Assert.Equal("rId3", (string?)ext.Element(Asvg + "svgBlip")!.Attribute(R + "embed"));

        var rels = Xml(entries, "ppt/slides/_rels/slide2.xml.rels").Root!.Elements(Rels + "Relationship").ToList();
        Assert.Equal("../media/image2.svg", (string?)rels.Single(r => (string?)r.Attribute("Id") == "rId3").Attribute("Target"));

        var ct = Xml(entries, "[Content_Types].xml");
        Assert.Contains(ct.Root!.Elements(Ct + "Default"), d => (string?)d.Attribute("Extension") == "svg" && (string?)d.Attribute("ContentType") == "image/svg+xml");
    }

    [Fact]
    public void Svg_WithoutPng_IsIgnored()
    {
        var bytes = PptxDeckBuilderService.Build(new PptxDeckContent("D", new[] { new PptxSlideContent("B", null, 0, 0) { Svg = SafeSvg } }), FixedOptions);
        Assert.DoesNotContain(Names(bytes), n => n.EndsWith(".svg", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<svg><script>alert(1)</script></svg>")]
    [InlineData("<svg onload=\"alert(1)\"></svg>")]
    [InlineData("<svg><image href=\"https://evil.example/x.png\"/></svg>")]
    [InlineData("<svg><use xlink:href='http://evil.example/a.svg#x'/></svg>")]
    [InlineData("<svg><foreignObject><div xmlns=\"http://www.w3.org/1999/xhtml\">x</div></foreignObject></svg>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg>&x;</svg>")]
    [InlineData("<svg><a href=\"javascript:alert(1)\">x</a></svg>")]
    [InlineData("<html>not svg</html>")]
    [InlineData("")]
    public void UnsafeSvg_IsRejected_AndDropped(string svg)
    {
        Assert.False(PptxSvgBlip.IsSafe(svg, out var reason));
        Assert.NotNull(reason);
        Assert.DoesNotContain(Names(SvgDeck(svg)), n => n.EndsWith(".svg", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(SafeSvg)]
    [InlineData("<svg><use href=\"#marker\"/><image href=\"data:image/png;base64,AAAA\"/></svg>")]
    [InlineData("<svg><foreignObject><text>plain</text></foreignObject></svg>")]
    public void SafeSvg_IsAccepted(string svg) => Assert.True(PptxSvgBlip.IsSafe(svg));

    #endregion

    #region Callout, badge, subtitle and layout 3

    private static PptxDeckContent WalkthroughDeck() => new("Walk", new[]
    {
        new PptxSlideContent("Step 1", Png(1600, 900, 1), 1600, 900)
        {
            Subtitle = "The gateway receives the order.",
            Callout = new PptxCallout(0.1, 0.2, 0.2, 0.2, "Orders arrive here"),
            StepBadge = "1 / 8"
        },
        new PptxSlideContent("Plain", Png(100, 100, 2), 100, 100)
    });

    [Fact]
    public void Layout3_IsAdded_OnlyWhenUsed_AndReferencedByTheDecoratedSlide()
    {
        var entries = Entries(PptxDeckBuilderService.Build(WalkthroughDeck(), FixedOptions));
        Assert.Contains("ppt/slideLayouts/slideLayout3.xml", entries.Keys);
        var layout = Xml(entries, "ppt/slideLayouts/slideLayout3.xml");
        Assert.Equal("Title, Diagram and Caption", (string?)layout.Root!.Element(P + "cSld")!.Attribute("name"));

        var masterRels = Xml(entries, "ppt/slideMasters/_rels/slideMaster1.xml.rels").Root!.Elements(Rels + "Relationship").ToList();
        Assert.Equal("../slideLayouts/slideLayout3.xml", (string?)masterRels.Single(r => (string?)r.Attribute("Id") == "rId4").Attribute("Target"));
        var master = Xml(entries, "ppt/slideMasters/slideMaster1.xml");
        Assert.Equal(3, master.Descendants(P + "sldLayoutId").Count());

        string LayoutOf(int slide) => (string)Xml(entries, $"ppt/slides/_rels/slide{slide}.xml.rels").Root!.Elements(Rels + "Relationship").First().Attribute("Target")!;
        Assert.Equal("../slideLayouts/slideLayout3.xml", LayoutOf(2));
        Assert.Equal("../slideLayouts/slideLayout2.xml", LayoutOf(3));
    }

    [Fact]
    public void Callout_IsAWedgeRoundRectCallout_PointingAtTheFocusCentre()
    {
        var entries = Entries(PptxDeckBuilderService.Build(WalkthroughDeck(), FixedOptions));
        var slide = Xml(entries, "ppt/slides/slide2.xml");
        var geoms = slide.Descendants(A + "prstGeom").Select(g => (string?)g.Attribute("prst")).ToList();
        Assert.Contains("wedgeRoundRectCallout", geoms);
        Assert.Contains("ellipse", geoms);
        var callout = slide.Descendants(P + "sp").Single(sp => sp.Descendants(A + "prstGeom").Any(g => (string?)g.Attribute("prst") == "wedgeRoundRectCallout"));
        Assert.Equal("Orders arrive here", callout.Descendants(A + "t").Single().Value);
        Assert.Equal("Callout: Orders arrive here", (string?)callout.Descendants(P + "cNvPr").Single().Attribute("descr"));
        var guides = callout.Descendants(A + "gd").ToDictionary(g => (string)g.Attribute("name")!, g => (string)g.Attribute("fmla")!);
        Assert.StartsWith("val -", guides["adj1"]); // focus is left of the callout
        Assert.Contains("adj2", guides.Keys);
        Assert.Contains(slide.Descendants(A + "t"), t => t.Value == "1 / 8");
        Assert.Contains(slide.Descendants(A + "t"), t => t.Value == "The gateway receives the order.");
    }

    [Fact]
    public void Subtitle_ShrinksThePictureArea()
    {
        var entries = Entries(PptxDeckBuilderService.Build(WalkthroughDeck(), FixedOptions));
        var off = Xml(entries, "ppt/slides/slide2.xml").Descendants(P + "pic").Single().Descendants(A + "off").Single();
        Assert.True((long)off.Attribute("y")! >= PptxDeckBuilderService.SubtitledContentBox.Y);
    }

    [Fact]
    public void CalloutPlacement_RightWhenThereIsRoom_ElseBelow_AlwaysOnTheSlide()
    {
        var picture = PptxDeckBuilderService.ContentBox;
        var leftFocus = PptxCalloutWriter.MapFocus(new PptxCallout(0.1, 0.1, 0.1, 0.1, "x"), picture);
        var right = PptxCalloutWriter.PlaceCallout(leftFocus);
        Assert.Equal(leftFocus.X + leftFocus.Cx + PptxCalloutWriter.Gap, right.X);

        var rightFocus = PptxCalloutWriter.MapFocus(new PptxCallout(0.85, 0.1, 0.15, 0.1, "x"), picture);
        var below = PptxCalloutWriter.PlaceCallout(rightFocus);
        Assert.Equal(rightFocus.Y + rightFocus.Cy + PptxCalloutWriter.Gap, below.Y);

        foreach (var c in new[] { new PptxCallout(0.95, 0.95, 0.05, 0.05, "x"), new PptxCallout(0, 0, 1, 1, "x"), new PptxCallout(-3, 7, 9, double.NaN, "x") })
        {
            var box = PptxCalloutWriter.PlaceCallout(PptxCalloutWriter.MapFocus(c, picture));
            Assert.InRange(box.X, 0, PptxDeckBuilderService.SlideWidthEmu - box.Cx);
            Assert.InRange(box.Y, 0, PptxDeckBuilderService.SlideHeightEmu - box.Cy);
        }
    }

    [Fact]
    public void TailAdjustments_AreRelativeToTheCalloutCentre()
    {
        var callout = new PptxRect(1000, 1000, 2000, 1000);
        Assert.Equal((0L, 0L), PptxCalloutWriter.TailAdjustments(callout, new PptxRect(1900, 1400, 200, 200)));
        Assert.Equal((-100000L, 50000L), PptxCalloutWriter.TailAdjustments(callout, new PptxRect(-100, 1900, 200, 200)));
    }

    #endregion

    #region Theme, custom properties, intro, source text

    [Fact]
    public void DarkTheme_ChangesTheme1AndPaintsTheMasterBackground()
    {
        var dark = Entries(PptxDeckBuilderService.Build(WalkthroughDeck(), FixedOptions with { ThemeStyle = PptxThemeStyle.Dark }));
        var light = Entries(PptxDeckBuilderService.Build(WalkthroughDeck(), FixedOptions));
        string Color(Dictionary<string, byte[]> e, string slot) =>
            (string)Xml(e, "ppt/theme/theme1.xml").Descendants(A + slot).Single().Element(A + "srgbClr")!.Attribute("val")!;
        Assert.Equal("0D1117", Color(dark, "lt1"));
        Assert.Equal("E6EDF3", Color(dark, "dk1"));
        Assert.Equal("FFFFFF", Color(light, "lt1"));
        Assert.NotNull(Xml(dark, "ppt/slideMasters/slideMaster1.xml").Root!.Element(P + "cSld")!.Element(P + "bg"));
        Assert.Null(Xml(light, "ppt/slideMasters/slideMaster1.xml").Root!.Element(P + "cSld")!.Element(P + "bg"));
    }

    [Fact]
    public void CustomProperties_AreWritten_Sorted_AndRelated()
    {
        var props = new Dictionary<string, string>
        {
            ["mdd.source.file"] = "docs/a.md",
            ["mdd.app.version"] = "2.1.0",
            ["mdd.bad\u0001"] = "x\u0002y",
            [" "] = "dropped"
        };
        var entries = Entries(PptxDeckBuilderService.Build(WalkthroughDeck(), FixedOptions with { CustomProperties = props }));
        var custom = Xml(entries, "docProps/custom.xml").Root!;
        var list = custom.Elements(Cust + "property").ToList();
        Assert.Equal(new[] { "mdd.app.version", "mdd.bad", "mdd.source.file" }, list.Select(p => (string)p.Attribute("name")!));
        Assert.Equal(new[] { "2", "3", "4" }, list.Select(p => (string)p.Attribute("pid")!));
        Assert.Equal("xy", list[1].Value);

        var rootRels = Xml(entries, "_rels/.rels").Root!.Elements(Rels + "Relationship").ToList();
        Assert.Contains(rootRels, r => (string?)r.Attribute("Target") == "docProps/custom.xml" && (string?)r.Attribute("Type") == PptxCustomProperties.RelationshipType);
        var ct = Xml(entries, "[Content_Types].xml");
        Assert.Contains(ct.Root!.Elements(Ct + "Override"), o => (string?)o.Attribute("PartName") == "/docProps/custom.xml" && (string?)o.Attribute("ContentType") == PptxCustomProperties.ContentType);
    }

    [Fact]
    public void IntroSlide_FollowsTheTitleSlide_WithNotes()
    {
        var bytes = PptxDeckBuilderService.Build(WalkthroughDeck(), FixedOptions with { IntroNotes = "Why this diagram matters." });
        var entries = Entries(bytes);
        Assert.Contains("ppt/slides/slide4.xml", entries.Keys);
        var intro = Xml(entries, "ppt/slides/slide2.xml");
        Assert.Contains(intro.Descendants(A + "t"), t => t.Value == PptxDeckBuilderService.DefaultIntroTitle);
        Assert.Contains(intro.Descendants(A + "t"), t => t.Value == "Why this diagram matters.");
        Assert.Contains("ppt/notesSlides/notesSlide1.xml", entries.Keys);
    }

    [Fact]
    public void SourceText_IsAMonospaceTextBox_WhenThereIsNoImage()
    {
        var deck = new PptxDeckContent("D", new[] { new PptxSlideContent("Src", null, 0, 0) { SourceText = "flowchart LR\n\tA --> B" } });
        var slide = Xml(Entries(PptxDeckBuilderService.Build(deck, FixedOptions)), "ppt/slides/slide2.xml");
        Assert.Contains(slide.Descendants(A + "latin"), l => (string?)l.Attribute("typeface") == PptxDeckBuilderService.SourceFont);
        Assert.Contains(slide.Descendants(A + "t"), t => t.Value == "    A --> B");
        Assert.DoesNotContain(slide.Descendants(A + "t"), t => t.Value == PptxDeckBuilderService.DefaultFallbackText);
    }

    #endregion

    #region Schema validation

    public static IEnumerable<object[]> Combos() =>
        Enumerable.Range(0, 32).Select(i => new object[] { (i & 1) != 0, (i & 2) != 0, (i & 4) != 0, (i & 8) != 0, (i & 16) != 0 });

    [Theory]
    [MemberData(nameof(Combos))]
    public void OpenXmlValidator_ReportsNoErrors_ForEveryCombination(bool svg, bool decorations, bool dark, bool custom, bool notes)
    {
        var slides = new List<PptxSlideContent>
        {
            new("Flow & <1>", Png(1600, 900, 1), 1600, 900)
            {
                Svg = svg ? SafeSvg : null,
                Subtitle = decorations ? "Subtitle line" : null,
                Callout = decorations ? new PptxCallout(0.7, 0.6, 0.2, 0.3, "Look here") : null,
                StepBadge = decorations ? "2 / 5" : null,
                Notes = notes ? "Speaker notes\nSecond line" : null
            },
            new("Missing", null, 0, 0) { FallbackText = "Step frame could not be rendered", StepBadge = decorations ? "3 / 5" : null },
            new("Source", null, 0, 0) { SourceText = "sequenceDiagram\n  A->>B: hi" }
        };
        var options = FixedOptions with
        {
            ThemeStyle = dark ? PptxThemeStyle.Dark : PptxThemeStyle.Light,
            CustomProperties = custom ? new Dictionary<string, string> { ["mdd.diagram.id"] = "checkout-flow", ["mdd.walkthrough.steps"] = "5" } : null,
            IntroNotes = notes ? "Intro notes" : null
        };
        var bytes = PptxDeckBuilderService.Build(new PptxDeckContent("Deck", slides) { Author = "Ada" }, options);

        using var stream = new MemoryStream(bytes);
        using var doc = PresentationDocument.Open(stream, false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2016).Validate(doc).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}")));
        Assert.Equal(notes ? 5 : 4, doc.PresentationPart!.SlideParts.Count());
        Assert.Equal(custom, doc.CustomFilePropertiesPart != null);
    }

    #endregion
}
