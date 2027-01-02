using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 §3.4 workspace export run: fake renderer, no-renderer skips, failures continue, cancellation report, progress.</summary>
public class WorkspaceBatchExporterTests
{
    private const string TwoDiagrams = "# Doc\n\n```mermaid\ngraph TD\nA-->B\n```\n\n```mermaid\nsequenceDiagram\nA->>B: hi\n```\n";

    private static WorkspaceExportPlan Plan(V210TempWorkspace ws, string output, WorkspaceExportFormats formats, string? scriptPath = null)
    {
        var graph = ws.Build();
        return WorkspaceExportPlanner.Plan(graph, new WorkspaceExportRequest(ws.Root, output, formats, ThemePresetId: "dark") { MermaidScriptPath = scriptPath }, File.ReadAllText);
    }

    [Fact]
    public async Task Export_WritesEverything_AndTheReport()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("docs/a.md", TwoDiagrams + "\n[[flow]]\n");
        ws.Write("docs/flow.mmd", "graph LR\nX-->Y\n");
        var script = ws.Write("assets-src/mermaid.min.js", "/* mermaid */");
        var output = Path.Combine(ws.Root, "..", Path.GetFileName(ws.Root) + "-out");
        var plan = Plan(ws, output, WorkspaceExportFormats.Svg | WorkspaceExportFormats.Png | WorkspaceExportFormats.HtmlBundle | WorkspaceExportFormats.MarkdownIndex | WorkspaceExportFormats.Pptx, script);
        var renderer = new V210FakeWorkspaceRenderer();
        var writer = new V210MemoryWriter();
        var exporter = new WorkspaceBatchExporter(renderer, File.ReadAllText, writer.Write, new FixedClock());

        var report = await exporter.ExportAsync(plan, null, CancellationToken.None);

        Assert.False(report.Cancelled);
        Assert.Equal(0, report.Failed);
        Assert.All(report.Items, i => Assert.True(i.Success, i.OutputRelativePath + ": " + i.Error));
        Assert.Contains("data-theme=\"dark\"", writer.Text(output, "docs/a-diagram-1.svg"));
        Assert.NotNull(writer.Text(output, "docs/flow.png"));
        Assert.Equal("/* mermaid */", writer.Text(output, WorkspaceHtmlBundleWriter.MermaidAssetPath));
        Assert.Equal(WorkspaceHtmlBundleWriter.BundleScript, writer.Text(output, WorkspaceHtmlBundleWriter.BundleAssetPath));
        Assert.Contains("href=\"flow.html\"", writer.Text(output, "docs/a.html"));
        Assert.Contains("docs/a-diagram-1.svg", writer.Text(output, "INDEX.md"));
        Assert.NotNull(writer.Text(output, WorkspaceExportReportWriter.JsonFileName));
        Assert.NotNull(writer.Text(output, WorkspaceExportReportWriter.MarkdownFileName));

        // SVGs are rendered once per diagram (PNG reuses them); the deck renders its own slides
        Assert.Equal(3 + 2 + 1, renderer.Rendered.Count);

