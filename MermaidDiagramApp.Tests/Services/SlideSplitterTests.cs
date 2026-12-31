using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for SlideSplitter (Presentation Mode / slide deck): front matter, separators outside
/// fences, setext underlines, the diagrams / headings / single fallbacks and caret-to-slide mapping.
/// </summary>
public sealed class SlideSplitterTests
{
    private static SlideDeck Split(string text, ContentType type = ContentType.Markdown, bool diagramsOnly = false) =>
        SlideSplitter.Split(text, type, diagramsOnly);

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    #region Separators

    [Fact]
    public void Separators_SplitAtDashLinesAfterBlankLines()
    {
        var deck = Split(Lines("# One", "", "---", "", "# Two", "text", "", "-----", "# Three"));

        Assert.Equal(SlideSplitMode.Separators, deck.Mode);
        Assert.Equal(3, deck.Count);
        Assert.Equal(new[] { "One", "Two", "Three" }, deck.Slides.Select(s => s.Title));
        Assert.Equal("# Two\ntext", deck.Slides[1].Markdown);
        Assert.Equal(new[] { 0, 1, 2 }, deck.Slides.Select(s => s.Index));
    }

    [Fact]
    public void Separators_LineNumbersReferToTheOriginalDocument()
    {
        var deck = Split(Lines("# One", "", "---", "", "# Two", "body"));

        Assert.Equal(1, deck.Slides[0].StartLine);
        Assert.Equal(1, deck.Slides[0].EndLine);
        Assert.Equal(5, deck.Slides[1].StartLine);
        Assert.Equal(6, deck.Slides[1].EndLine);
    }

    [Fact]
    public void Separator_AtBodyStart_IsASeparator_AndEmptySlidesAreDropped()
    {
        // Front matter, then a separator as the very first body line
        var deck = Split(Lines("---", "title: t", "---", "---", "# A", "", "---", "   ", "", "---", "", "# B"));

        Assert.Equal(SlideSplitMode.Separators, deck.Mode);
        Assert.Equal(new[] { "A", "B" }, deck.Slides.Select(s => s.Title));
    }

    [Fact]
    public void SetextUnderline_IsNotASeparator()
    {
        var deck = Split(Lines("Heading", "---", "", "text"));

        Assert.NotEqual(SlideSplitMode.Separators, deck.Mode);
        Assert.Single(deck.Slides);
    }

    [Theory]
    [InlineData("```")]
    [InlineData("~~~")]
    [InlineData("````")]
    public void DashesInsideFences_AreNotSeparators(string fence)
    {
        var deck = Split(Lines("# A", "", fence + "yaml", "", "---", "key: 1", fence, "", "more"));

        Assert.Equal(SlideSplitMode.Single, deck.Mode);
        Assert.Single(deck.Slides);
        Assert.Contains("---", deck.Slides[0].Markdown);
    }

    [Theory]
    [InlineData("***")]
    [InlineData("___")]
    [InlineData("- - -")]
    [InlineData("    ---")]
    public void OnlyDashLinesWithAtMostThreeSpacesSplit(string line)
    {
        var deck = Split(Lines("text", "", line, "", "more"));

        Assert.NotEqual(SlideSplitMode.Separators, deck.Mode);
    }

    [Fact]
    public void Separator_WithIndentAndTrailingSpaces_Splits()
    {
        var deck = Split(Lines("a", "", "   ---   ", "", "b"));

        Assert.Equal(SlideSplitMode.Separators, deck.Mode);
        Assert.Equal(2, deck.Count);
        Assert.Equal("Slide 1", deck.Slides[0].Title);
        Assert.Equal("Slide 2", deck.Slides[1].Title);
    }

    [Fact]
    public void CrLfLineEndings_AreHandled()
    {
        var deck = Split("# One\r\n\r\n---\r\n\r\n# Two\r\nbody\r\n");

        Assert.Equal(2, deck.Count);
        Assert.Equal("# Two\nbody", deck.Slides[1].Markdown);
        Assert.Equal(5, deck.Slides[1].StartLine);
    }

    #endregion

    #region Front matter

    [Fact]
    public void FrontMatter_IsRemoved_AndTitleBecomesDeckTitle()
    {
        var deck = Split(Lines("---", "title: \"My Talk\"", "author: me", "---", "# One", "", "---", "", "# Two"));

        Assert.Equal("My Talk", deck.Title);
        Assert.Equal(2, deck.Count);
        Assert.DoesNotContain("author", deck.Slides[0].Markdown);
        Assert.Equal(5, deck.Slides[0].StartLine);
    }

