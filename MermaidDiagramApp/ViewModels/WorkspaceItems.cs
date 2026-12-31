using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// A folder or document in the Files sidebar tree (built from <see cref="WorkspaceTreeNode"/>).
/// Files carry a Git status badge (M / S / U / D / R / !); folders show a dot when anything
/// below them changed. Badge properties notify, so a refresh updates the rows in place.
/// </summary>
public sealed class WorkspaceTreeItem : INotifyPropertyChanged
{
    /// <summary>Segoe Fluent Icons: Folder, Document (Markdown), Flow (Mermaid diagram).</summary>
    private const string FolderGlyph = "";
    private const string MarkdownGlyph = "";
    private const string DiagramGlyph = "";

    public WorkspaceTreeItem(WorkspaceTreeNode node) : this(node, showDiagramCounts: true)
    {
    }

    /// <param name="showDiagramCounts">Workspace.ExplorerShowDiagramCounts: false hides the diagram-count badges.</param>
    public WorkspaceTreeItem(WorkspaceTreeNode node, bool showDiagramCounts)
    {
        Node = node ?? throw new ArgumentNullException(nameof(node));
        _showDiagramCounts = showDiagramCounts;
        DiagramCount = System.Math.Max(0, node.DiagramCount);
        BrokenLinkCount = System.Math.Max(0, node.BrokenLinkCount);
        Children = node.Children.Select(child => new WorkspaceTreeItem(child, showDiagramCounts)).ToList();
    }

    private bool _showDiagramCounts;

    public WorkspaceTreeNode Node { get; }

    public string Name => Node.Name;

    public string FullPath => Node.FullPath;

    public string RelativePath => Node.RelativePath;

    public bool IsFolder => Node.IsDirectory;

    public IList<WorkspaceTreeItem> Children { get; }

    public string Glyph => IsFolder
        ? FolderGlyph
        : WorkspaceItemGlyphs.ForFile(Node.FullPath);

    public string AccessibleName
    {
        get
        {
            var name = IsFolder ? $"Folder {Name}" : Name;
            var badges = BadgeAccessibleName;
            return badges.Length == 0 ? name : $"{name}, {badges}";
        }
    }

    // ---------- Workspace Explorer badges (v1.7) ----------

    /// <summary>Mermaid diagrams in the file; for a folder, the sum over its descendants.</summary>
    public int DiagramCount { get; private set; }

    /// <summary>Broken cross-file links in the file; for a folder, the sum over its descendants.</summary>
    public int BrokenLinkCount { get; private set; }

    /// <summary>"3" (badge text); empty when there are no diagrams.</summary>
    public string DiagramCountText => V170Display.DiagramBadge(DiagramCount);

    /// <summary>The pill badge of a file with diagrams (files only).</summary>
    public Visibility DiagramBadgeVisibility =>
        V170Display.VisibleIf(_showDiagramCounts && !IsFolder && DiagramCount > 0);

    /// <summary>A folder's total, shown as plain secondary text (folders only).</summary>
    public Visibility FolderDiagramCountVisibility =>
        V170Display.VisibleIf(_showDiagramCounts && IsFolder && DiagramCount > 0);

    /// <summary>The broken-link glyph of a file (files only; folders roll up into the Broken links list).</summary>
    public Visibility BrokenLinkVisibility => V170Display.VisibleIf(!IsFolder && BrokenLinkCount > 0);

    /// <summary>"2 broken links"; empty when none.</summary>
    public string BrokenLinkAccessibleName => V170Display.BrokenLinkName(BrokenLinkCount);

