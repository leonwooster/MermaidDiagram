using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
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

    public WorkspaceTreeItem(WorkspaceTreeNode node)
    {
        Node = node ?? throw new ArgumentNullException(nameof(node));
        Children = node.Children.Select(child => new WorkspaceTreeItem(child)).ToList();
    }

    public WorkspaceTreeNode Node { get; }

    public string Name => Node.Name;

    public string FullPath => Node.FullPath;

    public string RelativePath => Node.RelativePath;

    public bool IsFolder => Node.IsDirectory;

    public IList<WorkspaceTreeItem> Children { get; }

    public string Glyph => IsFolder
        ? FolderGlyph
        : WorkspaceItemGlyphs.ForFile(Node.FullPath);

    public string AccessibleName => IsFolder ? $"Folder {Name}" : Name;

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
