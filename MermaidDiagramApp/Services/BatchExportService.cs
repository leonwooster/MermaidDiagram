using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Markdig;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Export;

namespace MermaidDiagramApp.Services
{
    /// <summary>Output formats of batch (workspace) export and <c>--export</c> on the command line.</summary>
    public enum BatchExportFormat
    {
        Html,
        Svg,
        Png,
        Pdf,

        /// <summary>Offline HTML slide deck, one per document (v1.5).</summary>
        Deck,

        /// <summary>PowerPoint deck, one slide per diagram (v1.6).</summary>
        Pptx,

        /// <summary>Portable Markdown pack: the document plus rendered diagram images (v1.6).</summary>
        Pack
    }

    /// <summary>What to export: a file or folder, the format, and where to write.</summary>
    /// <param name="OutputPath">
    /// Output folder (or, for a single document exported whole, a file path with the format's
    /// extension). Null = <see cref="BatchExportService.GetDefaultOutputRoot"/>.
    /// </param>
    /// <param name="ThemePresetId">
    /// Diagram theme preset (id, slug or name) requested with <c>--theme</c>; null = the built-in
    /// default. The caller resolves it to <see cref="BatchExportRenderers.Theme"/>.
    /// </param>
    public sealed record BatchExportRequest(
        string InputPath,
        BatchExportFormat Format,
        string? OutputPath = null,
        bool DiagramsOnly = false,
        string? ThemePresetId = null)
    {
        /// <summary>
        /// Only export these files (full paths, case-insensitive) of the discovered set; null =
        /// every exportable file. Used to re-export just the changed files of a workspace.
        /// </summary>
        public IReadOnlyCollection<string>? IncludeOnly { get; init; }

        /// <summary>Write <see cref="BatchExportFormat.Pack"/> as a <c>{stem}.pack</c> folder instead of a <c>{stem}.pack.zip</c>.</summary>
        public bool PackAsFolder { get; init; }
    }

    /// <summary>
    /// One output to produce. For diagram outputs (SVG/PNG, or a .mmd file) <see cref="MermaidCode"/>
    /// is the diagram; for document outputs (HTML/PDF) <see cref="SourceText"/> is the Markdown to
    /// render (just the diagrams' fences with <c>--diagrams-only</c>).
    /// </summary>
    public sealed record BatchExportTask(
        string SourcePath,
        string RelativePath,
        string OutputPath,
        BatchExportFormat Format,
        bool DiagramsOnly,
        bool IsMermaidFile,
        string SourceText,
        string? MermaidCode = null,
        int? DiagramNumber = null)
    {
        /// <summary>Title for the exported document (source file name without extension).</summary>
        public string Title => Path.GetFileNameWithoutExtension(SourcePath);

        /// <summary>A <see cref="BatchExportFormat.Pack"/> written as a folder (<see cref="OutputPath"/> is the pack folder).</summary>
        public bool PackAsFolder { get; init; }
    }

    /// <summary>Result of one output. <paramref name="Skipped"/> marks a file with nothing to export (no diagrams).</summary>
    public sealed record BatchExportItemResult(
        string SourcePath,
        string? OutputPath,
        bool Success,
        string? ErrorMessage,
        bool Skipped = false);

    /// <summary>
    /// Batch outcome. <paramref name="TotalFiles"/> counts source files; the other counts are per
    /// output item (a Markdown file exported as SVG yields one item per diagram).
    /// </summary>
    public sealed record BatchExportSummary(
        int TotalFiles,
        int SucceededCount,
        int FailedCount,
        IReadOnlyList<BatchExportItemResult> Items)
    {
        public int SkippedCount => Items.Count(i => i.Skipped);

        public bool HasFailures => FailedCount > 0;
    }

    /// <summary>Progress of a batch: <paramref name="Completed"/> of <paramref name="Total"/> outputs done.</summary>
    public sealed record BatchExportProgress(int Completed, int Total, string? CurrentFile);

    /// <summary>A discovered source file and its path relative to the export input.</summary>
    public sealed record BatchExportSource(string FullPath, string RelativePath);

    /// <summary>
    /// Hooks for the parts of export that need a browser engine. The GUI passes WebView2-backed
    /// implementations; headless CLI runs leave unsupported ones null, and those tasks fail with
    /// a clear message instead of the whole batch failing.
    /// </summary>
    public sealed class BatchExportRenderers
    {
        /// <summary>Mermaid source → SVG markup (the preview WebView's renderer).</summary>
        public Func<string, CancellationToken, Task<string>>? RenderMermaidSvgAsync { get; init; }

        /// <summary>SVG markup → PNG bytes (e.g. DiagramExportService.RasterizeSvgToPngAsync).</summary>
        public Func<string, CancellationToken, Task<byte[]>>? RasterizeSvgToPngAsync { get; init; }

        /// <summary>Writes the standalone HTML document as a PDF at the given path (WebView2 PrintToPdfAsync).</summary>
        public Func<string, string, CancellationToken, Task>? PrintHtmlToPdfAsync { get; init; }

        /// <summary>
        /// Contents of mermaid.min.js to inline into exported HTML (fully offline file). Null
        /// references the pinned CDN build instead.
        /// </summary>
        public string? MermaidScript { get; init; }

        /// <summary>
        /// Diagram theme for HTML, PDF and slide deck output (the preset's export variant). Null =
        /// the built-in default, i.e. exactly the v1.4 output.
        /// </summary>
        public MermaidThemeConfig? Theme { get; init; }
    }

