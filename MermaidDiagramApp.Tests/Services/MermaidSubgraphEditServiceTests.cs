using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 <see cref="MermaidSubgraphEditService"/>: move-to-subgraph / add-subgraph with the makeUniq verify step
/// (move, verify, refuse matrix), state move-to-composite, add-connected-node and set-edge-style. Every success is
/// one <see cref="SourceEdit"/> and works inside Markdown fences and with CRLF.
/// </summary>
public class MermaidSubgraphEditServiceTests
{
    public enum Host { Mmd, Markdown, MmdCrlf, MarkdownCrlf }

    private static bool IsMarkdown(Host host) => host is Host.Markdown or Host.MarkdownCrlf;

    private static string Wrap(string diagram, Host host)
    {
        var text = IsMarkdown(host)
            ? "Intro\n\n```mermaid\ngraph LR\n  X --> Y\n```\n\n```mermaid\n" + diagram + "\n```\n"
            : diagram;
        return host is Host.MmdCrlf or Host.MarkdownCrlf ? text.Replace("\n", "\r\n") : text;
    }

    public static IEnumerable<object[]> Hosts() => Enum.GetValues<Host>().Select(h => new object[] { h });

    private static void AssertEdit(string source, CanvasEditResult result, string expected)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expected, result.UpdatedSource);
        Assert.NotNull(result.Edit);
        Assert.True(MermaidSourceEditService.TryApply(source, result.Edit!, out var applied));
        Assert.Equal(expected, applied);
    }

    private static FlowchartSubgraphIndex Index(string text)
    {
        var lines = MarkdownFenceScanner.SplitLines(text);
        var block = MermaidElementLocator.EnumerateBlocks(text, false)[0];
        return FlowchartSubgraphIndex.Build(FlowchartStatementParser.Parse(lines, block)!, lines);
    }

    private static CanvasEditResult Move(string text, string node, string? target) => MermaidSubgraphEditService.MoveToSubgraph(text, 0, node, target);

    // ---------------- move to subgraph ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void Move_TopLevelNodeIntoSubgraph(Host host)
    {
        var source = Wrap("graph TD\n    A --> B\n    subgraph s [S]\n        C\n    end", host);
        var result = MermaidSubgraphEditService.MoveToSubgraph(source, IsMarkdown(host) ? 1 : 0, "A", "s", IsMarkdown(host));
        AssertEdit(source, result, Wrap("graph TD\n    A --> B\n    subgraph s [S]\n        A\n        C\n    end", host));
        Assert.Equal("A", result.NodeId);
    }

    [Theory, MemberData(nameof(Hosts))]
    public void Move_StandaloneBetweenSubgraphs_CarriesShape(Host host)
    {
        var source = Wrap("graph TD\n  subgraph s\n    A[Alpha]:::hot %% keep\n    C\n  end\n  subgraph t\n    D\n  end", host);
        var result = MermaidSubgraphEditService.MoveToSubgraph(source, IsMarkdown(host) ? 1 : 0, "A", "t", IsMarkdown(host));
        AssertEdit(source, result, Wrap("graph TD\n  subgraph s\n    C\n  end\n  subgraph t\n    A[Alpha]:::hot\n    D\n  end", host));
    }

    [Fact]
    public void Move_ToTopLevel_InsertsAfterLastEnd()
    {
        const string source = "graph TD\n  subgraph s\n    A\n    C\n  end\n  subgraph t\n    D\n  end\n  classDef x fill:#f00";
        AssertEdit(source, Move(source, "A", null), "graph TD\n  subgraph s\n    C\n  end\n  subgraph t\n    D\n  end\n  A\n  classDef x fill:#f00");
    }

    [Fact]
    public void Move_ToTopLevel_WithTopLevelMention_JustDeletes()
    {
        const string source = "graph TD\n  A --> B\n  subgraph s\n    A\n    C\n  end";
        AssertEdit(source, Move(source, "A", null), "graph TD\n  A --> B\n  subgraph s\n    C\n  end");
    }

    [Fact]
    public void Move_ToTopLevel_DecoratedStandalone_IsCarried()
    {
        const string source = "graph TD\n  A --> B\n  subgraph s\n    A((Round))\n    C\n  end";
        AssertEdit(source, Move(source, "A", ""), "graph TD\n  A --> B\n  subgraph s\n    C\n  end\n  A((Round))");
    }

    [Fact]
    public void Move_AlreadyThere_NoEdit()
    {
        var result = Move("graph TD\n  subgraph s\n    A\n  end", "A", "s");
        Assert.True(result.Success);
        Assert.Null(result.Edit);
        Assert.Equal(MermaidSubgraphEditService.AlreadyThereSummary, result.Summary);
        var top = Move("graph TD\n  A --> B", "A", null);
        Assert.Equal(MermaidSubgraphEditService.AlreadyThereSummary, top.Summary);
    }

    [Fact]
    public void Move_EdgeLineWhoseOtherNodeWouldLeave_IsRefusedAsLinked()
    {
        const string source = "graph TD\n  subgraph s [Sales]\n    A --> C\n  end";
        var result = Move(source, "A", null);
        Assert.False(result.Success);
        Assert.Equal(MermaidSubgraphEditService.LinkedInsideMessage("A", "Sales"), result.ErrorMessage);
        Assert.Equal(source, result.UpdatedSource);
        Assert.Null(result.Edit);
    }

    [Fact]
    public void Move_EdgeLineMovesVerbatimToTop_WhenOthersStay()
    {
        const string source = "graph TD\n  subgraph s\n    C\n    A -->|go| C %% c\n  end";
        AssertEdit(source, Move(source, "A", null), "graph TD\n  subgraph s\n    C\n  end\n  A -->|go| C %% c");
    }

    [Fact]
    public void Move_EdgeLineInSubgraphThatClosesAfterTarget_StaysPut()
    {
        const string source = "graph TD\n  subgraph outer\n    A --> B\n    subgraph inner\n      C\n    end\n  end";
        var result = Move(source, "A", "inner");
        AssertEdit(source, result, "graph TD\n  subgraph outer\n    A --> B\n    subgraph inner\n      A\n      C\n    end\n  end");
        var index = Index(result.UpdatedSource);
        Assert.Equal("inner", index.Membership["A"]);
        Assert.Equal("outer", index.Membership["B"]);
    }

    [Fact]
    public void Move_FromInnerToOuter()
    {
        const string source = "graph TD\n  subgraph outer\n    B\n    subgraph inner\n      A\n      C\n    end\n  end";
        var result = Move(source, "A", "outer");
        AssertEdit(source, result, "graph TD\n  subgraph outer\n    A\n    B\n    subgraph inner\n      C\n    end\n  end");
        Assert.Equal("outer", Index(result.UpdatedSource).Membership["A"]);
    }

    [Fact]
    public void Move_TargetAlreadyMentionsNode_OnlyRemovesStealer()
    {
        const string source = "graph TD\n  subgraph a\n    N\n  end\n  subgraph b\n    N --> M\n  end";
        var result = Move(source, "N", "b");
        AssertEdit(source, result, "graph TD\n  subgraph a\n  end\n  subgraph b\n    N --> M\n  end");
    }

    [Fact]
    public void Move_EmptySubgraphTarget_IndentsOneLevel()
    {
        const string source = "graph TD\n  A\n  subgraph s\n  end";
        AssertEdit(source, Move(source, "A", "s"), "graph TD\n  A\n  subgraph s\n      A\n  end");
    }

    [Fact]
    public void Move_DuplicateSubgraphIds_UseIndexIds()
    {
        const string source = "graph TD\n  subgraph s\n    A\n  end\n  subgraph s\n    B\n  end";
        var result = Move(source, "A", "s~2");
        AssertEdit(source, result, "graph TD\n  subgraph s\n  end\n  subgraph s\n    A\n    B\n  end");
    }

    [Theory]
    [InlineData("Z", "s", "Node 'Z' not found")]
    [InlineData("s", null, "Node 's' not found")]
    [InlineData("A", "nope", "Subgraph 'nope' not found")]
    public void Move_BadIds_Fail(string node, string? target, string message)
    {
        var result = Move("graph TD\n  A\n  subgraph s\n    B\n  end", node, target);
        Assert.False(result.Success);
        Assert.Equal(message, result.ErrorMessage);
    }

    [Fact]
    public void Move_UnclosedTarget_Refused()
    {
        var result = Move("graph TD\n  A\n  subgraph s\n    B", "A", "s");
        Assert.False(result.Success);
        Assert.Contains("end", result.ErrorMessage);
    }

    [Fact]
    public void Move_NotFlowchart_Fails() =>
        Assert.Equal(MermaidCanvasEditService.NotFlowchartMessage, Move("sequenceDiagram\n  A->>B: x", "A", null).ErrorMessage);

    [Fact]
    public void Move_MultiStatementLine_OtherNodeWouldChange_Refused()
    {
        var result = Move("graph TD\n  subgraph s [S]\n    A; D\n  end", "A", null);
        Assert.False(result.Success);
        Assert.Equal(MermaidSubgraphEditService.LinkedInsideMessage("A", "S"), result.ErrorMessage);
    }

    [Property(MaxTest = 150)]
    public bool Property_RandomMove_SucceedsOnlyWhenVerified(int seed)
    {
        var random = new Random(seed);
        var lines = new List<string> { "graph TD" };
        var depth = 0;
        var sub = 0;
        for (var i = 0; i < 18; i++)
        {
            switch (random.Next(5))
            {
                case 0: lines.Add(new string(' ', depth * 2 + 2) + "subgraph g" + sub++); depth++; break;
                case 1: if (depth > 0) { depth--; lines.Add(new string(' ', depth * 2 + 2) + "end"); } break;
                case 2: lines.Add(new string(' ', depth * 2 + 2) + "N" + random.Next(6) + "[L]"); break;
                default: lines.Add(new string(' ', depth * 2 + 2) + "N" + random.Next(6) + " --> N" + random.Next(6)); break;
            }
        }
        while (depth-- > 0) lines.Add("  end");
        var text = string.Join("\n", lines);
        var before = Index(text);
        if (before.Membership.Count == 0) return true;
        var node = before.Membership.Keys.ElementAt(random.Next(before.Membership.Count));
        var target = before.Subgraphs.Count == 0 || random.Next(4) == 0 ? null : before.Subgraphs[random.Next(before.Subgraphs.Count)].Id;

        var result = Move(text, node, target);
        if (!result.Success) return result.UpdatedSource == text && result.Edit == null;
        if (result.Edit == null) return before.Membership[node] == target;
        var after = Index(result.UpdatedSource);
        return after.Membership[node] == target
            && before.Membership.Where(p => p.Key != node).All(p => after.Membership[p.Key] == p.Value);
    }

    // ---------------- add subgraph ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void AddSubgraph_WrapsTopLevelNodes(Host host)
    {
        var source = Wrap("graph TD\n    A --> B\n    C", host);
        var result = MermaidSubgraphEditService.AddSubgraph(source, IsMarkdown(host) ? 1 : 0, "My group", new[] { "A", "C" }, IsMarkdown(host));
        AssertEdit(source, result, Wrap("graph TD\n    A --> B\n    C\n    subgraph g1 [\"My group\"]\n        A\n        C\n    end", host));
        Assert.Equal("g1", result.NodeId);
    }

    [Fact]
    public void AddSubgraph_AvoidsTakenIds_BeforeStyling_EscapesTitle()
    {
        const string source = "graph TD\n  g1 --> g2\n  classDef c fill:#fff";
        var result = MermaidSubgraphEditService.AddSubgraph(source, 0, "a \"b\"", new[] { "g1" });
        AssertEdit(source, result, "graph TD\n  g1 --> g2\n  subgraph g3 [\"a #quot;b#quot;\"]\n      g1\n  end\n  classDef c fill:#fff");
    }

    [Fact]
    public void AddSubgraph_MovesNodeOutOfExistingSubgraph()
    {
        const string source = "graph TD\n  subgraph s\n    A{Q}\n    B\n  end\n  C";
        var result = MermaidSubgraphEditService.AddSubgraph(source, 0, "G", new[] { "A", "C", "A" });
        AssertEdit(source, result, "graph TD\n  subgraph s\n    B\n  end\n  C\n  subgraph g1 [\"G\"]\n      A{Q}\n      C\n  end");
        var index = Index(result.UpdatedSource);
        Assert.Equal("g1", index.Membership["A"]);
        Assert.Equal("s", index.Membership["B"]);
    }

    [Fact]
    public void AddSubgraph_LinkedInsideOther_Refused()
    {
        var result = MermaidSubgraphEditService.AddSubgraph("graph TD\n  subgraph s [S]\n    A --> B\n  end", 0, "G", new[] { "A" });
        Assert.False(result.Success);
        Assert.Equal(MermaidSubgraphEditService.LinkedInsideMessage("A", "S"), result.ErrorMessage);
    }

    [Fact]
    public void AddSubgraph_BothEndsOfInnerEdge_Succeeds()
    {
        const string source = "graph TD\n  subgraph s\n    A --> B\n  end";
        var result = MermaidSubgraphEditService.AddSubgraph(source, 0, "G", new[] { "A", "B" });
        Assert.True(result.Success, result.ErrorMessage);
        var index = Index(result.UpdatedSource);
        Assert.Equal("g1", index.Membership["A"]);
        Assert.Equal("g1", index.Membership["B"]);
    }

    [Theory]
    [InlineData("", "Enter a subgraph title")]
    [InlineData("a\nb", MermaidLabelEditService.LineBreakMessage)]
    public void AddSubgraph_BadTitle(string title, string message) =>
        Assert.Equal(message, MermaidSubgraphEditService.AddSubgraph("graph TD\n  A", 0, title, new[] { "A" }).ErrorMessage);

    [Fact]
    public void AddSubgraph_Caps()
    {
        Assert.False(MermaidSubgraphEditService.AddSubgraph("graph TD\n  A", 0, new string('t', 201), new[] { "A" }).Success);
        Assert.False(MermaidSubgraphEditService.AddSubgraph("graph TD\n  A", 0, "T", Array.Empty<string>()).Success);
        Assert.False(MermaidSubgraphEditService.AddSubgraph("graph TD\n  A", 0, "T", Enumerable.Repeat("A", 201).ToArray()).Success);
        Assert.False(MermaidSubgraphEditService.AddSubgraph("graph TD\n  A", 0, "T", null!).Success);
        Assert.Equal("Node 'Q' not found", MermaidSubgraphEditService.AddSubgraph("graph TD\n  A", 0, "T", new[] { "A", "Q" }).ErrorMessage);
    }

    // ---------------- add connected node ----------------

    [Theory, MemberData(nameof(Hosts))]
    public void AddConnected_TopLevel(Host host)
    {
        var source = Wrap("graph TD\n    A --> B\n    style A fill:#f00", host);
        var result = MermaidSubgraphEditService.AddConnectedNode(source, IsMarkdown(host) ? 1 : 0, "A", "Next", CanvasNodeShape.Rounded, CanvasEdgeStyle.Dotted, "then", IsMarkdown(host));
        AssertEdit(source, result, Wrap("graph TD\n    A --> B\n    A -.->|then| N1(Next)\n    style A fill:#f00", host));
        Assert.Equal("N1", result.NodeId);
    }

    [Fact]
    public void AddConnected_InsideSourceSubgraph()
    {
        const string source = "graph TD\n  subgraph s\n    A\n  end\n  N1 --> A";
        var result = MermaidSubgraphEditService.AddConnectedNode(source, 0, "A", "x (y)", CanvasNodeShape.Rect);
        AssertEdit(source, result, "graph TD\n  subgraph s\n    A\n    A --> N2[\"x (y)\"]\n  end\n  N1 --> A");
        Assert.Equal("s", Index(result.UpdatedSource).Membership["N2"]);
    }

    [Theory]
    [InlineData("Q", "L", null, "Node 'Q' not found")]
    [InlineData("A", "", null, "Enter a label")]
    [InlineData("A", "L", "a|b", MermaidLabelEditService.PipeInLabelMessage)]
    public void AddConnected_Errors(string from, string label, string? edgeLabel, string message) =>
        Assert.Equal(message, MermaidSubgraphEditService.AddConnectedNode("graph TD\n  A", 0, from, label, CanvasNodeShape.Rect, CanvasEdgeStyle.Arrow, edgeLabel).ErrorMessage);

    // ---------------- set edge style ----------------

    [Theory]
    [InlineData("A --> B", CanvasEdgeStyle.Dotted, "A -.-> B")]
    [InlineData("A -->|x| B", CanvasEdgeStyle.Thick, "A ==>|x| B")]
    [InlineData("A -- x --> B", CanvasEdgeStyle.Dotted, "A -. x .-> B")]
    [InlineData("A == x ==> B", CanvasEdgeStyle.Arrow, "A -- x --> B")]
    [InlineData("A <--> B", CanvasEdgeStyle.Thick, "A <==> B")]
    [InlineData("A --- B", CanvasEdgeStyle.Arrow, "A --> B")]
    [InlineData("A --o B", CanvasEdgeStyle.Thick, "A ==> B")]
    public void SetEdgeStyle_Rewrites(string line, CanvasEdgeStyle style, string expected)
    {
        var source = "graph TD\n  " + line + " %% c";
        AssertEdit(source, MermaidSubgraphEditService.SetEdgeStyle(source, 0, "A", "B", 0, style), "graph TD\n  " + expected + " %% c");
    }

    [Fact]
    public void SetEdgeStyle_AlreadyAndMissing()
    {
        var same = MermaidSubgraphEditService.SetEdgeStyle("graph TD\n  A --> B", 0, "A", "B", 0, CanvasEdgeStyle.Arrow);
        Assert.True(same.Success);
        Assert.Null(same.Edit);
        Assert.False(MermaidSubgraphEditService.SetEdgeStyle("graph TD\n  A --> B", 0, "A", "B", 1, CanvasEdgeStyle.Thick).Success);
    }

    [Theory, MemberData(nameof(Hosts))]
    public void SetEdgeStyle_Hosts(Host host)
    {
        var source = Wrap("graph TD\n  A --> B\n  A --> B", host);
        var result = MermaidSubgraphEditService.SetEdgeStyle(source, IsMarkdown(host) ? 1 : 0, "A", "B", 1, CanvasEdgeStyle.Thick, IsMarkdown(host));
        AssertEdit(source, result, Wrap("graph TD\n  A --> B\n  A ==> B", host));
    }

    // ---------------- state move to composite ----------------

    private const string StateDoc = "stateDiagram-v2\n    state P {\n        [*] --> X\n    }\n    A : desc\n    [*] --> P";

    [Theory, MemberData(nameof(Hosts))]
    public void MoveToComposite_Into(Host host)
    {
        var source = Wrap(StateDoc, host);
        var result = MermaidSubgraphEditService.MoveToComposite(source, IsMarkdown(host) ? 1 : 0, "A", "P", IsMarkdown(host));
        AssertEdit(source, result, Wrap("stateDiagram-v2\n    state P {\n        A : desc\n        [*] --> X\n    }\n    [*] --> P", host));
    }

    [Fact]
    public void MoveToComposite_OutToTopLevel()
    {
        const string source = "stateDiagram-v2\n  state P {\n    state \"Bee\" as B\n    C\n  }";
        var result = MermaidSubgraphEditService.MoveToComposite(source, 0, "B", null);
        AssertEdit(source, result, "stateDiagram-v2\n  state P {\n    C\n  }\n  state \"Bee\" as B");
        Assert.Null(StateStatementParser.Parse(result.UpdatedSource)!.Find("B")!.ParentId);
    }

    [Fact]
    public void MoveToComposite_TransitionsElsewhere_Refused()
    {
        var result = MermaidSubgraphEditService.MoveToComposite(StateDoc, 0, "X", null);
        Assert.False(result.Success);
        Assert.Equal(MermaidSubgraphEditService.TransitionsElsewhereMessage("X", "P"), result.ErrorMessage);
    }

    [Fact]
    public void MoveToComposite_ClassLineFirst_FailsVerify()
    {
        var result = MermaidSubgraphEditService.MoveToComposite("stateDiagram-v2\n  class A hot\n  state P {\n    Q\n  }\n  A", 0, "A", "P");
        Assert.False(result.Success);
        Assert.Equal(MermaidSubgraphEditService.CantMoveStateMessage("A"), result.ErrorMessage);
    }

    [Theory]
    [InlineData("P", "Q", "Composite states can't be moved here. Edit the source.")]
    [InlineData("__start", "P", "Start and end states can't be moved")]
    [InlineData("A", "X", "Composite state 'X' not found")]
    [InlineData("Z", "P", "State 'Z' not found")]
    public void MoveToComposite_Errors(string state, string? composite, string message)
    {
        var text = StateDoc + "\n    state Q {\n        R\n    }";
        Assert.Equal(message, MermaidSubgraphEditService.MoveToComposite(text, 0, state, composite).ErrorMessage);
    }

    [Fact]
    public void MoveToComposite_AlreadyAndInlineBlock()
    {
        var already = MermaidSubgraphEditService.MoveToComposite(StateDoc, 0, "A", null);
        Assert.True(already.Success);
        Assert.Equal(MermaidSubgraphEditService.AlreadyThereSummary, already.Summary);
        var inline = MermaidSubgraphEditService.MoveToComposite("stateDiagram-v2\n  state Q {}\n  A", 0, "A", "Q");
        Assert.False(inline.Success);
    }

    [Fact]
    public void MoveToComposite_NotState() =>
        Assert.Equal(MermaidStateCanvasEditService.NotStateMessage, MermaidSubgraphEditService.MoveToComposite("graph TD\n A", 0, "A", null).ErrorMessage);

    // ---------------- fuzz ----------------

    [Property(MaxTest = 150)]
    public void Property_RandomInput_NeverThrows(NonNull<string> body, string? a, string? b, int occ, byte style)
    {
        var flow = "graph TD\n" + body.Get;
        MermaidSubgraphEditService.MoveToSubgraph(flow, 0, a!, b);
        MermaidSubgraphEditService.AddSubgraph(flow, 0, a!, new[] { a!, b! });
        MermaidSubgraphEditService.AddConnectedNode(flow, 0, a!, b!, (CanvasNodeShape)(style % 7), (CanvasEdgeStyle)(style % 4), a);
        MermaidSubgraphEditService.SetEdgeStyle(flow, 0, a!, b!, occ, (CanvasEdgeStyle)(style % 4));
        MermaidSubgraphEditService.MoveToComposite("stateDiagram-v2\n" + body.Get, 0, a!, b);
    }
}
