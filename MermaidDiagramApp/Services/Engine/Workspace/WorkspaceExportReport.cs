using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>What a workspace export writes (§3.4). Separate from the pinned <c>BatchExportFormat</c> (C11).</summary>
    [Flags]
    public enum WorkspaceExportFormats { None = 0, Svg = 1, Png = 2, MarkdownIndex = 4, HtmlBundle = 8, Pptx = 16 }

    /// <summary>A workspace export request. <see cref="PngScale"/> is clamped to 1..4.</summary>
    public sealed record WorkspaceExportRequest(string RootPath, string OutputPath, WorkspaceExportFormats Formats,
        bool DiagramsOnly = false, string? ThemePresetId = null, int PngScale = 2, bool IncludeBrokenLinkReport = true)
    {
        /// <summary>Full path of the bundled <c>mermaid.min.js</c> copied once into the HTML bundle's <c>assets/</c>.</summary>
        public string? MermaidScriptPath { get; init; }
    }

    /// <summary>One written (or failed / skipped) output. <see cref="DiagramIndex"/> is 1-based.</summary>
    public sealed record WorkspaceExportItem(string SourceRelativePath, int? DiagramIndex, WorkspaceExportFormats Format,
        string? OutputRelativePath, bool Success, bool Skipped, string? Error, long Bytes, TimeSpan Duration);

    /// <summary>The export result; also written as <c>export-report.json</c> / <c>export-report.md</c>, including on cancel.</summary>
    public sealed record WorkspaceExportReport(string RootPath, string OutputPath, DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc,
        bool Cancelled, IReadOnlyList<WorkspaceExportItem> Items, WorkspaceGraphSummary Graph, IReadOnlyList<WorkspaceLinkDiagnostic> BrokenLinks)
    {
        public int Succeeded => Items.Count(i => i.Success);
        public int Failed => Items.Count(i => !i.Success && !i.Skipped);
        public int SkippedCount => Items.Count(i => i.Skipped);
    }

    /// <summary>Phase: plan | render | write | index | report.</summary>
    public sealed record WorkspaceExportProgress(string Phase, int Done, int Total, string? Current);

    /// <summary>Renders Mermaid for a workspace export. GUI: WebView2; CLI: headless browser (or none).</summary>
    public interface IWorkspaceDiagramRenderer
    {
        Task<string> RenderSvgAsync(string mermaidCode, string theme, CancellationToken ct);
        Task<byte[]> RasterizePngAsync(string svg, int scale, CancellationToken ct);
    }

    /// <summary>Serializes a <see cref="WorkspaceExportReport"/> (JSON schema v1, Markdown). Deterministic, LF newlines.</summary>
    public static class WorkspaceExportReportWriter
    {
        public const string JsonFileName = "export-report.json";
        public const string MarkdownFileName = "export-report.md";
        public const int SchemaVersion = 1;

        public static string FormatName(WorkspaceExportFormats format) => format switch
        {
            WorkspaceExportFormats.Svg => "svg",
            WorkspaceExportFormats.Png => "png",
            WorkspaceExportFormats.MarkdownIndex => "md",
            WorkspaceExportFormats.HtmlBundle => "html",
            WorkspaceExportFormats.Pptx => "pptx",
            _ => format.ToString().ToLowerInvariant()
        };

        public static string ToJson(WorkspaceExportReport report)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, EngineJson.WriterOptions()))
            {
                w.WriteStartObject();
                w.WriteNumber("schemaVersion", SchemaVersion);
                w.WriteString("tool", "mermaid-diagram");
                w.WriteString("rootPath", report.RootPath);
                w.WriteString("outputPath", report.OutputPath);
                w.WriteString("startedUtc", report.StartedUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteString("finishedUtc", report.FinishedUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteBoolean("cancelled", report.Cancelled);
                w.WriteStartObject("summary");
                w.WriteNumber("items", report.Items.Count);
                w.WriteNumber("succeeded", report.Succeeded);
                w.WriteNumber("failed", report.Failed);
                w.WriteNumber("skipped", report.SkippedCount);
                w.WriteNumber("bytes", report.Items.Sum(i => i.Bytes));
                w.WriteEndObject();
                w.WriteStartObject("graph");
                w.WriteNumber("documents", report.Graph.Documents);
                w.WriteNumber("diagrams", report.Graph.Diagrams);
                w.WriteNumber("links", report.Graph.Links);
                w.WriteNumber("externalLinks", report.Graph.ExternalLinks);
                w.WriteNumber("broken", report.Graph.Broken);
                w.WriteNumber("cycles", report.Graph.Cycles);
                w.WriteNumber("orphanDocuments", report.Graph.OrphanDocuments);
                w.WriteEndObject();
                w.WriteStartArray("items");
                foreach (var item in report.Items)
                {
                    w.WriteStartObject();
                    w.WriteString("source", item.SourceRelativePath);
                    if (item.DiagramIndex is int d) w.WriteNumber("diagramIndex", d); else w.WriteNull("diagramIndex");
                    w.WriteString("format", FormatName(item.Format));
                    if (item.OutputRelativePath != null) w.WriteString("output", item.OutputRelativePath); else w.WriteNull("output");
                    w.WriteBoolean("success", item.Success);
                    w.WriteBoolean("skipped", item.Skipped);
                    if (item.Error != null) w.WriteString("error", item.Error); else w.WriteNull("error");
                    w.WriteNumber("bytes", item.Bytes);
                    w.WriteNumber("durationMs", (long)System.Math.Round(item.Duration.TotalMilliseconds, MidpointRounding.AwayFromZero));
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteStartArray("brokenLinks");
                foreach (var d in report.BrokenLinks)
                {
                    w.WriteStartObject();
                    w.WriteString("ruleId", d.RuleId);
                    w.WriteString("severity", d.Severity.ToString().ToLowerInvariant());
                    w.WriteString("source", d.Detail.SourceRelativePath);
                    w.WriteNumber("line", d.Detail.Line);
                    w.WriteNumber("column", d.Detail.Column);
                    w.WriteString("target", d.Detail.Target);
                    w.WriteString("message", d.Detail.Message);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            return EngineJson.NormalizeNewlines(Encoding.UTF8.GetString(stream.ToArray())) + "\n";
        }

        public static string ToMarkdown(WorkspaceExportReport report)
        {
            var sb = new StringBuilder();
            sb.Append("# Workspace export report\n\n");
            if (report.Cancelled) sb.Append("> **Cancelled.** The items below were done before the export stopped.\n\n");
            sb.Append("| Items | Succeeded | Failed | Skipped |\n|---:|---:|---:|---:|\n");
            sb.Append($"| {report.Items.Count} | {report.Succeeded} | {report.Failed} | {report.SkippedCount} |\n\n");
            sb.Append($"Workspace: {report.Graph.Documents} documents · {report.Graph.Diagrams} diagrams · {report.Graph.Links} links · {report.Graph.Broken} broken · {report.Graph.Cycles} cycles\n\n");

            var problems = report.Items.Where(i => !i.Success).ToList();
            if (problems.Count > 0)
            {
                sb.Append("## Failed and skipped\n\n| Source | Diagram | Format | Status | Reason |\n|---|---:|---|---|---|\n");
                foreach (var item in problems)
                {
                    sb.Append($"| {Cell(item.SourceRelativePath)} | {(item.DiagramIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "")} | {FormatName(item.Format)} | {(item.Skipped ? "skipped" : "failed")} | {Cell(item.Error ?? string.Empty)} |\n");
                }

                sb.Append('\n');
            }

            if (report.BrokenLinks.Count > 0)
            {
                sb.Append("## Broken links\n\n| Rule | Location | Target | Message |\n|---|---|---|---|\n");
                foreach (var d in report.BrokenLinks)
                {
                    sb.Append($"| {d.RuleId} | {Cell(d.Detail.SourceRelativePath)}:{d.Detail.Line} | {Cell(d.Detail.Target)} | {Cell(d.Detail.Message)} |\n");
                }

                sb.Append('\n');
            }

            sb.Append("## Outputs\n\n");
            var written = report.Items.Where(i => i.Success && i.OutputRelativePath != null).ToList();
            if (written.Count == 0) sb.Append("_Nothing was written._\n");
            foreach (var item in written) sb.Append("- ").Append(Cell(item.OutputRelativePath!)).Append('\n');
            return sb.ToString();
        }

        internal static string Cell(string text) =>
            (text ?? string.Empty).Replace("\\", "\\\\").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
    }
}
