using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.1 §3.3 workspace link graph over real temp folders: union of both link parsers, wiki resolution,
/// <c>#diagram-id</c> anchors, backlinks, Tarjan cycles (@parent excluded), rule ids, incremental
/// update, gitignore and navigation.
/// </summary>
public class WorkspaceLinkGraphServiceTests
{
    private const string Payments =
        "# Payments\n\n" +
        "```mermaid\n%% @id checkout-flow\nflowchart TD\n  Pay-->Done\n```\n";

    [Fact]
    public void Build_NodesAndSummary()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("arch/payments.md", Payments);
        ws.Write("flows/order.mmd", "graph LR\n  A-->B\n");
        var graph = ws.Build();

        Assert.Equal(2, graph.Summary.Documents);
        Assert.Equal(2, graph.Summary.Diagrams);
        var diagram = Assert.Single(graph.Nodes, n => n.Kind == WorkspaceNodeKind.Diagram && n.RelativePath == "arch/payments.md");
        Assert.Equal("arch/payments.md#diagram-1", diagram.Key);
        Assert.Equal("checkout-flow", diagram.DiagramId);
        Assert.Equal("Payments", Assert.Single(graph.Nodes, n => n.Key == "arch/payments.md").Title);
        Assert.Equal("order", Assert.Single(graph.Nodes, n => n.Key == "flows/order.mmd").Title);
        Assert.Equal(Path.GetFullPath(ws.Root), Path.GetFullPath(graph.RootPath));
    }

    [Fact]
    public void Links_UnionOfBothParsers_WithoutDuplicates()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("child.mmd", "graph TD\n  X-->Y\n");
        ws.Write("other.mmd", "graph TD\n  Z\n");
        ws.Write("main.mmd",
            "graph TD\n" +
            "  A-->B-->C\n" +
            "  click A \"child.mmd\"\n" +          // both parsers see this
            "  click B href other.mmd\n" +         // only the sub-diagram parser (unquoted)
            "  %% @link C -> child.mmd \"Child\"\n");
        var graph = ws.Build();

        var fromMain = graph.Edges.Where(e => e.FromDocumentKey == "main.mmd").ToList();
        Assert.Equal(3, fromMain.Count);
        Assert.Single(fromMain, e => e.Link.Line == 3);
        Assert.Contains(fromMain, e => e.Link.Syntax == CrossFileLinkSyntax.ClickHref && e.ToDocumentKey == "other.mmd");
        var directive = Assert.Single(fromMain, e => e.Link.Syntax == CrossFileLinkSyntax.LinkDirective);
        Assert.Equal("Child", directive.Link.Label);
        Assert.Equal("main.mmd#diagram-1", directive.FromKey);
        Assert.All(fromMain, e => Assert.False(e.IsBroken));
    }

    [Fact]
    public void WikiLinks_UniqueAmbiguousMissing()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("arch/payments.md", Payments);
        ws.Write("a/dup.md", "# A\n");
        ws.Write("b/dup.mmd", "graph TD\nA\n");
        ws.Write("docs/checkout.md", "# Checkout\n\n[[payments#checkout-flow|Checkout]] [[dup]] [[nowhere]]\n");
        var graph = ws.Build();

        var edges = graph.Edges.Where(e => e.FromDocumentKey == "docs/checkout.md").OrderBy(e => e.Link.Column).ToList();
        Assert.Equal(3, edges.Count);

        Assert.False(edges[0].IsBroken);
        Assert.Equal("arch/payments.md#diagram-1", edges[0].ToKey);
        Assert.Equal("checkout-flow", edges[0].Link.DiagramId);
        Assert.Equal("Checkout", edges[0].Link.Label);

        Assert.True(edges[1].IsBroken);
        var ambiguous = Assert.Single(graph.Diagnostics, d => d.RuleId == "LINK006");
        Assert.Equal(LintSeverity.Warn, ambiguous.Severity);
        Assert.Equal(BrokenLinkReason.AmbiguousWikiLink, ambiguous.Detail.Reason);
        Assert.Equal(new[] { "a/dup.md", "b/dup.mmd" }, ambiguous.Candidates);
        Assert.Equal("'dup' matches 2 files: a/dup.md, b/dup.mmd", ambiguous.Detail.Message);

        Assert.True(edges[2].IsBroken);
        var missing = Assert.Single(graph.Diagnostics, d => d.RuleId == "LINK001");
        Assert.Equal(BrokenLinkReason.FileNotFound, missing.Detail.Reason);
        Assert.Equal(LintSeverity.Error, missing.Severity);
    }

    [Fact]
    public void WikiLinks_NextToSourceWinsOverWorkspaceSearch()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("docs/payments.md", "# Local\n");
        ws.Write("arch/payments.md", "# Far\n");
        ws.Write("docs/index.md", "[[payments]]\n");
        var graph = ws.Build();
        var edge = Assert.Single(graph.Edges, e => e.FromDocumentKey == "docs/index.md");
        Assert.Equal("docs/payments.md", edge.ToDocumentKey);
        Assert.Empty(graph.Diagnostics);
    }

    [Fact]
    public void WikiLinks_ExplicitPathAndRootRelative()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("arch/payments.md", "# P\n");
        ws.Write("docs/index.md", "[[../arch/payments]] [[/arch/payments.md]] [[#top]]\n\n# Top\n");
        var graph = ws.Build();
        var edges = graph.Edges.Where(e => e.FromDocumentKey == "docs/index.md").ToList();
        Assert.Equal(3, edges.Count);
        Assert.Equal(2, edges.Count(e => e.ToDocumentKey == "arch/payments.md"));
        Assert.Contains(edges, e => e.ToDocumentKey == "docs/index.md");
        Assert.Empty(graph.Diagnostics);
    }

    [Fact]
    public void DiagramIdAnchors_ResolveOrReportLink003()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("payments.mmd", "%% @id pay\ngraph TD\nA\n");
        ws.Write("index.md", "[ok](payments.mmd#pay) [bad](payments.mmd#nope) [diag](payments.mmd#diagram-3)\n");
        var graph = ws.Build();

        var ok = Assert.Single(graph.Edges, e => e.Link.RawTarget == "payments.mmd#pay");
        Assert.Equal("payments.mmd#diagram-1", ok.ToKey);
        Assert.Equal("pay", ok.Link.DiagramId);

        var link003 = graph.Diagnostics.Where(d => d.RuleId == "LINK003").ToList();
        Assert.Equal(2, link003.Count);
        Assert.Contains(link003, d => d.Detail.Reason == BrokenLinkReason.DiagramIdNotFound && d.Detail.Message == "No diagram with id '#nope' in payments.mmd");
        Assert.Contains(link003, d => d.Detail.Reason == BrokenLinkReason.DiagramNotFound);
    }

    [Fact]
    public void HeadingAnchors_StillWork_AndMissingHeadingIsLink002()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("guide.md", "# Guide\n\n## Set up\n");
        ws.Write("index.md", "[a](guide.md#set-up) [b](guide.md#missing) [c](guide.md#L99)\n");
        var graph = ws.Build();
        var link002 = graph.Diagnostics.Where(d => d.RuleId == "LINK002").ToList();
        Assert.Equal(2, link002.Count);
        Assert.Contains(link002, d => d.Detail.Reason == BrokenLinkReason.AnchorNotFound && d.Detail.Message == "No heading '#missing' in guide.md");
        Assert.Contains(link002, d => d.Detail.Reason == BrokenLinkReason.LineOutOfRange);
    }

    [Fact]
    public void RuleIds_ForBlockedAndExternal()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("index.md", "[x](javascript:alert(1)) [y](../outside.md) [z](https://example.com/) [p](notes.txt)\n");
        var graph = ws.Build();
        Assert.Equal(1, graph.Summary.ExternalLinks);
        Assert.Equal(2, graph.Diagnostics.Count(d => d.RuleId == "LINK004"));
        var unsupported = Assert.Single(graph.Diagnostics, d => d.RuleId == "LINK007");
        Assert.Equal(LintSeverity.Info, unsupported.Severity);
        Assert.Equal(3, graph.Summary.Broken);
    }

    [Fact]
    public void Backlinks_GroupedByTargetDocument()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("target.md", "# T\n");
        ws.Write("a.md", "[t](target.md)\n");
        ws.Write("b.md", "[[target]]\n[t](target.md#t)\n");
        var graph = ws.Build();
        var back = graph.Backlinks["target.md"];
        Assert.Equal(new[] { "a.md", "b.md", "b.md" }, back.Select(e => e.FromDocumentKey));
        Assert.False(graph.Backlinks.ContainsKey("a.md"));
    }

    [Fact]
    public void Cycles_TwoCycleIsLink005WithPath()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "[b](b.md)\n");
        ws.Write("b.md", "\n[a](a.md)\n");
        var graph = ws.Build();
        var cycle = Assert.Single(graph.Diagnostics, d => d.RuleId == "LINK005");
        Assert.Equal(LintSeverity.Warn, cycle.Severity);
        Assert.Equal(new[] { "a.md", "b.md", "a.md" }, cycle.CyclePath);
        Assert.Equal("Cycle: a.md → b.md → a.md", cycle.Detail.Message);
        Assert.Equal(BrokenLinkReason.CyclicReference, cycle.Detail.Reason);
        Assert.Equal(1, cycle.Detail.Line);
        Assert.Equal(1, graph.Summary.Cycles);
    }

    [Fact]
    public void Cycles_ThreeCycle_ShortestPath()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "[b](b.md)\n");
        ws.Write("b.md", "[c](c.md)\n");
        ws.Write("c.md", "[a](a.md)\n");
        var graph = ws.Build();
        var cycle = Assert.Single(graph.Diagnostics, d => d.RuleId == "LINK005");
        Assert.Equal(new[] { "a.md", "b.md", "c.md", "a.md" }, cycle.CyclePath);
    }

    [Fact]
    public void Cycles_SelfAnchorIsNotACycle()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "# Top\n[top](#top) [self](a.md#top)\n");
        var graph = ws.Build();
        Assert.Empty(graph.Diagnostics);
        Assert.Equal(0, graph.Summary.Cycles);
    }

    [Fact]
    public void Cycles_ParentBackReferenceIsExcluded()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("system.mmd", "graph TD\n  Pay\n  click Pay \"payments.mmd\"\n");
        ws.Write("payments.mmd", "graph TD\n  %% @parent system.mmd \"System\"\n  A-->B\n");
        var graph = ws.Build();
        var parent = Assert.Single(graph.Edges, e => e.Link.Syntax == CrossFileLinkSyntax.ParentDirective);
        Assert.True(parent.IsBackReference);
        Assert.Equal("system.mmd", parent.ToDocumentKey);
        Assert.DoesNotContain(graph.Diagnostics, d => d.RuleId == "LINK005");
    }

    [Fact]
    public void Orphans_CountedAlways_ReportedOnlyWhenEnabled()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "[b](b.md)\n");
        ws.Write("b.md", "# B\n");
        ws.Write("lonely.md", "# L\n");
        Assert.Equal(1, ws.Build().Summary.OrphanDocuments);
        Assert.DoesNotContain(ws.Build().Diagnostics, d => d.RuleId == "LINK008");

        var reported = Assert.Single(ws.Build(reportOrphans: true).Diagnostics, d => d.RuleId == "LINK008");
        Assert.Equal("lonely.md", reported.Detail.SourceRelativePath);
        Assert.Equal(LintSeverity.Info, reported.Severity);
    }

    [Fact]
    public void GitIgnore_IsRespected()
    {
        using var ws = new V210TempWorkspace();
        ws.Write(".gitignore", "ignored/\n");
        ws.Write("ignored/hidden.md", "[x](missing.md)\n");
        ws.Write("index.md", "# I\n");
        var graph = ws.Build();
        Assert.Equal(1, graph.Summary.Documents);
        Assert.Empty(graph.Diagnostics);

        var all = ws.Build(options: new WorkspaceExplorerOptions { RespectGitIgnore = false });
        Assert.Equal(2, all.Summary.Documents);
        Assert.Single(all.Diagnostics, d => d.RuleId == "LINK001");
    }

    [Fact]
    public void Update_ReparsesOneFile()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("target.md", "# T\n");
        var index = ws.Write("index.md", "[t](target.md)\n");
        var service = ws.CreateService();
        var graph = service.BuildAsync(ws.Root, null, null, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Empty(graph.Diagnostics);

        var broken = service.Update(graph, index, "[t](missing.md)\n");
        Assert.Single(broken.Diagnostics, d => d.RuleId == "LINK001");
        Assert.Equal(2, broken.Summary.Documents);

        var added = service.Update(broken, ws.Path_("new.md"), "[[target]]\n");
        Assert.Equal(3, added.Summary.Documents);
        Assert.Contains(added.Edges, e => e.FromDocumentKey == "new.md" && e.ToDocumentKey == "target.md");

        var removed = service.Update(added, ws.Path_("new.md"), null);
        Assert.Equal(2, removed.Summary.Documents);
        Assert.Same(removed, service.Update(removed, Path.Combine(Path.GetTempPath(), "elsewhere.md"), "x"));
        Assert.Same(removed, service.Update(removed, ws.Path_("notes.txt"), "x"));
    }

    [Fact]
    public void ResolveForNavigation_WikiIdAndPath()
    {
        using var ws = new V210TempWorkspace();
        var payments = ws.Write("arch/payments.md", Payments);
        var index = ws.Write("docs/index.md", "# Index\n\n## Part\n");
        var service = ws.CreateService();
        var graph = service.BuildAsync(ws.Root, null, null, CancellationToken.None).GetAwaiter().GetResult();

        var wiki = service.ResolveForNavigation(graph, index, "wiki:payments%23checkout-flow")!;
        Assert.Equal(payments, wiki.FullPath);
        Assert.Equal(0, wiki.DiagramIndex);
        Assert.Equal("checkout-flow", wiki.DiagramId);
        Assert.Equal(4, wiki.Line);

        var local = service.ResolveForNavigation(graph, index, "#part")!;
        Assert.Equal(index, local.FullPath);
        Assert.Equal(3, local.Line);

        var byId = service.ResolveForNavigation(graph, index, "../arch/payments.md#checkout-flow")!;
        Assert.Equal(0, byId.DiagramIndex);

        Assert.Null(service.ResolveForNavigation(graph, index, "https://example.com"));
        Assert.Null(service.ResolveForNavigation(graph, index, "wiki:nowhere"));
        Assert.Null(service.ResolveForNavigation(graph, index, ""));
    }

    [Fact]
    public void Progress_ReportsPhases_AndCancellationThrows()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "# A\n");
        var phases = new List<string>();
        var service = ws.CreateService();
        service.BuildAsync(ws.Root, null, new SyncProgress(p => phases.Add(p.Phase)), CancellationToken.None).GetAwaiter().GetResult();
        Assert.Contains("parse", phases);
        Assert.Contains("resolve", phases);
        Assert.Equal("validate", phases[^1]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => service.BuildAsync(ws.Root, null, null, cts.Token).GetAwaiter().GetResult());
    }

    [Fact]
    public void Build_BlankRootIsEmpty()
    {
        using var ws = new V210TempWorkspace();
        var graph = ws.CreateService().BuildAsync("  ", null, null, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Empty(graph.Nodes);
    }

    [Theory]
    [InlineData(BrokenLinkReason.FileNotFound, "LINK001")]
    [InlineData(BrokenLinkReason.AnchorNotFound, "LINK002")]
    [InlineData(BrokenLinkReason.LineOutOfRange, "LINK002")]
    [InlineData(BrokenLinkReason.DiagramNotFound, "LINK003")]
    [InlineData(BrokenLinkReason.DiagramIdNotFound, "LINK003")]
    [InlineData(BrokenLinkReason.OutsideWorkspace, "LINK004")]
    [InlineData(BrokenLinkReason.BlockedScheme, "LINK004")]
    [InlineData(BrokenLinkReason.InvalidPath, "LINK004")]
    [InlineData(BrokenLinkReason.CyclicReference, "LINK005")]
    [InlineData(BrokenLinkReason.AmbiguousWikiLink, "LINK006")]
    [InlineData(BrokenLinkReason.UnsupportedFileType, "LINK007")]
    public void RuleMapping(BrokenLinkReason reason, string rule) => Assert.Equal(rule, WorkspaceLinkRules.ForReason(reason));

    [Fact]
    public void RuleCatalog_IsStable()
    {
        Assert.Equal(new[] { "LINK001", "LINK002", "LINK003", "LINK004", "LINK005", "LINK006", "LINK007", "LINK008" }, WorkspaceLinkRules.All);
        Assert.All(WorkspaceLinkRules.All, id =>
        {
            Assert.NotEqual(id, WorkspaceLinkRules.Name(id));
            Assert.NotEqual(id, WorkspaceLinkRules.Description(id));
        });
    }

    private sealed class SyncProgress : IProgress<WorkspaceScanProgress>
    {
        private readonly Action<WorkspaceScanProgress> _action;
        public SyncProgress(Action<WorkspaceScanProgress> action) => _action = action;
        public void Report(WorkspaceScanProgress value) => _action(value);
    }
}
