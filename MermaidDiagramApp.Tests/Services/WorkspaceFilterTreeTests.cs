using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="WorkspaceExplorerService.FilterTree"/>: tokens, folder retention, purity.</summary>
public class WorkspaceFilterTreeTests
{
    private static readonly IReadOnlyList<WorkspaceTreeNode> Tree = WorkspaceIndexService.BuildTree("/ws", new[]
    {
        new WorkspaceFile("/ws/README.md", "README.md"),
        new WorkspaceFile("/ws/docs/architecture.md", "docs/architecture.md"),
        new WorkspaceFile("/ws/docs/flows.mmd", "docs/flows.mmd"),
        new WorkspaceFile("/ws/docs/adr/0001-record.md", "docs/adr/0001-record.md"),
        new WorkspaceFile("/ws/docs/adr/0002-flows.md", "docs/adr/0002-flows.md"),
        new WorkspaceFile("/ws/guides/setup.md", "guides/setup.md"),
    });

    private static List<string> Files(IReadOnlyList<WorkspaceTreeNode> nodes)
    {
        var result = new List<string>();
        void Walk(IReadOnlyList<WorkspaceTreeNode> list)
        {
            foreach (var node in list)
            {
                if (node.IsDirectory) Walk(node.Children);
                else result.Add(node.RelativePath);
            }
        }
        Walk(nodes);
        return result;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyQuery_ReturnsSameInstance(string? query)
    {
        Assert.Same(Tree, WorkspaceExplorerService.FilterTree(Tree, query));
    }

    [Fact]
    public void SingleToken_MatchesRelativePath()
    {
        Assert.Equal(new[] { "docs/flows.mmd", "docs/adr/0002-flows.md" }.OrderBy(x => x), Files(WorkspaceExplorerService.FilterTree(Tree, "flows")).OrderBy(x => x));
    }

    [Fact]
    public void CaseInsensitive()
    {
        Assert.Equal(new[] { "README.md" }, Files(WorkspaceExplorerService.FilterTree(Tree, "readme")));
        Assert.Equal(new[] { "guides/setup.md" }, Files(WorkspaceExplorerService.FilterTree(Tree, "SETUP")));
    }

    [Fact]
    public void AllTokensMustMatch()
    {
        Assert.Equal(new[] { "docs/adr/0002-flows.md" }, Files(WorkspaceExplorerService.FilterTree(Tree, "adr flows")));
        Assert.Empty(WorkspaceExplorerService.FilterTree(Tree, "adr setup"));
    }

    [Fact]
    public void TokensMatchFolderSegments()
    {
        Assert.Equal(new[] { "guides/setup.md" }, Files(WorkspaceExplorerService.FilterTree(Tree, "guides")));
    }

    [Fact]
    public void BackslashEqualsSlash()
    {
        Assert.Equal(Files(WorkspaceExplorerService.FilterTree(Tree, "docs/adr")), Files(WorkspaceExplorerService.FilterTree(Tree, "docs\\adr")));
        Assert.Equal(2, Files(WorkspaceExplorerService.FilterTree(Tree, "docs\\adr")).Count);
    }

    [Fact]
    public void MatchingFolder_KeepsAllChildren()
    {
        var result = WorkspaceExplorerService.FilterTree(Tree, "adr");
        var docs = Assert.Single(result);
        var adr = Assert.Single(docs.Children);
        Assert.Equal("adr", adr.Name);
        Assert.Equal(2, adr.Children.Count);
        Assert.Same(Tree.Single(n => n.Name == "docs").Children.Single(n => n.Name == "adr"), adr);
    }

    [Fact]
    public void ParentFolders_KeepOnlyMatchingDescendants()
    {
        var result = WorkspaceExplorerService.FilterTree(Tree, "architecture");
        var docs = Assert.Single(result);
        Assert.Equal("docs", docs.Name);
        Assert.Equal(new[] { "architecture.md" }, docs.Children.Select(c => c.Name));
    }

    [Fact]
    public void NoMatch_GivesEmpty()
    {
        Assert.Empty(WorkspaceExplorerService.FilterTree(Tree, "zzz"));
    }

    [Fact]
    public void IsPure_InputUnchanged()
    {
        var before = Files(Tree);
        WorkspaceExplorerService.FilterTree(Tree, "adr");
        WorkspaceExplorerService.FilterTree(Tree, "flows");
        Assert.Equal(before, Files(Tree));
        Assert.Equal(3, Tree.Single(n => n.Name == "docs").Children.Count);
    }

    [Fact]
    public void KeepsCountsOnNodes()
    {
        var decorated = new[] { Tree[0] with { DiagramCount = 3, BrokenLinkCount = 1 } };
        var result = WorkspaceExplorerService.FilterTree(decorated.Concat(Tree.Skip(1)).ToList(), "docs");
        Assert.Equal(3, result.Single(n => n.Name == "docs").DiagramCount);
    }

    [Fact]
    public void NullTree_GivesEmpty()
    {
        Assert.Empty(WorkspaceExplorerService.FilterTree(null!, "x"));
    }

    [Fact]
    public void ExtraWhitespaceBetweenTokens()
    {
        Assert.Equal(new[] { "docs/adr/0002-flows.md" }, Files(WorkspaceExplorerService.FilterTree(Tree, "  adr \t  0002  ")));
    }

    [Fact]
    public void ExtensionToken()
    {
        Assert.Equal(new[] { "docs/flows.mmd" }, Files(WorkspaceExplorerService.FilterTree(Tree, ".mmd")));
    }
}
