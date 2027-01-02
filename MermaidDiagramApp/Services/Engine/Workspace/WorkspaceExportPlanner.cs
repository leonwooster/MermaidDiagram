using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    public enum WorkspaceExportTaskKind { Svg, Png, Pptx, HtmlAsset, HtmlPage, HtmlIndex, MarkdownIndex }

    /// <summary>
    /// One planned output. <see cref="OutputRelativePath"/> is relative to the output folder ('/').
    /// <see cref="DiagramIndex"/> is 1-based (Svg/Png).
    /// </summary>
    public sealed record WorkspaceExportTask(WorkspaceExportTaskKind Kind, WorkspaceExportFormats Format, string SourceRelativePath,
        string? SourceFullPath, int? DiagramIndex, string OutputRelativePath)
    {
        public string? MermaidCode { get; init; }
        public string? Title { get; init; }
    }

    /// <summary>
    /// The planned export. <see cref="Rejected"/> are items refused while planning (path guard);
    /// <see cref="HtmlPaths"/> maps source relative paths to bundle pages, <see cref="ImagePaths"/> maps
    /// diagram keys (<c>path#diagram-N</c>) to the planned SVG (else PNG) output.
    /// </summary>
    public sealed record WorkspaceExportPlan(WorkspaceExportRequest Request, WorkspaceLinkGraph Graph, IReadOnlyList<WorkspaceExportTask> Tasks,
        IReadOnlyList<WorkspaceExportItem> Rejected)
    {
        public IReadOnlyDictionary<string, string> HtmlPaths { get; init; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string> ImagePaths { get; init; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// Plans a workspace export (§3.4): the output tree mirrors the source tree under
    /// <see cref="WorkspaceExportRequest.OutputPath"/> (<c>a/b.md</c> → <c>a/b-diagram-2.svg</c>,
    /// <c>a/b.html</c>; <c>a/c.mmd</c> → <c>a/c.svg</c>). Every output is checked with
    /// <see cref="IsUnder"/>. Documents inside the output folder are skipped. Pure apart from <c>readText</c>.
    /// </summary>
    public static class WorkspaceExportPlanner
    {
        public const string IndexFileName = "INDEX.md";
        public const string HtmlIndexFileName = "index.html";

        public static WorkspaceExportPlan Plan(WorkspaceLinkGraph g, WorkspaceExportRequest r, Func<string, string?> readText)
        {
            if (g == null) throw new ArgumentNullException(nameof(g));
            if (r == null) throw new ArgumentNullException(nameof(r));
            if (readText == null) throw new ArgumentNullException(nameof(readText));

            var tasks = new List<WorkspaceExportTask>();
            var rejected = new List<WorkspaceExportItem>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var htmlPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var imagePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var svgTasks = new List<WorkspaceExportTask>();
            var pngTasks = new List<WorkspaceExportTask>();
            var pptxTasks = new List<WorkspaceExportTask>();
            var pageTasks = new List<WorkspaceExportTask>();
            var outputFull = SafeFull(r.OutputPath);

            string Claim(string desired, string sourceRel)
            {
                if (used.Add(desired)) return desired;
                var ext = Path.GetExtension(desired);
                var withSource = desired.Substring(0, desired.Length - ext.Length) + Path.GetExtension(sourceRel) + ext;
                var candidate = withSource;
                for (var n = 2; !used.Add(candidate); n++) candidate = withSource.Substring(0, withSource.Length - ext.Length) + "-" + n + ext;
                return candidate;
            }

            bool Guard(string relative, string sourceRel, int? diagramIndex, WorkspaceExportFormats format)
            {
                if (IsUnder(r.OutputPath, Path.Combine(r.OutputPath, relative.Replace('/', Path.DirectorySeparatorChar)))) return true;
                rejected.Add(new WorkspaceExportItem(sourceRel, diagramIndex, format, relative, false, false, "Output path escapes the output folder", 0, TimeSpan.Zero));
                return false;
            }

            foreach (var file in g.Files)
            {
                var rel = file.RelativePath.Replace('\\', '/');
                if (outputFull != null && IsUnder(outputFull, file.FullPath)) continue;
                var text = readText(file.FullPath);
                if (text == null)
                {
                    rejected.Add(new WorkspaceExportItem(rel, null, r.Formats, null, false, true, "File could not be read (missing or larger than 2 MB)", 0, TimeSpan.Zero));
                    continue;
                }

                var isMarkdown = MermaidFileKinds.IsMarkdownPath(rel);
                var lines = MarkdownFenceScanner.SplitLines(text);
                var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
                if (r.DiagramsOnly && blocks.Count == 0) continue;
                var stem = StemOf(rel);
                var title = g.Nodes.FirstOrDefault(n => n.Kind == WorkspaceNodeKind.Document && string.Equals(n.Key, rel, StringComparison.OrdinalIgnoreCase))?.Title
                            ?? Path.GetFileNameWithoutExtension(rel);

                foreach (var block in blocks)
                {
                    var code = BlockCode(lines, block);
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    var number = block.Index + 1;
                    var baseName = isMarkdown ? $"{stem}-diagram-{number}" : stem;
                    var key = WorkspaceLinkGraphService.DiagramKey(rel, number);
                    if (r.Formats.HasFlag(WorkspaceExportFormats.Svg))
                    {
                        var output = Claim(baseName + ".svg", rel);
                        if (Guard(output, rel, number, WorkspaceExportFormats.Svg))
                        {
                            svgTasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.Svg, WorkspaceExportFormats.Svg, rel, file.FullPath, number, output) { MermaidCode = code, Title = title });
                            imagePaths[key] = output;
                        }
                    }

                    if (r.Formats.HasFlag(WorkspaceExportFormats.Png))
                    {
                        var output = Claim(baseName + ".png", rel);
                        if (Guard(output, rel, number, WorkspaceExportFormats.Png))
                        {
                            pngTasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.Png, WorkspaceExportFormats.Png, rel, file.FullPath, number, output) { MermaidCode = code, Title = title });
                            if (!imagePaths.ContainsKey(key)) imagePaths[key] = output;
                        }
                    }
                }

                if (r.Formats.HasFlag(WorkspaceExportFormats.Pptx) && blocks.Count > 0)
                {
                    var output = Claim(stem + ".pptx", rel);
                    if (Guard(output, rel, null, WorkspaceExportFormats.Pptx))
                    {
                        pptxTasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.Pptx, WorkspaceExportFormats.Pptx, rel, file.FullPath, null, output) { Title = title });
                    }
                }

                if (r.Formats.HasFlag(WorkspaceExportFormats.HtmlBundle))
                {
                    var output = Claim(stem + ".html", rel);
                    if (Guard(output, rel, null, WorkspaceExportFormats.HtmlBundle))
                    {
                        htmlPaths[rel] = output;
                        pageTasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.HtmlPage, WorkspaceExportFormats.HtmlBundle, rel, file.FullPath, null, output) { Title = title });
                    }
                }
            }

            tasks.AddRange(svgTasks);
            tasks.AddRange(pngTasks);
            tasks.AddRange(pptxTasks);
            if (r.Formats.HasFlag(WorkspaceExportFormats.HtmlBundle))
            {
                tasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.HtmlAsset, WorkspaceExportFormats.HtmlBundle, string.Empty, r.MermaidScriptPath, null,
                    Claim(WorkspaceHtmlBundleWriter.MermaidAssetPath, string.Empty)));
                tasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.HtmlAsset, WorkspaceExportFormats.HtmlBundle, string.Empty, null, null,
                    Claim(WorkspaceHtmlBundleWriter.BundleAssetPath, string.Empty)));
                tasks.AddRange(pageTasks);
                tasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.HtmlIndex, WorkspaceExportFormats.HtmlBundle, string.Empty, null, null,
                    Claim(HtmlIndexFileName, string.Empty)));
            }

            if (r.Formats.HasFlag(WorkspaceExportFormats.MarkdownIndex))
            {
                tasks.Add(new WorkspaceExportTask(WorkspaceExportTaskKind.MarkdownIndex, WorkspaceExportFormats.MarkdownIndex, string.Empty, null, null,
                    Claim(IndexFileName, string.Empty)));
            }

            return new WorkspaceExportPlan(r, g, tasks, rejected) { HtmlPaths = htmlPaths, ImagePaths = imagePaths };
        }

        /// <summary>
        /// True when <paramref name="path"/> is strictly below <paramref name="root"/> (both normalized;
        /// the root gets a trailing separator so <c>/out-evil</c> isn't under <c>/out</c>). Case-insensitive on Windows.
        /// </summary>
        public static bool IsUnder(string root, string path)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var r = Path.GetFullPath(root);
                var p = Path.GetFullPath(path);
                if (!r.EndsWith(Path.DirectorySeparatorChar)) r += Path.DirectorySeparatorChar;
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return p.Length > r.Length && p.StartsWith(r, comparison);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        /// <summary>The Mermaid code of a block (content lines joined with \n, trimmed of blank edges).</summary>
        public static string BlockCode(string[] lines, DiagramBlock block)
        {
            var sb = new StringBuilder();
            var last = System.Math.Min(block.ContentEndLine, lines.Length);
            for (var i = block.ContentStartLine; i <= last; i++)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(lines[i - 1]);
            }

            return sb.ToString().Trim('\n', '\r');
        }

        internal static string StemOf(string rel)
        {
            var ext = Path.GetExtension(rel);
            return ext.Length > 0 ? rel.Substring(0, rel.Length - ext.Length) : rel;
        }

        private static string? SafeFull(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Runs a <see cref="WorkspaceExportPlan"/>: renders SVG/PNG through the renderer (skipped with a
    /// reason when there is none), builds PPTX decks, writes the HTML bundle and <c>INDEX.md</c>, then
    /// always writes <c>export-report.json</c> and <c>export-report.md</c> (also on cancel). A failing
    /// item doesn't stop the batch; cancellation is checked between tasks and passed to the renderer.
    /// </summary>
    public sealed class WorkspaceBatchExporter
    {
        public const string NoRendererMessage = "No renderer available (SVG/PNG need a browser)";
        public const string NoRendererPptxMessage = "PowerPoint export needs a renderer for the diagram images";

        private readonly IWorkspaceDiagramRenderer? _renderer;
        private readonly Func<string, string?> _readText;
        private readonly Action<string, byte[]> _writeFileAtomic;
        private readonly TimeProvider _clock;

        public WorkspaceBatchExporter(IWorkspaceDiagramRenderer? renderer, Func<string, string?> readText, Action<string, byte[]> writeFileAtomic, TimeProvider? clock = null)
        {
            _renderer = renderer;
            _readText = readText ?? throw new ArgumentNullException(nameof(readText));
            _writeFileAtomic = writeFileAtomic ?? throw new ArgumentNullException(nameof(writeFileAtomic));
            _clock = clock ?? TimeProvider.System;
        }

        public async Task<WorkspaceExportReport> ExportAsync(WorkspaceExportPlan plan, IProgress<WorkspaceExportProgress>? p, CancellationToken ct)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var request = plan.Request;
            var started = _clock.GetUtcNow();
            var items = new List<WorkspaceExportItem>(plan.Rejected);
            var svgCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // diagram key → output (images)
            var theme = string.IsNullOrWhiteSpace(request.ThemePresetId) ? "default" : request.ThemePresetId!;
            var scale = System.Math.Clamp(request.PngScale, 1, 4);
            var total = plan.Tasks.Count;
            var cancelled = false;
            p?.Report(new WorkspaceExportProgress("plan", 0, total, null));

            for (var i = 0; i < plan.Tasks.Count; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var task = plan.Tasks[i];
                var startTicks = _clock.GetTimestamp();
                p?.Report(new WorkspaceExportProgress(PhaseOf(task.Kind), i, total, task.OutputRelativePath));
                try
                {
                    var item = await RunAsync(plan, task, svgCache, written, theme, scale, startTicks, ct).ConfigureAwait(false);
                    items.Add(item);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    items.Add(new WorkspaceExportItem(task.SourceRelativePath, task.DiagramIndex, task.Format, task.OutputRelativePath, false, false,
                        LogSanitizer.Sanitize(ex.Message), 0, _clock.GetElapsedTime(startTicks)));
                }

                p?.Report(new WorkspaceExportProgress(PhaseOf(task.Kind), i + 1, total, task.OutputRelativePath));
            }

            var brokenLinks = request.IncludeBrokenLinkReport
                ? plan.Graph.Diagnostics.Where(d => d.Severity >= LintSeverity.Warn).ToList()
                : new List<WorkspaceLinkDiagnostic>();
            var report = new WorkspaceExportReport(request.RootPath, request.OutputPath, started, _clock.GetUtcNow(), cancelled, items, plan.Graph.Summary, brokenLinks);

            p?.Report(new WorkspaceExportProgress("report", total, total, WorkspaceExportReportWriter.JsonFileName));
            TryWrite(WorkspaceExportReportWriter.JsonFileName, WorkspaceExportReportWriter.ToJson(report));
            TryWrite(WorkspaceExportReportWriter.MarkdownFileName, WorkspaceExportReportWriter.ToMarkdown(report));
            return report;

            void TryWrite(string name, string content)
            {
                try
                {
                    _writeFileAtomic(Path.Combine(request.OutputPath, name), Encoding.UTF8.GetBytes(content));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Debug.WriteLine("Workspace export report could not be written: " + LogSanitizer.Sanitize(ex.Message));
                }
            }
        }

        private async Task<WorkspaceExportItem> RunAsync(WorkspaceExportPlan plan, WorkspaceExportTask task, Dictionary<string, string> svgCache,
                                                         Dictionary<string, string> written, string theme, int scale, long startTicks, CancellationToken ct)
        {
            WorkspaceExportItem Skip(string reason) =>
                new(task.SourceRelativePath, task.DiagramIndex, task.Format, task.OutputRelativePath, false, true, reason, 0, _clock.GetElapsedTime(startTicks));

            WorkspaceExportItem Write(byte[] bytes)
            {
                _writeFileAtomic(Path.Combine(plan.Request.OutputPath, task.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar)), bytes);
                return new WorkspaceExportItem(task.SourceRelativePath, task.DiagramIndex, task.Format, task.OutputRelativePath, true, false, null,
                    bytes.LongLength, _clock.GetElapsedTime(startTicks));
            }

            WorkspaceExportItem Fail(string error) =>
                new(task.SourceRelativePath, task.DiagramIndex, task.Format, task.OutputRelativePath, false, false, error, 0, _clock.GetElapsedTime(startTicks));

            switch (task.Kind)
            {
                case WorkspaceExportTaskKind.Svg:
                case WorkspaceExportTaskKind.Png:
                {
                    if (_renderer == null) return Skip(NoRendererMessage);
                    var key = WorkspaceLinkGraphService.DiagramKey(task.SourceRelativePath, task.DiagramIndex ?? 1);
                    if (!svgCache.TryGetValue(key, out var svg))
                    {
                        svg = await _renderer.RenderSvgAsync(task.MermaidCode ?? string.Empty, theme, ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(svg)) return Fail("The diagram rendered no SVG");
                        svgCache[key] = svg;
                    }

                    if (task.Kind == WorkspaceExportTaskKind.Svg)
                    {
                        var item = Write(Encoding.UTF8.GetBytes(svg));
                        written[key] = task.OutputRelativePath;
                        return item;
                    }

                    var png = await _renderer.RasterizePngAsync(svg, scale, ct).ConfigureAwait(false);
                    if (png == null || png.Length == 0) return Fail("The diagram could not be rasterized");
                    var pngItem = Write(png);
                    if (!written.ContainsKey(key)) written[key] = task.OutputRelativePath;
                    return pngItem;
                }

                case WorkspaceExportTaskKind.Pptx:
                {
                    if (_renderer == null) return Skip(NoRendererPptxMessage);
                    var text = _readText(task.SourceFullPath ?? string.Empty);
                    if (text == null) return Fail("File could not be read");
                    var type = MermaidFileKinds.IsMermaidPath(task.SourceRelativePath) ? ContentType.Mermaid : ContentType.MarkdownWithMermaid;
                    var deckPlan = PptxDeckPlanner.Plan(text, type, Path.GetFileNameWithoutExtension(task.SourceRelativePath));
                    if (deckPlan.IsEmpty) return Skip("No diagrams to put on slides");
                    var pngs = new Dictionary<int, byte[]>();
                    foreach (var slide in deckPlan.Slides)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var svg = await _renderer.RenderSvgAsync(slide.MermaidCode, theme, ct).ConfigureAwait(false);
                            var png = await _renderer.RasterizePngAsync(svg, scale, ct).ConfigureAwait(false);
                            if (png is { Length: > 0 }) pngs[slide.Index] = png;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // The slide gets the fallback text; the deck is still produced
                            Debug.WriteLine("Slide render failed: " + LogSanitizer.Sanitize(ex.Message));
                        }
                    }

                    var deck = PptxDeckPlanner.ToDeckContent(deckPlan, pngs);
                    return Write(PptxDeckBuilderService.Build(deck, new PptxDeckOptions { Created = _clock.GetUtcNow() }));
                }

                case WorkspaceExportTaskKind.HtmlAsset:
                {
                    if (string.Equals(task.OutputRelativePath, WorkspaceHtmlBundleWriter.BundleAssetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return Write(Encoding.UTF8.GetBytes(WorkspaceHtmlBundleWriter.BundleScript));
                    }

                    if (string.IsNullOrWhiteSpace(task.SourceFullPath)) return Fail("mermaid.min.js was not found (no script path given)");
                    var script = _readText(task.SourceFullPath!);
                    if (string.IsNullOrEmpty(script)) return Fail("mermaid.min.js was not found");
                    return Write(Encoding.UTF8.GetBytes(script));
                }

                case WorkspaceExportTaskKind.HtmlPage:
                {
                    var text = _readText(task.SourceFullPath ?? string.Empty);
                    if (text == null) return Fail("File could not be read");
                    var html = WorkspaceHtmlBundleWriter.RenderDocument(plan.Graph, task.SourceRelativePath, text, plan.HtmlPaths, task.Title);
                    return Write(Encoding.UTF8.GetBytes(html));
                }

                case WorkspaceExportTaskKind.HtmlIndex:
                    return Write(Encoding.UTF8.GetBytes(WorkspaceHtmlBundleWriter.RenderIndex(plan.Graph, plan.HtmlPaths)));

                case WorkspaceExportTaskKind.MarkdownIndex:
                    return Write(Encoding.UTF8.GetBytes(WorkspaceMarkdownIndexBuilder.Build(plan.Graph, written)));

                default:
                    return Fail("Unknown task");
            }
        }

        private static string PhaseOf(WorkspaceExportTaskKind kind) => kind switch
        {
            WorkspaceExportTaskKind.Svg or WorkspaceExportTaskKind.Png or WorkspaceExportTaskKind.Pptx => "render",
            WorkspaceExportTaskKind.MarkdownIndex => "index",
            _ => "write"
        };
    }
}