    /// <summary>
    /// Exports a single document or every Markdown/Mermaid file of a workspace folder. Discovery,
    /// planning (output paths mirror the input folder structure and never escape the output
    /// folder), Mermaid block extraction and the standalone HTML document are pure; the actual
    /// writing goes through a pluggable exporter so the GUI (WebView2-assisted) and the headless
    /// CLI share one pipeline. Files are processed one at a time; a failure is recorded and the
    /// batch continues.
    /// </summary>
    public sealed class BatchExportService
    {
        public static IReadOnlyList<string> ExportableExtensions { get; } = new[] { ".md", ".markdown", ".mmd", ".mermaid" };

        public static IReadOnlyList<string> MermaidExtensions { get; } = new[] { ".mmd", ".mermaid" };

        /// <summary>Folder names never searched (VCS metadata, dependencies, build output).</summary>
        public static IReadOnlyList<string> ExcludedDirectoryNames { get; } = new[] { ".git", "node_modules", "bin", "obj" };

        public static string MermaidCdnUrl =>
            $"https://cdn.jsdelivr.net/npm/mermaid@{MermaidVersionResolver.BundledVersion}/dist/mermaid.min.js";

        /// <summary>Opening fence of a code block: up to 3 spaces, then ``` or ~~~ (3+), then the info string.</summary>
        private static readonly Regex FenceOpen = new(@"^(?<indent> {0,3})(?<fence>`{3,}|~{3,})\s*(?<info>.*)$", RegexOptions.Compiled);

