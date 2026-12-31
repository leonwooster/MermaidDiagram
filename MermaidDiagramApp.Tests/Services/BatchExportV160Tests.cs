using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.6 batch export additions: the Pptx and Pack formats (parsing, suffixes, planning, the
/// default exporter with fake renderers), IncludeOnly filtering and PackAsFolder, and stable
/// numeric values of the existing enum members.
/// </summary>
public sealed class BatchExportV160Tests : IDisposable
{
    private readonly string _root;
    private readonly string _workspace;
    private readonly string _output;

    public BatchExportV160Tests()
    {
        _root = Path.Combine(Path.GetTempPath(), "BatchExportV160Tests", Guid.NewGuid().ToString("N"));
        _workspace = Path.Combine(_root, "workspace");
        _output = Path.Combine(_root, "out");
        Directory.CreateDirectory(_workspace);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_workspace, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private const string TwoDiagrams = "# Doc\n\n## First\n\nSome prose.\n\n```mermaid\ngraph TD\n  A-->B\n```\n\n## Second\n\n```mermaid\nsequenceDiagram\n  A->>B: hi\n```\n";

    private static BatchExportRenderers FakeRenderers(List<string>? rendered = null) => new()
    {
        RenderMermaidSvgAsync = (code, ct) =>
        {
            rendered?.Add(code);
            if (code.Contains("FAIL", StringComparison.Ordinal)) throw new InvalidOperationException("Parse error");
            return Task.FromResult("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        },
        RasterizeSvgToPngAsync = (svg, ct) => Task.FromResult(PptxDeckBuilderServiceTests.FakePng(400, 200))
    };

    #region Formats

    [Fact]
    public void EnumValues_OfExistingMembers_AreUnchanged()
    {
        Assert.Equal(0, (int)BatchExportFormat.Html);
        Assert.Equal(1, (int)BatchExportFormat.Svg);
        Assert.Equal(2, (int)BatchExportFormat.Png);
        Assert.Equal(3, (int)BatchExportFormat.Pdf);
        Assert.Equal(4, (int)BatchExportFormat.Deck);
        Assert.Equal(5, (int)BatchExportFormat.Pptx);
        Assert.Equal(6, (int)BatchExportFormat.Pack);

        Assert.Equal(0, (int)ExportFormat.Pdf);
        Assert.Equal(1, (int)ExportFormat.Html);
        Assert.Equal(2, (int)ExportFormat.Svg);
        Assert.Equal(3, (int)ExportFormat.Png);
        Assert.Equal(4, (int)ExportFormat.Word);
        Assert.Equal(5, (int)ExportFormat.Deck);
        Assert.Equal(6, (int)ExportFormat.Pptx);
        Assert.Equal(7, (int)ExportFormat.Pack);
    }

    [Theory]
    [InlineData("pptx", BatchExportFormat.Pptx)]
    [InlineData("PowerPoint", BatchExportFormat.Pptx)]
    [InlineData(".pptx", BatchExportFormat.Pptx)]
    [InlineData("pack", BatchExportFormat.Pack)]
    [InlineData("ZIP", BatchExportFormat.Pack)]
    public void TryParseFormat_AcceptsNewFormats(string value, BatchExportFormat expected)
    {
        Assert.True(BatchExportService.TryParseFormat(value, out var format));
        Assert.Equal(expected, format);
    }

    [Fact]
    public void Extensions_Suffixes_AndDocumentFormats()
    {
        Assert.Equal(".pptx", BatchExportService.GetExtension(BatchExportFormat.Pptx));
        Assert.Equal(".zip", BatchExportService.GetExtension(BatchExportFormat.Pack));
        Assert.Equal(".pptx", BatchExportService.GetOutputSuffix(BatchExportFormat.Pptx));
        Assert.Equal(".pack.zip", BatchExportService.GetOutputSuffix(BatchExportFormat.Pack));
        Assert.Equal(".pack.zip", BatchExportService.GetOutputSuffix(BatchExportFormat.Pack, packAsFolder: false));
        Assert.Equal(".pack", BatchExportService.GetOutputSuffix(BatchExportFormat.Pack, packAsFolder: true));
        Assert.Equal(".pptx", BatchExportService.GetOutputSuffix(BatchExportFormat.Pptx, packAsFolder: true));
        Assert.Equal(".deck.html", BatchExportService.GetOutputSuffix(BatchExportFormat.Deck, packAsFolder: true));
        Assert.False(BatchExportService.IsDiagramFormat(BatchExportFormat.Pptx));
        Assert.False(BatchExportService.IsDiagramFormat(BatchExportFormat.Pack));
        Assert.Equal(ExportFormat.Pptx, BatchExportService.ToExportFormat(BatchExportFormat.Pptx));
        Assert.Equal(ExportFormat.Pack, BatchExportService.ToExportFormat(BatchExportFormat.Pack));
    }

    [Fact]
    public void ExportFormats_HavePickerMetadata()
    {
        Assert.Equal(".pptx", ExportFormats.Extension(ExportFormat.Pptx));
        Assert.Equal(".zip", ExportFormats.Extension(ExportFormat.Pack));
        Assert.Equal("PowerPoint Presentation", ExportFormats.FileTypeLabel(ExportFormat.Pptx));
        Assert.Equal("Portable Markdown Pack", ExportFormats.FileTypeLabel(ExportFormat.Pack));
        Assert.False(ExportFormats.IsDiagramFormat(ExportFormat.Pptx));
        Assert.False(ExportFormats.IsDiagramFormat(ExportFormat.Pack));
    }

    [Fact]
    public void MapOutputPath_PptxAndPack()
    {
        var root = Path.GetFullPath(_output);
        Assert.Equal(Path.Combine(root, "docs", "a.pptx"), BatchExportService.MapOutputPath("docs/a.md", _output, BatchExportFormat.Pptx));
        Assert.Equal(Path.Combine(root, "docs", "a.pack.zip"), BatchExportService.MapOutputPath("docs/a.md", _output, BatchExportFormat.Pack));
        Assert.Equal(Path.Combine(root, "docs", "a.pack"), BatchExportService.MapOutputPath("docs/a.md", _output, BatchExportFormat.Pack, packAsFolder: true));
        Assert.Null(BatchExportService.MapOutputPath("../a.md", _output, BatchExportFormat.Pack));
    }

    #endregion

    #region Planning

    private BatchExportSource Source(string relative) => new(Path.Combine(_workspace, relative), relative);

    [Fact]
    public void PlanTasks_Pptx_OneTaskPerDocument_ImpliesDiagramsOnly()
    {
        var tasks = BatchExportService.PlanTasks(Source("a.md"), TwoDiagrams, _output, BatchExportFormat.Pptx, diagramsOnly: false);
        var task = Assert.Single(tasks);
        Assert.True(task.DiagramsOnly);
        Assert.Null(task.DiagramNumber);
        Assert.Equal(TwoDiagrams, task.SourceText);
        Assert.EndsWith("a.pptx", task.OutputPath);

        Assert.Single(BatchExportService.PlanTasks(Source("a.md"), TwoDiagrams, _output, BatchExportFormat.Pptx, diagramsOnly: true));
    }

    [Fact]
    public void PlanTasks_Pptx_NoDiagrams_IsSkipped()
    {
        Assert.Empty(BatchExportService.PlanTasks(Source("a.md"), "# Prose only", _output, BatchExportFormat.Pptx, false));
    }

    [Fact]
    public void PlanTasks_Pack_OneTaskPerDocument_EvenWithoutDiagrams()
    {
        var task = Assert.Single(BatchExportService.PlanTasks(Source("a.md"), "# Prose only", _output, BatchExportFormat.Pack, false));
        Assert.Equal("# Prose only", task.SourceText);
        Assert.False(task.PackAsFolder);
        Assert.EndsWith("a.pack.zip", task.OutputPath);

        var folder = Assert.Single(BatchExportService.PlanTasks(Source("a.md"), TwoDiagrams, _output, BatchExportFormat.Pack, false, packAsFolder: true));
        Assert.True(folder.PackAsFolder);
        Assert.EndsWith("a.pack", folder.OutputPath);

        Assert.Empty(BatchExportService.PlanTasks(Source("a.md"), "  \n", _output, BatchExportFormat.Pack, false));
    }

    [Fact]
    public void PlanTasks_MermaidFile_PptxAndPack()
    {
        var pptx = Assert.Single(BatchExportService.PlanTasks(Source("flow.mmd"), "graph TD\nA-->B", _output, BatchExportFormat.Pptx, false));
        Assert.True(pptx.IsMermaidFile);
        Assert.EndsWith("flow.pptx", pptx.OutputPath);
        var pack = Assert.Single(BatchExportService.PlanTasks(Source("flow.mmd"), "graph TD\nA-->B", _output, BatchExportFormat.Pack, false, packAsFolder: true));
        Assert.EndsWith("flow.pack", pack.OutputPath);
    }

    [Fact]
    public void PackWithDiagramsOnly_IsAPlanningError()
    {
        Assert.Equal("--diagrams-only can't be combined with --format pack", BatchExportService.GetPlanningError(BatchExportFormat.Pack, true));
        Assert.Null(BatchExportService.GetPlanningError(BatchExportFormat.Pack, false));
        Assert.Null(BatchExportService.GetPlanningError(BatchExportFormat.Pptx, true));
        Assert.Null(BatchExportService.GetPlanningError(BatchExportFormat.Html, true));

        var ex = Assert.Throws<ArgumentException>(() => BatchExportService.PlanTasks(Source("a.md"), TwoDiagrams, _output, BatchExportFormat.Pack, diagramsOnly: true));
        Assert.Contains(BatchExportService.PackDiagramsOnlyError, ex.Message);
    }

    [Fact]
    public async Task ExportAsync_PackWithDiagramsOnly_Throws()
    {
        Write("a.md", TwoDiagrams);
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));
        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pack, _output, DiagramsOnly: true)));
        Assert.Contains(BatchExportService.PackDiagramsOnlyError, ex.Message);
        Assert.False(Directory.Exists(_output));
    }

    [Fact]
    public void Request_NewInitProperties_DefaultOff_PositionalCtorUnchanged()
    {
        var request = new BatchExportRequest("in", BatchExportFormat.Html, "out", true, "theme");
        Assert.Null(request.IncludeOnly);
        Assert.False(request.PackAsFolder);
        var withInit = request with { IncludeOnly = new[] { "x" }, PackAsFolder = true };
        Assert.True(withInit.PackAsFolder);
        Assert.Equal("theme", withInit.ThemePresetId);
    }

    #endregion

    #region IncludeOnly

    [Fact]
    public void FilterSources_NullKeepsAll_ElseCaseInsensitiveFullPaths()
    {
        var a = Write("a.md", "x");
        var b = Write("sub/b.md", "x");
        var sources = BatchExportService.DiscoverFiles(_workspace);
        Assert.Equal(2, BatchExportService.FilterSources(sources, null).Count);
        Assert.Empty(BatchExportService.FilterSources(sources, Array.Empty<string>()));

        var filtered = BatchExportService.FilterSources(sources, new[] { b.ToUpperInvariant(), Path.Combine(_workspace, "missing.md"), "" });
        // Case-insensitive like the rest of batch export (Windows paths)
        Assert.Equal(new[] { Path.Combine("sub", "b.md") }, filtered.Select(s => s.RelativePath));

        var unnormalized = Path.Combine(_workspace, "sub", "..", "a.md");
        Assert.Equal(a, BatchExportService.FilterSources(sources, new[] { unnormalized }).Single().FullPath);
    }

    [Fact]
    public async Task ExportAsync_IncludeOnly_ExportsJustThoseFiles()
    {
        Write("a.md", "# A");
        var b = Write("b.md", "# B");
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(new BatchExportRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output) { IncludeOnly = new[] { b } });
        Assert.Equal(1, summary.TotalFiles);
        Assert.Equal(1, summary.SucceededCount);
        Assert.True(File.Exists(Path.Combine(_output, "b.html")));
        Assert.False(File.Exists(Path.Combine(_output, "a.html")));
    }

    #endregion

    #region Default exporter

    [Fact]
    public async Task Exporter_Pptx_WritesAValidDeck()
    {
        Write("docs/a.md", TwoDiagrams);
        var rendered = new List<string>();
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers(rendered)));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pptx, _output));

        Assert.Equal(1, summary.SucceededCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.Equal(2, rendered.Count);
        var path = Path.Combine(_output, "docs", "a.pptx");
        Assert.Equal(path, summary.Items.Single().OutputPath);
        Assert.Empty(Directory.GetFiles(Path.Combine(_output, "docs"), "*.tmp"));

        using var doc = PresentationDocument.Open(path, false);
        Assert.Equal(3, doc.PresentationPart!.SlideParts.Count());
        var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2016).Validate(doc).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => e.Description)));
    }

    [Fact]
    public async Task Exporter_Pptx_FailedDiagram_GetsPlaceholder_AndSucceeds()
    {
        Write("a.md", "## Ok\n\n```mermaid\ngraph TD\nA\n```\n\n## Bad\n\n```mermaid\nFAIL\n```\n");
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pptx, _output));
        var item = summary.Items.Single();
        Assert.True(item.Success);
        Assert.Contains("1 diagram(s) could not be rendered", item.ErrorMessage);

        using var zip = ZipFile.OpenRead(Path.Combine(_output, "a.pptx"));
        Assert.Single(zip.Entries, e => e.FullName.StartsWith("ppt/media/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Exporter_Pptx_AllDiagramsFail_IsAFailure()
    {
        Write("a.md", "```mermaid\nFAIL\n```\n");
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pptx, _output));
        Assert.Equal(1, summary.FailedCount);
        Assert.False(File.Exists(Path.Combine(_output, "a.pptx")));
    }

    [Fact]
    public async Task Exporter_Pptx_WithoutRenderer_FailsWithMessage()
    {
        Write("a.md", TwoDiagrams);
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(new BatchExportRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pptx, _output));
        var item = summary.Items.Single();
        Assert.False(item.Success);
        Assert.Equal("PowerPoint export needs the diagram renderer (WebView2), which isn't available here.", item.ErrorMessage);
    }

    [Fact]
    public async Task Exporter_Pack_WritesZipWithRewrittenDocumentAndImages()
    {
        Write("docs/img/logo.png", "PNGDATA");
        Write("docs/a.md", "![logo](img/logo.png)\n\n" + TwoDiagrams);
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pack, _output));

        Assert.Equal(1, summary.SucceededCount);
        var zipPath = Path.Combine(_output, "docs", "a.pack.zip");
        using var zip = ZipFile.OpenRead(zipPath);
        Assert.Equal(new[] { "a.md", "assets/diagram-01.png", "assets/diagram-02.png", "assets/logo.png" }, zip.Entries.Select(e => e.FullName));
        using var reader = new StreamReader(zip.GetEntry("a.md")!.Open());
        var markdown = reader.ReadToEnd();
        Assert.StartsWith("![logo](assets/logo.png)\n", markdown);
        Assert.Contains("![First](assets/diagram-01.png)", markdown);
        Assert.DoesNotContain("```mermaid", markdown);
    }

    [Fact]
    public async Task Exporter_Pack_AsFolder()
    {
        Write("a.md", TwoDiagrams);
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pack, _output) { PackAsFolder = true });
        Assert.Equal(1, summary.SucceededCount);
        var folder = Path.Combine(_output, "a.pack");
        Assert.Equal(folder, summary.Items.Single().OutputPath);
        Assert.True(File.Exists(Path.Combine(folder, "a.md")));
        Assert.True(File.Exists(Path.Combine(folder, "assets", "diagram-02.png")));
    }

    [Fact]
    public async Task Exporter_Pack_SingleDocument_ToExplicitPaths()
    {
        var doc = Write("a.md", TwoDiagrams);
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));

        var zipTarget = Path.Combine(_root, "custom.zip");
        var zipSummary = await service.ExportAsync(new BatchExportRequest(doc, BatchExportFormat.Pack, zipTarget));
        Assert.Equal(zipTarget, zipSummary.Items.Single().OutputPath);
        Assert.True(File.Exists(zipTarget));

        var folderTarget = Path.Combine(_root, "custom.pack");
        var folderSummary = await service.ExportAsync(new BatchExportRequest(doc, BatchExportFormat.Pack, folderTarget) { PackAsFolder = true });
        Assert.Equal(folderTarget, folderSummary.Items.Single().OutputPath);
        Assert.True(File.Exists(Path.Combine(folderTarget, "a.md")));
    }

    [Fact]
    public async Task Exporter_Pack_PartialFailure_KeepsFenceAndReportsWarning()
    {
        Write("a.md", "```mermaid\ngraph TD\nA\n```\n\n```mermaid\nFAIL\n```\n");
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pack, _output) { PackAsFolder = true });
        var item = summary.Items.Single();
        Assert.True(item.Success);
        Assert.Contains("Diagram 2 could not be rendered", item.ErrorMessage);
        Assert.Contains("```mermaid\nFAIL\n```", File.ReadAllText(Path.Combine(_output, "a.pack", "a.md")));
    }

    [Fact]
    public async Task Exporter_Pack_WithoutRenderer_FailsWhenThereAreDiagrams()
    {
        Write("a.md", TwoDiagrams);
        Write("b.md", "# No diagrams");
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(new BatchExportRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pack, _output));
        var a = summary.Items.Single(i => i.SourcePath.EndsWith("a.md"));
        Assert.False(a.Success);
        Assert.Equal(BatchExportService.PackRendererMissingMessage, a.ErrorMessage);
        Assert.Contains("isn't available here", a.ErrorMessage);
        Assert.True(summary.Items.Single(i => i.SourcePath.EndsWith("b.md")).Success);
        Assert.True(File.Exists(Path.Combine(_output, "b.pack.zip")));
    }

    [Fact]
    public async Task Exporter_PptxAndPack_SameStem_GetDistinctOutputs()
    {
        Write("a.md", TwoDiagrams);
        Write("a.mmd", "graph TD\nX-->Y");
        var service = new BatchExportService(BatchExportService.CreateDefaultExporter(FakeRenderers()));
        var summary = await service.ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Pack, _output) { PackAsFolder = true });
        Assert.Equal(2, summary.SucceededCount);
        Assert.True(Directory.Exists(Path.Combine(_output, "a.pack")));
        Assert.True(Directory.Exists(Path.Combine(_output, "a.mmd.pack")));
    }

    #endregion
}
