using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="WorkspaceExplorerService.ValidateLinks(WorkspaceExplorerSnapshot, Func{string, string?}, CrossFileLinkResolverService)"/>: reasons, messages, ordering.</summary>
public class WorkspaceLinkValidationTests
{
    private const string Root = WorkspaceExplorerServiceTests.Root;

    private const string Guide = "# Guide\n\n## Setup\n\n```mermaid\ngraph TD\n```\n\n```mermaid\npie\n```\n";

    private static IReadOnlyList<BrokenLinkDiagnostic> Validate(string sourceText, string sourcePath = "a.md")
    {
        var snapshot = WorkspaceExplorerServiceTests.Scan(new Dictionary<string, string>
        {
            [sourcePath] = sourceText,
            ["guide.md"] = Guide,
            ["docs/flow.mmd"] = "%% c\ngraph TD\nA-->B\n",
        });
        return snapshot.BrokenLinks;
    }

    private static BrokenLinkDiagnostic One(string sourceText) => Assert.Single(Validate(sourceText));

    [Theory]
    [InlineData("[x](guide.md)")]
    [InlineData("[x](guide.md#setup)")]
    [InlineData("[x](guide.md#Setup)")]
    [InlineData("[x](guide.md#guide)")]
    [InlineData("[x](guide.md#diagram-1)")]
    [InlineData("[x](guide.md#diagram-2)")]
    [InlineData("[x](guide.md#L3)")]
    [InlineData("[x](/guide.md)")]
    [InlineData("[x](docs/flow.mmd#diagram-1)")]
    [InlineData("[x](https://example.com/a)")]
    [InlineData("[x](mailto:a@b.c)")]
    public void ValidLinks_AreNotReported(string text)
    {
        var diagnostics = Validate(text);
        if (text.Contains("mailto")) Assert.Equal(BrokenLinkReason.BlockedScheme, Assert.Single(diagnostics).Reason);
        else Assert.Empty(diagnostics);
    }

    [Fact]
    public void FileNotFound_Message()
    {
        var d = One("line\n[x](adr/0009.md)");
        Assert.Equal(BrokenLinkReason.FileNotFound, d.Reason);
        Assert.Equal("File not found: adr/0009.md", d.Message);
        Assert.Equal(2, d.Line);
        Assert.Equal(5, d.Column);
        Assert.Equal("adr/0009.md", d.Target);
        Assert.Equal("a.md", d.SourceRelativePath);
        Assert.Equal(Path.GetFullPath(Root + "/a.md"), d.SourceFullPath);
    }

    [Fact]
    public void FileNotFound_WithAnchor_MessageShowsPathOnly()
    {
        Assert.Equal("File not found: nope.md", One("[x](nope.md#top)").Message);
    }

    [Fact]
    public void OutsideWorkspace_Message()
    {
        var d = One("[x](../secret.md)");
        Assert.Equal(BrokenLinkReason.OutsideWorkspace, d.Reason);
        Assert.Equal("Outside the workspace: ../secret.md", d.Message);
    }

    [Fact]
    public void AnchorNotFound_Message()
    {
        var d = One("[x](guide.md#install)");
        Assert.Equal(BrokenLinkReason.AnchorNotFound, d.Reason);
        Assert.Equal("No heading '#install' in guide.md", d.Message);
    }

    [Fact]
    public void DiagramNotFound_Message()
    {
        var d = One("[x](guide.md#diagram-5)");
        Assert.Equal(BrokenLinkReason.DiagramNotFound, d.Reason);
        Assert.Equal("guide.md has 2 diagrams; #diagram-5 doesn't exist", d.Message);
    }

    [Fact]
    public void DiagramNotFound_SingularInMmd()
    {
        var d = One("[x](docs/flow.mmd#diagram-2)");
        Assert.Equal("docs/flow.mmd has 1 diagram; #diagram-2 doesn't exist", d.Message);
    }

    [Fact]
    public void LineOutOfRange()
    {
        var d = One("[x](guide.md#L400)");
        Assert.Equal(BrokenLinkReason.LineOutOfRange, d.Reason);
        Assert.StartsWith("guide.md has ", d.Message);
        Assert.EndsWith("#L400 doesn't exist", d.Message);
    }

    [Fact]
    public void BlockedScheme_Message()
    {
        var d = One("[x](javascript:alert(1))");
        Assert.Equal(BrokenLinkReason.BlockedScheme, d.Reason);
        Assert.Equal("javascript: links are blocked", d.Message);
    }

    [Fact]
    public void UnsupportedFileType()
    {
        Assert.Equal(BrokenLinkReason.UnsupportedFileType, One("[x](guide.pdf)").Reason);
    }

