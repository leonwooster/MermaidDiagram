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

/// <summary>One Search in Workspace (Ctrl+Shift+F) result row.</summary>
public sealed class WorkspaceSearchItem
{
    public WorkspaceSearchItem(WorkspaceSearchResult result)
    {
        Result = result ?? throw new ArgumentNullException(nameof(result));
    }

    public WorkspaceSearchResult Result { get; }

    /// <summary>"docs/guide.md:12:5".</summary>
    public string Location => $"{Result.RelativePath}:{Result.LineNumber}:{Result.Column}";

    public string Excerpt => Result.Excerpt;

    public string AccessibleName => $"{Result.RelativePath}, line {Result.LineNumber}: {Result.Excerpt}";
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
