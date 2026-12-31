using System.Diagnostics;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for GitWorkspaceStatusService: pure parsing of <c>git status --porcelain</c> output
/// (line and -z formats, quoted paths, renames, conflicts) and the read-only git runner against
/// real temporary repositories. Integration tests return early when git isn't installed.
/// </summary>
public sealed class GitWorkspaceStatusServiceTests : IDisposable
{
    private readonly string _root;
    private string _repo;

    public GitWorkspaceStatusServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "GitWorkspaceStatusTests", Guid.NewGuid().ToString("N"));
        _repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(_repo);
    }

    public void Dispose()
    {
        try
        {
            // git marks object files read-only, which blocks Directory.Delete on Windows
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort
        }
    }

    private string Full(string relative) =>
        Path.GetFullPath(Path.Combine(_repo, relative.Replace('/', Path.DirectorySeparatorChar)));

    #region Status codes

    [Theory]
    [InlineData(" M", GitFileStatus.Modified)]
    [InlineData(" T", GitFileStatus.Modified)]
    [InlineData("??", GitFileStatus.Untracked)]
    [InlineData("M ", GitFileStatus.Staged)]
    [InlineData("A ", GitFileStatus.Staged)]
    [InlineData("T ", GitFileStatus.Staged)]
    [InlineData("MM", GitFileStatus.StagedAndModified)]
    [InlineData("AM", GitFileStatus.StagedAndModified)]
    [InlineData(" D", GitFileStatus.Deleted)]
    [InlineData("D ", GitFileStatus.Deleted)]
    [InlineData("AD", GitFileStatus.Deleted)]
    [InlineData("R ", GitFileStatus.Renamed)]
    [InlineData("RM", GitFileStatus.Renamed)]
    [InlineData("C ", GitFileStatus.Renamed)]
    [InlineData("UU", GitFileStatus.Conflicted)]
    [InlineData("AA", GitFileStatus.Conflicted)]
    [InlineData("DD", GitFileStatus.Conflicted)]
    [InlineData("AU", GitFileStatus.Conflicted)]
    [InlineData("UD", GitFileStatus.Conflicted)]
    [InlineData(" A", GitFileStatus.Untracked)]
    [InlineData("  ", GitFileStatus.Unmodified)]
    public void MapStatusCode_MapsPorcelainCodes(string code, GitFileStatus expected)
    {
        Assert.Equal(expected, GitWorkspaceStatusService.MapStatusCode(code));
    }

    [Theory]
    [InlineData("!!")]
    [InlineData("")]
    [InlineData("M")]
    [InlineData("XYZ")]
    [InlineData("XX")]
    [InlineData(null)]
    public void MapStatusCode_IgnoredOrUnknown_IsNull(string? code)
    {
        Assert.Null(GitWorkspaceStatusService.MapStatusCode(code));
    }

    #endregion

    #region Porcelain parsing (line format)

    [Fact]
    public void Parse_TypicalOutput_MapsEveryFile()
    {
        const string output =
            " M docs/readme.md\n" +
            "?? notes/new.mmd\n" +
            "M  staged.md\n" +
            "A  added.markdown\n" +
            "MM both.md\n" +
            "AM added-then-edited.md\n" +
            " D gone.md\n" +
            "R  old.md -> renamed.md\n" +
            "UU conflict.md\n";

        var result = GitWorkspaceStatusService.ParsePorcelainStatus(output, _repo);

        Assert.Equal(GitFileStatus.Modified, result[Full("docs/readme.md")]);
        Assert.Equal(GitFileStatus.Untracked, result[Full("notes/new.mmd")]);
        Assert.Equal(GitFileStatus.Staged, result[Full("staged.md")]);
        Assert.Equal(GitFileStatus.Staged, result[Full("added.markdown")]);
        Assert.Equal(GitFileStatus.StagedAndModified, result[Full("both.md")]);
        Assert.Equal(GitFileStatus.StagedAndModified, result[Full("added-then-edited.md")]);
        Assert.Equal(GitFileStatus.Deleted, result[Full("gone.md")]);
        Assert.Equal(GitFileStatus.Renamed, result[Full("renamed.md")]);
        Assert.Equal(GitFileStatus.Conflicted, result[Full("conflict.md")]);
        Assert.False(result.ContainsKey(Full("old.md")));
        Assert.Equal(9, result.Count);
    }

    [Fact]
    public void Parse_KeysAreCaseInsensitive()
    {
        var result = GitWorkspaceStatusService.ParsePorcelainStatus(" M Docs/ReadMe.md\n", _repo);

        Assert.True(result.ContainsKey(Full("docs/readme.md")));
    }

    [Fact]
    public void Parse_CrLfLineEndings()
    {
        var result = GitWorkspaceStatusService.ParsePorcelainStatus(" M a.md\r\n?? b.md\r\n", _repo);

        Assert.Equal(GitFileStatus.Modified, result[Full("a.md")]);
        Assert.Equal(GitFileStatus.Untracked, result[Full("b.md")]);
    }

    [Fact]
    public void Parse_QuotedPathWithSpaces()
    {
        var result = GitWorkspaceStatusService.ParsePorcelainStatus(" M \"my docs/a b.md\"\n?? \"un tracked.md\"\n", _repo);

        Assert.Equal(GitFileStatus.Modified, result[Full("my docs/a b.md")]);
        Assert.Equal(GitFileStatus.Untracked, result[Full("un tracked.md")]);
    }

    [Fact]
    public void Parse_QuotedPathWithOctalUtf8AndEscapes()
    {
        // core.quotePath=true output for café.md, a name with a quote and one with a tab
        const string output =
            " M \"caf\\303\\251.md\"\n" +
            "?? \"say \\\"hi\\\".md\"\n" +
            "?? \"tab\\there.md\"\n" +
            "?? \"back\\\\slash.md\"\n";

        var result = GitWorkspaceStatusService.ParsePorcelainStatus(output, _repo);

        Assert.Equal(GitFileStatus.Modified, result[Full("café.md")]);
        Assert.True(result.ContainsKey(Full("say \"hi\".md")));
        Assert.True(result.ContainsKey(Full("tab\there.md")));
        Assert.True(result.ContainsKey(Path.GetFullPath(Path.Combine(_repo, "back\\slash.md"))));
    }

    [Fact]
    public void Parse_UnquotedUtf8Path()
    {
        var result = GitWorkspaceStatusService.ParsePorcelainStatus("MM café.md\n", _repo);

        Assert.Equal(GitFileStatus.StagedAndModified, result[Full("café.md")]);
    }

    [Theory]
    [InlineData("R  old.md -> \"new name.md\"", "new name.md")]
    [InlineData("R  \"old name.md\" -> \"new name.md\"", "new name.md")]
    [InlineData("R  \"old name.md\" -> new.md", "new.md")]
    [InlineData("RM docs/a.md -> docs/b.md", "docs/b.md")]
    [InlineData("C  src.md -> copy.md", "copy.md")]
    public void Parse_Renames_UseTheNewPath(string line, string expectedPath)
    {
        var result = GitWorkspaceStatusService.ParsePorcelainStatus(line + "\n", _repo);

        var entry = Assert.Single(result);
        Assert.Equal(Full(expectedPath), entry.Key);
        Assert.Equal(GitFileStatus.Renamed, entry.Value);
    }

    [Fact]
    public void Parse_IgnoredEntriesAndGarbage_AreSkipped()
    {
        const string output =
            "!! ignored.md\n" +
            "\n" +
            "garbage\n" +
            "XY\n" +
            " M \"unterminated.md\n" +
            " M ok.md\n";

        var result = GitWorkspaceStatusService.ParsePorcelainStatus(output, _repo);

        Assert.True(result.ContainsKey(Full("ok.md")));
        Assert.False(result.ContainsKey(Full("ignored.md")));
        Assert.DoesNotContain(result.Keys, k => k.EndsWith("garbage", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Parse_EmptyOutput_IsEmpty(string? output)
    {
        Assert.Empty(GitWorkspaceStatusService.ParsePorcelainStatus(output, _repo));
    }

    [Fact]
    public void Parse_NoRepoRoot_IsEmpty()
    {
        Assert.Empty(GitWorkspaceStatusService.ParsePorcelainStatus(" M a.md\n", " "));
    }

    [Fact]
    public void Parse_DotSegments_AreNormalized()
    {
        var result = GitWorkspaceStatusService.ParsePorcelainStatus(" M sub/../a.md\n", _repo);

        Assert.True(result.ContainsKey(Full("a.md")));
    }

    [Fact]
    public void Parse_DocumentFilter_KeepsMarkdownAndMermaidOnly()
    {
        const string output =
            " M readme.md\n" +
            " M notes.markdown\n" +
            "?? diagram.mmd\n" +
            "?? flow.mermaid\n" +
            " M app.cs\n" +
            "?? image.png\n" +
            "?? OTHER.MD\n";

        var result = GitWorkspaceStatusService.ParsePorcelainStatus(output, _repo, GitWorkspaceStatusService.IsDocumentPath);

        Assert.Equal(5, result.Count);
        Assert.False(result.ContainsKey(Full("app.cs")));
        Assert.False(result.ContainsKey(Full("image.png")));
    }

    [Fact]
    public void Parse_NoFilter_KeepsAllFiles()
    {
        var result = GitWorkspaceStatusService.ParsePorcelainStatus(" M app.cs\n?? image.png\n", _repo);

        Assert.Equal(2, result.Count);
    }

    #endregion

    #region Porcelain parsing (-z format)

    [Fact]
    public void Parse_NulSeparated_HandlesSpacesRenamesAndArrows()
    {
        // -z: no quoting; a rename is "R  new\0old\0"
        const string output =
            " M a b.md\0" +
            "R  new name.md\0old name.md\0" +
            "?? weird -> name.md\0" +
            "UU conflict.md\0";

        var result = GitWorkspaceStatusService.ParsePorcelainStatus(output, _repo);

        Assert.Equal(GitFileStatus.Modified, result[Full("a b.md")]);
        Assert.Equal(GitFileStatus.Renamed, result[Full("new name.md")]);
        Assert.Equal(GitFileStatus.Untracked, result[Full("weird -> name.md")]);
        Assert.Equal(GitFileStatus.Conflicted, result[Full("conflict.md")]);
        Assert.False(result.ContainsKey(Full("old name.md")));
        Assert.Equal(4, result.Count);
    }

    #endregion

    #region Path helpers

    [Fact]
    public void GetRelativePath_UsesForwardSlashes()
    {
        Assert.Equal("docs/a.md", GitWorkspaceStatusService.GetRelativePath(Full("docs/a.md"), _repo));
    }

    [Fact]
    public void GetRelativePath_OutsideRepository_IsNull()
    {
        Assert.Null(GitWorkspaceStatusService.GetRelativePath(Path.Combine(_root, "other", "a.md"), _repo));
        Assert.Null(GitWorkspaceStatusService.GetRelativePath(_repo, _repo));
    }

    [Theory]
    [InlineData("a.md", true)]
    [InlineData("a.MARKDOWN", true)]
    [InlineData("a.mmd", true)]
    [InlineData("a.mermaid", true)]
    [InlineData("a.txt", false)]
    [InlineData("md", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDocumentPath_ChecksExtension(string? path, bool expected)
    {
        Assert.Equal(expected, GitWorkspaceStatusService.IsDocumentPath(path));
    }

    [Fact]
    public void WorkspaceStatus_GetStatus_DefaultsToUnmodified()
    {
        var status = new GitWorkspaceStatus(_repo, GitWorkspaceStatusService.ParsePorcelainStatus(" M a.md\n", _repo));

        Assert.True(status.IsRepository);
        Assert.Equal(GitFileStatus.Modified, status.GetStatus(Full("a.md")));
        Assert.Equal(GitFileStatus.Modified, status.GetStatus(Path.Combine(_repo, "sub", "..", "a.md")));
        Assert.Equal(GitFileStatus.Unmodified, status.GetStatus(Full("b.md")));
        Assert.Equal(GitFileStatus.Unmodified, status.GetStatus(null));
        Assert.False(GitWorkspaceStatus.Empty.IsRepository);
    }

    #endregion

    #region Graceful fallbacks

    [Fact]
    public async Task GetWorkspaceStatusAsync_MissingFolder_IsEmpty()
    {
        var status = await new GitWorkspaceStatusService().GetWorkspaceStatusAsync(Path.Combine(_root, "missing"));

        Assert.False(status.IsRepository);
        Assert.Empty(status.Files);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetWorkspaceStatusAsync_BlankPath_IsEmpty(string path)
    {
        Assert.False((await new GitWorkspaceStatusService().GetWorkspaceStatusAsync(path)).IsRepository);
    }

    [Fact]
    public async Task GetWorkspaceStatusAsync_GitNotInstalled_IsEmpty()
    {
        var service = new GitWorkspaceStatusService(gitExecutable: Path.Combine(_root, "no-such-git-" + Guid.NewGuid().ToString("N")));

        var status = await service.GetWorkspaceStatusAsync(_repo);

        Assert.False(status.IsRepository);
        Assert.Empty(status.Files);
        Assert.Null(await service.GetHeadFileContentAsync(Path.Combine(_repo, "a.md")));
    }

    [Fact]
    public async Task GetWorkspaceStatusAsync_NotARepository_IsEmpty()
    {
        if (!IsGitAvailable()) return;
        // A folder that is certainly outside any repository: GIT_CEILING_DIRECTORIES can't be set
        // per call, so use a fresh temp folder and skip if the temp root itself is inside a repo.
        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);
        if (RunGit(plain, "rev-parse", "--show-toplevel").ExitCode == 0) return;

        var status = await new GitWorkspaceStatusService().GetWorkspaceStatusAsync(plain);

        Assert.False(status.IsRepository);
        Assert.Empty(status.Files);
    }

    [Fact]
    public async Task GetHeadFileContentAsync_InvalidInput_IsNull()
    {
        var service = new GitWorkspaceStatusService();

        Assert.Null(await service.GetHeadFileContentAsync(""));
        Assert.Null(await service.GetHeadFileContentAsync(Path.Combine(_root, "missing-dir", "a.md")));
    }

    #endregion

    #region Integration with a real repository

    [Fact]
    public async Task Integration_ReportsRealRepositoryStatus()
    {
        if (!InitRepository()) return;

        Write("committed.md", "# Committed\n");
        Write("to-modify.md", "line\n");
        Write("to-stage.md", "line\n");
        Write("to-delete.md", "line\n");
        Write("to-rename.md", "rename me\n");
        Write("docs/nested.mmd", "graph TD\n  A-->B\n");
        Write("code.cs", "class A {}\n");
        Write(".gitignore", "ignored.md\n");
        Commit();

        Write("to-modify.md", "line\nchanged\n");
        Write("to-stage.md", "line\nstaged\n");
        RunGit(_repo, "add", "to-stage.md");
        File.Delete(Path.Combine(_repo, "to-delete.md"));
        RunGit(_repo, "mv", "to-rename.md", "renamed file.md");
        Write("new folder/untracked.md", "new\n");
        Write("docs/nested.mmd", "graph TD\n  A-->C\n");
        RunGit(_repo, "add", "docs/nested.mmd");
        Write("docs/nested.mmd", "graph TD\n  A-->D\n");
        Write("ignored.md", "ignored\n");
        Write("code.cs", "class B {}\n");

        var status = await new GitWorkspaceStatusService().GetWorkspaceStatusAsync(_repo);

        Assert.True(status.IsRepository);
        Assert.Equal(Path.GetFullPath(_repo), status.RepositoryRoot, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(GitFileStatus.Modified, status.GetStatus(Full("to-modify.md")));
        Assert.Equal(GitFileStatus.Staged, status.GetStatus(Full("to-stage.md")));
        Assert.Equal(GitFileStatus.Deleted, status.GetStatus(Full("to-delete.md")));
        Assert.Equal(GitFileStatus.Renamed, status.GetStatus(Full("renamed file.md")));
        Assert.Equal(GitFileStatus.Untracked, status.GetStatus(Full("new folder/untracked.md")));
        Assert.Equal(GitFileStatus.StagedAndModified, status.GetStatus(Full("docs/nested.mmd")));
        Assert.Equal(GitFileStatus.Modified, status.GetStatus(Full("code.cs")));
        Assert.Equal(GitFileStatus.Unmodified, status.GetStatus(Full("committed.md")));
        Assert.False(status.Files.ContainsKey(Full("ignored.md")));
        Assert.False(status.Files.ContainsKey(Full("to-rename.md")));

        var documentsOnly = await new GitWorkspaceStatusService().GetWorkspaceStatusAsync(
            _repo, includePath: GitWorkspaceStatusService.IsDocumentPath);
        Assert.False(documentsOnly.Files.ContainsKey(Full("code.cs")));
        Assert.True(documentsOnly.Files.ContainsKey(Full("to-modify.md")));
    }

    [Fact]
    public async Task Integration_SubfolderWorkspace_OnlyListsItsFiles()
    {
        if (!InitRepository()) return;

        Write("root.md", "a\n");
        Write("docs/inner.md", "a\n");
        Commit();
        Write("root.md", "b\n");
        Write("docs/inner.md", "b\n");

        var status = await new GitWorkspaceStatusService().GetWorkspaceStatusAsync(Path.Combine(_repo, "docs"));

        Assert.True(status.IsRepository);
        Assert.Equal(GitFileStatus.Modified, status.GetStatus(Full("docs/inner.md")));
        Assert.False(status.Files.ContainsKey(Full("root.md")));
    }

    [Fact]
    public async Task Integration_RepositoryWithoutCommits_ListsUntrackedFiles()
    {
        if (!InitRepository()) return;
        Write("first.md", "hello\n");

        var service = new GitWorkspaceStatusService();
        var status = await service.GetWorkspaceStatusAsync(_repo);

        Assert.Equal(GitFileStatus.Untracked, status.GetStatus(Full("first.md")));
        Assert.Null(await service.GetHeadFileContentAsync(Full("first.md")));
    }

    [Fact]
    public async Task Integration_GetHeadFileContent_ReturnsCommittedText()
    {
        if (!InitRepository()) return;

        Write("docs/a b.md", "# Héllo\nline 2\n");
        Commit();
        Write("docs/a b.md", "# Changed\n");
        Write("untracked.md", "new\n");

        var service = new GitWorkspaceStatusService();

        Assert.Equal("# Héllo\nline 2\n", await service.GetHeadFileContentAsync(Full("docs/a b.md")));
        Assert.Null(await service.GetHeadFileContentAsync(Full("untracked.md")));
        Assert.Null(await service.GetHeadFileContentAsync(Full("docs/never-existed.md")));
    }

    [Fact]
    public async Task Integration_Cancellation_Throws()
    {
        if (!InitRepository()) return;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new GitWorkspaceStatusService().GetWorkspaceStatusAsync(_repo, cts.Token));
    }

    private void Write(string relative, string content)
    {
        var path = Full(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void Commit()
    {
        RunGit(_repo, "add", "-A");
        var result = RunGit(_repo, "commit", "-q", "-m", "test");
        Assert.True(result.ExitCode == 0, result.Output);
    }

    private bool InitRepository()
    {
        if (!IsGitAvailable()) return false;
        if (RunGit(_repo, "init", "-q").ExitCode != 0) return false;
        RunGit(_repo, "config", "user.email", "tests@example.com");
        RunGit(_repo, "config", "user.name", "Tests");
        RunGit(_repo, "config", "core.autocrlf", "false");
        RunGit(_repo, "config", "commit.gpgsign", "false");
        // Use git's spelling of the root (long names, resolved symlinks) for expected keys
        var topLevel = RunGit(_repo, "rev-parse", "--show-toplevel");
        if (topLevel.ExitCode != 0) return false;
        _repo = Path.GetFullPath(topLevel.Output.Trim());
        return true;
    }

    private static bool? _gitAvailable;

    private static bool IsGitAvailable()
    {
        if (_gitAvailable is { } known) return known;
        try
        {
            _gitAvailable = RunGit(Path.GetTempPath(), "--version").ExitCode == 0;
        }
        catch
        {
            _gitAvailable = false;
        }
        return _gitAvailable.Value;
    }

    private static (int ExitCode, string Output) RunGit(string workingDirectory, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    #endregion
}
