using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="SubDiagramNavigationService.Resolve"/> and <see cref="SubDiagramNavigationService.IsDiagramTarget(CrossFileLinkResolution?)"/>:
/// resolver kinds → link states, <c>#diagram-N</c>, Markdown with / without a fence, unsaved files,
/// traversal, UNC / drive / scheme, symlink escape and both separators. Paths are Linux-style and go
/// through <see cref="N"/> (/ws → C:\ws on Windows); the fakes accept the raw and the full form.
/// </summary>
public class SubDiagramResolveTests
{
    private const string Root = "/ws";
    private const string Active = "/ws/sys/system.mmd";

    private static readonly string[] RawFiles =
    {
        "/ws/sys/system.mmd", "/ws/sys/payments.mmd", "/ws/sys/ledger.mermaid", "/ws/docs/with-fence.md",
        "/ws/docs/no-fence.md", "/ws/docs/huge.md", "/ws/sys/sub/deep.mmd", "/ws/sys/my file.mmd", "/ws/top.mmd",
        "/ws/linked/escape.mmd", "/outside/secret.mmd"
    };

    private static readonly HashSet<string> Files = new(RawFiles.Concat(RawFiles.Select(N)), StringComparer.Ordinal);

    private static readonly Dictionary<string, string> Texts = new(StringComparer.Ordinal)
    {
        [N("/ws/docs/with-fence.md")] = "# Doc\n\n```mermaid\nflowchart LR\n  A-->B\n```\n",
        [N("/ws/docs/no-fence.md")] = "# Doc\n\nJust text.\n",
        [N("/ws/docs/huge.md")] = new string('x', SubDiagramNavigationService.MaxReadBytes + 10) + "\n```mermaid\nflowchart LR\n  A-->B\n```\n"
    };

    private static string N(string path) => Path.GetFullPath(path);

    private static string? ReadText(string path) => Texts.TryGetValue(path, out var text) ? text : Texts.GetValueOrDefault(N(path));

    private static SubDiagramNavigationService Service(Func<string, string?>? links = null) =>
        new(new CrossFileLinkResolverService(p => Files.Contains(p), links ?? (_ => null), StringComparison.Ordinal), ReadText);

    private static SubDiagramLink Link(string target) => new(0, "A", target, null, SubDiagramLinkSource.ClickHrefDirective, 3);

    private static SubDiagramResolution Resolve(string target, string? active = Active, string? root = Root) =>
        Service().Resolve(Link(target), active, root);

    [Theory]
    [InlineData("payments.mmd", "/ws/sys/payments.mmd", "sys/payments.mmd")]
    [InlineData("./ledger.mermaid", "/ws/sys/ledger.mermaid", "sys/ledger.mermaid")]
    [InlineData("sub/deep.mmd", "/ws/sys/sub/deep.mmd", "sys/sub/deep.mmd")]
    [InlineData("sub\\deep.mmd", "/ws/sys/sub/deep.mmd", "sys/sub/deep.mmd")]
    [InlineData("../top.mmd", "/ws/top.mmd", "top.mmd")]
    [InlineData("/top.mmd", "/ws/top.mmd", "top.mmd")]
    [InlineData("my%20file.mmd", "/ws/sys/my file.mmd", "sys/my file.mmd")]
    public void LocalMermaidFiles_AreOk(string target, string expectedFull, string expectedRelative)
    {
        var r = Resolve(target);
        Assert.Equal(SubDiagramLinkState.Ok, r.State);
        Assert.Equal(N(expectedFull), r.FullPath);
        Assert.Equal(expectedRelative, r.RelativePath);
        Assert.Equal(0, r.TargetDiagramIndex);
        Assert.Null(r.Reason);
    }

    [Theory]
    [InlineData("payments.mmd#diagram-1", 0)]
    [InlineData("../docs/no-fence.md#diagram-3", 2)]
    [InlineData("../docs/with-fence.md#DIAGRAM-2", 1)]
    public void DiagramFragment_SetsTargetIndex(string target, int index)
    {
        var r = Resolve(target);
        Assert.Equal(SubDiagramLinkState.Ok, r.State);
        Assert.Equal(index, r.TargetDiagramIndex);
    }

    [Fact]
    public void Markdown_WithFence_IsOkAtIndexZero()
    {
        var r = Resolve("../docs/with-fence.md");
        Assert.Equal(SubDiagramLinkState.Ok, r.State);
        Assert.Equal(0, r.TargetDiagramIndex);
        Assert.Equal(N("/ws/docs/with-fence.md"), r.FullPath);
    }

    [Theory]
    [InlineData("../docs/no-fence.md")]
    [InlineData("../docs/no-fence.md#some-heading")]
    public void Markdown_WithoutFence_IsNotADiagram(string target)
    {
        var r = Resolve(target);
        Assert.Equal(SubDiagramLinkState.NotADiagram, r.State);
        Assert.Contains("no-fence.md", r.Reason);
        Assert.Null(r.TargetDiagramIndex);
    }

    [Fact]
    public void Markdown_OverTwoMegabytes_OnlyFirstTwoMegabytesAreScanned()
    {
        Assert.Equal(SubDiagramLinkState.NotADiagram, Resolve("../docs/huge.md").State);
    }

    [Fact]
    public void Markdown_ReadFailure_IsNotADiagram()
    {
        var service = new SubDiagramNavigationService(new CrossFileLinkResolverService(p => Files.Contains(p), _ => null, StringComparison.Ordinal),
            _ => throw new IOException("locked"));
        Assert.Equal(SubDiagramLinkState.NotADiagram, service.Resolve(Link("../docs/with-fence.md"), Active, Root).State);
    }

