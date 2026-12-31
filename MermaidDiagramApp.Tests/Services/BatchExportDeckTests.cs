using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.5 batch export additions: the Deck format (parsing, {stem}.deck.html outputs, planning,
/// the headless deck exporter) and Theme Studio presets in HTML / deck output, with the default
/// preset producing exactly the v1.4 HTML.
/// </summary>
public sealed class BatchExportDeckTests : IDisposable
{
    private readonly string _root;
    private readonly string _workspace;
    private readonly string _output;

    public BatchExportDeckTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "BatchExportDeckTests", Guid.NewGuid().ToString("N"));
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

    private const string Talk = "# Talk\n\nIntro\n\n---\n\n## Flow\n\n```mermaid\ngraph TD\n  A-->B\n```\n\n---\n\n## End\n\nThanks";

    private const string FakeMermaidScript = "window.mermaid={initialize:function(){},run:function(){}};/* </script> */";

    #region Format

    [Theory]
    [InlineData("deck")]
    [InlineData("DECK")]
    [InlineData(".deck")]
    [InlineData("slides")]
    public void TryParseFormat_AcceptsDeckAndSlides(string value)
    {
        Assert.True(BatchExportService.TryParseFormat(value, out var format));
        Assert.Equal(BatchExportFormat.Deck, format);
    }

    [Fact]
    public void Deck_IsADocumentFormat_WithHtmlExtension()
    {
        Assert.Equal(".html", BatchExportService.GetExtension(BatchExportFormat.Deck));
        Assert.Equal(".deck.html", BatchExportService.GetOutputSuffix(BatchExportFormat.Deck));
        Assert.Equal(".html", BatchExportService.GetOutputSuffix(BatchExportFormat.Html));
        Assert.False(BatchExportService.IsDiagramFormat(BatchExportFormat.Deck));
        Assert.Equal(ExportFormat.Deck, BatchExportService.ToExportFormat(BatchExportFormat.Deck));
        // v1.6 appends Pptx and Pack after Deck, so Deck keeps its numeric value but is no longer last
        Assert.Contains(BatchExportFormat.Deck, Enum.GetValues<BatchExportFormat>());
    }

    [Fact]
    public void ExportFormatDeck_HasPickerMetadata()
    {
        Assert.Equal(".html", ExportFormats.Extension(ExportFormat.Deck));
        Assert.Equal("HTML Slide Deck", ExportFormats.FileTypeLabel(ExportFormat.Deck));
        Assert.Equal("Slide Deck", ExportFormats.DisplayName(ExportFormat.Deck));
        Assert.False(ExportFormats.IsDiagramFormat(ExportFormat.Deck));
        Assert.Equal("Deck", ExportFormats.ToStoredValue(ExportFormat.Deck));
        Assert.Contains(ExportFormat.Deck, Enum.GetValues<ExportFormat>());
    }

    [Fact]
    public void MapOutputPath_WritesStemDotDeckDotHtml()
    {
        var mapped = BatchExportService.MapOutputPath("docs/talk.md", _output, BatchExportFormat.Deck);

        Assert.Equal(Path.Combine(_output, "docs", "talk.deck.html"), mapped);
        Assert.Null(BatchExportService.MapOutputPath("../escape.md", _output, BatchExportFormat.Deck));
    }

    #endregion

    #region Planning

    [Fact]
    public void PlanTasks_Markdown_OneDeckPerDocument_KeepsWholeText()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "talk.md"), "talk.md");

        var task = Assert.Single(BatchExportService.PlanTasks(source, Talk, _output, BatchExportFormat.Deck, diagramsOnly: false));

        Assert.Equal(Talk, task.SourceText);
        Assert.EndsWith("talk.deck.html", task.OutputPath);
        Assert.False(task.IsMermaidFile);
    }

    [Fact]
    public void PlanTasks_DiagramsOnly_KeepsTheDocumentForDiagramsMode()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "talk.md"), "talk.md");

        var task = Assert.Single(BatchExportService.PlanTasks(source, Talk, _output, BatchExportFormat.Deck, diagramsOnly: true));

        Assert.True(task.DiagramsOnly);
        Assert.Equal(Talk, task.SourceText);
    }

    [Fact]
    public void PlanTasks_DiagramsOnlyWithoutDiagrams_IsSkipped()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "notes.md"), "notes.md");
        Assert.Empty(BatchExportService.PlanTasks(source, "# Notes\n\ntext", _output, BatchExportFormat.Deck, diagramsOnly: true));
    }

    [Fact]
    public void PlanTasks_MermaidFile_IsOneDeck()
    {
        var source = new BatchExportSource(Path.Combine(_workspace, "flow.mmd"), "flow.mmd");

        var task = Assert.Single(BatchExportService.PlanTasks(source, "graph TD\nA-->B", _output, BatchExportFormat.Deck, diagramsOnly: false));

        Assert.True(task.IsMermaidFile);
        Assert.EndsWith("flow.deck.html", task.OutputPath);
    }

    [Fact]
    public void ResolveOutputRoot_SingleFileToDeckPath_WritesExactlyThatFile()
    {
        var file = Write("talk.md", Talk);
        var target = Path.Combine(_output, "slides.deck.html");

        var root = BatchExportService.ResolveOutputRoot(new BatchExportRequest(file, BatchExportFormat.Deck, target), out var single);

        Assert.Equal(target, single);
        Assert.Equal(_output, root);
    }

    #endregion

    #region Exporting

    [Fact]
    public async Task ExportAsync_Deck_WritesSelfContainedDecks()
    {
        Write("talk.md", Talk);
        Write("sub/flow.mmd", "graph LR\n  X-->Y");
        var exporter = BatchExportService.CreateDefaultExporter(new BatchExportRenderers { MermaidScript = FakeMermaidScript });

        var summary = await new BatchExportService(exporter).ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Deck, _output));

        Assert.Equal(2, summary.SucceededCount);
        Assert.Equal(0, summary.FailedCount);
        var talk = File.ReadAllText(Path.Combine(_output, "talk.deck.html"));
        Assert.Equal(3, CountOccurrences(talk, "<section class=\"slide"));
        Assert.Contains("<pre class=\"mermaid\">", talk);
        Assert.Contains("<\\/script", talk);
        Assert.DoesNotContain("http://", talk);
        Assert.DoesNotContain("https://", talk);
        Assert.Contains("@media print", talk);
        var flow = File.ReadAllText(Path.Combine(_output, "sub", "flow.deck.html"));
        Assert.Contains("X--&gt;Y", flow);
    }

    [Fact]
    public async Task ExportAsync_DeckWithoutScript_StillHasNoExternalUrls()
    {
        Write("talk.md", Talk);

        var summary = await new BatchExportService().ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Deck, _output));

        Assert.Equal(1, summary.SucceededCount);
        var html = File.ReadAllText(Path.Combine(_output, "talk.deck.html"));
        Assert.DoesNotContain("http", html);
        Assert.Contains(SlideDeckHtmlBuilder.MissingRendererNote, html);
    }

    [Fact]
    public async Task ExportAsync_DeckAndHtml_OfTheSameFolder_DoNotCollide()
    {
        Write("talk.md", Talk);

        await new BatchExportService().ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output));
        await new BatchExportService().ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Deck, _output));

        Assert.True(File.Exists(Path.Combine(_output, "talk.html")));
        Assert.True(File.Exists(Path.Combine(_output, "talk.deck.html")));
    }

    [Fact]
    public async Task ExportAsync_DeckOfSameStemInOneFolder_KeepsBoth()
    {
        Write("talk.md", Talk);
        Write("talk.mmd", "graph TD\nA-->B");

        var summary = await new BatchExportService().ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Deck, _output));

        Assert.Equal(2, summary.SucceededCount);
        Assert.Equal(2, Directory.GetFiles(_output, "*.deck.html").Length);
    }

    [Fact]
    public async Task ExportAsync_DiagramsOnlyDeck_HasOneSlidePerDiagram()
    {
        Write("doc.md", "# Doc\n\nIntro\n\n## One\n\n```mermaid\ngraph TD\nA-->B\n```\n\nMiddle\n\n## Two\n\n```mermaid\nsequenceDiagram\nA->>B: hi\n```\n\nOutro");

        await new BatchExportService().ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Deck, _output, DiagramsOnly: true));

        var html = File.ReadAllText(Path.Combine(_output, "doc.deck.html"));
        Assert.Equal(2, CountOccurrences(html, "<section class=\"slide"));
        Assert.DoesNotContain("Outro", html);
    }

    [Fact]
    public void BuildSlideDeckHtml_UsesThemeAndDeckTitle()
    {
        var theme = MermaidThemeConfigBuilder.ForExport(ThemePresetService.BuiltIns.Single(p => p.Id == "builtin-warm-paper"));
        var task = new BatchExportTask(Path.Combine(_workspace, "t.md"), "t.md", Path.Combine(_output, "t.deck.html"),
            BatchExportFormat.Deck, false, false, "---\ntitle: My <Talk>\n---\n# A\n\n---\n\n# B");

        var html = BatchExportService.BuildSlideDeckHtml(task, new BatchExportRenderers { Theme = theme })!;

        Assert.Contains("<title>My &lt;Talk&gt;</title>", html);
        Assert.Contains(theme.Background, html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSlideDeckHtml_BlankDocument_IsNull()
    {
        var task = new BatchExportTask(Path.Combine(_workspace, "t.md"), "t.md", Path.Combine(_output, "t.deck.html"),
            BatchExportFormat.Deck, false, false, "   \n\n");

        Assert.Null(BatchExportService.BuildSlideDeckHtml(task, new BatchExportRenderers()));
    }

    #endregion

    #region Theme in standalone HTML

    [Fact]
    public void BuildStandaloneHtml_NullOrDefaultTheme_IsByteIdenticalToV14()
    {
        const string markdown = "# Title\n\n```mermaid\ngraph TD\n  A-->B\n```\n";
        var v14 = BatchExportService.BuildStandaloneHtml("Doc", markdown, false, "/*script*/");

        Assert.Equal(v14, BatchExportService.BuildStandaloneHtml("Doc", markdown, false, "/*script*/", null));
        Assert.Equal(v14, BatchExportService.BuildStandaloneHtml("Doc", markdown, false, "/*script*/",
            MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset)));
        Assert.Contains("mermaid.initialize({ startOnLoad: true, theme: 'default', securityLevel: 'strict' });", v14);
    }

    [Fact]
    public void BuildStandaloneHtml_CustomTheme_InitializesWithPresetAndBackground()
    {
        var preset = ThemePresetService.BuiltIns.Single(p => p.Id == "builtin-midnight-neon");
        var theme = MermaidThemeConfigBuilder.ForExport(preset);

        var html = BatchExportService.BuildStandaloneHtml("Doc", "```mermaid\ngraph TD\nA-->B\n```", false, "/*s*/", theme);

        Assert.Contains("mermaid.initialize({\"startOnLoad\":true,\"theme\":\"base\",\"securityLevel\":\"strict\"", html);
        Assert.Contains("\"look\":\"classic\"", html);
        Assert.Contains("pre.mermaid { background: " + preset.Dark.Background.Hex, html);
        Assert.DoesNotContain("theme: 'default'", html);
    }

    [Fact]
    public void BuildStandaloneHtml_CustomThemeWithoutDiagrams_AddsNoScript()
    {
        var theme = MermaidThemeConfigBuilder.ForExport(ThemePresetService.BuiltIns[1]);
        var html = BatchExportService.BuildStandaloneHtml("Doc", "# Just text", false, "/*s*/", theme);

        Assert.DoesNotContain("mermaid.initialize", html);
    }

    [Fact]
    public async Task ExportAsync_Html_UsesRendererTheme()
    {
        Write("a.md", "```mermaid\ngraph TD\nA-->B\n```");
        var theme = MermaidThemeConfigBuilder.ForExport(ThemePresetService.BuiltIns.Single(p => p.Id == "builtin-forest-sketch"));
        var exporter = BatchExportService.CreateDefaultExporter(new BatchExportRenderers { Theme = theme });

        await new BatchExportService(exporter).ExportAsync(new BatchExportRequest(_workspace, BatchExportFormat.Html, _output));

        Assert.Contains("\"look\":\"handDrawn\"", File.ReadAllText(Path.Combine(_output, "a.html")));
    }

    [Fact]
    public void BatchExportRequest_ThemePresetId_IsATrailingOptionalParameter()
    {
        var request = new BatchExportRequest("in", BatchExportFormat.Deck);
        Assert.Null(request.ThemePresetId);
        Assert.Equal("forest-sketch", (request with { ThemePresetId = "forest-sketch" }).ThemePresetId);
    }

    #endregion

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
