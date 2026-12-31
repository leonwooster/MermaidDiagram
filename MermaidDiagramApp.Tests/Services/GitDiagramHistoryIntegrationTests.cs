using System.Diagnostics;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// GitDiagramHistoryService against a real temporary repository: three commits, the last one a
/// rename (<c>old.mmd</c> → <c>docs/new.mmd</c>). Checks history order, <c>--follow</c> paths
/// and content at each commit. Every test returns early (passes as a no-op) when
/// <c>git --version</c> fails, i.e. git isn't installed on the test machine.
/// </summary>
public sealed class GitDiagramHistoryIntegrationTests : IDisposable
{
    private const string Version1 = "graph TD\n    A[Start] --> B[End]\n";
    private const string Version2 = "graph TD\n    A[Start] --> B[End]\n    B --> C{Done?}\n";

    private readonly string _root;
    private string _repo;

    public GitDiagramHistoryIntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "GitDiagramHistoryIntegration", Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task History_IsNewestFirst_AndFollowsTheRename()
    {
        if (!CreateHistory()) return; // git not installed

        var service = new GitDiagramHistoryService();
        var commits = await service.GetFileHistoryAsync(Path.Combine(_repo, "docs", "new.mmd"));

        Assert.Equal(new[] { "Rename into docs", "Add decision", "Create flow" }, commits.Select(c => c.Subject));
        Assert.Equal("docs/new.mmd", commits[0].PathAtCommit);
        Assert.Equal("old.mmd", commits[1].PathAtCommit);
        Assert.Equal("old.mmd", commits[2].PathAtCommit);
        Assert.All(commits, c =>
        {
            Assert.True(GitDiagramHistoryService.IsValidCommitHash(c.Hash));
            Assert.Equal(40, c.Hash.Length);
            Assert.StartsWith(c.ShortHash, c.Hash);
            Assert.Equal("Ada Lovelace", c.Author);
        });
        Assert.True(commits[0].Date > commits[1].Date && commits[1].Date > commits[2].Date);
    }

    [Fact]
    public async Task ContentAtEachCommit_UsesThePathAtThatCommit()
    {
        if (!CreateHistory()) return;

        var service = new GitDiagramHistoryService();
        var commits = await service.GetFileHistoryAsync(Path.Combine(_repo, "docs", "new.mmd"));
        Assert.Equal(3, commits.Count);

        Assert.Equal(Version2, await service.GetFileAtCommitAsync(_repo, commits[0].Hash, commits[0].PathAtCommit));
        Assert.Equal(Version2, await service.GetFileAtCommitAsync(_repo, commits[1].Hash, commits[1].PathAtCommit));
        Assert.Equal(Version1, await service.GetFileAtCommitAsync(_repo, commits[2].ShortHash, commits[2].PathAtCommit));
        Assert.Equal(Version2, await service.GetFileAtCommitAsync(_repo, "HEAD", "docs/new.mmd"));

        // The old path doesn't exist at HEAD; the new path didn't exist at the first commit
        Assert.Null(await service.GetFileAtCommitAsync(_repo, "HEAD", "old.mmd"));
        Assert.Null(await service.GetFileAtCommitAsync(_repo, commits[2].Hash, "docs/new.mmd"));
    }

    [Fact]
    public async Task MaxCount_LimitsHistory()
    {
        if (!CreateHistory()) return;

        var commits = await new GitDiagramHistoryService().GetFileHistoryAsync(Path.Combine(_repo, "docs", "new.mmd"), maxCount: 2);
        Assert.Equal(2, commits.Count);

        var clamped = await new GitDiagramHistoryService().GetFileHistoryAsync(Path.Combine(_repo, "docs", "new.mmd"), maxCount: 0);
        Assert.Single(clamped);
    }