        /// <summary>A Mermaid fence as Markdig renders it (HTML-escaped code block).</summary>
        internal static readonly Regex MermaidCodeBlockHtml = new(
            @"<pre><code class=""language-mermaid"">(?<code>[\s\S]*?)</code></pre>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        internal static readonly MarkdownPipeline MarkdownPipeline = CreateMarkdownPipeline();

        private readonly Func<BatchExportTask, CancellationToken, Task<BatchExportItemResult>> _exporter;

        /// <param name="exporter">Writes one output; null = <see cref="CreateDefaultExporter"/> with no browser hooks (HTML only).</param>
        public BatchExportService(Func<BatchExportTask, CancellationToken, Task<BatchExportItemResult>>? exporter = null)
        {
            _exporter = exporter ?? CreateDefaultExporter(new BatchExportRenderers());
        }

        #region Formats

        public static string GetExtension(BatchExportFormat format) => format switch
        {
            BatchExportFormat.Html => ".html",
            BatchExportFormat.Svg => ".svg",
            BatchExportFormat.Png => ".png",
            BatchExportFormat.Pdf => ".pdf",
            BatchExportFormat.Deck => ".html",
            BatchExportFormat.Pptx => ".pptx",
            BatchExportFormat.Pack => ".zip",
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        /// <summary>Slide decks are written as <c>{stem}.deck.html</c> so they never overwrite the HTML export.</summary>
        public const string DeckFileSuffix = ".deck.html";

        /// <summary>Portable Markdown packs are written as <c>{stem}.pack.zip</c>.</summary>
        public const string PackFileSuffix = ".pack.zip";

        /// <summary>Folder-layout Portable Markdown packs are written as a <c>{stem}.pack</c> folder.</summary>
        public const string PackFolderSuffix = ".pack";

        /// <summary>The error for <see cref="BatchExportFormat.Pack"/> with diagrams-only (a pack is always the whole document).</summary>
        public const string PackDiagramsOnlyError = "--diagrams-only can't be combined with --format pack";

        /// <summary>
        /// Output file ending for a format (<see cref="DeckFileSuffix"/> for decks,
        /// <see cref="PackFileSuffix"/> for packs, else the extension).
        /// </summary>
        public static string GetOutputSuffix(BatchExportFormat format) => GetOutputSuffix(format, packAsFolder: false);

        /// <summary>As <see cref="GetOutputSuffix(BatchExportFormat)"/>; <paramref name="packAsFolder"/> gives <see cref="PackFolderSuffix"/> for packs.</summary>
        public static string GetOutputSuffix(BatchExportFormat format, bool packAsFolder) => format switch
        {
            BatchExportFormat.Deck => DeckFileSuffix,
            BatchExportFormat.Pack => packAsFolder ? PackFolderSuffix : PackFileSuffix,
            _ => GetExtension(format)
        };

        /// <summary>
        /// Why a format / diagrams-only combination can't be planned, or null when it can
        /// (<see cref="PackDiagramsOnlyError"/>; PowerPoint is always diagram-based, so diagrams-only is redundant there).
        /// </summary>
        public static string? GetPlanningError(BatchExportFormat format, bool diagramsOnly) =>
            format == BatchExportFormat.Pack && diagramsOnly ? PackDiagramsOnlyError : null;

        /// <summary>SVG and PNG are images of a single diagram, never whole documents.</summary>
        public static bool IsDiagramFormat(BatchExportFormat format) => format is BatchExportFormat.Svg or BatchExportFormat.Png;

        /// <summary>The matching single-document <see cref="ExportFormat"/> (File &gt; Export).</summary>
        public static ExportFormat ToExportFormat(BatchExportFormat format) => format switch
        {
            BatchExportFormat.Html => ExportFormat.Html,
            BatchExportFormat.Svg => ExportFormat.Svg,
            BatchExportFormat.Png => ExportFormat.Png,
            BatchExportFormat.Pdf => ExportFormat.Pdf,
            BatchExportFormat.Deck => ExportFormat.Deck,
            BatchExportFormat.Pptx => ExportFormat.Pptx,
            BatchExportFormat.Pack => ExportFormat.Pack,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        /// <summary>Accepts html/htm, svg, png, pdf, deck/slides, pptx/powerpoint, pack/zip (case-insensitive, optional leading dot).</summary>
        public static bool TryParseFormat(string? value, out BatchExportFormat format)
        {
            format = BatchExportFormat.Html;
            var text = value?.Trim().TrimStart('.').ToLowerInvariant();
            switch (text)
            {
                case "html":
                case "htm":
                    format = BatchExportFormat.Html;
                    return true;
                case "svg":
                    format = BatchExportFormat.Svg;
                    return true;
                case "png":
                    format = BatchExportFormat.Png;
                    return true;
                case "pdf":
                    format = BatchExportFormat.Pdf;
                    return true;
                case "deck":
                case "slides":
                    format = BatchExportFormat.Deck;
                    return true;
                case "pptx":
                case "powerpoint":
                    format = BatchExportFormat.Pptx;
                    return true;
                case "pack":
                case "zip":
                    format = BatchExportFormat.Pack;
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsExportablePath(string? path) =>
            !string.IsNullOrEmpty(path) && ExportableExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        public static bool IsMermaidPath(string? path) =>
            !string.IsNullOrEmpty(path) && MermaidExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Discovery and planning (pure)

        /// <summary>
        /// Exportable files under <paramref name="inputPath"/> (recursively, skipping
        /// <see cref="ExcludedDirectoryNames"/>, symlinked folders and <paramref name="excludeDirectory"/>),
        /// or the file itself. Sorted by relative path. Unreadable folders are skipped.
        /// </summary>
        public static IReadOnlyList<BatchExportSource> DiscoverFiles(string inputPath, string? excludeDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(inputPath)) return Array.Empty<BatchExportSource>();

            var input = GitWorkspaceStatusService.TryNormalizePath(inputPath);
            if (input == null) return Array.Empty<BatchExportSource>();

            if (File.Exists(input))
            {
                return IsExportablePath(input)
                    ? new[] { new BatchExportSource(input, Path.GetFileName(input)) }
                    : Array.Empty<BatchExportSource>();
            }

            if (!Directory.Exists(input)) return Array.Empty<BatchExportSource>();

            var excluded = excludeDirectory == null ? null : GitWorkspaceStatusService.TryNormalizePath(excludeDirectory);
            var results = new List<BatchExportSource>();
            var pending = new Stack<string>();
            pending.Push(input);

            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(directory))
                    {
                        if (IsExportablePath(file))
                        {
                            results.Add(new BatchExportSource(file, Path.GetRelativePath(input, file)));
                        }
                    }

                    foreach (var child in Directory.EnumerateDirectories(directory))
                    {
                        var name = Path.GetFileName(child);
                        if (ExcludedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                        if (excluded != null && string.Equals(child, excluded, StringComparison.OrdinalIgnoreCase)) continue;
                        if (new DirectoryInfo(child).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        pending.Push(child);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    System.Diagnostics.Debug.WriteLine($"Batch export skipped {directory}: {ex.Message}");
                }
            }

            return results
                .OrderBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// The sources whose full path is in <paramref name="includeOnly"/> (normalized,
        /// case-insensitive), in their original order; all of them when it is null.
        /// </summary>
        public static IReadOnlyList<BatchExportSource> FilterSources(IReadOnlyList<BatchExportSource> sources, IReadOnlyCollection<string>? includeOnly)
        {
            if (sources == null) return Array.Empty<BatchExportSource>();
            if (includeOnly == null) return sources;

            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in includeOnly)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                var normalized = GitWorkspaceStatusService.TryNormalizePath(path);
                if (normalized != null) allowed.Add(normalized);
            }

            return sources
                .Where(s => allowed.Contains(GitWorkspaceStatusService.TryNormalizePath(s.FullPath) ?? s.FullPath))
                .ToList();
        }

        /// <summary>
        /// Fenced <c>```mermaid</c> / <c>~~~mermaid</c> blocks of a Markdown document, in order, with
        /// the 1-based line of the opening fence. Mermaid fences nested inside other code blocks
        /// (e.g. a <c>````markdown</c> example) are not diagrams and are ignored. An unclosed
        /// fence runs to the end of the document, as in CommonMark.
        /// </summary>
        public static IReadOnlyList<MermaidBlock> ExtractMermaidBlocks(string? markdown)
        {
            var blocks = new List<MermaidBlock>();
            if (string.IsNullOrEmpty(markdown)) return blocks;

            var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var open = FenceOpen.Match(lines[i]);
                if (!open.Success) continue;

                var fence = open.Groups["fence"].Value;
                var info = open.Groups["info"].Value.Trim();
                // Backtick fences can't have backticks in the info string
                if (fence[0] == '`' && info.Contains('`')) continue;

                var indent = open.Groups["indent"].Length;
                var language = info.Split(new[] { ' ', '\t', '{' }, 2)[0];
                var isMermaid = string.Equals(language, "mermaid", StringComparison.OrdinalIgnoreCase);

                var body = new List<string>();
                var end = i + 1;
                for (; end < lines.Length; end++)
                {
                    if (IsClosingFence(lines[end], fence)) break;
                    body.Add(RemoveIndent(lines[end], indent));
                }

                if (isMermaid)
                {
                    var code = string.Join("\n", body).Trim('\n');
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        blocks.Add(new MermaidBlock { Code = code, LineNumber = i + 1 });
                    }
                }

                i = end;
            }

            return blocks;
        }

        /// <summary>
        /// Default output folder: next to a single file, or a sibling <c>&lt;folder&gt;-export</c>
        /// folder for a workspace (inside it, as <c>export</c>, for a drive root).
        /// </summary>
        public static string GetDefaultOutputRoot(string inputPath)
        {
            var input = GitWorkspaceStatusService.TryNormalizePath(inputPath)
                ?? throw new ArgumentException("Invalid input path.", nameof(inputPath));

            if (File.Exists(input) || Path.HasExtension(input) && IsExportablePath(input))
            {
                return Path.GetDirectoryName(input) ?? input;
            }

            var parent = Path.GetDirectoryName(input);
            var name = Path.GetFileName(input);
            return string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name)
                ? Path.Combine(input, "export")
                : Path.Combine(parent, name + "-export");
        }

