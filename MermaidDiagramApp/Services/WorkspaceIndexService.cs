using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MermaidDiagramApp.Services;

/// <summary>A document file found in the workspace folder.</summary>
/// <param name="FullPath">Absolute path.</param>
/// <param name="RelativePath">Path relative to the workspace root, with '/' separators.</param>
public sealed record WorkspaceFile(string FullPath, string RelativePath)
{
    public string Name => Path.GetFileName(FullPath);
}

/// <summary>
/// A folder or file in the workspace tree. Folders only appear if they (eventually) contain a
/// supported document; children are sorted folders-first, then alphabetically.
/// </summary>
public sealed record WorkspaceTreeNode(string Name, string FullPath, string RelativePath, bool IsDirectory, IReadOnlyList<WorkspaceTreeNode> Children)
{
    /// <summary>Workspace Explorer (v1.7): Mermaid diagrams in the file; for a folder, the sum over its descendants.</summary>
    public int DiagramCount { get; init; }

    /// <summary>Workspace Explorer (v1.7): broken cross-file links in the file; for a folder, the sum over its descendants.</summary>
    public int BrokenLinkCount { get; init; }
}

/// <summary>Something Quick Open (Ctrl+P) can offer: a workspace file and/or an open tab.</summary>
/// <param name="DisplayName">File name shown in bold.</param>
/// <param name="Detail">Relative path (or full path for files outside the workspace) shown dimmed.</param>
/// <param name="FullPath">Absolute path; empty for an Untitled tab.</param>
/// <param name="TabId">Set when the candidate is an open tab.</param>
public sealed record QuickOpenCandidate(string DisplayName, string Detail, string FullPath, Guid? TabId = null)
{
    public bool IsOpenTab => TabId.HasValue;
}

/// <summary>A ranked Quick Open match.</summary>
public sealed record QuickOpenMatch(QuickOpenCandidate Candidate, int Score);

/// <summary>One line matching a workspace search.</summary>
/// <param name="LineNumber">1-based line.</param>
/// <param name="Column">1-based column of the match within the line.</param>
/// <param name="Excerpt">The line, trimmed and shortened around the match.</param>
public sealed record WorkspaceSearchResult(string FullPath, string RelativePath, int LineNumber, int Column, int MatchLength, string Excerpt)
{
    /// <summary>How many (non-overlapping) matches the line has; the first one is highlighted.</summary>
    public int MatchCountOnLine { get; init; } = 1;

    /// <summary>
    /// 0-based start of the highlighted match within <see cref="Excerpt"/>; -1 when unknown
    /// (results built without it). See <see cref="WorkspaceIndexService.SplitExcerpt(WorkspaceSearchResult)"/>.
    /// </summary>
    public int ExcerptMatchStart { get; init; } = -1;

    /// <summary>Length of the highlighted match within <see cref="Excerpt"/> (cut where the excerpt is shortened).</summary>
    public int ExcerptMatchLength { get; init; }
}

/// <summary>Everything a workspace search found, plus why it may be incomplete.</summary>
public sealed record WorkspaceSearchOutcome(
    IReadOnlyList<WorkspaceSearchResult> Results,
    int FilesSearched,
    int FilesWithMatches,
    int SkippedLargeFiles,
    bool IsTruncated)
{
    /// <summary>Files skipped because regex matching exceeded <see cref="WorkspaceSearchQuery.RegexTimeout"/>.</summary>
    public int TimedOutFiles { get; init; }

    /// <summary>Every match on the returned lines (occurrences, not lines): "37 matches".</summary>
    public int TotalMatches { get; init; }
}

/// <summary>
/// Pure, UI-independent workspace logic for the Files sidebar, Quick Open (Ctrl+P) and
/// Search in Workspace (Ctrl+Shift+F): file discovery with ignore rules, the folder tree,
/// fuzzy ranking and full-text search. Only touches the file system through
/// <see cref="Directory"/> / <see cref="File"/> on the given root, so tests run against temp folders.
/// </summary>
public static class WorkspaceIndexService
{
    /// <summary>Document types listed in the workspace (compared case-insensitively).</summary>
    public static readonly IReadOnlyList<string> SupportedExtensions = new[] { ".md", ".markdown", ".mmd", ".mermaid" };

