using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="SubDiagramNavigationService.ParseLinks"/>: every click form, <c>%% @link</c>, the front
/// matter <c>subdiagrams:</c> map (three YAML forms), precedence, id / target filtering, Markdown
/// fences vs <c>.mmd</c>, CRLF and the per-diagram cap; plus <see cref="SubDiagramNavigationService.ParseParentPointer"/>.
/// </summary>
public class SubDiagramLinkParserTests
{
    private static readonly SubDiagramNavigationService Service = new(new CrossFileLinkResolverService(_ => true, _ => null));

    private static IReadOnlyList<SubDiagramLink> Parse(string text, bool isMarkdown = false) => Service.ParseLinks(text, isMarkdown);

    private static SubDiagramLink Single(string text, bool isMarkdown = false)
    {
        var links = Parse(text, isMarkdown);
        return Assert.Single(links);
    }

    private const string Flow = "flowchart LR\n  A[Alpha] --> B[Beta]\n";

    #region click forms

    [Theory]
    [InlineData("click A \"child.mmd\"", "child.mmd", SubDiagramLinkSource.ClickDirective)]
    [InlineData("click A href \"child.mmd\"", "child.mmd", SubDiagramLinkSource.ClickHrefDirective)]
    [InlineData("click A href child.mmd", "child.mmd", SubDiagramLinkSource.ClickHrefDirective)]
    [InlineData("  click A   href   \"sub/child.mermaid\"  ", "sub/child.mermaid", SubDiagramLinkSource.ClickHrefDirective)]
    [InlineData("click A \"docs/x.md#diagram-2\"", "docs/x.md#diagram-2", SubDiagramLinkSource.ClickDirective)]
    [InlineData("click A href \"notes.markdown\"", "notes.markdown", SubDiagramLinkSource.ClickHrefDirective)]
    [InlineData("click A href \"CHILD.MMD\"", "CHILD.MMD", SubDiagramLinkSource.ClickHrefDirective)]
    [InlineData("click A href \"../up/child.mmd\"", "../up/child.mmd", SubDiagramLinkSource.ClickHrefDirective)]
    public void ClickForms_AreParsed(string clickLine, string target, SubDiagramLinkSource source)
    {
        var link = Single(Flow + clickLine + "\n");
        Assert.Equal("A", link.NodeId);
        Assert.Equal(target, link.Target);
        Assert.Equal(source, link.Source);
        Assert.Equal(0, link.DiagramIndex);
        Assert.Equal(3, link.Line);
    }

    [Theory]
    [InlineData("click A href \"child.mmd\" \"Open Child Flow\"", "Child Flow")]
    [InlineData("click A href \"child.mmd\" \"Child Flow\"", "Child Flow")]
    [InlineData("click A \"child.mmd\" \"open lower case\"", "lower case")]
    [InlineData("click A href child.mmd \"Open Unquoted\"", "Unquoted")]
    [InlineData("click A href \"child.mmd\" \"Say #quot;hi#quot;\"", "Say \"hi\"")]
    public void Tooltips_BecomeTitles_WithoutLeadingOpen(string clickLine, string title)
    {
        Assert.Equal(title, Single(Flow + clickLine + "\n").Title);
    }

    [Fact]
    public void NoTooltip_GivesNullTitle()
    {
        Assert.Null(Single(Flow + "click A href \"child.mmd\"\n").Title);
    }

    [Theory]
    [InlineData("_blank")]
    [InlineData("_self")]
    [InlineData("_parent")]
    [InlineData("_top")]
    public void TargetWindowSuffix_IsAccepted(string suffix)
    {
        var link = Single(Flow + "click A href \"child.mmd\" \"Tip\" " + suffix + "\n");
        Assert.Equal("child.mmd", link.Target);
        Assert.Equal("Tip", link.Title);
    }

    [Fact]
    public void TrailingComment_IsAccepted()
    {
        Assert.Equal("child.mmd", Single(Flow + "click A href \"child.mmd\" %% drill here\n").Target);
    }

    [Theory]
    [InlineData("click A call openChild(\"child.mmd\")")]
    [InlineData("click A callback \"Tooltip\"")]
    [InlineData("click A openChild")]
    [InlineData("click A call cb()")]
    public void CallbackForms_AreIgnored(string clickLine)
    {
        Assert.Empty(Parse(Flow + clickLine + "\n"));
    }

    [Theory]
    [InlineData("https://example.com/child.mmd")]
    [InlineData("http://example.com/x.md")]
    [InlineData("file:///c/x.mmd")]
    [InlineData("javascript:alert(1)//.mmd")]
    [InlineData("child.png")]
    [InlineData("child.txt")]
    [InlineData("child")]
    [InlineData("child.mmd.bak")]
    [InlineData("mailto:a@b.c")]
    public void NonDiagramTargets_AreDropped(string target)
    {
        Assert.Empty(Parse(Flow + "click A href \"" + target + "\"\n"));
    }