    [Fact]
    public void Missing_IsBroken_WithFullPath()
    {
        var r = Resolve("missing.mmd");
        Assert.Equal(SubDiagramLinkState.Broken, r.State);
        Assert.Equal(N("/ws/sys/missing.mmd"), r.FullPath);
        Assert.StartsWith("Not found", r.Reason);
    }

    [Theory]
    [InlineData("../../outside/secret.mmd")]
    [InlineData("../../../etc/x.mmd")]
    [InlineData("..\\..\\outside\\secret.mmd")]
    public void Traversal_IsBlocked(string target)
    {
        var r = Resolve(target);
        Assert.Equal(SubDiagramLinkState.Blocked, r.State);
        Assert.StartsWith(CrossFileLinkResolverService.OutsideWorkspacePrefix, r.Reason);
        Assert.Null(r.FullPath);
    }

    [Theory]
    [InlineData("//server/share/x.mmd", CrossFileLinkResolverService.NetworkPathMessage)]
    [InlineData("\\\\server\\share\\x.mmd", CrossFileLinkResolverService.NetworkPathMessage)]
    [InlineData("C:/Windows/x.mmd", CrossFileLinkResolverService.AbsolutePathMessage)]
    [InlineData("file:///ws/x.mmd", "file: links are blocked")]
    public void NetworkDriveAndScheme_AreBlocked(string target, string reason)
    {
        var r = Resolve(target);
        Assert.Equal(SubDiagramLinkState.Blocked, r.State);
        Assert.Equal(reason, r.Reason);
    }

    [Fact]
    public void ExternalUrl_IsBlocked()
    {
        var r = Resolve("https://example.com/x.mmd");
        Assert.Equal(SubDiagramLinkState.Blocked, r.State);
        Assert.NotNull(r.Reason);
    }

    [Fact]
    public void SymlinkEscape_IsBlocked()
    {
        var service = Service(p => p == N("/ws/linked") || p == "/ws/linked" ? N("/outside") : null);
        var r = service.Resolve(Link("../linked/escape.mmd"), Active, Root);
        Assert.Equal(SubDiagramLinkState.Blocked, r.State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void UnsavedFile_WithoutWorkspace_IsBlockedWithSaveFirst(string? active)
    {
        var r = Resolve("payments.mmd", active, null);
        Assert.Equal(SubDiagramLinkState.Blocked, r.State);
        Assert.Equal(CrossFileLinkResolverService.SaveFirstMessage, r.Reason);
    }

    [Fact]
    public void NoWorkspace_ContainsInParentFolder()
    {
        Assert.Equal(SubDiagramLinkState.Ok, Resolve("sub/deep.mmd", Active, null).State);
        Assert.Equal(SubDiagramLinkState.Blocked, Resolve("../top.mmd", Active, null).State);
    }

    [Fact]
    public void NullOrBlankTarget_IsBroken()
    {
        Assert.Equal(SubDiagramLinkState.Broken, Service().Resolve(null!, Active, Root).State);
        Assert.Equal(SubDiagramLinkState.Broken, Service().Resolve(Link("  "), Active, Root).State);
    }

    [Fact]
    public void RawRootForm_AlsoResolves()
    {
        // The resolver normalizes with GetFullPath, so a raw "/ws" root and a full root agree
        var r = Service().Resolve(Link("payments.mmd"), N(Active), N(Root));
        Assert.Equal(SubDiagramLinkState.Ok, r.State);
        Assert.Equal(N("/ws/sys/payments.mmd"), r.FullPath);
    }

    #region IsDiagramTarget

    [Theory]
    [InlineData("/ws/a.mmd", null, true)]
    [InlineData("/ws/a.MERMAID", null, true)]
    [InlineData("/ws/a.md", 1, true)]
    [InlineData("/ws/a.md", null, false)]
    [InlineData("/ws/a.markdown", 0, true)]
    public void IsDiagramTarget_LocalFiles(string path, int? diagramIndex, bool expected)
    {
        var resolution = new CrossFileLinkResolution(CrossFileLinkKind.LocalFile, N(path), "a", null) { DiagramIndex = diagramIndex };
        Assert.Equal(expected, SubDiagramNavigationService.IsDiagramTarget(resolution));
    }

    [Fact]
    public void IsDiagramTarget_NonLocalKinds_AreFalse()
    {
        Assert.False(SubDiagramNavigationService.IsDiagramTarget(null));
        Assert.False(SubDiagramNavigationService.IsDiagramTarget(new CrossFileLinkResolution(CrossFileLinkKind.Broken, N("/ws/a.mmd"), null, "x")));
        Assert.False(SubDiagramNavigationService.IsDiagramTarget(new CrossFileLinkResolution(CrossFileLinkKind.ExternalUrl, null, null, null)));
        Assert.False(SubDiagramNavigationService.IsDiagramTarget(new CrossFileLinkResolution(CrossFileLinkKind.AnchorOnly, N("/ws/a.mmd"), null, null)));
    }

    [Fact]
    public void IsDiagramTarget_MarkdownWithReader_ChecksForFence()
    {
        var with = new CrossFileLinkResolution(CrossFileLinkKind.LocalFile, N("/ws/docs/with-fence.md"), null, null);
        var without = new CrossFileLinkResolution(CrossFileLinkKind.LocalFile, N("/ws/docs/no-fence.md"), null, null);
        Assert.True(SubDiagramNavigationService.IsDiagramTarget(with, ReadText));
        Assert.False(SubDiagramNavigationService.IsDiagramTarget(without, ReadText));
    }

    #endregion
}