    [Fact]
    public void FrontMatter_MayCloseWithDots()
    {
        var deck = Split(Lines("---", "title: 'Dots'", "...", "body"));

        Assert.Equal("Dots", deck.Title);
        Assert.Single(deck.Slides);
        Assert.Equal("body", deck.Slides[0].Markdown);
        Assert.Equal(4, deck.Slides[0].StartLine);
    }

    [Fact]
    public void UnclosedFrontMatter_IsTreatedAsSeparatorAtBodyStart()
    {
        var deck = Split(Lines("---", "# A", "text"));

        Assert.Null(deck.Title);
        Assert.Single(deck.Slides);
        Assert.Equal("A", deck.Slides[0].Title);
    }

    #endregion

    #region Diagrams mode

    private const string DiagramDoc =
        "Intro paragraph\n" +             // 1  title slide
        "\n" +                            // 2
        "# Flow\n" +                      // 3  context of diagram 1
        "Explains the flow.\n" +          // 4
        "\n" +                            // 5
        "```mermaid\n" +                  // 6
        "graph TD\n" +                    // 7
        "A-->B\n" +                       // 8
        "```\n" +                         // 9
        "\n" +                            // 10
        "Trailing note.\n" +              // 11 stays on slide 2 (before the next context)
        "\n" +                            // 12
        "## Sequence\n" +                 // 13 context of diagram 2
        "~~~mermaid\n" +                  // 14
        "sequenceDiagram\n" +             // 15
        "A->>B: hi\n" +                   // 16
        "~~~\n" +                         // 17
        "\n" +                            // 18
        "Thanks!";                        // 19 final slide

    [Fact]
    public void Diagrams_OneSlidePerDiagram_WithTitleAndFinalSlides()
    {
        var deck = Split(DiagramDoc);

        Assert.Equal(SlideSplitMode.Diagrams, deck.Mode);
        Assert.Equal(4, deck.Count);
        Assert.Equal("Intro paragraph", deck.Slides[0].Markdown);
        Assert.Equal("Flow", deck.Slides[1].Title);
        Assert.Equal(3, deck.Slides[1].StartLine);
        Assert.Equal(11, deck.Slides[1].EndLine);
        Assert.Contains("Trailing note.", deck.Slides[1].Markdown);
        Assert.Equal("Sequence", deck.Slides[2].Title);
        Assert.Equal(13, deck.Slides[2].StartLine);
        Assert.Equal(17, deck.Slides[2].EndLine);
        Assert.Equal("Thanks!", deck.Slides[3].Markdown);
        Assert.Equal(new[] { 0, 1, 1, 0 }, deck.Slides.Select(s => s.DiagramCount));
    }

    [Fact]
    public void Diagrams_ContextNeverReachesBackPastThePreviousDiagram()
    {
        var deck = Split(Lines(
            "# Only heading",
            "```mermaid", "graph TD", "A-->B", "```",
            "```mermaid", "graph LR", "C-->D", "```"));

        Assert.Equal(2, deck.Count);
        Assert.Equal(1, deck.Slides[0].StartLine);
        Assert.Equal(6, deck.Slides[1].StartLine);
        Assert.Equal("Slide 2", deck.Slides[1].Title);
        Assert.DoesNotContain("Only heading", deck.Slides[1].Markdown);
    }

    [Fact]
    public void Diagrams_WithoutHeading_UseTheParagraphDirectlyAbove()
    {
        var deck = Split(Lines("First para", "", "Second para", "line two", "", "```mermaid", "graph TD", "```"));

        Assert.Equal(2, deck.Count);
        Assert.Equal("First para", deck.Slides[0].Markdown);
        Assert.StartsWith("Second para\nline two", deck.Slides[1].Markdown);
    }

    [Fact]
    public void Diagrams_HeadingInsideACodeFenceIsNotContext()
    {
        var deck = Split(Lines("# Real", "```bash", "# comment", "```", "```mermaid", "graph TD", "```"));

        Assert.Single(deck.Slides);
        Assert.Equal("Real", deck.Slides[0].Title);
    }

    [Fact]
    public void DiagramsOnly_ForcesDiagramSlidesWithoutTitleOrFinalSlides()
    {
        var deck = Split(DiagramDoc, diagramsOnly: true);

        Assert.Equal(SlideSplitMode.Diagrams, deck.Mode);
        Assert.Equal(2, deck.Count);
        Assert.Equal(9, deck.Slides[0].EndLine);
        Assert.DoesNotContain("Trailing note.", deck.Slides[0].Markdown);
        Assert.All(deck.Slides, s => Assert.Equal(1, s.DiagramCount));
    }

    [Fact]
    public void DiagramsOnly_IgnoresSeparators()
    {
        var deck = Split(Lines("# A", "", "---", "", "# B", "```mermaid", "graph TD", "```"), diagramsOnly: true);

        Assert.Equal(SlideSplitMode.Diagrams, deck.Mode);
        Assert.Single(deck.Slides);
        Assert.Equal("B", deck.Slides[0].Title);
    }

