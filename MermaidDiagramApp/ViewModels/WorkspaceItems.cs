using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// A folder or document in the Files sidebar tree (built from <see cref="WorkspaceTreeNode"/>).
/// </summary>
public sealed class WorkspaceTreeItem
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
