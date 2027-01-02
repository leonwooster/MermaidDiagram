using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public sealed class DiagramVersionSourceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DiagramVersionSourceTests", Guid.NewGuid().ToString("N"));

    public DiagramVersionSourceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void GitSpec_WithPath()
    {
        Assert.True(DiagramVersionSource.TryParseSpec("git:main:docs/a.md", out var r, out var error));
        Assert.Null(error);
        Assert.Equal(DiagramVersionKind.GitRef, r!.Kind);
        Assert.Equal("main", r.Value);
        Assert.Equal("docs/a.md", r.RelativePath);
        Assert.Equal("main:docs/a.md", r.DisplayLabel);
    }

    [Fact]
    public void GitSpec_WithoutPath_HashAndNavigation()
    {
        Assert.True(DiagramVersionSource.TryParseSpec("git:origin/main~2", out var r, out _));
        Assert.Equal("origin/main~2", r!.Value);
        Assert.Null(r.RelativePath);

        var hash = new string('a', 40);
        Assert.True(DiagramVersionSource.TryParseSpec("git:" + hash + ":x.mmd", out r, out _));
        Assert.Equal(DiagramVersionKind.GitCommit, r!.Kind);
        Assert.True(DiagramVersionSource.TryParseSpec(hash, out r, out _));
        Assert.Equal(DiagramVersionKind.GitCommit, r!.Kind);
        Assert.True(DiagramVersionSource.TryParseSpec("git:abc1234", out r, out _));
    }

    [Theory]
    [InlineData("git:", "invalid git ref")]
    [InlineData("git:-evil", "invalid git ref")]
    [InlineData("git:a..b:x.md", "invalid git ref")]
    [InlineData("git:main:", "invalid repository path")]
    [InlineData("git:main:../x.md", "invalid repository path")]
    [InlineData("git:main:/etc/passwd", "invalid repository path")]
    [InlineData("local:../../x", "invalid local version id")]
    [InlineData("ref:--all", "invalid git ref")]
    [InlineData("  ", "empty version spec")]
    public void InvalidSpecs(string spec, string expected)
    {
        Assert.False(DiagramVersionSource.TryParseSpec(spec, out var r, out var error));
        Assert.Null(r);
        Assert.Equal(expected, error);
    }

    [Fact]
    public void LocalRefAndComboTags()
    {
        Assert.True(DiagramVersionSource.TryParseSpec("local:20270102T100000000Z-0123456789ab", out var r, out _));
        Assert.Equal(DiagramVersionKind.LocalVersion, r!.Kind);
        Assert.True(DiagramVersionSource.TryParseSpec("ref:release/2.1", out r, out _));
        Assert.Equal((DiagramVersionKind.GitRef, "release/2.1"), (r!.Kind, r.Value));
        Assert.True(DiagramVersionSource.TryParseSpec("working", out r, out _));
        Assert.Equal(DiagramVersionKind.WorkingCopy, r!.Kind);
        Assert.True(DiagramVersionSource.TryParseSpec("disk", out r, out _));
        Assert.Equal((DiagramVersionKind.Disk, (string?)null), (r!.Kind, r.Value));
    }

    [Theory]
    [InlineData("docs/a.md")]
    [InlineData(@"C:\docs\a.md")]
    [InlineData(@"D:\work tree\b:c.mmd")]
    [InlineData("/home/u/a.mmd")]
    public void PlainPaths_IncludingDriveColons_AreDisk(string path)
    {
        Assert.True(DiagramVersionSource.TryParseSpec(path, out var r, out _));
        Assert.Equal(DiagramVersionKind.Disk, r!.Kind);
        Assert.Equal(path, r.Value);
    }

    [Fact]
    public async Task Resolve_DispatchesByKind()
    {
        var file = Path.Combine(_root, "a.mmd");
        File.WriteAllText(file, "graph TD\n DISK");
        var other = Path.Combine(_root, "b.mmd");
        File.WriteAllText(other, "graph TD\n OTHER");
        var store = new LocalVersionStore(Path.Combine(_root, "versions"));
        var local = store.Capture(file, "graph TD\n LOCAL", LocalVersionReason.Manual)!;
        var runner = new ScriptedGitRunner
        {
            Respond = a => a[0] == "rev-parse" ? (0, _root) : (0, "graph TD\n GIT " + a[^1])
        };
        var git = new GitRepositoryService(runner);

        async Task<string?> R(string spec, string? editor = null)
        {
            Assert.True(DiagramVersionSource.TryParseSpec(spec, out var r, out _));
            return await DiagramVersionSource.ResolveAsync(r!, file, editor, git, store, CancellationToken.None);
        }

        Assert.Equal("graph TD\n EDITOR", await R("working", "graph TD\n EDITOR"));
        Assert.Equal("graph TD\n DISK", await R("working"));
        Assert.Equal("graph TD\n DISK", await R("disk"));
        Assert.Equal("graph TD\n OTHER", await R(other));
        Assert.Equal("graph TD\n LOCAL", await R("local:" + local.Id));
        Assert.Equal("graph TD\n GIT main:a.mmd", await R("git:main"));
        Assert.Equal("graph TD\n GIT main:docs/x.md", await R("git:main:docs/x.md"));
        Assert.Null(await R(Path.Combine(_root, "missing.mmd")));

        Assert.True(DiagramVersionSource.TryParseSpec("git:main", out var gitRef, out _));
        Assert.Null(await DiagramVersionSource.ResolveAsync(gitRef!, file, null, null, store, CancellationToken.None));
        Assert.True(DiagramVersionSource.TryParseSpec("local:" + local.Id, out var localRef, out _));
        Assert.Null(await DiagramVersionSource.ResolveAsync(localRef!, file, null, git, null, CancellationToken.None));
    }
}