    [Fact]
    public void DiagramsOnly_WithoutDiagrams_IsEmpty()
    {
        var deck = Split("# Just text", diagramsOnly: true);

        Assert.True(deck.IsEmpty);
    }

    #endregion

    #region Headings and single

    [Fact]
    public void Headings_SplitBeforeEachH1AndH2()
    {
        var deck = Split(Lines("Preface", "", "# One", "text", "### Sub", "more", "## Two", "end"));

        Assert.Equal(SlideSplitMode.Headings, deck.Mode);
        Assert.Equal(3, deck.Count);
        Assert.Equal("Preface", deck.Slides[0].Markdown);
        Assert.Equal("One", deck.Slides[1].Title);
        Assert.Contains("### Sub", deck.Slides[1].Markdown);
        Assert.Equal("Two", deck.Slides[2].Title);
    }

    [Fact]
    public void Headings_NeedAtLeastTwo()
    {
        var deck = Split(Lines("# One", "text", "### Three"));

        Assert.Equal(SlideSplitMode.Single, deck.Mode);
        Assert.Single(deck.Slides);
        Assert.Equal("One", deck.Slides[0].Title);
    }

    [Fact]
    public void Title_StripsClosingHashes_AndIgnoresHashWithoutSpace()
    {
        Assert.Equal("Closed", Split("## Closed ##").Slides[0].Title);
        Assert.Equal("Slide 1", Split("#hashtag only").Slides[0].Title);
    }

    [Fact]
    public void EmptyOrWhitespaceDocument_HasNoSlides()
    {
        Assert.True(Split("").IsEmpty);
        Assert.True(Split("  \n\n ").IsEmpty);
        Assert.True(Split(null!).IsEmpty);
    }

    [Fact]
    public void MermaidFile_IsOneFencedSlide()
    {
        var deck = Split("graph TD\n  A-->B\n", ContentType.Mermaid);

        Assert.Equal(SlideSplitMode.Single, deck.Mode);
        var slide = Assert.Single(deck.Slides);
        Assert.Equal("```mermaid\ngraph TD\n  A-->B\n```", slide.Markdown);
        Assert.Equal(1, slide.StartLine);
        Assert.Equal(1, slide.DiagramCount);
    }

    [Fact]
    public void MermaidFile_WithBacktickRun_UsesALongerFence()
    {
        var deck = Split("graph TD\n```\nA", ContentType.Mermaid);

        Assert.StartsWith("````mermaid\n", deck.Slides[0].Markdown);
        Assert.EndsWith("\n````", deck.Slides[0].Markdown);
    }

    [Fact]
    public void MermaidFile_WithSeparatorsOrFrontMatter_StaysOneSlide()
    {
        var deck = Split("---\ntitle: Flow\n---\ngraph TD\n\n---\n\nA-->B", ContentType.Mermaid);

        Assert.Single(deck.Slides);
        Assert.Equal("Flow", deck.Title);
        Assert.Contains("title: Flow", deck.Slides[0].Markdown);
    }

    #endregion

    #region Caret to slide

    [Fact]
    public void FindSlideForLine_MapsLinesGapsAndSeparators()
    {
        // 1 # One | 2 blank | 3 --- | 4 blank | 5 # Two | 6 body | 7 blank | 8 --- | 9 # Three
        var deck = Split(Lines("# One", "", "---", "", "# Two", "body", "", "---", "# Three"));

        Assert.Equal(0, SlideSplitter.FindSlideForLine(deck, 1));
        Assert.Equal(1, SlideSplitter.FindSlideForLine(deck, 2));
        Assert.Equal(1, SlideSplitter.FindSlideForLine(deck, 3));
        Assert.Equal(1, SlideSplitter.FindSlideForLine(deck, 6));
        Assert.Equal(2, SlideSplitter.FindSlideForLine(deck, 8));
        Assert.Equal(2, SlideSplitter.FindSlideForLine(deck, 9));
        Assert.Equal(2, SlideSplitter.FindSlideForLine(deck, 500));
        Assert.Equal(0, SlideSplitter.FindSlideForLine(deck, 0));
    }

    [Fact]
    public void FindSlideForLine_FrontMatterMapsToFirstSlide_EmptyDeckIsMinusOne()
    {
        var deck = Split(Lines("---", "title: x", "---", "# A"));

        Assert.Equal(0, SlideSplitter.FindSlideForLine(deck, 2));
        Assert.Equal(-1, SlideSplitter.FindSlideForLine(Split(""), 1));
    }

    #endregion
}
