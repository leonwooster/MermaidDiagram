using System.Runtime.InteropServices;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// GitDiagramHistoryService pure parts: commit-id and repository-path validation (git option
/// injection guard, spec C6), <c>git log</c> record parsing, and that rejected arguments never
/// reach git. Real-repository behaviour is in <see cref="GitDiagramHistoryIntegrationTests"/>.
/// </summary>
public sealed class GitDiagramHistoryServiceTests : IDisposable
{
    private const char RS = '\u001e';
    private const char US = '\u001f';
    private const string HashA = "0123456789abcdef0123456789abcdef01234567";
    private const string HashB = "fedcba9876543210fedcba9876543210fedcba98";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "GitDiagramHistoryTests", Guid.NewGuid().ToString("N"));

    public GitDiagramHistoryServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    #region IsValidCommitHash

    [Theory]
    [InlineData("a1b2c3d")]
    [InlineData("0123456789abcdef0123456789abcdef01234567")]
    [InlineData("deadbeef")]
    [InlineData("HEAD")]
    public void IsValidCommitHash_AcceptsHexAndHead(string hash) =>
        Assert.True(GitDiagramHistoryService.IsValidCommitHash(hash));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("--output=x")]
    [InlineData("-p")]
    [InlineData("HEAD~1")]
    [InlineData("HEAD^")]
    [InlineData("head")]
    [InlineData("A1B2C3D")]
    [InlineData("abc")]
    [InlineData("abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef012345678")] // 41 chars
    [InlineData("a1b2c3g")]
    [InlineData(" a1b2c3d")]
    [InlineData("a1b2c3d\n")]
    [InlineData("a1b2c3d:x")]
    [InlineData("main")]
    public void IsValidCommitHash_RejectsEverythingElse(string? hash) =>
        Assert.False(GitDiagramHistoryService.IsValidCommitHash(hash));

    #endregion

    #region IsSafeRelativePath

    [Theory]
    [InlineData("a.md")]
    [InlineData("docs/flow.mmd")]
    [InlineData("docs/sub dir/naïve file.md")]
    [InlineData("a-b/c-.md")]
    [InlineData("x..y.md")]
    [InlineData(".hidden/x.md")]
    public void IsSafeRelativePath_AcceptsRepositoryPaths(string path) =>
        Assert.True(GitDiagramHistoryService.IsSafeRelativePath(path));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../x")]
    [InlineData("docs/../../x")]
    [InlineData("docs\\..\\x")]
    [InlineData("..")]
    [InlineData("-x")]
    [InlineData("--output=x")]
    [InlineData("/abs")]
    [InlineData("\\abs")]
    [InlineData("C:\\x")]
    [InlineData("C:x")]
    [InlineData(":x")]
    [InlineData(":(glob)**")]
    [InlineData("a\0b")]
    public void IsSafeRelativePath_RejectsUnsafePaths(string? path) =>
        Assert.False(GitDiagramHistoryService.IsSafeRelativePath(path));

    [Fact]
    public void IsSafeRelativePath_CapsLength()
    {
        Assert.True(GitDiagramHistoryService.IsSafeRelativePath(new string('a', 4096)));
        Assert.False(GitDiagramHistoryService.IsSafeRelativePath(new string('a', 4097)));
    }

    #endregion

    #region ParseLogOutput

    private static string Record(string hash, string shortHash, string author, string date, string subject, params string[] paths) =>
        $"{RS}{hash}{US}{shortHash}{US}{author}{US}{date}{US}{subject}\n\n" + string.Concat(paths.Select(p => p + "\n"));

    [Fact]
    public void ParseLogOutput_ReadsFieldsNewestFirst()
    {
        var output = Record(HashA, "0123456", "Ada Lovelace", "2026-12-01T10:00:00+01:00", "Add login flow", "docs/flow.md")
                   + Record(HashB, "fedcba9", "Grace Hopper", "2026-11-30T09:30:00Z", "Initial", "docs/flow.md");

        var commits = GitDiagramHistoryService.ParseLogOutput(output, "docs/flow.md");

        Assert.Equal(2, commits.Count);
        Assert.Equal(HashA, commits[0].Hash);
        Assert.Equal("0123456", commits[0].ShortHash);
        Assert.Equal("Ada Lovelace", commits[0].Author);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(1)), commits[0].Date);
        Assert.Equal("Add login flow", commits[0].Subject);
        Assert.Equal("docs/flow.md", commits[0].PathAtCommit);
        Assert.Equal("Grace Hopper", commits[1].Author);
    }

    [Fact]
    public void ParseLogOutput_FollowsRenames()
    {
        var output = Record(HashA, "0123456", "A", "2026-12-02T00:00:00Z", "Rename", "docs/new name.md")
                   + Record(HashB, "fedcba9", "A", "2026-12-01T00:00:00Z", "Create", "old.md");

        var commits = GitDiagramHistoryService.ParseLogOutput(output, "docs/new name.md");

        Assert.Equal("docs/new name.md", commits[0].PathAtCommit);
        Assert.Equal("old.md", commits[1].PathAtCommit);
    }

    [Fact]
    public void ParseLogOutput_MissingPathUsesFallback()
    {
        var output = $"{RS}{HashA}{US}0123456{US}A{US}2026-12-01T00:00:00Z{US}Merge\n";
        var commits = GitDiagramHistoryService.ParseLogOutput(output, "flow.mmd");
        Assert.Equal("flow.mmd", Assert.Single(commits).PathAtCommit);
    }

    [Fact]
    public void ParseLogOutput_UnquotesCQuotedPaths()
    {
        var output = Record(HashA, "0123456", "A", "2026-12-01T00:00:00Z", "x", "\"tab\\there.md\"");
        Assert.Equal("tab\there.md", Assert.Single(GitDiagramHistoryService.ParseLogOutput(output, "f.md")).PathAtCommit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\n\n")]
    [InlineData("fatal: not a git repository")]
    public void ParseLogOutput_EmptyOrGarbage_ReturnsEmpty(string? output) =>
        Assert.Empty(GitDiagramHistoryService.ParseLogOutput(output, "a.md"));

    [Fact]
    public void ParseLogOutput_SkipsBadRecords()
    {
        var output = Record("nothex", "abc", "A", "2026-12-01T00:00:00Z", "bad hash", "a.md")
                   + Record(HashA, "0123456", "A", "not a date", "bad date", "a.md")
                   + $"{RS}{HashA}{US}too few fields\n"
                   + Record(HashB, "fedcba9", "A", "2026-12-01T00:00:00Z", "good", "a.md");

        var commit = Assert.Single(GitDiagramHistoryService.ParseLogOutput(output, "a.md"));
        Assert.Equal("good", commit.Subject);
    }

    [Fact]
    public void ParseLogOutput_KeepsUnicodeSubjectsAndCrlf()
    {
        var output = Record(HashA, "0123456", "Zoë Ünal", "2026-12-01T00:00:00Z", "Flussdiagramm ändern 🚀 — 図", "a.md").Replace("\n", "\r\n");
        var commit = Assert.Single(GitDiagramHistoryService.ParseLogOutput(output, "x.md"));
        Assert.Equal("Flussdiagramm ändern 🚀 — 図", commit.Subject);
        Assert.Equal("Zoë Ünal", commit.Author);
        Assert.Equal("a.md", commit.PathAtCommit);
    }

    [Fact]
    public void ParseLogOutput_BadShortHashFallsBackToPrefix()
    {
        var output = Record(HashA, "--evil", "A", "2026-12-01T00:00:00Z", "s", "a.md");
        Assert.Equal("0123456", Assert.Single(GitDiagramHistoryService.ParseLogOutput(output, "a.md")).ShortHash);
    }

    [Fact]
    public void ParseLogOutput_EmptySubjectIsAllowed()
    {
        var output = Record(HashA, "0123456", "A", "2026-12-01T00:00:00Z", "", "a.md");
        Assert.Equal(string.Empty, Assert.Single(GitDiagramHistoryService.ParseLogOutput(output, "a.md")).Subject);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(50, 50)]
    [InlineData(500, 500)]
    [InlineData(501, 500)]
    [InlineData(int.MaxValue, 500)]
    public void ClampMaxCount_Clamps(int requested, int expected) =>
        Assert.Equal(expected, GitDiagramHistoryService.ClampMaxCount(requested));

    #endregion

    #region Rejected arguments never reach git

    [Theory]
    [InlineData("--output=pwned", "a.md")]
    [InlineData("-p", "a.md")]
    [InlineData("HEAD~1", "a.md")]
    [InlineData("A1B2C3D", "a.md")]
    [InlineData("abc", "a.md")]
    [InlineData("0123456789abcdef0123456789abcdef012345678", "a.md")]
    [InlineData("a1b2c3d", "../x")]
    [InlineData("a1b2c3d", "-x")]
    [InlineData("a1b2c3d", "/abs")]
    [InlineData("a1b2c3d", "C:\\x")]
    [InlineData("a1b2c3d", ":x")]
    [InlineData("HEAD", "")]
    public async Task GetFileAtCommitAsync_InvalidArguments_ReturnsNullWithoutRunningGit(string hash, string path)
    {
        var (git, marker) = CreateFakeGit();
        var service = new GitDiagramHistoryService(git);

        var content = await service.GetFileAtCommitAsync(_root, hash, path);

        Assert.Null(content);
        if (marker != null) Assert.False(File.Exists(marker), "git must not be started for rejected arguments");
    }

    [Fact]
    public async Task FakeGit_IsStartedForValidArguments()
    {
        // Proves the marker technique above actually detects a git start
        var (git, marker) = CreateFakeGit();
        if (marker == null) return; // no shell scripts on Windows
        var service = new GitDiagramHistoryService(git);

        await service.GetFileAtCommitAsync(_root, "a1b2c3d", "a.md");

        Assert.True(File.Exists(marker));
    }

    [Fact]
    public async Task MissingGit_NeverThrows()
    {
        var service = new GitDiagramHistoryService(Path.Combine(_root, "no-such-git"));
        var file = Path.Combine(_root, "a.md");
        File.WriteAllText(file, "graph TD\nA-->B\n");

        Assert.Null(await service.LocateAsync(file));
        Assert.Empty(await service.GetFileHistoryAsync(file));
        Assert.Null(await service.GetFileAtCommitAsync(_root, "HEAD", "a.md"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankInputs_ReturnEmpty(string path)
    {
        var service = new GitDiagramHistoryService();
        Assert.Null(await service.LocateAsync(path));
        Assert.Empty(await service.GetFileHistoryAsync(path));
        Assert.Null(await service.GetFileAtCommitAsync(path, "HEAD", "a.md"));
    }

    [Fact]
    public async Task MissingRepositoryRoot_ReturnsNull()
    {
        var service = new GitDiagramHistoryService();
        Assert.Null(await service.GetFileAtCommitAsync(Path.Combine(_root, "missing"), "HEAD", "a.md"));
    }

    /// <summary>A "git" that records being started (POSIX only); marker is null on Windows.</summary>
    private (string Git, string? Marker) CreateFakeGit()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return (Path.Combine(_root, "no-such-git.exe"), null);

        var marker = Path.Combine(_root, "git-was-run");
        var script = Path.Combine(_root, "fake-git.sh");
        File.WriteAllText(script, $"#!/bin/sh\ntouch '{marker}'\nexit 1\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return (script, marker);
    }

    #endregion
}
