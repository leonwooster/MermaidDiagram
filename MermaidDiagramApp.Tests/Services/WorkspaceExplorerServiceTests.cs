using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Workspace Explorer scans over an in-memory file source: skip list, dot-folders, .gitignore,
/// supported types, diagram counts, tree decoration, truncation, cancellation and UpdateFile.
/// </summary>
public class WorkspaceExplorerServiceTests
{
    internal const string Root = InMemoryCodebaseFileSource.Root;

    internal static (WorkspaceExplorerService Service, InMemoryCodebaseFileSource Source) Create(IReadOnlyDictionary<string, string> files, params string[] emptyDirectories)
    {
        var source = new InMemoryCodebaseFileSource(files, emptyDirectories);
        var resolver = new CrossFileLinkResolverService(
            fileExists: path => source.ReadText(path, long.MaxValue) != null,
            resolveLinkTarget: _ => null,
            pathComparison: StringComparison.Ordinal);
        return (new WorkspaceExplorerService(source, resolver), source);
    }

    internal static WorkspaceExplorerSnapshot Scan(IReadOnlyDictionary<string, string> files, WorkspaceExplorerOptions? options = null)
    {
        var (service, _) = Create(files);
        return service.ScanAsync(Root, options).GetAwaiter().GetResult();
    }

    private const string TwoDiagrams = "# T\n\n```mermaid\ngraph TD\nA-->B\n```\n\n~~~mermaid\nsequenceDiagram\nA->>B: hi\n~~~\n";

