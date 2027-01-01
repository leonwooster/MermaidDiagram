using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioLabelTextTests
{
    [Theory]
    [InlineData("Line 1<br>Line 2", "Line 1\nLine 2")]
    [InlineData("Line 1<br/>Line 2", "Line 1\nLine 2")]
    [InlineData("Line 1<BR />Line 2", "Line 1\nLine 2")]
    [InlineData("<div>One</div><div>Two</div>", "One\nTwo")]
    [InlineData("<p>Para</p><p>Graph</p>", "Para\nGraph")]
    [InlineData("<ul><li>a</li><li>b</li></ul>", "a\nb")]
    public void Html_LineBreakingTags_BecomeNewlines(string html, string expected)
    {
        Assert.Equal(expected, DrawioLabelText.ToPlainText(html));
    }

    [Theory]
    [InlineData("<b>Bold</b> and <i>italic</i>", "Bold and italic")]
    [InlineData("<span style=\"color: rgb(255, 0, 0);\">Red</span>", "Red")]
    [InlineData("<font face=\"Arial\" color=\"#ff0000\">Font</font>", "Font")]
    [InlineData("<a href=\"javascript:alert(1)\">link</a>", "link")]
    public void Html_InlineTags_AreRemoved(string html, string expected)
    {
        Assert.Equal(expected, DrawioLabelText.ToPlainText(html));
    }

    [Theory]
    [InlineData("Tom &amp; Jerry", "Tom & Jerry")]
    [InlineData("&lt;tag&gt;", "<tag>")]
    [InlineData("&quot;q&quot; &#39;s&#39;", "\"q\" 's'")]
    [InlineData("a&nbsp;&nbsp;b", "a b")]
    [InlineData("&#x1F600; &#9829;", "😀 ♥")]
    [InlineData("&unknown; stays", "&unknown; stays")]
    public void Html_Entities_AreDecoded(string html, string expected)
    {
        Assert.Equal(expected, DrawioLabelText.ToPlainText(html));
    }

    [Fact]
    public void Html_ScriptAndStyleContent_IsDropped()
    {
        Assert.Equal("Safe text", DrawioLabelText.ToPlainText("<script>alert('x')</script>Safe <style>.a{}</style>text"));
    }

    [Fact]
    public void Html_Comments_AreDropped()
    {
        Assert.Equal("Visible", DrawioLabelText.ToPlainText("<!-- hidden -->Visible"));
    }

    [Fact]
    public void Html_LoneLessThan_IsText()
    {
        Assert.Equal("a < b", DrawioLabelText.ToPlainText("a < b"));
        Assert.Equal("1<2", DrawioLabelText.ToPlainText("1<2"));
    }

    [Fact]
    public void Html_SourceNewlines_AreWhitespace()
    {
        Assert.Equal("one two", DrawioLabelText.ToPlainText("one\ntwo"));
    }

    [Fact]
    public void Plain_SourceNewlines_AreKept()
    {
        Assert.Equal("one\ntwo", DrawioLabelText.ToPlainText("one\r\ntwo", isHtml: false));
        Assert.Equal("<b>x</b>", DrawioLabelText.ToPlainText("<b>x</b>", isHtml: false));
    }

    [Fact]
    public void Whitespace_IsCollapsedAndTrimmed()
    {
        Assert.Equal("a b\n\nc", DrawioLabelText.ToPlainText("  a \t  b  <br><br><br>   c   "));
    }

    [Fact]
    public void Emoji_AndNonLatin_AreKept()
    {
        Assert.Equal("🖥️ 日本語 Ünï", DrawioLabelText.ToPlainText("🖥️ 日本語 <b>Ünï</b>"));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("<br><br>", "")]
    public void Empty_Inputs_GiveEmpty(string? html, string expected)
    {
        Assert.Equal(expected, DrawioLabelText.ToPlainText(html));
    }

    [Fact]
    public void StyleOverload_UsesHtmlFlag()
    {
        Assert.Equal("a\nb", DrawioLabelText.ToPlainText("a<br>b", DrawioStyle.Parse("html=1;")));
        Assert.Equal("a<br>b", DrawioLabelText.ToPlainText("a<br>b", DrawioStyle.Parse("rounded=0;")));
        Assert.True(DrawioLabelText.IsHtml(DrawioStyle.Parse("html=1")));
        Assert.False(DrawioLabelText.IsHtml(null));
    }

    [Theory]
    [InlineData("a & b", "a &amp; b")]
    [InlineData("<x>", "&lt;x&gt;")]
    [InlineData("say \"hi\"", "say &quot;hi&quot;")]
    [InlineData("one\ntwo", "one<br>two")]
    [InlineData("one\r\ntwo", "one<br>two")]
    public void ToHtml_EscapesAndBreaks(string text, string expected)
    {
        Assert.Equal(expected, DrawioLabelText.ToHtml(text));
    }

    [Theory]
    [InlineData("a < b & \"c\"\nline 2")]
    [InlineData("🎉 emoji & <tags>")]
    public void ToHtml_ThenToPlainText_RoundTrips(string text)
    {
        Assert.Equal(text, DrawioLabelText.ToPlainText(DrawioLabelText.ToHtml(text)));
    }

    [Theory]
    [InlineData("#quot;Hi#quot;", "\"Hi\"")]
    [InlineData("#35; hash", "# hash")]
    [InlineData("I #9829; you", "I ♥ you")]
    [InlineData("#x2665;", "♥")]
    [InlineData("#amp; and #lt;", "& and <")]
    [InlineData("#notanentity; #", "#notanentity; #")]
    [InlineData("C# is fine", "C# is fine")]
    public void MermaidEntities_AreDecoded(string input, string expected)
    {
        Assert.Equal(expected, DrawioLabelText.DecodeMermaidEntities(input));
    }

    [Fact]
    public void FromMermaidLabel_BrAndEntities()
    {
        Assert.Equal("Line #1\n\"two\"", DrawioLabelText.FromMermaidLabel("Line #35;1<br/>#quot;two#quot;"));
        Assert.Equal("a\nb", DrawioLabelText.FromMermaidLabel("a<BR>b"));
        Assert.Equal("<bring>", DrawioLabelText.FromMermaidLabel("<bring>"));
    }
}
