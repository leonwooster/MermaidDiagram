using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The shared flowchart tokenizer behind the canvas editor and the diagram diff: statements,
/// node tokens, link styles and labels, edge ordinals / occurrences, line kinds, the id sets,
/// and parity with <see cref="MermaidElementLocator"/> node ids.
/// </summary>
public class FlowchartStatementParserTests
{
    /// <summary>Wraps a flowchart body as a .mmd file or as the second fence of a Markdown document, with LF or CRLF.</summary>
    public enum Host { Mmd, Markdown, MmdCrlf, MarkdownCrlf }

    private static string Wrap(string diagram, Host host)
    {
        var text = host is Host.Markdown or Host.MarkdownCrlf
            ? "# Title\n\n```mermaid\nsequenceDiagram\nA->>B: hi\n```\n\nText\n\n```mermaid\n" + diagram + "\n```\n\nAfter\n"
            : diagram;
        return host is Host.MmdCrlf or Host.MarkdownCrlf ? text.Replace("\n", "\r\n") : text;
    }

    private static bool IsMarkdown(Host host) => host is Host.Markdown or Host.MarkdownCrlf;

    private static FlowchartModel Parse(string diagram, Host host = Host.Mmd)
    {
        var text = Wrap(diagram, host);
        var isMarkdown = IsMarkdown(host);
        var lines = MarkdownFenceScanner.SplitLines(text);
        var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
        var model = FlowchartStatementParser.Parse(lines, blocks[isMarkdown ? 1 : 0]);
        Assert.NotNull(model);
        return model!;
    }

    private static string Pairs(FlowchartModel model) => string.Join(",", model.Edges.Select(e => e.From + ">" + e.To));

    public static IEnumerable<object[]> Hosts() => Enum.GetValues<Host>().Select(h => new object[] { h });

    #region Statements and edges

    [Theory]
    [MemberData(nameof(Hosts))]
    public void Chain_ProducesEdgesInOrder(Host host)
    {
        var model = Parse("graph TD\n    A --> B --> C\n    C --> D", host);

        Assert.Equal("A>B,B>C,C>D", Pairs(model));
        Assert.Equal(new[] { 0, 1, 2 }, model.Edges.Select(e => e.Ordinal));
        Assert.Equal(2, model.Statements.Count);
        Assert.Equal(3, model.Statements[0].Groups.Count);
        Assert.Equal(2, model.Statements[0].Links.Count);
        Assert.Equal(new[] { "A", "B", "C", "D" }, model.NodeIds);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void AmpersandGroups_FollowMermaidEdgeOrder(Host host)
    {
        var model = Parse("flowchart LR\n\tA & B --> C & D\n\tD --> E", host);

        Assert.Equal("A>C,A>D,B>C,B>D,D>E", Pairs(model));
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, model.Edges.Select(e => e.Ordinal));
        Assert.All(model.Edges.Take(4), e => Assert.Equal(0, e.StatementIndex));
        Assert.Equal(1, model.Edges[4].StatementIndex);
        Assert.Equal(new[] { "A", "B" }, model.Statements[0].Groups[0].Select(n => n.Id));
    }

    [Fact]
    public void ChainWithGroups_UsesLinkIndexPerSegment()
    {
        var model = Parse("graph TD\nA --> B & C --> D");

        Assert.Equal("A>B,A>C,B>D,C>D", Pairs(model));
        Assert.Equal(new[] { 0, 0, 1, 1 }, model.Edges.Select(e => e.LinkIndex));
    }

