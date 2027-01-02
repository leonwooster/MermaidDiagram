using System.Diagnostics;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// GitRepositoryService against a real temporary repository (no remotes, no network): two commits on main,
/// a tag and a feature branch. Every test returns early when git isn't installed.
/// </summary>
public sealed class GitRepositoryIntegrationTests : IDisposable
{
    private const string V1 = "graph TD\n    A[Start] --> B[End]\n";
    private const string V2 = "graph TD\n    A[Start] --> B[End]\n    B --> C{Done?}\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "GitRepositoryIntegration", Guid.NewGuid().ToString("N"));
    private string _repo;

    public GitRepositoryIntegrationTests()
    {
        _repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(_repo);
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    private static GitRepositoryService Service() => new(new ProcessGitCommandRunner());

    [Fact]
    public async Task RootHeadRefsAndLog()
    {
        if (!CreateHistory()) return;
        var service = Service();
        var root = await service.GetRepositoryRootAsync(Path.Combine(_repo, "docs", "flow.mmd"), CancellationToken.None);
        Assert.Equal(_repo, root);

        var head = await service.GetHeadAsync(_repo, CancellationToken.None);
        Assert.NotNull(head);
        Assert.Equal("main", head!.Name);

        var refs = await service.ListRefsAsync(_repo, 100, CancellationToken.None);
        Assert.Contains(refs, r => r.Name == "main" && r.Kind == GitRefKind.Branch && r.IsHead);
        Assert.Contains(refs, r => r.Name == "feature/x" && r.Kind == GitRefKind.Branch && !r.IsHead);
        Assert.Contains(refs, r => r.Name == "v1" && r.Kind == GitRefKind.Tag);

        var log = await service.GetLogAsync(_repo, new GitLogQuery(RelativePath: "docs/flow.mmd"), CancellationToken.None);
        Assert.Equal(new[] { "Add decision", "Create flow" }, log.Select(c => c.Subject));
        Assert.Equal(new[] { log[1].Hash }, log[0].Parents);
        Assert.Empty(log[1].Parents);
        Assert.All(log, c => Assert.Equal("docs/flow.mmd", c.PathAtCommit));

        var page = await service.GetLogAsync(_repo, new GitLogQuery(Skip: 1, MaxCount: 1), CancellationToken.None);
        Assert.Equal("Create flow", Assert.Single(page).Subject);
        Assert.Null(page[0].PathAtCommit);
    }

    [Fact]
    public async Task FileAtRef_MergeBase_AndVersionSource()
    {
        if (!CreateHistory()) return;
        var service = Service();
        Assert.Equal(V1, await service.GetFileAtRefAsync(_repo, "v1", "docs/flow.mmd", CancellationToken.None));
        Assert.Equal(V2, await service.GetFileAtRefAsync(_repo, "main", "docs/flow.mmd", CancellationToken.None));
        Assert.Equal(V1, await service.GetFileAtRefAsync(_repo, "HEAD~1", "docs/flow.mmd", CancellationToken.None));
        Assert.Null(await service.GetFileAtRefAsync(_repo, "main", "docs/missing.mmd", CancellationToken.None));

        var v1Hash = (await service.GetLogAsync(_repo, new GitLogQuery("v1", MaxCount: 1), CancellationToken.None)).Single().Hash;
        Assert.Equal(v1Hash, await service.GetMergeBaseAsync(_repo, "main", "feature/x", CancellationToken.None));

        Assert.True(DiagramVersionSource.TryParseSpec("git:v1", out var spec, out _));
        var text = await DiagramVersionSource.ResolveAsync(spec!, Path.Combine(_repo, "docs", "flow.mmd"), null, service, null, CancellationToken.None);
        Assert.Equal(V1, text);
    }

    [Fact]
    public async Task OutsideARepository_RootIsNull()
    {
        if (!IsGitAvailable()) return;
        var plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);
        if (RunGit(plain, "rev-parse", "--show-toplevel").ExitCode == 0) return; // temp folder inside some repo
        Assert.Null(await Service().GetRepositoryRootAsync(plain, CancellationToken.None));
    }

    private bool CreateHistory()
    {
        if (!IsGitAvailable()) return false;
        if (RunGit(_repo, "init", "-q").ExitCode != 0) return false;
        RunGit(_repo, "checkout", "-q", "-b", "main");
        RunGit(_repo, "config", "user.email", "ada@example.com");
        RunGit(_repo, "config", "user.name", "Ada Lovelace");
        RunGit(_repo, "config", "core.autocrlf", "false");
        RunGit(_repo, "config", "commit.gpgsign", "false");
        RunGit(_repo, "config", "tag.gpgsign", "false");
        var top = RunGit(_repo, "rev-parse", "--show-toplevel");
        if (top.ExitCode != 0) return false;
        _repo = Path.GetFullPath(top.Output.Trim());

        Directory.CreateDirectory(Path.Combine(_repo, "docs"));
        File.WriteAllText(Path.Combine(_repo, "docs", "flow.mmd"), V1);
        Commit("Create flow", "2026-12-01T10:00:00Z");
        Assert.Equal(0, RunGit(_repo, "tag", "v1").ExitCode);
        Assert.Equal(0, RunGit(_repo, "branch", "feature/x").ExitCode);
        File.WriteAllText(Path.Combine(_repo, "docs", "flow.mmd"), V2);
        Commit("Add decision", "2026-12-02T10:00:00Z");
        return true;
    }

    private void Commit(string message, string date)
    {
        RunGit(_repo, "add", "-A");
        var result = RunGit(_repo, new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = date, ["GIT_COMMITTER_DATE"] = date }, "commit", "-q", "-m", message);
        Assert.True(result.ExitCode == 0, result.Output);
    }

    private static bool? _gitAvailable;

    private static bool IsGitAvailable()
    {
        if (_gitAvailable is { } known) return known;
        try { _gitAvailable = RunGit(Path.GetTempPath(), "--version").ExitCode == 0; }
        catch { _gitAvailable = false; }
        return _gitAvailable.Value;
    }

    private static (int ExitCode, string Output) RunGit(string cwd, params string[] args) => RunGit(cwd, null, args);

    private static (int ExitCode, string Output) RunGit(string cwd, Dictionary<string, string>? env, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        if (env != null) foreach (var (k, v) in env) info.Environment[k] = v;
        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }
}