    /// <summary>Folders never descended into (compared case-insensitively).</summary>
    public static readonly IReadOnlyList<string> IgnoredDirectoryNames = new[] { ".git", "node_modules", "bin", "obj", ".vs" };

    /// <summary>Upper bound on indexed files so a huge folder (e.g. a drive root) can't stall the app.</summary>
    public const int DefaultMaxFiles = 20_000;

    /// <summary>Files larger than this are not searched.</summary>
    public const long DefaultMaxSearchFileBytes = 2 * 1024 * 1024;

    /// <summary>Search stops after this many matching lines.</summary>
    public const int DefaultMaxSearchResults = 500;

    /// <summary>Excerpts are shortened to about this many characters around the match.</summary>
    public const int MaxExcerptLength = 160;

    private static readonly HashSet<string> SupportedExtensionSet = new(SupportedExtensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> IgnoredDirectorySet = new(IgnoredDirectoryNames, StringComparer.OrdinalIgnoreCase);

    public static bool IsSupportedFile(string? path) =>
        !string.IsNullOrEmpty(path) && SupportedExtensionSet.Contains(Path.GetExtension(path));

    public static bool IsIgnoredDirectory(string? name) =>
        !string.IsNullOrEmpty(name) && IgnoredDirectorySet.Contains(name);

    /// <summary>Root-relative path with '/' separators ("docs/guide.md").</summary>
    public static string GetRelativePath(string rootPath, string fullPath)
    {
        var relative = Path.GetRelativePath(rootPath, fullPath);
        return relative.Replace('\\', '/');
    }

    /// <summary>
    /// Every supported document under <paramref name="rootPath"/> (recursively, skipping ignored
    /// folders, junctions / symlinked folders and unreadable folders), sorted by relative
    /// path. Returns an empty list when the folder does not exist.
    /// </summary>
    public static IReadOnlyList<WorkspaceFile> IndexFiles(string rootPath, int maxFiles = DefaultMaxFiles, CancellationToken cancellationToken = default)
    {
        var files = new List<WorkspaceFile>();
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath)) return files;

        var root = Path.GetFullPath(rootPath);
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0 && files.Count < maxFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            foreach (var file in SafeEnumerate(() => Directory.EnumerateFiles(directory)))
            {
                if (!IsSupportedFile(file)) continue;
                files.Add(new WorkspaceFile(file, GetRelativePath(root, file)));
                if (files.Count >= maxFiles) break;
            }

