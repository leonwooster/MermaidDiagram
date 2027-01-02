using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// <c>batch-export &lt;folder&gt;</c>: SVG/PNG/INDEX.md/HTML bundle/PPTX of a whole workspace (spec §3.4, §6.1, C30).
    /// html and md work without a browser; svg/png need a headless Chrome/Edge (exit 2 otherwise); pptx degrades.
    /// </summary>
    public static class BatchExportCommand
    {
        public const string DefaultOutputFolder = "mermaid-export";
        private const long MaxScriptBytes = 32L * 1024 * 1024;

        public static WorkspaceExportFormats ParseFormats(IEnumerable<string> names)
        {
            var formats = WorkspaceExportFormats.None;
            foreach (var n in names)
            {
                formats |= n switch
                {
                    "svg" => WorkspaceExportFormats.Svg,
                    "png" => WorkspaceExportFormats.Png,
                    "html" => WorkspaceExportFormats.HtmlBundle,
                    "md" => WorkspaceExportFormats.MarkdownIndex,
                    "pptx" => WorkspaceExportFormats.Pptx,
                    _ => WorkspaceExportFormats.None
                };
            }

            return formats;
        }

        public static async Task<int> RunAsync(CliCommandContext ctx)
        {
            var o = ctx.Options;
            var root = o.Resolve(o.Positionals[0]);
            if (!ctx.Fs.DirectoryExists(root)) throw new CliUsageException($"Not a folder: {o.Positionals[0]}");
            var output = o.Resolve(o.Output ?? DefaultOutputFolder);
            var formats = ParseFormats(o.Formats);
            var needsImages = (formats & (WorkspaceExportFormats.Svg | WorkspaceExportFormats.Png)) != 0;

            HeadlessBrowserRenderer? renderer = null;
            if (needsImages || (formats & WorkspaceExportFormats.Pptx) != 0)
            {
                renderer = CliRendering.CreateRenderer(ctx);
                if (renderer == null && needsImages)
                {
                    throw new CliUsageException(o.Renderer == CliRendererKind.None
                        ? "svg/png export needs a renderer, but --renderer none was given."
                        : "svg/png export needs a headless Chrome or Edge; none was found (use --browser <path> or MERMAID_CLI_BROWSER, or export html,md only).");
                }

                if (renderer == null) ctx.Info("warning: no headless browser found; PowerPoint decks get source-text slides.");
            }

            var graph = await WorkspaceCheckCommand.BuildGraphAsync(ctx, root).ConfigureAwait(false);
            string? Read(string path) => ctx.Fs.ReadAllText(path, 2L * 1024 * 1024);

            if (renderer != null)
            {
                var sources = new List<string>();
                foreach (var node in graph.Nodes.Where(n => n.Kind == WorkspaceNodeKind.Document))
                {
                    var text = Read(Path.Combine(graph.RootPath, node.RelativePath));
                    if (text == null) continue;
                    var lines = MarkdownFenceScanner.SplitLines(text);
                    foreach (var block in MermaidElementLocator.EnumerateBlocks(text, MermaidFileKinds.IsMarkdownPath(node.RelativePath)))
                    {
                        sources.Add(string.Join("\n", lines.Skip(block.ContentStartLine - 1).Take(System.Math.Max(0, block.ContentEndLine - block.ContentStartLine + 1))));
                    }
                }

                try
                {
                    await renderer.PrerenderAsync(sources, o.Theme ?? "default", ctx.CancellationToken).ConfigureAwait(false);
                }
                catch (HeadlessRenderException ex)
                {
                    ctx.Info("warning: batch prerender failed (" + ex.Message + "); diagrams are rendered one by one.");
                }
            }

            var script = CliRendering.MermaidScriptPath(ctx.Environment);
            var scriptExists = ctx.Fs.FileExists(script) || File.Exists(script);
            if ((formats & WorkspaceExportFormats.HtmlBundle) != 0 && !scriptExists)
                ctx.Info("warning: assets/mermaid.min.js is missing next to the CLI; the HTML bundle can't render diagrams.");
            var request = new WorkspaceExportRequest(graph.RootPath, output, formats, o.DiagramsOnly, o.Theme, o.Scale, IncludeBrokenLinkReport: true)
            {
                MermaidScriptPath = scriptExists ? script : null
            };

            // mermaid.min.js is ~3 MB: read it without the 2 MB document cap (in-memory file system first, then disk)
            string? ReadForExport(string path) => string.Equals(path, script, StringComparison.Ordinal)
                ? ctx.Fs.ReadAllText(path, MaxScriptBytes) ?? PhysicalCliFileSystem.Instance.ReadAllText(path, MaxScriptBytes)
                : Read(path);
            var plan = WorkspaceExportPlanner.Plan(graph, request, ReadForExport);
            var exporter = new WorkspaceBatchExporter(renderer, ReadForExport, (path, bytes) => WriteUnder(ctx, output, path, bytes), ctx.Environment.Clock);
            var progress = o.Verbose ? new InlineProgress(p => ctx.Stderr.WriteLine($"[{p.Phase}] {p.Done}/{p.Total} {p.Current}")) : null;
            var report = await exporter.ExportAsync(plan, progress, ctx.CancellationToken).ConfigureAwait(false);

            var failed = report.Items.Count(i => !i.Success && !i.Skipped);
            var skipped = report.Items.Count(i => i.Skipped);
            var written = report.Items.Count(i => i.Success && !i.Skipped);
            foreach (var item in report.Items.Where(i => !i.Success && !i.Skipped))
            {
                ctx.Stderr.WriteLine($"error: {item.SourceRelativePath}{(item.DiagramIndex is { } d ? " diagram " + d : string.Empty)} ({item.Format}): {item.Error}");
            }

            ctx.Info($"Exported {written} {(written == 1 ? "file" : "files")}, {failed} failed, {skipped} skipped → {ctx.DisplayPath(output)}");
            if (report.BrokenLinks.Count > 0) ctx.Info($"{report.BrokenLinks.Count} broken {(report.BrokenLinks.Count == 1 ? "link" : "links")} (see export-report.md)");
            if (report.Cancelled) return CliExitCodes.UsageOrIo;
            return failed > 0 ? CliExitCodes.Findings : CliExitCodes.Ok;
        }

        private static void WriteUnder(CliCommandContext ctx, string output, string path, byte[] bytes)
        {
            var full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(output, path));
            if (!CliFileSystem.IsUnder(full, output)) throw new IOException($"Refusing to write outside the output folder: {path}");
            ctx.Fs.WriteAllBytes(full, bytes);
        }

        private sealed class InlineProgress : IProgress<WorkspaceExportProgress>
        {
            private readonly Action<WorkspaceExportProgress> _report;
            public InlineProgress(Action<WorkspaceExportProgress> report) => _report = report;
            public void Report(WorkspaceExportProgress value) => _report(value);
        }
    }
}