    [Fact]
    public void InvalidPath()
    {
        Assert.Equal(BrokenLinkReason.InvalidPath, One("[x](a%00b.md)").Reason);
    }

    [Fact]
    public void LocalAnchor_CheckedAgainstSourceFile()
    {
        Assert.Empty(Validate("# Intro\n[x](#intro)"));
        var d = One("# Intro\n[x](#missing)");
        Assert.Equal(BrokenLinkReason.AnchorNotFound, d.Reason);
        Assert.Equal("No heading '#missing' in a.md", d.Message);
    }

    [Fact]
    public void MermaidClick_BrokenTargetReported()
    {
        var d = One("```mermaid\ngraph TD\nclick A \"missing.md\"\n```");
        Assert.Equal(BrokenLinkReason.FileNotFound, d.Reason);
        Assert.Equal(3, d.Line);
    }

    [Fact]
    public void ReferenceDefinition_BrokenTargetReported()
    {
        Assert.Equal(BrokenLinkReason.FileNotFound, One("[ref]: gone.md").Reason);
    }

    [Fact]
    public void LinksFromSubfolder_ResolveRelativeToSource()
    {
        Assert.Empty(Validate("[x](../guide.md#setup)", "docs/b.md"));
        Assert.Equal(BrokenLinkReason.FileNotFound, Assert.Single(Validate("[x](guide.md)", "docs/b.md")).Reason);
    }

    [Fact]
    public void Output_IsOrderedBySourceLineColumn()
    {
        var snapshot = WorkspaceExplorerServiceTests.Scan(new Dictionary<string, string>
        {
            ["b.md"] = "[x](n1.md)\n[y](n2.md) [z](n3.md)",
            ["a.md"] = "\n\n[w](n4.md)",
        });

        Assert.Equal(new[] { ("a.md", 3, 5), ("b.md", 1, 5), ("b.md", 2, 5), ("b.md", 2, 16) },
            snapshot.BrokenLinks.Select(d => (d.SourceRelativePath, d.Line, d.Column)));
    }

    [Fact]
    public void TargetText_IsReadOncePerRun()
    {
        var snapshot = WorkspaceExplorerServiceTests.Scan(new Dictionary<string, string>
        {
            ["a.md"] = "[1](guide.md#setup) [2](guide.md#nope) [3](guide.md#diagram-9)",
            ["guide.md"] = Guide,
        });
        var reads = new List<string>();
        var resolver = new CrossFileLinkResolverService(p => p.EndsWith("guide.md", StringComparison.Ordinal) || p.EndsWith("a.md", StringComparison.Ordinal), _ => null, StringComparison.Ordinal);

        var result = WorkspaceExplorerService.ValidateLinks(snapshot, path => { reads.Add(path); return Guide; }, resolver);

        Assert.Equal(2, result.Count);
        Assert.Single(reads);
    }

    [Fact]
    public void UnreadableTarget_AnchorNotReported()
    {
        var snapshot = WorkspaceExplorerServiceTests.Scan(new Dictionary<string, string> { ["a.md"] = "[1](guide.md#nope)", ["guide.md"] = Guide });
        var resolver = new CrossFileLinkResolverService(_ => true, _ => null, StringComparison.Ordinal);
        Assert.Empty(WorkspaceExplorerService.ValidateLinks(snapshot, _ => null, resolver));
        Assert.Empty(WorkspaceExplorerService.ValidateLinks(snapshot, _ => throw new IOException("locked"), resolver));
    }

    [Fact]
    public void NullArguments_GiveEmpty()
    {
        var snapshot = WorkspaceExplorerServiceTests.Scan(new Dictionary<string, string> { ["a.md"] = "[1](x.md)" });
        Assert.Empty(WorkspaceExplorerService.ValidateLinks(null!, _ => null, new CrossFileLinkResolverService()));
        Assert.Empty(WorkspaceExplorerService.ValidateLinks(snapshot, null!, new CrossFileLinkResolverService()));
        Assert.Empty(WorkspaceExplorerService.ValidateLinks(snapshot, _ => null, null!));
    }

    [Fact]
    public void ExternalUrls_AreSkipped()
    {
        Assert.Empty(Validate("[x](https://example.com/missing.md) [y](http://localhost:8080/a)"));
    }

    [Fact]
    public void ProtocolRelativeAndUnc_AreOutsideWorkspace()
    {
        var diagnostics = Validate("[x](//evil.com/a.md) [y](\\\\server\\share\\a.md)");
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(BrokenLinkReason.OutsideWorkspace, d.Reason));
    }
}
