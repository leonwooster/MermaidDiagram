using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 workspace link graph (§3.3). The file list comes from
    /// <see cref="WorkspaceExplorerService.ScanAsync"/> (gitignore, dot-folders, 20k cap, 2 MB files).
    /// Links are the union of <see cref="WorkspaceExplorerService.ExtractLinks"/>,
    /// <see cref="SubDiagramNavigationService.ParseLinks"/> (+ <c>%% @parent</c>) and
    /// <see cref="WikiLinkParser"/>, de-duplicated by (source, line, raw target). Wiki links and
    /// <c>#diagram-id</c> fragments are resolved here; everything else goes through
    /// <see cref="CrossFileLinkResolverService"/> unchanged. Document cycles use iterative Tarjan.
    /// No network; reads files only through the read delegate.
    /// </summary>
    public sealed class WorkspaceLinkGraphService
    {
        /// <summary>Files larger than this are not parsed (same cap as the Explorer scan).</summary>
        public const long MaxFileBytes = 2 * 1024 * 1024;

        /// <summary>Extensions tried for a wiki link without one, in order.</summary>
        public static IReadOnlyList<string> WikiExtensions { get; } = new[] { ".md", ".mmd", ".mermaid" };

        private readonly WorkspaceExplorerService _explorer;
        private readonly SubDiagramNavigationService _subDiagrams;
        private readonly CrossFileLinkResolverService _resolver;
        private readonly Func<string, string?>? _readText;
        private readonly object _gate = new();
        private Dictionary<string, string?> _texts;

        public WorkspaceLinkGraphService(WorkspaceExplorerService explorer, SubDiagramNavigationService subDiagrams,
                                         CrossFileLinkResolverService resolver, Func<string, string?>? readText = null)
        {
            _explorer = explorer ?? throw new ArgumentNullException(nameof(explorer));
            _subDiagrams = subDiagrams ?? throw new ArgumentNullException(nameof(subDiagrams));
            _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
            _readText = readText;
            _texts = new Dictionary<string, string?>(StringComparer.FromComparison(resolver.PathComparison));
        }

        /// <summary>Report LINK008 orphan documents (off by default; the summary always counts them).</summary>
        public bool ReportOrphanDocuments { get; set; }

        /// <summary>Scans <paramref name="root"/> and builds the graph on a worker thread. Cancelling throws <see cref="OperationCanceledException"/>.</summary>
        public async Task<WorkspaceLinkGraph> BuildAsync(string root, WorkspaceExplorerOptions? options, IProgress<WorkspaceScanProgress>? progress, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(root)) return WorkspaceLinkGraph.Empty(root ?? string.Empty);
            var scanProgress = progress == null ? null : new InlineProgress<int>(n => progress.Report(new WorkspaceScanProgress("scan", n, 0)));
            var snapshot = await _explorer.ScanAsync(root, options, scanProgress, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            lock (_gate) _texts = new Dictionary<string, string?>(StringComparer.FromComparison(_resolver.PathComparison));
            return await Task.Run(() => BuildCore(snapshot.RootPath, snapshot.Files, CachedRead, snapshot.Truncated, progress, ct), ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Re-parses one file (after a save) and re-resolves the graph without rescanning the disk.
        /// <paramref name="newText"/> null removes the file. Paths outside the root or of unsupported
        /// types return <paramref name="graph"/> unchanged.
        /// </summary>
        public WorkspaceLinkGraph Update(WorkspaceLinkGraph graph, string fullPath, string? newText)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(graph.RootPath)) return graph;
            string full;
            try
            {
                full = Path.GetFullPath(fullPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return graph;
            }

            if (!CrossFileLinkResolverService.IsInsideRoot(full, graph.RootPath, _resolver.PathComparison)) return graph;
            if (!WorkspaceIndexService.IsSupportedFile(full)) return graph;

            var relative = WorkspaceIndexService.GetRelativePath(graph.RootPath, full);
            var files = graph.Files.Where(f => !string.Equals(f.RelativePath, relative, StringComparison.OrdinalIgnoreCase)).ToList();
            if (newText == null && files.Count == graph.Files.Count) return graph;
            if (newText != null)
            {
                files.Add(new WorkspaceFile(full, relative));
                files.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
            }

            lock (_gate)
            {
                if (newText == null) _texts.Remove(full);
                else _texts[full] = newText;
            }

            string? Read(string path) =>
                string.Equals(SafeFullPath(path), full, _resolver.PathComparison) ? newText : CachedRead(path);

            return BuildCore(graph.RootPath, files, Read, graph.Truncated, null, CancellationToken.None);
        }

        /// <summary>
        /// Resolves a clicked href from <paramref name="activeFile"/>: <c>wiki:target#anchor</c>, <c>#diagram-id</c>
        /// or any path the resolver accepts. Null for external, blocked, broken or ambiguous targets.
        /// </summary>
        public WorkspaceNavigationTarget? ResolveForNavigation(WorkspaceLinkGraph graph, string activeFile, string href)
        {
            if (graph == null || string.IsNullOrWhiteSpace(href)) return null;
            var root = string.IsNullOrWhiteSpace(graph.RootPath) ? null : graph.RootPath;
            CrossFileLinkResolution resolution;
            if (href.StartsWith("wiki:", StringComparison.OrdinalIgnoreCase))
            {
                string raw;
                try
                {
                    raw = Uri.UnescapeDataString(href.Substring(5));
                }
                catch (UriFormatException)
                {
                    return null;
                }

                var pipe = raw.IndexOf('|');
                if (pipe >= 0) raw = raw.Substring(0, pipe);
                if (root == null || string.IsNullOrWhiteSpace(activeFile)) return null;
                resolution = ResolveWiki(raw.Trim(), activeFile, root, graph.Files, out _);
            }
            else
            {
                resolution = _resolver.Resolve(href, activeFile, root);
            }

            if (resolution.Kind is not (CrossFileLinkKind.LocalFile or CrossFileLinkKind.AnchorOnly)) return null;
            var target = resolution.FullPath ?? activeFile;
            if (string.IsNullOrWhiteSpace(target)) return null;

            var isMarkdown = MermaidFileKinds.IsMarkdownPath(target);
            int? diagramIndex = resolution.DiagramIndex;
            int? line = resolution.Line;
            string? diagramId = null;
            var text = CachedRead(target);

            if (!string.IsNullOrEmpty(resolution.Anchor))
            {
                var anchors = AnchorsFor(graph, target, text);
                var found = DiagramIdIndex.Find(anchors, resolution.Anchor);
                if (found != null)
                {
                    diagramIndex = found.DiagramIndex - 1;
                    diagramId = found.Id;
                    line = found.Line;
                }
                else if (text != null)
                {
                    line = CrossFileLinkResolverService.ResolveAnchorLine(text, isMarkdown, resolution);
                }
            }
            else if (diagramIndex != null && text != null)
            {
                line = CrossFileLinkResolverService.ResolveAnchorLine(text, isMarkdown, resolution);
            }

            return new WorkspaceNavigationTarget(target, diagramIndex, null, line, diagramId);
        }

        #region Build

        private sealed record PendingLink(CrossFileLink Link, bool IsBackReference);

        private WorkspaceLinkGraph BuildCore(string root, IReadOnlyList<WorkspaceFile> files, Func<string, string?> read, bool truncated,
                                             IProgress<WorkspaceScanProgress>? progress, CancellationToken ct)
        {
            var nodes = new List<WorkspaceGraphNode>();
            var anchors = new Dictionary<string, IReadOnlyList<DiagramAnchor>>(StringComparer.OrdinalIgnoreCase);
            var fullPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<PendingLink>();

            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var file = files[i];
                var rel = file.RelativePath.Replace('\\', '/');
                fullPaths[rel] = file.FullPath;
                var text = read(file.FullPath);
                var isMarkdown = MermaidFileKinds.IsMarkdownPath(rel);
                var fileAnchors = text == null ? Array.Empty<DiagramAnchor>() : DiagramIdIndex.Build(rel, text, isMarkdown);
                anchors[rel] = fileAnchors;

                nodes.Add(new WorkspaceGraphNode(rel, WorkspaceNodeKind.Document, rel, null, DocumentTitle(rel, text, isMarkdown, fileAnchors), null));
                foreach (var anchor in fileAnchors)
                {
                    nodes.Add(new WorkspaceGraphNode(DiagramKey(rel, anchor.DiagramIndex), WorkspaceNodeKind.Diagram, rel, anchor.DiagramIndex,
                        anchor.Title ?? anchor.Id ?? $"Diagram {anchor.DiagramIndex}", anchor.Type)
                    {
                        DiagramId = anchor.Id,
                        Line = anchor.Line
                    });
                }

                if (text != null) pending.AddRange(CollectLinks(rel, text, isMarkdown));
                if ((i + 1) % 50 == 0) progress?.Report(new WorkspaceScanProgress("parse", i + 1, files.Count));
            }

            progress?.Report(new WorkspaceScanProgress("parse", files.Count, files.Count));

            var fileByRel = new Dictionary<string, WorkspaceFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files) fileByRel[f.RelativePath.Replace('\\', '/')] = f;

            var edges = new List<WorkspaceGraphEdge>();
            var diagnostics = new List<WorkspaceLinkDiagnostic>();
            var external = 0;
            for (var i = 0; i < pending.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (link, isBack) = (pending[i].Link, pending[i].IsBackReference);
                var sourceFull = fileByRel.TryGetValue(link.SourceRelativePath, out var sf) ? sf.FullPath : CodebaseMermaidGeneratorService.CombinePath(root, link.SourceRelativePath);
                var outcome = ResolveLink(link, sourceFull, root, files, fileByRel, anchors, read);
                if (outcome.External)
                {
                    external++;
                    continue;
                }

                var fromKey = link.DiagramIndex is int di ? DiagramKey(link.SourceRelativePath, di + 1) : link.SourceRelativePath;
                edges.Add(new WorkspaceGraphEdge(fromKey, outcome.ToKey, outcome.Link, outcome.Resolution, outcome.Diagnostic != null)
                {
                    IsBackReference = isBack,
                    ToDocumentKey = outcome.ToDocumentKey
                });
                if (outcome.Diagnostic != null)
                {
                    var rule = WorkspaceLinkRules.ForReason(outcome.Diagnostic.Reason);
                    diagnostics.Add(new WorkspaceLinkDiagnostic(rule, WorkspaceLinkRules.DefaultSeverity(rule), outcome.Diagnostic, null)
                    {
                        Candidates = outcome.Candidates
                    });
                }

                if ((i + 1) % 200 == 0) progress?.Report(new WorkspaceScanProgress("resolve", i + 1, pending.Count));
            }

            progress?.Report(new WorkspaceScanProgress("resolve", pending.Count, pending.Count));
            diagnostics.Sort(CompareDiagnostics);

            // Validate: cycles over document-level edges, orphans, backlinks
            var docKeys = files.Select(f => f.RelativePath.Replace('\\', '/')).ToList();
            var docIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < docKeys.Count; i++) docIndex[docKeys[i]] = i;
            var adjacency = new List<List<int>>();
            for (var i = 0; i < docKeys.Count; i++) adjacency.Add(new List<int>());
            var connected = new bool[docKeys.Count];
            foreach (var edge in edges)
            {
                if (edge.IsBroken || edge.ToDocumentKey == null) continue;
                if (!docIndex.TryGetValue(edge.FromDocumentKey, out var a) || !docIndex.TryGetValue(edge.ToDocumentKey, out var b) || a == b) continue;
                connected[a] = connected[b] = true;
                if (edge.IsBackReference) continue;
                if (!adjacency[a].Contains(b)) adjacency[a].Add(b);
            }

            var cycles = new List<WorkspaceLinkDiagnostic>();
            var readOnlyAdjacency = adjacency.Select(l => (IReadOnlyList<int>)l).ToList();
            foreach (var component in GraphAlgorithms.StronglyConnectedComponents(docKeys.Count, readOnlyAdjacency))
            {
                if (component.Count < 2) continue;
                var cycle = GraphAlgorithms.ShortestCycleInComponent(component, readOnlyAdjacency);
                if (cycle == null || cycle.Count < 3) continue;
                var path = cycle.Select(i => docKeys[i]).ToList();
                var first = edges.Where(e => !e.IsBroken && !e.IsBackReference
                                             && string.Equals(e.FromDocumentKey, path[0], StringComparison.OrdinalIgnoreCase)
                                             && string.Equals(e.ToDocumentKey, path[1], StringComparison.OrdinalIgnoreCase))
                                 .OrderBy(e => e.Link.Line).ThenBy(e => e.Link.Column).First();
                var message = "Cycle: " + string.Join(" → ", path);
                var detail = new BrokenLinkDiagnostic(path[0], fullPaths.TryGetValue(path[0], out var fp) ? fp : path[0],
                    first.Link.Line, first.Link.Column, first.Link.RawTarget, BrokenLinkReason.CyclicReference, message);
                cycles.Add(new WorkspaceLinkDiagnostic(WorkspaceLinkRules.Cycle, WorkspaceLinkRules.DefaultSeverity(WorkspaceLinkRules.Cycle), detail, path));
            }

            diagnostics.AddRange(cycles);

            var orphans = 0;
            for (var i = 0; i < docKeys.Count; i++)
            {
                if (connected[i]) continue;
                orphans++;
                if (!ReportOrphanDocuments) continue;
                var detail = new BrokenLinkDiagnostic(docKeys[i], fullPaths[docKeys[i]], 1, 1, string.Empty, BrokenLinkReason.FileNotFound,
                    $"{docKeys[i]} has no links to or from other documents");
                diagnostics.Add(new WorkspaceLinkDiagnostic(WorkspaceLinkRules.OrphanDocument, LintSeverity.Info, detail, null));
            }

            var backlinks = edges
                .Where(e => !e.IsBroken && e.ToDocumentKey != null && !string.Equals(e.ToDocumentKey, e.FromDocumentKey, StringComparison.OrdinalIgnoreCase))
                .GroupBy(e => e.ToDocumentKey!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key,
                    g => (IReadOnlyList<WorkspaceGraphEdge>)g.OrderBy(e => e.FromDocumentKey, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Link.Line).ToList(),
                    StringComparer.OrdinalIgnoreCase);

            progress?.Report(new WorkspaceScanProgress("validate", 1, 1));
            var summary = new WorkspaceGraphSummary(docKeys.Count, nodes.Count(n => n.Kind == WorkspaceNodeKind.Diagram), edges.Count, external,
                edges.Count(e => e.IsBroken), cycles.Count, orphans);

            return new WorkspaceLinkGraph(root, nodes, edges, backlinks, diagnostics, summary, truncated)
            {
                Anchors = anchors,
                FullPaths = fullPaths,
                Files = files.ToList()
            };
        }

        /// <summary>The links of one document: Explorer links, sub-diagram links (+ @parent) and wiki links, de-duplicated.</summary>
        private IEnumerable<PendingLink> CollectLinks(string rel, string text, bool isMarkdown)
        {
            var seen = new HashSet<(int, string)>();
            var result = new List<PendingLink>();
            var lines = MarkdownFenceScanner.SplitLines(text);

            void Add(CrossFileLink link, bool back)
            {
                if (seen.Add((link.Line, link.RawTarget.Trim()))) result.Add(new PendingLink(link, back));
            }

            foreach (var link in WorkspaceExplorerService.ExtractLinks(rel, text, isMarkdown)) Add(link, false);

            foreach (var sub in _subDiagrams.ParseLinks(text, isMarkdown))
            {
                var syntax = sub.Source switch
                {
                    SubDiagramLinkSource.ClickDirective => CrossFileLinkSyntax.MermaidClick,
                    SubDiagramLinkSource.ClickHrefDirective => CrossFileLinkSyntax.ClickHref,
                    SubDiagramLinkSource.FrontMatter => CrossFileLinkSyntax.FrontMatterSubdiagram,
                    _ => CrossFileLinkSyntax.LinkDirective
                };
                var line = sub.Line > 0 ? sub.Line : 1;
                Add(new CrossFileLink(rel, line, ColumnOf(lines, line, sub.Target), sub.Target, syntax)
                {
                    DiagramIndex = sub.DiagramIndex,
                    NodeId = sub.NodeId,
                    Label = sub.Title
                }, false);
            }

            var parent = SubDiagramNavigationService.ParseParentPointer(text, isMarkdown);
            if (parent != null)
            {
                Add(new CrossFileLink(rel, parent.Line, ColumnOf(lines, parent.Line, parent.Target), parent.Target, CrossFileLinkSyntax.ParentDirective)
                {
                    DiagramIndex = parent.DiagramIndex,
                    Label = parent.Title
                }, true);
            }

            if (isMarkdown)
            {
                foreach (var wiki in WikiLinkParser.ToCrossFileLinks(rel, WikiLinkParser.Parse(text))) Add(wiki, false);
            }

            return result.OrderBy(p => p.Link.Line).ThenBy(p => p.Link.Column);
        }

        private sealed record LinkOutcome(bool External, string ToKey, string? ToDocumentKey, CrossFileLink Link, CrossFileLinkResolution Resolution,
                                          BrokenLinkDiagnostic? Diagnostic, IReadOnlyList<string>? Candidates);

        private LinkOutcome ResolveLink(CrossFileLink link, string sourceFull, string root, IReadOnlyList<WorkspaceFile> files,
                                        IReadOnlyDictionary<string, WorkspaceFile> fileByRel, Dictionary<string, IReadOnlyList<DiagramAnchor>> anchors,
                                        Func<string, string?> read)
        {
            IReadOnlyList<string>? candidates = null;
            var resolution = link.IsWikiLink || link.Syntax == CrossFileLinkSyntax.WikiLink
                ? ResolveWiki(link.RawTarget, sourceFull, root, files, out candidates)
                : _resolver.Resolve(link.RawTarget, sourceFull, root);

            BrokenLinkDiagnostic Broken(BrokenLinkReason reason, string message) =>
                new(link.SourceRelativePath, sourceFull, link.Line, link.Column, link.RawTarget, reason, message);

            LinkOutcome Fail(BrokenLinkReason reason, string message) =>
                new(false, "?" + link.RawTarget, null, link, resolution.Kind is CrossFileLinkKind.Broken or CrossFileLinkKind.Blocked
                    ? resolution
                    : resolution with { Kind = CrossFileLinkKind.Broken, BrokenReason = reason, Reason = message },
                    Broken(reason, message), candidates);

            switch (resolution.Kind)
            {
                case CrossFileLinkKind.ExternalUrl:
                    return new LinkOutcome(true, string.Empty, null, link, resolution, null, null);
                case CrossFileLinkKind.Blocked:
                    return Fail(resolution.BrokenReason ?? BrokenLinkReason.BlockedScheme, resolution.Reason ?? "Blocked link");
                case CrossFileLinkKind.Broken:
                    var reason = resolution.BrokenReason ?? BrokenLinkReason.InvalidPath;
                    var message = reason == BrokenLinkReason.FileNotFound
                        ? "File not found: " + PathPartOf(link.RawTarget)
                        : resolution.Reason ?? "Invalid link";
                    return Fail(reason, message);
            }

            var targetFull = resolution.FullPath ?? sourceFull;
            var targetRel = resolution.RelativePath?.Replace('\\', '/') ?? SafeRelative(root, targetFull);
            if (fileByRel.TryGetValue(targetRel, out var known)) targetRel = known.RelativePath.Replace('\\', '/');
            var targetName = targetRel;
            var isMarkdown = MermaidFileKinds.IsMarkdownPath(targetFull);
            int? diagramIndex = resolution.DiagramIndex;

            if (resolution.DiagramIndex != null || resolution.Line != null)
            {
                var text = read(targetFull);
                if (text != null && CrossFileLinkResolverService.ResolveAnchorLine(text, isMarkdown, resolution) == null)
                {
                    if (resolution.DiagramIndex is int index)
                    {
                        var count = MermaidElementLocator.EnumerateBlocks(text, isMarkdown).Count;
                        return Fail(BrokenLinkReason.DiagramNotFound, $"{targetName} has {count} {(count == 1 ? "diagram" : "diagrams")}; #diagram-{index + 1} doesn't exist");
                    }

                    var lineCount = MarkdownFenceScanner.SplitLines(text).Length;
                    return Fail(BrokenLinkReason.LineOutOfRange, $"{targetName} has {lineCount} {(lineCount == 1 ? "line" : "lines")}; #L{resolution.Line} doesn't exist");
                }
            }
            else if (!string.IsNullOrEmpty(resolution.Anchor))
            {
                if (!anchors.TryGetValue(targetRel, out var targetAnchors))
                {
                    var text = read(targetFull);
                    targetAnchors = text == null ? Array.Empty<DiagramAnchor>() : DiagramIdIndex.Build(targetRel, text, isMarkdown);
                }

                var found = DiagramIdIndex.Find(targetAnchors, resolution.Anchor);
                if (found != null)
                {
                    diagramIndex = found.DiagramIndex - 1;
                    link = link with { DiagramId = found.Id };
                }
                else
                {
                    var text = read(targetFull);
                    if (text != null && (!isMarkdown || CrossFileLinkResolverService.ResolveAnchorLine(text, isMarkdown, resolution) == null))
                    {
                        var anchor = ExactAnchor(link.RawTarget) ?? resolution.Anchor;
                        return TargetsDiagram(link) || !isMarkdown
                            ? Fail(BrokenLinkReason.DiagramIdNotFound, $"No diagram with id '#{anchor}' in {targetName}")
                            : Fail(BrokenLinkReason.AnchorNotFound, $"No heading '#{anchor}' in {targetName}");
                    }
                }
            }

            var toKey = diagramIndex is int d ? DiagramKey(targetRel, d + 1) : targetRel;
            return new LinkOutcome(false, toKey, targetRel, link, resolution, null, null);
        }

        /// <summary>
        /// Wiki link resolution (§3.1): an explicit path (separator or extension) is relative to the
        /// source (root-relative with a leading '/'); a bare name tries <c>name.md/.mmd/.mermaid</c>
        /// next to the source, then a unique case-insensitive stem match in the workspace.
        /// </summary>
        internal CrossFileLinkResolution ResolveWiki(string rawTarget, string sourceFull, string root, IReadOnlyList<WorkspaceFile> files,
                                                    out IReadOnlyList<string>? candidates)
        {
            candidates = null;
            var raw = (rawTarget ?? string.Empty).Trim();
            var hash = raw.IndexOf('#');
            var target = (hash >= 0 ? raw.Substring(0, hash) : raw).Trim().Replace('\\', '/');
            var anchor = hash >= 0 ? raw.Substring(hash + 1).Trim() : null;
            var fragment = string.IsNullOrEmpty(anchor) ? string.Empty : "#" + anchor;

            if (target.Length == 0)
            {
                return _resolver.Resolve(fragment.Length == 0 ? "#" : fragment, sourceFull, root);
            }

            var known = new HashSet<string>(files.Select(f => f.RelativePath.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
            var hasExtension = Path.GetExtension(target).Length > 0 && WorkspaceIndexService.IsSupportedFile(target);
            var hasSeparator = target.Contains('/');

            if (hasExtension) return _resolver.Resolve(Escape(target) + fragment, sourceFull, root);

            // Explicit path without extension, or a bare name next to the source
            foreach (var extension in WikiExtensions)
            {
                var candidate = target + extension;
                var rel = RelativeFromSource(root, sourceFull, candidate);
                if (rel != null && known.Contains(rel)) return _resolver.Resolve("/" + Escape(rel) + fragment, sourceFull, root);
            }

            if (hasSeparator) return _resolver.Resolve(Escape(target + WikiExtensions[0]) + fragment, sourceFull, root);

            var matches = files
                .Where(f => string.Equals(Path.GetFileNameWithoutExtension(f.RelativePath), target, StringComparison.OrdinalIgnoreCase)
                            && WikiExtensions.Contains(Path.GetExtension(f.RelativePath), StringComparer.OrdinalIgnoreCase))
                .Select(f => f.RelativePath.Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (matches.Count == 1) return _resolver.Resolve("/" + Escape(matches[0]) + fragment, sourceFull, root);
            if (matches.Count > 1)
            {
                candidates = matches;
                var shown = string.Join(", ", matches.Take(5)) + (matches.Count > 5 ? ", …" : string.Empty);
                return new CrossFileLinkResolution(CrossFileLinkKind.Broken, null, null, $"'{target}' matches {matches.Count} files: {shown}")
                {
                    BrokenReason = BrokenLinkReason.AmbiguousWikiLink
                };
            }

            return new CrossFileLinkResolution(CrossFileLinkKind.Broken, null, null, "Not found: " + target)
            {
                BrokenReason = BrokenLinkReason.FileNotFound
            };
        }

        #endregion

        #region Helpers

        /// <summary>Diagram node key: <c>path#diagram-N</c> (1-based).</summary>
        public static string DiagramKey(string relativePath, int diagramIndex1) => relativePath + "#diagram-" + diagramIndex1;

        private static bool TargetsDiagram(CrossFileLink link) =>
            link.IsWikiLink || link.Syntax is CrossFileLinkSyntax.MermaidClick or CrossFileLinkSyntax.ClickHref or CrossFileLinkSyntax.LinkDirective
                or CrossFileLinkSyntax.ParentDirective or CrossFileLinkSyntax.FrontMatterSubdiagram or CrossFileLinkSyntax.WikiLink;

        private static string? ExactAnchor(string rawTarget)
        {
            var hash = rawTarget.IndexOf('#');
            if (hash < 0) return null;
            var anchor = rawTarget.Substring(hash + 1).Trim();
            var pipe = anchor.IndexOf('|');
            if (pipe >= 0) anchor = anchor.Substring(0, pipe);
            return anchor.Length == 0 ? null : anchor;
        }

        private static string? RelativeFromSource(string root, string sourceFull, string candidate)
        {
            try
            {
                string full;
                if (candidate.StartsWith("/", StringComparison.Ordinal))
                {
                    full = Path.GetFullPath(Path.Combine(root, candidate.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
                }
                else
                {
                    var folder = Path.GetDirectoryName(Path.GetFullPath(sourceFull)) ?? root;
                    full = Path.GetFullPath(Path.Combine(folder, candidate.Replace('/', Path.DirectorySeparatorChar)));
                }

                return WorkspaceIndexService.GetRelativePath(root, full);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        private static string Escape(string path) => path.Replace("%", "%25").Replace("#", "%23");

        private static int ColumnOf(string[] lines, int line, string target)
        {
            if (line < 1 || line > lines.Length || string.IsNullOrEmpty(target)) return 1;
            var index = lines[line - 1].IndexOf(target, StringComparison.Ordinal);
            return index >= 0 ? index + 1 : 1;
        }

        private static string PathPartOf(string rawTarget)
        {
            var target = (rawTarget ?? string.Empty).Trim();
            if (target.Length >= 2 && target[0] == '<' && target[^1] == '>') target = target.Substring(1, target.Length - 2);
            var hash = target.IndexOf('#');
            return hash >= 0 ? target.Substring(0, hash) : target;
        }

        private static string SafeRelative(string root, string full)
        {
            try
            {
                return WorkspaceIndexService.GetRelativePath(root, full);
            }
            catch (ArgumentException)
            {
                return full.Replace('\\', '/');
            }
        }

        private static string SafeFullPath(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return path;
            }
        }

        private static string DocumentTitle(string rel, string? text, bool isMarkdown, IReadOnlyList<DiagramAnchor> anchors)
        {
            if (text != null && isMarkdown)
            {
                foreach (var heading in MarkdownOutlineParser.Parse(text))
                {
                    if (heading.Level == 1 && !string.IsNullOrWhiteSpace(heading.Title)) return heading.Title.Trim();
                }
            }
            else if (anchors.Count > 0 && !string.IsNullOrWhiteSpace(anchors[0].Title))
            {
                return anchors[0].Title!;
            }

            return Path.GetFileNameWithoutExtension(rel);
        }

        private IReadOnlyList<DiagramAnchor> AnchorsFor(WorkspaceLinkGraph graph, string fullPath, string? text)
        {
            if (!string.IsNullOrWhiteSpace(graph.RootPath))
            {
                var rel = SafeRelative(graph.RootPath, fullPath);
                if (graph.Anchors.TryGetValue(rel, out var cached)) return cached;
            }

            return text == null ? Array.Empty<DiagramAnchor>() : DiagramIdIndex.Build(Path.GetFileName(fullPath), text, MermaidFileKinds.IsMarkdownPath(fullPath));
        }

        private string? CachedRead(string path)
        {
            var full = SafeFullPath(path);
            lock (_gate)
            {
                if (_texts.TryGetValue(full, out var cached)) return cached;
            }

            string? text;
            try
            {
                text = _readText != null ? _readText(full) : SafeRead(full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                text = null;
            }

            if (text != null && text.Length > MaxFileBytes) text = null;
            lock (_gate) _texts[full] = text;
            return text;
        }

        private static string? SafeRead(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxFileBytes) return null;
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                return null;
            }
        }

        private static int CompareDiagnostics(WorkspaceLinkDiagnostic a, WorkspaceLinkDiagnostic b)
        {
            var c = string.Compare(a.Detail.SourceRelativePath, b.Detail.SourceRelativePath, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            c = a.Detail.Line.CompareTo(b.Detail.Line);
            if (c != 0) return c;
            c = a.Detail.Column.CompareTo(b.Detail.Column);
            return c != 0 ? c : string.CompareOrdinal(a.RuleId, b.RuleId);
        }

        private sealed class InlineProgress<T> : IProgress<T>
        {
            private readonly Action<T> _report;
            public InlineProgress(Action<T> report) => _report = report;
            public void Report(T value) => _report(value);
        }

        #endregion
    }
}
