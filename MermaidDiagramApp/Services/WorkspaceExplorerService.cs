using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Workspace Explorer (v1.7): scans a folder for Markdown / Mermaid documents (skip list,
/// dot-folders and <c>.gitignore</c> respected), counts the diagrams of every file, extracts
/// cross-file links (Markdown inline and reference links, Mermaid <c>click</c> lines) and
/// validates them through <see cref="CrossFileLinkResolverService"/>. The tree is the existing
/// <see cref="WorkspaceIndexService.BuildTree"/> tree decorated with diagram and broken-link
/// counts. Quick Open and Search in Workspace keep using <see cref="WorkspaceIndexService.IndexFiles"/>.
/// </summary>
public sealed class WorkspaceExplorerService
{
    /// <summary>Progress is reported after every this many files found.</summary>
    public const int ProgressInterval = 50;

    /// <summary>Folders deeper than this are not entered.</summary>
    public const int MaxDepth = 256;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private const RegexOptions LinkRegexOptions = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    /// <summary>
    /// <c>[label](target "title")</c> / <c>[label](&lt;target&gt;)</c>, not an image. Label ≤ 500
    /// characters with nested brackets one level deep; target ≤ 2048.
    /// </summary>
    private static readonly Regex InlineLinkPattern = new(
        @"(?<![!\\])\[(?<label>(?:[^\[\]\r\n]|\[[^\[\]\r\n]{0,500}\]){0,500})\]\(\s{0,16}(?:<(?<angle>[^<>\r\n]{1,2048})>|(?<target>[^\s()<>]{1,2048}(?:\([^\s()<>]{0,2048}\)[^\s()<>]{0,2048})?))(?:\s{1,16}(?:""[^""\r\n]{0,500}""|'[^'\r\n]{0,500}'|\([^()\r\n]{0,500}\)))?\s{0,16}\)",
        LinkRegexOptions, RegexTimeout);

    /// <summary><c>[id]: target</c> / <c>[id]: &lt;target&gt;</c> reference definitions (not footnotes).</summary>
    private static readonly Regex ReferenceDefinitionPattern = new(
        @"^\s{0,3}\[(?<id>[^\]\^\r\n][^\]\r\n]{0,499})\]:\s{0,16}(?:<(?<angle>[^<>\r\n]{1,2048})>|(?<target>[^\s<>]{1,2048}))",
        LinkRegexOptions, RegexTimeout);

    /// <summary>Mermaid <c>click id "url"</c> / <c>click id href "url" "tooltip" _blank</c>.</summary>
    private static readonly Regex ClickPattern = new(
        @"^\s*click\s+(?<id>\S+)\s+(?:href\s+)?""(?<url>[^""]{1,2048})""(?:\s+""[^""]*"")?(?:\s+_(?:self|blank|parent|top))?\s*$",
        LinkRegexOptions, RegexTimeout);

    private static readonly string[] ExtraIgnoredDirectories = { ".vs", ".idea" };
    private static readonly HashSet<string> IgnoredDirectorySet =
        new(CodebaseMermaidGeneratorService.AlwaysSkippedDirectories.Concat(ExtraIgnoredDirectories), StringComparer.OrdinalIgnoreCase);

    private readonly ICodebaseFileSource _fileSource;
    private readonly CrossFileLinkResolverService _resolver;
    private readonly object _cacheGate = new();
    private WorkspaceExplorerSnapshot? _lastSnapshot;

    /// <summary>
    /// Directory names the Explorer never enters (case-insensitive):
    /// <see cref="CodebaseMermaidGeneratorService.AlwaysSkippedDirectories"/> plus <c>.vs</c> and <c>.idea</c>.
    /// Every dot-folder is skipped too.
    /// </summary>
    public static IReadOnlyList<string> IgnoredDirectoryNames { get; } =
        Array.AsReadOnly(CodebaseMermaidGeneratorService.AlwaysSkippedDirectories
            .Concat(ExtraIgnoredDirectories)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray());

    /// <param name="fileSource">Null uses <see cref="PhysicalCodebaseFileSource"/>.</param>
    /// <param name="resolver">Null uses a default <see cref="CrossFileLinkResolverService"/> (real file system).</param>
    public WorkspaceExplorerService(ICodebaseFileSource? fileSource = null, CrossFileLinkResolverService? resolver = null)
    {
        _fileSource = fileSource ?? new PhysicalCodebaseFileSource();
        _resolver = resolver ?? new CrossFileLinkResolverService();
    }

    /// <summary>True when the Explorer skips a directory with this name (skip list or dot-folder).</summary>
    public static bool IsIgnoredDirectoryName(string? name) =>
        !string.IsNullOrEmpty(name) && (name[0] == '.' || IgnoredDirectorySet.Contains(name));

    /// <summary>
    /// Scans <paramref name="rootPath"/> on a worker thread. Cancelling throws
    /// <see cref="OperationCanceledException"/>; any other failure (missing folder, I/O) gives an
    /// empty snapshot. <paramref name="progress"/> receives the number of files found so far.
    /// </summary>
    public Task<WorkspaceExplorerSnapshot> ScanAsync(string rootPath, WorkspaceExplorerOptions? options = null,
                                                     IProgress<int>? progress = null, CancellationToken ct = default)
    {
        return Task.Run(() => Scan(rootPath, options, progress, ct), ct);
    }

    internal WorkspaceExplorerSnapshot Scan(string rootPath, WorkspaceExplorerOptions? options, IProgress<int>? progress, CancellationToken ct)
    {
        options ??= new WorkspaceExplorerOptions();
        if (string.IsNullOrWhiteSpace(rootPath)) return Empty(rootPath ?? string.Empty);

        string root;
        try
        {
            root = Path.GetFullPath(rootPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return Empty(rootPath);
        }

        var files = new List<WorkspaceFile>();
        var skippedDirectories = 0;
        var truncated = false;
        try
        {
            var matcher = options.RespectGitIgnore
                ? GitIgnoreMatcher.ForFileSource(root, _fileSource, ignoreCase: OperatingSystem.IsWindows())
                : null;

            bool Include(string relativePath, bool isDirectory)
            {
                ct.ThrowIfCancellationRequested();
                if (isDirectory && IsIgnoredDirectoryName(LastSegment(relativePath)))
                {
                    skippedDirectories++;
                    return false;
                }
                if (matcher != null && matcher.IsIgnored(relativePath, isDirectory))
                {
                    if (isDirectory) skippedDirectories++;
                    return false;
                }
                return true;
            }

            var maxFiles = System.Math.Max(0, options.MaxFiles);
            foreach (var entry in _fileSource.Enumerate(root, Include, MaxDepth, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory) continue;
                var relative = entry.RelativePath.Replace('\\', '/');
                if (!WorkspaceIndexService.IsSupportedFile(relative)) continue;
                if (files.Count >= maxFiles)
                {
                    truncated = true;
                    break;
                }
                files.Add(new WorkspaceFile(NormalizeFullPath(entry.FullPath), relative));
                if (files.Count % ProgressInterval == 0) progress?.Report(files.Count);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"Workspace Explorer scan failed: {ex.Message}");
            return Empty(root);
        }

        progress?.Report(files.Count);
        files.Sort(CompareFiles);

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var links = new List<CrossFileLink>();
        var texts = new Dictionary<string, string>(StringComparer.FromComparison(_resolver.PathComparison));
        var skippedLarge = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var text = SafeRead(file.FullPath, options.MaxFileBytesForScan);
            if (text == null)
            {
                counts[file.RelativePath] = 0;
                skippedLarge++;
                continue;
            }

            texts[file.FullPath] = text;
            var isMarkdown = IsMarkdownPath(file.RelativePath);
            counts[file.RelativePath] = CountDiagrams(text, isMarkdown);
            links.AddRange(ExtractLinks(file.RelativePath, text, isMarkdown, options.MaxLinksPerFile));
        }

        var snapshot = new WorkspaceExplorerSnapshot(root, Array.Empty<WorkspaceTreeNode>(), files, counts, links,
            Array.Empty<BrokenLinkDiagnostic>(), skippedDirectories, truncated, DateTimeOffset.Now)
        {
            SkippedLargeFiles = skippedLarge
        };

        ct.ThrowIfCancellationRequested();
        var broken = ValidateLinks(snapshot, path => texts.TryGetValue(path, out var cached) ? cached : SafeRead(path, options.MaxFileBytesForScan), _resolver);
        snapshot = WithTree(snapshot with { BrokenLinks = broken });

        lock (_cacheGate) _lastSnapshot = snapshot;
        return snapshot;
    }

    /// <summary>
    /// Re-counts and re-links one file (after a save) and re-validates its links and the links
    /// pointing at it. <paramref name="newText"/> null means the file is gone: it is removed. Paths
    /// outside the root or of unsupported types return <paramref name="snapshot"/> unchanged. Never throws.
    /// </summary>
    public WorkspaceExplorerSnapshot UpdateFile(WorkspaceExplorerSnapshot snapshot, string fullPath, string? newText)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        try
        {
            var updated = UpdateFileCore(snapshot, fullPath, newText);
            if (!ReferenceEquals(updated, snapshot))
            {
                lock (_cacheGate)
                {
                    if (_lastSnapshot != null && string.Equals(_lastSnapshot.RootPath, snapshot.RootPath, _resolver.PathComparison)) _lastSnapshot = updated;
                }
            }
            return updated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            System.Diagnostics.Debug.WriteLine($"Workspace Explorer update failed: {ex.Message}");
            return snapshot;
        }
    }

    private WorkspaceExplorerSnapshot UpdateFileCore(WorkspaceExplorerSnapshot snapshot, string fullPath, string? newText)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(snapshot.RootPath)) return snapshot;
        var full = Path.GetFullPath(fullPath);
        if (!CrossFileLinkResolverService.IsInsideRoot(full, snapshot.RootPath, _resolver.PathComparison)) return snapshot;
        if (!WorkspaceIndexService.IsSupportedFile(full)) return snapshot;

        var relative = WorkspaceIndexService.GetRelativePath(snapshot.RootPath, full);
        var files = snapshot.Files.Where(f => !string.Equals(f.RelativePath, relative, StringComparison.OrdinalIgnoreCase)).ToList();
        var existing = snapshot.Files.FirstOrDefault(f => string.Equals(f.RelativePath, relative, StringComparison.OrdinalIgnoreCase));
        var counts = new Dictionary<string, int>(snapshot.DiagramCounts, StringComparer.OrdinalIgnoreCase);
        var links = snapshot.Links.Where(l => !string.Equals(l.SourceRelativePath, relative, StringComparison.OrdinalIgnoreCase)).ToList();

        if (newText == null)
        {
            if (existing == null) return snapshot;
            counts.Remove(relative);
        }
        else
        {
            files.Add(existing ?? new WorkspaceFile(full, relative));
            files.Sort(CompareFiles);
            var isMarkdown = IsMarkdownPath(relative);
            counts[relative] = CountDiagrams(newText, isMarkdown);
            links.AddRange(ExtractLinks(relative, newText, isMarkdown));
        }

        var updated = snapshot with { Files = files, DiagramCounts = counts, Links = links, ScannedAt = DateTimeOffset.Now };
        var defaults = new WorkspaceExplorerOptions();
        string? ReadText(string path) =>
            string.Equals(Path.GetFullPath(path), full, _resolver.PathComparison) ? newText : SafeRead(path, defaults.MaxFileBytesForScan);

        // Links to re-check: the file's own, plus every link that resolves to it.
        var recheck = new List<CrossFileLink>();
        var recheckKeys = new HashSet<(string, int, int)>();
        foreach (var link in links)
        {
            var isOwn = string.Equals(link.SourceRelativePath, relative, StringComparison.OrdinalIgnoreCase);
            if (!isOwn)
            {
                var resolution = _resolver.Resolve(link.RawTarget, SourceFullPath(updated, link.SourceRelativePath), updated.RootPath);
                if (resolution.FullPath == null || !string.Equals(resolution.FullPath, full, _resolver.PathComparison)) continue;
            }
            recheck.Add(link);
            recheckKeys.Add(LinkKey(link.SourceRelativePath, link.Line, link.Column));
        }

        var broken = snapshot.BrokenLinks
            .Where(d => !string.Equals(d.SourceRelativePath, relative, StringComparison.OrdinalIgnoreCase)
                        && !recheckKeys.Contains(LinkKey(d.SourceRelativePath, d.Line, d.Column)))
            .Concat(ValidateCore(updated, recheck, ReadText, _resolver))
            .ToList();
        broken.Sort(CompareDiagnostics);

        return WithTree(updated with { BrokenLinks = broken });
    }

    /// <summary>
    /// Broken links of <paramref name="rootPath"/>: re-validated against the last snapshot of that
    /// folder, or a fresh (synchronous) scan when there is none. Never throws.
    /// </summary>
    public IReadOnlyList<BrokenLinkDiagnostic> ValidateLinks(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return Array.Empty<BrokenLinkDiagnostic>();
        try
        {
            var root = Path.GetFullPath(rootPath);
            WorkspaceExplorerSnapshot? cached;
            lock (_cacheGate) cached = _lastSnapshot;
            if (cached != null && string.Equals(cached.RootPath, root, _resolver.PathComparison))
            {
                var defaults = new WorkspaceExplorerOptions();
                return ValidateLinks(cached, path => SafeRead(path, defaults.MaxFileBytesForScan), _resolver);
            }
            return Scan(root, null, null, CancellationToken.None).BrokenLinks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            System.Diagnostics.Debug.WriteLine($"Workspace link validation failed: {ex.Message}");
            return Array.Empty<BrokenLinkDiagnostic>();
        }
    }

    /// <summary>
    /// Validates every link of <paramref name="snapshot"/>. External URLs are skipped (no network);
    /// blocked and broken targets are reported; local targets with an anchor are read once per run
    /// (via <paramref name="readText"/>) and checked with <see cref="CrossFileLinkResolverService.ResolveAnchorLine"/>.
    /// Ordered by source path, line, column. Never throws.
    /// </summary>
    public static IReadOnlyList<BrokenLinkDiagnostic> ValidateLinks(WorkspaceExplorerSnapshot snapshot, Func<string, string?> readText,
                                                                     CrossFileLinkResolverService resolver)
    {
        if (snapshot == null || readText == null || resolver == null) return Array.Empty<BrokenLinkDiagnostic>();
        var result = ValidateCore(snapshot, snapshot.Links ?? Array.Empty<CrossFileLink>(), readText, resolver);
        result.Sort(CompareDiagnostics);
        return result;
    }

    private static List<BrokenLinkDiagnostic> ValidateCore(WorkspaceExplorerSnapshot snapshot, IEnumerable<CrossFileLink> links,
                                                           Func<string, string?> readText, CrossFileLinkResolverService resolver)
    {
        var diagnostics = new List<BrokenLinkDiagnostic>();
        var textCache = new Dictionary<string, string?>(StringComparer.FromComparison(resolver.PathComparison));

        string? Read(string path)
        {
            if (textCache.TryGetValue(path, out var cached)) return cached;
            string? text;
            try
            {
                text = readText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                text = null;
            }
            textCache[path] = text;
            return text;
        }

        foreach (var link in links)
        {
            if (link == null) continue;
            var sourceFull = SourceFullPath(snapshot, link.SourceRelativePath);
            var resolution = resolver.Resolve(link.RawTarget, sourceFull, snapshot.RootPath);

            BrokenLinkDiagnostic Diagnostic(BrokenLinkReason reason, string message) =>
                new(link.SourceRelativePath, sourceFull, link.Line, link.Column, link.RawTarget, reason, message);

            switch (resolution.Kind)
            {
                case CrossFileLinkKind.ExternalUrl:
                    continue;

                case CrossFileLinkKind.Blocked:
                    diagnostics.Add(Diagnostic(resolution.BrokenReason ?? BrokenLinkReason.BlockedScheme, resolution.Reason ?? "Blocked link"));
                    continue;

                case CrossFileLinkKind.Broken:
                    var reason = resolution.BrokenReason ?? BrokenLinkReason.InvalidPath;
                    var message = reason == BrokenLinkReason.FileNotFound
                        ? "File not found: " + PathPartOf(link.RawTarget)
                        : resolution.Reason ?? "Invalid link";
                    diagnostics.Add(Diagnostic(reason, message));
                    continue;

                case CrossFileLinkKind.LocalFile:
                case CrossFileLinkKind.AnchorOnly:
                    if (resolution.DiagramIndex == null && resolution.Line == null && string.IsNullOrEmpty(resolution.Anchor)) continue;
                    var targetPath = resolution.FullPath ?? sourceFull;
                    var text = Read(targetPath);
                    if (text == null) continue; // unreadable or too large: can't tell
                    var isMarkdown = IsMarkdownPath(targetPath);
                    if (CrossFileLinkResolverService.ResolveAnchorLine(text, isMarkdown, resolution) != null) continue;

                    var targetName = resolution.RelativePath ?? Path.GetFileName(targetPath);
                    diagnostics.Add(AnchorDiagnostic(Diagnostic, resolution, text, isMarkdown, targetName));
                    continue;
            }
        }

        return diagnostics;
    }

    private static BrokenLinkDiagnostic AnchorDiagnostic(Func<BrokenLinkReason, string, BrokenLinkDiagnostic> create, CrossFileLinkResolution resolution,
                                                         string text, bool isMarkdown, string targetName)
    {
        if (resolution.DiagramIndex is int index)
        {
            var count = MermaidElementLocator.EnumerateBlocks(text, isMarkdown).Count;
            var noun = count == 1 ? "diagram" : "diagrams";
            return create(BrokenLinkReason.DiagramNotFound, $"{targetName} has {count} {noun}; #diagram-{index + 1} doesn't exist");
        }
        if (resolution.Line is int line)
        {
            var count = MarkdownFenceScanner.SplitLines(text).Length;
            var noun = count == 1 ? "line" : "lines";
            return create(BrokenLinkReason.LineOutOfRange, $"{targetName} has {count} {noun}; #L{line} doesn't exist");
        }
        return create(BrokenLinkReason.AnchorNotFound, $"No heading '#{resolution.Anchor}' in {targetName}");
    }

    /// <summary>
    /// Filters the tree: every whitespace-separated token must appear (case-insensitive, '/' and
    /// '\' equivalent) in a file's relative path. Folders stay when a descendant matches (with only
    /// the matching descendants), or with all their children when their own path matches. An
    /// empty query returns <paramref name="tree"/> itself. Pure.
    /// </summary>
    public static IReadOnlyList<WorkspaceTreeNode> FilterTree(IReadOnlyList<WorkspaceTreeNode> tree, string? query)
    {
        if (tree == null) return Array.Empty<WorkspaceTreeNode>();
        if (string.IsNullOrWhiteSpace(query)) return tree;

        var tokens = query.Replace('\\', '/').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return tree;
        return FilterNodes(tree, tokens);
    }

    private static List<WorkspaceTreeNode> FilterNodes(IReadOnlyList<WorkspaceTreeNode> nodes, string[] tokens)
    {
        var result = new List<WorkspaceTreeNode>();
        foreach (var node in nodes)
        {
            if (node == null) continue;
            var path = (node.RelativePath ?? string.Empty).Replace('\\', '/');
            var matches = tokens.All(token => path.Contains(token, StringComparison.OrdinalIgnoreCase));
            if (!node.IsDirectory)
            {
                if (matches) result.Add(node);
                continue;
            }

            if (matches)
            {
                result.Add(node);
                continue;
            }

            var children = FilterNodes(node.Children ?? Array.Empty<WorkspaceTreeNode>(), tokens);
            if (children.Count > 0) result.Add(node with { Children = children });
        }
        return result;
    }

    /// <summary>
    /// Markdown: the number of <c>```mermaid</c> / <c>~~~mermaid</c> fences (closed or not).
    /// Mermaid file: 1 when it has a non-blank line that isn't a <c>%%</c> comment, else 0.
    /// </summary>
    public static int CountDiagrams(string? text, bool isMarkdown)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        if (isMarkdown) return MarkdownFenceScanner.Scan(text).Count(block => block.IsMermaid);

        foreach (var line in MarkdownFenceScanner.SplitLines(text))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith("%%", StringComparison.Ordinal)) return 1;
        }
        return 0;
    }

    /// <summary>
    /// The links of one document (1-based line / column of the target): Markdown inline links
    /// (not images, not in inline code or non-Mermaid fences), reference definitions, and Mermaid
    /// <c>click</c> lines inside Mermaid fences (or anywhere in a Mermaid file). Autolinks and bare
    /// URLs are not extracted. At most <paramref name="maxLinks"/> links.
    /// </summary>
    public static IReadOnlyList<CrossFileLink> ExtractLinks(string relativePath, string? text, bool isMarkdown, int maxLinks = 5_000)
    {
        var links = new List<CrossFileLink>();
        if (string.IsNullOrEmpty(text) || maxLinks <= 0) return links;
        var source = (relativePath ?? string.Empty).Replace('\\', '/');
        var lines = MarkdownFenceScanner.SplitLines(text);

        if (!isMarkdown)
        {
            for (var i = 0; i < lines.Length && links.Count < maxLinks; i++)
            {
                AddClickLink(links, source, lines[i], i + 1, 0);
            }
            return links;
        }

        // Per line: -2 = fence delimiter or non-Mermaid code, -1 = prose, n ≥ 0 = Mermaid diagram n.
        var state = new int[lines.Length];
        Array.Fill(state, -1);
        var diagramIndex = 0;
        foreach (var block in MarkdownFenceScanner.Scan(lines))
        {
            var content = block.IsMermaid ? diagramIndex++ : -2;
            for (var line = block.OpenLine; line <= block.EndLine && line <= lines.Length; line++)
            {
                var isDelimiter = line == block.OpenLine || (block.CloseLine.HasValue && line == block.CloseLine.Value);
                state[line - 1] = isDelimiter ? -2 : content;
            }
        }

        for (var i = 0; i < lines.Length && links.Count < maxLinks; i++)
        {
            var line = lines[i];
            if (state[i] >= 0)
            {
                AddClickLink(links, source, line, i + 1, state[i]);
                continue;
            }
            if (state[i] == -2 || line.IndexOf('[') < 0) continue;

            try
            {
                var reference = ReferenceDefinitionPattern.Match(line);
                if (reference.Success)
                {
                    var group = reference.Groups["angle"].Success ? reference.Groups["angle"] : reference.Groups["target"];
                    links.Add(new CrossFileLink(source, i + 1, group.Index + 1, group.Value.Trim(), CrossFileLinkSyntax.MarkdownReference));
                    continue;
                }

                var masked = MaskInlineCode(line);
                foreach (Match match in InlineLinkPattern.Matches(masked))
                {
                    if (links.Count >= maxLinks) break;
                    var group = match.Groups["angle"].Success ? match.Groups["angle"] : match.Groups["target"];
                    var target = line.Substring(group.Index, group.Length).Trim();
                    if (target.Length == 0) continue;
                    links.Add(new CrossFileLink(source, i + 1, group.Index + 1, target, CrossFileLinkSyntax.MarkdownInline));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Pathological line: skip it rather than stall the scan
            }
        }

        return links;
    }

    private static void AddClickLink(List<CrossFileLink> links, string source, string line, int lineNumber, int diagramIndex)
    {
        if (line.IndexOf("click", StringComparison.Ordinal) < 0) return;
        try
        {
            var match = ClickPattern.Match(line);
            if (!match.Success) return;
            var id = match.Groups["id"].Value;
            if (id is "call" or "callback") return;
            var url = match.Groups["url"];
            links.Add(new CrossFileLink(source, lineNumber, url.Index + 1, url.Value, CrossFileLinkSyntax.MermaidClick)
            {
                DiagramIndex = diagramIndex,
                NodeId = id
            });
        }
        catch (RegexMatchTimeoutException)
        {
        }
    }

    /// <summary>Replaces inline code spans (matching backtick runs on the line) with spaces, keeping columns.</summary>
    internal static string MaskInlineCode(string line)
    {
        if (line.IndexOf('`') < 0) return line;
        var chars = line.ToCharArray();
        var i = 0;
        while (i < chars.Length)
        {
            if (chars[i] != '`')
            {
                i++;
                continue;
            }

            var runStart = i;
            while (i < chars.Length && chars[i] == '`') i++;
            var runLength = i - runStart;

            // Find the closing run of exactly the same length
            var j = i;
            var close = -1;
            while (j < chars.Length)
            {
                if (chars[j] != '`')
                {
                    j++;
                    continue;
                }
                var closeStart = j;
                while (j < chars.Length && chars[j] == '`') j++;
                if (j - closeStart == runLength)
                {
                    close = j;
                    break;
                }
            }

            if (close < 0) continue; // unmatched run: literal backticks
            for (var k = runStart; k < close; k++) chars[k] = ' ';
            i = close;
        }
        return new string(chars);
    }

    private static WorkspaceExplorerSnapshot WithTree(WorkspaceExplorerSnapshot snapshot)
    {
        var tree = WorkspaceIndexService.BuildTree(snapshot.RootPath, snapshot.Files);
        var brokenByFile = snapshot.BrokenLinks
            .GroupBy(d => d.SourceRelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return snapshot with { Tree = Decorate(tree, snapshot.DiagramCounts, brokenByFile) };
    }

    /// <summary>Bottom-up: files get their own counts, folders the sums of their children.</summary>
    internal static IReadOnlyList<WorkspaceTreeNode> Decorate(IReadOnlyList<WorkspaceTreeNode> nodes, IReadOnlyDictionary<string, int> diagramCounts,
                                                              IReadOnlyDictionary<string, int> brokenCounts)
    {
        var result = new List<WorkspaceTreeNode>(nodes.Count);
        foreach (var node in nodes)
        {
            if (node.IsDirectory)
            {
                var children = Decorate(node.Children, diagramCounts, brokenCounts);
                result.Add(node with
                {
                    Children = children,
                    DiagramCount = children.Sum(c => c.DiagramCount),
                    BrokenLinkCount = children.Sum(c => c.BrokenLinkCount)
                });
            }
            else
            {
                result.Add(node with
                {
                    DiagramCount = diagramCounts.TryGetValue(node.RelativePath, out var diagrams) ? diagrams : 0,
                    BrokenLinkCount = brokenCounts.TryGetValue(node.RelativePath, out var broken) ? broken : 0
                });
            }
        }
        return result;
    }

    private string? SafeRead(string fullPath, long maxBytes)
    {
        try
        {
            return _fileSource.ReadText(fullPath, maxBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Canonical form of a file-source path (separators, "..") so snapshot paths compare equal to
    /// the resolver's <see cref="Path.GetFullPath(string)"/> output and to <see cref="UpdateFile"/> paths.
    /// </summary>
    private static string NormalizeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return path;
        }
    }

    private static string SourceFullPath(WorkspaceExplorerSnapshot snapshot, string relativePath)
    {
        foreach (var file in snapshot.Files)
        {
            if (string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase)) return file.FullPath;
        }
        return CodebaseMermaidGeneratorService.CombinePath(snapshot.RootPath, relativePath);
    }

    private static string PathPartOf(string rawTarget)
    {
        var target = (rawTarget ?? string.Empty).Trim();
        if (target.Length >= 2 && target[0] == '<' && target[^1] == '>') target = target.Substring(1, target.Length - 2);
        var hash = target.IndexOf('#');
        return hash >= 0 ? target.Substring(0, hash) : target;
    }

    private static bool IsMarkdownPath(string path)
    {
        var extension = Path.GetExtension(path);
        return string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase);
    }

    private static string LastSegment(string relativePath)
    {
        var path = relativePath.Replace('\\', '/').TrimEnd('/');
        var slash = path.LastIndexOf('/');
        return slash >= 0 ? path.Substring(slash + 1) : path;
    }

    private static (string, int, int) LinkKey(string source, int line, int column) => (source.ToUpperInvariant(), line, column);

    private static int CompareFiles(WorkspaceFile a, WorkspaceFile b)
    {
        var result = StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
        return result != 0 ? result : StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath);
    }

    private static int CompareDiagnostics(BrokenLinkDiagnostic a, BrokenLinkDiagnostic b)
    {
        var result = StringComparer.OrdinalIgnoreCase.Compare(a.SourceRelativePath, b.SourceRelativePath);
        if (result != 0) return result;
        result = a.Line.CompareTo(b.Line);
        return result != 0 ? result : a.Column.CompareTo(b.Column);
    }

    private static WorkspaceExplorerSnapshot Empty(string root) =>
        new(root, Array.Empty<WorkspaceTreeNode>(), Array.Empty<WorkspaceFile>(), new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
            Array.Empty<CrossFileLink>(), Array.Empty<BrokenLinkDiagnostic>(), 0, false, DateTimeOffset.Now);
}