    [Fact]
    public void QueryOrFragment_AfterExtension_IsKept()
    {
        Assert.Equal("x.mmd?v=1", Single(Flow + "click A href \"x.mmd?v=1\"\n").Target);
    }

    #endregion

    #region ids

    [Fact]
    public void UnknownIds_AreDropped()
    {
        Assert.Empty(Parse(Flow + "click Zed href \"z.mmd\"\n%% @link Nope -> n.mmd\n"));
    }

    [Fact]
    public void ImplicitNodesAndSubgraphs_AreKnownIds()
    {
        var text = "flowchart TB\n  subgraph grp [Group]\n    X --> Y\n  end\n  click Y \"y.mmd\"\n  click grp \"g.mmd\"\n";
        var links = Parse(text);
        Assert.Equal(new[] { "Y", "grp" }, links.Select(l => l.NodeId));
    }

    [Fact]
    public void OverlongIds_AreDropped()
    {
        var id = new string('n', 201);
        var text = "flowchart LR\n  " + id + " --> B\n  click " + id + " \"x.mmd\"\n";
        Assert.Empty(Parse(text));
    }

    [Fact]
    public void ClassDiagram_UsesClassIds()
    {
        var text = "classDiagram\n  class Order\n  class Invoice\n  click Order href \"order.mmd\" \"Open Order model\"\n  click Ghost href \"g.mmd\"\n";
        var link = Single(text);
        Assert.Equal("Order", link.NodeId);
        Assert.Equal("Order model", link.Title);
    }

    [Fact]
    public void SequenceDiagram_UsesParticipantIds_ForLinkComments()
    {
        var text = "sequenceDiagram\n  participant Api\n  Api->>Db: q\n  %% @link Api -> api.mmd \"API\"\n  %% @link Ghost -> g.mmd\n";
        var link = Single(text);
        Assert.Equal("Api", link.NodeId);
        Assert.Equal(SubDiagramLinkSource.LinkComment, link.Source);
    }

    [Fact]
    public void UnknownDiagramType_HasNoLinks()
    {
        Assert.Empty(Parse("%% @link A -> a.mmd\nnotADiagram\n  A\n"));
    }

    #endregion

    #region %% @link

    [Theory]
    [InlineData("%% @link A -> apps/web.mmd \"Web App\"", "apps/web.mmd", "Web App")]
    [InlineData("%% @link A -> apps/web.mmd", "apps/web.mmd", null)]
    [InlineData("%%@link A->x.mmd", "x.mmd", null)]
    [InlineData("  %%  @link  A  ->  \"my file.mmd\"  \"Mine\"  ", "my file.mmd", "Mine")]
    [InlineData("%% @link A -> docs/a.md#diagram-3 \"Open Third\"", "docs/a.md#diagram-3", "Open Third")]
    public void LinkComments_AreParsed(string comment, string target, string? title)
    {
        var link = Single(Flow + comment + "\n");
        Assert.Equal("A", link.NodeId);
        Assert.Equal(target, link.Target);
        Assert.Equal(title, link.Title);
        Assert.Equal(SubDiagramLinkSource.LinkComment, link.Source);
        Assert.Equal(3, link.Line);
    }

    [Fact]
    public void LinkComment_BeforeHeader_Counts()
    {
        var link = Single("%% @link B -> b.mmd\nflowchart LR\n  A --> B\n");
        Assert.Equal("B", link.NodeId);
        Assert.Equal(1, link.Line);
    }

    [Fact]
    public void LinkComment_WithTrailingJunk_IsIgnored()
    {
        Assert.Empty(Parse(Flow + "%% @link A -> a.mmd \"T\" extra\n"));
    }

    #endregion

    #region front matter

    [Fact]
    public void FrontMatter_SpecExample_AllThreeSources()
    {
        var text = string.Join("\n",
            "---",
            "title: System Overview",
            "subdiagrams:",
            "  Pay: services/payments.mmd",
            "  Ledger: { path: docs/ledger.md#diagram-2, title: Ledger Flow }",
            "---",
            "flowchart LR",
            "  Web[Web App] --> Pay[Payments Service] --> Ledger[(Ledger)]",
            "  click Pay \"services/payments.mmd\" \"Open Payments Service\"",
            "  %% @link Web -> apps/web.mmd \"Web App\"");
        var links = Parse(text);
        Assert.Equal(3, links.Count);

        var ledger = links.Single(l => l.NodeId == "Ledger");
        Assert.Equal("docs/ledger.md#diagram-2", ledger.Target);
        Assert.Equal("Ledger Flow", ledger.Title);
        Assert.Equal(SubDiagramLinkSource.FrontMatter, ledger.Source);
        Assert.Equal(5, ledger.Line);

        var pay = links.Single(l => l.NodeId == "Pay");
        Assert.Equal(SubDiagramLinkSource.ClickDirective, pay.Source);
        Assert.Equal("Payments Service", pay.Title);

        var web = links.Single(l => l.NodeId == "Web");
        Assert.Equal(SubDiagramLinkSource.LinkComment, web.Source);
        Assert.Equal(new[] { 5, 9, 10 }, links.Select(l => l.Line));
    }

