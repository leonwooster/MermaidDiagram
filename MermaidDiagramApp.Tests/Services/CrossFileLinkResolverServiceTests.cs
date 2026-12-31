using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="CrossFileLinkResolverService"/>: containment, scheme blocking (including disguised
/// schemes), anchors, symlink escape and case handling. Uses fake file-system delegates and Linux-style
/// paths; the resolver works on <see cref="Path.GetFullPath(string)"/> output (/ws → C:\ws on Windows),
/// so the fakes and expected paths go through <see cref="N"/> and the rules run identically on any OS.
/// </summary>
public class CrossFileLinkResolverServiceTests
{
    private const string Root = "/ws";
    private const string Active = "/ws/docs/a.md";

    private static readonly HashSet<string> ExistingFiles = new(new[]
    {
        "/ws/docs/a.md", "/ws/docs/b.md", "/ws/guide.md", "/ws/docs/sub/c.mmd", "/ws/docs/my file.md", "/ws/docs/b.png"
    }.Select(N), StringComparer.Ordinal);

    /// <summary>The platform's full path for a Linux-style test path.</summary>
    private static string N(string path) => Path.GetFullPath(path);

    private static CrossFileLinkResolverService Resolver(Func<string, string?>? links = null, StringComparison comparison = StringComparison.Ordinal) =>
        new(path => ExistingFiles.Contains(path), links ?? (_ => null), comparison);

    private static CrossFileLinkResolution Resolve(string? target, string? active = Active, string? root = Root) =>
        Resolver().Resolve(target, active, root);

    #region Local files

    [Fact]
    public void RelativeSibling_IsLocalFile()
    {
        var r = Resolve("b.md");
        Assert.Equal(CrossFileLinkKind.LocalFile, r.Kind);
        Assert.Equal(N("/ws/docs/b.md"), r.FullPath);
        Assert.Equal("docs/b.md", r.RelativePath);
        Assert.Null(r.Reason);
        Assert.Null(r.BrokenReason);
    }

    [Theory]
    [InlineData("./b.md", "/ws/docs/b.md")]
    [InlineData("../guide.md", "/ws/guide.md")]
    [InlineData("sub/c.mmd", "/ws/docs/sub/c.mmd")]
    [InlineData("sub/../b.md", "/ws/docs/b.md")]
    [InlineData("sub\\c.mmd", "/ws/docs/sub/c.mmd")]
    [InlineData("my%20file.md", "/ws/docs/my file.md")]
    [InlineData("<my file.md>", "/ws/docs/my file.md")]
    [InlineData("  b.md  ", "/ws/docs/b.md")]
    public void RelativeForms_Resolve(string target, string expected)
    {
        var r = Resolve(target);
        Assert.Equal(CrossFileLinkKind.LocalFile, r.Kind);
        Assert.Equal(N(expected), r.FullPath);
    }

    [Fact]
    public void RootRelative_WithWorkspace()
    {
        var r = Resolve("/docs/b.md");
        Assert.Equal(CrossFileLinkKind.LocalFile, r.Kind);
        Assert.Equal(N("/ws/docs/b.md"), r.FullPath);
    }

    [Fact]
    public void RootRelative_WithoutWorkspace_IsBroken()
    {
        var r = Resolve("/docs/b.md", Active, null);
        Assert.Equal(CrossFileLinkKind.Broken, r.Kind);
        Assert.Equal(CrossFileLinkResolverService.RootRelativeNeedsWorkspaceMessage, r.Reason);
    }

    [Fact]
    public void NoWorkspace_ContainedInActiveFolder()
    {
        Assert.Equal(CrossFileLinkKind.LocalFile, Resolve("b.md", Active, null).Kind);
        var r = Resolve("../guide.md", Active, null);
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(BrokenLinkReason.OutsideWorkspace, r.BrokenReason);
    }

    [Fact]
    public void UntitledTab_RelativeNeedsSave()
    {
        var r = Resolve("b.md", null, Root);
        Assert.Equal(CrossFileLinkKind.Broken, r.Kind);
        Assert.Equal(CrossFileLinkResolverService.SaveFirstMessage, r.Reason);
    }

    [Fact]
    public void UntitledTab_HttpStillWorks()
    {
        Assert.Equal(CrossFileLinkKind.ExternalUrl, Resolve("https://example.com", null, null).Kind);
    }

    [Fact]
    public void MissingFile_IsBrokenFileNotFound()
    {
        var r = Resolve("adr/0009.md");
        Assert.Equal(CrossFileLinkKind.Broken, r.Kind);
        Assert.Equal(BrokenLinkReason.FileNotFound, r.BrokenReason);
        Assert.Equal("Not found: adr/0009.md", r.Reason);
        Assert.Equal(N("/ws/docs/adr/0009.md"), r.FullPath);
    }

    [Fact]
    public void UnsupportedFileType_IsBlocked()
    {
        var r = Resolve("b.png");
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(BrokenLinkReason.UnsupportedFileType, r.BrokenReason);
        Assert.Equal(CrossFileLinkResolverService.UnsupportedFileTypeMessage, r.Reason);
    }

    [Theory]
    [InlineData("script.exe")]
    [InlineData("run.bat")]
    [InlineData("folder/")]
    public void NonDocumentTargets_AreBlocked(string target)
    {
        Assert.Equal(BrokenLinkReason.UnsupportedFileType, Resolve(target).BrokenReason);
    }

    #endregion

    #region Containment

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("../../x.md")]
    [InlineData("docs/../../../x.md")]
    [InlineData("%2e%2e/%2e%2e/x.md")]
    [InlineData("..%2f..%2fx.md")]
    [InlineData("/../x.md")]
    [InlineData("..\\..\\x.md")]
    public void Traversal_IsBlockedOutsideWorkspace(string target)
    {
        var r = Resolve(target);
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(BrokenLinkReason.OutsideWorkspace, r.BrokenReason);
        Assert.StartsWith(CrossFileLinkResolverService.OutsideWorkspacePrefix, r.Reason);
    }

    [Fact]
    public void SiblingPrefixFolder_IsOutside()
    {
        Assert.False(CrossFileLinkResolverService.IsInsideRoot("/ws-evil/a.md", "/ws", StringComparison.Ordinal));
        Assert.True(CrossFileLinkResolverService.IsInsideRoot("/ws/a.md", "/ws/", StringComparison.Ordinal));
        Assert.True(CrossFileLinkResolverService.IsInsideRoot("/ws/x/../a.md", "/ws", StringComparison.Ordinal));
        Assert.False(CrossFileLinkResolverService.IsInsideRoot("/ws/../a.md", "/ws", StringComparison.Ordinal));
        Assert.False(CrossFileLinkResolverService.IsInsideRoot("", "/ws", StringComparison.Ordinal));
    }

    [Fact]
    public void CaseInsensitiveContainment_WhenInjected()
    {
        Assert.True(CrossFileLinkResolverService.IsInsideRoot("/WS/Docs/a.md", "/ws", StringComparison.OrdinalIgnoreCase));
        Assert.False(CrossFileLinkResolverService.IsInsideRoot("/WS/Docs/a.md", "/ws", StringComparison.Ordinal));

        var resolver = new CrossFileLinkResolverService(_ => true, _ => null, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CrossFileLinkKind.LocalFile, resolver.Resolve("b.md", "/WS/docs/a.md", "/ws").Kind);
        var strict = new CrossFileLinkResolverService(_ => true, _ => null, StringComparison.Ordinal);
        Assert.Equal(CrossFileLinkKind.Blocked, strict.Resolve("b.md", "/WS/docs/a.md", "/ws").Kind);
    }

    [Fact]
    public void SymlinkEscape_IsBlocked()
    {
        var resolver = Resolver(path => path == N("/ws/docs/b.md") ? N("/etc/secret.md") : null);
        var r = resolver.Resolve("b.md", Active, Root);
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(BrokenLinkReason.OutsideWorkspace, r.BrokenReason);
    }

    [Fact]
    public void SymlinkedFolderEscape_IsBlocked()
    {
        var resolver = Resolver(path => path == N("/ws/docs/sub") ? N("/outside/real") : null);
        Assert.Equal(CrossFileLinkKind.Blocked, resolver.Resolve("sub/c.mmd", Active, Root).Kind);
    }

    [Fact]
    public void SymlinkInsideWorkspace_IsAllowed()
    {
        var resolver = Resolver(path => path == N("/ws/docs/b.md") ? N("/ws/guide.md") : null);
        Assert.Equal(CrossFileLinkKind.LocalFile, resolver.Resolve("b.md", Active, Root).Kind);
    }

    [Fact]
    public void ResolveLinkTargetThrowing_IsTreatedAsNoLink()
    {
        var resolver = Resolver(_ => throw new IOException("denied"));
        Assert.Equal(CrossFileLinkKind.LocalFile, resolver.Resolve("b.md", Active, Root).Kind);
    }

    #endregion

    #region Schemes

    [Theory]
    [InlineData("javascript:alert(1)", "javascript")]
    [InlineData("JAVASCRIPT:alert(1)", "javascript")]
    [InlineData("java&#9;script:alert(1)", "javascript")]
    [InlineData("java\tscript:alert(1)", "javascript")]
    [InlineData("javascript&colon;alert(1)", "javascript")]
    [InlineData(" javascript:alert(1)", "javascript")]
    [InlineData("vbscript:msgbox", "vbscript")]
    [InlineData("data:text/html,<script>alert(1)</script>", "data")]
    [InlineData("file:///C:/x.md", "file")]
    [InlineData("mailto:a@b.c", "mailto")]
    [InlineData("ms-settings:display", "ms-settings")]
    [InlineData("custom+app:open", "custom+app")]
    public void Schemes_AreBlocked(string target, string scheme)
    {
        var r = Resolve(target);
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(BrokenLinkReason.BlockedScheme, r.BrokenReason);
        Assert.Equal($"{scheme}: links are blocked", r.Reason);
    }

    [Theory]
    [InlineData("\\\\server\\share\\x.md")]
    [InlineData("//evil.com/x.md")]
    [InlineData("/\\evil.com/x.md")]
    [InlineData("%2f%2fevil.com/x.md")]
    public void NetworkPaths_AreBlocked(string target)
    {
        var r = Resolve(target);
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(CrossFileLinkResolverService.NetworkPathMessage, r.Reason);
    }

    [Theory]
    [InlineData("C:\\x.md")]
    [InlineData("C:/x.md")]
    [InlineData("c:x.md")]
    public void DrivePaths_AreBlocked(string target)
    {
        var r = Resolve(target);
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(CrossFileLinkResolverService.AbsolutePathMessage, r.Reason);
    }

    [Fact]
    public void Https_WithQueryAndFragment_IsExternal()
    {
        var r = Resolve("https://example.com/a?b#c");
        Assert.Equal(CrossFileLinkKind.ExternalUrl, r.Kind);
        Assert.Equal("https://example.com/a?b#c", r.ExternalUrl);
        Assert.Null(r.FullPath);
    }

    [Theory]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("HTTPS://Example.COM/Path", "https://example.com/Path")]
    [InlineData("https://example.com/a&amp;b", "https://example.com/a&b")]
    public void Http_IsNormalized(string target, string expected)
    {
        var r = Resolve(target);
        Assert.Equal(CrossFileLinkKind.ExternalUrl, r.Kind);
        Assert.Equal(expected, r.ExternalUrl);
    }

    [Fact]
    public void Https_WithCredentials_IsBlocked()
    {
        var r = Resolve("https://user:pw@x.com");
        Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
        Assert.Equal(BrokenLinkReason.BlockedScheme, r.BrokenReason);
        Assert.Equal(CrossFileLinkResolverService.CredentialsMessage, r.Reason);
    }

    [Theory]
    [InlineData("https://")]
    [InlineData("http:///path")]
    public void Http_WithoutHost_IsBlocked(string target)
    {
        Assert.Equal(CrossFileLinkKind.Blocked, Resolve(target).Kind);
    }

    #endregion

    #region Invalid input

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<>")]
    [InlineData("a%00b.md")]
    [InlineData("a|b.md")]
    [InlineData("a*b.md")]
    [InlineData("a?b.md")]
    [InlineData("a\"b.md")]
    [InlineData("sub/a:b.md")]
    public void Invalid_IsBrokenInvalidPath(string? target)
    {
        var r = Resolve(target);
        Assert.Equal(CrossFileLinkKind.Broken, r.Kind);
        Assert.Equal(BrokenLinkReason.InvalidPath, r.BrokenReason);
    }

    [Fact]
    public void TooLong_IsInvalid()
    {
        Assert.Equal(BrokenLinkReason.InvalidPath, Resolve(new string('a', 2046) + ".md").BrokenReason);
        Assert.Equal(CrossFileLinkKind.Broken, Resolve(new string('a', 2045) + ".md").Kind); // ≤ 2048 passes the length rule, then not found
        Assert.Equal(BrokenLinkReason.FileNotFound, Resolve(new string('a', 2045) + ".md").BrokenReason);
    }

    #endregion

    #region Fragments and anchors

    [Fact]
    public void AnchorOnly_UsesActiveFile()
    {
        var r = Resolve("#Setup Guide");
        Assert.Equal(CrossFileLinkKind.AnchorOnly, r.Kind);
        Assert.Equal(Active, r.FullPath);
        Assert.Equal("setup guide", r.Anchor);
        Assert.Equal(3, CrossFileLinkResolverService.ResolveAnchorLine("# Intro\n\n## Setup Guide\n", true, r));
    }

    [Fact]
    public void AnchorOnly_PercentEncoded()
    {
        Assert.Equal("setup-guide", Resolve("#Setup%2DGuide").Anchor);
    }

    [Fact]
    public void DiagramFragment()
    {
        var r = Resolve("b.md#diagram-2");
        Assert.Equal(CrossFileLinkKind.LocalFile, r.Kind);
        Assert.Equal(1, r.DiagramIndex);
        Assert.Null(r.Anchor);
        Assert.Equal(9, CrossFileLinkResolverService.ResolveAnchorLine("# T\n```mermaid\ngraph TD\n```\n\ntext\n\n\n```mermaid\npie\n```", true, r));
    }

    [Fact]
    public void DiagramZero_IsAHeadingAnchor()
    {
        var r = Resolve("b.md#diagram-0");
        Assert.Null(r.DiagramIndex);
        Assert.Equal("diagram-0", r.Anchor);
    }

    [Fact]
    public void LineFragment()
    {
        var r = Resolve("b.md#L10");
        Assert.Equal(10, r.Line);
        var text = string.Join("\n", Enumerable.Range(1, 12).Select(i => "line " + i));
        Assert.Equal(10, CrossFileLinkResolverService.ResolveAnchorLine(text, true, r));
        Assert.Null(CrossFileLinkResolverService.ResolveAnchorLine("short", true, r));
    }

    [Fact]
    public void HeadingAnchor_IsLowerCasedAndMatchedBySlug()
    {
        var r = Resolve("../guide.md#Getting-Started");
        Assert.Equal("getting-started", r.Anchor);
        Assert.Equal(4, CrossFileLinkResolverService.ResolveAnchorLine("# Guide\n\ntext\n## Getting Started!\n", true, r));
    }

    [Fact]
    public void DuplicateHeadings_UseSluggerSuffix()
    {
        var r = Resolve("b.md#notes-1");
        Assert.Equal(3, CrossFileLinkResolverService.ResolveAnchorLine("# Notes\n\n# Notes\n", true, r));
    }

    [Fact]
    public void MmdDiagramAnchor_UsesHeaderLine()
    {
        var r = Resolve("sub/c.mmd#diagram-1");
        Assert.Equal(0, r.DiagramIndex);
        Assert.Equal(3, CrossFileLinkResolverService.ResolveAnchorLine("%% title\n\ngraph TD\nA-->B", false, r));
    }

    [Fact]
    public void MmdHeadingAnchor_IsNull()
    {
        var r = Resolve("sub/c.mmd#intro");
        Assert.Null(CrossFileLinkResolverService.ResolveAnchorLine("graph TD", false, r));
    }

    [Fact]
    public void ResolveAnchorLine_NoAnchorOrMiss_IsNull()
    {
        Assert.Null(CrossFileLinkResolverService.ResolveAnchorLine("# A", true, Resolve("b.md")));
        Assert.Null(CrossFileLinkResolverService.ResolveAnchorLine("# A", true, Resolve("b.md#zzz")));
        Assert.Null(CrossFileLinkResolverService.ResolveAnchorLine("# A", true, Resolve("b.md#diagram-3")));
        Assert.Null(CrossFileLinkResolverService.ResolveAnchorLine(null, true, Resolve("b.md#a")));
        Assert.Null(CrossFileLinkResolverService.ResolveAnchorLine("# A", true, null!));
    }

    [Fact]
    public void EmptyFragment_IsPlainLocalFile()
    {
        var r = Resolve("b.md#");
        Assert.Equal(CrossFileLinkKind.LocalFile, r.Kind);
        Assert.Null(r.Anchor);
        Assert.Null(r.Line);
        Assert.Null(r.DiagramIndex);
    }

    [Fact]
    public void FragmentPercentDecodingDoesNotAffectPath()
    {
        var r = Resolve("b.md#a%23b");
        Assert.Equal(N("/ws/docs/b.md"), r.FullPath);
        Assert.Equal("a#b", r.Anchor);
    }

    #endregion

    [Fact]
    public void DefaultResolver_RealFileSystem()
    {
        var root = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "a.md"), "# A");
            var resolver = new CrossFileLinkResolverService();
            var active = Path.Combine(root, "index.md");

            Assert.Equal(CrossFileLinkKind.LocalFile, resolver.Resolve("a.md", active, root).Kind);
            Assert.Equal(CrossFileLinkKind.Broken, resolver.Resolve("missing.md", active, root).Kind);
            Assert.Equal(OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal, resolver.PathComparison);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void DefaultResolver_SymlinkEscape_OnRealFileSystem()
    {
        var root = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());
        var outside = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.md"), "# S");
            try
            {
                File.CreateSymbolicLink(Path.Combine(root, "link.md"), Path.Combine(outside, "secret.md"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return; // symlinks need privileges on some Windows setups
            }

            var r = new CrossFileLinkResolverService().Resolve("link.md", Path.Combine(root, "index.md"), root);
            Assert.Equal(CrossFileLinkKind.Blocked, r.Kind);
            Assert.Equal(BrokenLinkReason.OutsideWorkspace, r.BrokenReason);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
            try { Directory.Delete(outside, true); } catch (IOException) { }
        }
    }
}
