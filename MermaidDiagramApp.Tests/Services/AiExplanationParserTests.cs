using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiExplanationParserTests
{
    private const string Full = "## Overview\nThe diagram shows a login.\nIt has two steps.\n\n## Key components\n- **Client** — starts the flow\n- **Server** — checks the password\n\n## Flow & relationships\n1. Client sends credentials\n2. Server replies\n\n## Notes\nNo refresh tokens.";

    [Fact]
    public void AllSections_AreParsed()
    {
        var e = AiExplanationParser.Parse(Full);
        Assert.Equal("The diagram shows a login. It has two steps.", e.Overview);
        Assert.Equal(new[] { "**Client** — starts the flow", "**Server** — checks the password" }, e.Components);
        Assert.Equal(new[] { "Client sends credentials", "Server replies" }, e.Relationships);
        Assert.Equal("No refresh tokens.", e.Notes);
        Assert.Equal(Full, e.RawMarkdown);
    }

    [Fact]
    public void Headings_AreCaseInsensitive_AnyLevel()
    {
        var e = AiExplanationParser.Parse("# OVERVIEW\nText\n### components\n* A\n#### RELATIONSHIPS:\n- A to B");
        Assert.Equal("Text", e.Overview);
        Assert.Equal(new[] { "A" }, e.Components);
        Assert.Equal(new[] { "A to B" }, e.Relationships);
    }

    [Fact]
    public void FlowHeading_Alone_MapsToRelationships()
    {
        Assert.Equal(new[] { "x" }, AiExplanationParser.Parse("## Flow\n- x").Relationships);
    }

    [Fact]
    public void NoHeadings_OverviewIsWholeText()
    {
        var e = AiExplanationParser.Parse("Just a paragraph.\n- with a bullet");
        Assert.Equal("Just a paragraph.\n- with a bullet", e.Overview);
        Assert.Empty(e.Components);
        Assert.Empty(e.Relationships);
        Assert.Null(e.Notes);
    }

    [Fact]
    public void OnlyUnknownHeadings_OverviewIsWholeText()
    {
        var e = AiExplanationParser.Parse("## Intro\nHello");
        Assert.Equal("## Intro\nHello", e.Overview);
    }

    [Fact]
    public void Empty_IsEmpty()
    {
        var e = AiExplanationParser.Parse(null);
        Assert.Equal("", e.Overview);
        Assert.Equal("", e.RawMarkdown);
        Assert.Empty(e.Components);
    }

    [Fact]
    public void BulletStyles_DashStarNumbered()
    {
        Assert.Equal(new[] { "a", "b", "c", "d" }, AiExplanationParser.Parse("## Components\n- a\n* b\n1. c\n2) d").Components);
    }

    [Fact]
    public void ContinuationLines_JoinPreviousBullet()
    {
        Assert.Equal(new[] { "first line continued", "second" }, AiExplanationParser.Parse("## Components\n- first line\n  continued\n- second").Components);
    }

    [Fact]
    public void SectionWithoutBullets_UsesLines()
    {
        Assert.Equal(new[] { "A then B", "B then C" }, AiExplanationParser.Parse("## Flow & relationships\nA then B\nB then C").Relationships);
    }

    [Fact]
    public void MissingNotes_IsNull_PreambleBecomesOverviewWhenNoOverview()
    {
        var e = AiExplanationParser.Parse("Intro text.\n## Key components\n- A");
        Assert.Null(e.Notes);
        Assert.Equal("Intro text.", e.Overview);
    }

    [Fact]
    public void CrLf_ThinkBlock_AndWrappingFence_AreCleaned()
    {
        var e = AiExplanationParser.Parse("<think>hmm</think>```markdown\r\n## Overview\r\nShort.\r\n```");
        Assert.Equal("Short.", e.Overview);
        Assert.Equal("## Overview\nShort.", e.RawMarkdown);
    }

    [Fact]
    public void Paragraphs_InOverview_AreKeptSeparate()
    {
        Assert.Equal("One.\n\nTwo.", AiExplanationParser.Parse("## Overview\nOne.\n\nTwo.").Overview);
    }

    [Fact]
    public void Items_AreCapped()
    {
        var text = "## Components\n" + string.Join("\n", Enumerable.Range(0, 80).Select(i => "- item " + i + " " + new string('x', 600)));
        var e = AiExplanationParser.Parse(text);
        Assert.Equal(AiExplanationParser.MaxItems, e.Components.Count);
        Assert.All(e.Components, c => Assert.True(c.Length <= AiExplanationParser.MaxItemChars));
    }
}
