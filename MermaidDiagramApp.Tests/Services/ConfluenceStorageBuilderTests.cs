using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class ConfluenceStorageBuilderTests
{
    private const string Id = "a1b2c3d4e5f6";
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 10, 45, 0, TimeSpan.Zero);
    private static readonly string Hash = new string('9', 64);

    private static string Section(string source = "flowchart LR\n A-->B", string title = "System Overview", bool includeSource = true) =>
        ConfluenceStorageBuilder.BuildSection(Id, title, "mdd-" + Id + ".svg", source, includeSource, "1.8.0", Now, Hash);

    [Fact]
    public void Section_StartsAndEndsWithAnchorMacros()
    {
        var s = Section();
        Assert.StartsWith("<ac:structured-macro ac:name=\"anchor\"><ac:parameter ac:name=\"\">mermaid-diagram-sync-" + Id + "-start</ac:parameter></ac:structured-macro>", s);
        Assert.EndsWith("<ac:structured-macro ac:name=\"anchor\"><ac:parameter ac:name=\"\">mermaid-diagram-sync-" + Id + "-end</ac:parameter></ac:structured-macro>", s);
    }

    [Fact]
    public void Section_ReferencesAttachment_AndMetadata()
    {
        var s = Section();
        Assert.Contains("<ri:attachment ri:filename=\"mdd-a1b2c3d4e5f6.svg\" />", s);
        Assert.Contains("Synced from MermaidDiagram 1.8.0 · 2027-01-01 10:45 UTC · sha256:999999999999", s);
    }

    [Fact]
    public void Section_WithSource_HasExpandAndCodeMacro()
    {
        var s = Section();
        Assert.Contains("<ac:structured-macro ac:name=\"expand\"><ac:parameter ac:name=\"title\">Mermaid source</ac:parameter>", s);
        Assert.Contains("<ac:parameter ac:name=\"language\">text</ac:parameter><ac:plain-text-body><![CDATA[flowchart LR\n A-->B]]></ac:plain-text-body>", s);
    }

    [Fact]
    public void Section_WithoutSource_HasNoExpand()
    {
        var s = Section(includeSource: false);
        Assert.DoesNotContain("expand", s);
        Assert.DoesNotContain("CDATA", s);
    }

    [Fact]
    public void Title_IsXmlEscapedInAltAttribute()
    {
        var s = Section(title: "A & B <script>\"x\"'");
        Assert.Contains("ac:alt=\"A &amp; B &lt;script&gt;&quot;x&quot;&#39;\"", s);
        Assert.DoesNotContain("<script>", s);
    }

    [Theory]
    [InlineData("a]]>b", "<![CDATA[a]]]]><![CDATA[>b]]>")]
    [InlineData("]]>]]>", "<![CDATA[]]]]><![CDATA[>]]]]><![CDATA[>]]>")]
    [InlineData("plain", "<![CDATA[plain]]>")]
    [InlineData("", "<![CDATA[]]>")]
    public void Cdata_SplitsTerminator(string text, string expected) =>
        Assert.Equal(expected, ConfluenceStorageBuilder.Cdata(text));

    [Fact]
    public void Cdata_RemovesInvalidXmlCharacters()
    {
        Assert.Equal("<![CDATA[ab]]>", ConfluenceStorageBuilder.Cdata("a\u0001b"));
        Assert.Equal("<![CDATA[a\tb]]>", ConfluenceStorageBuilder.Cdata("a\tb"));
    }

    [Fact]
    public void EscapeXml_EscapesAllSpecialCharacters() =>
        Assert.Equal("&lt;a href=&quot;x&quot;&gt;&amp;&#39;", ConfluenceStorageBuilder.EscapeXml("<a href=\"x\">&'"));

    [Fact]
    public void ReplaceOrAppend_EmptyStorage_Appends()
    {
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection("", Id, Section());
        Assert.True(result.Success);
        Assert.False(result.Replaced);
        Assert.Equal(Section(), result.Storage);
    }

    [Fact]
    public void ReplaceOrAppend_NoSection_AppendsAtEnd()
    {
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection("<p>Intro</p>", Id, Section());
        Assert.True(result.Success);
        Assert.False(result.Replaced);
        Assert.StartsWith("<p>Intro</p>", result.Storage);
        Assert.EndsWith("-end</ac:parameter></ac:structured-macro>", result.Storage);
    }

    [Fact]
    public void ReplaceOrAppend_ExistingSection_ReplacedInPlace()
    {
        var old = Section(source: "graph TD\n OLD");
        var storage = "<p>Before</p>" + old + "<p>After</p>";
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection(storage, Id, Section(source: "graph TD\n NEW"));
        Assert.True(result.Success);
        Assert.True(result.Replaced);
        Assert.StartsWith("<p>Before</p>", result.Storage);
        Assert.EndsWith("<p>After</p>", result.Storage);
        Assert.Contains("NEW", result.Storage);
        Assert.DoesNotContain("OLD", result.Storage);
    }

    [Fact]
    public void ReplaceOrAppend_ToleratesAttributeOrderAndWhitespace()
    {
        // Confluence re-serializes macros with extra attributes, single quotes and line breaks.
        var storage = "<p>x</p><ac:structured-macro ac:macro-id=\"1f\" ac:schema-version=\"1\" ac:name='anchor'>\n  <ac:parameter ac:name=\"\"> mermaid-diagram-sync-" + Id + "-start </ac:parameter>\n</ac:structured-macro>" +
                      "<p>old body</p>" +
                      "<ac:structured-macro ac:name=\"anchor\" ac:schema-version=\"1\"><ac:parameter ac:name=\"\">mermaid-diagram-sync-" + Id + "-end</ac:parameter></ac:structured-macro><p>tail</p>";
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection(storage, Id, Section());
        Assert.True(result.Success);
        Assert.True(result.Replaced);
        Assert.Equal("<p>x</p>" + Section() + "<p>tail</p>", result.Storage);
    }

    [Fact]
    public void ReplaceOrAppend_OtherMarkersAreLeftAlone()
    {
        var other = ConfluenceStorageBuilder.BuildSection("zzzzzzzzzzzz", "Other", "mdd-zzzzzzzzzzzz.svg", "x", true, "1.8.0", Now, Hash);
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection(other, Id, Section());
        Assert.True(result.Success);
        Assert.False(result.Replaced);
        Assert.StartsWith(other, result.Storage);
    }

    [Fact]
    public void ReplaceOrAppend_StartWithoutEnd_IsDamaged()
    {
        var storage = "<p>x</p>" + ConfluenceStorageBuilder.Anchor(Id, start: true) + "<p>orphan</p>";
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection(storage, Id, Section());
        Assert.False(result.Success);
        Assert.Equal(ConfluenceStorageBuilder.DamagedSectionMessage, result.Error);
        Assert.Null(result.Storage);
    }

    [Fact]
    public void ReplaceOrAppend_EndBeforeStart_IsDamaged()
    {
        var storage = ConfluenceStorageBuilder.Anchor(Id, start: false) + "<p>x</p>" + ConfluenceStorageBuilder.Anchor(Id, start: true);
        Assert.False(ConfluenceStorageBuilder.ReplaceOrAppendSection(storage, Id, Section()).Success);
    }

    [Fact]
    public void ReplaceOrAppend_PlainTextMentionOfMarker_IsNotAnAnchor()
    {
        var storage = "<p>mermaid-diagram-sync-" + Id + "-start</p>";
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection(storage, Id, Section());
        Assert.True(result.Success);
        Assert.False(result.Replaced);
    }

    [Fact]
    public void ReplaceOrAppend_NullStorage_Appends()
    {
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection(null, Id, Section());
        Assert.True(result.Success);
        Assert.Equal(Section(), result.Storage);
    }

    [Fact]
    public void ReplaceOrAppend_HugeAdversarialStorage_CompletesQuickly()
    {
        // Lots of unterminated macro openers: the regex has a timeout and must not hang.
        var storage = string.Concat(Enumerable.Repeat("<ac:structured-macro ac:name=\"anchor\" ", 20000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection(storage, Id, Section());
        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.True(result.Success || result.Error != null);
    }

    [Fact]
    public void ReplaceOrAppend_IsIdempotent()
    {
        var once = ConfluenceStorageBuilder.ReplaceOrAppendSection("<p>a</p>", Id, Section()).Storage;
        var twice = ConfluenceStorageBuilder.ReplaceOrAppendSection(once, Id, Section()).Storage;
        Assert.Equal(once, twice);
    }

    [Fact]
    public void AttachmentFileName_SvgAndPng()
    {
        Assert.Equal("mdd-a1b2c3d4e5f6.svg", ConfluenceStorageBuilder.AttachmentFileName(Id, png: false));
        Assert.Equal("mdd-a1b2c3d4e5f6.png", ConfluenceStorageBuilder.AttachmentFileName(Id, png: true));
    }

    [Fact]
    public void ToString_DoesNotIncludeStorage()
    {
        var result = ConfluenceStorageBuilder.ReplaceOrAppendSection("<p>secret body</p>", Id, Section());
        Assert.DoesNotContain("secret body", result.ToString());
    }
}