    [Fact]
    public void DuplicateEdges_CountOccurrences()
    {
        var model = Parse("graph TD\nA --> B\nB --> A\nA -.-> B\nA --> B");

        Assert.Equal(new[] { 0, 0, 1, 2 }, model.Edges.Select(e => e.Occurrence));
        Assert.Equal(new[] { 2, 3, 4, 5 }, model.Edges.Select(e => e.Line));
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void HeaderLine_StatementsAfterSemicolon(Host host)
    {
        var model = Parse("graph TD; A-->B; B-->C", host);

        Assert.Equal("A>B,B>C", Pairs(model));
        Assert.Equal(2, model.Statements.Count);
        var headerLine = model.Block.HeaderLine;
        Assert.All(model.Statements, s => Assert.Equal(headerLine, s.Line));
        Assert.Equal(FlowchartLineKind.Header, model.GetLine(headerLine)!.Kind);
    }

    [Fact]
    public void Semicolons_SplitStatementsButNotLabels()
    {
        var model = Parse("graph TD\nA[\"x;y\"] --> B; B -->|\"p;q\"| C;C-- \"m;n\" -->D");

        Assert.Equal(3, model.Statements.Count);
        Assert.Equal("A>B,B>C,C>D", Pairs(model));
        Assert.Equal("x;y", model.Declarations["A"].Label);
        Assert.Equal("p;q", model.Edges[1].Label);
        Assert.Equal("m;n", model.Edges[2].Label);
    }

    [Fact]
    public void Comments_EndTheLine()
    {
        var model = Parse("graph TD\n%% A --> Z\nA --> B %% B --> C\nB --> C");

        Assert.Equal("A>B,B>C", Pairs(model));
        Assert.Equal(FlowchartLineKind.Comment, model.GetLine(2)!.Kind);
        Assert.Equal(FlowchartLineKind.Statement, model.GetLine(3)!.Kind);
        var line = "A --> B %% B --> C";
        Assert.Equal(8, FlowchartStatementParser.FindCommentStart(line, model.Statements.Where(s => s.Line == 3)));
        Assert.DoesNotContain("Z", model.AllIds);
    }

    [Fact]
    public void StatementColumns_CoverFirstToLastToken()
    {
        var model = Parse("graph TD\n    A[Start] -->|go| B:::hot ;  C");

        var first = model.Statements[0];
        Assert.Equal(4, first.Start);
        Assert.Equal("A[Start] -->|go| B:::hot", "    A[Start] -->|go| B:::hot ;  C".Substring(first.Start, first.End - first.Start));
        Assert.Equal("-->|go|", first.Links[0].Text);
        Assert.Equal(13, first.Links[0].Start);
        Assert.Single(model.Statements[1].Groups);
    }

    [Fact]
    public void DanglingLinks_AreDropped()
    {
        var model = Parse("graph TD\nA -->\n--> B\nC --> --> D");

        // A doubled link is skipped: "C --> --> D" still connects C and D
        Assert.Equal("C>D", Pairs(model));
        Assert.All(model.Statements, s => Assert.Equal(s.Groups.Count - 1, s.Links.Count));
        Assert.Equal(new[] { "A", "B", "C", "D" }, model.NodeIds);
    }

    [Fact]
    public void JuxtaposedNodes_StartANewStatement()
    {
        var model = Parse("graph TD\nA B --> C");

        Assert.Equal(2, model.Statements.Count);
        Assert.Equal("B>C", Pairs(model));
    }

    [Fact]
    public void SelfLoop_IsOneEdge()
    {
        var model = Parse("graph TD\nA --> A");
        var edge = Assert.Single(model.Edges);
        Assert.Equal(("A", "A"), (edge.From, edge.To));
    }

    #endregion

    #region Links

    [Theory]
    [InlineData("A --> B", CanvasEdgeStyle.Arrow, null, false)]
    [InlineData("A ---> B", CanvasEdgeStyle.Arrow, null, false)]
    [InlineData("A-->B", CanvasEdgeStyle.Arrow, null, false)]
    [InlineData("A -.-> B", CanvasEdgeStyle.Dotted, null, false)]
    [InlineData("A -..-> B", CanvasEdgeStyle.Dotted, null, false)]
    [InlineData("A ==> B", CanvasEdgeStyle.Thick, null, false)]
    [InlineData("A ===> B", CanvasEdgeStyle.Thick, null, false)]
    [InlineData("A --- B", null, null, false)]
    [InlineData("A -.- B", null, null, false)]
    [InlineData("A === B", null, null, false)]
    [InlineData("A --o B", null, null, false)]
    [InlineData("A --x B", null, null, false)]
    [InlineData("A ~~~ B", null, null, false)]
    [InlineData("A -->|yes| B", CanvasEdgeStyle.Arrow, "yes", false)]
    [InlineData("A -->|\"a b\"| B", CanvasEdgeStyle.Arrow, "a b", false)]
    [InlineData("A -.->|maybe| B", CanvasEdgeStyle.Dotted, "maybe", false)]
    [InlineData("A ==>|go| B", CanvasEdgeStyle.Thick, "go", false)]
    [InlineData("A ---|plain| B", null, "plain", false)]
    [InlineData("A -- text --> B", CanvasEdgeStyle.Arrow, "text", false)]
    [InlineData("A -. text .-> B", CanvasEdgeStyle.Dotted, "text", false)]
    [InlineData("A == text ==> B", CanvasEdgeStyle.Thick, "text", false)]
    [InlineData("A -- text --- B", null, "text", false)]
    [InlineData("A <--> B", CanvasEdgeStyle.Arrow, null, true)]
    [InlineData("A <-.-> B", CanvasEdgeStyle.Dotted, null, true)]
    [InlineData("A <==> B", CanvasEdgeStyle.Thick, null, true)]
    public void LinkStyleAndLabel(string statement, CanvasEdgeStyle? style, string? label, bool bidirectional)
    {
        var model = Parse("graph LR\n" + statement);

        var edge = Assert.Single(model.Edges);
        Assert.Equal(("A", "B"), (edge.From, edge.To));
        Assert.Equal(style, edge.Style);
        Assert.Equal(label, edge.Label);
        var link = Assert.Single(model.Statements[0].Links);
        Assert.Equal(bidirectional, link.Bidirectional);
        Assert.Equal(style, link.Style);
    }

    #endregion

    #region Nodes

    [Theory]
    [InlineData("A[Label]", "[", "]", "Label", false)]
    [InlineData("A(Label)", "(", ")", "Label", false)]
    [InlineData("A{Label}", "{", "}", "Label", false)]
    [InlineData("A((Label))", "((", "))", "Label", false)]
    [InlineData("A(((Label)))", "(((", ")))", "Label", false)]
    [InlineData("A([Label])", "([", "])", "Label", false)]
    [InlineData("A[[Label]]", "[[", "]]", "Label", false)]
    [InlineData("A[(Label)]", "[(", ")]", "Label", false)]
    [InlineData("A{{Label}}", "{{", "}}", "Label", false)]
    [InlineData("A[/Label/]", "[/", "/]", "Label", false)]
    [InlineData("A[/Label\\]", "[/", "\\]", "Label", false)]
    [InlineData("A[\\Label\\]", "[\\", "\\]", "Label", false)]
    [InlineData("A>Label]", ">", "]", "Label", false)]
    [InlineData("A[\"Say #quot;hi#quot; (x)\"]", "[", "]", "Say #quot;hi#quot; (x)", true)]
    [InlineData("A[ Spaced ]", "[", "]", "Spaced", false)]
    public void Shapes_AreDeclarations(string token, string open, string close, string label, bool quoted)
    {
        var model = Parse("graph TD\n    " + token + " --> B");

        var declaration = model.Declarations["A"];
        Assert.Equal(open, declaration.ShapeOpen);
        Assert.Equal(close, declaration.ShapeClose);
        Assert.Equal(label, declaration.Label);
        Assert.Equal(quoted, declaration.Quoted);
        Assert.Equal(4, declaration.IdStart);
        Assert.Equal(5, declaration.ShapeStart);
        Assert.Equal(4 + token.Length, declaration.ShapeEnd);
        Assert.Equal(4 + token.Length, declaration.End);
        Assert.False(model.Declarations.ContainsKey("B"));
        Assert.Equal("A>B", Pairs(model));
    }

    [Fact]
    public void FirstShapedDeclaration_Wins()
    {
        var model = Parse("graph TD\nA --> B\nA[First]\nA(Second)");

        Assert.Equal("First", model.Declarations["A"].Label);
        Assert.Equal(3, model.Statements[model.Statements.Count - 2].Line);
    }

    [Fact]
    public void AttributeBlock_IsNodeWithoutShape()
    {
        var model = Parse("graph TD\nA@{ shape: cyl, label: \"DB\" } --> B");

        Assert.False(model.Declarations.ContainsKey("A"));
        var node = model.Statements[0].Groups[0][0];
        Assert.Equal("@{ shape: cyl, label: \"DB\" }", node.Attributes);
        Assert.Null(node.ShapeOpen);
        Assert.True(node.IsDecorated);
        Assert.Equal("A>B", Pairs(model));
    }

    [Fact]
    public void ClassSuffix_IsPartOfTheToken()
    {
        var model = Parse("graph TD\nA[Go]:::hot-path --> B:::cold");

        var a = model.Statements[0].Groups[0][0];
        var b = model.Statements[0].Groups[1][0];
        Assert.Equal(":::hot-path", a.ClassSuffix);
        Assert.Equal(":::cold", b.ClassSuffix);
        Assert.True(b.IsDecorated);
        Assert.Equal("A>B", Pairs(model));
        Assert.DoesNotContain("hot", model.AllIds);
    }

    [Fact]
    public void IdsWithDashesAndDots()
    {
        var model = Parse("graph TD\nmy-node --> a.b\nx-->y");

        Assert.Equal("my-node>a.b,x>y", Pairs(model));
    }

    #endregion

    #region Lines, subgraphs and directives

    [Theory]
    [MemberData(nameof(Hosts))]
    public void LineKinds(Host host)
    {
        var diagram = string.Join("\n",
            "flowchart TD",
            "",
            "    %% note",
            "    subgraph one [First]",
            "        direction LR",
            "        A --> B",
            "    end",
            "    classDef hot fill:#f00",
            "    class A hot",
            "    linkStyle 0 stroke:red",
            "    click B href \"https://x\"",
            "    style B fill:#0f0",
            "    accTitle: T");
        var model = Parse(diagram, host);
        var start = model.Block.HeaderLine;

        var kinds = model.Lines.Where(l => l.Line >= start).Select(l => l.Kind).ToArray();
        Assert.Equal(new[]
        {
            FlowchartLineKind.Header, FlowchartLineKind.Blank, FlowchartLineKind.Comment, FlowchartLineKind.SubgraphStart,
            FlowchartLineKind.Directive, FlowchartLineKind.Statement, FlowchartLineKind.SubgraphEnd, FlowchartLineKind.Directive,
            FlowchartLineKind.Directive, FlowchartLineKind.Directive, FlowchartLineKind.Directive, FlowchartLineKind.Directive,
            FlowchartLineKind.Directive
        }, kinds);
        Assert.Equal("A>B", Pairs(model));
        Assert.Contains("one", model.SubgraphIds);
        Assert.Contains("one", model.AllIds);
        Assert.Contains("hot", model.AllIds);
        Assert.False(model.IsNode("one"));
        Assert.True(model.IsNode("A"));
    }

    [Fact]
    public void FrontMatterAndInit_AreCommentLines()
    {
        var model = Parse("---\ntitle: X\n---\n%%{init: {\"theme\":\"dark\"}}%%\ngraph TD\nA --> B");

        Assert.Equal(5, model.Block.HeaderLine);
        Assert.All(model.Lines.Where(l => l.Line < 5), l => Assert.Equal(FlowchartLineKind.Comment, l.Kind));
        Assert.Equal("A>B", Pairs(model));
    }

    [Theory]
    [InlineData("subgraph sg1 [Title here]", "sg1")]
    [InlineData("subgraph sg1[\"Quoted title\"]", "sg1")]
    [InlineData("subgraph Plain title", "Plain title")]
    [InlineData("subgraph \"Quoted\"", "Quoted")]
    public void SubgraphIds(string declaration, string id)
    {
        var model = Parse("graph TD\n" + declaration + "\nA --> B\nend\nA --> " + (id.Contains(' ') ? "C" : id));

        Assert.Equal(new[] { id }, model.SubgraphIds);
        Assert.DoesNotContain("Title", model.AllIds);
    }

    [Fact]
    public void DirectiveIds_ClickStyleClassAndClassDef()
    {
        var model = Parse("graph TD\nA --> B\nclassDef warm,cold fill:#fff\nclass A,Ghost highlight\nstyle Styled fill:#f00\nclick Clicked href \"https://x\"\nlinkStyle 0 stroke:red");

        foreach (var id in new[] { "warm", "cold", "Ghost", "highlight", "Styled", "Clicked" }) Assert.Contains(id, model.AllIds);
        Assert.DoesNotContain("Ghost", model.NodeIds);
        Assert.Equal(new[] { "A", "B" }, model.NodeIds);
    }

    [Fact]
    public void AccDescrBlock_IsDirective()
    {
        var model = Parse("graph TD\naccDescr {\n  Some --> text\n}\nA --> B");

        Assert.Equal("A>B", Pairs(model));
        Assert.Equal(FlowchartLineKind.Directive, model.GetLine(3)!.Kind);
        Assert.Equal(FlowchartLineKind.Directive, model.GetLine(4)!.Kind);
    }

    [Fact]
    public void NonFlowchartOrHeaderless_ReturnsNull()
    {
        var sequence = "sequenceDiagram\nA->>B: hi";
        Assert.Null(FlowchartStatementParser.Parse(MarkdownFenceScanner.SplitLines(sequence), MermaidElementLocator.EnumerateBlocks(sequence, false)[0]));

        var md = "```mermaid\n%% only a comment\n```";
        var block = MermaidElementLocator.EnumerateBlocks(md, true)[0];
        Assert.Equal(0, block.HeaderLine);
        Assert.Null(FlowchartStatementParser.Parse(MarkdownFenceScanner.SplitLines(md), block));
    }

    [Fact]
    public void UnclosedFence_ParsesToEndOfDocument()
    {
        var text = "# T\n\n```mermaid\ngraph TD\nA --> B\nB --> C";
        var block = MermaidElementLocator.EnumerateBlocks(text, true)[0];
        var model = FlowchartStatementParser.Parse(MarkdownFenceScanner.SplitLines(text), block)!;

        Assert.Null(block.CloseFenceLine);
        Assert.Equal("A>B,B>C", Pairs(model));
    }

    [Fact]
    public void MarkdownBlocks_AreIndependent()
    {
        var text = "```mermaid\ngraph TD\nA --> B\n```\n\n```mermaid\ngraph TD\nA --> B\nA --> B\n```";
        var lines = MarkdownFenceScanner.SplitLines(text);
        var blocks = MermaidElementLocator.EnumerateBlocks(text, true);

        var first = FlowchartStatementParser.Parse(lines, blocks[0])!;
        var second = FlowchartStatementParser.Parse(lines, blocks[1])!;
        Assert.Single(first.Edges);
        Assert.Equal(new[] { 0, 1 }, second.Edges.Select(e => e.Occurrence));
        Assert.Equal(new[] { 0, 1 }, second.Edges.Select(e => e.Ordinal));
        Assert.Equal(new[] { 8, 9 }, second.Edges.Select(e => e.Line));
    }

    #endregion

    #region Parity with MermaidElementLocator

    public static IEnumerable<object[]> ParityCorpus() => new[]
    {
        "graph TD\nA --> B --> C",
        "graph TD; A-->B; B-->C",
        "flowchart LR\n    A[Start] -->|yes| B{Decide}\n    B -- no --> C((End))\n    B -.-> D[(DB)]",
        "flowchart TB\n    A & B --> C & D\n    D ==> E>Flag]",
        "graph TD\n    subgraph one [First]\n        a1 --> a2\n    end\n    subgraph Two words\n        b1\n    end\n    a2 --> b1\n    a1 --> one",
        "graph TD\n    A[\"x;y\"] --> B; B -->|\"p;q\"| C\n    %% C --> Z\n    C --> D %% trailing",
        "graph LR\n    my-node --> a.b\n    x-->y\n    p --- q\n    r ~~~ s\n    t --o u\n    v --x w",
        "graph TD\n    A@{ shape: cyl } --> B:::hot\n    C[[Sub]] --> D[/Para/]\n    E{{Hex}} --> F([Stadium])\n    G(((Double))) <--> H",
        "graph TD\n    classDef hot fill:#f00\n    class A hot\n    style B fill:#0f0\n    click A href \"https://x\"\n    linkStyle 0 stroke:red\n    A --> B",
        "---\ntitle: T\n---\n%%{init: {}}%%\nflowchart TD\n\tA -- text --> B\n\tB == thick ==> C\n\tC -. dot .-> D",
        "graph TD\n    A[Start]\n    A --> B\n    B --> A\n    A --> B",
    }.Select(d => new object[] { d });

    [Theory]
    [MemberData(nameof(ParityCorpus))]
    public void NodeIds_MatchElementLocator(string diagram)
    {
        foreach (var host in Enum.GetValues<Host>())
        {
            var text = Wrap(diagram, host);
            var isMarkdown = IsMarkdown(host);
            var index = isMarkdown ? 1 : 0;
            var model = FlowchartStatementParser.Parse(MarkdownFenceScanner.SplitLines(text), MermaidElementLocator.EnumerateBlocks(text, isMarkdown)[index])!;

            var locatorNodes = MermaidElementLocator.EnumerateElements(text, isMarkdown)
                .Where(e => e.DiagramIndex == index && e.Kind == "node").Select(e => e.Id).ToList();
            var parserNodes = model.NodeIds.Where(id => !model.SubgraphIds.Contains(id)).ToList();
            Assert.Equal(locatorNodes, parserNodes);

            var locatorSubgraphs = MermaidElementLocator.EnumerateElements(text, isMarkdown)
                .Where(e => e.DiagramIndex == index && e.Kind == "subgraph").Select(e => e.Id).OrderBy(i => i, StringComparer.Ordinal);
            Assert.Equal(locatorSubgraphs, model.SubgraphIds.OrderBy(i => i, StringComparer.Ordinal));
        }
    }

    #endregion
}