    [Fact]
    public async Task Locate_ReportsRootRelativePathAndTrackedState()
    {
        if (!CreateHistory()) return;
        File.WriteAllText(Path.Combine(_repo, "docs", "untracked.md"), "# new\n");

        var service = new GitDiagramHistoryService();
        var tracked = await service.LocateAsync(Path.Combine(_repo, "docs", "new.mmd"));
        var untracked = await service.LocateAsync(Path.Combine(_repo, "docs", "untracked.md"));

        Assert.NotNull(tracked);
        Assert.Equal(GitWorkspaceStatusService.TryNormalizePath(_repo), tracked!.RepositoryRoot);
        Assert.Equal("docs/new.mmd", tracked.RelativePath);
        Assert.True(tracked.IsTracked);

        Assert.NotNull(untracked);
        Assert.Equal("docs/untracked.md", untracked!.RelativePath);
        Assert.False(untracked.IsTracked);
        Assert.Empty(await service.GetFileHistoryAsync(Path.Combine(_repo, "docs", "untracked.md")));
    }

    [Fact]
    public async Task OutsideRepository_ReturnsNullAndEmpty()
    {
        if (!IsGitAvailable()) return;
        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);
        // The temp folder itself might live inside a repository on some machines
        if (RunGit(plain, "rev-parse", "--show-toplevel").ExitCode == 0) return;
        var file = Path.Combine(plain, "a.mmd");
        File.WriteAllText(file, Version1);

        var service = new GitDiagramHistoryService();
        Assert.Null(await service.LocateAsync(file));
        Assert.Empty(await service.GetFileHistoryAsync(file));
    }

    [Fact]
    public async Task OptionLikeHash_IsRejected_AndWritesNothing()
    {
        if (!CreateHistory()) return;

        var service = new GitDiagramHistoryService();
        Assert.Null(await service.GetFileAtCommitAsync(_repo, "--output=pwned", "docs/new.mmd"));
        Assert.Null(await service.GetFileAtCommitAsync(_repo, "HEAD~1", "old.mmd"));
        Assert.Empty(Directory.EnumerateFiles(_repo, "pwned*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        if (!CreateHistory()) return;

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GitDiagramHistoryService().GetFileHistoryAsync(Path.Combine(_repo, "docs", "new.mmd"), ct: cts.Token));
    }

    #region Helpers

    /// <summary>Three commits a day apart; false when git is unavailable.</summary>
    private bool CreateHistory()
    {
        if (!IsGitAvailable()) return false;
        if (RunGit(_repo, "init", "-q").ExitCode != 0) return false;
        RunGit(_repo, "config", "user.email", "ada@example.com");
        RunGit(_repo, "config", "user.name", "Ada Lovelace");
        RunGit(_repo, "config", "core.autocrlf", "false");
        RunGit(_repo, "config", "commit.gpgsign", "false");
        var topLevel = RunGit(_repo, "rev-parse", "--show-toplevel");
        if (topLevel.ExitCode != 0) return false;
        _repo = Path.GetFullPath(topLevel.Output.Trim());

        File.WriteAllText(Path.Combine(_repo, "old.mmd"), Version1);
        Commit("Create flow", "2026-12-01T10:00:00Z");

        File.WriteAllText(Path.Combine(_repo, "old.mmd"), Version2);
        Commit("Add decision", "2026-12-02T10:00:00Z");

        Directory.CreateDirectory(Path.Combine(_repo, "docs"));
        Assert.Equal(0, RunGit(_repo, "mv", "old.mmd", "docs/new.mmd").ExitCode);
        Commit("Rename into docs", "2026-12-03T10:00:00Z");
        return true;
    }

    private void Commit(string message, string date)
    {
        RunGit(_repo, "add", "-A");
        var result = RunGit(_repo, new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = date, ["GIT_COMMITTER_DATE"] = date },
            "commit", "-q", "-m", message);
        Assert.True(result.ExitCode == 0, result.Output);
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

    private static (int ExitCode, string Output) RunGit(string workingDirectory, params string[] args) =>
        RunGit(workingDirectory, null, args);

    private static (int ExitCode, string Output) RunGit(string workingDirectory, Dictionary<string, string>? environment, params string[] args)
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
        if (environment != null)
        {
            foreach (var (key, value) in environment) info.Environment[key] = value;
        }
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    #endregion
}