    /// <summary>"3 diagrams, 2 broken links"; empty when there is nothing to announce.</summary>
    public string BadgeAccessibleName
    {
        get
        {
            var parts = new List<string>(2);
            if (DiagramCount > 0 && _showDiagramCounts) parts.Add(V170Display.DiagramBadgeName(DiagramCount));
            if (BrokenLinkCount > 0 && !IsFolder) parts.Add(V170Display.BrokenLinkName(BrokenLinkCount));
            return string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Updates the diagram and broken-link counts (an incremental Explorer update after a save) and
    /// raises PropertyChanged for every badge property. Returns true when anything changed.
    /// </summary>
    public bool ApplyCounts(int diagramCount, int brokenLinkCount)
    {
        diagramCount = System.Math.Max(0, diagramCount);
        brokenLinkCount = System.Math.Max(0, brokenLinkCount);
        if (DiagramCount == diagramCount && BrokenLinkCount == brokenLinkCount) return false;
        DiagramCount = diagramCount;
        BrokenLinkCount = brokenLinkCount;
        RaiseBadgeChanged();
        return true;
    }

    /// <summary>Shows or hides the diagram-count badges of this item and its descendants.</summary>
    public void SetShowDiagramCounts(bool show)
    {
        foreach (var child in Children) child.SetShowDiagramCounts(show);
        if (_showDiagramCounts == show) return;
        _showDiagramCounts = show;
        RaiseBadgeChanged();
    }

    private void RaiseBadgeChanged()
    {
        var handler = PropertyChanged;
        if (handler == null) return;
        foreach (var name in new[]
                 {
                     nameof(DiagramCount), nameof(BrokenLinkCount), nameof(DiagramCountText), nameof(DiagramBadgeVisibility),
                     nameof(FolderDiagramCountVisibility), nameof(BrokenLinkVisibility), nameof(BrokenLinkAccessibleName),
                     nameof(BadgeAccessibleName), nameof(AccessibleName)
                 })
        {
            handler(this, new PropertyChangedEventArgs(name));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Git state of the file (Unmodified for folders and clean files).</summary>
    public GitFileStatus GitStatus { get; private set; } = GitFileStatus.Unmodified;

    /// <summary>True for a changed file, or a folder containing one.</summary>
    public bool HasGitStatus => !string.IsNullOrEmpty(GitBadgeText);

    public string GitBadgeText { get; private set; } = string.Empty;

    public string GitStatusToolTip { get; private set; } = string.Empty;

    public GitBadgeTone GitBadgeTone { get; private set; } = GitBadgeTone.None;

    // One text layer per tone so every colour comes from a {ThemeResource} brush in the template
    public Visibility GitCautionVisibility => ToneVisibility(GitBadgeTone.Caution);
    public Visibility GitSuccessVisibility => ToneVisibility(GitBadgeTone.Success);
    public Visibility GitCriticalVisibility => ToneVisibility(GitBadgeTone.Critical);
    public Visibility GitAccentVisibility => ToneVisibility(GitBadgeTone.Accent);

    /// <summary>
    /// Applies <paramref name="status"/> to this item and its descendants. Returns true when this
    /// item (or anything under it) has changes.
    /// </summary>
    public bool ApplyGitStatus(GitWorkspaceStatus status)
    {
        if (status == null) throw new ArgumentNullException(nameof(status));

        if (IsFolder)
        {
            var anyChanged = false;
            foreach (var child in Children)
            {
                anyChanged |= child.ApplyGitStatus(status);
            }
            SetBadge(GitFileStatus.Unmodified, anyChanged ? GitStatusBadge.FolderBadge : GitStatusBadge.None);
            return anyChanged;
        }

        var fileStatus = status.GetStatus(FullPath);
        SetBadge(fileStatus, GitStatusBadge.For(fileStatus));
        return fileStatus != GitFileStatus.Unmodified;
    }

    private void SetBadge(GitFileStatus status, GitStatusBadge badge)
    {
        if (GitStatus == status && GitBadgeText == badge.Text && GitBadgeTone == badge.Tone) return;

        GitStatus = status;
        GitBadgeText = badge.Text;
        GitStatusToolTip = badge.ToolTip;
        GitBadgeTone = badge.Tone;

        var handler = PropertyChanged;
        if (handler == null) return;
        foreach (var name in new[]
                 {
                     nameof(GitStatus), nameof(GitBadgeText), nameof(GitStatusToolTip), nameof(GitBadgeTone), nameof(HasGitStatus),
                     nameof(GitCautionVisibility), nameof(GitSuccessVisibility), nameof(GitCriticalVisibility), nameof(GitAccentVisibility)
                 })
        {
            handler(this, new PropertyChangedEventArgs(name));
        }
    }

    private Visibility ToneVisibility(GitBadgeTone tone) =>
        HasGitStatus && GitBadgeTone == tone ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>All items of the tree (depth first).</summary>
    public static IEnumerable<WorkspaceTreeItem> Flatten(IEnumerable<WorkspaceTreeItem> items)
    {
        foreach (var item in items)
        {
            yield return item;
            foreach (var child in Flatten(item.Children))
            {
                yield return child;
            }
        }
    }
}

/// <summary>Theme brush family of a Git badge (mapped to ThemeResource brushes in MainWindow.xaml).</summary>
public enum GitBadgeTone
{
    None,
    Caution,
    Success,
    Critical,
    Accent
}

/// <summary>The letter, tone and tooltip shown for a Git status in the Files sidebar.</summary>
public readonly record struct GitStatusBadge(string Text, GitBadgeTone Tone, string ToolTip)
{
    public static GitStatusBadge None { get; } = new(string.Empty, GitBadgeTone.None, string.Empty);

    /// <summary>Folder containing changed files.</summary>
    public static GitStatusBadge FolderBadge { get; } = new("•", GitBadgeTone.Caution, "Contains changed files");

    public static GitStatusBadge For(GitFileStatus status) => status switch
    {
        GitFileStatus.Modified => new("M", GitBadgeTone.Caution, "Modified (not staged)"),
        GitFileStatus.StagedAndModified => new("M", GitBadgeTone.Caution, "Modified (staged, with further unstaged changes)"),
        GitFileStatus.Staged => new("S", GitBadgeTone.Success, "Staged changes"),
        GitFileStatus.Untracked => new("U", GitBadgeTone.Success, "Untracked (new file)"),
        GitFileStatus.Deleted => new("D", GitBadgeTone.Critical, "Deleted"),
        GitFileStatus.Renamed => new("R", GitBadgeTone.Accent, "Renamed or copied"),
        GitFileStatus.Conflicted => new("!", GitBadgeTone.Critical, "Merge conflict"),
        _ => None
    };
}

/// <summary>
/// One row of the Explorer's Broken links list (v1.7): "docs/architecture.md:42", the link target
/// and the reason in plain words. Clicking it opens the source file at the line.
/// </summary>
public sealed class BrokenLinkItem
{
    public BrokenLinkItem(BrokenLinkDiagnostic diagnostic)
    {
        Diagnostic = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));
    }

    public BrokenLinkDiagnostic Diagnostic { get; }

    public string FullPath => Diagnostic.SourceFullPath;

    /// <summary>1-based line of the link in its source file.</summary>
    public int Line => Diagnostic.Line;

    /// <summary>"docs/architecture.md:42".</summary>
    public string Location => $"{Diagnostic.SourceRelativePath}:{Diagnostic.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    public string Target => Diagnostic.Target ?? string.Empty;

    /// <summary>The resolver's message ("File not found: adr/0009.md"), or the reason in plain words.</summary>
    public string ReasonText => string.IsNullOrWhiteSpace(Diagnostic.Message)
        ? V170Display.BrokenLinkReasonText(Diagnostic.Reason)
        : Diagnostic.Message;

    public string AccessibleName => $"Broken link in {Location}: {Target}. {ReasonText}";

    /// <summary>"Broken links (2)"; "Broken links" when there are none.</summary>
    public static string HeaderText(int count) =>
        count > 0 ? $"Broken links ({count.ToString(System.Globalization.CultureInfo.InvariantCulture)})" : "Broken links";
}

/// <summary>One Quick Open (Ctrl+P) row.</summary>
public sealed class QuickOpenItem
{
    public QuickOpenItem(QuickOpenMatch match)
    {
        Match = match ?? throw new ArgumentNullException(nameof(match));
    }

    public QuickOpenMatch Match { get; }

    public QuickOpenCandidate Candidate => Match.Candidate;

    public string Name => Candidate.DisplayName;

    public string Detail => Candidate.IsOpenTab
        ? (string.IsNullOrEmpty(Candidate.Detail) ? "Open tab" : $"{Candidate.Detail}  •  open")
        : Candidate.Detail;

    public string Glyph => Candidate.IsOpenTab && string.IsNullOrEmpty(Candidate.FullPath)
        ? ""
        : WorkspaceItemGlyphs.ForFile(Candidate.FullPath);

    public string AccessibleName => Candidate.IsOpenTab ? $"{Name}, open tab, {Candidate.Detail}" : $"{Name}, {Candidate.Detail}";
}

/// <summary>
/// One Search in Workspace (Ctrl+Shift+F) match row: a line of a file, its line number and the
/// excerpt split around the highlighted (first) match (<see cref="WorkspaceIndexService.SplitExcerpt(WorkspaceSearchResult)"/>).
/// </summary>
public sealed class WorkspaceSearchItem
{
    public WorkspaceSearchItem(WorkspaceSearchResult result)
    {
        Result = result ?? throw new ArgumentNullException(nameof(result));
        var parts = WorkspaceIndexService.SplitExcerpt(result);
        Before = parts.Before;
        Match = parts.Match;
        After = parts.After;
    }

    public WorkspaceSearchResult Result { get; }

    /// <summary>"docs/guide.md:12:5".</summary>
    public string Location => $"{Result.RelativePath}:{Result.LineNumber}:{Result.Column}";

    public string Excerpt => Result.Excerpt;

    /// <summary>Excerpt text before the highlighted match.</summary>
    public string Before { get; }

    /// <summary>The highlighted match (SemiBold, accent text).</summary>
    public string Match { get; }

    /// <summary>Excerpt text after the highlighted match.</summary>
    public string After { get; }

    /// <summary>1-based line number shown in the gutter of the row.</summary>
    public string LineNumberText => Result.LineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string AccessibleName => Result.MatchCountOnLine > 1
        ? $"{Result.RelativePath}, line {Result.LineNumber}, {Result.MatchCountOnLine} matches: {Result.Excerpt}"
        : $"{Result.RelativePath}, line {Result.LineNumber}: {Result.Excerpt}";
}

/// <summary>
/// A file header row of the grouped Search results: name, folder, match count and an expand /
/// collapse chevron. Its match rows follow it in the flat list while it is expanded.
/// </summary>
public sealed class WorkspaceSearchFileItem : INotifyPropertyChanged
{
    /// <summary>Chevron glyphs: expanded (down) and collapsed (right).</summary>
    public const string ExpandedGlyph = "\uE70D";
    public const string CollapsedGlyph = "\uE76C";

    private bool _isExpanded = true;

    public WorkspaceSearchFileItem(string fullPath, string relativePath, IReadOnlyList<WorkspaceSearchItem> matches)
    {
        FullPath = fullPath ?? string.Empty;
        RelativePath = string.IsNullOrEmpty(relativePath) ? FullPath : relativePath;
        Matches = matches ?? Array.Empty<WorkspaceSearchItem>();
        MatchCount = Matches.Sum(m => System.Math.Max(1, m.Result.MatchCountOnLine));
    }

    public string FullPath { get; }

    public string RelativePath { get; }

    public IReadOnlyList<WorkspaceSearchItem> Matches { get; }

    /// <summary>Occurrences in the file (every match on every listed line).</summary>
    public int MatchCount { get; }

    public string Name => System.IO.Path.GetFileName(RelativePath.Replace('\\', '/').TrimEnd('/')) is { Length: > 0 } name
        ? name
        : RelativePath;

    /// <summary>The relative folder ("docs/guides"), empty at the workspace root.</summary>
    public string Folder
    {
        get
        {
            var normalized = RelativePath.Replace('\\', '/');
            var slash = normalized.LastIndexOf('/');
            return slash > 0 ? normalized.Substring(0, slash) : string.Empty;
        }
    }

    public string CountText => MatchCount.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChevronGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccessibleName)));
        }
    }

    public string ChevronGlyph => IsExpanded ? ExpandedGlyph : CollapsedGlyph;

    public string AccessibleName =>
        $"{RelativePath}, {MatchCount} {(MatchCount == 1 ? "match" : "matches")}, {(IsExpanded ? "expanded" : "collapsed")}";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Groups results (already in file order) into header rows. Files keep the order in which
    /// their first result appears.
    /// </summary>
    public static IReadOnlyList<WorkspaceSearchFileItem> Group(IEnumerable<WorkspaceSearchResult> results)
    {
        var groups = new List<WorkspaceSearchFileItem>();
        if (results == null) return groups;
        foreach (var group in results.GroupBy(r => r.FullPath, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            groups.Add(new WorkspaceSearchFileItem(first.FullPath, first.RelativePath, group.Select(r => new WorkspaceSearchItem(r)).ToList()));
        }
        return groups;
    }

    /// <summary>The flat list shown by the results ListView: each header followed by its rows when expanded.</summary>
    public static IReadOnlyList<object> Flatten(IEnumerable<WorkspaceSearchFileItem> files)
    {
        var rows = new List<object>();
        if (files == null) return rows;
        foreach (var file in files)
        {
            rows.Add(file);
            if (file.IsExpanded) rows.AddRange(file.Matches);
        }
        return rows;
    }
}

