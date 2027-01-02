using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §3.1 wiki links: forms, masking (fences, code spans, escapes) and the per-file cap.</summary>
public class WikiLinkParserTests
{
    [Fact]
    public void Parse_BareName()
    {
        var link = Assert.Single(WikiLinkParser.Parse("See [[payments]] for details."));
        Assert.Equal(1, link.Line);
        Assert.Equal(5, link.Column);
        Assert.Equal(12, link.Length);
        Assert.Equal("payments", link.Target);
        Assert.Null(link.Anchor);
        Assert.Null(link.Label);
        Assert.Equal("payments", link.RawTarget);
    }

    [Fact]
    public void Parse_PathAndAnchor()
    {
        var link = Assert.Single(WikiLinkParser.Parse("x\n[[arch/payments#checkout-flow]]"));
        Assert.Equal(2, link.Line);
        Assert.Equal("arch/payments", link.Target);
        Assert.Equal("checkout-flow", link.Anchor);
        Assert.Equal("arch/payments#checkout-flow", link.RawTarget);
    }

    [Fact]
    public void Parse_Label()
    {
        var link = Assert.Single(WikiLinkParser.Parse("[[payments#checkout-flow|Checkout]]"));
        Assert.Equal("payments", link.Target);
        Assert.Equal("checkout-flow", link.Anchor);
        Assert.Equal("Checkout", link.Label);
    }

    [Fact]
    public void Parse_SameFileAnchor()
    {
        var link = Assert.Single(WikiLinkParser.Parse("[[#checkout-flow]]"));
        Assert.Equal(string.Empty, link.Target);
        Assert.Equal("checkout-flow", link.Anchor);
    }

    [Fact]
    public void Parse_BackslashesBecomeSlashes()
    {
        Assert.Equal("arch/payments", Assert.Single(WikiLinkParser.Parse("[[arch\\payments]]")).Target);
    }

    [Fact]
    public void Parse_SeveralOnOneLine()
    {
        var links = WikiLinkParser.Parse("[[a]] and [[b|B]] and [[c#d]]");
        Assert.Equal(new[] { "a", "b", "c" }, links.Select(l => l.Target));
        Assert.Equal(new[] { 1, 11, 23 }, links.Select(l => l.Column));
    }

    [Theory]
    [InlineData("```\n[[inside]]\n```")]
    [InlineData("~~~mermaid\n%% [[inside]]\n~~~")]
    [InlineData("Use `[[inside]]` literally")]
    [InlineData("Use ``a [[inside]] b`` literally")]
    [InlineData("Escaped \\[[inside]]")]
    [InlineData("[[]]")]
    [InlineData("[[ | label]]")]
    [InlineData("[[  ]]")]
    public void Parse_IgnoresMaskedOrEmpty(string text)
    {
        Assert.Empty(WikiLinkParser.Parse(text));
    }

    [Fact]
    public void Parse_DoubleEscapeIsAlink()
    {
        Assert.Single(WikiLinkParser.Parse("\\\\[[real]]"));
    }

    [Fact]
    public void Parse_AfterAFenceClosesAgain()
    {
        var links = WikiLinkParser.Parse("```\n[[no]]\n```\n[[yes]]");
        Assert.Equal("yes", Assert.Single(links).Target);
        Assert.Equal(4, links[0].Line);
    }

    [Fact]
    public void Parse_IsCapped()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 6_000; i++) sb.Append("[[p").Append(i).Append("]]\n");
        Assert.Equal(WikiLinkParser.MaxLinksPerFile, WikiLinkParser.Parse(sb.ToString()).Count);
        Assert.Equal(10, WikiLinkParser.Parse(sb.ToString(), maxLinks: 10).Count);
    }

    [Fact]
    public void Parse_NullAndEmpty()
    {
        Assert.Empty(WikiLinkParser.Parse(null));
        Assert.Empty(WikiLinkParser.Parse(string.Empty));
        Assert.Empty(WikiLinkParser.Parse("no links"));
    }

    [Fact]
    public void Parse_OverlongTargetIsRejected()
    {
        Assert.Empty(WikiLinkParser.Parse("[[" + new string('a', WikiLinkParser.MaxTargetLength + 1) + "]]"));
    }

    [Fact]
    public void TrySplit_Parts()
    {
        Assert.True(WikiLinkParser.TrySplit(" a/b # c | L ", out var t, out var a, out var l));
        Assert.Equal("a/b", t);
        Assert.Equal("c", a);
        Assert.Equal("L", l);
        Assert.False(WikiLinkParser.TrySplit("#", out _, out _, out _));
        Assert.False(WikiLinkParser.TrySplit(null, out _, out _, out _));
    }

    [Fact]
    public void ToCrossFileLinks_MapsToWikiSyntax()
    {
        var links = WikiLinkParser.ToCrossFileLinks("docs\\checkout.md", WikiLinkParser.Parse("x [[payments#flow|Pay]]"));
        var link = Assert.Single(links);
        Assert.Equal("docs/checkout.md", link.SourceRelativePath);
        Assert.Equal(CrossFileLinkSyntax.WikiLink, link.Syntax);
        Assert.True(link.IsWikiLink);
        Assert.Equal("Pay", link.Label);
        Assert.Equal("payments#flow", link.RawTarget);
        Assert.Equal(5, link.Column); // the target starts after "[["
        Assert.Equal(1, link.Line);
    }
}