        /// <summary>
        /// Output file for <paramref name="relativePath"/> under <paramref name="outputRoot"/>, with
        /// the format's extension (<c>docs/a.md</c> → <c>docs/a.html</c>; diagram N of a Markdown
        /// file → <c>docs/a-diagram-N.svg</c>; a slide deck → <c>docs/a.deck.html</c>). Null when
        /// the result would land outside the output folder (rooted or <c>..</c> paths).
        /// <paramref name="packAsFolder"/> maps packs to a <c>{stem}.pack</c> folder.
        /// </summary>
        public static string? MapOutputPath(string relativePath, string outputRoot, BatchExportFormat format, int? diagramNumber = null, bool packAsFolder = false)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(outputRoot)) return null;

            var root = GitWorkspaceStatusService.TryNormalizePath(outputRoot);
            if (root == null) return null;

            var relative = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative)) return null;

            var directory = Path.GetDirectoryName(relative) ?? string.Empty;
            var fileName = Path.GetFileName(relative);
            if (fileName is "" or "." or "..") return null;
            var name = Path.GetFileNameWithoutExtension(relative);
            if (string.IsNullOrEmpty(name)) return null;
            if (diagramNumber is { } n) name += $"-diagram-{n}";

            var candidate = GitWorkspaceStatusService.TryNormalizePath(
                Path.Combine(root, directory, name + GetOutputSuffix(format, packAsFolder)));
            return candidate != null && IsUnder(candidate, root) ? candidate : null;
        }

        /// <summary>
        /// Outputs to produce for one source file. A file with nothing to export (no diagrams for
        /// a diagram format / <c>--diagrams-only</c> / PowerPoint) yields no tasks. <paramref name="singleOutputFile"/>
        /// overrides the output path when the input is one document exported whole. PowerPoint and
        /// packs are one task per document; PowerPoint implies diagrams-only, and a pack with
        /// diagrams-only throws <see cref="ArgumentException"/> (<see cref="PackDiagramsOnlyError"/>).
        /// </summary>
        public static IReadOnlyList<BatchExportTask> PlanTasks(
            BatchExportSource source,
            string sourceText,
            string outputRoot,
            BatchExportFormat format,
            bool diagramsOnly,
            string? singleOutputFile = null,
            bool packAsFolder = false)
        {
            var planningError = GetPlanningError(format, diagramsOnly);
            if (planningError != null) throw new ArgumentException(planningError, nameof(diagramsOnly));

            var tasks = new List<BatchExportTask>();
            var text = sourceText ?? string.Empty;
            var isMermaidFile = IsMermaidPath(source.FullPath);
            packAsFolder = packAsFolder && format == BatchExportFormat.Pack;
            if (format == BatchExportFormat.Pptx) diagramsOnly = true;

            string? Map(int? diagramNumber) => MapOutputPath(source.RelativePath, outputRoot, format, diagramNumber, packAsFolder);

            if (isMermaidFile)
            {
                if (string.IsNullOrWhiteSpace(text)) return tasks;
                var output = singleOutputFile ?? Map(null);
                if (output != null)
                {
                    tasks.Add(new BatchExportTask(source.FullPath, source.RelativePath, output, format, diagramsOnly,
                        IsMermaidFile: true, text, MermaidCode: text) { PackAsFolder = packAsFolder });
                }
                return tasks;
            }

            if (IsDiagramFormat(format))
            {
                var blocks = ExtractMermaidBlocks(text);
                for (var i = 0; i < blocks.Count; i++)
                {
                    var output = Map(i + 1);
                    if (output == null) continue;
                    tasks.Add(new BatchExportTask(source.FullPath, source.RelativePath, output, format, diagramsOnly,
                        IsMermaidFile: false, text, MermaidCode: blocks[i].Code, DiagramNumber: i + 1));
                }
                return tasks;
            }

            var documentText = text;
            if (format == BatchExportFormat.Pptx)
            {
                // The deck is planned from the whole document (PptxDeckPlanner: one slide per diagram)
                if (ExtractMermaidBlocks(text).Count == 0) return tasks;
            }
            else if (format == BatchExportFormat.Pack)
            {
                // The whole document, with its diagrams turned into images
                if (string.IsNullOrWhiteSpace(text)) return tasks;
            }
            else if (diagramsOnly && format == BatchExportFormat.Deck)
            {
                // The deck keeps the whole document: SlideSplitter forces Diagrams mode (each diagram with its heading)
                if (ExtractMermaidBlocks(text).Count == 0) return tasks;
            }
            else if (diagramsOnly)
            {
                var blocks = ExtractMermaidBlocks(text);
                if (blocks.Count == 0) return tasks;
                documentText = string.Join("\n\n", blocks.Select(b => SnippetLibraryService.FormatForInsertion(
                    new MermaidSnippet(string.Empty, string.Empty, string.Empty, string.Empty, b.Code, false), isMarkdownDocument: true).TrimEnd('\n')));
            }

            var documentOutput = singleOutputFile ?? Map(null);
            if (documentOutput != null)
            {
                tasks.Add(new BatchExportTask(source.FullPath, source.RelativePath, documentOutput, format, diagramsOnly,
                    IsMermaidFile: false, documentText) { PackAsFolder = packAsFolder });
            }
            return tasks;
        }

        #endregion

        #region Batch run

        /// <summary>
        /// Exports every file of <paramref name="request"/>. Reports progress after planning
        /// (0 of N) and after each output. Never throws for per-file problems (unreadable file,
        /// exporter error); cancellation stops the batch with <see cref="OperationCanceledException"/>.
        /// </summary>
        public async Task<BatchExportSummary> ExportAsync(
            BatchExportRequest request,
            IProgress<BatchExportProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var planningError = GetPlanningError(request.Format, request.DiagramsOnly);
            if (planningError != null) throw new ArgumentException(planningError, nameof(request));

            var outputRoot = ResolveOutputRoot(request, out var singleOutputFile);
            var sources = FilterSources(DiscoverFiles(request.InputPath, excludeDirectory: outputRoot), request.IncludeOnly);
            var items = new List<BatchExportItemResult>();
            var tasks = new List<BatchExportTask>();
            var usedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var source in sources)
            {
                ct.ThrowIfCancellationRequested();

                string text;
                try
                {
                    text = await File.ReadAllTextAsync(source.FullPath, Encoding.UTF8, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    items.Add(new BatchExportItemResult(source.FullPath, null, false, $"Could not read file: {ex.Message}"));
                    continue;
                }

                var planned = PlanTasks(source, text, outputRoot, request.Format, request.DiagramsOnly,
                    sources.Count == 1 ? singleOutputFile : null, request.PackAsFolder);
                if (planned.Count == 0)
                {
                    items.Add(new BatchExportItemResult(source.FullPath, null, true,
                        string.IsNullOrWhiteSpace(text) ? "Skipped: the file is empty." : "Skipped: no Mermaid diagrams found.",
                        Skipped: true));
                    continue;
                }

                foreach (var task in planned)
                {
                    // a.md and a.mmd in one folder would both become a.html: keep the source extension for the second
                    var output = task.OutputPath;
                    if (!usedOutputs.Add(output))
                    {
                        var directory = Path.GetDirectoryName(output) ?? outputRoot;
                        output = Path.Combine(directory,
                            Path.GetFileName(task.SourcePath) + (task.DiagramNumber is { } n ? $"-diagram-{n}" : string.Empty) + GetOutputSuffix(task.Format, task.PackAsFolder));
                        usedOutputs.Add(output);
                    }
                    tasks.Add(task with { OutputPath = output });
                }
            }

            var total = tasks.Count;
            var completed = 0;
            progress?.Report(new BatchExportProgress(0, total, null));

            foreach (var task in tasks)
            {
                ct.ThrowIfCancellationRequested();

                BatchExportItemResult result;
                try
                {
                    result = await _exporter(task, ct).ConfigureAwait(false)
                        ?? new BatchExportItemResult(task.SourcePath, task.OutputPath, false, "The exporter returned no result.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result = new BatchExportItemResult(task.SourcePath, task.OutputPath, false, ex.Message);
                }

                items.Add(result);
                completed++;
                progress?.Report(new BatchExportProgress(completed, total, task.SourcePath));
            }

            var succeeded = items.Count(i => i.Success && !i.Skipped);
            var failed = items.Count(i => !i.Success);
            return new BatchExportSummary(sources.Count, succeeded, failed, items);
        }

        /// <summary>
        /// Output folder for a request. A single document exported whole to a path ending in the
        /// format's extension writes exactly that file (<paramref name="singleOutputFile"/>); for a
        /// folder-layout pack, a path ending in <see cref="PackFolderSuffix"/> is the pack folder itself.
        /// </summary>
        public static string ResolveOutputRoot(BatchExportRequest request, out string? singleOutputFile)
        {
            singleOutputFile = null;
            if (string.IsNullOrWhiteSpace(request.OutputPath)) return GetDefaultOutputRoot(request.InputPath);

            var output = GitWorkspaceStatusService.TryNormalizePath(request.OutputPath)
                ?? throw new ArgumentException("Invalid output path.", nameof(request));

            var isSingleDocument = File.Exists(request.InputPath)
                && (!IsDiagramFormat(request.Format) || IsMermaidPath(request.InputPath));
            if (isSingleDocument && request.Format == BatchExportFormat.Pack && request.PackAsFolder)
            {
                if (output.EndsWith(PackFolderSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    singleOutputFile = output;
                    return Path.GetDirectoryName(output) ?? output;
                }
                return output;
            }

            if (isSingleDocument
                && !Directory.Exists(output)
                && string.Equals(Path.GetExtension(output), GetExtension(request.Format), StringComparison.OrdinalIgnoreCase))
            {
                singleOutputFile = output;
                return Path.GetDirectoryName(output) ?? output;
            }

            return output;
        }

        #endregion

        #region Default exporter

        /// <summary>
        /// The standard exporter: HTML is built here (headless-capable); SVG, PNG, PDF, PowerPoint
        /// and packs use the browser hooks in <paramref name="renderers"/> and fail with an
        /// explanatory message when a hook is missing. Creates output folders as needed.
        /// </summary>
        public static Func<BatchExportTask, CancellationToken, Task<BatchExportItemResult>> CreateDefaultExporter(BatchExportRenderers renderers)
        {
            if (renderers == null) throw new ArgumentNullException(nameof(renderers));

            return async (task, ct) =>
            {
                var directory = Path.GetDirectoryName(task.OutputPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                switch (task.Format)
                {
                    case BatchExportFormat.Html:
                    {
                        var html = BuildStandaloneHtml(task, renderers.MermaidScript, renderers.Theme);
                        await File.WriteAllTextAsync(task.OutputPath, html, new UTF8Encoding(false), ct).ConfigureAwait(false);
                        return Succeeded(task);
                    }

                    case BatchExportFormat.Svg:
                    {
                        if (renderers.RenderMermaidSvgAsync == null) return Failed(task, "SVG export needs the diagram renderer (WebView2), which isn't available here.");
                        var svg = await renderers.RenderMermaidSvgAsync(task.MermaidCode ?? task.SourceText, ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(svg)) return Failed(task, "The diagram could not be rendered.");
                        await File.WriteAllTextAsync(task.OutputPath, svg, new UTF8Encoding(false), ct).ConfigureAwait(false);
                        return Succeeded(task);
                    }

                    case BatchExportFormat.Png:
                    {
                        if (renderers.RenderMermaidSvgAsync == null || renderers.RasterizeSvgToPngAsync == null)
                        {
                            return Failed(task, "PNG export needs the diagram renderer (WebView2), which isn't available here.");
                        }
                        var svg = await renderers.RenderMermaidSvgAsync(task.MermaidCode ?? task.SourceText, ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(svg)) return Failed(task, "The diagram could not be rendered.");
                        var png = await renderers.RasterizeSvgToPngAsync(svg, ct).ConfigureAwait(false);
                        if (png == null || png.Length == 0) return Failed(task, "The diagram could not be converted to PNG.");
                        await File.WriteAllBytesAsync(task.OutputPath, png, ct).ConfigureAwait(false);
                        return Succeeded(task);
                    }

                    case BatchExportFormat.Pdf:
                    {
                        if (renderers.PrintHtmlToPdfAsync == null) return Failed(task, "PDF export needs the document renderer (WebView2), which isn't available here.");
                        await renderers.PrintHtmlToPdfAsync(BuildStandaloneHtml(task, renderers.MermaidScript, renderers.Theme), task.OutputPath, ct).ConfigureAwait(false);
                        return File.Exists(task.OutputPath) ? Succeeded(task) : Failed(task, "The PDF was not written.");
                    }

                    case BatchExportFormat.Deck:
                    {
                        var html = BuildSlideDeckHtml(task, renderers);
                        if (html == null) return Failed(task, "There is nothing to present in this file.");
                        await File.WriteAllTextAsync(task.OutputPath, html, new UTF8Encoding(false), ct).ConfigureAwait(false);
                        return Succeeded(task);
                    }

                    case BatchExportFormat.Pptx:
                        return await ExportPptxAsync(task, renderers, ct).ConfigureAwait(false);

                    case BatchExportFormat.Pack:
                        return await ExportPackAsync(task, renderers, ct).ConfigureAwait(false);

                    default:
                        return Failed(task, $"Unsupported format {task.Format}.");
                }
            };
        }

        public const string PptxRendererMissingMessage = "PowerPoint export needs the diagram renderer (WebView2), which isn't available here.";

        public const string PackRendererMissingMessage = "Markdown pack export needs the diagram renderer (WebView2), which isn't available here.";

        /// <summary>One slide per diagram (<see cref="PptxDeckPlanner"/>), PNGs on the slides, written atomically.</summary>
        private static async Task<BatchExportItemResult> ExportPptxAsync(BatchExportTask task, BatchExportRenderers renderers, CancellationToken ct)
        {
            var plan = task.IsMermaidFile
                ? PptxDeckPlanner.Plan(task.MermaidCode ?? task.SourceText, ContentType.Mermaid, task.Title)
                : PptxDeckPlanner.Plan(task.SourceText, ContentType.Markdown, task.Title);
            if (plan.IsEmpty) return Failed(task, "There are no diagrams to put on slides.");
            if (renderers.RenderMermaidSvgAsync == null || renderers.RasterizeSvgToPngAsync == null)
            {
                return Failed(task, PptxRendererMissingMessage);
            }

            var pngs = new Dictionary<int, byte[]>();
            foreach (var slide in plan.Slides)
            {
                var png = await TryRenderPngAsync(slide.MermaidCode, renderers, ct).ConfigureAwait(false);
                if (png != null) pngs[slide.Index] = png;
            }
            if (pngs.Count == 0) return Failed(task, "The diagrams could not be rendered.");

            var bytes = PptxDeckBuilderService.Build(PptxDeckPlanner.ToDeckContent(plan, pngs));
            await WriteFileAtomicallyAsync(task.OutputPath, bytes, ct).ConfigureAwait(false);

            var failed = plan.Slides.Count - pngs.Count;
            return failed == 0
                ? Succeeded(task)
                : new BatchExportItemResult(task.SourcePath, task.OutputPath, true, $"{failed} diagram(s) could not be rendered and show a placeholder.");
        }

        /// <summary>The document with diagrams as PNGs plus local images, as a .pack.zip or a .pack folder.</summary>
        private static async Task<BatchExportItemResult> ExportPackAsync(BatchExportTask task, BatchExportRenderers renderers, CancellationToken ct)
        {
            var documentFileName = Path.GetFileName(task.SourcePath);
            var text = task.IsMermaidFile ? task.MermaidCode ?? task.SourceText : task.SourceText;
            var plan = PortableMarkdownPackService.Plan(text, documentFileName, Path.GetDirectoryName(task.SourcePath));

            var rendered = new Dictionary<int, byte[]>();
            if (plan.Diagrams.Count > 0)
            {
                if (renderers.RenderMermaidSvgAsync == null || renderers.RasterizeSvgToPngAsync == null)
                {
                    return Failed(task, PackRendererMissingMessage);
                }
                foreach (var diagram in plan.Diagrams)
                {
                    var png = await TryRenderPngAsync(diagram.MermaidCode, renderers, ct).ConfigureAwait(false);
                    if (png != null) rendered[diagram.Index] = png;
                }
                if (rendered.Count == 0) return Failed(task, "The diagrams could not be rendered.");
            }

            var content = PortableMarkdownPackService.Assemble(text, plan, rendered);
            var result = await PortableMarkdownPackService.WriteAsync(content, task.OutputPath,
                task.PackAsFolder ? PortablePackLayout.Folder : PortablePackLayout.Zip, ct).ConfigureAwait(false);
            if (!result.Success) return Failed(task, result.ErrorMessage ?? "The pack was not written.");

            return result.Warnings.Count == 0
                ? Succeeded(task)
                : new BatchExportItemResult(task.SourcePath, task.OutputPath, true, string.Join("; ", result.Warnings));
        }

        /// <summary>SVG → PNG for one diagram; null when it can't be rendered (cancellation still propagates).</summary>
        private static async Task<byte[]?> TryRenderPngAsync(string code, BatchExportRenderers renderers, CancellationToken ct)
        {
            try
            {
                var svg = await renderers.RenderMermaidSvgAsync!(code, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(svg)) return null;
                var png = await renderers.RasterizeSvgToPngAsync!(svg, ct).ConfigureAwait(false);
                return png is { Length: > 0 } ? png : null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Batch export could not render a diagram: {ex.Message}");
                return null;
            }
        }

        /// <summary>Writes <paramref name="bytes"/> to a temp file next to <paramref name="path"/>, then moves it into place.</summary>
        private static async Task WriteFileAtomicallyAsync(string path, byte[] bytes, CancellationToken ct)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
                }
            }
        }

        /// <summary>Standalone HTML for a task (see <see cref="BuildStandaloneHtml(string?, string?, bool, string?, MermaidThemeConfig?)"/>).</summary>
        public static string BuildStandaloneHtml(BatchExportTask task, string? mermaidScript = null, MermaidThemeConfig? theme = null) =>
            BuildStandaloneHtml(task.Title, task.IsMermaidFile ? task.MermaidCode ?? task.SourceText : task.SourceText, task.IsMermaidFile, mermaidScript, theme);

        /// <summary>
        /// The offline slide deck for a task: the document split into slides (Diagrams mode with
        /// <c>--diagrams-only</c>), diagrams rendered on load by the inlined Mermaid script, styled
        /// with <see cref="BatchExportRenderers.Theme"/>. Null when the file yields no slides.
        /// </summary>
        public static string? BuildSlideDeckHtml(BatchExportTask task, BatchExportRenderers renderers)
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            if (renderers == null) throw new ArgumentNullException(nameof(renderers));

            var deck = task.IsMermaidFile
                ? SlideSplitter.Split(task.MermaidCode ?? task.SourceText, ContentType.Mermaid)
                : SlideSplitter.Split(task.SourceText, ContentType.Markdown, task.DiagramsOnly);
            if (deck.IsEmpty) return null;

            return SlideDeckHtmlBuilder.Build(deck, new SlideDeckOptions
            {
                Title = string.IsNullOrWhiteSpace(deck.Title) ? task.Title : deck.Title,
                Theme = renderers.Theme ?? MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset),
                MermaidScript = renderers.MermaidScript,
                LoadLocalImage = TryReadLocalImage
            });
        }

        private static byte[]? TryReadLocalImage(string path)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// A self-contained HTML page that renders without the app: Markdown converted with Markdig
        /// (raw HTML in the Markdown is escaped), Mermaid fences turned into <c>&lt;pre class="mermaid"&gt;</c>
        /// rendered on load by Mermaid (inlined from <paramref name="mermaidScript"/>, else the
        /// pinned CDN build), light theme, strict Mermaid security level. A non-default
        /// <paramref name="theme"/> (a Theme Studio preset's export variant) sets Mermaid's theme
        /// variables and look and gives diagrams the preset background; null or the built-in default
        /// produces exactly the v1.4 output.
        /// </summary>
        public static string BuildStandaloneHtml(string? title, string? content, bool isMermaidFile, string? mermaidScript = null, MermaidThemeConfig? theme = null)
        {
            var customTheme = theme != null && !theme.IsDefaultTheme ? theme : null;
            var text = content ?? string.Empty;
            string body;
            if (isMermaidFile)
            {
                body = "<pre class=\"mermaid\">" + WebUtility.HtmlEncode(text.Trim('\r', '\n')) + "</pre>";
            }
            else
            {
                var html = Markdown.ToHtml(text, MarkdownPipeline);
                body = MermaidCodeBlockHtml.Replace(html, m => "<pre class=\"mermaid\">" + m.Groups["code"].Value.TrimEnd('\n') + "</pre>");
            }
            var hasDiagrams = body.Contains("<pre class=\"mermaid\">", StringComparison.Ordinal);

            var builder = new StringBuilder();
            builder.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n");
            builder.Append("<meta charset=\"utf-8\">\n");
            builder.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            builder.Append("<meta name=\"generator\" content=\"Mermaid Diagram App\">\n");
            builder.Append("<title>").Append(WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(title) ? "Document" : title)).Append("</title>\n");
            builder.Append("<style>\n").Append(StandaloneCss).Append('\n').Append(DocumentExportService.StandaloneBaseCss).Append("\n</style>\n");
            if (customTheme != null && ThemeColor.TryParse(customTheme.Background, out var diagramBackground))
            {
                builder.Append("<style>\npre.mermaid { background: ").Append(diagramBackground.Hex)
                    .Append("; border-radius: 6px; padding: 12px; }\n</style>\n");
            }
            builder.Append("</head>\n<body class=\"light-theme\">\n");
            builder.Append("<div id=\"content-container\" class=\"").Append(isMermaidFile ? "mermaid-mode" : "markdown-mode").Append("\">\n");
            builder.Append(body);
            builder.Append("\n</div>\n");

            if (hasDiagrams)
            {
                if (!string.IsNullOrEmpty(mermaidScript))
                {
                    builder.Append("<script>\n")
                        .Append(mermaidScript.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase))
                        .Append("\n</script>\n");
                }
                else
                {
                    builder.Append("<script src=\"").Append(MermaidCdnUrl).Append("\"></script>\n");
                }
                if (customTheme == null)
                {
                    builder.Append("<script>mermaid.initialize({ startOnLoad: true, theme: 'default', securityLevel: 'strict' });</script>\n");
                }
                else
                {
                    builder.Append("<script>mermaid.initialize(")
                        .Append(MermaidThemeConfigBuilder.ToMermaidInitializeJson(customTheme, startOnLoad: true))
                        .Append(");</script>\n");
                }
            }

            builder.Append("</body>\n</html>\n");
            return builder.ToString();
        }

        private const string StandaloneCss = @"body { background: #ffffff; color: #24292f; font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Helvetica, Arial, sans-serif; line-height: 1.6; }