/// <summary>
/// Summary text for the Search view: "37 matches in 9 files", plus truncation, skipped and
/// timed-out notes.
/// </summary>
public static class WorkspaceSearchSummary
{
    public static string Describe(WorkspaceSearchOutcome outcome)
    {
        if (outcome == null) throw new ArgumentNullException(nameof(outcome));
        if (outcome.Results.Count == 0)
        {
            var empty = outcome.FilesSearched == 0 ? "No files to search" : "No results";
            return AppendNotes(empty, outcome);
        }

        var matches = outcome.TotalMatches > 0 ? outcome.TotalMatches : outcome.Results.Count;
        var text = $"{matches} {(matches == 1 ? "match" : "matches")} in {outcome.FilesWithMatches} {(outcome.FilesWithMatches == 1 ? "file" : "files")}";
        if (outcome.IsTruncated) text += $" · Showing first {outcome.Results.Count} matches";
        return AppendNotes(text, outcome);
    }

    private static string AppendNotes(string text, WorkspaceSearchOutcome outcome)
    {
        if (outcome.SkippedLargeFiles > 0) text += $" · {outcome.SkippedLargeFiles} large {(outcome.SkippedLargeFiles == 1 ? "file" : "files")} skipped";
        if (outcome.TimedOutFiles > 0) text += $" · {outcome.TimedOutFiles} {(outcome.TimedOutFiles == 1 ? "file" : "files")} timed out";
        return text;
    }
}

