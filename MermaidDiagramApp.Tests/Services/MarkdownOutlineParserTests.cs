using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Heading extraction for the outline sidebar: ATX headings, fenced code blocks, inline
/// Markdown cleanup, GitHub-style slugs and line numbers.
/// </summary>
public class MarkdownOutlineParserTests
{
    [Fact]
    public void Parse_AtxHeadings_ReturnsLevelsOneToSix()
    {
        var headings = MarkdownOutlineParser.Parse(
            "# One\n## Two\n### Three\n#### Four\n##### Five\n###### Six");

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, headings.Select(h => h.Level));
        Assert.Equal(new[] { "One", "Two", "Three", "Four", "Five", "Six" }, headings.Select(h => h.Title));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, headings.Select(h => h.LineNumber));
    }

    [Fact]
    public void Parse_SevenHashes_IsNotAHeading()
    {
        Assert.Empty(MarkdownOutlineParser.Parse("####### Seven"));
    }

    [Fact]
    public void Parse_RequiresSpaceOrEndOfLineAfterHashes()
    {
        var headings = MarkdownOutlineParser.Parse("#NoSpace\n#5 bolts\n# Yes\n##\ttab");

        Assert.Equal(new[] { "Yes", "tab" }, headings.Select(h => h.Title));
        Assert.Equal(new[] { 3, 4 }, headings.Select(h => h.LineNumber));
    }

    [Fact]
    public void Parse_EmptyHeadings_AreSkipped()
    {
        var headings = MarkdownOutlineParser.Parse("#\n## ##\n# Real");

        var heading = Assert.Single(headings);
        Assert.Equal("Real", heading.Title);
        Assert.Equal(3, heading.LineNumber);
    }

    [Theory]
    [InlineData("## Title ##", "Title")]
    [InlineData("### Title ###   ", "Title")]
    [InlineData("# Title#", "Title#")]
    [InlineData("# C\\#", "C#")]
    [InlineData("#   Padded   ", "Padded")]
    public void Parse_RemovesClosingSequenceAndTrims(string markdown, string expectedTitle)
    {
        Assert.Equal(expectedTitle, Assert.Single(MarkdownOutlineParser.Parse(markdown)).Title);
    }

    [Fact]
    public void Parse_AllowsUpToThreeSpacesOfIndentation()
    {
        var headings = MarkdownOutlineParser.Parse("   # Three spaces\n    # Four spaces\n\t# Tab\nText # not heading\n\\# Escaped");

        var heading = Assert.Single(headings);
        Assert.Equal("Three spaces", heading.Title);
    }

    [Fact]
    public void Parse_IgnoresHeadingsInBacktickFence()
    {
        var headings = MarkdownOutlineParser.Parse("# Before\n```\n# Inside\n```\n# After");

        Assert.Equal(new[] { "Before", "After" }, headings.Select(h => h.Title));
        Assert.Equal(new[] { 1, 5 }, headings.Select(h => h.LineNumber));
    }

    [Fact]
    public void Parse_IgnoresHeadingsInTildeFence()
    {
        var headings = MarkdownOutlineParser.Parse("~~~\n# Inside\n~~~\n# After");

        var heading = Assert.Single(headings);
        Assert.Equal("After", heading.Title);
        Assert.Equal(4, heading.LineNumber);
    }

    [Fact]
    public void Parse_FenceWithInfoString_IsIgnored()
    {
        var headings = MarkdownOutlineParser.Parse("```mermaid\ngraph TD\n# not a heading\n```\n## Next");

        var heading = Assert.Single(headings);
        Assert.Equal("Next", heading.Title);
        Assert.Equal(5, heading.LineNumber);
    }

    [Fact]
    public void Parse_LongerOpeningFence_IsOnlyClosedByAtLeastAsLongFence()
    {
        var headings = MarkdownOutlineParser.Parse(
            "````\n```\n# Inside\n```\n# Still inside\n````\n# After");

        var heading = Assert.Single(headings);
        Assert.Equal("After", heading.Title);
        Assert.Equal(7, heading.LineNumber);
    }

    [Fact]
    public void Parse_FenceIsOnlyClosedBySameCharacter()
    {
        var headings = MarkdownOutlineParser.Parse("```\n~~~\n# Inside\n```\n# After");

        Assert.Equal("After", Assert.Single(headings).Title);
    }

    [Fact]
    public void Parse_ClosingFenceWithTrailingText_DoesNotClose()
    {
        var headings = MarkdownOutlineParser.Parse("```\n``` not closing\n# Inside\n```\n# After");

        var heading = Assert.Single(headings);
        Assert.Equal("After", heading.Title);
        Assert.Equal(5, heading.LineNumber);
    }

    [Fact]
    public void Parse_IndentedClosingFence_Closes()
    {
        var headings = MarkdownOutlineParser.Parse("```\n# x\n   ```\n# After");

        Assert.Equal("After", Assert.Single(headings).Title);
    }

    [Fact]
    public void Parse_UnclosedFence_RunsToEndOfDocument()
    {
        var headings = MarkdownOutlineParser.Parse("# Top\n```\n# Never");

        Assert.Equal("Top", Assert.Single(headings).Title);
    }

    [Fact]
    public void Parse_InlineCodeWithTripleBackticks_IsNotAFence()
    {
        var headings = MarkdownOutlineParser.Parse("```js```\n# Heading");

        var heading = Assert.Single(headings);
        Assert.Equal("Heading", heading.Title);
        Assert.Equal(2, heading.LineNumber);
    }

    [Theory]
    [InlineData("# **Bold** and _italic_ and *em*", "Bold and italic and em")]
    [InlineData("# ***Both***", "Both")]
    [InlineData("# __Strong__", "Strong")]
    [InlineData("# ~~Old~~ New", "Old New")]
    [InlineData("# Using `code` spans", "Using code spans")]
    [InlineData("# `__init__` method", "__init__ method")]
    [InlineData("# ``a ` b``", "a ` b")]
    [InlineData("# See [the docs](https://example.com) now", "See the docs now")]
    [InlineData("# See [the docs][docs]", "See the docs")]
    [InlineData("# [`Api`](https://example.com) reference", "Api reference")]
    [InlineData("# \\[not a link\\](x)", "[not a link](x)")]
    [InlineData("# ![logo](logo.png) Title", "logo Title")]
    [InlineData("# Hello <em>world</em>", "Hello world")]
    [InlineData("# snake_case_name stays", "snake_case_name stays")]
    [InlineData("# 2 * 3 * 4", "2 * 3 * 4")]
    [InlineData("# Literal \\*stars\\*", "Literal *stars*")]
    [InlineData("# Multiple    spaces", "Multiple spaces")]
    public void Parse_StripsInlineMarkdownFromTitle(string markdown, string expectedTitle)
    {
        Assert.Equal(expectedTitle, Assert.Single(MarkdownOutlineParser.Parse(markdown)).Title);
    }

    [Theory]
    [InlineData("Hello World", "hello-world")]
    [InlineData("API Reference (v2)", "api-reference-v2")]
    [InlineData("What's new?", "whats-new")]
    [InlineData("C# Tips", "c-tips")]
    [InlineData("snake_case_name", "snake_case_name")]
    [InlineData("Hello -- World", "hello----world")]
    [InlineData("Ünïcödé Heading", "ünïcödé-heading")]
    [InlineData("1. Getting Started", "1-getting-started")]
    public void CreateSlug_MatchesGitHubAnchors(string title, string expectedSlug)
    {
        Assert.Equal(expectedSlug, MarkdownOutlineParser.CreateSlug(title));
    }

    [Fact]
    public void Parse_SlugIsBuiltFromCleanedTitle()
    {
        var heading = Assert.Single(MarkdownOutlineParser.Parse("## **Install** the `cli` [tool](https://x.y)"));

        Assert.Equal("Install the cli tool", heading.Title);
        Assert.Equal("install-the-cli-tool", heading.Slug);
    }

    [Fact]
    public void Parse_DuplicateHeadings_GetNumberedSlugs()
    {
        var headings = MarkdownOutlineParser.Parse("# Intro\n## Intro\n### Intro\n# **Intro**");

        Assert.Equal(new[] { "intro", "intro-1", "intro-2", "intro-3" }, headings.Select(h => h.Slug));
    }

    [Fact]
    public void Parse_DuplicateSlugs_SkipSuffixesTakenByOtherHeadings()
    {
        Assert.Equal(
            new[] { "foo", "foo-1", "foo-1-1" },
            MarkdownOutlineParser.Parse("# Foo\n# Foo\n# Foo 1").Select(h => h.Slug));

        Assert.Equal(
            new[] { "foo-1", "foo", "foo-2" },
            MarkdownOutlineParser.Parse("# Foo 1\n# Foo\n# Foo").Select(h => h.Slug));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Just text\nmore text")]
    [InlineData("graph TD\n    A-->B")]
    [InlineData("```\n# only inside a fence\n```")]
    public void Parse_DocumentWithoutHeadings_ReturnsEmpty(string? markdown)
    {
        Assert.Empty(MarkdownOutlineParser.Parse(markdown));
    }

    [Fact]
    public void Parse_LineNumbers_AreOneBasedAcrossLineEndings()
    {
        var crlf = MarkdownOutlineParser.Parse("\r\n\r\n# A\r\ntext\r\n\r\n## B\r\n");
        Assert.Equal(new[] { 3, 6 }, crlf.Select(h => h.LineNumber));

        var cr = MarkdownOutlineParser.Parse("# A\r## B");
        Assert.Equal(new[] { 1, 2 }, cr.Select(h => h.LineNumber));
    }

    [Fact]
    public void Parse_ReturnsRecordsWithValueEquality()
    {
        var first = MarkdownOutlineParser.Parse("# Title\n## Sub");
        var second = MarkdownOutlineParser.Parse("# Title\n## Sub");

        Assert.Equal(first, second);
        Assert.Equal(new OutlineHeading(2, "Sub", 2, "sub"), first[1]);
    }
}
