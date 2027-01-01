using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 <see cref="FlowchartSubgraphIndex"/>: subgraph spans (start / end lines, parent, depth, title, direction,
/// duplicate ids) and Mermaid's makeUniq membership (C13): the first subgraph to close while mentioning a node
/// wins (inner before outer, earlier before later) and top-level mentions claim nothing. Also checks that the
/// draw.io first-mention rule is still exposed unchanged for <see cref="DrawioFlowchartStructure"/>.
/// </summary>
public class FlowchartSubgraphIndexTests
{
    private static FlowchartSubgraphIndex Build(string text, bool markdown = false, int index = 0)
    {
        var lines = MarkdownFenceScanner.SplitLines(text);
        var block = MermaidElementLocator.EnumerateBlocks(text, markdown)[index];
        var model = FlowchartStatementParser.Parse(lines, block)!;
        return FlowchartSubgraphIndex.Build(model, lines);
    }

    private const string Nested =
        "flowchart LR\n" +            // 1
        "    X --> A\n" +             // 2
        "    subgraph outer [Outer]\n" + // 3
        "        direction TB\n" +    // 4
        "        A --> B\n" +         // 5
        "        subgraph inner\n" +  // 6
        "            C\n" +           // 7
        "        end\n" +             // 8
        "    end\n";                  // 9

    [Fact]
    public void Spans_HaveStartEndParentDepth()
    {
        var index = Build(Nested);
        Assert.Equal(2, index.Subgraphs.Count);
        var outer = index.Find("outer")!;
        var inner = index.Find("inner")!;
        Assert.Equal((3, 9, 0, (string?)null), (outer.StartLine, outer.EndLine, outer.Depth, outer.ParentId));
        Assert.Equal((6, 8, 1, "outer"), (inner.StartLine, inner.EndLine, inner.Depth, inner.ParentId));
        Assert.True(outer.IsClosed);
    }

    [Fact]
    public void Titles_Directions_Order()
    {
        var index = Build(Nested);
        Assert.Equal("Outer", index.Find("outer")!.Title);
        Assert.Equal("inner", index.Find("inner")!.Title);
        Assert.Equal("TB", index.Find("outer")!.Direction);
        Assert.Null(index.Find("inner")!.Direction);
        Assert.Equal(new[] { 0, 1 }, index.Subgraphs.Select(s => s.Order));
    }

    [Fact]
    public void Membership_TopLevelMentionClaimsNothing()
    {
        var index = Build(Nested);
        Assert.Equal("outer", index.Membership["A"]);
        Assert.Equal("outer", index.Membership["B"]);
        Assert.Equal("inner", index.Membership["C"]);
        Assert.Null(index.Membership["X"]);
        Assert.False(index.Membership.ContainsKey("outer"));
        Assert.False(index.Membership.ContainsKey("inner"));
    }

    [Fact]
    public void Membership_InnerClosesFirst_WinsOverEarlierOuterMention()
    {
        const string text = "graph TD\n  subgraph outer\n    A\n    subgraph inner\n      A\n    end\n  end";
        var index = Build(text);
        Assert.Equal("inner", index.Membership["A"]);
        // the draw.io export keeps its first-mention rule (outer)
        Assert.Equal("outer", index.FirstMentionMembership["A"]);
    }

    [Fact]
    public void Membership_EarlierSiblingWins()
    {
        const string text = "graph TD\n  subgraph one\n    A\n  end\n  subgraph two\n    A --> B\n  end";
        var index = Build(text);
        Assert.Equal("one", index.Membership["A"]);
        Assert.Equal("two", index.Membership["B"]);
    }

    [Fact]
    public void Membership_OuterMentionAfterInnerClosed_StillInner()
    {
        const string text = "graph TD\n  subgraph outer\n    subgraph inner\n      A\n    end\n    A --> B\n  end";
        var index = Build(text);
        Assert.Equal("inner", index.Membership["A"]);
        Assert.Equal("outer", index.Membership["B"]);
    }

    [Fact]
    public void Membership_EdgeToSubgraphId_IsNotANode()
    {
        const string text = "graph TD\n  subgraph s\n    A\n  end\n  B --> s";
        var index = Build(text);
        Assert.Equal("s", index.Membership["A"]);
        Assert.Null(index.Membership["B"]);
        Assert.False(index.Membership.ContainsKey("s"));
    }

    [Fact]
    public void Membership_HeaderLineStatements_AreTopLevel()
    {
        var index = Build("graph TD; A --> B\n  subgraph s\n    C\n  end");
        Assert.Null(index.Membership["A"]);
        Assert.Null(index.Membership["B"]);
        Assert.Equal("s", index.Membership["C"]);
    }

    [Fact]
    public void Membership_CoversEveryNode()
    {
        var index = Build(Nested);
        Assert.Equal(new[] { "A", "B", "C", "X" }, index.Membership.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void DirectMentions_ExcludeNestedSubgraphs()
    {
        var index = Build(Nested);
        Assert.Equal(new[] { "A", "B" }, index.DirectMentions["outer"]);
        Assert.Equal(new[] { "C" }, index.DirectMentions["inner"]);
    }

    [Fact]
    public void DuplicateIds_GetSuffix()
    {
        var index = Build("graph TD\n  subgraph s\n    A\n  end\n  subgraph s\n    B\n  end");
        Assert.Equal(new[] { "s", "s~2" }, index.Subgraphs.Select(s => s.Id));
        Assert.Equal("s", index.Membership["A"]);
        Assert.Equal("s~2", index.Membership["B"]);
    }

    [Theory]
    [InlineData("subgraph one [First]", "one", "First")]
    [InlineData("subgraph one[\"Quoted (x)\"]", "one", "Quoted (x)")]
    [InlineData("subgraph Plain Title", "Plain Title", "Plain Title")]
    [InlineData("subgraph \"Only quoted\"", "Only quoted", "Only quoted")]
    [InlineData("subgraph id1 [Two] %% c", "id1", "Two")]
    public void SubgraphForms_IdAndTitle(string header, string id, string title)
    {
        var index = Build("graph TD\n  " + header + "\n    A\n  end");
        var span = Assert.Single(index.Subgraphs);
        Assert.Equal(id, span.Id);
        Assert.Equal(title, span.Title);
        Assert.Equal(id, index.Membership["A"]);
    }

    [Fact]
    public void UnclosedSubgraphs_EndAtBlockEnd_InnerFirst()
    {
        var index = Build("graph TD\n  subgraph a\n    X\n    subgraph b\n      X --> Y");
        var a = index.Find("a")!;
        var b = index.Find("b")!;
        Assert.False(a.IsClosed);
        Assert.False(b.IsClosed);
        Assert.Equal(5, a.EndLine);
        Assert.Equal("b", index.Membership["X"]);
        Assert.Equal("b", index.Membership["Y"]);
    }

    [Fact]
    public void StrayEnd_IsIgnored()
    {
        var index = Build("graph TD\n  A\n  end\n  subgraph s\n    B\n  end");
        Assert.Single(index.Subgraphs);
        Assert.Null(index.Membership["A"]);
        Assert.Equal("s", index.Membership["B"]);
    }

    [Fact]
    public void Markdown_SecondFence_UsesDocumentLines()
    {
        const string md = "# T\n\n```mermaid\ngraph LR\n  Q --> R\n```\n\n```mermaid\ngraph TD\n  subgraph s\n    A\n  end\n```\n";
        var index = Build(md, markdown: true, index: 1);
        var span = index.Find("s")!;
        Assert.Equal((10, 12), (span.StartLine, span.EndLine));
    }

    [Fact]
    public void InnermostAt_Outermost_IsWithin()
    {
        var index = Build(Nested);
        Assert.Null(index.InnermostAt(2));
        Assert.Null(index.InnermostAt(3));
        Assert.Equal("outer", index.InnermostAt(5)!.Id);
        Assert.Equal("inner", index.InnermostAt(7)!.Id);
        Assert.Equal("outer", index.InnermostAt(8)!.Id);
        Assert.Equal("outer", index.Outermost("inner")!.Id);
        Assert.True(index.IsWithin("inner", "outer"));
        Assert.True(index.IsWithin("outer", "outer"));
        Assert.False(index.IsWithin("outer", "inner"));
        Assert.Null(index.Find("nope"));
        Assert.Null(index.SubgraphOf("nope"));
    }

    [Fact]
    public void ChainsAndGroups_AllClaimed()
    {
        var index = Build("graph TD\n  subgraph s\n    A & B --> C --> D\n  end\n  D --> E");
        Assert.All(new[] { "A", "B", "C", "D" }, id => Assert.Equal("s", index.Membership[id]));
        Assert.Null(index.Membership["E"]);
    }

    [Fact]
    public void CommentsAndDirectives_ClaimNothing()
    {
        var index = Build("graph TD\n  subgraph s\n    %% A --> B\n    style C fill:#f00\n    click D href \"https://x\"\n    E\n  end\n  C --> D --> A");
        Assert.Equal("s", index.Membership["E"]);
        Assert.Null(index.Membership["A"]);
        Assert.Null(index.Membership["C"]);
        Assert.Null(index.Membership["D"]);
    }

    [Fact]
    public void DrawioStructure_UsesIndex_AndKeepsFirstMentionRule()
    {
        const string text = "graph TD\n  subgraph outer\n    A\n    subgraph inner\n      A\n    end\n  end";
        var lines = MarkdownFenceScanner.SplitLines(text);
        var block = MermaidElementLocator.EnumerateBlocks(text, false)[0];
        var model = FlowchartStatementParser.Parse(lines, block)!;
        var structure = DrawioFlowchartStructure.Build(model, lines);
        Assert.Equal("outer", structure.Membership["A"]);
        Assert.Equal(new[] { "outer", "inner" }, structure.Subgraphs.Select(s => s.Id));
        Assert.Equal("outer", structure.Subgraphs[1].ParentId);
        Assert.Equal(1, structure.Subgraphs[1].Depth);
    }

    [Theory]
    [InlineData("A --> B\nsubgraph s\nB\nend", "B", "s")]
    [InlineData("subgraph s\nA\nend\nsubgraph t\nsubgraph u\nA\nend\nend", "A", "s")]
    [InlineData("subgraph t\nsubgraph u\nA\nend\nend\nsubgraph s\nA\nend", "A", "u")]
    [InlineData("subgraph t\nA\nsubgraph u\nB\nend\nend\nsubgraph s\nA\nend", "A", "t")]
    [InlineData("subgraph t\nsubgraph u\nsubgraph v\nZ\nend\nZ\nend\nZ\nend", "Z", "v")]
    [InlineData("subgraph s\nA;B\nend", "B", "s")]
    [InlineData("subgraph s\nA:::cls --> B[Label]\nend", "B", "s")]
    [InlineData("subgraph s\nend\nA --> B", "A", null)]
    public void MakeUniqMatrix(string body, string node, string? expected)
    {
        var index = Build("graph TD\n" + body);
        Assert.Equal(expected, index.Membership[node]);
    }

    [Fact]
    public void NoSubgraphs_AllTopLevel()
    {
        var index = Build("graph TD\n  A --> B");
        Assert.Empty(index.Subgraphs);
        Assert.All(index.Membership.Values, Assert.Null);
        Assert.Empty(index.FirstMentionMembership);
    }

    [Property(MaxTest = 150)]
    public void Property_RandomText_NeverThrows(NonNull<string> body)
    {
        var text = "graph TD\n" + body.Get;
        var lines = MarkdownFenceScanner.SplitLines(text);
        foreach (var block in MermaidElementLocator.EnumerateBlocks(text, false))
        {
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null) continue;
            var index = FlowchartSubgraphIndex.Build(model, lines);
            Assert.All(index.Membership.Values, v => Assert.True(v == null || index.Find(v) != null));
        }
    }

    [Property(MaxTest = 150)]
    public bool Property_RandomNesting_MembershipIsAnEnclosingSubgraphOfSomeMention(int seed)
    {
        var random = new Random(seed);
        var lines = new List<string> { "graph TD" };
        var depth = 0;
        var sub = 0;
        for (var i = 0; i < 25; i++)
        {
            switch (random.Next(4))
            {
                case 0: lines.Add(new string(' ', depth * 2 + 2) + "subgraph g" + sub++); depth++; break;
                case 1: if (depth > 0) { depth--; lines.Add(new string(' ', depth * 2 + 2) + "end"); } break;
                default: lines.Add(new string(' ', depth * 2 + 2) + "N" + random.Next(6) + " --> N" + random.Next(6)); break;
            }
        }
        while (depth-- > 0) lines.Add("  end");
        var text = string.Join("\n", lines);
        var index = Build(text);
        foreach (var (node, subgraph) in index.Membership)
        {
            if (subgraph == null) continue;
            if (!index.DirectMentions[subgraph].Contains(node)) return false;
        }
        // a node mentioned in a subgraph is never top level
        return index.DirectMentions.Values.SelectMany(v => v).All(n => index.Membership[n] != null);
    }
}
