using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.6 PowerPoint planning: one slide per diagram, titles, speaker notes, alt text.</summary>
public sealed class PptxDeckPlannerTests
{
    private const string Doc = "---\ntitle: Architecture\n---\n# Overview\n\nIntro prose.\n\n## Login flow\n\nThe **user** signs in via [SSO](https://sso.example).\n\n```mermaid\ngraph TD\n  A-->B\n```\n\n## Data\n\n```mermaid\nerDiagram\n  A ||--o{ B : has\n```\n";

    [Fact]
    public void OneSlidePerDiagram_WithHeadingTitles()
    {
        var plan = PptxDeckPlanner.Plan(Doc, ContentType.Markdown, "file-stem");
        Assert.Equal("Architecture", plan.Title);
        Assert.Equal(new[] { "Login flow", "Data" }, plan.Slides.Select(s => s.Title));
        Assert.Equal(new[] { 0, 1 }, plan.Slides.Select(s => s.Index));
        Assert.Equal("graph TD\n  A-->B", plan.Slides[0].MermaidCode);
        Assert.StartsWith("erDiagram", plan.Slides[1].MermaidCode);
        Assert.False(plan.IsEmpty);
    }

    [Fact]
    public void DeckTitle_FallsBackToStem_ThenPresentation()
    {
        Assert.Equal("my-notes", PptxDeckPlanner.Plan("```mermaid\ngraph TD\nA\n```", ContentType.Markdown, "my-notes").Title);
        Assert.Equal("Presentation", PptxDeckPlanner.Plan("```mermaid\ngraph TD\nA\n```", ContentType.Markdown, " ").Title);
    }

    [Fact]
    public void NoDiagrams_EmptyPlan()
    {
        Assert.True(PptxDeckPlanner.Plan("# Just prose\n\nText", ContentType.Markdown, "x").IsEmpty);
        Assert.True(PptxDeckPlanner.Plan(null, ContentType.Markdown, "x").IsEmpty);
        Assert.True(PptxDeckPlanner.Plan("```mermaid\n   \n```", ContentType.Markdown, "x").IsEmpty);
    }

    [Fact]
    public void ConsecutiveDiagrams_EachGetTheirOwnSlide()
    {
        var plan = PptxDeckPlanner.Plan("```mermaid\ngraph TD\nA\n```\n```mermaid\ngraph TD\nB\n```", ContentType.Markdown, "x");
        Assert.Equal(new[] { "Diagram 1", "Diagram 2" }, plan.Slides.Select(s => s.Title));
        Assert.Equal(new[] { 0, 1 }, plan.Slides.Select(s => s.SourceSlideIndex));
    }

    [Fact]
    public void SourceSlideWithTwoDiagrams_YieldsNumberedSlides()
    {
        // Diagrams mode gives one diagram per slide; a pre-split slide with two diagrams (e.g. from
        // separators) still yields one output slide per diagram
        var slide = new Slide(0, "## Pair\n\nBoth views.\n\n```mermaid\ngraph TD\nA\n```\n\n```mermaid\ngraph TD\nB\n```", 1, 12, "Pair") { DiagramCount = 2 };
        var plan = PptxDeckPlanner.Plan(new SlideDeck(null, SlideSplitMode.Separators, new[] { slide }), isMermaidFile: false, "x");
        Assert.Equal(new[] { "Pair (1/2)", "Pair (2/2)" }, plan.Slides.Select(s => s.Title));
        Assert.Equal(new[] { "graph TD\nA", "graph TD\nB" }, plan.Slides.Select(s => s.MermaidCode));
        Assert.All(plan.Slides, s => Assert.Equal("Both views.", s.Notes));
        Assert.Equal("x", plan.Title);
    }

    [Fact]
    public void Titles_AccTitleWhenNoHeading_ElseDiagramN()
    {
        var plan = PptxDeckPlanner.Plan("Intro\n\n```mermaid\ngraph TD\n  accTitle: Checkout path\n  A-->B\n```\n\n```mermaid\ngraph TD\nC\n```", ContentType.Markdown, "x");
        Assert.Equal("Checkout path", plan.Slides[0].Title);
        Assert.Equal("Diagram 2", plan.Slides[1].Title);
    }

    [Fact]
    public void Notes_StripMarkdownAndFences_AndSkipTheTitleHeading()
    {
        var plan = PptxDeckPlanner.Plan(Doc, ContentType.Markdown, "x");
        Assert.Equal("The user signs in via SSO.", plan.Slides[0].Notes);
        Assert.Null(plan.Slides[1].Notes);
    }

    [Fact]
    public void ExtractNotes_InlineMarkdown()
    {
        var notes = PptxDeckPlanner.ExtractNotes(
            "# Title\n\n> Quote with *em* and __strong__ and ~~gone~~\n\n- item `code_here`\n1. ![logo](x.png) <b>bold</b>\n\n### Sub heading\n\n---\n\n[ref]: https://x\n\nA \\*literal\\* star");
        Assert.Equal("Quote with em and strong and gone\n\n• item code_here\n• logo bold\n\nSub heading\n\nA *literal* star", notes);
    }

