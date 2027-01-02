using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §3.4 INDEX.md: summary, folders, catalogue with image links, backlinks, broken links, cycles, capped link graph.</summary>
public class WorkspaceMarkdownIndexBuilderTests
{
    [Fact]
    public void Build_AllSections()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("arch/payments.md", "# Payments | Core\n\n```mermaid\n%% @id checkout-flow\nflowchart TD\nA-->B\n```\n[back](../index.md)\n");
        ws.Write("index.md", "# Home\n[[payments#checkout-flow]] [gone](missing.md)\n");
        var graph = ws.Build();
        var md = WorkspaceMarkdownIndexBuilder.Build(graph, new Dictionary<string, string> { ["arch/payments.md#diagram-1"] = "arch/payments-diagram-1.svg" });

        Assert.StartsWith("# Workspace index\n\n| Documents | Diagrams |", md);
        Assert.Contains("| 2 | 1 | 3 | 0 | 1 | 1 | 0 |", md);
        Assert.Contains("### arch/", md);
        Assert.Contains("Payments \\| Core", md); // pipes escaped in cells
        Assert.Contains("`checkout-flow`", md);
        Assert.Contains("[SVG](<arch/payments-diagram-1.svg>)", md);
        Assert.Contains("## Backlinks", md);
        Assert.Contains("[arch/payments.md](<arch/payments.md>) ← [index.md](<index.md>)", md);
        Assert.Contains("| LINK001 | index.md:2 | `missing.md` |", md);
        Assert.Contains("- arch/payments.md → index.md → arch/payments.md", md);
        Assert.Contains("```mermaid\nflowchart LR\n", md);
        Assert.Contains("d0 --> d1", md);
        Assert.DoesNotContain("\r", md);
    }

    [Fact]
    public void Build_EmptyWorkspace()
    {
        var md = WorkspaceMarkdownIndexBuilder.Build(WorkspaceLinkGraph.Empty("/x"), null, "My docs");
        Assert.StartsWith("# My docs\n", md);
        Assert.Contains("_No documents._", md);
        Assert.Contains("_No broken links._", md);
        Assert.Contains("_No cycles._", md);
    }

    [Fact]
    public void LinkGraph_IsCapped_WithAMoreNote()
    {
        using var ws = new V210TempWorkspace();
        for (var i = 0; i < 8; i++) ws.Write($"d{i}.md", "# D\n");
        var graph = ws.Build();
        var chart = WorkspaceMarkdownIndexBuilder.BuildLinkGraph(graph, maxNodes: 5);
        Assert.Contains("d4[", chart);
        Assert.DoesNotContain("d5[", chart);
        Assert.Contains("…and 3 more documents not shown.", chart);
    }

    [Fact]
    public void LinkGraph_LabelsAreQuotedSafely()
    {
        // Scanned from disk: Windows-legal special characters pass through inside the quoted label.
        using var ws = new V210TempWorkspace();
        ws.Write("we'ird [x] & {y}.md", "# W\n");
        var scanned = WorkspaceMarkdownIndexBuilder.BuildLinkGraph(ws.Build());
        Assert.Contains("d0[\"we'ird [x] & {y}.md\"]", scanned);

        // In memory: '"' is illegal in Windows file names, so exercise quote/newline escaping without touching disk.
        var graph = WorkspaceLinkGraph.Empty("/x") with
        {
            Nodes = new[]
            {
                new WorkspaceGraphNode("a\"b.md", WorkspaceNodeKind.Document, "a\"b.md", null, "A", null),
                new WorkspaceGraphNode("c\r\nd.md", WorkspaceNodeKind.Document, "c\r\nd.md", null, "C", null),
            },
        };
        var chart = WorkspaceMarkdownIndexBuilder.BuildLinkGraph(graph);
        Assert.Contains("d0[\"a#quot;b.md\"]", chart);
        Assert.Contains("d1[\"c  d.md\"]", chart);
        Assert.DoesNotContain("a\"b", chart);
        Assert.DoesNotContain("\r", chart);
    }

    [Fact]
    public void LinkGraph_BackReferencesAreDotted()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("child.mmd", "graph TD\n%% @parent parent.mmd\nA\n");
        ws.Write("parent.mmd", "graph TD\nA\n");
        var chart = WorkspaceMarkdownIndexBuilder.BuildLinkGraph(ws.Build());
        Assert.Contains("d0 -.-> d1", chart);
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "[[b]]\n");
        ws.Write("b.md", "[[a]]\n");
        Assert.Equal(WorkspaceMarkdownIndexBuilder.Build(ws.Build()), WorkspaceMarkdownIndexBuilder.Build(ws.Build()));
    }
}