    [Fact]
    public void FrontMatter_NestedForm()
    {
        var text = "---\nsubdiagrams:\n  A:\n    path: nested/a.mmd\n    title: \"Nested A\"\n  B: b.mmd\n---\n" + Flow;
        var links = Parse(text);
        Assert.Equal(2, links.Count);
        Assert.Equal("nested/a.mmd", links[0].Target);
        Assert.Equal("Nested A", links[0].Title);
        Assert.Equal(3, links[0].Line);
        Assert.Equal("b.mmd", links[1].Target);
    }

    [Theory]
    [InlineData("  A: \"quoted name.mmd\"", "quoted name.mmd")]
    [InlineData("  A: 'single.mmd'", "single.mmd")]
    [InlineData("  A: a.mmd   # trailing comment", "a.mmd")]
    [InlineData("  \"A\": a.mmd", "a.mmd")]
    [InlineData("  A: { title: \"T, with comma\", path: 'x.mmd' }", "x.mmd")]
    public void FrontMatter_ScalarVariants(string entry, string target)
    {
        var text = "---\nsubdiagrams:\n" + entry + "\n---\n" + Flow;
        Assert.Equal(target, Single(text).Target);
    }

    [Fact]
    public void FrontMatter_FlowMapTitleWithComma_IsKept()
    {
        var text = "---\nsubdiagrams:\n  A: { title: \"T, with comma\", path: x.mmd }\n---\n" + Flow;
        Assert.Equal("T, with comma", Single(text).Title);
    }

    [Fact]
    public void FrontMatter_MapEndsAtNextTopLevelKey()
    {
        var text = "---\nsubdiagrams:\n  A: a.mmd\nconfig:\n  B: b.mmd\n---\n" + Flow;
        Assert.Equal("A", Single(text).NodeId);
    }

    [Fact]
    public void FrontMatter_WithoutSubdiagramsKey_HasNoLinks()
    {
        Assert.Empty(Parse("---\ntitle: x\nA: a.mmd\n---\n" + Flow));
    }

    [Fact]
    public void FrontMatter_Unclosed_IsIgnored()
    {
        Assert.Empty(Parse("---\nsubdiagrams:\n  A: a.mmd\n" + Flow));
    }

    [Fact]
    public void FrontMatter_NonDiagramAndUnknownEntries_AreDropped()
    {
        var text = "---\nsubdiagrams:\n  A: https://x.y/a.mmd\n  B: readme.txt\n  Q: q.mmd\n---\n" + Flow;
        Assert.Empty(Parse(text));
    }

    #endregion

    #region precedence

    [Fact]
    public void Click_Beats_LinkComment_And_FrontMatter()
    {
        var text = "---\nsubdiagrams:\n  A: front.mmd\n---\n%% @link A -> comment.mmd\nflowchart LR\n  A --> B\n  click A \"click.mmd\"\n";
        var link = Single(text);
        Assert.Equal("click.mmd", link.Target);
        Assert.Equal(SubDiagramLinkSource.ClickDirective, link.Source);
    }

    [Fact]
    public void LinkComment_Beats_FrontMatter()
    {
        var text = "---\nsubdiagrams:\n  A: front.mmd\n---\nflowchart LR\n  A --> B\n  %% @link A -> comment.mmd\n";
        Assert.Equal("comment.mmd", Single(text).Target);
    }

    [Fact]
    public void FirstClick_WinsWithinSameSource()
    {
        var text = Flow + "click A \"first.mmd\"\nclick A \"second.mmd\"\n";
        Assert.Equal("first.mmd", Single(text).Target);
    }

    [Fact]
    public void NonDiagramClick_DoesNotHideLinkComment()
    {
        var text = Flow + "click A href \"https://example.com\"\n%% @link A -> a.mmd\n";
        Assert.Equal(SubDiagramLinkSource.LinkComment, Single(text).Source);
    }

    #endregion

    #region documents

