using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The pure pieces behind the v1.4.0 UI: Git badges on the Files tree, the diff rows of the Compare
/// dialog, the snippet picker's category filter / title suggestion, and the batch export page helpers.
/// </summary>
public class V140ItemsTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "v140-items");

    private static string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    private static WorkspaceTreeItem BuildTree() =>
        new(new WorkspaceTreeNode("docs", P("docs"), "docs", true, new[]
        {
            new WorkspaceTreeNode("a.md", P("docs", "a.md"), "docs/a.md", false, Array.Empty<WorkspaceTreeNode>()),
            new WorkspaceTreeNode("b.mmd", P("docs", "b.mmd"), "docs/b.mmd", false, Array.Empty<WorkspaceTreeNode>()),
            new WorkspaceTreeNode("nested", P("docs", "nested"), "docs/nested", true, new[]
            {
                new WorkspaceTreeNode("c.md", P("docs", "nested", "c.md"), "docs/nested/c.md", false, Array.Empty<WorkspaceTreeNode>())
            })
        }));

    private static GitWorkspaceStatus Status(params (string Path, GitFileStatus Status)[] files) =>
        new(Root, files.ToDictionary(f => GitWorkspaceStatusService.TryNormalizePath(f.Path)!, f => f.Status, StringComparer.OrdinalIgnoreCase));

    // ---------- Git badges ----------

    [Theory]
    [InlineData(GitFileStatus.Modified, "M", GitBadgeTone.Caution)]
    [InlineData(GitFileStatus.StagedAndModified, "M", GitBadgeTone.Caution)]
    [InlineData(GitFileStatus.Staged, "S", GitBadgeTone.Success)]
    [InlineData(GitFileStatus.Untracked, "U", GitBadgeTone.Success)]
    [InlineData(GitFileStatus.Deleted, "D", GitBadgeTone.Critical)]
    [InlineData(GitFileStatus.Renamed, "R", GitBadgeTone.Accent)]
    [InlineData(GitFileStatus.Conflicted, "!", GitBadgeTone.Critical)]
    public void Badge_MapsEveryChangedStatus(GitFileStatus status, string text, GitBadgeTone tone)
    {
        var badge = GitStatusBadge.For(status);

        Assert.Equal(text, badge.Text);
        Assert.Equal(tone, badge.Tone);
        Assert.False(string.IsNullOrWhiteSpace(badge.ToolTip));
    }

    [Fact]
    public void Badge_Unmodified_IsEmpty()
    {
        Assert.Equal(GitStatusBadge.None, GitStatusBadge.For(GitFileStatus.Unmodified));
    }

    [Fact]
    public void ApplyGitStatus_BadgesFiles_AndDotsTheirFolders()
    {
        var tree = BuildTree();
        var changed = tree.ApplyGitStatus(Status((P("docs", "nested", "c.md"), GitFileStatus.Untracked)));

        Assert.True(changed);
        var items = WorkspaceTreeItem.Flatten(new[] { tree }).ToDictionary(i => i.Name);
        Assert.Equal("U", items["c.md"].GitBadgeText);
        Assert.True(items["c.md"].HasGitStatus);
        Assert.Equal("•", items["nested"].GitBadgeText);
        Assert.Equal("•", items["docs"].GitBadgeText);
        Assert.False(items["a.md"].HasGitStatus);
        Assert.False(items["b.mmd"].HasGitStatus);
    }

    [Fact]
    public void ApplyGitStatus_ClearsBadges_AndNotifiesOnlyOnChange()
    {
        var tree = BuildTree();
        var file = tree.Children[0];
        var notifications = new List<string?>();
        file.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        tree.ApplyGitStatus(Status((file.FullPath, GitFileStatus.Modified)));
        Assert.Equal("M", file.GitBadgeText);
        Assert.Contains(nameof(WorkspaceTreeItem.GitBadgeText), notifications);
        Assert.Contains(nameof(WorkspaceTreeItem.HasGitStatus), notifications);

        notifications.Clear();
        tree.ApplyGitStatus(Status((file.FullPath, GitFileStatus.Modified)));
        Assert.Empty(notifications);

        Assert.False(tree.ApplyGitStatus(GitWorkspaceStatus.Empty));
        Assert.False(file.HasGitStatus);
        Assert.Equal(string.Empty, file.GitBadgeText);
        Assert.False(tree.HasGitStatus);
    }

    // ---------- Diff rows ----------

    private static DiffResult Diff()
    {
        var left = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line {i}"));
        var right = left.Replace("line 10", "line ten");
        return MarkdownDiffService.ComputeDiff(left, right);
    }

    [Fact]
    public void BuildRows_AllLines_WithoutContextFilter()
    {
        var diff = Diff();
        var rows = DiffRowItem.BuildRows(diff, contextLines: null);

        Assert.Equal(diff.Lines.Count, rows.Count);
        Assert.DoesNotContain(rows, r => r.IsGap);
    }

    [Fact]
    public void BuildRows_ChangesOnly_CollapsesFarUnchangedLines()
    {
        var rows = DiffRowItem.BuildRows(Diff(), contextLines: 3);

        // 6 hidden + 3 context + removed + added + 3 context + 7 hidden
        Assert.Equal(10, rows.Count);
        Assert.True(rows[0].IsGap);
        Assert.Equal(6, rows[0].HiddenLines);
        Assert.Equal("⋯ 6 unchanged lines", rows[0].Text);
        Assert.Equal("7", rows[1].LeftNumber);
        Assert.Contains(rows, r => r.Kind == DiffLineKind.Removed && r.Marker == "−" && r.Text == "line 10" && r.RightNumber == string.Empty);
        Assert.Contains(rows, r => r.Kind == DiffLineKind.Added && r.Marker == "+" && r.Text == "line ten" && r.LeftNumber == string.Empty);
        Assert.True(rows[^1].IsGap);
        Assert.Equal(7, rows[^1].HiddenLines);
    }

    [Fact]
    public void BuildRows_NoChanges_ShowsEverything()
    {
        var diff = MarkdownDiffService.ComputeDiff("a\nb", "a\nb");
        var rows = DiffRowItem.BuildRows(diff, contextLines: 3);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(string.Empty, r.Marker));
    }

    // ---------- Snippet picker ----------

    [Fact]
    public void Categories_StartWithAll_DistinctInLibraryOrder()
    {
        var snippets = SnippetLibraryService.BuiltInSnippets
            .Append(new MermaidSnippet("custom-1", "Mine", "custom", "", "graph TD", false))
            .Append(new MermaidSnippet("custom-2", "Mine 2", "Data", "", "graph TD", false))
            .ToList();

        var categories = SnippetPickerLogic.GetCategories(snippets);

        Assert.Equal(SnippetPickerLogic.AllCategories, categories[0]);
        Assert.Equal(categories.Count, categories.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(SnippetLibraryService.BuiltInSnippets[0].Category, categories[1]);
        Assert.Contains("custom", categories);
    }

    [Fact]
    public void FilterByCategory_AllOrNull_KeepsEverything_ElseMatchesIgnoringCase()
    {
        var all = SnippetLibraryService.BuiltInSnippets;
        var category = all[0].Category;

        Assert.Equal(all.Count, SnippetPickerLogic.FilterByCategory(all, null).Count);
        Assert.Equal(all.Count, SnippetPickerLogic.FilterByCategory(all, "All").Count);
        var filtered = SnippetPickerLogic.FilterByCategory(all, category.ToUpperInvariant());
        Assert.NotEmpty(filtered);
        Assert.All(filtered, s => Assert.Equal(category, s.Category));
    }

    [Fact]
    public void SnippetListItem_ShowsKind_AndFallsBackToFirstCodeLine()
    {
        var custom = new SnippetListItem(new MermaidSnippet("custom-1", "Login", "Auth", "", "\n  sequenceDiagram\n  A->>B: hi", false));
        var builtIn = new SnippetListItem(SnippetLibraryService.BuiltInSnippets[0]);

        Assert.Equal("Custom", custom.KindText);
        Assert.True(custom.IsCustom);
        Assert.Equal("sequenceDiagram", custom.Description);
        Assert.Equal("Built-in", builtIn.KindText);
        Assert.False(builtIn.IsCustom);
    }

    [Theory]
    [InlineData("flowchart LR\n  A --> B", "My flowchart")]
    [InlineData("%% comment\n\ngraph TD\nA-->B", "My flowchart")]
    [InlineData("sequenceDiagram\nA->>B: hi", "My sequence diagram")]
    [InlineData("stateDiagram-v2\n[*] --> A", "My state diagram")]
    [InlineData("erDiagram\nA ||--o{ B : has", "My ER diagram")]
    [InlineData("", "My snippet")]
    [InlineData(null, "My snippet")]
    [InlineData("not a diagram", "My snippet")]
    public void SuggestTitle_FromDiagramKeyword(string? content, string expected)
    {
        Assert.Equal(expected, SnippetPickerLogic.SuggestTitle(content));
    }

    // ---------- Batch export page helpers ----------

    [Fact]
    public void InjectBaseHref_AddsFolderUrlAfterHead()
    {
        var folder = P("docs");
        var html = BatchExportHost.InjectBaseHref("<!DOCTYPE html>\n<html>\n<head>\n<title>x</title></head><body></body></html>", folder);

        var expected = new Uri(folder + Path.DirectorySeparatorChar).AbsoluteUri;
        Assert.Contains($"<head>\n<base href=\"{expected}\">", html);
        Assert.EndsWith("/", expected);
    }

    [Fact]
    public void InjectBaseHref_NoFolder_LeavesHtmlUnchanged()
    {
        const string html = "<html><head></head></html>";
        Assert.Same(html, BatchExportHost.InjectBaseHref(html, null));
    }

    [Fact]
    public void SvgRenderPage_UsesLocalScript_OrPinnedCdn_StrictSecurity()
    {
        var local = P("mermaid.min.js");
        var withLocal = BatchExportHost.BuildSvgRenderPage(local);
        var withCdn = BatchExportHost.BuildSvgRenderPage(null);

        Assert.Contains(new Uri(local).AbsoluteUri, withLocal);
        Assert.Contains(BatchExportService.MermaidCdnUrl, withCdn);
        Assert.Contains("securityLevel: 'strict'", withLocal);
        Assert.Contains("startOnLoad: false", withLocal);
        Assert.Contains("window.__renderSvg", withLocal);
        Assert.Contains("mermaid.render(", withLocal);
    }

    [Fact]
    public void LoadMermaidScript_PrefersGivenFile()
    {
        var dir = Directory.CreateTempSubdirectory("v140-mermaid-");
        try
        {
            var script = Path.Combine(dir.FullName, "mermaid.min.js");
            File.WriteAllText(script, "/* mermaid */");

            Assert.Equal("/* mermaid */", BatchExportHost.LoadMermaidScript(script));
            Assert.Equal(script, BatchExportHost.ResolveMermaidScriptPath(script));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CreateExporter_PassesEachTasksSourceFolder()
    {
        var dir = Directory.CreateTempSubdirectory("v140-batch-");
        try
        {
            var sub = Directory.CreateDirectory(Path.Combine(dir.FullName, "sub"));
            File.WriteAllText(Path.Combine(dir.FullName, "a.md"), "# A");
            File.WriteAllText(Path.Combine(sub.FullName, "b.md"), "# B");

            var folders = new List<string?>();
            var exporter = BatchExportHost.CreateExporter(folder =>
            {
                folders.Add(folder);
                return new BatchExportRenderers();
            });

            var summary = await new BatchExportService(exporter).ExportAsync(
                new BatchExportRequest(dir.FullName, BatchExportFormat.Html, Path.Combine(dir.FullName, "out")));

            Assert.Equal(2, summary.SucceededCount);
            Assert.Contains(dir.FullName, folders);
            Assert.Contains(sub.FullName, folders);
            Assert.True(File.Exists(Path.Combine(dir.FullName, "out", "sub", "b.html")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