    [Fact]
    public void IgnoredDirectoryNames_IsSkipListPlusIdeFolders()
    {
        foreach (var name in CodebaseMermaidGeneratorService.AlwaysSkippedDirectories)
        {
            Assert.Contains(name, WorkspaceExplorerService.IgnoredDirectoryNames);
        }
        Assert.Contains(".vs", WorkspaceExplorerService.IgnoredDirectoryNames);
        Assert.Contains(".idea", WorkspaceExplorerService.IgnoredDirectoryNames);
        Assert.Equal(WorkspaceExplorerService.IgnoredDirectoryNames.Count,
            WorkspaceExplorerService.IgnoredDirectoryNames.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("node_modules", true)]
    [InlineData("NODE_MODULES", true)]
    [InlineData("bin", true)]
    [InlineData(".idea", true)]
    [InlineData(".hidden", true)]
    [InlineData("docs", false)]
    [InlineData("", false)]
    public void IsIgnoredDirectoryName(string name, bool expected)
    {
        Assert.Equal(expected, WorkspaceExplorerService.IsIgnoredDirectoryName(name));
    }

    [Fact]
    public void Scan_KeepsOnlySupportedFiles()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["a.md"] = "x", ["b.markdown"] = "x", ["c.mmd"] = "graph TD", ["d.mermaid"] = "graph TD",
            ["e.txt"] = "x", ["f.png"] = "x", ["g.MD"] = "x"
        });

        Assert.Equal(new[] { "a.md", "b.markdown", "c.mmd", "d.mermaid", "g.MD" }, snapshot.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public void Scan_SkipsIgnoredAndDotFolders()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["docs/a.md"] = "x",
            ["node_modules/pkg/readme.md"] = "x",
            ["bin/x.md"] = "x",
            [".vs/x.md"] = "x",
            [".idea/x.md"] = "x",
            [".github/x.md"] = "x",
            ["src/obj/y.md"] = "x",
        });

        Assert.Equal(new[] { "docs/a.md" }, snapshot.Files.Select(f => f.RelativePath));
        Assert.True(snapshot.SkippedDirectories >= 6);
    }

    [Fact]
    public void Scan_DoesNotEnumerateSkippedTrees()
    {
        var (service, source) = Create(new Dictionary<string, string> { ["node_modules/a/b.md"] = "x", ["ok.md"] = "x" });
        service.ScanAsync(Root).GetAwaiter().GetResult();
        Assert.DoesNotContain(source.EnumeratedDirectories, d => d.StartsWith("node_modules", StringComparison.Ordinal));
    }

    [Fact]
    public void Scan_RespectsGitIgnore()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            [".gitignore"] = "drafts/\n*.tmp.md\n",
            ["drafts/a.md"] = "x",
            ["notes.tmp.md"] = "x",
            ["keep.md"] = "x",
        });

        Assert.Equal(new[] { "keep.md" }, snapshot.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public void Scan_NestedGitIgnore()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["docs/.gitignore"] = "private.md\n",
            ["docs/private.md"] = "x",
            ["docs/public.md"] = "x",
            ["private.md"] = "x",
        });

        Assert.Equal(new[] { "docs/public.md", "private.md" }, snapshot.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public void Scan_GitIgnoreCanBeTurnedOff()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            [".gitignore"] = "drafts/\n",
            ["drafts/a.md"] = "x",
            ["keep.md"] = "x",
        }, new WorkspaceExplorerOptions { RespectGitIgnore = false });

        Assert.Equal(new[] { "drafts/a.md", "keep.md" }, snapshot.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public void Scan_GitInfoExcludeApplies()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            [".git/info/exclude"] = "secret.md\n",
            ["secret.md"] = "x",
            ["open.md"] = "x",
        });

        Assert.Equal(new[] { "open.md" }, snapshot.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public void Scan_CountsDiagramsPerFile()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["two.md"] = TwoDiagrams,
            ["none.md"] = "# nothing",
            ["one.mmd"] = "graph TD\nA-->B",
            ["empty.mmd"] = "%% just a comment\n\n",
        });

        Assert.Equal(2, snapshot.DiagramCounts["two.md"]);
        Assert.Equal(0, snapshot.DiagramCounts["none.md"]);
        Assert.Equal(1, snapshot.DiagramCounts["one.mmd"]);
        Assert.Equal(0, snapshot.DiagramCounts["empty.mmd"]);
        Assert.Equal(2, snapshot.DiagramCounts["TWO.MD"]); // OrdinalIgnoreCase keys
    }

    [Fact]
    public void Scan_TreeIsDecoratedBottomUp()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["docs/a.md"] = TwoDiagrams,
            ["docs/deep/b.mmd"] = "graph TD",
            ["readme.md"] = "[x](missing.md)",
        });

        var docs = snapshot.Tree.Single(n => n.Name == "docs");
        Assert.True(docs.IsDirectory);
        Assert.Equal(3, docs.DiagramCount);
        Assert.Equal(1, docs.Children.Single(n => n.Name == "deep").DiagramCount);
        Assert.Equal(2, docs.Children.Single(n => n.Name == "a.md").DiagramCount);

        var readme = snapshot.Tree.Single(n => n.Name == "readme.md");
        Assert.Equal(1, readme.BrokenLinkCount);
        Assert.Equal(0, docs.BrokenLinkCount);
    }

    [Fact]
    public void Scan_FolderBrokenLinkCountIsSum()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["docs/a.md"] = "[x](nope.md) [y](nope2.md)",
            ["docs/sub/b.md"] = "[z](javascript:alert(1))",
        });

        var docs = snapshot.Tree.Single();
        Assert.Equal(3, docs.BrokenLinkCount);
        Assert.Equal(2, docs.Children.Single(n => n.Name == "a.md").BrokenLinkCount);
        Assert.Equal(1, docs.Children.Single(n => n.Name == "sub").BrokenLinkCount);
    }

    [Fact]
    public void Scan_TreeKeepsFoldersFirstOrdering()
    {
        var snapshot = Scan(new Dictionary<string, string> { ["z.md"] = "x", ["a/b.md"] = "x", ["m.md"] = "x" });
        Assert.Equal(new[] { "a", "m.md", "z.md" }, snapshot.Tree.Select(n => n.Name));
    }

    [Fact]
    public void Scan_TruncatesAtMaxFiles()
    {
        var files = Enumerable.Range(0, 10).ToDictionary(i => $"f{i:00}.md", _ => "x");
        var snapshot = Scan(files, new WorkspaceExplorerOptions { MaxFiles = 4 });

        Assert.True(snapshot.Truncated);
        Assert.Equal(4, snapshot.Files.Count);
    }

    [Fact]
    public void Scan_NotTruncatedUnderLimit()
    {
        var snapshot = Scan(new Dictionary<string, string> { ["a.md"] = "x" });
        Assert.False(snapshot.Truncated);
    }

    [Fact]
    public void Scan_LargeFilesAreListedButNotScanned()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["big.md"] = TwoDiagrams + new string('x', 200) + "[x](missing.md)",
            ["small.md"] = "```mermaid\ngraph TD\n```",
        }, new WorkspaceExplorerOptions { MaxFileBytesForScan = 100 });

        Assert.Contains(snapshot.Files, f => f.RelativePath == "big.md");
        Assert.Equal(0, snapshot.DiagramCounts["big.md"]);
        Assert.Equal(1, snapshot.DiagramCounts["small.md"]);
        Assert.DoesNotContain(snapshot.Links, l => l.SourceRelativePath == "big.md");
        Assert.Equal(1, snapshot.SkippedLargeFiles);
    }

    [Fact]
    public void Scan_MaxLinksPerFileCapsLinks()
    {
        var text = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"[l{i}](f{i}.md)"));
        var snapshot = Scan(new Dictionary<string, string> { ["a.md"] = text }, new WorkspaceExplorerOptions { MaxLinksPerFile = 5 });
        Assert.Equal(5, snapshot.Links.Count);
    }

    [Fact]
    public void Scan_CollectsLinksAndBrokenLinks()
    {
        var snapshot = Scan(new Dictionary<string, string>
        {
            ["a.md"] = "[ok](b.md)\n[bad](adr/0009.md)",
            ["b.md"] = "# B",
        });

        Assert.Equal(2, snapshot.Links.Count);
        var broken = Assert.Single(snapshot.BrokenLinks);
        Assert.Equal(BrokenLinkReason.FileNotFound, broken.Reason);
        Assert.Equal("File not found: adr/0009.md", broken.Message);
        Assert.Equal(2, broken.Line);
    }

    [Fact]
    public void Scan_ReportsProgressAtEnd()
    {
        var (service, _) = Create(Enumerable.Range(0, 120).ToDictionary(i => $"f{i:000}.md", _ => "x"));
        var reports = new List<int>();
        var progress = new SyncProgress(reports.Add);
        service.ScanAsync(Root, null, progress).GetAwaiter().GetResult();

        Assert.Contains(50, reports);
        Assert.Contains(100, reports);
        Assert.Equal(120, reports[^1]);
    }

    [Fact]
    public async Task Scan_Cancelled_Throws()
    {
        var (service, _) = Create(new Dictionary<string, string> { ["a.md"] = "x" });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ScanAsync(Root, null, null, cts.Token));
    }

    [Fact]
    public void Scan_BlankRoot_GivesEmptySnapshot()
    {
        var (service, _) = Create(new Dictionary<string, string> { ["a.md"] = "x" });
        var snapshot = service.ScanAsync("  ").GetAwaiter().GetResult();
        Assert.Empty(snapshot.Files);
        Assert.Empty(snapshot.Tree);
    }

    [Fact]
    public void Scan_MissingPhysicalFolder_GivesEmptySnapshot()
    {
        var service = new WorkspaceExplorerService();
        var snapshot = service.ScanAsync(Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid())).GetAwaiter().GetResult();
        Assert.Empty(snapshot.Files);
    }

    [Fact]
    public void Scan_PhysicalFolder_Works()
    {
        var root = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            Directory.CreateDirectory(Path.Combine(root, "node_modules"));
            File.WriteAllText(Path.Combine(root, "docs", "a.md"), TwoDiagrams + "\n[b](../b.md#diagram-1)\n");
            File.WriteAllText(Path.Combine(root, "b.md"), "```mermaid\ngraph TD\n```\n");
            File.WriteAllText(Path.Combine(root, "node_modules", "c.md"), "x");

            var snapshot = new WorkspaceExplorerService().ScanAsync(root).GetAwaiter().GetResult();

            Assert.Equal(new[] { "b.md", "docs/a.md" }, snapshot.Files.Select(f => f.RelativePath));
            Assert.Equal(2, snapshot.DiagramCounts["docs/a.md"]);
            Assert.Empty(snapshot.BrokenLinks);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void UpdateFile_RecountsAndRelinks()
    {
        var (service, _) = Create(new Dictionary<string, string> { ["a.md"] = "# A", ["b.md"] = "# B" });
        var snapshot = service.ScanAsync(Root).GetAwaiter().GetResult();

        var updated = service.UpdateFile(snapshot, Root + "/a.md", TwoDiagrams + "[x](missing.md)");

        Assert.Equal(2, updated.DiagramCounts["a.md"]);
        Assert.Single(updated.Links);
        Assert.Single(updated.BrokenLinks);
        Assert.Equal(2, updated.Tree.Single(n => n.Name == "a.md").DiagramCount);
        Assert.Equal(1, updated.Tree.Single(n => n.Name == "a.md").BrokenLinkCount);
        Assert.Equal(0, snapshot.DiagramCounts["a.md"]); // original untouched
    }

    [Fact]
    public void UpdateFile_RevalidatesLinksPointingAtFile()
    {
        var (service, _) = Create(new Dictionary<string, string> { ["a.md"] = "[x](b.md#setup)", ["b.md"] = "# Setup\n" });
        var snapshot = service.ScanAsync(Root).GetAwaiter().GetResult();
        Assert.Empty(snapshot.BrokenLinks);

        var updated = service.UpdateFile(snapshot, Root + "/b.md", "# Install\n");

        var broken = Assert.Single(updated.BrokenLinks);
        Assert.Equal(BrokenLinkReason.AnchorNotFound, broken.Reason);
        Assert.Equal("a.md", broken.SourceRelativePath);

        var fixedAgain = service.UpdateFile(updated, Root + "/b.md", "# Setup\n");
        Assert.Empty(fixedAgain.BrokenLinks);
    }

    [Fact]
    public void UpdateFile_NewFileIsAdded()
    {
        var (service, _) = Create(new Dictionary<string, string> { ["a.md"] = "# A" });
        var snapshot = service.ScanAsync(Root).GetAwaiter().GetResult();

        var updated = service.UpdateFile(snapshot, Root + "/docs/new.md", "```mermaid\ngraph TD\n```");

        Assert.Contains(updated.Files, f => f.RelativePath == "docs/new.md");
        Assert.Equal(1, updated.Tree.Single(n => n.Name == "docs").DiagramCount);
    }

    [Fact]
    public void UpdateFile_NullTextRemovesFile()
    {
        var (service, _) = Create(new Dictionary<string, string> { ["a.md"] = "[x](missing.md)", ["b.md"] = "# B" });
        var snapshot = service.ScanAsync(Root).GetAwaiter().GetResult();
        Assert.Single(snapshot.BrokenLinks);

        var updated = service.UpdateFile(snapshot, Root + "/a.md", null);

        Assert.DoesNotContain(updated.Files, f => f.RelativePath == "a.md");
        Assert.Empty(updated.Links);
        Assert.Empty(updated.BrokenLinks);
    }

    [Theory]
    [InlineData("/elsewhere/x.md")]
    [InlineData(Root + "/notes.txt")]
    [InlineData("")]
    public void UpdateFile_OutsideOrUnsupported_ReturnsSameSnapshot(string path)
    {
        var (service, _) = Create(new Dictionary<string, string> { ["a.md"] = "# A" });
        var snapshot = service.ScanAsync(Root).GetAwaiter().GetResult();
        Assert.Same(snapshot, service.UpdateFile(snapshot, path, "text"));
    }

    [Fact]
    public void ValidateLinks_Instance_UsesCachedSnapshot()
    {
        var (service, source) = Create(new Dictionary<string, string> { ["a.md"] = "[x](missing.md)" });
        service.ScanAsync(Root).GetAwaiter().GetResult();
        var enumerations = source.EnumeratedDirectories.Count;

        var broken = service.ValidateLinks(Root);

        Assert.Single(broken);
        Assert.Equal(enumerations, source.EnumeratedDirectories.Count); // no rescan
    }

    [Fact]
    public void ValidateLinks_Instance_ScansWhenNoCache()
    {
        var (service, source) = Create(new Dictionary<string, string> { ["a.md"] = "[x](missing.md)" });
        var broken = service.ValidateLinks(Root);
        Assert.Single(broken);
        Assert.NotEmpty(source.EnumeratedDirectories);
        Assert.Empty(service.ValidateLinks(""));
    }

    [Fact]
    public void Settings_DefaultsAreTrue()
    {
        foreach (var settings in new[] { new WorkspaceExplorerSettingsService(new InMemoryKeyValueStore()), new WorkspaceExplorerSettingsService(null) })
        {
            Assert.True(settings.LoadRespectGitIgnore());
            Assert.True(settings.LoadShowDiagramCounts());
            Assert.True(settings.LoadBrokenLinksExpanded());
        }
        Assert.Equal("Workspace.ExplorerRespectGitIgnore", WorkspaceExplorerSettingsService.RespectGitIgnoreKey);
        Assert.Equal("Workspace.ExplorerShowDiagramCounts", WorkspaceExplorerSettingsService.ShowDiagramCountsKey);
        Assert.Equal("Workspace.BrokenLinksExpanded", WorkspaceExplorerSettingsService.BrokenLinksExpandedKey);
    }

    [Fact]
    public void Settings_RoundTripAndLenientReads()
    {
        var store = new InMemoryKeyValueStore();
        var settings = new WorkspaceExplorerSettingsService(store);
        settings.SaveRespectGitIgnore(false);
        settings.SaveShowDiagramCounts(false);
        settings.SaveBrokenLinksExpanded(false);
        var reloaded = new WorkspaceExplorerSettingsService(store);
        Assert.False(reloaded.LoadRespectGitIgnore());
        Assert.False(reloaded.LoadShowDiagramCounts());
        Assert.False(reloaded.LoadBrokenLinksExpanded());

        store.Set(WorkspaceExplorerSettingsService.RespectGitIgnoreKey, 1d);
        store.Set(WorkspaceExplorerSettingsService.ShowDiagramCountsKey, "junk");
        Assert.True(reloaded.LoadRespectGitIgnore());
        Assert.True(reloaded.LoadShowDiagramCounts());
    }

    private sealed class SyncProgress : IProgress<int>
    {
        private readonly Action<int> _report;
        public SyncProgress(Action<int> report) => _report = report;
        public void Report(int value) => _report(value);
    }
}