    [Fact]
    public void Markdown_OnlyFencesCount_AndIndexesFollowBlocks()
    {
        var text = string.Join("\n",
            "# Doc",
            "click A \"outside.mmd\"",
            "```mermaid",
            "flowchart LR",
            "  A --> B",
            "  click A \"one.mmd\"",
            "```",
            "",
            "```js",
            "click A \"code.mmd\"",
            "```",
            "~~~mermaid",
            "flowchart TB",
            "  C --> D",
            "  click D href \"two.mmd\"",
            "~~~");
        var links = Parse(text, isMarkdown: true);
        Assert.Equal(2, links.Count);
        Assert.Equal((0, "A", "one.mmd", 6), (links[0].DiagramIndex, links[0].NodeId, links[0].Target, links[0].Line));
        Assert.Equal((1, "D", "two.mmd", 15), (links[1].DiagramIndex, links[1].NodeId, links[1].Target, links[1].Line));
    }

    [Fact]
    public void MarkdownText_ParsedAsMmd_IsNotADiagram()
    {
        Assert.Empty(Parse("# Title\n\n```mermaid\nflowchart LR\n  A-->B\n  click A \"a.mmd\"\n```\n", isMarkdown: false));
    }

    [Fact]
    public void Crlf_LineEndings_Work()
    {
        var text = "flowchart LR\r\n  A --> B\r\n  click A href \"a.mmd\" \"Open A\"\r\n  %% @link B -> b.mmd\r\n";
        var links = Parse(text);
        Assert.Equal(2, links.Count);
        Assert.Equal("a.mmd", links[0].Target);
        Assert.Equal("A", links[0].Title);
        Assert.Equal(4, links[1].Line);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\n")]
    public void EmptyInput_HasNoLinks(string? text)
    {
        Assert.Empty(Service.ParseLinks(text, false));
        Assert.Empty(Service.ParseLinks(text, true));
    }

    [Fact]
    public void LinksPerDiagram_AreCappedAt500()
    {
        var builder = new System.Text.StringBuilder("flowchart LR\n");
        for (var i = 0; i < 520; i++) builder.Append("  n").Append(i).Append(" --> m").Append(i).Append('\n');
        for (var i = 0; i < 520; i++) builder.Append("  click n").Append(i).Append(" \"c").Append(i).Append(".mmd\"\n");
        var links = Parse(builder.ToString());
        Assert.Equal(SubDiagramNavigationService.MaxLinksPerDiagram, links.Count);
        Assert.Equal("n0", links[0].NodeId);
    }

    [Fact]
    public void LongTitle_IsCutTo120()
    {
        var title = new string('t', 300);
        Assert.Equal(120, Single(Flow + "click A \"a.mmd\" \"" + title + "\"\n").Title!.Length);
    }

    [Fact]
    public void V17Diagram_WithClickHref_ParsesAsLink()
    {
        var text = "graph TD\n  A[Start] --> B[End]\n  click A href \"x.mmd\"\n";
        var link = Single(text);
        Assert.Equal("x.mmd", link.Target);
        Assert.Equal(SubDiagramLinkSource.ClickHrefDirective, link.Source);
    }

    #endregion

    #region parent pointer

    [Fact]
    public void ParentPointer_IsParsed()
    {
        var text = "---\ntitle: Child\n---\n%% @parent ../system.mmd \"System Overview\"\nflowchart TB\n  a --> b\n";
        var parent = SubDiagramNavigationService.ParseParentPointer(text);
        Assert.NotNull(parent);
        Assert.Equal("../system.mmd", parent!.Target);
        Assert.Equal("System Overview", parent.Title);
        Assert.Equal(string.Empty, parent.NodeId);
        Assert.Equal(4, parent.Line);
    }

    [Theory]
    [InlineData("flowchart TB\n  a --> b\n")]
    [InlineData("%% @parent https://x.y/p.mmd\nflowchart TB\n  a-->b\n")]
    [InlineData("%% @parent readme.txt\nflowchart TB\n  a-->b\n")]
    [InlineData(null)]
    public void ParentPointer_Missing_OrNotADiagram_IsNull(string? text)
    {
        Assert.Null(SubDiagramNavigationService.ParseParentPointer(text));
    }

    [Fact]
    public void ParentPointer_InMarkdown_OnlyInsideFences()
    {
        Assert.Null(SubDiagramNavigationService.ParseParentPointer("%% @parent p.mmd\n\ntext\n", isMarkdown: true));
        var fenced = SubDiagramNavigationService.ParseParentPointer("# x\n```mermaid\n%% @parent p.md#diagram-1\nflowchart TB\n  a-->b\n```\n", isMarkdown: true);
        Assert.Equal("p.md#diagram-1", fenced!.Target);
    }

    #endregion
}
