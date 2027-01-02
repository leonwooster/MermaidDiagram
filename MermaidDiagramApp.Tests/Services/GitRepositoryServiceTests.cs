using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Scripted git runner: records calls, answers through <see cref="Respond"/>.</summary>
internal sealed class ScriptedGitRunner : IGitCommandRunner
{
    public List<(string Cwd, string[] Args)> Calls { get; } = new();
    public Func<string[], (int ExitCode, string Output)?> Respond { get; set; } = _ => (0, string.Empty);
    public bool Hang { get; set; }

    public async Task<(int ExitCode, string Output)?> RunAsync(string workingDirectory, CancellationToken ct, params string[] arguments)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add((workingDirectory, arguments.ToArray()));
        if (Hang) await Task.Delay(Timeout.Infinite, ct);
        return Respond(arguments);
    }
}

public sealed class GitRepositoryServiceTests : IDisposable
{
    private const string H1 = "1111111111111111111111111111111111111111";
    private const string H2 = "2222222222222222222222222222222222222222";
    private const string H3 = "3333333333333333333333333333333333333333";
    private const char RS = '\u001e';
    private const char FS = '\u001f';

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "GitRepoSvcTests", Guid.NewGuid().ToString("N"));

    public GitRepositoryServiceTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch { }
    }

    private static string Record(string hash, string subject, string parents, string? path = null) =>
        $"{RS}{hash}{FS}{hash[..7]}{FS}Ada{FS}2026-12-01T10:00:00+00:00{FS}{subject}{FS}{parents}\n" + (path == null ? string.Empty : "\n" + path + "\n");

    [Fact]
    public void ParseLog_ReadsFieldsParentsAndPaths()
    {
        var output = Record(H3, "Rename", H2, "docs/new.mmd") + Record(H2, "Merge", H1 + " " + H3) + Record(H1, "Create", string.Empty, "old.mmd");
        var commits = GitRepositoryService.ParseLog(output, "docs/new.mmd");

        Assert.Equal(3, commits.Count);
        Assert.Equal(new[] { "Rename", "Merge", "Create" }, commits.Select(c => c.Subject));
        Assert.Equal("docs/new.mmd", commits[0].PathAtCommit);
        Assert.Equal("docs/new.mmd", commits[1].PathAtCommit); // merge without a name keeps the newer path
        Assert.Equal("old.mmd", commits[2].PathAtCommit);
        Assert.Equal(new[] { H1, H3 }, commits[1].Parents);
        Assert.Empty(commits[2].Parents);
        Assert.Equal("1111111", commits[2].ShortHash);
        Assert.Equal("Ada", commits[0].Author);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), commits[0].Date);
    }

    [Fact]
    public void ParseLog_WithoutPath_LeavesPathNull_AndSkipsBadRecords()
    {
        var output = Record(H1, "ok", string.Empty) + $"{RS}nothex{FS}x{FS}a{FS}2026-12-01T10:00:00Z{FS}bad{FS}\n"
                     + $"{RS}{H2}{FS}2222222{FS}a{FS}not-a-date{FS}bad date{FS}\n";
        var commits = GitRepositoryService.ParseLog(output, null);
        var only = Assert.Single(commits);
        Assert.Null(only.PathAtCommit);
        Assert.Empty(GitRepositoryService.ParseLog(string.Empty, null));
    }

    [Fact]
    public void ParseLog_SubjectContainingSeparator_IsJoined()
    {
        var output = $"{RS}{H1}{FS}1111111{FS}Ada{FS}2026-12-01T10:00:00Z{FS}a{FS}b{FS}{H2}\n";
        var c = Assert.Single(GitRepositoryService.ParseLog(output, null));
        Assert.Equal("a b", c.Subject);
        Assert.Equal(new[] { H2 }, c.Parents);
    }

    [Fact]
    public void ParseRefs_ClassifiesAndValidates()
    {
        var output = $"refs/heads/main{FS}{H1}{FS}*\nrefs/heads/feature/x{FS}{H2}{FS} \nrefs/remotes/origin/main{FS}{H1}{FS}\n"
                     + $"refs/tags/v1.0{FS}{H3}{FS}\nrefs/heads/-evil{FS}{H1}{FS}\nrefs/heads/bad..name{FS}{H1}{FS}\n"
                     + $"refs/notes/x{FS}{H1}{FS}\nrefs/heads/nohash{FS}zzz{FS}\nrefs/heads/main{FS}{H1}{FS}*\n";
        var refs = GitRepositoryService.ParseRefs(output);
        Assert.Equal(new[] { "main", "feature/x", "origin/main", "v1.0" }, refs.Select(r => r.Name));
        Assert.Equal(new[] { GitRefKind.Branch, GitRefKind.Branch, GitRefKind.RemoteBranch, GitRefKind.Tag }, refs.Select(r => r.Kind));
        Assert.True(refs[0].IsHead);
        Assert.False(refs[1].IsHead);
        Assert.Equal(H3, refs[3].Hash);
    }

    [Fact]
    public void BuildLogArguments_WithPath_IsExact()
    {
        var args = GitRepositoryService.BuildLogArguments(new GitLogQuery(RelativePath: "docs\\a.md"));
        Assert.Equal(new[]
        {
            "--literal-pathspecs", "-c", "core.quotePath=false", "log", "--follow", "--max-count=50",
            "--format=%x1e%H%x1f%h%x1f%an%x1f%aI%x1f%s%x1f%P", "--name-only", "--", "docs/a.md"
        }, args);
    }

    [Fact]
    public void BuildLogArguments_RefSkipAndClamp()
    {
        var args = GitRepositoryService.BuildLogArguments(new GitLogQuery("main", null, Skip: 100, MaxCount: 9999, Follow: true))!;
        Assert.Equal(new[]
        {
            "--literal-pathspecs", "-c", "core.quotePath=false", "log", "--max-count=500", "--skip=100",
            "--format=%x1e%H%x1f%h%x1f%an%x1f%aI%x1f%s%x1f%P", "main", "--"
        }, args);
        Assert.DoesNotContain("--follow", args);
        Assert.Contains("--max-count=1", GitRepositoryService.BuildLogArguments(new GitLogQuery(MaxCount: 0))!);
    }

    [Theory]
    [InlineData("-x", null)]
    [InlineData("a..b", null)]
    [InlineData("--output=/tmp/x", null)]
    [InlineData("main", "../secret")]
    [InlineData("main", "/etc/passwd")]
    [InlineData("main", "-rf")]
    [InlineData("main", ":(glob)*")]
    public async Task UnsafeRefsOrPaths_AreRejected_BeforeGitRuns(string gitRef, string? path)
    {
        var runner = new ScriptedGitRunner();
        var service = new GitRepositoryService(runner);
        Assert.Null(GitRepositoryService.BuildLogArguments(new GitLogQuery(gitRef, path)));
        Assert.Empty(await service.GetLogAsync(_temp, new GitLogQuery(gitRef, path), CancellationToken.None));
        Assert.Null(await service.GetFileAtRefAsync(_temp, gitRef, path ?? "a.md", CancellationToken.None));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task GetLog_RunsThroughRunner_AndParses()
    {
        var runner = new ScriptedGitRunner { Respond = _ => (0, Record(H1, "Create", string.Empty, "a.md")) };
        var service = new GitRepositoryService(runner);
        var log = await service.GetLogAsync(_temp, new GitLogQuery(RelativePath: "a.md", Skip: 5, MaxCount: 10), CancellationToken.None);
        Assert.Equal("a.md", Assert.Single(log).PathAtCommit);
        var call = Assert.Single(runner.Calls);
        Assert.Equal(_temp, call.Cwd);
        Assert.Contains("--skip=5", call.Args);
        Assert.Contains("--max-count=10", call.Args);
        Assert.Equal("--", call.Args[^2]);
    }

    [Fact]
    public async Task GetFileAtRef_ArgumentsAndCaps()
    {
        var runner = new ScriptedGitRunner { Respond = _ => (0, "graph TD\n A\n") };
        var service = new GitRepositoryService(runner);
        Assert.Equal("graph TD\n A\n", await service.GetFileAtRefAsync(_temp, "main", "docs\\a.md", CancellationToken.None));
        Assert.Equal(new[] { "show", "--no-textconv", "main:docs/a.md" }, runner.Calls[0].Args);

        runner.Respond = _ => (0, new string('x', GitRepositoryService.MaxFileBytes + 1));
        Assert.Null(await service.GetFileAtRefAsync(_temp, H1, "a.md", CancellationToken.None));
        runner.Respond = _ => (128, "fatal");
        Assert.Null(await service.GetFileAtRefAsync(_temp, "main~2", "a.md", CancellationToken.None));
        runner.Respond = _ => null;
        Assert.Null(await service.GetFileAtRefAsync(_temp, "abc1234", "a.md", CancellationToken.None));
    }

    [Fact]
    public async Task ListRefs_ClampsAndUsesReadOnlyForEachRef()
    {
        var runner = new ScriptedGitRunner { Respond = _ => (0, $"refs/heads/main{FS}{H1}{FS}*\n") };
        var service = new GitRepositoryService(runner);
        var refs = await service.ListRefsAsync(_temp, 9999, CancellationToken.None);
        Assert.Single(refs);
        Assert.Equal(new[] { "for-each-ref", "--format=%(refname)%1f%(objectname)%1f%(HEAD)", "--count=500", "refs/heads", "refs/remotes", "refs/tags" },
            runner.Calls[0].Args);
        runner.Respond = _ => null;
        Assert.Empty(await service.ListRefsAsync(_temp, 10, CancellationToken.None));
    }

    [Fact]
    public async Task GetHead_BranchAndDetached()
    {
        var runner = new ScriptedGitRunner
        {
            Respond = a => a[0] == "rev-parse" ? (0, H1 + "\n") : (0, "main\n")
        };
        var service = new GitRepositoryService(runner);
        var head = await service.GetHeadAsync(_temp, CancellationToken.None);
        Assert.Equal(new GitRefInfo("main", GitRefKind.Branch, H1, true), head);
        Assert.Equal(new[] { "rev-parse", "--verify", "--quiet", "HEAD" }, runner.Calls[0].Args);
        Assert.Equal(new[] { "symbolic-ref", "-q", "--short", "HEAD" }, runner.Calls[1].Args);

        runner.Respond = a => a[0] == "rev-parse" ? (0, H1) : (1, string.Empty);
        Assert.Equal("HEAD", (await service.GetHeadAsync(_temp, CancellationToken.None))!.Name);

        runner.Respond = _ => (128, "fatal: empty repo");
        Assert.Null(await service.GetHeadAsync(_temp, CancellationToken.None));
    }

    [Fact]
    public async Task GetRepositoryRoot_ForFileAndFolder()
    {
        var file = Path.Combine(_temp, "a.md");
        File.WriteAllText(file, "x");
        var runner = new ScriptedGitRunner { Respond = _ => (0, _temp + "\n") };
        var service = new GitRepositoryService(runner);
        Assert.Equal(Path.GetFullPath(_temp), await service.GetRepositoryRootAsync(file, CancellationToken.None));
        Assert.Equal(_temp, runner.Calls[0].Cwd);
        Assert.Equal(new[] { "rev-parse", "--show-toplevel" }, runner.Calls[0].Args);
        Assert.Equal(Path.GetFullPath(_temp), await service.GetRepositoryRootAsync(_temp, CancellationToken.None));

        runner.Respond = _ => (128, "fatal: not a git repository");
        Assert.Null(await service.GetRepositoryRootAsync(_temp, CancellationToken.None));

        var calls = runner.Calls.Count;
        Assert.Null(await service.GetRepositoryRootAsync(Path.Combine(_temp, "missing", "deeper", "x.md"), CancellationToken.None));
        Assert.Equal(calls, runner.Calls.Count);
    }

    [Fact]
    public async Task MergeBase_ValidatesOutput()
    {
        var runner = new ScriptedGitRunner { Respond = _ => (0, H2 + "\n") };
        var service = new GitRepositoryService(runner);
        Assert.Equal(H2, await service.GetMergeBaseAsync(_temp, "main", "feature/x", CancellationToken.None));
        Assert.Equal(new[] { "merge-base", "main", "feature/x" }, runner.Calls[0].Args);
        runner.Respond = _ => (0, "garbage");
        Assert.Null(await service.GetMergeBaseAsync(_temp, "main", "dev", CancellationToken.None));
        Assert.Null(await service.GetMergeBaseAsync(_temp, "-p", "dev", CancellationToken.None));
    }

    [Fact]
    public async Task Timeout_ReadsAsNull_ButCallerCancellationThrows()
    {
        var runner = new ScriptedGitRunner { Hang = true };
        var service = new GitRepositoryService(runner, TimeSpan.FromMilliseconds(50));
        Assert.Null(await service.GetFileAtRefAsync(_temp, "main", "a.md", CancellationToken.None));
        Assert.Empty(await service.ListRefsAsync(_temp, 10, CancellationToken.None));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetFileAtRefAsync(_temp, "main", "a.md", cts.Token));
    }

    [Fact]
    public void OnlyReadOnlyCommandsAreUsed()
    {
        var source = File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("MermaidDiagramApp", "Services", "Engine", "History"), "GitRepositoryService.cs"));
        foreach (var forbidden in new[] { "\"fetch\"", "\"pull\"", "\"push\"", "\"remote\"", "\"clone\"", "\"config\"", "\"checkout\"", "\"reset\"" })
        {
            Assert.DoesNotContain(forbidden, source);
        }
    }

    [Fact]
    public async Task GitDiagramHistoryService_RunnerConstructor_UsesTheRunner()
    {
        var runner = new ScriptedGitRunner { Respond = _ => (0, "graph TD\n A\n") };
        var service = new GitDiagramHistoryService(runner);
        Assert.Equal("graph TD\n A\n", await service.GetFileAtCommitAsync(_temp, H1, "a.mmd"));
        Assert.Equal(new[] { "show", "--no-textconv", H1 + ":a.mmd" }, runner.Calls.Single().Args);

        var hanging = new GitDiagramHistoryService(new ScriptedGitRunner { Hang = true }, TimeSpan.FromMilliseconds(50));
        Assert.Null(await hanging.GetFileAtCommitAsync(_temp, H1, "a.mmd"));
    }
}