    [Fact]
    public void ExtractNotes_RemovesFencesOfAnyLanguage()
    {
        Assert.Equal("Before\n\nAfter", PptxDeckPlanner.ExtractNotes("Before\n\n```js\nvar x;\n```\n\nAfter"));
        Assert.Equal(string.Empty, PptxDeckPlanner.ExtractNotes("```mermaid\ngraph TD\n```"));
    }

    [Fact]
    public void Notes_AreCappedAt2000Characters()
    {
        var prose = string.Join(" ", Enumerable.Repeat("word", 1000));
        var plan = PptxDeckPlanner.Plan($"## T\n\n{prose}\n\n```mermaid\ngraph TD\nA\n```", ContentType.Markdown, "x");
        var notes = plan.Slides.Single().Notes!;
        Assert.True(notes.Length <= PptxDeckPlanner.MaxNotesLength, notes.Length.ToString());
        Assert.EndsWith("…", notes);
        Assert.StartsWith("word word", notes);
    }

    [Fact]
    public void Notes_FallBackToAccDescr_AndAltTextUsesIt()
    {
        var plan = PptxDeckPlanner.Plan("## T\n\n```mermaid\nflowchart LR\n  accDescr: Shows the login steps\n  A-->B\n```", ContentType.Markdown, "x");
        Assert.Equal("Shows the login steps", plan.Slides[0].Notes);
        Assert.Equal("Shows the login steps", plan.Slides[0].AltText);
    }

    [Fact]
    public void AccDescrBlock_IsJoinedFromItsLines()
    {
        Assert.Equal("Line one\nLine two", PptxDeckPlanner.FindAccDescr("graph TD\naccDescr {\n  Line one\n  Line two\n}\nA-->B"));
        Assert.Equal("Inline", PptxDeckPlanner.FindAccDescr("graph TD\naccDescr { Inline }"));
        Assert.Null(PptxDeckPlanner.FindAccDescr("graph TD\nA-->B"));
    }

    [Fact]
    public void AltText_DefaultsToTitle()
    {
        var plan = PptxDeckPlanner.Plan("## Flow\n\n```mermaid\ngraph TD\nA\n```", ContentType.Markdown, "x");
        Assert.Equal("Diagram: Flow", plan.Slides[0].AltText);
        var titled = PptxDeckPlanner.Plan("## Flow\n\n```mermaid\ngraph TD\naccTitle: Named\nA\n```", ContentType.Markdown, "x");
        Assert.Equal("Named", titled.Slides[0].AltText);
    }

    [Fact]
    public void MermaidFile_OneSlide_TitleFromAccTitleFrontMatterOrStem()
    {
        var stem = PptxDeckPlanner.Plan("graph TD\n  A-->B", ContentType.Mermaid, "flow");
        Assert.Equal("flow", stem.Title);
        Assert.Equal("flow", stem.Slides.Single().Title);
        Assert.Equal("graph TD\n  A-->B", stem.Slides.Single().MermaidCode);
        Assert.Null(stem.Slides.Single().Notes);

        var front = PptxDeckPlanner.Plan("---\ntitle: Pipeline\n---\ngraph TD\n  A-->B", ContentType.Mermaid, "flow");
        Assert.Equal("Pipeline", front.Slides.Single().Title);
        Assert.Contains("title: Pipeline", front.Slides.Single().MermaidCode);

        var acc = PptxDeckPlanner.Plan("graph TD\n  accTitle: Acc\n  A-->B", ContentType.Mermaid, "flow");
        Assert.Equal("Acc", acc.Slides.Single().Title);
    }

    [Fact]
    public void ToDeckContent_MapsPngsBySlideIndex_AndFallsBackWhenMissing()
    {
        var plan = PptxDeckPlanner.Plan(Doc, ContentType.Markdown, "x");
        var png = PptxDeckBuilderServiceTests.FakePng(640, 480);
        var content = PptxDeckPlanner.ToDeckContent(plan, new Dictionary<int, byte[]> { [1] = png }, subtitle: "Sub", author: "Me");

        Assert.Equal("Architecture", content.Title);
        Assert.Equal("Sub", content.Subtitle);
        Assert.Equal("Me", content.Author);
        Assert.Null(content.Slides[0].Png);
        Assert.Equal(PptxDeckBuilderService.DefaultFallbackText, content.Slides[0].FallbackText);
        Assert.Same(png, content.Slides[1].Png);
        Assert.Equal((640, 480), (content.Slides[1].PixelWidth, content.Slides[1].PixelHeight));
        Assert.Null(content.Slides[1].FallbackText);
        Assert.Equal(plan.Slides[0].Notes, content.Slides[0].Notes);
    }
}