        var pptxBytes = writer.Files[Path.GetFullPath(Path.Combine(output, "docs", "a.pptx"))];
        using var pptx = PresentationDocument.Open(new MemoryStream(pptxBytes), false);
        Assert.Equal(3, pptx.PresentationPart!.SlideParts.Count()); // title + 2 diagrams
    }

    [Fact]
    public async Task NoRenderer_SkipsSvgPngPptx_WithReasons_ButWritesHtml()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", TwoDiagrams);
        var output = ws.Path_("../" + Path.GetFileName(ws.Root) + "-out");
        var plan = Plan(ws, output, WorkspaceExportFormats.Svg | WorkspaceExportFormats.Pptx | WorkspaceExportFormats.MarkdownIndex);
        var writer = new V210MemoryWriter();
        var report = await new WorkspaceBatchExporter(null, File.ReadAllText, writer.Write).ExportAsync(plan, null, CancellationToken.None);

        var skipped = report.Items.Where(i => i.Skipped).ToList();
        Assert.Equal(3, skipped.Count);
        Assert.Contains(skipped, i => i.Format == WorkspaceExportFormats.Pptx && i.Error == WorkspaceBatchExporter.NoRendererPptxMessage);
        Assert.Contains(skipped, i => i.Format == WorkspaceExportFormats.Svg && i.Error == WorkspaceBatchExporter.NoRendererMessage);
        Assert.Equal(0, report.Failed);
        Assert.NotNull(writer.Text(output, "INDEX.md"));
    }

    [Fact]
    public async Task FailingItems_DoNotStopTheBatch()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", TwoDiagrams);
        var output = ws.Path_("../" + Path.GetFileName(ws.Root) + "-out");
        var plan = Plan(ws, output, WorkspaceExportFormats.Svg | WorkspaceExportFormats.HtmlBundle);
        var renderer = new V210FakeWorkspaceRenderer { FailWhen = code => code.StartsWith("graph", StringComparison.Ordinal) };
        var writer = new V210MemoryWriter { FailWhen = path => path.EndsWith("bundle.js", StringComparison.Ordinal) };
        var report = await new WorkspaceBatchExporter(renderer, File.ReadAllText, writer.Write).ExportAsync(plan, null, CancellationToken.None);

        Assert.Equal(3, report.Failed); // diagram 1 render, bundle.js write, mermaid.min.js missing
        Assert.Contains(report.Items, i => i.DiagramIndex == 1 && i.Error == "Parse error in diagram");
        Assert.Contains(report.Items, i => i.OutputRelativePath == WorkspaceHtmlBundleWriter.MermaidAssetPath && i.Error!.Contains("mermaid.min.js"));
        Assert.Contains(report.Items, i => i.DiagramIndex == 2 && i.Success);
        Assert.Contains(report.Items, i => i.OutputRelativePath == "a.html" && i.Success);
    }

    [Fact]
    public async Task Cancellation_MidRun_WritesReportWithCancelledTrue()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", TwoDiagrams);
        ws.Write("b.md", TwoDiagrams);
        var output = ws.Path_("../" + Path.GetFileName(ws.Root) + "-out");
        var plan = Plan(ws, output, WorkspaceExportFormats.Svg);
        using var cts = new CancellationTokenSource();
        var renderer = new V210FakeWorkspaceRenderer { OnRender = _ => { } };
        var writer = new V210MemoryWriter();
        var done = 0;
        var progress = new SyncProgress(p =>
        {
            if (p.Phase == "render" && p.Done == 2 && ++done == 1) cts.Cancel();
        });

        var report = await new WorkspaceBatchExporter(renderer, File.ReadAllText, writer.Write).ExportAsync(plan, progress, cts.Token);

        Assert.True(report.Cancelled);
        Assert.Equal(2, report.Items.Count);
        var json = writer.Text(output, WorkspaceExportReportWriter.JsonFileName)!;
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("cancelled").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("items").GetArrayLength());
        Assert.Contains("Cancelled", writer.Text(output, WorkspaceExportReportWriter.MarkdownFileName));
    }

    [Fact]
    public async Task Progress_IsMonotonic_AndEndsWithReport()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", TwoDiagrams);
        var output = ws.Path_("../" + Path.GetFileName(ws.Root) + "-out");
        var plan = Plan(ws, output, WorkspaceExportFormats.Svg | WorkspaceExportFormats.MarkdownIndex);
        var seen = new List<WorkspaceExportProgress>();
        await new WorkspaceBatchExporter(new V210FakeWorkspaceRenderer(), File.ReadAllText, new V210MemoryWriter().Write)
            .ExportAsync(plan, new SyncProgress(seen.Add), CancellationToken.None);

        Assert.Equal("plan", seen[0].Phase);
        Assert.Equal("report", seen[^1].Phase);
        Assert.All(seen, p => Assert.Equal(plan.Tasks.Count, p.Total));
        for (var i = 1; i < seen.Count; i++) Assert.True(seen[i].Done >= seen[i - 1].Done);
        Assert.Contains(seen, p => p.Phase == "index");
    }

    [Fact]
    public async Task Report_JsonShape_AndBrokenLinks()
    {
        using var ws = new V210TempWorkspace();
        ws.Write("a.md", "[x](missing.md)\n");
        var output = ws.Path_("../" + Path.GetFileName(ws.Root) + "-out");
        var plan = Plan(ws, output, WorkspaceExportFormats.MarkdownIndex);
        var writer = new V210MemoryWriter();
        var report = await new WorkspaceBatchExporter(null, File.ReadAllText, writer.Write, new FixedClock()).ExportAsync(plan, null, CancellationToken.None);

        Assert.Single(report.BrokenLinks);
        using var doc = JsonDocument.Parse(writer.Text(output, WorkspaceExportReportWriter.JsonFileName)!);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("2027-01-02T10:00:00Z", root.GetProperty("startedUtc").GetString());
        Assert.Equal("LINK001", root.GetProperty("brokenLinks")[0].GetProperty("ruleId").GetString());
        Assert.Equal("md", root.GetProperty("items")[0].GetProperty("format").GetString());
        Assert.Equal(1, root.GetProperty("graph").GetProperty("documents").GetInt32());
        Assert.DoesNotContain("\r\n", writer.Text(output, WorkspaceExportReportWriter.JsonFileName));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class SyncProgress : IProgress<WorkspaceExportProgress>
    {
        private readonly Action<WorkspaceExportProgress> _action;
        public SyncProgress(Action<WorkspaceExportProgress> action) => _action = action;
        public void Report(WorkspaceExportProgress value) => _action(value);
    }
}