#content-container.markdown-mode { max-width: 900px; margin: 0 auto; }
#content-container.mermaid-mode { display: flex; justify-content: center; }
a { color: #0969da; }
pre, code { font-family: Consolas, Monaco, 'Courier New', monospace; font-size: 14px; }
pre { background: #f6f8fa; padding: 12px; border-radius: 6px; overflow: auto; }
pre.mermaid { background: transparent; text-align: center; }
table { border-collapse: collapse; } th, td { border: 1px solid #d0d7de; padding: 6px 12px; }
blockquote { margin: 0; padding: 0 1em; color: #57606a; border-left: 4px solid #d0d7de; }
img { max-width: 100%; }";

        /// <summary>
        /// Advanced extensions with raw HTML escaped (exported pages can't carry scripts from the
        /// source), minus Markdig's diagrams extension: it writes Mermaid code into the page
        /// unescaped, so Mermaid fences stay escaped code blocks and are converted afterwards.
        /// </summary>
        private static MarkdownPipeline CreateMarkdownPipeline()
        {
            var builder = new MarkdownPipelineBuilder()
                .UseAdvancedExtensions()
                .DisableHtml();
            builder.Extensions.RemoveAll(extension => extension is Markdig.Extensions.Diagrams.DiagramExtension);
            return builder.Build();
        }

        private static BatchExportItemResult Succeeded(BatchExportTask task) =>
            new(task.SourcePath, task.OutputPath, true, null);

        private static BatchExportItemResult Failed(BatchExportTask task, string message) =>
            new(task.SourcePath, task.OutputPath, false, message);

        #endregion

        private static bool IsClosingFence(string line, string openFence)
        {
            var trimmed = line.TrimStart(' ');
            if (line.Length - trimmed.Length > 3) return false;
            trimmed = trimmed.TrimEnd();
            return trimmed.Length >= openFence.Length && trimmed.All(c => c == openFence[0]);
        }

        private static string RemoveIndent(string line, int indent)
        {
            var remove = 0;
            while (remove < indent && remove < line.Length && line[remove] == ' ') remove++;
            return line.Substring(remove);
        }

        private static bool IsUnder(string path, string root)
        {
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
    }
}
