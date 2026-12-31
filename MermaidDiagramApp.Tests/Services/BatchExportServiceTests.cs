using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for BatchExportService: workspace discovery, Mermaid block extraction, output path
/// mapping (structure preserved, no traversal), the batch run with a fake exporter (progress,
/// partial failures, cancellation), and the built-in standalone HTML exporter.
/// Everything happens in a per-test temp folder.
/// </summary>
public sealed class BatchExportServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _workspace;
    private readonly string _output;

    public BatchExportServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "BatchExportTests", Guid.NewGuid().ToString("N"));
        _workspace = Path.Combine(_root, "workspace");
        _output = Path.Combine(_root, "out");
        Directory.CreateDirectory(_workspace);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort
        }
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_workspace, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Rel(string path) => path.Replace('/', Path.DirectorySeparatorChar);

    private const string MarkdownWithTwoDiagrams =
        "# Doc\n\n```mermaid\ngraph TD\n  A-->B\n```\n\ntext\n\n~~~ Mermaid\nsequenceDiagram\n  A->>B: hi\n~~~\n";

    /// <summary>Synchronous IProgress (Progress&lt;T&gt; posts asynchronously and makes tests flaky).</summary>
    private sealed class RecordingProgress : IProgress<BatchExportProgress>
    {
        public List<BatchExportProgress> Reports { get; } = new();

        public void Report(BatchExportProgress value) => Reports.Add(value);
    }

    #region Formats

    [Theory]
    [InlineData("html", BatchExportFormat.Html)]
    [InlineData("HTML", BatchExportFormat.Html)]
    [InlineData("htm", BatchExportFormat.Html)]
    [InlineData(".svg", BatchExportFormat.Svg)]
    [InlineData(" png ", BatchExportFormat.Png)]
    [InlineData("Pdf", BatchExportFormat.Pdf)]
    public void TryParseFormat_AcceptsKnownFormats(string text, BatchExportFormat expected)
    {
        Assert.True(BatchExportService.TryParseFormat(text, out var format));
        Assert.Equal(expected, format);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("word")]
    [InlineData("0")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseFormat_RejectsOthers(string? text)
    {
        Assert.False(BatchExportService.TryParseFormat(text, out _));
    }

    [Fact]
    public void Formats_MapToExtensionsAndExportFormats()
    {
        Assert.Equal(".html", BatchExportService.GetExtension(BatchExportFormat.Html));
        Assert.Equal(".svg", BatchExportService.GetExtension(BatchExportFormat.Svg));
        Assert.Equal(".png", BatchExportService.GetExtension(BatchExportFormat.Png));
        Assert.Equal(".pdf", BatchExportService.GetExtension(BatchExportFormat.Pdf));
        foreach (var format in Enum.GetValues<BatchExportFormat>())
        {
            var exportFormat = BatchExportService.ToExportFormat(format);
            Assert.Equal(ExportFormats.Extension(exportFormat), BatchExportService.GetExtension(format));
            Assert.Equal(ExportFormats.IsDiagramFormat(exportFormat), BatchExportService.IsDiagramFormat(format));
        }
    }

    #endregion

    #region Discovery

    [Fact]
    public void DiscoverFiles_FindsExportableFilesAndSkipsExcludedFolders()
    {
        Write("readme.md", "# a");
        Write("notes.markdown", "# b");
        Write("diagrams/flow.mmd", "graph TD");
        Write("diagrams/deep/seq.mermaid", "sequenceDiagram");
        Write("image.png", "x");
        Write("code.cs", "x");
        Write(".git/HEAD.md", "x");
        Write("node_modules/pkg/readme.md", "x");
        Write("src/bin/Debug/readme.md", "x");
        Write("src/obj/readme.md", "x");
        Write("Node_Modules/upper.md", "x");

        var files = BatchExportService.DiscoverFiles(_workspace);

        Assert.Equal(
            new[] { Rel("diagrams/deep/seq.mermaid"), Rel("diagrams/flow.mmd"), "notes.markdown", "readme.md" },
            files.Select(f => f.RelativePath));
        Assert.All(files, f => Assert.True(Path.IsPathFullyQualified(f.FullPath)));
        Assert.All(files, f => Assert.True(File.Exists(f.FullPath)));
    }

    [Fact]
    public void DiscoverFiles_SingleFile()
    {
        var path = Write("docs/one.md", "# one");

        var file = Assert.Single(BatchExportService.DiscoverFiles(path));

        Assert.Equal("one.md", file.RelativePath);
        Assert.Equal(Path.GetFullPath(path), file.FullPath);
    }

    [Fact]
    public void DiscoverFiles_UnsupportedFileOrMissingPath_IsEmpty()
    {
        var txt = Write("notes.txt", "x");

        Assert.Empty(BatchExportService.DiscoverFiles(txt));
        Assert.Empty(BatchExportService.DiscoverFiles(Path.Combine(_workspace, "missing")));
        Assert.Empty(BatchExportService.DiscoverFiles(""));
    }

    [Fact]
    public void DiscoverFiles_ExcludesTheOutputFolderWhenNested()
    {
        Write("a.md", "# a");
        Write("export/a.md", "# copy from an earlier run");

        var files = BatchExportService.DiscoverFiles(_workspace, excludeDirectory: Path.Combine(_workspace, "export"));

        Assert.Equal("a.md", Assert.Single(files).RelativePath);
    }

    #endregion

    #region Mermaid block extraction

    [Fact]
    public void ExtractMermaidBlocks_FindsBacktickAndTildeFences()
    {
        var blocks = BatchExportService.ExtractMermaidBlocks(MarkdownWithTwoDiagrams);

        Assert.Equal(2, blocks.Count);
        Assert.Equal("graph TD\n  A-->B", blocks[0].Code);
        Assert.Equal(3, blocks[0].LineNumber);
        Assert.Equal("sequenceDiagram\n  A->>B: hi", blocks[1].Code);
        Assert.Equal(10, blocks[1].LineNumber);
    }

    [Fact]
    public void ExtractMermaidBlocks_IgnoresOtherLanguagesAndNestedExamples()
    {
        const string markdown =
            "```js\nconst x = 1;\n```\n" +
            "````markdown\n```mermaid\ngraph TD\n  Nested-->Example\n```\n````\n" +
            "```mermaidjs\ngraph TD\n```\n" +
            "```mermaid\ngraph LR\n  Real-->Diagram\n```\n";

        var block = Assert.Single(BatchExportService.ExtractMermaidBlocks(markdown));

        Assert.Equal("graph LR\n  Real-->Diagram", block.Code);
    }

    [Fact]
    public void ExtractMermaidBlocks_HandlesCrLfIndentationAttributesAndLongerClosers()
    {
        const string markdown =
            "  ```mermaid {theme: dark}\r\n  graph TD\r\n    A-->B\r\n  `````\r\n" +
            "```Mermaid\r\npie\r\n  \"A\": 1\r\n```";

        var blocks = BatchExportService.ExtractMermaidBlocks(markdown);

        Assert.Equal(2, blocks.Count);
        Assert.Equal("graph TD\n  A-->B", blocks[0].Code);
        Assert.Equal("pie\n  \"A\": 1", blocks[1].Code);
    }

    [Fact]
    public void ExtractMermaidBlocks_UnclosedFence_RunsToTheEnd()
    {
        var block = Assert.Single(BatchExportService.ExtractMermaidBlocks("text\n```mermaid\ngraph TD\n  A-->B\n"));

        Assert.Equal("graph TD\n  A-->B", block.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("# no diagrams here\n\n```\ncode\n```")]
    [InlineData("```mermaid\n\n```")]
    public void ExtractMermaidBlocks_NothingToExtract(string? markdown)
    {
        Assert.Empty(BatchExportService.ExtractMermaidBlocks(markdown));
    }

    #endregion

    #region Output paths

    [Fact]
    public void MapOutputPath_PreservesFolderStructure()
    {
        var output = BatchExportService.MapOutputPath(Rel("docs/guide/intro.md"), _output, BatchExportFormat.Html);

        Assert.Equal(Path.Combine(Path.GetFullPath(_output), "docs", "guide", "intro.html"), output);
    }

    [Fact]
    public void MapOutputPath_DiagramNumber_IsAppended()
    {
        var output = BatchExportService.MapOutputPath("readme.md", _output, BatchExportFormat.Svg, diagramNumber: 2);

        Assert.Equal(Path.Combine(Path.GetFullPath(_output), "readme-diagram-2.svg"), output);
    }

    [Fact]
    public void MapOutputPath_AcceptsForwardSlashes()
    {
        var output = BatchExportService.MapOutputPath("docs/a.mmd", _output, BatchExportFormat.Png);

        Assert.Equal(Path.Combine(Path.GetFullPath(_output), "docs", "a.png"), output);
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("docs/../../escape.md")]
    [InlineData("..")]
    [InlineData("")]
    public void MapOutputPath_PathTraversal_IsRejected(string relative)
    {
        Assert.Null(BatchExportService.MapOutputPath(relative, _output, BatchExportFormat.Html));
    }

    [Fact]
    public void MapOutputPath_RootedPath_IsRejected()
    {
        Assert.Null(BatchExportService.MapOutputPath(Path.Combine(_root, "abs.md"), _output, BatchExportFormat.Html));
    }

    [Fact]
    public void GetDefaultOutputRoot_FileUsesItsFolder_FolderUsesSiblingExportFolder()
    {
        var file = Write("docs/a.md", "# a");

        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(file)), BatchExportService.GetDefaultOutputRoot(file));
        Assert.Equal(Path.GetFullPath(_workspace) + "-export", BatchExportService.GetDefaultOutputRoot(_workspace));
    }

    [Fact]
    public void ResolveOutputRoot_SingleDocumentWithFileName_WritesThatFile()
    {
        var file = Write("a.md", "# a");
        var target = Path.Combine(_output, "custom-name.html");

        var root = BatchExportService.ResolveOutputRoot(new BatchExportRequest(file, BatchExportFormat.Html, target), out var single);

        Assert.Equal(Path.GetFullPath(target), single);
        Assert.Equal(Path.GetFullPath(_output), root);
    }

    [Fact]
    public void ResolveOutputRoot_FolderOrDiagramExport_IsAlwaysAFolder()
    {
        var file = Write("a.md", "# a");

        BatchExportService.ResolveOutputRoot(new BatchExportRequest(file, BatchExportFormat.Svg, Path.Combine(_output, "x.svg")), out var markdownSvg);
        BatchExportService.ResolveOutputRoot(new BatchExportRequest(_workspace, BatchExportFormat.Html, Path.Combine(_output, "x.html")), out var folder);

        Assert.Null(markdownSvg);
        Assert.Null(folder);
    }

    #endregion

    #region Planning

    [Fact]
    public void PlanTasks_MarkdownAsSvg_OneTaskPerDiagram()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "doc.md"), Rel("sub/doc.md"));

        var tasks = BatchExportService.PlanTasks(source, MarkdownWithTwoDiagrams, _output, BatchExportFormat.Svg, diagramsOnly: false);

        Assert.Equal(2, tasks.Count);
        Assert.Equal(Path.Combine(Path.GetFullPath(_output), "sub", "doc-diagram-1.svg"), tasks[0].OutputPath);
        Assert.Equal("graph TD\n  A-->B", tasks[0].MermaidCode);
        Assert.Equal(1, tasks[0].DiagramNumber);
        Assert.Equal("sequenceDiagram\n  A->>B: hi", tasks[1].MermaidCode);
    }

    [Fact]
    public void PlanTasks_MermaidFile_IsOneDiagram()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "flow.mmd"), "flow.mmd");

        var task = Assert.Single(BatchExportService.PlanTasks(source, "graph TD\n  A-->B", _output, BatchExportFormat.Png, false));

        Assert.True(task.IsMermaidFile);
        Assert.Equal("graph TD\n  A-->B", task.MermaidCode);
        Assert.EndsWith("flow.png", task.OutputPath);
        Assert.Null(task.DiagramNumber);
    }

    [Fact]
    public void PlanTasks_MarkdownAsHtml_IsTheWholeDocument()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "doc.md"), "doc.md");

        var task = Assert.Single(BatchExportService.PlanTasks(source, MarkdownWithTwoDiagrams, _output, BatchExportFormat.Html, false));

        Assert.Equal(MarkdownWithTwoDiagrams, task.SourceText);
        Assert.Equal("doc", task.Title);
    }

    [Fact]
    public void PlanTasks_DiagramsOnlyHtml_KeepsJustTheDiagrams()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "doc.md"), "doc.md");

        var task = Assert.Single(BatchExportService.PlanTasks(source, MarkdownWithTwoDiagrams, _output, BatchExportFormat.Pdf, diagramsOnly: true));

        Assert.Equal("```mermaid\ngraph TD\n  A-->B\n```\n\n```mermaid\nsequenceDiagram\n  A->>B: hi\n```", task.SourceText);
        Assert.DoesNotContain("# Doc", task.SourceText);
    }

    [Theory]
    [InlineData(BatchExportFormat.Svg, false)]
    [InlineData(BatchExportFormat.Png, false)]
    [InlineData(BatchExportFormat.Html, true)]
    public void PlanTasks_MarkdownWithoutDiagrams_HasNothingToExport(BatchExportFormat format, bool diagramsOnly)
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "plain.md"), "plain.md");

        Assert.Empty(BatchExportService.PlanTasks(source, "# Just text", _output, format, diagramsOnly));
    }

    #endregion

    #region Batch run

    [Fact]
    public async Task ExportAsync_RunsEveryTaskWithProgress()
    {
        Write("a.md", "# A\n```mermaid\ngraph TD\n  A-->B\n```\n");
        Write("docs/b.mmd", "graph LR\n  X-->Y");
        Write("docs/deep/c.markdown", "# C");
        var seen = new List<BatchExportTask>();
        var service = new BatchExportService((task, _) =>
        {
            seen.Add(task);
            return Task.FromResult(new BatchExportItemResult(task.SourcePath, task.OutputPath, true, null));
        });
        var progress = new RecordingProgress();

        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output), progress);

        Assert.Equal(3, summary.TotalFiles);
        Assert.Equal(3, summary.SucceededCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.False(summary.HasFailures);
        Assert.Equal(
            new[] { "a.html", Rel("docs/b.html"), Rel("docs/deep/c.html") },
            seen.Select(t => Path.GetRelativePath(_output, t.OutputPath)));
        Assert.Equal(new[] { 0, 1, 2, 3 }, progress.Reports.Select(p => p.Completed));
        Assert.All(progress.Reports, p => Assert.Equal(3, p.Total));
        Assert.Null(progress.Reports[0].CurrentFile);
        Assert.Equal(seen[2].SourcePath, progress.Reports[^1].CurrentFile);
    }

    [Fact]
    public async Task ExportAsync_PartialFailures_DoNotStopTheBatch()
    {
        Write("1-ok.md", "# ok");
        Write("2-throws.md", "# throws");
        Write("3-fails.md", "# fails");
        Write("4-ok.md", "# ok");
        var service = new BatchExportService((task, _) =>
        {
            var name = Path.GetFileName(task.SourcePath);
            if (name.Contains("throws")) throw new InvalidOperationException("renderer crashed");
            return Task.FromResult(new BatchExportItemResult(task.SourcePath, task.OutputPath, !name.Contains("fails"),
                name.Contains("fails") ? "bad diagram" : null));
        });

        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output));

        Assert.Equal(4, summary.TotalFiles);
        Assert.Equal(2, summary.SucceededCount);
        Assert.Equal(2, summary.FailedCount);
        Assert.True(summary.HasFailures);
        Assert.Equal("renderer crashed", summary.Items.Single(i => i.SourcePath.EndsWith("2-throws.md")).ErrorMessage);
        Assert.Equal("bad diagram", summary.Items.Single(i => i.SourcePath.EndsWith("3-fails.md")).ErrorMessage);
        Assert.True(summary.Items.Single(i => i.SourcePath.EndsWith("4-ok.md")).Success);
    }

    [Fact]
    public async Task ExportAsync_FilesWithoutDiagrams_AreSkippedNotFailed()
    {
        Write("diagrams.md", MarkdownWithTwoDiagrams);
        Write("plain.md", "# no diagrams");
        Write("empty.mmd", "   ");
        var service = new BatchExportService((task, _) =>
            Task.FromResult(new BatchExportItemResult(task.SourcePath, task.OutputPath, true, null)));

        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Svg, _output));

        Assert.Equal(3, summary.TotalFiles);
        Assert.Equal(2, summary.SucceededCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.Equal(2, summary.SkippedCount);
        Assert.All(summary.Items.Where(i => i.Skipped), i => Assert.Null(i.OutputPath));
    }

    [Fact]
    public async Task ExportAsync_SameNameDifferentExtension_DoesNotOverwrite()
    {
        Write("a.md", "# markdown");
        Write("a.mmd", "graph TD\n  A-->B");
        var outputs = new List<string>();
        var service = new BatchExportService((task, _) =>
        {
            outputs.Add(task.OutputPath);
            return Task.FromResult(new BatchExportItemResult(task.SourcePath, task.OutputPath, true, null));
        });

        await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output));

        Assert.Equal(2, outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(outputs, o => Path.GetFileName(o) == "a.html");
        Assert.Contains(outputs, o => Path.GetFileName(o) == "a.mmd.html");
    }

    [Fact]
    public async Task ExportAsync_EveryOutputStaysInsideTheOutputFolder()
    {
        Write("x/y/z/deep.md", "# deep");
        Write("top.md", "# top");
        var outputs = new List<string>();
        var service = new BatchExportService((task, _) =>
        {
            outputs.Add(task.OutputPath);
            return Task.FromResult(new BatchExportItemResult(task.SourcePath, task.OutputPath, true, null));
        });

        await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pdf, _output));

        var root = Path.GetFullPath(_output) + Path.DirectorySeparatorChar;
        Assert.All(outputs, o => Assert.StartsWith(root, o));
    }

    [Fact]
    public async Task ExportAsync_EmptyFolder_HasNoItems()
    {
        var progress = new RecordingProgress();

        var summary = await new BatchExportService().ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output), progress);

        Assert.Equal(0, summary.TotalFiles);
        Assert.Empty(summary.Items);
        Assert.Equal(new BatchExportProgress(0, 0, null), Assert.Single(progress.Reports));
    }

    [Fact]
    public async Task ExportAsync_Cancellation_StopsTheBatch()
    {
        Write("a.md", "# a");
        Write("b.md", "# b");
        Write("c.md", "# c");
        using var cts = new CancellationTokenSource();
        var calls = 0;
        var service = new BatchExportService((task, _) =>
        {
            if (++calls == 1) cts.Cancel();
            return Task.FromResult(new BatchExportItemResult(task.SourcePath, task.OutputPath, true, null));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output), null, cts.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExportAsync_NestedDefaultOutput_IsNotReExported()
    {
        Write("a.md", "# a");
        var outputFolder = Path.Combine(_workspace, "export");
        Write("export/a.md", "# from an earlier export");
        var sources = new List<string>();
        var service = new BatchExportService((task, _) =>
        {
            sources.Add(task.SourcePath);
            return Task.FromResult(new BatchExportItemResult(task.SourcePath, task.OutputPath, true, null));
        });

        await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, outputFolder));

        Assert.Equal(Path.GetFullPath(Path.Combine(_workspace, "a.md")), Assert.Single(sources));
    }

    #endregion

    #region Built-in exporter

    [Fact]
    public async Task DefaultExporter_WritesStandaloneHtmlPreservingStructure()
    {
        Write("guide/intro.md", "# Intro <script>alert(1)</script>\n\nHello **world**\n\n```mermaid\ngraph TD\n  A-->B\n```\n");
        Write("flow.mmd", "graph LR\n  X --> Y");

        var summary = await new BatchExportService().ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output));

        Assert.Equal(2, summary.SucceededCount);
        var intro = File.ReadAllText(Path.Combine(_output, "guide", "intro.html"));
        Assert.StartsWith("<!DOCTYPE html>", intro);
        Assert.Contains("<title>intro</title>", intro);
        Assert.Contains("<strong>world</strong>", intro);
        Assert.Contains("<pre class=\"mermaid\">graph TD\n  A--&gt;B</pre>", intro);
        Assert.DoesNotContain("<script>alert(1)</script>", intro);
        Assert.Contains("mermaid.initialize(", intro);
        Assert.Contains(BatchExportService.MermaidCdnUrl, intro);

        var flow = File.ReadAllText(Path.Combine(_output, "flow.html"));
        Assert.Contains("class=\"mermaid-mode\"", flow);
        Assert.Contains("<pre class=\"mermaid\">graph LR\n  X --&gt; Y</pre>", flow);
    }

    [Fact]
    public async Task DefaultExporter_SingleFileToExplicitFileName()
    {
        var file = Write("doc.md", "# Doc");
        var target = Path.Combine(_output, "nested", "Final Name.html");

        var summary = await new BatchExportService().ExportAsync(new BatchExportRequest(file, BatchExportFormat.Html, target));

        Assert.Equal(Path.GetFullPath(target), Assert.Single(summary.Items).OutputPath);
        Assert.True(File.Exists(target));
    }

    [Fact]
    public async Task DefaultExporter_SvgPngPdfWithoutRenderer_FailWithAClearMessage()
    {
        Write("flow.mmd", "graph TD\n  A-->B");
        var service = new BatchExportService();

        foreach (var format in new[] { BatchExportFormat.Svg, BatchExportFormat.Png, BatchExportFormat.Pdf })
        {
            var summary = await service.ExportAsync(new BatchExportRequest(_workspace, format, _output));

            var item = Assert.Single(summary.Items);
            Assert.False(item.Success);
            Assert.Contains("WebView2", item.ErrorMessage);
        }
    }

    [Fact]
    public async Task DefaultExporter_UsesRendererHooks()
    {
        Write("doc.md", MarkdownWithTwoDiagrams);
        Write("flow.mmd", "graph TD\n  A-->B");
        var rendered = new List<string>();
        var renderers = new BatchExportRenderers
        {
            RenderMermaidSvgAsync = (code, _) =>
            {
                rendered.Add(code);
                return Task.FromResult($"<svg xmlns=\"http://www.w3.org/2000/svg\"><!-- {code.Split('\n')[0]} --></svg>");
            },
            RasterizeSvgToPngAsync = (svg, _) => Task.FromResult(new byte[] { 0x89, 0x50, 0x4E, 0x47 }),
            PrintHtmlToPdfAsync = (html, path, _) => File.WriteAllTextAsync(path, "%PDF-1.7 " + html.Length)
        };
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(renderers));

        var svg = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Svg, Path.Combine(_output, "svg")));
        var png = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Png, Path.Combine(_output, "png")));
        var pdf = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pdf, Path.Combine(_output, "pdf")));

        Assert.Equal(3, svg.SucceededCount);
        Assert.Contains("sequenceDiagram", File.ReadAllText(Path.Combine(_output, "svg", "doc-diagram-2.svg")));
        Assert.Equal(3, png.SucceededCount);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(Path.Combine(_output, "png", "flow.png")));
        Assert.Equal(2, pdf.SucceededCount);
        Assert.StartsWith("%PDF", File.ReadAllText(Path.Combine(_output, "pdf", "doc.pdf")));
        Assert.Equal(6, rendered.Count);
    }

    [Fact]
    public async Task DefaultExporter_RendererReturnsNothing_IsAFailure()
    {
        Write("flow.mmd", "graph TD\n  A-->B");
        var renderers = new BatchExportRenderers { RenderMermaidSvgAsync = (_, _) => Task.FromResult("") };

        var summary = await new BatchExportService(BatchExportService.CreateDefaultExporter(renderers))
            .ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Svg, _output));

        Assert.Equal(1, summary.FailedCount);
        Assert.False(File.Exists(Path.Combine(_output, "flow.svg")));
    }

    [Fact]
    public void BuildStandaloneHtml_InlinesMermaidScriptSafely()
    {
        var html = BatchExportService.BuildStandaloneHtml("t", "graph TD\n  A-->B", isMermaidFile: true,
            mermaidScript: "var s = '</script><b>';");

        Assert.Contains("var s = '<\\/script><b>';", html);
        Assert.DoesNotContain(BatchExportService.MermaidCdnUrl, html);
    }

    [Fact]
    public void BuildStandaloneHtml_NoDiagrams_HasNoScripts()
    {
        var html = BatchExportService.BuildStandaloneHtml("<Title>", "# Hello\n\n<iframe src=x></iframe>", isMermaidFile: false);

        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<iframe", html);
        Assert.Contains("<title>&lt;Title&gt;</title>", html);
        Assert.Contains("<h1", html);
    }

    [Fact]
    public void BuildStandaloneHtml_MermaidCodeIsEscaped()
    {
        var html = BatchExportService.BuildStandaloneHtml("t",
            "```Mermaid\ngraph TD\n  A[\"</pre><script>alert(1)</script>\"]-->B\n```\n", isMermaidFile: false);

        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.Contains("<pre class=\"mermaid\">graph TD\n  A[&quot;&lt;/pre&gt;&lt;script&gt;alert(1)&lt;/script&gt;&quot;]--&gt;B</pre>", html);
    }

    [Fact]
    public void MermaidCdnUrl_MatchesTheBundledVersion()
    {
        Assert.Contains($"mermaid@{MermaidVersionResolver.BundledVersion}/", BatchExportService.MermaidCdnUrl);
    }

    #endregion
}
