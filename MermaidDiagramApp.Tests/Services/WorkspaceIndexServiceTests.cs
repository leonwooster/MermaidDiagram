using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Workspace folder indexing (extensions, ignored folders, relative paths), the Files tree order,
/// Quick Open fuzzy ranking and Search in Workspace (1-based lines and columns, case sensitivity,
/// size and result caps). File-system tests use a fresh temp folder that is deleted afterwards.
/// </summary>
public sealed class WorkspaceIndexServiceTests : IDisposable
{
    private readonly string _root;

    public WorkspaceIndexServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mdws-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup
        }
    }

    private string Write(string relativePath, string content = "")
    {
        var path = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    // ---------- Indexing ----------

    [Fact]
    public void IndexFiles_FindsSupportedFilesRecursively_WithRelativePaths()
    {
        Write("README.md");
        Write("docs/guide.md");
        Write("docs/diagrams/flow.mmd");
        Write("docs/diagrams/seq.mermaid");
        Write("notes.markdown");

        var files = WorkspaceIndexService.IndexFiles(_root);

        Assert.Equal(
            new[] { "docs/diagrams/flow.mmd", "docs/diagrams/seq.mermaid", "docs/guide.md", "notes.markdown", "README.md" },
            files.Select(f => f.RelativePath).ToArray());
        Assert.All(files, f => Assert.True(File.Exists(f.FullPath)));
        Assert.Equal("flow.mmd", files[0].Name);
    }

    [Fact]
    public void IndexFiles_SkipsUnsupportedExtensions()
    {
        Write("a.md");
        Write("b.txt");
        Write("c.mmdx");
        Write("d.png");
        Write("e.MD");

        var files = WorkspaceIndexService.IndexFiles(_root).Select(f => f.RelativePath).ToArray();

        Assert.Equal(new[] { "a.md", "e.MD" }, files);
    }

    [Theory]
    [InlineData(".git")]
    [InlineData("node_modules")]
    [InlineData("bin")]
    [InlineData("obj")]
    [InlineData(".vs")]
    [InlineData("Node_Modules")]
    public void IndexFiles_SkipsIgnoredFolders(string folder)
    {
        Write("keep.md");
        Write($"{folder}/skip.md");
        Write($"src/{folder}/deep/skip.mmd");

        var files = WorkspaceIndexService.IndexFiles(_root).Select(f => f.RelativePath).ToArray();

        Assert.Equal(new[] { "keep.md" }, files);
    }

    [Fact]
    public void IndexFiles_MissingFolder_IsEmpty()
    {
        Assert.Empty(WorkspaceIndexService.IndexFiles(Path.Combine(_root, "does-not-exist")));
        Assert.Empty(WorkspaceIndexService.IndexFiles(""));
    }

    [Fact]
    public void IndexFiles_RespectsMaxFiles()
    {
        for (var i = 0; i < 10; i++) Write($"f{i}.md");

        Assert.Equal(4, WorkspaceIndexService.IndexFiles(_root, maxFiles: 4).Count);
    }

    [Fact]
    public void IndexFiles_HonoursCancellation()
    {
        Write("a.md");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => WorkspaceIndexService.IndexFiles(_root, cancellationToken: cts.Token));
    }

    [Theory]
    [InlineData("x.md", true)]
    [InlineData("x.MMD", true)]
    [InlineData("x.mermaid", true)]
    [InlineData("x.markdown", true)]
    [InlineData("x.txt", false)]
    [InlineData("x", false)]
    [InlineData(null, false)]
    public void IsSupportedFile(string? path, bool expected)
    {
        Assert.Equal(expected, WorkspaceIndexService.IsSupportedFile(path));
    }

    // ---------- Tree ----------

    [Fact]
    public void BuildTree_FoldersFirst_ThenFiles_Alphabetically()
    {
        Write("zeta.md");
        Write("Alpha.md");
        Write("docs/b.md");
        Write("docs/A.mmd");
        Write("assets/x.md");
        Write("empty/readme.txt"); // no supported files: folder left out

        var files = WorkspaceIndexService.IndexFiles(_root);
        var tree = WorkspaceIndexService.BuildTree(_root, files);

        Assert.Equal(new[] { "assets", "docs", "Alpha.md", "zeta.md" }, tree.Select(n => n.Name).ToArray());
        Assert.True(tree[0].IsDirectory);
        Assert.True(tree[1].IsDirectory);
        Assert.False(tree[2].IsDirectory);

        var docs = tree[1];
        Assert.Equal("docs", docs.RelativePath);
        Assert.Equal(new[] { "A.mmd", "b.md" }, docs.Children.Select(n => n.Name).ToArray());
        Assert.Equal("docs/A.mmd", docs.Children[0].RelativePath);
        Assert.Equal(Path.Combine(_root, "docs"), docs.FullPath);
    }

    [Fact]
    public void BuildTree_NestedFolders()
    {
        Write("a/b/c/deep.md");

        var tree = WorkspaceIndexService.BuildTree(_root, WorkspaceIndexService.IndexFiles(_root));

        var a = Assert.Single(tree);
        var b = Assert.Single(a.Children);
        var c = Assert.Single(b.Children);
        var file = Assert.Single(c.Children);
        Assert.Equal("a/b/c", c.RelativePath);
        Assert.Equal("deep.md", file.Name);
        Assert.Empty(file.Children);
    }

    // ---------- Fuzzy scoring ----------

    [Fact]
    public void FuzzyScore_RequiresCharactersInOrder()
    {
        Assert.NotNull(WorkspaceIndexService.FuzzyScore("rdm", "readme.md"));
        Assert.Null(WorkspaceIndexService.FuzzyScore("mdr", "readme.md"));
        Assert.Null(WorkspaceIndexService.FuzzyScore("xyz", "readme.md"));
    }

    [Fact]
    public void FuzzyScore_IsCaseInsensitive_AndEmptyQueryMatches()
    {
        Assert.NotNull(WorkspaceIndexService.FuzzyScore("README", "readme.md"));
        Assert.Equal(0, WorkspaceIndexService.FuzzyScore("", "anything"));
        Assert.Null(WorkspaceIndexService.FuzzyScore("a", ""));
    }

    [Fact]
    public void FuzzyScore_PrefersPrefixAndConsecutiveMatches()
    {
        var prefix = WorkspaceIndexService.FuzzyScore("guide", "guide.md")!.Value;
        var inside = WorkspaceIndexService.FuzzyScore("guide", "userguide.md")!.Value;
        var scattered = WorkspaceIndexService.FuzzyScore("guide", "g-u-i-d-e.md")!.Value;

        Assert.True(prefix > inside, $"prefix {prefix} should beat inside {inside}");
        Assert.True(inside > scattered, $"contiguous {inside} should beat scattered {scattered}");
    }

    [Fact]
    public void FuzzyScore_PrefersWordStarts()
    {
        var wordStarts = WorkspaceIndexService.FuzzyScore("sd", "sequence-diagram.mmd")!.Value;
        var middle = WorkspaceIndexService.FuzzyScore("sd", "misdone.mmd")!.Value;

        Assert.True(wordStarts > middle);
    }

    // ---------- Quick Open ranking ----------

    private static QuickOpenCandidate WorkspaceCandidate(string relative) =>
        new(Path.GetFileName(relative), relative, "/ws/" + relative);

    [Fact]
    public void RankQuickOpen_BestFileNameMatchFirst()
    {
        var candidates = new[]
        {
            WorkspaceCandidate("docs/architecture/overview.md"),
            WorkspaceCandidate("docs/api/readme.md"),
            WorkspaceCandidate("readme.md"),
            WorkspaceCandidate("src/reader/model.mmd")
        };

        var ranked = WorkspaceIndexService.RankQuickOpen("readme", candidates);

        Assert.Equal("readme.md", ranked[0].Candidate.Detail);
        Assert.Equal("docs/api/readme.md", ranked[1].Candidate.Detail);
        Assert.DoesNotContain(ranked, m => m.Candidate.Detail == "docs/architecture/overview.md");
    }

    [Fact]
    public void RankQuickOpen_MatchesAcrossPathSegments()
    {
        var candidates = new[] { WorkspaceCandidate("docs/api/index.md"), WorkspaceCandidate("notes/todo.md") };

        var ranked = WorkspaceIndexService.RankQuickOpen("docapi", candidates);

        Assert.Equal("docs/api/index.md", Assert.Single(ranked).Candidate.Detail);
    }

    [Fact]
    public void RankQuickOpen_EmptyQuery_OpenTabsFirst_ThenAlphabetical()
    {
        var tabId = Guid.NewGuid();
        var candidates = new[]
        {
            WorkspaceCandidate("b.md"),
            WorkspaceCandidate("a.md"),
            new QuickOpenCandidate("z.md", "z.md", "/ws/z.md", tabId)
        };

        var ranked = WorkspaceIndexService.RankQuickOpen("", candidates);

        Assert.Equal(new[] { "z.md", "a.md", "b.md" }, ranked.Select(m => m.Candidate.DisplayName).ToArray());
    }

    [Fact]
    public void RankQuickOpen_MergesOpenTabWithWorkspaceFile()
    {
        var tabId = Guid.NewGuid();
        var candidates = new[]
        {
            new QuickOpenCandidate("guide.md", "C:/full/path/guide.md", "/ws/docs/guide.md", tabId),
            WorkspaceCandidate("docs/guide.md")
        };

        var ranked = WorkspaceIndexService.RankQuickOpen("guide", candidates);

        var single = Assert.Single(ranked);
        Assert.True(single.Candidate.IsOpenTab);
        Assert.Equal(tabId, single.Candidate.TabId);
        Assert.Equal("docs/guide.md", single.Candidate.Detail); // workspace-relative detail is kept
    }

    [Fact]
    public void RankQuickOpen_OpenTabWinsTies()
    {
        var candidates = new[]
        {
            new QuickOpenCandidate("notes.md", "one/notes.md", "/ws/one/notes.md"),
            new QuickOpenCandidate("notes.md", "two/notes.md", "/ws/two/notes.md", Guid.NewGuid())
        };

        var ranked = WorkspaceIndexService.RankQuickOpen("notes", candidates);

        Assert.True(ranked[0].Candidate.IsOpenTab);
    }

    [Fact]
    public void RankQuickOpen_RespectsMaxResults()
    {
        var candidates = Enumerable.Range(0, 100).Select(i => WorkspaceCandidate($"file{i}.md"));

        Assert.Equal(10, WorkspaceIndexService.RankQuickOpen("file", candidates, maxResults: 10).Count);
    }

    // ---------- Full-text search ----------

    [Fact]
    public void SearchText_ReportsOneBasedLinesAndColumns()
    {
        var text = "first line\nsecond Target here\nthird\n  target again";

        var results = WorkspaceIndexService.SearchText(text, "target", caseSensitive: false);

        Assert.Equal(2, results.Count);
        Assert.Equal((2, 8, "second Target here"), results[0]);
        Assert.Equal((4, 3, "  target again"), results[1]);
    }

    [Fact]
    public void SearchText_CaseSensitive()
    {
        var text = "Target\ntarget\nTARGET";

        var results = WorkspaceIndexService.SearchText(text, "target", caseSensitive: true);

        Assert.Equal(2, Assert.Single(results).LineNumber);
    }

    [Theory]
    [InlineData("a\r\nb\r\nneedle")]
    [InlineData("a\nb\nneedle")]
    [InlineData("a\rb\rneedle")]
    public void SearchText_HandlesAllLineEndings(string text)
    {
        var result = Assert.Single(WorkspaceIndexService.SearchText(text, "needle", caseSensitive: false));

        Assert.Equal(3, result.LineNumber);
        Assert.Equal(1, result.Column);
        Assert.Equal("needle", result.LineText);
    }

    [Fact]
    public void SearchText_OneResultPerLine_FirstMatch()
    {
        var result = Assert.Single(WorkspaceIndexService.SearchText("x ab ab ab", "ab", caseSensitive: false));

        Assert.Equal(3, result.Column);
    }

    [Fact]
    public void Search_AcrossFiles_WithRelativePathsAndExcerpts()
    {
        Write("docs/guide.md", "# Guide\n\n    Use the **Mermaid** preview.\n");
        Write("flow.mmd", "graph TD\n  A[mermaid] --> B\n");
        Write("other.md", "nothing here");

        var outcome = WorkspaceIndexService.Search(WorkspaceIndexService.IndexFiles(_root), "mermaid", caseSensitive: false);

        Assert.Equal(3, outcome.FilesSearched);
        Assert.Equal(2, outcome.FilesWithMatches);
        Assert.False(outcome.IsTruncated);
        Assert.Equal(2, outcome.Results.Count);

        var guide = outcome.Results.Single(r => r.RelativePath == "docs/guide.md");
        Assert.Equal(3, guide.LineNumber);
        Assert.Equal(15, guide.Column);
        Assert.Equal("mermaid".Length, guide.MatchLength);
        Assert.Equal("Use the **Mermaid** preview.", guide.Excerpt);

        var flow = outcome.Results.Single(r => r.RelativePath == "flow.mmd");
        Assert.Equal(2, flow.LineNumber);
    }

    [Fact]
    public void Search_CaseSensitive_AcrossFiles()
    {
        Write("a.md", "Mermaid");
        Write("b.md", "mermaid");

        var outcome = WorkspaceIndexService.Search(WorkspaceIndexService.IndexFiles(_root), "Mermaid", caseSensitive: true);

        Assert.Equal("a.md", Assert.Single(outcome.Results).RelativePath);
    }

    [Fact]
    public void Search_SkipsFilesOverTheSizeCap()
    {
        Write("small.md", "needle");
        Write("big.md", "needle\n" + new string('x', 5000));

        var outcome = WorkspaceIndexService.Search(WorkspaceIndexService.IndexFiles(_root), "needle", caseSensitive: false, maxFileBytes: 1000);

        Assert.Equal("small.md", Assert.Single(outcome.Results).RelativePath);
        Assert.Equal(1, outcome.SkippedLargeFiles);
    }

    [Fact]
    public void Search_DefaultSizeCapIsTwoMegabytes()
    {
        Assert.Equal(2 * 1024 * 1024, WorkspaceIndexService.DefaultMaxSearchFileBytes);
    }

    [Fact]
    public void Search_StopsAtMaxResults_AndReportsTruncation()
    {
        Write("a.md", string.Join("\n", Enumerable.Repeat("hit", 8)));
        Write("b.md", "hit");

        var outcome = WorkspaceIndexService.Search(WorkspaceIndexService.IndexFiles(_root), "hit", caseSensitive: false, maxResults: 5);

        Assert.Equal(5, outcome.Results.Count);
        Assert.True(outcome.IsTruncated);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, outcome.Results.Select(r => r.LineNumber).ToArray());
    }

    [Fact]
    public void Search_ExactlyMaxResults_IsNotTruncated()
    {
        Write("a.md", "hit\nhit");

        var outcome = WorkspaceIndexService.Search(WorkspaceIndexService.IndexFiles(_root), "hit", caseSensitive: false, maxResults: 2);

        Assert.Equal(2, outcome.Results.Count);
        Assert.False(outcome.IsTruncated);
    }

    [Fact]
    public void Search_UsesOverriddenText_ForOpenTabs()
    {
        var path = Write("doc.md", "old text on disk");
        var files = WorkspaceIndexService.IndexFiles(_root);

        var outcome = WorkspaceIndexService.Search(files, "unsaved", caseSensitive: false,
            readFile: f => f.FullPath == path ? "line one\nunsaved edit" : null);

        Assert.Equal(2, Assert.Single(outcome.Results).LineNumber);
    }

    [Fact]
    public void Search_EmptyQuery_FindsNothing()
    {
        Write("a.md", "text");

        var outcome = WorkspaceIndexService.Search(WorkspaceIndexService.IndexFiles(_root), "", caseSensitive: false);

        Assert.Empty(outcome.Results);
        Assert.Equal(0, outcome.FilesSearched);
    }

    [Fact]
    public void Search_MissingFile_IsSkipped()
    {
        var files = new[] { new WorkspaceFile(Path.Combine(_root, "gone.md"), "gone.md") };

        var outcome = WorkspaceIndexService.Search(files, "x", caseSensitive: false);

        Assert.Empty(outcome.Results);
        Assert.Equal(0, outcome.FilesSearched);
    }

    // ---------- Excerpts ----------

    [Fact]
    public void MakeExcerpt_ShortLine_IsTrimmed()
    {
        Assert.Equal("hello world", WorkspaceIndexService.MakeExcerpt("\t  hello world  ", 4, 5));
    }

    [Fact]
    public void MakeExcerpt_LongLine_KeepsMatchVisible()
    {
        var line = new string('a', 300) + "NEEDLE" + new string('b', 300);

        var excerpt = WorkspaceIndexService.MakeExcerpt(line, 300, 6);

        Assert.Contains("NEEDLE", excerpt);
        Assert.StartsWith("\u2026", excerpt);
        Assert.EndsWith("\u2026", excerpt);
        Assert.True(excerpt.Length <= WorkspaceIndexService.MaxExcerptLength + 2);
    }

    [Fact]
    public void SplitLines_KeepsEmptyLines()
    {
        Assert.Equal(new[] { "a", "", "b", "" }, WorkspaceIndexService.SplitLines("a\n\r\nb\n").ToArray());
    }
}
