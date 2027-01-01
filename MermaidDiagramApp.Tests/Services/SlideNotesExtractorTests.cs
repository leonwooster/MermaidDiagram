using System.Linq;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class SlideNotesExtractorTests
{
    [Theory]
    [InlineData("<!-- notes: Say hello -->", "Say hello")]
    [InlineData("<!--notes:Say hello-->", "Say hello")]
    [InlineData("<!-- NOTES: Upper -->", "Upper")]
    [InlineData("<!--   Notes:   padded   -->", "padded")]
    [InlineData("# Title\n\nText <!-- notes: inline --> more", "inline")]
    public void SingleComment(string markdown, string expected) =>
        Assert.Equal(expected, SlideNotesExtractor.Extract(markdown));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("# Just a slide")]
    [InlineData("<!-- a normal comment -->")]
    [InlineData("<!-- note: singular -->")]
    [InlineData("<!-- notes: -->")]
    [InlineData("<!-- notes:    \n   -->")]
    [InlineData("<!-- notes: never closed")]
    public void NoNotes(string? markdown)
    {
        Assert.Null(SlideNotesExtractor.Extract(markdown));
        Assert.False(SlideNotesExtractor.HasNotes(markdown));
    }

    [Fact]
    public void MultiLineComment()
    {
        const string md = "# Slide\n<!-- notes:\n  First point\n  Second point\n-->";
        Assert.Equal("First point\nSecond point", SlideNotesExtractor.Extract(md));
    }

    [Fact]
    public void InnerBlankLines_CollapseToOne()
    {
        Assert.Equal("a\n\nb", SlideNotesExtractor.Extract("<!-- notes: a\n\n\n\nb -->"));
    }

    [Fact]
    public void SeveralComments_JoinedWithBlankLine()
    {
        Assert.Equal("one\n\ntwo", SlideNotesExtractor.Extract("<!-- notes: one -->\ntext\n<!-- notes: two -->"));
    }

    [Fact]
    public void OtherCommentsIgnored()
    {
        Assert.Equal("keep", SlideNotesExtractor.Extract("<!-- todo: x -->\n<!-- notes: keep -->\n<!-- fixme -->"));
    }

    [Fact]
    public void CommentsInsideFences_Ignored()
    {
        const string md = "```html\n<!-- notes: code sample -->\n```\n\n<!-- notes: real -->";
        Assert.Equal("real", SlideNotesExtractor.Extract(md));
    }

    [Fact]
    public void CommentsInsideMermaidFence_Ignored()
    {
        Assert.Null(SlideNotesExtractor.Extract("```mermaid\nflowchart TD\n%% <!-- notes: no -->\n```"));
    }

    [Fact]
    public void InlineCode_Ignored()
    {
        Assert.Null(SlideNotesExtractor.Extract("Write `<!-- notes: x -->` to add notes"));
    }

    [Fact]
    public void CrLf_Normalized()
    {
        Assert.Equal("a\nb", SlideNotesExtractor.Extract("<!-- notes:\r\na\r\nb\r\n-->"));
    }

    [Fact]
    public void HtmlInNotes_KeptAsText()
    {
        Assert.Equal("<b>bold</b> & co", SlideNotesExtractor.Extract("<!-- notes: <b>bold</b> & co -->"));
    }

    [Fact]
    public void CappedAt2000()
    {
        var notes = SlideNotesExtractor.Extract("<!-- notes: " + new string('x', 5000) + " -->")!;
        Assert.Equal(SlideNotesExtractor.MaxNotesLength, notes.Length);
        Assert.EndsWith("…", notes);
    }

    [Fact]
    public void Strip_RemovesOnlyNotesComments()
    {
        const string md = "# T\n<!-- notes: hidden -->\nText <!-- other --> end";
        Assert.Equal("# T\n\nText <!-- other --> end", SlideNotesExtractor.Strip(md));
    }

    [Fact]
    public void Strip_NoNotes_Unchanged()
    {
        Assert.Equal("# T\ntext", SlideNotesExtractor.Strip("# T\ntext"));
        Assert.Equal(string.Empty, SlideNotesExtractor.Strip(null));
    }

    // ---- SlideSplitter / PptxDeckPlanner integration ----

    [Fact]
    public void SlideSplitter_PopulatesNotes_PerSlide()
    {
        var deck = SlideSplitter.Split("# One\n<!-- notes: first -->\n\n---\n\n# Two", ContentType.Markdown);
        Assert.Equal("first", deck.Slides[0].Notes);
        Assert.Null(deck.Slides[1].Notes);
        Assert.Contains("<!-- notes: first -->", deck.Slides[0].Markdown);
    }

    [Fact]
    public void SlideSplitter_MermaidFile_NoNotes()
    {
        var deck = SlideSplitter.Split("flowchart TD\n A", ContentType.Mermaid);
        Assert.Null(deck.Slides[0].Notes);
    }

    [Fact]
    public void Pptx_ExtractNotes_PrefersExplicitNotes()
    {
        Assert.Equal("Speak this", PptxDeckPlanner.ExtractNotes("# Title\n\nSome prose here.\n<!-- notes: Speak this -->"));
        Assert.Equal("Some prose here.", PptxDeckPlanner.ExtractNotes("# Title\n\nSome prose here."));
    }

    [Fact]
    public void Pptx_Plan_UsesSlideNotes()
    {
        var plan = PptxDeckPlanner.Plan("# Arch\n\nProse.\n<!-- notes: Explain the layers -->\n\n```mermaid\nflowchart TD\n A --> B\n```", ContentType.Markdown, "deck");
        Assert.Equal("Explain the layers", plan.Slides.Single().Notes);
    }

    [Property(MaxTest = 300)]
    public bool Fuzz_NeverThrows(string? text)
    {
        var notes = SlideNotesExtractor.Extract(text);
        var stripped = SlideNotesExtractor.Strip(text);
        return (notes == null || notes.Length <= SlideNotesExtractor.MaxNotesLength) && stripped != null;
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_WrappedText_NeverThrows(string? a, string? b)
    {
        var text = a + "<!-- notes:" + b + "-->" + a;
        var notes = SlideNotesExtractor.Extract(text);
        return notes == null || notes.Length <= SlideNotesExtractor.MaxNotesLength;
    }
}
