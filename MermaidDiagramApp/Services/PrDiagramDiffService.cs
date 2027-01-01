using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>What <see cref="PrDiagramDiffService.RunAsync"/> compares. <paramref name="Path"/> is a full path (file or folder).</summary>
    public sealed record PrDiffRequest(PrDiffMode Mode, string Path, string? BaseRef, string? HeadRef, string? SourceDir,
        CodebaseDiagramMode GeneratorMode, int? DiagramNumber);

    public enum PrFileStatus { Added, Modified, Deleted, Renamed }

    /// <summary>
    /// One changed diagram. <paramref name="Index"/> is 0-based within the file; <paramref name="Line"/>
    /// is the 1-based line of the diagram (its fence in Markdown) in the after version (before, when deleted).
    /// </summary>
    public sealed record PrDiagramChange(int Index, string Title, string DiagramType, DiagramDiffResult Diff, string? BeforeCode, string? AfterCode, int Line);

    /// <summary>A changed file with at least one changed diagram. <paramref name="Path"/> is repository-relative with '/'.</summary>
    public sealed record PrFileChange(string Path, string? OldPath, PrFileStatus Status, IReadOnlyList<PrDiagramChange> Diagrams, int UnchangedDiagramCount);

    public enum DriftStatus { Clean, Drift, Error }

    /// <summary>
    /// One drift check. <paramref name="File"/> is repository-relative with '/'; <paramref name="DiagramIndex"/>
    /// is 0-based. <paramref name="Diff"/> is the label-keyed graph diff (committed → generated);
    /// <paramref name="CanonicalTextDiff"/> the canonical text diff. <paramref name="Message"/> explains drift or errors.
    /// </summary>
    public sealed record DriftCheckResult(string File, int Line, int DiagramIndex, string Source, CodebaseDiagramMode Mode, DriftStatus Status,
        DiagramDiffResult? Diff, DiffResult? CanonicalTextDiff, string? Message);

    /// <summary>
    /// Result of a PR diff (Mode A) or drift check (Mode B). Execution errors (git missing, bad
    /// ref, unreadable path, …) are in <see cref="Errors"/> and counted in <see cref="PrDiffTotals.ErrorCount"/>.
    /// </summary>
    public sealed record PrDiffReport(PrDiffMode Mode, string RepositoryRoot, string? BaseRef, string? BaseHash, string? HeadRef, string? HeadHash,
        IReadOnlyList<PrFileChange> Files, IReadOnlyList<DriftCheckResult> DriftChecks, PrDiffTotals Totals,
        IReadOnlyList<string> Warnings, bool Truncated, DateTimeOffset GeneratedAt)
    {
        /// <summary>Execution errors (each makes the exit code 1).</summary>
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

        /// <summary>Informational notes (e.g. a generated diagram without a drift marker). Never affect the exit code.</summary>
        public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

        /// <summary>Mode A: supported files that changed without any diagram change (not listed in <see cref="Files"/>).</summary>
        public int FilesWithoutDiagramChanges { get; init; }

        /// <summary>Mode A: true when the head is the working tree (no <c>--head</c>).</summary>
        public bool HeadIsWorkingTree => Mode == PrDiffMode.RefDiff && HeadRef == null;
    }

    public sealed record PrDiffTotals(int FilesChanged, int DiagramsChanged, int AddedNodes, int RemovedNodes, int ModifiedNodes,
        int AddedEdges, int RemovedEdges, int ModifiedEdges, int DriftCount, int ErrorCount);

    /// <summary>
    /// <c>--diff-pr</c> engine (v1.7).
    /// <para><b>Mode A</b> (PR diff): resolves <c>--base</c>/<c>--head</c> to hashes with
    /// <c>git rev-parse --verify --quiet {ref}^{commit}</c> (refs pass <see cref="GitRefValidator.IsSafeRefName"/>
    /// first), lists changed Markdown/Mermaid files with <c>git diff --name-status -z -M</c> (plus untracked
    /// files when the head is the working tree), reads both versions (<c>git show hash:path</c> or the
    /// disk, inside the repository only, ≤ 5 MB) and compares their diagrams pairwise.</para>
    /// <para><b>Mode B</b> (drift): compares committed generated diagrams (drift markers, or one file with
    /// <c>--source-dir</c>) with fresh <see cref="CodebaseMermaidGeneratorService"/> output, using a
    /// canonical form that ignores comments, whitespace and the generator's ordinal ids.</para>
    /// Every git path follows <c>"--"</c>, pathspecs use <c>--literal-pathspecs</c>, output uses
    /// <c>-c core.quotePath=false</c> and <c>-z</c>. Never throws: failures become report errors.
    /// </summary>
    public sealed class PrDiagramDiffService
    {
        public const int MaxChangedFiles = 500;
        public const int MaxFileBytes = GitDiagramHistoryService.MaxFileBytes;

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private readonly IGitCommandRunner _git;
        private readonly CodebaseMermaidGeneratorService _generator;
        private readonly Func<string, string?> _readFile;
        private readonly TimeProvider _clock;

        public PrDiagramDiffService(IGitCommandRunner git, CodebaseMermaidGeneratorService generator, Func<string, string?>? readFile = null, TimeProvider? clock = null)
        {
            _git = git ?? throw new ArgumentNullException(nameof(git));
            _generator = generator ?? throw new ArgumentNullException(nameof(generator));
            _readFile = readFile ?? ReadFileCapped;
            _clock = clock ?? TimeProvider.System;
        }

        #region Run

        private sealed class RunState
        {
            public string Root = string.Empty;
            public string? BaseHash;
            public string? HeadHash;
            public bool Truncated;
            public int FilesWithoutDiagramChanges;
            public readonly List<PrFileChange> Files = new();
            public readonly List<DriftCheckResult> Drift = new();
            public readonly List<string> Errors = new();
            public readonly List<string> Warnings = new();
            public readonly List<string> Notes = new();
        }

        public async Task<PrDiffReport> RunAsync(PrDiffRequest request, IProgress<string>? progress = null, CancellationToken ct = default)
        {
            var state = new RunState();
            if (request == null)
            {
                state.Errors.Add("No PR diff request.");
                return BuildReport(PrDiffMode.RefDiff, null, null, state);
            }

            try
            {
                if (request.Mode == PrDiffMode.RefDiff) await RunRefDiffAsync(request, state, progress, ct).ConfigureAwait(false);
                else await RunDriftAsync(request, state, progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                state.Errors.Add("The PR diff was cancelled.");
            }
            catch (Exception ex)
            {
                state.Errors.Add("The PR diff failed: " + Logging.LogSanitizer.Sanitize(ex.Message));
            }

            return BuildReport(request.Mode, request.BaseRef, request.HeadRef, state);
        }

        private PrDiffReport BuildReport(PrDiffMode mode, string? baseRef, string? headRef, RunState state)
        {
            PrDiffTotals totals;
            if (mode == PrDiffMode.RefDiff)
            {
                var diagrams = state.Files.SelectMany(f => f.Diagrams).Select(d => d.Diff.Summary).ToList();
                totals = new PrDiffTotals(state.Files.Count, diagrams.Count,
                    diagrams.Sum(s => s.AddedNodes), diagrams.Sum(s => s.RemovedNodes), diagrams.Sum(s => s.ModifiedNodes),
                    diagrams.Sum(s => s.AddedEdges), diagrams.Sum(s => s.RemovedEdges), diagrams.Sum(s => s.ModifiedEdges),
                    0, state.Errors.Count);
            }
            else
            {
                var drifted = state.Drift.Where(d => d.Status == DriftStatus.Drift).ToList();
                var summaries = drifted.Where(d => d.Diff != null).Select(d => d.Diff!.Summary).ToList();
                totals = new PrDiffTotals(drifted.Select(d => d.File).Distinct(StringComparer.Ordinal).Count(), drifted.Count,
                    summaries.Sum(s => s.AddedNodes), summaries.Sum(s => s.RemovedNodes), summaries.Sum(s => s.ModifiedNodes),
                    summaries.Sum(s => s.AddedEdges), summaries.Sum(s => s.RemovedEdges), summaries.Sum(s => s.ModifiedEdges),
                    drifted.Count, state.Errors.Count + state.Drift.Count(d => d.Status == DriftStatus.Error));
            }

            return new PrDiffReport(mode, state.Root, baseRef, state.BaseHash, headRef, state.HeadHash,
                state.Files.ToArray(), state.Drift.ToArray(), totals, state.Warnings.ToArray(), state.Truncated, _clock.GetUtcNow())
            {
                Errors = state.Errors.ToArray(),
                Notes = state.Notes.ToArray(),
                FilesWithoutDiagramChanges = state.FilesWithoutDiagramChanges
            };
        }

        /// <summary>
        /// 1 when the report has any error; 2 for drift (Mode B) or, with <paramref name="failOnDrift"/>,
        /// any changed diagram (Mode A); else 0. An error outranks drift.
        /// </summary>
        public static int GetExitCode(PrDiffReport report, bool failOnDrift)
        {
            if (report == null) return PrDiffExitCodes.Error;
            if (report.Totals.ErrorCount > 0 || report.Errors.Count > 0) return PrDiffExitCodes.Error;
            if (report.Mode == PrDiffMode.DriftCheck) return report.Totals.DriftCount > 0 ? PrDiffExitCodes.Drift : PrDiffExitCodes.Clean;
            return failOnDrift && report.Totals.DiagramsChanged > 0 ? PrDiffExitCodes.Drift : PrDiffExitCodes.Clean;
        }

        #endregion

        #region Mode A

        private async Task RunRefDiffAsync(PrDiffRequest request, RunState state, IProgress<string>? progress, CancellationToken ct)
        {
            if (!GitRefValidator.IsSafeRefName(request.BaseRef))
            {
                state.Errors.Add($"'{request.BaseRef}' is not a valid git ref for --base.");
                return;
            }
            if (request.HeadRef != null && !GitRefValidator.IsSafeRefName(request.HeadRef))
            {
                state.Errors.Add($"'{request.HeadRef}' is not a valid git ref for --head.");
                return;
            }

            var target = Normalize(request.Path);
            if (target == null)
            {
                state.Errors.Add($"'{request.Path}' is not a valid path.");
                return;
            }

            var isFile = IsFilePath(target);
            var folder = isFile ? Path.GetDirectoryName(target) ?? target : target;
            var root = await GetRepositoryRootAsync(folder, ct).ConfigureAwait(false);
            if (root == null)
            {
                state.Errors.Add($"'{folder}' is not inside a git repository, or git is not installed.");
                return;
            }
            state.Root = root;

            var pathspec = GetPathspec(target, root);
            if (pathspec == null)
            {
                state.Errors.Add($"'{request.Path}' is outside the repository {root}.");
                return;
            }

            progress?.Report($"Resolving {request.BaseRef}…");
            state.BaseHash = await ResolveRefAsync(root, request.BaseRef!, ct).ConfigureAwait(false);
            if (state.BaseHash == null)
            {
                state.Errors.Add($"Couldn't resolve --base '{request.BaseRef}' to a commit.");
                return;
            }
            if (request.HeadRef != null)
            {
                state.HeadHash = await ResolveRefAsync(root, request.HeadRef, ct).ConfigureAwait(false);
                if (state.HeadHash == null)
                {
                    state.Errors.Add($"Couldn't resolve --head '{request.HeadRef}' to a commit.");
                    return;
                }
            }

            var diffArgs = new List<string> { "--literal-pathspecs", "-c", "core.quotePath=false", "diff", "--name-status", "-z", "-M", "--no-color", state.BaseHash };
            if (state.HeadHash != null) diffArgs.Add(state.HeadHash);
            diffArgs.Add("--");
            diffArgs.Add(pathspec);
            var diff = await _git.RunAsync(root, ct, diffArgs.ToArray()).ConfigureAwait(false);
            if (diff is not { ExitCode: 0 })
            {
                state.Errors.Add("git diff failed; check that the refs exist in this repository.");
                return;
            }

            var entries = ParseNameStatus(diff.Value.Output).ToList();
            if (state.HeadHash == null)
            {
                var untracked = await _git.RunAsync(root, ct,
                    "--literal-pathspecs", "-c", "core.quotePath=false", "ls-files", "--others", "--exclude-standard", "-z", "--", pathspec).ConfigureAwait(false);
                if (untracked is { ExitCode: 0 })
                {
                    var known = new HashSet<string>(entries.Select(e => e.Path), StringComparer.Ordinal);
                    foreach (var path in SplitNul(untracked.Value.Output))
                    {
                        if (known.Add(path)) entries.Add((PrFileStatus.Added, path, null));
                    }
                }
                else
                {
                    state.Warnings.Add("Couldn't list untracked files; only tracked changes are compared.");
                }
            }

            var candidates = entries
                .Where(e => IsUnderPathspec(e.Path, pathspec) || (e.OldPath != null && IsUnderPathspec(e.OldPath, pathspec)))
                .Where(e => CliPrDiffOptionsParser.IsSupportedFile(e.Path) || (e.OldPath != null && CliPrDiffOptionsParser.IsSupportedFile(e.OldPath)))
                .OrderBy(e => e.Path, StringComparer.Ordinal)
                .ToList();
            if (candidates.Count > MaxChangedFiles)
            {
                state.Truncated = true;
                state.Warnings.Add($"{candidates.Count} changed diagram files; only the first {MaxChangedFiles} were compared.");
                candidates = candidates.Take(MaxChangedFiles).ToList();
            }

            var processed = 0;
            foreach (var (status, path, oldPath) in candidates)
            {
                ct.ThrowIfCancellationRequested();
                processed++;
                progress?.Report($"[{processed}/{candidates.Count}] {path}");

                string? before = null, after = null;
                if (status != PrFileStatus.Added)
                {
                    before = await ShowFileAsync(root, state.BaseHash, oldPath ?? path, ct).ConfigureAwait(false);
                    if (before == null)
                    {
                        state.Warnings.Add($"Couldn't read {oldPath ?? path} at {request.BaseRef}; skipped.");
                        continue;
                    }
                }
                if (status != PrFileStatus.Deleted)
                {
                    after = state.HeadHash != null
                        ? await ShowFileAsync(root, state.HeadHash, path, ct).ConfigureAwait(false)
                        : ReadWorkingTreeFile(root, path);
                    if (after == null)
                    {
                        state.Warnings.Add($"Couldn't read {path} ({(state.HeadHash != null ? request.HeadRef : "working tree")}, over 5 MB or outside the repository); skipped.");
                        continue;
                    }
                }

                var change = CompareFile(path, oldPath, status, before, after);
                if (change == null) state.FilesWithoutDiagramChanges++;
                else state.Files.Add(change);
            }
        }

        /// <summary>The diagram changes of one file, or null when no diagram changed.</summary>
        internal static PrFileChange? CompareFile(string path, string? oldPath, PrFileStatus status, string? before, string? after)
        {
            var isMarkdown = CliPrDiffOptionsParser.IsMarkdownFile(path)
                || (status == PrFileStatus.Deleted && CliPrDiffOptionsParser.IsMarkdownFile(oldPath ?? path));
            var beforeMarkdown = CliPrDiffOptionsParser.IsMarkdownFile(oldPath ?? path);
            var pairs = beforeMarkdown == isMarkdown
                ? MermaidDiagramDiffService.PairDiagrams(before, after, isMarkdown)
                : PairMixed(before, beforeMarkdown, after, isMarkdown);
            var beforeBlocks = MermaidElementLocator.EnumerateBlocks(before ?? string.Empty, beforeMarkdown);
            var afterBlocks = MermaidElementLocator.EnumerateBlocks(after ?? string.Empty, isMarkdown);

            var changes = new List<PrDiagramChange>();
            var unchanged = 0;
            foreach (var pair in pairs)
            {
                var diff = MermaidDiagramDiffService.Compare(pair.BeforeCode, pair.AfterCode);
                var changed = diff.Summary.HasChanges || (!diff.IsStructural && diff.TextDiff?.Summary.HasChanges == true);
                if (!changed)
                {
                    unchanged++;
                    continue;
                }

                var block = pair.AfterCode != null && pair.Index < afterBlocks.Count ? afterBlocks[pair.Index]
                    : pair.Index < beforeBlocks.Count ? beforeBlocks[pair.Index] : null;
                var line = block == null ? 1 : block.FenceLine > 0 ? block.FenceLine : block.ContentStartLine;
                var title = ResolveTitle(pair);
                changes.Add(new PrDiagramChange(pair.Index, title, diff.DiagramType, diff, pair.BeforeCode, pair.AfterCode, line));
            }

            return changes.Count == 0 ? null : new PrFileChange(path, oldPath, status, changes, unchanged);
        }

        private static IReadOnlyList<DiagramPair> PairMixed(string? before, bool beforeMarkdown, string? after, bool afterMarkdown)
        {
            var b = MermaidDiagramDiffService.PairDiagrams(before, null, beforeMarkdown);
            var a = MermaidDiagramDiffService.PairDiagrams(null, after, afterMarkdown);
            var count = System.Math.Max(a.Count, b.Count);
            var pairs = new List<DiagramPair>(count);
            for (var i = 0; i < count; i++)
            {
                var title = i < a.Count ? a[i].Title : b[i].Title;
                pairs.Add(new DiagramPair(i, i < b.Count ? b[i].BeforeCode : null, i < a.Count ? a[i].AfterCode : null, title));
            }
            return pairs;
        }

        private static readonly Regex TitleLine = new(@"^\s*title\s*:?\s+(?<t>\S.*?)\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline, RegexTimeout);

        /// <summary>The Markdown heading title, else the first <c>%%</c> comment, else a <c>title</c> line, else "Diagram n".</summary>
        internal static string ResolveTitle(DiagramPair pair)
        {
            var fallback = $"Diagram {pair.Index + 1}";
            if (!string.IsNullOrWhiteSpace(pair.Title) && pair.Title != fallback) return pair.Title.Trim();

            var code = pair.AfterCode ?? pair.BeforeCode ?? string.Empty;
            foreach (var raw in MarkdownFenceScanner.SplitLines(code))
            {
                var trimmed = raw.Trim();
                if (!trimmed.StartsWith("%%", StringComparison.Ordinal) || trimmed.StartsWith("%%{", StringComparison.Ordinal)) continue;
                var comment = trimmed.Substring(2).Trim();
                if (comment.Length > 0) return comment;
            }

            try
            {
                var title = TitleLine.Match(code);
                if (title.Success) return title.Groups["t"].Value;
            }
            catch (RegexMatchTimeoutException)
            {
                // Fall through
            }
            return fallback;
        }

        #endregion

        #region Mode B

        private async Task RunDriftAsync(PrDiffRequest request, RunState state, IProgress<string>? progress, CancellationToken ct)
        {
            var target = Normalize(request.Path);
            if (target == null)
            {
                state.Errors.Add($"'{request.Path}' is not a valid path.");
                return;
            }

            var isFile = IsFilePath(target);
            var folder = isFile ? Path.GetDirectoryName(target) ?? target : target;
            var repoRoot = await GetRepositoryRootAsync(folder, ct).ConfigureAwait(false);
            var root = repoRoot ?? folder;
            state.Root = root;

            if (request.SourceDir != null)
            {
                await RunExplicitDriftAsync(request, target, isFile, root, state, progress, ct).ConfigureAwait(false);
                return;
            }

            IReadOnlyList<string> files;
            if (isFile)
            {
                files = new[] { target };
            }
            else
            {
                files = await ListDocumentsAsync(root, repoRoot != null, target, state, ct).ConfigureAwait(false);
            }

            var markerCount = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var display = DisplayPath(file, root);
                var text = ReadDocument(file, root);
                if (text == null)
                {
                    if (isFile) state.Errors.Add($"Couldn't read {display} (missing, over 5 MB or outside the repository).");
                    else state.Warnings.Add($"Couldn't read {display}; skipped.");
                    continue;
                }

                var parsed = DriftMarkerParser.Parse(text, display, CliPrDiffOptionsParser.IsMarkdownFile(file));
                state.Errors.AddRange(parsed.Errors);
                state.Warnings.AddRange(parsed.Warnings);
                state.Notes.AddRange(parsed.Notes);
                if (parsed.Markers.Count == 0) continue;

                var blocks = MermaidElementLocator.EnumerateBlocks(text, CliPrDiffOptionsParser.IsMarkdownFile(file));
                var lines = MarkdownFenceScanner.SplitLines(text);
                foreach (var marker in parsed.Markers)
                {
                    ct.ThrowIfCancellationRequested();
                    markerCount++;
                    progress?.Report($"Checking {display}:{marker.Line} ({marker.Source})");
                    if (!DriftMarkerParser.TryResolveSource(file, marker.Source, root, out var sourceFull, out var error))
                    {
                        state.Drift.Add(new DriftCheckResult(display, marker.Line, marker.DiagramIndex, marker.Source, marker.Mode,
                            DriftStatus.Error, null, null, error));
                        continue;
                    }

                    var committed = marker.DiagramIndex < blocks.Count ? GetBlockCode(lines, blocks[marker.DiagramIndex]) : string.Empty;
                    var options = new CodebaseGenerationOptions(sourceFull) { Mode = marker.Mode };
                    if (marker.MaxDepth is { } depth) options = options with { MaxDepth = depth };
                    if (marker.MaxNodes is { } nodes) options = options with { MaxNodes = nodes };
                    if (marker.IncludeExternal is { } external) options = options with { IncludeExternalDependencies = external };
                    state.Drift.Add(await CheckAsync(display, marker.Line, marker.DiagramIndex, marker.Source, marker.Mode, committed, options, ct).ConfigureAwait(false));
                }
            }

            if (markerCount == 0 && state.Errors.Count == 0)
            {
                state.Notes.Add("No drift markers found. Add <!-- mermaid-drift: source=<folder> mode=<mode> --> above a generated diagram to check it.");
            }
        }

        private async Task RunExplicitDriftAsync(PrDiffRequest request, string target, bool isFile, string root, RunState state,
                                                 IProgress<string>? progress, CancellationToken ct)
        {
            var display = DisplayPath(target, root);
            if (!isFile)
            {
                state.Errors.Add("--source-dir needs a single Markdown or Mermaid file, not a folder.");
                return;
            }

            var text = ReadDocument(target, root);
            if (text == null)
            {
                state.Errors.Add($"Couldn't read {display} (missing or over 5 MB).");
                return;
            }

            var isMarkdown = CliPrDiffOptionsParser.IsMarkdownFile(target);
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (blocks.Count == 0)
            {
                state.Errors.Add($"{display} has no mermaid diagram.");
                return;
            }

            var lines = MarkdownFenceScanner.SplitLines(text);
            int index;
            if (request.DiagramNumber is { } number)
            {
                if (number < 1 || number > blocks.Count)
                {
                    state.Errors.Add($"--diagram {number} is out of range: {display} has {blocks.Count} diagram{(blocks.Count == 1 ? "" : "s")}.");
                    return;
                }
                index = number - 1;
            }
            else
            {
                index = blocks.FirstOrDefault(b => DriftMarkerParser.HasGeneratedHeader(lines, b))?.Index ?? 0;
            }

            var block = blocks[index];
            var sourceFull = Normalize(request.SourceDir!) ?? request.SourceDir!;
            var sourceDisplay = DriftMarkerParser.IsInsideRoot(sourceFull, root) ? DisplayPath(sourceFull, root) : sourceFull;
            progress?.Report($"Checking {display} diagram {index + 1} against {sourceDisplay}");
            var options = new CodebaseGenerationOptions(sourceFull) { Mode = request.GeneratorMode };
            var line = block.FenceLine > 0 ? block.FenceLine : block.ContentStartLine;
            state.Drift.Add(await CheckAsync(display, line, index, sourceDisplay, request.GeneratorMode, GetBlockCode(lines, block), options, ct).ConfigureAwait(false));
        }

        private async Task<DriftCheckResult> CheckAsync(string file, int line, int index, string source, CodebaseDiagramMode mode,
                                                        string committed, CodebaseGenerationOptions options, CancellationToken ct)
        {
            CodebaseGenerationResult generated;
            try
            {
                generated = await _generator.GenerateAsync(options, null, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new DriftCheckResult(file, line, index, source, mode, DriftStatus.Error, null, null,
                    "Generator failed: " + Logging.LogSanitizer.Sanitize(ex.Message));
            }

            if (!generated.Success)
            {
                return new DriftCheckResult(file, line, index, source, mode, DriftStatus.Error, null, null,
                    "Generator failed: " + (generated.ErrorMessage ?? "no output"));
            }

            var canonicalCommitted = CanonicalizeForDrift(committed);
            var canonicalGenerated = CanonicalizeForDrift(generated.MermaidSource);
            var diff = MermaidDiagramDiffService.CompareGraphs(
                RekeyByLabel(MermaidDiagramDiffService.ParseGraph(committed), ExtractDeclaredLabels(committed)),
                RekeyByLabel(MermaidDiagramDiffService.ParseGraph(generated.MermaidSource), ExtractDeclaredLabels(generated.MermaidSource)));
            var textDiff = MarkdownDiffService.ComputeDiff(canonicalCommitted, canonicalGenerated, "Committed", "Generated");

            if (string.Equals(canonicalCommitted, canonicalGenerated, StringComparison.Ordinal))
            {
                return new DriftCheckResult(file, line, index, source, mode, DriftStatus.Clean, diff, textDiff, null);
            }

            var message = string.IsNullOrWhiteSpace(committed)
                ? "The marked diagram is missing or empty."
                : $"The committed diagram differs from fresh generator output (+{textDiff.Summary.AddedLines} / −{textDiff.Summary.RemovedLines} lines).";
            return new DriftCheckResult(file, line, index, source, mode, DriftStatus.Drift, diff, textDiff, message);
        }

        private async Task<IReadOnlyList<string>> ListDocumentsAsync(string root, bool inRepository, string folder, RunState state, CancellationToken ct)
        {
            var result = new List<string>();
            if (inRepository)
            {
                var pathspec = GetPathspec(folder, root) ?? ".";
                var listed = await _git.RunAsync(root, ct,
                    "--literal-pathspecs", "-c", "core.quotePath=false", "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", pathspec).ConfigureAwait(false);
                if (listed is not { ExitCode: 0 })
                {
                    state.Errors.Add("git ls-files failed; couldn't list the files to check.");
                    return result;
                }
                foreach (var relative in SplitNul(listed.Value.Output).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (!CliPrDiffOptionsParser.IsSupportedFile(relative) || !GitDiagramHistoryService.IsSafeRelativePath(relative)) continue;
                    result.Add(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                }
            }
            else
            {
                WalkFolder(folder, result, ct);
                result.Sort(StringComparer.Ordinal);
            }

            if (result.Count > MaxChangedFiles)
            {
                state.Truncated = true;
                state.Warnings.Add($"{result.Count} Markdown/Mermaid files found; only the first {MaxChangedFiles} were scanned for drift markers.");
                result = result.Take(MaxChangedFiles).ToList();
            }
            return result;
        }

        private static void WalkFolder(string folder, List<string> result, CancellationToken ct)
        {
            var pending = new Stack<string>();
            pending.Push(folder);
            while (pending.Count > 0 && result.Count <= MaxChangedFiles)
            {
                ct.ThrowIfCancellationRequested();
                var current = pending.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(current))
                    {
                        if (CliPrDiffOptionsParser.IsSupportedFile(file)) result.Add(file);
                    }
                    foreach (var directory in Directory.EnumerateDirectories(current))
                    {
                        var name = Path.GetFileName(directory);
                        if (name.StartsWith('.') || CodebaseMermaidGeneratorService.IsSkippedDirectoryName(name)) continue;
                        if (new DirectoryInfo(directory).LinkTarget != null) continue; // don't follow links out of the folder
                        pending.Push(directory);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Unreadable folder: skip it
                }
            }
        }

        #endregion

        #region Git helpers

        private async Task<string?> GetRepositoryRootAsync(string folder, CancellationToken ct)
        {
            var result = await _git.RunAsync(folder, ct, "rev-parse", "--show-toplevel").ConfigureAwait(false);
            if (result is not { ExitCode: 0 }) return null;
            var text = result.Value.Output.Trim();
            return text.Length == 0 ? null : Normalize(text);
        }

        /// <summary><c>rev-parse --verify --quiet {ref}^{commit}</c> → a full hash; null when unresolvable.</summary>
        private async Task<string?> ResolveRefAsync(string root, string gitRef, CancellationToken ct)
        {
            if (!GitRefValidator.IsSafeRefName(gitRef)) return null;
            var result = await _git.RunAsync(root, ct, "rev-parse", "--verify", "--quiet", gitRef + "^{commit}").ConfigureAwait(false);
            if (result is not { ExitCode: 0 }) return null;
            var hash = result.Value.Output.Trim();
            return GitRefValidator.IsResolvedHash(hash) ? hash : null;
        }

        /// <summary><c>show --no-textconv {hash}:{path}</c> with a resolved hash and a safe relative path; null over 5 MB.</summary>
        private async Task<string?> ShowFileAsync(string root, string hash, string relativePath, CancellationToken ct)
        {
            if (!GitRefValidator.IsResolvedHash(hash) || !GitDiagramHistoryService.IsSafeRelativePath(relativePath)) return null;
            var result = await _git.RunAsync(root, ct, "show", "--no-textconv", hash + ":" + relativePath.Replace('\\', '/')).ConfigureAwait(false);
            if (result is not { ExitCode: 0 }) return null;
            var text = result.Value.Output;
            return IsWithinSizeCap(text) ? text : null;
        }

        private string? ReadWorkingTreeFile(string root, string relativePath)
        {
            if (!GitDiagramHistoryService.IsSafeRelativePath(relativePath)) return null;
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
            return ReadDocument(full, root);
        }

        /// <summary>Reads a document only when it is inside <paramref name="root"/> and within the size cap.</summary>
        private string? ReadDocument(string fullPath, string root)
        {
            if (!DriftMarkerParser.IsInsideRoot(fullPath, root)) return null;
            string? text;
            try
            {
                text = _readFile(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                return null;
            }
            return text != null && IsWithinSizeCap(text) ? text : null;
        }

        private static string? ReadFileCapped(string fullPath)
        {
            try
            {
                var info = new FileInfo(fullPath);
                if (!info.Exists || info.Length > MaxFileBytes) return null;
                return File.ReadAllText(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                return null;
            }
        }

        private static bool IsWithinSizeCap(string text) =>
            text.Length <= MaxFileBytes && Encoding.UTF8.GetByteCount(text) <= MaxFileBytes;

        /// <summary>"." for the root itself, else the safe repository-relative path; null when outside or unsafe.</summary>
        private static string? GetPathspec(string target, string root)
        {
            var normalizedTarget = Normalize(target);
            var normalizedRoot = Normalize(root);
            if (normalizedTarget == null || normalizedRoot == null) return null;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(normalizedTarget, normalizedRoot, comparison)) return ".";
            var relative = GitWorkspaceStatusService.GetRelativePath(normalizedTarget, normalizedRoot);
            return relative != null && GitDiagramHistoryService.IsSafeRelativePath(relative) ? relative : null;
        }

        private static bool IsUnderPathspec(string path, string pathspec) =>
            pathspec == "." || string.Equals(path, pathspec, StringComparison.Ordinal)
            || path.StartsWith(pathspec.TrimEnd('/') + "/", StringComparison.Ordinal);

        private static string DisplayPath(string fullPath, string root) =>
            GitWorkspaceStatusService.GetRelativePath(fullPath, root) ?? Path.GetFileName(fullPath);

        private static string? Normalize(string? path) =>
            string.IsNullOrWhiteSpace(path) ? null : GitWorkspaceStatusService.TryNormalizePath(path);

        private static bool IsFilePath(string path) =>
            File.Exists(path) || (!Directory.Exists(path) && CliPrDiffOptionsParser.IsSupportedFile(path));

        private static IEnumerable<string> SplitNul(string? output) =>
            (output ?? string.Empty).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim('\n', '\r'))
                .Where(p => p.Length > 0);

        internal static string GetBlockCode(string[] lines, DiagramBlock block)
        {
            var builder = new StringBuilder();
            for (var line = block.ContentStartLine; line <= block.ContentEndLine && line <= lines.Length; line++)
            {
                if (line > block.ContentStartLine) builder.Append('\n');
                builder.Append(lines[line - 1]);
            }
            return builder.ToString();
        }

        #endregion

        #region Pure helpers

        /// <summary>
        /// Parses <c>git diff --name-status -z</c> output: <c>A</c>/<c>M</c>/<c>D</c>/<c>T</c> take one path,
        /// <c>R###</c>/<c>C###</c> take the old and the new path. <c>T</c> (type change) reads as Modified,
        /// <c>C</c> (copy) as Added with its source in OldPath. Unknown codes are skipped with their path.
        /// </summary>
        public static IReadOnlyList<(PrFileStatus Status, string Path, string? OldPath)> ParseNameStatus(string? nulSeparated)
        {
            var result = new List<(PrFileStatus Status, string Path, string? OldPath)>();
            if (string.IsNullOrEmpty(nulSeparated)) return result;

            var tokens = nulSeparated.Split('\0');
            var i = 0;
            while (i < tokens.Length)
            {
                var code = tokens[i].Trim('\n', '\r', ' ');
                i++;
                if (code.Length == 0) continue;

                var letter = char.ToUpperInvariant(code[0]);
                if (letter is 'R' or 'C')
                {
                    if (i + 1 >= tokens.Length) break;
                    var oldPath = tokens[i];
                    var newPath = tokens[i + 1];
                    i += 2;
                    if (oldPath.Length == 0 || newPath.Length == 0) continue;
                    result.Add(letter == 'R' ? (PrFileStatus.Renamed, newPath, oldPath) : (PrFileStatus.Added, newPath, oldPath));
                    continue;
                }

                if (i >= tokens.Length) break;
                var path = tokens[i];
                i++;
                if (path.Length == 0) continue;
                switch (letter)
                {
                    case 'A': result.Add((PrFileStatus.Added, path, null)); break;
                    case 'M':
                    case 'T': result.Add((PrFileStatus.Modified, path, null)); break;
                    case 'D': result.Add((PrFileStatus.Deleted, path, null)); break;
                    default: break; // U (unmerged), X, B: not comparable
                }
            }
            return result;
        }

        private static readonly Regex GeneratorId = new(@"^(?:[acmgfdexn]\d+|root)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>
        /// <c>id["label"]</c>, <c>id("label")</c>, <c>id(("label"))</c>, <c>class id~T~["label"]</c>,
        /// <c>subgraph id["label"]</c> and similar shape forms (quoted labels, as the generator writes them).
        /// </summary>
        private static readonly Regex Declaration = new(
            @"(?<![\w$-])(?<id>[A-Za-z_][\w]*)(?:~[^~""\s]*~)?\s*(?:\[\[|\[\(|\(\(\(|\(\(|\(\[|\{\{|\[/|\[\\|\[|\(|\{|>)\s*""(?<label>[^""]*)""",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>v2.0 (C9): sequence participants the OpenAPI importer writes, <c>participant a2 as Pets API</c> / <c>actor a1 as Client</c>.</summary>
        private static readonly Regex ParticipantDeclaration = new(@"^\s*(?:participant|actor)\s+(?<id>a\d+)\s+as\s+(?<label>.+)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly Regex QuotedSegment = new(@"""[^""]*""", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly Regex IdToken = new(@"(?<![\w$])(?:[acmgfdexn]\d+|root)(?![\w])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>
        /// Canonical text for drift comparison (C11): CRLF → LF; <c>%%</c> comment and <c>%%{init}%%</c>
        /// lines dropped (including the generator header with its file count); trailing whitespace
        /// trimmed; blank-line runs collapsed; trimmed. Then generator-style ids (<c>c1</c>, <c>m2</c>,
        /// <c>g1</c>, <c>f3</c>, <c>d1</c>, <c>e5</c>, <c>x1</c>, <c>n1</c>, <c>a1</c>, <c>root</c>) that are declared with
        /// a quoted label (or, for <c>aN</c>, as <c>participant aN as Label</c> / <c>actor aN as Label</c>) are rewritten to <c>«label»</c> (<c>«label#2»</c> for repeated labels, in
        /// declaration order), outside quoted strings. Line order is kept (the generator is deterministic).
        /// </summary>
        public static string CanonicalizeForDrift(string? mermaidCode)
        {
            if (string.IsNullOrWhiteSpace(mermaidCode)) return string.Empty;

            var kept = new List<string>();
            var previousBlank = true;
            foreach (var raw in mermaidCode.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.TrimStart().StartsWith("%%", StringComparison.Ordinal)) continue;
                if (line.Length == 0)
                {
                    if (!previousBlank) kept.Add(string.Empty);
                    previousBlank = true;
                    continue;
                }
                kept.Add(line);
                previousBlank = false;
            }
            while (kept.Count > 0 && kept[^1].Length == 0) kept.RemoveAt(kept.Count - 1);

            // id → label from declarations, in document order
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            var labelUses = new Dictionary<string, int>(StringComparer.Ordinal);
            try
            {
                void AddLabel(string id, string rawLabel)
                {
                    if (labels.ContainsKey(id) || !GeneratorId.IsMatch(id)) return;
                    var label = MermaidDiagramDiffService.NormalizeLabel(rawLabel);
                    labelUses.TryGetValue(label, out var uses);
                    labelUses[label] = uses + 1;
                    labels[id] = uses == 0 ? label : label + "#" + (uses + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                foreach (var line in kept)
                {
                    var participant = ParticipantDeclaration.Match(line);
                    if (participant.Success)
                    {
                        AddLabel(participant.Groups["id"].Value, participant.Groups["label"].Value.Trim());
                        continue;
                    }

                    foreach (Match match in Declaration.Matches(line))
                    {
                        AddLabel(match.Groups["id"].Value, match.Groups["label"].Value);
                    }
                }

                if (labels.Count > 0)
                {
                    for (var i = 0; i < kept.Count; i++) kept[i] = RewriteIds(kept[i], labels);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Pathological line: compare without id rewriting
            }

            return string.Join("\n", kept).Trim();
        }

        /// <summary>id → normalized quoted label for every <c>id["label"]</c>-style declaration (first one wins).</summary>
        internal static IReadOnlyDictionary<string, string> ExtractDeclaredLabels(string? mermaidCode)
        {
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(mermaidCode)) return labels;
            try
            {
                foreach (var line in mermaidCode.Replace("\r\n", "\n").Split('\n'))
                {
                    if (line.TrimStart().StartsWith("%%", StringComparison.Ordinal)) continue;
                    foreach (Match match in Declaration.Matches(line))
                    {
                        var id = match.Groups["id"].Value;
                        if (id is "class" or "subgraph" || labels.ContainsKey(id)) continue;
                        labels[id] = MermaidDiagramDiffService.NormalizeLabel(match.Groups["label"].Value);
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Use what was found so far
            }
            return labels;
        }

        private static string RewriteIds(string line, IReadOnlyDictionary<string, string> labels)
        {
            var builder = new StringBuilder(line.Length + 16);
            var position = 0;
            foreach (Match quoted in QuotedSegment.Matches(line))
            {
                builder.Append(RewriteSegment(line.Substring(position, quoted.Index - position), labels));
                builder.Append(quoted.Value);
                position = quoted.Index + quoted.Length;
            }
            builder.Append(RewriteSegment(line.Substring(position), labels));
            return builder.ToString();
        }

        private static string RewriteSegment(string segment, IReadOnlyDictionary<string, string> labels) =>
            segment.Length == 0 ? segment : IdToken.Replace(segment, m => labels.TryGetValue(m.Value, out var label) ? "«" + label + "»" : m.Value);

        /// <summary>
        /// The same graph keyed by node label: each node id becomes its normalized label (the id when
        /// it has none), repeated names get <c>#2</c>, <c>#3</c>… in line order, and edge endpoints and
        /// occurrence numbers are rewritten to match. Used for drift diffs, where generator ids are ordinal.
        /// </summary>
        public static DiagramGraph RekeyByLabel(DiagramGraph graph) => RekeyByLabel(graph, null);

        /// <summary>
        /// <see cref="RekeyByLabel(DiagramGraph)"/> with fallback labels for nodes whose parsed label is
        /// just their id (e.g. <c>class c1["Customer"]</c>, whose label the class parser doesn't keep).
        /// </summary>
        internal static DiagramGraph RekeyByLabel(DiagramGraph graph, IReadOnlyDictionary<string, string>? declaredLabels)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var used = new HashSet<string>(StringComparer.Ordinal);
            var nodes = new Dictionary<string, DiagramGraphNode>(StringComparer.Ordinal);
            foreach (var node in graph.Nodes.Values.OrderBy(n => n.Line).ThenBy(n => n.Id, StringComparer.Ordinal))
            {
                var label = MermaidDiagramDiffService.NormalizeLabel(node.Label);
                if ((label.Length == 0 || label == node.Id) && declaredLabels != null
                    && declaredLabels.TryGetValue(node.Id, out var declared) && declared.Length > 0)
                {
                    label = declared;
                }
                var name = label.Length == 0 ? node.Id : label;
                var candidate = name;
                for (var k = 2; !used.Add(candidate); k++)
                {
                    candidate = name + "#" + k.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                map[node.Id] = candidate;
                nodes[candidate] = node with { Id = candidate, Label = label.Length == 0 ? node.Label : label };
            }

            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            var edges = new List<DiagramGraphEdge>(graph.Edges.Count);
            foreach (var edge in graph.Edges)
            {
                var from = map.TryGetValue(edge.From, out var f) ? f : edge.From;
                var to = map.TryGetValue(edge.To, out var t) ? t : edge.To;
                var key = from + "\u001f" + to;
                occurrences.TryGetValue(key, out var occurrence);
                occurrences[key] = occurrence + 1;
                edges.Add(edge with { From = from, To = to, Occurrence = occurrence });
            }

            return new DiagramGraph(graph.DiagramType, nodes, edges, graph.IsStructural);
        }

        #endregion
    }
}
