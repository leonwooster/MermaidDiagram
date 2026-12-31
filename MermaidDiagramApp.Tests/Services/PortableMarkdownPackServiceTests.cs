using System.IO.Compression;
using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.6 Portable Markdown pack: fence discovery, the byte-preserving rewrite, titles, local image
/// copying (confined to the document folder), and folder / reproducible zip output.
/// </summary>
public sealed class PortableMarkdownPackServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _docFolder;

    public PortableMarkdownPackServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "PortableMarkdownPackServiceTests", Guid.NewGuid().ToString("N"));
        _docFolder = Path.Combine(_root, "docs");
        Directory.CreateDirectory(_docFolder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string WriteFile(string relative, byte[] bytes)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static readonly byte[] Png1 = { 1, 2, 3 };
    private static readonly byte[] Png2 = { 4, 5, 6 };

    private static HashSet<int> Rendered(params int[] indexes) => new(indexes);

    private const string Doc = "# Guide\n\nIntro text.\n\n## Login\n\n```mermaid\ngraph TD\n  A-->B\n```\n\nBetween.\n\n```js\nconst x = 1;\n```\n\n  ~~~mermaid\n  sequenceDiagram\n    A->>B: hi\n  ~~~\n\nEnd.\n";

    #region Plan

    [Fact]
    public void Plan_FindsTopLevelMermaidFences()
    {
        var plan = PortableMarkdownPackService.Plan(Doc, "guide.md", null);
        Assert.Equal("guide.md", plan.DocumentFileName);
        Assert.Equal(2, plan.Diagrams.Count);
        Assert.Equal((0, 7, 10, 0), (plan.Diagrams[0].Index, plan.Diagrams[0].OpenLine, plan.Diagrams[0].EndLine, plan.Diagrams[0].Indent));
        Assert.Equal("graph TD\n  A-->B", plan.Diagrams[0].MermaidCode);
        Assert.Equal((1, 18, 21, 2), (plan.Diagrams[1].Index, plan.Diagrams[1].OpenLine, plan.Diagrams[1].EndLine, plan.Diagrams[1].Indent));
        Assert.Equal("diagram-01.png", plan.Diagrams[0].AssetFileName);
        Assert.Equal("diagram-02.png", plan.Diagrams[1].AssetFileName);
        Assert.False(plan.IsMermaidDocument);
    }

    [Fact]
    public void Plan_NestedMermaidFence_IsNotADiagram()
    {
        var md = "````markdown\n```mermaid\ngraph TD\nA\n```\n````\n";
        Assert.Empty(PortableMarkdownPackService.Plan(md, "a.md", null).Diagrams);
        Assert.Equal(md, PortableMarkdownPackService.RewriteMarkdown(md, PortableMarkdownPackService.Plan(md, "a.md", null), Rendered(0)));
    }

    [Fact]
    public void Plan_EmptyMermaidFence_IsIgnored()
    {
        Assert.Empty(PortableMarkdownPackService.Plan("```mermaid\n\n```", "a.md", null).Diagrams);
    }

    [Theory]
    [InlineData(1, 5, PortablePackImageFormat.Png, "diagram-01.png")]
    [InlineData(12, 99, PortablePackImageFormat.Svg, "diagram-12.svg")]
    [InlineData(7, 100, PortablePackImageFormat.Png, "diagram-007.png")]
    [InlineData(100, 100, PortablePackImageFormat.Png, "diagram-100.png")]
    public void GetAssetFileName_PadsNumbers(int number, int total, PortablePackImageFormat format, string expected)
    {
        Assert.Equal(expected, PortableMarkdownPackService.GetAssetFileName(number, total, format));
    }

    [Fact]
    public void Plan_SvgOption_UsesSvgAssetNames()
    {
        var plan = PortableMarkdownPackService.Plan(Doc, "guide.md", null, new PortablePackOptions { ImageFormat = PortablePackImageFormat.Svg });
        Assert.All(plan.Diagrams, d => Assert.EndsWith(".svg", d.AssetFileName));
    }

    [Fact]
    public void Titles_AccTitle_ThenDiagramFrontMatter_ThenHeading_ThenDiagramN()
    {
        var md = "---\ntitle: Doc title\n# yaml comment\n---\n\n```mermaid\ngraph TD\n  accTitle: From acc\n  A\n```\n\n```mermaid\n---\ntitle: From front matter\n---\ngraph TD\n  B\n```\n\n## Heading *two*\n\n```mermaid\ngraph TD\n  C\n```\n\n```mermaid\ngraph TD\n  D\n```\n";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", null);
        Assert.Equal(new[] { "From acc", "From front matter", "Heading *two*", "Heading *two*" }, plan.Diagrams.Select(d => d.Title));

        var noHeading = PortableMarkdownPackService.Plan("---\ntitle: x\n# not a heading\n---\n```mermaid\ngraph TD\nA\n```", "a.md", null);
        Assert.Equal("Diagram 1", noHeading.Diagrams.Single().Title);
    }

    [Fact]
    public void Titles_HeadingInsideACodeFence_IsIgnored()
    {
        var md = "```text\n# not a heading\n```\n\n```mermaid\ngraph TD\nA\n```";
        Assert.Equal("Diagram 1", PortableMarkdownPackService.Plan(md, "a.md", null).Diagrams.Single().Title);
    }

    #endregion

    #region Rewrite

    [Fact]
    public void Rewrite_ReplacesRenderedFences_AndKeepsEverythingElse()
    {
        var plan = PortableMarkdownPackService.Plan(Doc, "guide.md", null);
        var result = PortableMarkdownPackService.RewriteMarkdown(Doc, plan, Rendered(0, 1));
        Assert.Equal("# Guide\n\nIntro text.\n\n## Login\n\n![Login](assets/diagram-01.png)\n\nBetween.\n\n```js\nconst x = 1;\n```\n\n  ![Login](assets/diagram-02.png)\n\nEnd.\n", result);
    }

    [Fact]
    public void Rewrite_PreservesCrlfAndMixedEndings()
    {
        var md = "# T\r\n\r\n```mermaid\r\ngraph TD\r\nA\r\n```\r\ntail\nlast";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", null);
        Assert.Equal("# T\r\n\r\n![T](assets/diagram-01.png)\r\ntail\nlast", PortableMarkdownPackService.RewriteMarkdown(md, plan, Rendered(0)));
    }

    [Fact]
    public void Rewrite_NothingRendered_IsByteIdentical()
    {
        var md = "\uFEFF# Ü\r\n\r\n```mermaid\r\ngraph TD\r\n```\r\n<div>html</div>\n\t tabs  \n";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", null);
        Assert.Equal(md, PortableMarkdownPackService.RewriteMarkdown(md, plan, Rendered()));
    }

    [Fact]
    public void Rewrite_UnclosedFence_RunsToTheEnd_KeepingTrailingBlankLines()
    {
        var md = "Intro\n\n```mermaid\ngraph TD\nA-->B\n\n\n";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", null);
        Assert.Equal(5, plan.Diagrams.Single().EndLine);
        Assert.Equal("Intro\n\n![Diagram 1](assets/diagram-01.png)\n\n\n", PortableMarkdownPackService.RewriteMarkdown(md, plan, Rendered(0)));
    }

    [Fact]
    public void Rewrite_AltTextIsEscaped()
    {
        var md = "```mermaid\ngraph TD\naccTitle: A [b] \\c\nA\n```";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", null);
        Assert.Equal("![A \\[b\\] \\\\c](assets/diagram-01.png)", PortableMarkdownPackService.RewriteMarkdown(md, plan, Rendered(0)));
    }

    [Fact]
    public void Assemble_FailedDiagram_KeptAsFence_WithWarning()
    {
        var plan = PortableMarkdownPackService.Plan(Doc, "guide.md", null);
        var content = PortableMarkdownPackService.Assemble(Doc, plan, new Dictionary<int, byte[]> { [0] = Png1, [1] = Array.Empty<byte>() });
        Assert.Contains("![Login](assets/diagram-01.png)", content.Markdown);
        Assert.Contains("  ~~~mermaid\n  sequenceDiagram\n", content.Markdown);
        Assert.DoesNotContain("diagram-02", content.Markdown);
        Assert.Equal(new[] { "assets/diagram-01.png" }, content.Assets.Keys);
        Assert.Equal(1, content.DiagramCount);
        Assert.Equal(new[] { "Diagram 2 could not be rendered and was kept as Mermaid source" }, content.Warnings);
    }

    [Fact]
    public void Assemble_IncludeMermaidSource_AddsMmdAssets()
    {
        var options = new PortablePackOptions { IncludeMermaidSource = true };
        var plan = PortableMarkdownPackService.Plan(Doc, "guide.md", null, options);
        var content = PortableMarkdownPackService.Assemble(Doc, plan, new Dictionary<int, byte[]> { [0] = Png1, [1] = Png2 }, null, options);
        Assert.Equal(new[] { "assets/diagram-01.mmd", "assets/diagram-01.png", "assets/diagram-02.mmd", "assets/diagram-02.png" }, content.Assets.Keys);
        Assert.Equal("graph TD\n  A-->B\n", Encoding.UTF8.GetString(content.Assets["assets/diagram-01.mmd"]));
    }

    [Fact]
    public void CustomAssetsFolder_IsSanitizedAndUsedInLinks()
    {
        var options = new PortablePackOptions { AssetsFolderName = "../img dir" };
        var plan = PortableMarkdownPackService.Plan("```mermaid\ngraph TD\nA\n```", "a.md", null, options);
        Assert.Equal("img-dir", plan.AssetsFolderName);
        var content = PortableMarkdownPackService.Assemble("```mermaid\ngraph TD\nA\n```", plan, new Dictionary<int, byte[]> { [0] = Png1 }, null, options);
        Assert.Equal("![Diagram 1](img-dir/diagram-01.png)", content.Markdown);
        Assert.Equal("img-dir/diagram-01.png", content.Assets.Keys.Single());
    }

    #endregion

    #region Mermaid documents

    [Fact]
    public void MermaidFile_GeneratesTheDocument()
    {
        var plan = PortableMarkdownPackService.Plan("graph TD\r\n  accTitle: Flow\r\n  A-->B\r\n", "flow.mmd", _docFolder);
        Assert.True(plan.IsMermaidDocument);
        Assert.Equal("flow.md", plan.DocumentFileName);
        Assert.Equal("Flow", plan.Diagrams.Single().Title);
        Assert.Empty(plan.LocalImages);

        var content = PortableMarkdownPackService.Assemble("ignored", plan, new Dictionary<int, byte[]> { [0] = Png1 });
        Assert.Equal("# Flow\n\n![Flow](assets/diagram-01.png)\n", content.Markdown);
    }

    [Fact]
    public void MermaidFile_TitleDefaultsToStem_AndFailedRenderKeepsSource()
    {
        var plan = PortableMarkdownPackService.Plan("graph TD\n  A-->B", "my-flow.mermaid", null);
        Assert.Equal("my-flow", plan.Diagrams.Single().Title);
        var content = PortableMarkdownPackService.Assemble(null, plan, new Dictionary<int, byte[]>());
        Assert.Equal("# my-flow\n\n```mermaid\ngraph TD\n  A-->B\n```\n", content.Markdown);
        Assert.Single(content.Warnings);
    }

    [Fact]
    public void DocumentFileName_IsSanitized()
    {
        Assert.Equal("My-Notes--v2.md", PortableMarkdownPackService.Plan("x", "My Notes (v2).markdown", null).DocumentFileName);
        Assert.Equal("document.md", PortableMarkdownPackService.Plan("x", "...md", null).DocumentFileName);
    }

    #endregion

    #region Local images

    [Fact]
    public void LocalImages_InsideTheFolder_AreCopiedAndRewritten()
    {
        var logo = WriteFile("docs/img/logo.png", new byte[] { 9, 9 });
        var md = "![Logo](img/logo.png) and ![again](./img/logo.png \"t\") and ![web](https://x/y.png) and ![d](data:image/png;base64,AA==)\n";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", _docFolder);
        Assert.Equal(new[] { "img/logo.png", "./img/logo.png" }, plan.LocalImages.Select(i => i.OriginalReference));
        Assert.All(plan.LocalImages, i => Assert.Equal(Path.GetFullPath(logo), i.SourceFullPath));
        Assert.All(plan.LocalImages, i => Assert.Equal("logo.png", i.AssetFileName));

        var content = PortableMarkdownPackService.Assemble(md, plan, new Dictionary<int, byte[]>());
        Assert.Equal("![Logo](assets/logo.png) and ![again](assets/logo.png \"t\") and ![web](https://x/y.png) and ![d](data:image/png;base64,AA==)\n", content.Markdown);
        Assert.Equal(new byte[] { 9, 9 }, content.Assets["assets/logo.png"]);
        Assert.Single(content.Assets);
    }

    [Fact]
    public void LocalImages_PathTraversalAndAbsolutePaths_AreRejected()
    {
        var secret = WriteFile("secret.png", new byte[] { 7 });
        WriteFile("docs/sub/../ok.png", new byte[] { 1 });
        var md = $"![a](../secret.png) ![b](img/../../secret.png) ![c]({secret}) ![d](/etc/passwd) ![e](file:///{secret}) ![f](..%2Fsecret.png) ![g](ok.png)";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", _docFolder);
        Assert.Equal(new[] { "ok.png" }, plan.LocalImages.Select(i => i.OriginalReference));

        var content = PortableMarkdownPackService.Assemble(md, plan, new Dictionary<int, byte[]>());
        Assert.Contains("![a](../secret.png)", content.Markdown);
        Assert.Contains($"![c]({secret})", content.Markdown);
        Assert.Contains("![g](assets/ok.png)", content.Markdown);
        Assert.DoesNotContain(content.Assets.Values, v => v.SequenceEqual(new byte[] { 7 }));
    }

    [Fact]
    public void LocalImages_MissingTooLargeOrInsideCode_AreLeftAlone()
    {
        var big = Path.Combine(_docFolder, "big.png");
        using (var fs = File.Create(big)) fs.SetLength(PortableMarkdownPackService.MaxLocalImageBytes + 1);
        WriteFile("docs/code.png", new byte[] { 1 });
        var md = "![m](missing.png) ![b](big.png) `![c](code.png)`\n```\n![c](code.png)\n```\n";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", _docFolder);
        Assert.Empty(plan.LocalImages);
        Assert.Equal(md, PortableMarkdownPackService.Assemble(md, plan, new Dictionary<int, byte[]>()).Markdown);
    }

    [Fact]
    public void LocalImages_NameCollisions_GetSuffixes_AndAvoidDiagramNames()
    {
        WriteFile("docs/a/pic.png", new byte[] { 1 });
        WriteFile("docs/b/pic.png", new byte[] { 2 });
        WriteFile("docs/c/pic.png", new byte[] { 3 });
        WriteFile("docs/diagram-01.png", new byte[] { 4 });
        WriteFile("docs/my pic.png", new byte[] { 5 });
        var md = "```mermaid\ngraph TD\nA\n```\n![1](a/pic.png) ![2](b/pic.png) ![3](c/pic.png) ![4](diagram-01.png) ![5](<my pic.png>) ![6](my%20pic.png)\n";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", _docFolder);
        Assert.Equal(new[] { "pic.png", "pic-2.png", "pic-3.png", "diagram-01-2.png", "my-pic.png", "my-pic.png" }, plan.LocalImages.Select(i => i.AssetFileName));

        var content = PortableMarkdownPackService.Assemble(md, plan, new Dictionary<int, byte[]> { [0] = Png1 });
        Assert.Equal("![Diagram 1](assets/diagram-01.png)\n![1](assets/pic.png) ![2](assets/pic-2.png) ![3](assets/pic-3.png) ![4](assets/diagram-01-2.png) ![5](<assets/my-pic.png>) ![6](assets/my-pic.png)\n", content.Markdown);
        Assert.Equal(new byte[] { 4 }, content.Assets["assets/diagram-01-2.png"]);
        Assert.Equal(Png1, content.Assets["assets/diagram-01.png"]);
        Assert.Equal(6, content.Assets.Count);
    }

    [Fact]
    public void LocalImages_UnreadableFile_KeepsReference_WithWarning()
    {
        WriteFile("docs/x.png", new byte[] { 1 });
        var md = "![x](x.png)";
        var plan = PortableMarkdownPackService.Plan(md, "a.md", _docFolder);
        var content = PortableMarkdownPackService.Assemble(md, plan, new Dictionary<int, byte[]>(), _ => null);
        Assert.Equal(md, content.Markdown);
        Assert.Empty(content.Assets);
        Assert.Contains(content.Warnings, w => w.Contains("x.png"));
    }

    [Fact]
    public void LocalImages_Disabled_NothingCopied()
    {
        WriteFile("docs/x.png", new byte[] { 1 });
        var options = new PortablePackOptions { CopyLocalImages = false };
        var plan = PortableMarkdownPackService.Plan("![x](x.png)", "a.md", _docFolder, options);
        Assert.Empty(plan.LocalImages);
        Assert.Empty(PortableMarkdownPackService.Plan("![x](x.png)", "a.md", null).LocalImages);
    }

    #endregion

    #region Write

    private PortablePackContent SampleContent()
    {
        var plan = PortableMarkdownPackService.Plan(Doc, "guide.md", null);
        return PortableMarkdownPackService.Assemble(Doc, plan, new Dictionary<int, byte[]> { [0] = Png1, [1] = Png2 });
    }

    [Fact]
    public async Task WriteZip_EntriesOrderedAndExtractable()
    {
        var zipPath = Path.Combine(_root, "out", "guide.pack.zip");
        var result = await PortableMarkdownPackService.WriteAsync(SampleContent(), zipPath, PortablePackLayout.Zip);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(Path.GetFullPath(zipPath), result.OutputPath);
        Assert.Equal(2, result.DiagramCount);
        Assert.Equal(2, result.AssetCount);
        Assert.Empty(result.Warnings);
        Assert.Equal(new[] { zipPath }, Directory.GetFiles(Path.GetDirectoryName(zipPath)!)); // no temp file left

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            Assert.Equal(new[] { "guide.md", "assets/diagram-01.png", "assets/diagram-02.png" }, zip.Entries.Select(e => e.FullName));
            Assert.All(zip.Entries, e => Assert.Equal(new DateTime(1980, 1, 1), e.LastWriteTime.DateTime));
            Assert.All(zip.Entries, e => Assert.DoesNotContain("..", e.FullName));
        }

        var extract = Path.Combine(_root, "extract");
        ZipFile.ExtractToDirectory(zipPath, extract);
        Assert.Equal(SampleContent().Markdown, File.ReadAllText(Path.Combine(extract, "guide.md")));
        Assert.Equal(Png2, File.ReadAllBytes(Path.Combine(extract, "assets", "diagram-02.png")));
        Assert.False(File.ReadAllBytes(Path.Combine(extract, "guide.md")).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
    }

    [Fact]
    public async Task WriteZip_IsDeterministic_AndOverwrites()
    {
        var a = Path.Combine(_root, "a.zip");
        var b = Path.Combine(_root, "b.zip");
        File.WriteAllText(b, "old");
        Assert.True((await PortableMarkdownPackService.WriteAsync(SampleContent(), a, PortablePackLayout.Zip)).Success);
        await Task.Delay(1100);
        Assert.True((await PortableMarkdownPackService.WriteAsync(SampleContent(), b, PortablePackLayout.Zip)).Success);
        Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(b));
        Assert.Equal(File.ReadAllBytes(a), PortableMarkdownPackService.BuildZip(SampleContent()));
    }

    [Fact]
    public async Task WriteFolder_WritesDocAndAssets_OverwritingFileByFile()
    {
        var folder = Path.Combine(_root, "guide.pack");
        Directory.CreateDirectory(Path.Combine(folder, "assets"));
        File.WriteAllText(Path.Combine(folder, "assets", "keep.txt"), "untouched");
        File.WriteAllText(Path.Combine(folder, "guide.md"), "old");

        var result = await PortableMarkdownPackService.WriteAsync(SampleContent(), folder, PortablePackLayout.Folder);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(SampleContent().Markdown, File.ReadAllText(Path.Combine(folder, "guide.md")));
        Assert.Equal(Png1, File.ReadAllBytes(Path.Combine(folder, "assets", "diagram-01.png")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(folder, "assets", "keep.txt")));
    }

    [Fact]
    public async Task Write_UnsafeAssetNames_AreSanitizedOrSkipped()
    {
        var content = new PortablePackContent("../../evil name.md", "x", new Dictionary<string, byte[]>
        {
            ["../escape.png"] = Png1,
            ["/rooted.png"] = Png1,
            ["C:/drive.png"] = Png1,
            ["assets/ok name.png"] = Png2,
            ["assets/./dot.png"] = Png1,
        });
        var folder = Path.Combine(_root, "pack");
        var result = await PortableMarkdownPackService.WriteAsync(content, folder, PortablePackLayout.Folder);
        Assert.True(result.Success);
        Assert.Equal(4, result.Warnings.Count);
        var files = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { Path.Combine("assets", "ok-name.png"), "evil-name.md" }, files);

        var zip = Path.Combine(_root, "z.zip");
        Assert.True((await PortableMarkdownPackService.WriteAsync(content, zip, PortablePackLayout.Zip)).Success);
        using var archive = ZipFile.OpenRead(zip);
        Assert.Equal(new[] { "evil-name.md", "assets/ok-name.png" }, archive.Entries.Select(e => e.FullName));
    }

    [Theory]
    [InlineData("a/../b.png", null)]
    [InlineData("..", null)]
    [InlineData("/x.png", null)]
    [InlineData("\\x.png", null)]
    [InlineData("a//b.png", null)]
    [InlineData("assets\\x y.png", "assets/x-y.png")]
    [InlineData("assets/..hidden.png", "assets/hidden.png")]
    [InlineData("assets/a...b.png", "assets/a.b.png")]
    public void SanitizeEntryName_NeverEscapes(string input, string? expected)
    {
        Assert.Equal(expected, PortableMarkdownPackService.SanitizeEntryName(input));
    }

    [Fact]
    public async Task Write_Failure_ReturnsErrorWithoutThrowing()
    {
        var blocker = Path.Combine(_root, "file");
        File.WriteAllText(blocker, "x");
        var result = await PortableMarkdownPackService.WriteAsync(SampleContent(), Path.Combine(blocker, "sub", "p.zip"), PortablePackLayout.Zip);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrEmpty(result.ErrorMessage));

        var empty = await PortableMarkdownPackService.WriteAsync(SampleContent(), " ", PortablePackLayout.Folder);
        Assert.False(empty.Success);
    }

    [Fact]
    public async Task Write_CarriesAssembleWarnings()
    {
        var plan = PortableMarkdownPackService.Plan(Doc, "guide.md", null);
        var content = PortableMarkdownPackService.Assemble(Doc, plan, new Dictionary<int, byte[]> { [0] = Png1 });
        var result = await PortableMarkdownPackService.WriteAsync(content, Path.Combine(_root, "w.zip"), PortablePackLayout.Zip);
        Assert.Equal(1, result.DiagramCount);
        Assert.Equal(new[] { "Diagram 2 could not be rendered and was kept as Mermaid source" }, result.Warnings);
    }

    #endregion
}