            foreach (var child in SafeEnumerate(() => Directory.EnumerateDirectories(directory)))
            {
                if (ShouldDescend(child)) pending.Push(child);
            }
        }

        files.Sort((a, b) => ComparePaths(a.RelativePath, b.RelativePath));
        return files;
    }

    /// <summary>
    /// The folder tree for the Files sidebar: folders first, then files, each alphabetically
    /// (case-insensitive); folders without any supported document are left out.
    /// </summary>
    public static IReadOnlyList<WorkspaceTreeNode> BuildTree(string rootPath, IReadOnlyList<WorkspaceFile> files)
    {
        if (files == null) throw new ArgumentNullException(nameof(files));
        var root = new MutableFolder(string.Empty, Path.GetFullPath(rootPath), string.Empty);

        foreach (var file in files)
        {
            var parts = file.RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            var folder = root;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (!folder.Folders.TryGetValue(parts[i], out var child))
                {
                    var relative = folder.RelativePath.Length == 0 ? parts[i] : folder.RelativePath + "/" + parts[i];
                    child = new MutableFolder(parts[i], Path.Combine(folder.FullPath, parts[i]), relative);
                    folder.Folders[parts[i]] = child;
                }
                folder = child;
            }
            folder.Files.Add(file);
        }

        return root.ToNodes();
    }

    /// <summary>
    /// Fuzzy score of <paramref name="query"/> against <paramref name="text"/>: every query
    /// character must appear in order (case-insensitive). Consecutive runs, matches at the start
    /// of words / path segments and an exact prefix score higher; gaps and long texts score
    /// lower. Returns null when the text does not match. An empty query matches with score 0.
    /// </summary>
    public static int? FuzzyScore(string? query, string? text)
    {
        if (string.IsNullOrEmpty(query)) return 0;
        if (string.IsNullOrEmpty(text)) return null;

        var q = query.Replace('\\', '/');
        var score = 0;
        var textIndex = 0;
        var previousMatch = -2;
        var firstMatch = -1;

        for (var qi = 0; qi < q.Length; qi++)
        {
            var qc = char.ToLowerInvariant(q[qi]);
            if (char.IsWhiteSpace(qc)) continue;

            var found = -1;
            // Prefer a word-start occurrence over the first occurrence when one exists before the next consecutive spot
            for (var ti = textIndex; ti < text.Length; ti++)
            {
                if (char.ToLowerInvariant(NormalizeSeparator(text[ti])) != qc) continue;
                if (found < 0) found = ti;
                if (ti == previousMatch + 1 || IsWordStart(text, ti))
                {
                    found = ti;
                    break;
                }
            }
            if (found < 0) return null;

            var consecutive = found == previousMatch + 1;
            var wordStart = IsWordStart(text, found);
            score += 10;
            if (consecutive) score += 25;                         // contiguous run
            if (wordStart) score += 15;                           // start of a word / segment
            if (found == 0) score += 25;                          // very first character
            if (text[found] == q[qi]) score += 1;                 // same case
            if (previousMatch >= 0 && !consecutive && !wordStart)
            {
                score -= System.Math.Min((found - previousMatch - 1) * 3, 15); // gap into the middle of a word
            }
            if (firstMatch < 0) firstMatch = found;

            previousMatch = found;
            textIndex = found + 1;
        }

        if (firstMatch < 0) return 0; // whitespace-only query

        if (text.StartsWith(query, StringComparison.OrdinalIgnoreCase)) score += 60;
        else if (text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) score += System.Math.Min(query.Length * 10, 40);

        score -= System.Math.Min(text.Length / 8, 15); // shorter texts win ties
        return score;
    }

    /// <summary>
    /// Ranks Quick Open candidates. File-name matches weigh more than matches spread over the
    /// relative path; open tabs get a small boost. With an empty query, open tabs come first
    /// and the rest are alphabetical. Duplicate paths (a workspace file that is also an open tab)
    /// are merged into the tab entry.
    /// </summary>
    public static IReadOnlyList<QuickOpenMatch> RankQuickOpen(string? query, IEnumerable<QuickOpenCandidate> candidates, int maxResults = 50)
    {
        if (candidates == null) throw new ArgumentNullException(nameof(candidates));

        var unique = new List<QuickOpenCandidate>();
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (candidate == null) continue;
            if (!string.IsNullOrEmpty(candidate.FullPath) && byPath.TryGetValue(candidate.FullPath, out var existing))
            {
                // Keep the open-tab flavour (it switches instead of reopening) with the workspace-relative detail
                var current = unique[existing];
                if (current.IsOpenTab && !candidate.IsOpenTab)
                {
                    unique[existing] = current with { Detail = candidate.Detail };
                }
                else if (!current.IsOpenTab && candidate.IsOpenTab)
                {
                    unique[existing] = candidate with { Detail = current.Detail };
                }
                continue;
            }
            if (!string.IsNullOrEmpty(candidate.FullPath)) byPath[candidate.FullPath] = unique.Count;
            unique.Add(candidate);
        }

        var trimmedQuery = query?.Trim() ?? string.Empty;
        var matches = new List<QuickOpenMatch>();
        foreach (var candidate in unique)
        {
            int score;
            if (trimmedQuery.Length == 0)
            {
                score = candidate.IsOpenTab ? 1 : 0;
            }
            else
            {
                var nameScore = FuzzyScore(trimmedQuery, candidate.DisplayName);
                var pathScore = FuzzyScore(trimmedQuery, candidate.Detail);
                if (nameScore == null && pathScore == null) continue;

                score = System.Math.Max(nameScore.HasValue ? nameScore.Value * 2 + 50 : int.MinValue, pathScore ?? int.MinValue);
                if (candidate.IsOpenTab) score += 5;
            }
            matches.Add(new QuickOpenMatch(candidate, score));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Candidate.Detail.Length)
            .ThenBy(m => m.Candidate.Detail, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Candidate.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(System.Math.Max(0, maxResults))
            .ToList();
    }

    /// <summary>
    /// Finds <paramref name="query"/> in one document's text. Returns every matching line once
    /// (first match on the line), with 1-based line and column numbers. Handles LF, CRLF and CR.
    /// </summary>
    public static IReadOnlyList<(int LineNumber, int Column, string LineText)> SearchText(string? text, string? query, bool caseSensitive, int maxResults = DefaultMaxSearchResults)
    {
        var results = new List<(int, int, string)>();
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query) || maxResults <= 0) return results;

        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var lineNumber = 0;
        foreach (var line in SplitLines(text))
        {
            lineNumber++;
            var index = line.IndexOf(query, comparison);
            if (index < 0) continue;

            results.Add((lineNumber, index + 1, line));
            if (results.Count >= maxResults) break;
        }
        return results;
    }

    /// <summary>
    /// Searches every file in <paramref name="files"/> for <paramref name="query"/>. Files over
    /// <paramref name="maxFileBytes"/> or unreadable files are skipped; the search stops after
    /// <paramref name="maxResults"/> matching lines (<see cref="WorkspaceSearchOutcome.IsTruncated"/>).
    /// <paramref name="readFile"/> overrides how text is read (open tabs pass their unsaved text).
    /// Plain-text search; forwards to the <see cref="WorkspaceSearchQuery"/> overload.
    /// </summary>
    public static WorkspaceSearchOutcome Search(
        IEnumerable<WorkspaceFile> files,
        string? query,
        bool caseSensitive,
        int maxResults = DefaultMaxSearchResults,
        long maxFileBytes = DefaultMaxSearchFileBytes,
        Func<WorkspaceFile, string?>? readFile = null,
        CancellationToken cancellationToken = default)
    {
        if (files == null) throw new ArgumentNullException(nameof(files));
        return Search(files, new WorkspaceSearchQuery(query ?? string.Empty, caseSensitive), maxResults, maxFileBytes, readFile, cancellationToken);
    }

    /// <summary>
    /// Searches every file in <paramref name="files"/> with <paramref name="query"/> (plain or
    /// regex, Match case, Whole word). One result per matching line, highlighting the first
    /// match; <see cref="WorkspaceSearchResult.MatchCountOnLine"/> and
    /// <see cref="WorkspaceSearchOutcome.TotalMatches"/> count every match. Files over
    /// <paramref name="maxFileBytes"/> or unreadable files are skipped; the search stops after
    /// <paramref name="maxResults"/> matching lines. For regex queries each file gets a
    /// <see cref="WorkspaceSearchQuery.RegexTimeout"/> budget in total (also enforced per match by
    /// the regex engine); a file that exceeds it contributes no results and is counted in
    /// <see cref="WorkspaceSearchOutcome.TimedOutFiles"/>. An empty or invalid query finds nothing
    /// (use <see cref="WorkspaceSearchQuery.TryCompile"/> for the message).
    /// </summary>
    public static WorkspaceSearchOutcome Search(
        IEnumerable<WorkspaceFile> files,
        WorkspaceSearchQuery query,
        int maxResults = DefaultMaxSearchResults,
        long maxFileBytes = DefaultMaxSearchFileBytes,
        Func<WorkspaceFile, string?>? readFile = null,
        CancellationToken cancellationToken = default)
    {
        if (files == null) throw new ArgumentNullException(nameof(files));

        var results = new List<WorkspaceSearchResult>();
        var searched = 0;
        var withMatches = 0;
        var skippedLarge = 0;
        var timedOut = 0;
        var totalMatches = 0;
        var truncated = false;
        if (query == null || maxResults <= 0 || !query.TryCreateMatcher(out var matcher, out _) || matcher == null)
        {
            return new WorkspaceSearchOutcome(results, 0, 0, 0, false);
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? text = readFile?.Invoke(file);
            if (text == null)
            {
                try
                {
                    var info = new FileInfo(file.FullPath);
                    if (!info.Exists) continue;
                    if (info.Length > maxFileBytes)
                    {
                        skippedLarge++;
                        continue;
                    }
                    text = File.ReadAllText(file.FullPath, Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    continue;
                }
            }
            else if (text.Length > maxFileBytes)
            {
                skippedLarge++;
                continue;
            }

            searched++;
            var fileResults = new List<WorkspaceSearchResult>();
            var fileMatches = 0;
            var fileHasMatch = false;
            var fileTruncated = false;
            var stopwatch = query.IsRegex ? System.Diagnostics.Stopwatch.StartNew() : null;

            try
            {
                var lineNumber = 0;
                foreach (var line in SplitLines(text))
                {
                    lineNumber++;
                    if (stopwatch != null && stopwatch.Elapsed > WorkspaceSearchQuery.RegexTimeout)
                    {
                        throw new System.Text.RegularExpressions.RegexMatchTimeoutException(query.Text, string.Empty, WorkspaceSearchQuery.RegexTimeout);
                    }

                    var matches = matcher.FindAll(line);
                    if (matches.Count == 0) continue;

                    fileHasMatch = true;
                    if (results.Count + fileResults.Count >= maxResults)
                    {
                        fileTruncated = true;
                        break;
                    }

                    var first = matches[0];
                    var excerpt = BuildExcerpt(line, first.Index, first.Length, out var excerptMatchStart, out var excerptMatchLength);
                    fileResults.Add(new WorkspaceSearchResult(file.FullPath, file.RelativePath, lineNumber, first.Index + 1, first.Length, excerpt)
                    {
                        MatchCountOnLine = matches.Count,
                        ExcerptMatchStart = excerptMatchStart,
                        ExcerptMatchLength = excerptMatchLength
                    });
                    fileMatches += matches.Count;
                }
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                timedOut++;
                continue;
            }

            if (fileHasMatch) withMatches++;
            results.AddRange(fileResults);
            totalMatches += fileMatches;
            if (fileTruncated)
            {
                truncated = true;
                break;
            }
        }

        return new WorkspaceSearchOutcome(results, searched, withMatches, skippedLarge, truncated)
        {
            TimedOutFiles = timedOut,
            TotalMatches = totalMatches
        };
    }

    /// <summary>
    /// Splits the excerpt of <paramref name="line"/> (as produced by <see cref="MakeExcerpt"/>,
    /// including any "…" marks) into the text before, of and after the match at
    /// <paramref name="matchIndex"/> (0-based in the untrimmed line).
    /// </summary>
    public static ExcerptParts SplitExcerpt(string? line, int matchIndex, int matchLength)
    {
        var excerpt = BuildExcerpt(line ?? string.Empty, matchIndex, matchLength, out var start, out var length);
        return Split(excerpt, start, length);
    }

    /// <summary>
    /// Splits <see cref="WorkspaceSearchResult.Excerpt"/> around the highlighted match. Results
    /// without <see cref="WorkspaceSearchResult.ExcerptMatchStart"/> show the whole excerpt as Before.
    /// </summary>
    public static ExcerptParts SplitExcerpt(WorkspaceSearchResult result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        if (result.ExcerptMatchStart < 0) return new ExcerptParts(result.Excerpt ?? string.Empty, string.Empty, string.Empty);
        return Split(result.Excerpt ?? string.Empty, result.ExcerptMatchStart, result.ExcerptMatchLength);
    }

    private static ExcerptParts Split(string excerpt, int start, int length)
    {
        var s = System.Math.Clamp(start, 0, excerpt.Length);
        var l = System.Math.Clamp(length, 0, excerpt.Length - s);
        return new ExcerptParts(excerpt.Substring(0, s), excerpt.Substring(s, l), excerpt.Substring(s + l));
    }

    /// <summary>
    /// The line trimmed of indentation and, when long, shortened to about
    /// <see cref="MaxExcerptLength"/> characters around the match (with "…" marks).
    /// </summary>
    public static string MakeExcerpt(string line, int matchIndex, int matchLength) =>
        BuildExcerpt(line, matchIndex, matchLength, out _, out _);

    /// <summary><see cref="MakeExcerpt"/> plus where the match starts within the excerpt.</summary>
    private static string BuildExcerpt(string line, int matchIndex, int matchLength, out int matchStart, out int matchLengthInExcerpt)
    {
        matchStart = 0;
        matchLengthInExcerpt = 0;
        if (string.IsNullOrEmpty(line)) return string.Empty;

        var leading = 0;
        while (leading < line.Length && char.IsWhiteSpace(line[leading])) leading++;
        var trimmed = line.Substring(leading).TrimEnd().Replace('\t', ' ');
        var index = System.Math.Max(0, matchIndex - leading);
        if (trimmed.Length <= MaxExcerptLength)
        {
            matchStart = System.Math.Min(index, trimmed.Length);
            matchLengthInExcerpt = System.Math.Clamp(matchLength, 0, trimmed.Length - matchStart);
            return trimmed;
        }

        var length = System.Math.Clamp(matchLength, 0, MaxExcerptLength);
        var start = System.Math.Max(0, index - (MaxExcerptLength - length) / 3);
        if (start + MaxExcerptLength > trimmed.Length) start = System.Math.Max(0, trimmed.Length - MaxExcerptLength);
        var excerpt = trimmed.Substring(start, System.Math.Min(MaxExcerptLength, trimmed.Length - start));

        var prefix = start > 0 ? "…" : string.Empty;
        matchStart = prefix.Length + System.Math.Clamp(index - start, 0, excerpt.Length);
        matchLengthInExcerpt = System.Math.Clamp(matchLength, 0, prefix.Length + excerpt.Length - matchStart);
        return prefix + excerpt + (start + excerpt.Length < trimmed.Length ? "…" : string.Empty);
    }

    /// <summary>Splits on CRLF, LF or CR without allocating the separators.</summary>
    public static IEnumerable<string> SplitLines(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != '\r' && c != '\n') continue;

            yield return text.Substring(start, i - start);
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        yield return text.Substring(start);
    }

    private static bool ShouldDescend(string directory)
    {
        var name = Path.GetFileName(directory);
        if (IsIgnoredDirectory(name)) return false;

        try
        {
            // Junctions / symlinked folders could loop; don't follow them
            var attributes = File.GetAttributes(directory);
            return (attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IEnumerable<string> SafeEnumerate(Func<IEnumerable<string>> enumerate)
    {
        try
        {
            // Materialize so access errors surface here instead of mid-iteration
            return enumerate().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Array.Empty<string>();
        }
    }

    private static int ComparePaths(string a, string b)
    {
        var result = StringComparer.OrdinalIgnoreCase.Compare(a, b);
        return result != 0 ? result : StringComparer.Ordinal.Compare(a, b);
    }

    private static char NormalizeSeparator(char c) => c == '\\' ? '/' : c;

    private static bool IsWordStart(string text, int index)
    {
        if (index == 0) return true;
        var previous = text[index - 1];
        if (previous is '/' or '\\' or '-' or '_' or '.' or ' ') return true;
        // camelCase boundary
        return char.IsUpper(text[index]) && char.IsLower(previous);
    }

    private sealed class MutableFolder
    {
        public MutableFolder(string name, string fullPath, string relativePath)
        {
            Name = name;
            FullPath = fullPath;
            RelativePath = relativePath;
        }

        public string Name { get; }
        public string FullPath { get; }
        public string RelativePath { get; }
        public Dictionary<string, MutableFolder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<WorkspaceFile> Files { get; } = new();

        public IReadOnlyList<WorkspaceTreeNode> ToNodes()
        {
            var nodes = new List<WorkspaceTreeNode>();
            foreach (var folder in Folders.Values.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.Ordinal))
            {
                nodes.Add(new WorkspaceTreeNode(folder.Name, folder.FullPath, folder.RelativePath, true, folder.ToNodes()));
            }
            foreach (var file in Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.Ordinal))
            {
                nodes.Add(new WorkspaceTreeNode(file.Name, file.FullPath, file.RelativePath, false, Array.Empty<WorkspaceTreeNode>()));
            }
            return nodes;
        }
    }
}
