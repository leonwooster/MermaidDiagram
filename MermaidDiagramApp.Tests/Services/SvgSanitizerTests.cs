using System.Text;
using System.Xml.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class SvgSanitizerTests
{
    private const string Ns = "xmlns=\"http://www.w3.org/2000/svg\"";
    private const string XLink = "xmlns:xlink=\"http://www.w3.org/1999/xlink\"";

    private static SvgSanitizeResult Icon(string svg) => SvgSanitizer.Sanitize(svg, SvgSanitizeProfile.Icon);
    private static SvgSanitizeResult Snap(string svg) => SvgSanitizer.Sanitize(svg, SvgSanitizeProfile.Snapshot);

    private static string Wrap(string body, string extra = "") => $"<svg {Ns} {XLink} viewBox=\"0 0 24 24\"{extra}>{body}</svg>";

    /// <summary>Asserts the output parses as XML and contains none of the forbidden fragments (case-insensitive).</summary>
    private static void AssertClean(SvgSanitizeResult result, params string[] forbidden)
    {
        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Svg);
        XDocument.Parse(result.Svg!);
        foreach (var f in forbidden)
        {
            Assert.DoesNotContain(f, result.Svg!, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- OWASP-style vectors, both profiles

    public static IEnumerable<object[]> Profiles() => new[] { new object[] { SvgSanitizeProfile.Icon }, new object[] { SvgSanitizeProfile.Snapshot } };

    [Theory]
    [MemberData(nameof(Profiles))]
    public void OnloadOnRoot_IsRemoved(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize($"<svg {Ns} onload=\"alert(1)\"><path d=\"M0 0h1\"/></svg>", p);
        AssertClean(r, "onload", "alert");
        Assert.Contains(r.Removed, x => x.Contains("onload"));
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void ScriptElement_IsRemovedWithContent(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<script>alert(document.cookie)</script><path d=\"M1 1h2\"/>"), p);
        AssertClean(r, "<script", "alert", "cookie");
        Assert.Contains("<path", r.Svg!);
        Assert.Contains(r.Removed, x => x.Contains("<script>"));
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void ScriptWithCdata_IsRemoved(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<script type=\"text/javascript\"><![CDATA[ alert(1) ]]></script>"), p);
        AssertClean(r, "script", "alert");
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void JavascriptLink_IsRemoved(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<a xlink:href=\"javascript:alert(1)\"><rect width=\"5\" height=\"5\"/></a>"), p);
        AssertClean(r, "javascript", "<a ");
    }

    [Fact]
    public void Snapshot_UnwrapsLinks_KeepingChildren()
    {
        var r = Snap(Wrap("<a href=\"https://example.com\"><rect width=\"5\" height=\"5\"/><text>Hi</text></a>"));
        AssertClean(r, "<a", "example.com");
        Assert.Contains("<rect", r.Svg!);
        Assert.Contains(">Hi</text>", r.Svg!);
    }

    [Fact]
    public void Icon_DropsLinksWithSubtree()
    {
        var r = Icon(Wrap("<a href=\"#x\"><rect width=\"5\" height=\"5\"/></a><path d=\"M0 0\"/>"));
        AssertClean(r, "<a", "<rect");
        Assert.Contains("<path", r.Svg!);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void AnimateHrefInjection_IsRemoved(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<a><animate attributeName=\"href\" to=\"javascript:alert(1)\"/><text>x</text></a><path d=\"M0 0\"/>"), p);
        AssertClean(r, "animate", "javascript");
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void SetElement_IsRemoved(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<rect width=\"1\" height=\"1\"><set attributeName=\"onmouseover\" to=\"alert(1)\"/></rect>"), p);
        AssertClean(r, "<set", "alert");
        Assert.Contains("<rect", r.Svg!);
    }

    [Theory]
    [InlineData("animateTransform")]
    [InlineData("animateMotion")]
    [InlineData("iframe")]
    [InlineData("object")]
    [InlineData("embed")]
    [InlineData("audio")]
    [InlineData("video")]
    [InlineData("handler")]
    [InlineData("listener")]
    [InlineData("feImage")]
    public void DangerousElements_AreDroppedInBothProfiles(string element)
    {
        foreach (var p in new[] { SvgSanitizeProfile.Icon, SvgSanitizeProfile.Snapshot })
        {
            var r = SvgSanitizer.Sanitize(Wrap($"<{element} src=\"http://evil/x\"><g/></{element}><path d=\"M0 0\"/>"), p);
            AssertClean(r, "<" + element, "evil");
            Assert.Contains(r.Removed, x => x.Contains(element));
        }
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void UseWithExternalHref_LosesHref(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<use href=\"https://evil.example/sprite.svg#a\"/><use xlink:href=\"http://evil/x.svg#b\"/>"), p);
        AssertClean(r, "evil");
        Assert.Contains(r.Removed, x => x.Contains("external or unsafe"));
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void UseWithLocalHref_IsKept(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<defs><path id=\"a\" d=\"M0 0h4\"/></defs><use href=\"#a\"/>"), p);
        AssertClean(r);
        Assert.Matches("<use href=\"#(mddi-[0-9a-f]{8}-)?a\"", r.Svg!);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void ImageWithHttpHref_IsRemoved(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<image href=\"http://evil/x.png\" width=\"5\" height=\"5\"/>"), p);
        AssertClean(r, "evil", "<image");
    }

    [Fact]
    public void Snapshot_KeepsDataUriImage()
    {
        var r = Snap(Wrap("<image href=\"data:image/png;base64,iVBORw0KGgo=\" width=\"5\" height=\"5\"/>"));
        AssertClean(r);
        Assert.Contains("data:image/png;base64,iVBORw0KGgo=", r.Svg!);
    }

    [Theory]
    [InlineData("data:image/svg+xml;base64,PHN2Zz4=")]
    [InlineData("data:text/html;base64,PHNjcmlwdD4=")]
    [InlineData("javascript:alert(1)")]
    public void Snapshot_RejectsOtherImageSources(string href)
    {
        var r = Snap(Wrap($"<image href=\"{href}\" width=\"5\" height=\"5\"/>"));
        AssertClean(r, "<image", "base64", "javascript");
    }

    [Fact]
    public void Snapshot_RejectsDataImageOverOneMegabyte()
    {
        var big = "data:image/png;base64," + new string('A', SvgSanitizer.MaxDataImageCharacters + 10);
        var r = Snap(Wrap($"<image href=\"{big}\"/>"));
        AssertClean(r, "<image");
    }

    [Fact]
    public void Icon_DropsImageEvenWithDataUri()
    {
        var r = Icon(Wrap("<image href=\"data:image/png;base64,iVBORw0KGgo=\"/>"));
        AssertClean(r, "<image");
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void ForeignObjectIframe_IsRemoved(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<foreignObject width=\"10\" height=\"10\"><iframe xmlns=\"http://www.w3.org/1999/xhtml\" src=\"http://evil\"></iframe></foreignObject>"), p);
        AssertClean(r, "iframe", "evil");
    }

    [Fact]
    public void Icon_DropsForeignObjectEntirely()
    {
        var r = Icon(Wrap("<foreignObject><div xmlns=\"http://www.w3.org/1999/xhtml\">x</div></foreignObject><path d=\"M0 0\"/>"));
        AssertClean(r, "foreignObject", "<div");
    }

    [Fact]
    public void Snapshot_ForeignObject_KeepsLabelMarkupOnly()
    {
        var r = Snap(Wrap("<foreignObject width=\"80\" height=\"24\"><div xmlns=\"http://www.w3.org/1999/xhtml\" style=\"display: table-cell;\" onclick=\"x()\" title=\"t\"><span class=\"nodeLabel\"><p>Hello <b>big</b> <img src=\"x\" onerror=\"alert(1)\"/>world<br/></p></span><script>alert(2)</script></div></foreignObject>"));
        AssertClean(r, "onclick", "<img", "onerror", "alert", "title=", "<script");
        Assert.Contains("<div xmlns=\"http://www.w3.org/1999/xhtml\" style=\"display: table-cell;\">", r.Svg!);
        Assert.Contains("<span class=\"nodeLabel\"><p>Hello <b>big</b> world<br /></p></span>", r.Svg!);
    }

    [Fact]
    public void Snapshot_EmptyXhtmlElements_AreWrittenWithEndTags()
    {
        var r = Snap(Wrap("<foreignObject><div xmlns=\"http://www.w3.org/1999/xhtml\"><span></span></div></foreignObject>"));
        AssertClean(r);
        Assert.Contains("<span></span></div>", r.Svg!);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void Doctype_IsRejected(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize("<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\"><svg xmlns=\"http://www.w3.org/2000/svg\"/>", p);
        Assert.False(r.Success);
        Assert.Null(r.Svg);
        Assert.Contains("DOCTYPE", r.Error);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void EntityBomb_IsRejected(SvgSanitizeProfile p)
    {
        const string bomb = "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;\"><!ENTITY lol3 \"&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;\">]><svg xmlns=\"http://www.w3.org/2000/svg\"><text>&lol3;</text></svg>";
        var r = SvgSanitizer.Sanitize(bomb, p);
        Assert.False(r.Success);
    }

    [Fact]
    public void ExternalEntity_IsRejected()
    {
        var r = Snap("<!DOCTYPE svg [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><svg xmlns=\"http://www.w3.org/2000/svg\"><text>&xxe;</text></svg>");
        Assert.False(r.Success);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void StyleAttributeWithExternalUrl_DropsDeclaration(SvgSanitizeProfile p)
    {
        var r = SvgSanitizer.Sanitize(Wrap("<rect style=\"fill:red;background:url(http://x/y.png);stroke:blue\" width=\"1\" height=\"1\"/>"), p);
        AssertClean(r, "url(", "http://x");
        Assert.Contains("fill:red", r.Svg!);
        Assert.Contains("stroke:blue", r.Svg!);
    }

    [Theory]
    [InlineData("width:expression(alert(1))")]
    [InlineData("behavior:url(x.htc)")]
    [InlineData("-moz-binding:url(http://x/xbl)")]
    [InlineData("background:url(javascript:alert(1))")]
    [InlineData("background:\\75\\72\\6c(http://x)")]
    [InlineData("background:u/**/rl(http://x)")]
    [InlineData("background-image:image-set('http://x/a.png' 1x)")]
    public void StyleAttributeDangerousCss_IsDropped(string css)
    {
        var r = Snap(Wrap($"<rect style=\"{css};fill:red\" width=\"1\" height=\"1\"/>"));
        AssertClean(r, "expression", "behavior", "binding", "javascript", "http://x", "\\75");
        Assert.Contains("fill:red", r.Svg!);
    }

    [Fact]
    public void StyleAttribute_LocalUrlReference_IsKept()
    {
        var r = Snap(Wrap("<rect style=\"fill:url(#grad1);stroke:#333\" width=\"1\" height=\"1\"/>"));
        AssertClean(r);
        Assert.Contains("style=\"fill:url(#grad1);stroke:#333\"", r.Svg!);
    }

    [Fact]
    public void Snapshot_StyleElementImport_IsRemoved()
    {
        var r = Snap(Wrap("<style>@import url(http://evil/x.css); .a{fill:red}</style><rect class=\"a\"/>"));
        AssertClean(r, "@import", "evil");
        Assert.Contains(".a{fill:red}", r.Svg!);
        Assert.Contains(r.Removed, x => x.Contains("@import"));
    }

    [Fact]
    public void Snapshot_StyleElementCdata_IsFiltered()
    {
        var r = Snap(Wrap("<style><![CDATA[@import 'http://evil/a.css'; .b{stroke:blue;background:url(http://evil/b.png)}]]></style>"));
        AssertClean(r, "@import", "evil", "CDATA");
        Assert.Contains(".b{stroke:blue}", r.Svg!);
    }

    [Fact]
    public void Snapshot_StyleElement_EscapedImportIsRemoved()
    {
        var r = Snap(Wrap("<style>@\\69mport url(http://evil/x.css); .a{fill:red}</style>"));
        AssertClean(r, "evil", "mport");
    }

    [Fact]
    public void Snapshot_StyleElement_FontFace()
    {
        var r = Snap(Wrap("<style>@font-face{font-family:x;src:url(http://evil/f.woff)} @font-face{font-family:y;src:url(data:font/woff2;base64,AAAA)} .t{font-family:y}</style>"));
        AssertClean(r, "evil");
        Assert.Contains("font-family:y;src:url(data:font/woff2;base64,AAAA)", r.Svg!);
        Assert.Contains(r.Removed, x => x.Contains("@font-face"));
    }

    [Fact]
    public void Snapshot_StyleElement_MediaAndKeyframesAreFilteredRecursively()
    {
        var r = Snap(Wrap("<style>@media (max-width: 10px){.a{fill:red;background:url(http://evil)}} @keyframes dash{to{stroke-dashoffset:0}} @document url(http://evil){.x{}}</style>"));
        AssertClean(r, "evil", "@document");
        Assert.Contains("@media (max-width: 10px){.a{fill:red}}", r.Svg!);
        Assert.Contains("@keyframes dash{to{stroke-dashoffset:0}}", r.Svg!);
    }

    [Fact]
    public void Snapshot_StyleElement_ClosingTagInjectionIsEscaped()
    {
        var r = Snap(Wrap("<style>.a{fill:red}&lt;/style&gt;&lt;script&gt;alert(1)&lt;/script&gt;</style>"));
        Assert.True(r.Success);
        Assert.DoesNotContain("</style><script", r.Svg!);
        Assert.DoesNotContain("<script", r.Svg!);
    }

    [Fact]
    public void Icon_DropsStyleElements()
    {
        var r = Icon(Wrap("<style>.a{fill:red}</style><path class=\"a\" d=\"M0 0\"/>"));
        AssertClean(r, "<style");
    }

    [Theory]
    [InlineData("JaVaScRiPt:alert(1)")]
    [InlineData("&#106;avascript:alert(1)")]
    [InlineData("&#x6A;avascript:alert(1)")]
    [InlineData("java&#9;script:alert(1)")]
    [InlineData("java&#10;script:alert(1)")]
    [InlineData(" javascript:alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("&amp;#106;avascript:alert(1)")]
    public void ObfuscatedSchemes_InHref_AreRemoved(string href)
    {
        foreach (var p in new[] { SvgSanitizeProfile.Icon, SvgSanitizeProfile.Snapshot })
        {
            var r = SvgSanitizer.Sanitize(Wrap($"<use href=\"{href}\"/><use xlink:href=\"{href}\"/>"), p);
            AssertClean(r, "script", "alert", "msgbox");
        }
    }

    [Fact]
    public void TabSplitScheme_InPresentationAttribute_IsRemoved()
    {
        var r = Snap(Wrap("<rect fill=\"java\tscript:alert(1)\" stroke=\"red\" width=\"1\" height=\"1\"/>"));
        AssertClean(r, "script");
        Assert.Contains("stroke=\"red\"", r.Svg!);
    }

    [Theory]
    [InlineData("fill", "url(http://evil/p.svg#g)")]
    [InlineData("filter", "url(https://evil/f.svg#f)")]
    [InlineData("mask", "url(data:image/svg+xml;base64,AAAA)")]
    [InlineData("clip-path", "expression(alert(1))")]
    public void UnsafeAttributeValues_AreDropped(string attribute, string value)
    {
        var r = Snap(Wrap($"<rect {attribute}=\"{value}\" width=\"1\" height=\"1\"/>"));
        AssertClean(r, "evil", "data:", "expression");
    }

    [Fact]
    public void LocalUrlAttributeValues_AreKept()
    {
        var r = Snap(Wrap("<path marker-end=\"url(#mermaid-1_flowchart-v2-pointEnd)\" fill=\"url('#g')\" d=\"M0 0\"/>"));
        AssertClean(r);
        Assert.Contains("marker-end=\"url(#mermaid-1_flowchart-v2-pointEnd)\"", r.Svg!);
        Assert.Contains("fill=\"url('#g')\"", r.Svg!);
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void NamespacedEventAttributes_AreDropped(SvgSanitizeProfile p)
    {
        var svg = $"<svg {Ns} xmlns:ev=\"http://www.w3.org/2001/xml-events\" ev:event=\"click\" ev:handler=\"#h\"><path d=\"M0 0\" ev:event=\"load\"/></svg>";
        var r = SvgSanitizer.Sanitize(svg, p);
        AssertClean(r, "ev:", "xml-events");
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void UnknownNamespaceElements_AreDropped(SvgSanitizeProfile p)
    {
        var svg = $"<svg {Ns} xmlns:h=\"http://www.w3.org/1999/xhtml\" xmlns:x=\"urn:evil\"><h:script>alert(1)</h:script><x:payload>y</x:payload><path d=\"M0 0\"/></svg>";
        var r = SvgSanitizer.Sanitize(svg, p);
        AssertClean(r, "script", "alert", "payload", "urn:evil");
    }

    [Theory]
    [InlineData("onclick")]
    [InlineData("onmouseover")]
    [InlineData("ONLOAD")]
    [InlineData("onBegin")]
    [InlineData("onfocusin")]
    public void EventHandlers_AnyCase_AreDropped(string attribute)
    {
        var r = Snap(Wrap($"<g {attribute}=\"alert(1)\"><rect width=\"1\" height=\"1\"/></g>"));
        AssertClean(r, attribute, "alert");
    }

    [Theory]
    [MemberData(nameof(Profiles))]
    public void HugeFile_IsRejected(SvgSanitizeProfile p)
    {
        var max = p == SvgSanitizeProfile.Icon ? SvgSanitizer.MaxIconCharacters : SvgSanitizer.MaxSnapshotCharacters;
        var sb = new StringBuilder(Wrap(string.Empty).Replace("</svg>", string.Empty));
        sb.Append("<text>").Append('x', max).Append("</text></svg>");
        var r = SvgSanitizer.Sanitize(sb.ToString(), p);
        Assert.False(r.Success);
        Assert.Contains("larger than", r.Error);
    }

    [Theory]
    [InlineData("<html><body/></html>")]
    [InlineData("<svg:path xmlns:svg=\"http://www.w3.org/2000/svg\" d=\"M0 0\"/>")]
    [InlineData("<svg xmlns=\"urn:not-svg\"/>")]
    [InlineData("not xml at all")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><path></svg>")]
    [InlineData("")]
    [InlineData("   ")]
    public void NonSvgOrMalformed_IsRejected(string input)
    {
        var r = Snap(input);
        Assert.False(r.Success);
        Assert.Null(r.Svg);
        Assert.False(string.IsNullOrEmpty(r.Error));
    }

    [Fact]
    public void Null_IsRejected()
    {
        Assert.False(SvgSanitizer.Sanitize(null, SvgSanitizeProfile.Icon).Success);
    }

    [Fact]
    public void ProcessingInstructionsAndComments_AreDropped()
    {
        var r = Snap($"<?xml version=\"1.0\"?><?xml-stylesheet href=\"http://evil/x.css\"?><svg {Ns}><!-- secret --><path d=\"M0 0\"/></svg>");
        AssertClean(r, "xml-stylesheet", "evil", "secret");
    }

    [Fact]
    public void MissingXmlns_IsAddedOnRoot()
    {
        var r = Icon("<svg viewBox=\"0 0 24 24\"><path d=\"M1 1h3\"/></svg>");
        AssertClean(r);
        Assert.Equal("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M1 1h3\" /></svg>", r.Svg);
    }

    [Fact]
    public void PrefixedSvgRoot_IsNormalized()
    {
        var r = Icon("<s:svg xmlns:s=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><s:path d=\"M0 0\"/></s:svg>");
        AssertClean(r);
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\"", r.Svg);
    }

    [Fact]
    public void DeeplyNested_IsRejected()
    {
        var sb = new StringBuilder($"<svg {Ns}>");
        for (var i = 0; i < SvgSanitizer.MaxDepth + 5; i++) sb.Append("<g>");
        for (var i = 0; i < SvgSanitizer.MaxDepth + 5; i++) sb.Append("</g>");
        sb.Append("</svg>");
        Assert.False(Snap(sb.ToString()).Success);
    }

    // ---------------------------------------------------------------- Icon profile specifics

    [Fact]
    public void Icon_StripsRootSize_AndDerivesViewBox()
    {
        var r = Icon($"<svg {Ns} width=\"48px\" height=\"32\"><path d=\"M0 0\"/></svg>");
        AssertClean(r, "width=", "height=");
        Assert.Contains("viewBox=\"0 0 48 32\"", r.Svg!);
    }

    [Fact]
    public void Icon_KeepsChildGeometryWidthHeight()
    {
        var r = Icon(Wrap("<rect x=\"1\" y=\"2\" width=\"3\" height=\"4\" rx=\"1\"/>", " width=\"24\" height=\"24\""));
        AssertClean(r);
        Assert.Contains("<rect x=\"1\" y=\"2\" width=\"3\" height=\"4\" rx=\"1\" />", r.Svg!);
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\">", r.Svg);
    }

    [Fact]
    public void Icon_StripsUnreferencedIds_AndPrefixesReferencedOnes()
    {
        var input = Wrap("<defs><linearGradient id=\"g1\"><stop offset=\"0\" stop-color=\"#fff\"/></linearGradient><clipPath id=\"c\"><rect width=\"4\" height=\"4\"/></clipPath></defs><path id=\"lonely\" fill=\"url(#g1)\" clip-path=\"url(#c)\" d=\"M0 0\"/>");
        var r = Icon(input);
        AssertClean(r, "lonely", "id=\"g1\"", "url(#g1)");
        var m = System.Text.RegularExpressions.Regex.Match(r.Svg!, "id=\"(mddi-[0-9a-f]{8}-)g1\"");
        Assert.True(m.Success, r.Svg);
        var prefix = m.Groups[1].Value;
        Assert.Contains($"fill=\"url(#{prefix}g1)\"", r.Svg!);
        Assert.Contains($"clip-path=\"url(#{prefix}c)\"", r.Svg!);
        Assert.Contains($"id=\"{prefix}c\"", r.Svg!);
    }

    [Fact]
    public void Icon_IdPrefix_DependsOnInput_AndIsStableForSameInput()
    {
        var a = Icon(Wrap("<defs><path id=\"p\" d=\"M0 0\"/></defs><use href=\"#p\"/>"));
        var b = Icon(Wrap("<defs><path id=\"p\" d=\"M0 1\"/></defs><use href=\"#p\"/>"));
        var a2 = Icon(Wrap("<defs><path id=\"p\" d=\"M0 0\"/></defs><use href=\"#p\"/>"));
        Assert.Equal(a.Svg, a2.Svg);
        Assert.NotEqual(a.Svg!.Replace("M0 0", "M0 1"), b.Svg);
    }

    [Fact]
    public void Icon_SanitizedOutput_IsIdempotent()
    {
        var first = Icon(Wrap("<defs><linearGradient id=\"g\"/></defs><path fill=\"url(#g)\" d=\"M0 0\"/>", " width=\"24\""));
        var second = Icon(first.Svg!);
        Assert.True(second.Success);
        Assert.Equal(first.Svg, second.Svg);
        Assert.Empty(second.Removed);
    }

    [Fact]
    public void Icon_XlinkHref_BecomesPlainHref()
    {
        var r = Icon(Wrap("<defs><path id=\"p\" d=\"M0 0\"/></defs><use xlink:href=\"#p\"/>"));
        AssertClean(r, "xlink");
        Assert.Matches("<use href=\"#mddi-[0-9a-f]{8}-p\"", r.Svg!);
    }

    [Fact]
    public void Icon_DropsDataAttributes_SnapshotKeepsThem()
    {
        var svg = Wrap("<g data-id=\"A\" data-ast=\"n:A\" aria-label=\"node\" role=\"img\"><path d=\"M0 0\"/></g>");
        var icon = Icon(svg);
        AssertClean(icon, "data-id", "data-ast");
        Assert.Contains("aria-label=\"node\"", icon.Svg!);
        var snap = Snap(svg);
        AssertClean(snap);
        Assert.Contains("data-id=\"A\" data-ast=\"n:A\"", snap.Svg!);
    }

    [Fact]
    public void TrySplitIcon_ReturnsViewBoxAndBody()
    {
        var r = Icon(Wrap("<g fill=\"none\" stroke=\"currentColor\"><path d=\"M1 1h2\"/></g>"));
        Assert.True(SvgSanitizer.TrySplitIcon(r.Svg, out var vb, out var body));
        Assert.Equal("0 0 24 24", vb);
        Assert.Equal("<g fill=\"none\" stroke=\"currentColor\"><path d=\"M1 1h2\" /></g>", body);
        Assert.False(SvgSanitizer.TrySplitIcon("<nope", out _, out _));
    }

    [Fact]
    public void CleanInput_HasNoRemovals()
    {
        var r = Snap(Wrap("<g class=\"x\" transform=\"translate(1,2)\"><circle cx=\"1\" cy=\"1\" r=\"1\"/><text x=\"0\" y=\"0\">a &lt; b</text></g>"));
        AssertClean(r);
        Assert.Empty(r.Removed);
        Assert.Contains("a &lt; b", r.Svg!);
    }

    // ---------------------------------------------------------------- Mermaid 13 fixtures (Snapshot round trip)

    private const string FlowchartFixture = """
<svg id="mermaid-1" width="100%" xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" class="flowchart" style="max-width: 246.5px;" viewBox="0 0 246.5 174" role="graphics-document document" aria-roledescription="flowchart-v2"><style>#mermaid-1{font-family:"trebuchet ms",verdana,arial,sans-serif;font-size:16px;fill:#333;}@keyframes edge-animation-frame{from{stroke-dashoffset:0;}}@keyframes dash{to{stroke-dashoffset:0;}}#mermaid-1 .edge-animation-slow{stroke-dasharray:9,5!important;stroke-dashoffset:900;animation:dash 50s linear infinite;stroke-linecap:round;}#mermaid-1 .error-icon{fill:#552222;}#mermaid-1 .node rect,#mermaid-1 .node circle,#mermaid-1 .node polygon{fill:#ECECFF;stroke:#9370DB;stroke-width:1px;}#mermaid-1 .label text,#mermaid-1 span{fill:#333;color:#333;}#mermaid-1 .edgeLabel p{background-color:rgba(232,232,232, 0.8);}#mermaid-1 :root{--mermaid-font-family:"trebuchet ms",verdana,arial,sans-serif;}</style><g><marker id="mermaid-1_flowchart-v2-pointEnd" class="marker flowchart-v2" viewBox="0 0 10 10" refX="5" refY="5" markerUnits="userSpaceOnUse" markerWidth="8" markerHeight="8" orient="auto"><path d="M 0 0 L 10 5 L 0 10 z" class="arrowMarkerPath" style="stroke-width: 1; stroke-dasharray: 1, 0;"/></marker><marker id="mermaid-1_flowchart-v2-circleEnd" class="marker flowchart-v2" viewBox="0 0 10 10" refX="11" refY="5" markerUnits="userSpaceOnUse" markerWidth="11" markerHeight="11" orient="auto"><circle cx="5" cy="5" r="5" class="arrowMarkerPath" style="stroke-width: 1; stroke-dasharray: 1, 0;"/></marker><g class="root"><g class="clusters"/><g class="edgePaths"><path d="M61.5,62L61.5,66.2C61.5,70.3,61.5,78.7,61.5,86.3L61.5,94" id="L_A_B_0" class="edge-thickness-normal edge-pattern-solid edge-thickness-normal edge-pattern-solid flowchart-link" style=";" data-edge="true" data-et="edge" data-id="L_A_B_0" data-points="W3sieCI6NjEuNSwieSI6NjJ9XQ==" data-ast="e:A&gt;B#0" marker-end="url(#mermaid-1_flowchart-v2-pointEnd)"/></g><g class="edgeLabels"><g class="edgeLabel"><g class="label" data-id="L_A_B_0" transform="translate(0, 0)"><foreignObject width="0" height="0"><div xmlns="http://www.w3.org/1999/xhtml" class="labelBkg" style="display: table-cell; white-space: nowrap; line-height: 1.5; max-width: 200px; text-align: center;"><span class="edgeLabel"></span></div></foreignObject></g></g></g><g class="nodes"><g class="node default" id="flowchart-A-0" data-look="classic" data-ast="n:A" transform="translate(61.5, 35)"><rect class="basic label-container" style="" x="-53.5" y="-27" width="107" height="54"/><g class="label" style="" transform="translate(-23.5, -12)"><rect/><foreignObject width="47" height="24"><div xmlns="http://www.w3.org/1999/xhtml" style="display: table-cell; white-space: nowrap; line-height: 1.5; max-width: 200px; text-align: center;"><span class="nodeLabel"><p>Start</p></span></div></foreignObject></g></g><g class="node default" id="flowchart-B-1" data-look="classic" data-ast="n:B" transform="translate(61.5, 135)"><polygon points="39,0 78,-39 39,-78 0,-39" class="label-container" transform="translate(-38.5,39)"/><g class="label" style="" transform="translate(-23.5, -12)"><rect/><foreignObject width="47" height="24"><div xmlns="http://www.w3.org/1999/xhtml" style="display: table-cell; white-space: nowrap; line-height: 1.5; max-width: 200px; text-align: center;"><span class="nodeLabel"><p>Done?</p></span></div></foreignObject></g></g></g></g></g></svg>
""";

    private const string SequenceFixture = """
<svg aria-roledescription="sequence" role="graphics-document document" viewBox="-50 -10 450 259" style="max-width: 450px;" xmlns:xlink="http://www.w3.org/1999/xlink" xmlns="http://www.w3.org/2000/svg" width="100%" id="mermaid-2"><style>#mermaid-2 .actor{stroke:hsl(259.6, 59.8%, 87.9%);fill:#ECECFF;}#mermaid-2 .messageLine0{stroke-width:1.5;stroke-dasharray:none;stroke:#333;}#mermaid-2 #arrowhead path{fill:#333;stroke:#333;}</style><g><rect class="actor actor-bottom" ry="3" rx="3" name="Bob" height="65" width="150" stroke="#666" fill="#eaeaea" y="173" x="200"/><text style="text-anchor: middle; font-size: 16px; font-weight: 400;" class="actor actor-box" alignment-baseline="central" dominant-baseline="central" y="205.5" x="275"><tspan dy="0" x="275">Bob</tspan></text></g><g><line name="Alice" stroke="#999" stroke-width="0.5px" class="actor-line 200" y2="173" x2="75" y1="65" x1="75" id="actor0"/><g id="root-0"><rect class="actor actor-top" ry="3" rx="3" name="Alice" height="65" width="150" stroke="#666" fill="#eaeaea" y="0" x="0"/><text style="text-anchor: middle; font-size: 16px; font-weight: 400;" class="actor actor-box" alignment-baseline="central" dominant-baseline="central" y="32.5" x="75"><tspan dy="0" x="75">Alice</tspan></text></g></g><defs><symbol height="24" width="24" id="computer"><path d="M2 2v13h20v-13h-20zm18 11h-16v-9h16v9zm-10.228 6l.466-1h3.524l.467 1h-4.457z" transform="scale(.5)"/></symbol></defs><defs><marker orient="auto-start-reverse" markerHeight="12" markerWidth="12" markerUnits="userSpaceOnUse" refY="5" refX="7.9" id="arrowhead"><path d="M -1 0 L 10 5 L 0 10 z"/></marker></defs><text dy="1em" style="font-size: 16px; font-weight: 400;" class="messageText" alignment-baseline="middle" dominant-baseline="middle" text-anchor="middle" y="80" x="175">Hello Bob</text><line style="fill: none;" marker-end="url(#arrowhead)" stroke="none" stroke-width="2" class="messageLine0" y2="109" x2="271" y1="109" x1="76"/></svg>
""";

    private const string ClassFixture = """
<svg id="mermaid-3" width="100%" xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" class="classDiagram" style="max-width: 190px;" viewBox="0 0 190 236" role="graphics-document document" aria-roledescription="class"><style>#mermaid-3 g.classGroup text{fill:#9370DB;stroke:none;font-size:10px;}#mermaid-3 .divider{stroke:#9370DB;stroke-width:1;}</style><g><defs><marker id="mermaid-3_class-aggregationStart" class="marker aggregation class" refX="18" refY="7" markerWidth="190" markerHeight="240" orient="auto"><path d="M 18,7 L9,13 L1,7 L9,1 Z"/></marker></defs><g class="root"><g class="nodes"><g class="node default" id="classId-Animal-0" data-look="classic" transform="translate(95, 60)"><g class="basic label-container"><path d="M-87 -52 L87 -52 L87 52 L-87 52" stroke="none" stroke-width="0" fill="#ECECFF" style=""/><path d="M-87 -52 C-27 -52, 29 -52, 87 -52" stroke="#9370DB" stroke-width="1.3" fill="none" stroke-dasharray="0 0" style=""/></g><g class="annotation-group text" transform="translate(0, -40)"/><g class="label-group text" transform="translate(-24, -40)"><g class="label" style="font-weight: bolder" transform="translate(0,-12)"><foreignObject width="48" height="24"><div style="display: table-cell; white-space: nowrap; line-height: 1.5; max-width: 95px; text-align: center;" xmlns="http://www.w3.org/1999/xhtml"><span class="nodeLabel markdown-node-label"><p>Animal</p></span></div></foreignObject></g></g><g class="members-group text" transform="translate(-79, 4)"><g class="label" style="" transform="translate(0,-12)"><foreignObject width="85" height="24"><div style="display: table-cell; white-space: nowrap; line-height: 1.5; max-width: 95px;" xmlns="http://www.w3.org/1999/xhtml"><span class="nodeLabel markdown-node-label"><p>+int age</p></span></div></foreignObject></g></g><g class="divider" style=""><path d="M-87 -4 L87 -4" stroke="#9370DB" stroke-width="1.3" fill="none" stroke-dasharray="0 0"/></g></g></g></g></g></svg>
""";

    private const string ErFixture = """
<svg id="mermaid-4" width="100%" xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" class="erDiagram" style="max-width: 300px;" viewBox="0 0 300 400" role="graphics-document document" aria-roledescription="er"><style>#mermaid-4 .entityBox{fill:#ECECFF;stroke:#9370DB;}#mermaid-4 .relationshipLabelBox{fill:hsl(80, 100%, 96.2745098039%);opacity:0.7;}</style><g><defs><marker id="mermaid-4_er-onlyOneStart" class="marker onlyOne er" refX="0" refY="9" markerWidth="18" markerHeight="18" orient="auto"><path d="M9,0 L9,18 M15,0 L15,18"/></marker><marker id="mermaid-4_er-zeroOrMoreEnd" class="marker zeroOrMore er" refX="39" refY="18" markerWidth="45" markerHeight="36" orient="auto"><circle fill="white" cx="9" cy="18" r="6"/><path d="M21,18 Q39,0 57,18"/></marker></defs><g class="root"><g class="edgePaths"><path d="M150,100L150,300" id="id_entity-CUSTOMER-0_entity-ORDER-1_0" class="edge-thickness-normal edge-pattern-solid relationshipLine" style="undefined;;;undefined" data-edge="true" data-et="edge" data-id="id_entity-CUSTOMER-0_entity-ORDER-1_0" marker-start="url(#mermaid-4_er-onlyOneStart)" marker-end="url(#mermaid-4_er-zeroOrMoreEnd)"/></g><g class="nodes"><g class="node default" id="entity-CUSTOMER-0" data-look="classic" transform="translate(150, 50)"><g style=""><path d="M-60 -25 L60 -25 L60 25 L-60 25" stroke="none" stroke-width="0" fill="#ECECFF"/></g><g class="label name" transform="translate(-40, -12)" style=""><foreignObject width="80" height="24"><div xmlns="http://www.w3.org/1999/xhtml" style="display: table-cell; white-space: nowrap; line-height: 1.5; max-width: 200px; text-align: start;"><span class="nodeLabel"><p>CUSTOMER</p></span></div></foreignObject></g></g></g></g></g></svg>
""";

    private const string ArchitectureFixture = """
<svg id="mermaid-5" width="100%" xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" style="max-width: 400px;" viewBox="-40 -40 400 200" role="graphics-document document" aria-roledescription="architecture"><style>#mermaid-5 .node-bkg{fill:none;stroke:hsl(240, 60%, 86.2745098039%);stroke-width:2px;stroke-dasharray:8;}#mermaid-5 .node-icon-text{display:flex;align-items:center;}</style><g/><g class="architecture-edges"><g><path d="M 40,40 L 240,40" class="edge"/></g></g><g class="architecture-services"><g id="service-db" class="architecture-service" transform="translate(0,0)"><g><text class="service-label" transform="translate(40, 80)"><tspan x="0" dy="1.1em" text-anchor="middle">Database</tspan></text></g><g><g><svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 80 80" width="80" height="80"><g><rect width="80" height="80" style="fill: #087ebf; stroke-width: 0px;"/><path id="b" data-name="4" d="m20,57.86c0,3.94,8.95,7.14,20,7.14s20-3.2,20-7.14" style="fill: none; stroke: #fff; stroke-miterlimit: 10; stroke-width: 2px;"/></g></svg></g></g></g><g id="service-server" class="architecture-service" transform="translate(200,0)"><g><text class="service-label" transform="translate(40, 80)"><tspan x="0" dy="1.1em" text-anchor="middle">Server</tspan></text></g><g><g><svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 80 80" width="80" height="80"><g><rect width="80" height="80" style="fill: #087ebf; stroke-width: 0px;"/><rect x="17.5" y="17.5" width="45" height="45" rx="2" ry="2" style="fill: none; stroke: #fff; stroke-miterlimit: 10; stroke-width: 2px;"/></g></svg></g></g></g></g><g class="architecture-groups"/></svg>
""";

    public static IEnumerable<object[]> MermaidFixtures() => new[]
    {
        new object[] { "flowchart", FlowchartFixture },
        new object[] { "sequence", SequenceFixture },
        new object[] { "class", ClassFixture },
        new object[] { "er", ErFixture },
        new object[] { "architecture", ArchitectureFixture }
    };

    private static string Signature(XElement root) =>
        string.Join("|", root.DescendantsAndSelf().Select(e =>
            e.Name.LocalName + "#" + (string?)e.Attribute("class") + "#" + (string?)e.Attribute("id") + "#" + (string?)e.Attribute("transform")
            + "#" + (string?)e.Attribute("d") + "#" + string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value))));

    [Theory]
    [MemberData(nameof(MermaidFixtures))]
    public void Snapshot_MermaidFixture_RoundTripsWithIdenticalVisibleStructure(string kind, string fixture)
    {
        var r = Snap(fixture.Trim());
        Assert.True(r.Success, kind + ": " + r.Error);
        var before = XDocument.Parse(fixture.Trim()).Root!;
        var after = XDocument.Parse(r.Svg!).Root!;
        Assert.Equal(Signature(before), Signature(after));
        Assert.Empty(r.Removed);
    }

    [Theory]
    [MemberData(nameof(MermaidFixtures))]
    public void Snapshot_MermaidFixture_KeepsStyleMarkersAndDataAttributes(string kind, string fixture)
    {
        var r = Snap(fixture.Trim());
        Assert.True(r.Success, kind);
        var svg = r.Svg!;
        Assert.Contains("<style>#mermaid-", svg);
        Assert.Contains("aria-roledescription=", svg);
        Assert.Contains("xmlns:xlink=\"http://www.w3.org/1999/xlink\"", svg);
        var before = XDocument.Parse(fixture.Trim()).Root!;
        var after = XDocument.Parse(svg).Root!;
        Assert.Equal(before.Descendants().Count(e => e.Name.LocalName == "marker"), after.Descendants().Count(e => e.Name.LocalName == "marker"));
        Assert.Equal(before.Descendants().Count(e => e.Name.LocalName == "foreignObject"), after.Descendants().Count(e => e.Name.LocalName == "foreignObject"));
        Assert.Equal(before.Descendants().Attributes().Count(a => a.Name.LocalName.StartsWith("data-")), after.Descendants().Attributes().Count(a => a.Name.LocalName.StartsWith("data-")));
        // Identical style sheet text (nothing in Mermaid's CSS is unsafe).
        Assert.Equal(before.Descendants().First(e => e.Name.LocalName == "style").Value, after.Descendants().First(e => e.Name.LocalName == "style").Value);
    }

    [Fact]
    public void Snapshot_Flowchart_KeepsDataAstAndMarkerReference()
    {
        var r = Snap(FlowchartFixture.Trim());
        Assert.Contains("data-ast=\"n:A\"", r.Svg!);
        Assert.Contains("data-ast=\"e:A&gt;B#0\"", r.Svg!);
        Assert.Contains("marker-end=\"url(#mermaid-1_flowchart-v2-pointEnd)\"", r.Svg!);
        Assert.Contains("<span class=\"nodeLabel\"><p>Start</p></span>", r.Svg!);
        Assert.Contains("id=\"mermaid-1\"", r.Svg!);
        Assert.Contains("width=\"100%\"", r.Svg!);
    }

    [Fact]
    public void Snapshot_MaliciousAdditionsToMermaidOutput_AreRemovedButDiagramKept()
    {
        var tampered = FlowchartFixture.Trim()
            .Replace("<g class=\"root\">", "<g class=\"root\"><script>alert(1)</script><a xlink:href=\"javascript:alert(2)\"><text>click</text></a>")
            .Replace("<p>Start</p>", "<p>Start<iframe src=\"http://evil\"></iframe></p>")
            .Replace("#mermaid-1 .error-icon{fill:#552222;}", "#mermaid-1 .error-icon{fill:#552222;background:url(http://evil/t.png)}@import url(http://evil/a.css);");
        var r = Snap(tampered);
        AssertClean(r, "<script", "javascript", "iframe", "evil", "@import");
        Assert.Contains(">click</text>", r.Svg!);
        Assert.Contains("<p>Start</p>", r.Svg!);
        Assert.Contains("#mermaid-1 .error-icon{fill:#552222}", r.Svg!);
        Assert.True(r.Removed.Count >= 4);
    }

    [Fact]
    public void Icon_MermaidFixture_StillSanitizesButDropsSnapshotOnlyParts()
    {
        var r = Icon(FlowchartFixture.Trim());
        AssertClean(r, "<style", "foreignObject", "data-ast");
        Assert.Contains("<marker", r.Svg!);
    }
}