internal static class WorkspaceItemGlyphs
{
    public static string ForFile(string? path)
    {
        var extension = System.IO.Path.GetExtension(path ?? string.Empty);
        return string.Equals(extension, ".mmd", StringComparison.OrdinalIgnoreCase)
               || string.Equals(extension, ".mermaid", StringComparison.OrdinalIgnoreCase)
            ? ""
            : "";
    }
}

/// <summary>
/// Pure display and routing helpers of the Workspace Explorer (v1.7): the status line, the
/// preview navigation guard and filter-match lookup. No WinUI types.
/// </summary>
public static class WorkspaceExplorerDisplay
{
    /// <summary>
    /// "1,204 files (gitignored skipped) · 87 diagrams · indexed 2 s ago", plus truncation and
    /// large-file notes. <paramref name="now"/> is the current time.
    /// </summary>
    public static string StatusText(WorkspaceExplorerSnapshot? snapshot, DateTimeOffset now, bool respectGitIgnore)
    {
        if (snapshot == null) return string.Empty;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var files = snapshot.Files.Count;
        var diagrams = snapshot.DiagramCounts.Values.Sum();
        var text = $"{files.ToString("N0", culture)} {(files == 1 ? "file" : "files")}";
        if (respectGitIgnore) text += " (gitignored skipped)";
        text += $" · {diagrams.ToString("N0", culture)} {(diagrams == 1 ? "diagram" : "diagrams")} · indexed {Age(now - snapshot.ScannedAt)}";
        if (snapshot.Truncated) text += $" · showing the first {files.ToString("N0", culture)}";
        if (snapshot.SkippedLargeFiles > 0) text += $" · large files skipped: {snapshot.SkippedLargeFiles.ToString(culture)}";
        return text;
    }

