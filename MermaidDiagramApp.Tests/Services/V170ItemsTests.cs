using System.ComponentModel;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The pure pieces behind the v1.7.0 UI: Workspace Explorer badges and Broken links rows, the
/// Explorer status line and preview navigation guard, and the Modern Diagram Studio items.
/// </summary>
public class V170ItemsTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "v170-items");

    private static string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    private static WorkspaceTreeNode File(string relative, int diagrams = 0, int broken = 0) =>
        new(Path.GetFileName(relative), P(relative.Split('/')), relative, false, Array.Empty<WorkspaceTreeNode>())
        {
            DiagramCount = diagrams,
            BrokenLinkCount = broken
        };

    private static WorkspaceTreeNode Tree() =>
        new("docs", P("docs"), "docs", true, new[]
        {
            File("docs/architecture.md", diagrams: 3, broken: 2),
            File("docs/flows.mmd", diagrams: 1),
            File("docs/readme.md")
        })
        {
            DiagramCount = 4,
            BrokenLinkCount = 2
        };

    // ---------- WorkspaceTreeItem badges ----------

    [Fact]
    public void TreeItem_FileWithDiagramsAndBrokenLinks_ShowsPillAndGlyph()
    {
        var item = new WorkspaceTreeItem(Tree()).Children[0];

        Assert.Equal(3, item.DiagramCount);
        Assert.Equal("3", item.DiagramCountText);
        Assert.Equal(Visibility.Visible, item.DiagramBadgeVisibility);
        Assert.Equal(Visibility.Collapsed, item.FolderDiagramCountVisibility);
        Assert.Equal(Visibility.Visible, item.BrokenLinkVisibility);
        Assert.Equal("2 broken links", item.BrokenLinkAccessibleName);
        Assert.Equal("3 diagrams, 2 broken links", item.BadgeAccessibleName);
        Assert.Equal("architecture.md, 3 diagrams, 2 broken links", item.AccessibleName);
    }

    [Fact]
    public void TreeItem_FileWithoutDiagrams_HasNoBadges()
    {
        var item = new WorkspaceTreeItem(Tree()).Children[2];

        Assert.Equal(string.Empty, item.DiagramCountText);
        Assert.Equal(Visibility.Collapsed, item.DiagramBadgeVisibility);
        Assert.Equal(Visibility.Collapsed, item.BrokenLinkVisibility);
        Assert.Equal(string.Empty, item.BadgeAccessibleName);
        Assert.Equal("readme.md", item.AccessibleName);
    }

    [Fact]
    public void TreeItem_Folder_ShowsTotalAsSecondaryText_NotPillOrGlyph()
    {
        var folder = new WorkspaceTreeItem(Tree());

        Assert.Equal("4", folder.DiagramCountText);
        Assert.Equal(Visibility.Collapsed, folder.DiagramBadgeVisibility);
        Assert.Equal(Visibility.Visible, folder.FolderDiagramCountVisibility);
        Assert.Equal(Visibility.Collapsed, folder.BrokenLinkVisibility);
        Assert.Equal("Folder docs, 4 diagrams", folder.AccessibleName);
    }

    [Fact]
    public void TreeItem_ShowDiagramCountsOff_HidesCountBadges_KeepsBrokenGlyph()
    {
        var folder = new WorkspaceTreeItem(Tree(), showDiagramCounts: false);
        var file = folder.Children[0];

        Assert.Equal(Visibility.Collapsed, folder.FolderDiagramCountVisibility);
        Assert.Equal(Visibility.Collapsed, file.DiagramBadgeVisibility);
        Assert.Equal(Visibility.Visible, file.BrokenLinkVisibility);
        Assert.Equal("2 broken links", file.BadgeAccessibleName);

        folder.SetShowDiagramCounts(true);
        Assert.Equal(Visibility.Visible, folder.FolderDiagramCountVisibility);
        Assert.Equal(Visibility.Visible, file.DiagramBadgeVisibility);
    }

    [Fact]
    public void TreeItem_ApplyCounts_NotifiesBadgeProperties_OnlyOnChange()
    {
        var item = new WorkspaceTreeItem(Tree()).Children[2];
        var notifications = new List<string?>();
        ((INotifyPropertyChanged)item).PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        Assert.True(item.ApplyCounts(2, 1));
        Assert.Equal("2", item.DiagramCountText);
        Assert.Equal(Visibility.Visible, item.BrokenLinkVisibility);
        Assert.Contains(nameof(WorkspaceTreeItem.DiagramCountText), notifications);
        Assert.Contains(nameof(WorkspaceTreeItem.DiagramBadgeVisibility), notifications);
        Assert.Contains(nameof(WorkspaceTreeItem.BrokenLinkVisibility), notifications);
        Assert.Contains(nameof(WorkspaceTreeItem.BadgeAccessibleName), notifications);

        notifications.Clear();
        Assert.False(item.ApplyCounts(2, 1));
        Assert.Empty(notifications);

        Assert.True(item.ApplyCounts(-5, -1));
        Assert.Equal(0, item.DiagramCount);
        Assert.Equal(0, item.BrokenLinkCount);
    }

    [Fact]
    public void TreeItem_PositionalConstructor_StillWorks_ForV16Callers()
    {
        var plain = new WorkspaceTreeItem(new WorkspaceTreeNode("a.md", P("a.md"), "a.md", false, Array.Empty<WorkspaceTreeNode>()));
        Assert.Equal(0, plain.DiagramCount);
        Assert.Equal("a.md", plain.AccessibleName);
    }

    // ---------- BrokenLinkItem ----------

    [Fact]
    public void BrokenLinkItem_FormatsLocationTargetAndReason()
    {
        var diagnostic = new BrokenLinkDiagnostic("docs/architecture.md", P("docs", "architecture.md"), 42, 5, "adr/0009.md",
            BrokenLinkReason.FileNotFound, "File not found: adr/0009.md");
        var item = new BrokenLinkItem(diagnostic);

        Assert.Equal("docs/architecture.md:42", item.Location);
        Assert.Equal("adr/0009.md", item.Target);
        Assert.Equal("File not found: adr/0009.md", item.ReasonText);
        Assert.Equal(42, item.Line);
        Assert.Equal(P("docs", "architecture.md"), item.FullPath);
        Assert.Equal("Broken link in docs/architecture.md:42: adr/0009.md. File not found: adr/0009.md", item.AccessibleName);
    }

    [Fact]
    public void BrokenLinkItem_WithoutMessage_UsesReasonInPlainWords()
    {
        var item = new BrokenLinkItem(new BrokenLinkDiagnostic("a.md", P("a.md"), 7, 1, "../secret.md", BrokenLinkReason.OutsideWorkspace, ""));
        Assert.Equal("Outside the workspace", item.ReasonText);
    }

    [Theory]
    [InlineData(0, "Broken links")]
    [InlineData(1, "Broken links (1)")]
    [InlineData(2, "Broken links (2)")]
    public void BrokenLinkItem_HeaderText(int count, string expected) => Assert.Equal(expected, BrokenLinkItem.HeaderText(count));

    // ---------- WorkspaceExplorerDisplay ----------

    private static WorkspaceExplorerSnapshot Snapshot(int files, int diagrams, DateTimeOffset scannedAt, bool truncated = false) =>
        new(Root, Array.Empty<WorkspaceTreeNode>(),
            Enumerable.Range(0, files).Select(i => new WorkspaceFile(P($"f{i}.md"), $"f{i}.md")).ToArray(),
            new Dictionary<string, int> { ["a.md"] = diagrams },
            Array.Empty<CrossFileLink>(), Array.Empty<BrokenLinkDiagnostic>(), 0, truncated, scannedAt);

    [Fact]
    public void StatusText_MatchesSpecFormat()
    {
        var now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var text = WorkspaceExplorerDisplay.StatusText(Snapshot(1204, 87, now.AddSeconds(-2)), now, respectGitIgnore: false);
        Assert.Equal("1,204 files · 87 diagrams · indexed 2 s ago", text);
    }

    [Fact]
    public void StatusText_GitIgnoreAndTruncationNotes()
    {
        var now = DateTimeOffset.UtcNow;
        var text = WorkspaceExplorerDisplay.StatusText(Snapshot(1, 1, now, truncated: true), now, respectGitIgnore: true);
        Assert.Equal("1 file (gitignored skipped) · 1 diagram · indexed just now · showing the first 1", text);
        Assert.Equal(string.Empty, WorkspaceExplorerDisplay.StatusText(null, now, true));
    }

    [Theory]
    [InlineData(0.5, "just now")]
    [InlineData(2, "2 s ago")]
    [InlineData(90, "1 min ago")]
    [InlineData(7200, "2 h ago")]
    [InlineData(200000, "2 d ago")]
    public void Age_IsShort(double seconds, string expected) =>
        Assert.Equal(expected, WorkspaceExplorerDisplay.Age(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData("https://appassets/UnifiedRenderer.html", true)]
    [InlineData("https://appassets/UnifiedRenderer.html?mermaid=local&v=13", true)]
    [InlineData("https://APPASSETS/UnifiedRenderer.html#x", true)]
    [InlineData("http://appassets/UnifiedRenderer.html", false)]
    [InlineData("https://appassets/other.md", false)]
    [InlineData("https://appassets/UnifiedRenderer.html.evil", false)]
    [InlineData("https://evil.example/UnifiedRenderer.html", false)]
    [InlineData("https://appassets.evil.example/UnifiedRenderer.html", false)]
    [InlineData("file:///C:/UnifiedRenderer.html", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("about:blank", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRendererPage_AllowsOnlyTheRendererPage(string? uri, bool expected) =>
        Assert.Equal(expected, WorkspaceExplorerDisplay.IsRendererPage(uri, "appassets", "/UnifiedRenderer.html"));

    [Fact]
    public void DescribeForLog_HasNoPathOrQuery()
    {
        Assert.Equal("https / example.com", WorkspaceExplorerDisplay.DescribeForLog("https://example.com/secret/path?token=abc"));
        Assert.Equal("javascript", WorkspaceExplorerDisplay.DescribeForLog("javascript:alert(document.cookie)"));
        Assert.Equal("(unparsable)", WorkspaceExplorerDisplay.DescribeForLog("not a uri"));
    }

    [Fact]
    public void FirstFile_IsDepthFirst_AndIndexByPathCoversEveryNode()
    {
        var tree = new[] { Tree() };
        Assert.Equal("docs/architecture.md", WorkspaceExplorerDisplay.FirstFile(tree)?.RelativePath);
        Assert.Null(WorkspaceExplorerDisplay.FirstFile(Array.Empty<WorkspaceTreeNode>()));

        var map = WorkspaceExplorerDisplay.IndexByPath(tree);
        Assert.Equal(4, map.Count);
        Assert.Equal(3, map[P("docs", "architecture.md").ToUpperInvariant()].DiagramCount);
    }

    // ---------- Studio items ----------

    [Fact]
    public void StudioTemplateItem_ExposesPlainProperties()
    {
        var template = ModernDiagramStudioService.GetTemplates(StudioDiagramKind.Kanban).First();
        var item = new StudioTemplateItem(template);

        Assert.Equal(template.Title, item.Title);
        Assert.Equal("Kanban · kanban", item.KindLabel);
        Assert.Equal(template.Description, item.Description);
        Assert.Equal(template.Code, item.Code);
        Assert.Contains("Kanban template", item.AccessibleName);
    }

    [Fact]
    public void StudioIconItem_PreviewsTheFirstSnippetLine()
    {
        var group = ModernDiagramStudioService.GetIcons().First(i => i.Snippet.Contains('\n'));
        var item = new StudioIconItem(group);
        Assert.EndsWith(" …", item.SnippetPreview);
        Assert.DoesNotContain("\n", item.SnippetPreview);

        var server = new StudioIconItem(ModernDiagramStudioService.GetIcons().First(i => i.Id == "arch-service-server"));
        Assert.Equal("Architecture icons", server.CategoryLabel);
        Assert.Equal(server.Snippet, server.SnippetPreview);
        Assert.StartsWith("Server service: inserts service server_svc(server)", server.AccessibleName);
    }

    [Fact]
    public void StudioSnippetItem_AndCategories()
    {
        var definition = ModernDiagramStudioService.GetSnippetDefinitions(StudioDiagramKind.Timeline).First();
        var item = new StudioSnippetItem(definition);
        Assert.Equal("Timeline", item.KindLabel);
        Assert.EndsWith(definition.Parameters.Count == 1 ? "1 field" : "fields", item.FieldCountText);

        var categories = StudioCategoryItem.CreateAll();
        Assert.Equal(7, categories.Count);
        Assert.Null(categories[0].Kind);
        Assert.Equal("All", categories[0].Label);
        Assert.Equal("Architecture", categories[1].Label);
    }

    [Fact]
    public void StudioDisplay_DescribeInsert_UsesPlannerSentences()
    {
        var doc = "# Title\n\nSome text\n";
        var template = ModernDiagramStudioService.GetTemplates(StudioDiagramKind.Timeline).First().Code;

        var plan = MermaidInsertionPlanner.PlanInsert(doc, true, 3, 1, template, true);
        Assert.True(plan.Success);
        Assert.Equal(plan.Description, StudioDisplay.DescribeInsert(plan));
        Assert.Contains("```mermaid fence", StudioDisplay.DescribeInsert(plan));

        var refused = MermaidInsertionPlanner.PlanInsert("```mermaid\nflowchart TD\nA-->B\n```\n", true, 2, 1, template, true);
        Assert.False(refused.Success);
        Assert.Equal(MermaidInsertionPlanner.InsideDiagramMessage, StudioDisplay.DescribeInsert(refused));

        Assert.Equal("This snippet needs a packet diagram; it will be inserted as a new diagram",
            StudioDisplay.DescribeInsert(plan, StudioDiagramKind.Packet, insertedAsNewDiagram: true));
        Assert.Equal("This snippet needs an architecture diagram; it will be inserted as a new diagram",
            StudioDisplay.DescribeInsert(plan, StudioDiagramKind.Architecture, insertedAsNewDiagram: true));
        Assert.Equal("Open a document to insert into the editor", StudioDisplay.DescribeInsert(null));
    }

    [Fact]
    public void StudioDisplay_IconPackNote_IsTheC15Text() =>
        Assert.Equal("Architecture diagrams use Mermaid's 5 built-in icons. Icon packs (logos:…) aren't bundled.", StudioDisplay.IconPackNote);
}