    /// <summary>"2 s ago", "5 min ago", "3 h ago", "2 d ago" ("just now" under a second).</summary>
    public static string Age(TimeSpan age)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (age < TimeSpan.FromSeconds(1)) return "just now";
        if (age < TimeSpan.FromMinutes(1)) return ((int)age.TotalSeconds).ToString(culture) + " s ago";
        if (age < TimeSpan.FromHours(1)) return ((int)age.TotalMinutes).ToString(culture) + " min ago";
        if (age < TimeSpan.FromDays(1)) return ((int)age.TotalHours).ToString(culture) + " h ago";
        return ((int)age.TotalDays).ToString(culture) + " d ago";
    }

    /// <summary>
    /// The preview navigation guard (C7): true only for <c>https://{host}{rendererPath}</c> with any
    /// query or fragment, e.g. <c>https://appassets/UnifiedRenderer.html?mermaid=…</c>.
    /// </summary>
    public static bool IsRendererPage(string? uri, string host, string rendererPath)
    {
        if (string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        return string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
               && string.Equals(parsed.Host, host, StringComparison.OrdinalIgnoreCase)
               && string.Equals(parsed.AbsolutePath, rendererPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"https / appassets" for logs: the scheme and host only, never the path or query.</summary>
    public static string DescribeForLog(string? uri)
    {
        if (string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return "(unparsable)";
        return string.IsNullOrEmpty(parsed.Host) ? parsed.Scheme : parsed.Scheme + " / " + parsed.Host;
    }

    /// <summary>The first file (depth first) of a tree: Enter in the filter box opens it.</summary>
    public static WorkspaceTreeNode? FirstFile(IEnumerable<WorkspaceTreeNode>? nodes)
    {
        if (nodes == null) return null;
        foreach (var node in nodes)
        {
            if (!node.IsDirectory) return node;
            var inner = FirstFile(node.Children);
            if (inner != null) return inner;
        }
        return null;
    }

    /// <summary>Every node of a tree by full path (OrdinalIgnoreCase), for in-place badge updates.</summary>
    public static Dictionary<string, WorkspaceTreeNode> IndexByPath(IEnumerable<WorkspaceTreeNode>? nodes)
    {
        var map = new Dictionary<string, WorkspaceTreeNode>(StringComparer.OrdinalIgnoreCase);
        void Walk(IEnumerable<WorkspaceTreeNode> level)
        {
            foreach (var node in level)
            {
                if (!string.IsNullOrEmpty(node.FullPath)) map[node.FullPath] = node;
                Walk(node.Children);
            }
        }
        if (nodes != null) Walk(nodes);
        return map;
    }
}
