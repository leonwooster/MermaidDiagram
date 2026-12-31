using System;
using System.IO;

namespace MermaidDiagramApp.Models;

/// <summary>
/// What happened to a tab's file on disk that the user still has to decide about.
/// </summary>
public enum ExternalChangeState
{
    /// <summary>Nothing pending.</summary>
    None,

    /// <summary>The file changed on disk while the tab has unsaved edits (Reload / Keep my changes).</summary>
    Modified,

    /// <summary>The file was deleted or moved away (Save / Close tab).</summary>
    Deleted
}

public class TabState
{
    public Guid Id { get; } = Guid.NewGuid();
    public string FilePath { get; set; } = string.Empty;
    public string FileName => string.IsNullOrEmpty(FilePath)
        ? "Untitled"
        : Path.GetFileName(FilePath);
    public string EditorContent { get; set; } = string.Empty;
    public ContentType ContentType { get; set; } = ContentType.Unknown;
    public bool IsDirty { get; set; }

    /// <summary>Preview (WebView2) vertical scroll position.</summary>
    public double ScrollTop { get; set; }

    /// <summary>Preview (WebView2) horizontal scroll position.</summary>
    public double ScrollLeft { get; set; }

    /// <summary>Editor caret line (0-based) when the tab was last left; fallback for restoring the view.</summary>
    public int EditorFirstLine { get; set; }

    /// <summary>Editor vertical scroll offset (TextControlBox.VerticalScroll) when the tab was last left.</summary>
    public double EditorVerticalScroll { get; set; }

    /// <summary>
    /// SHA-256 of the file text as last read from or written to disk (see ContentHasher). A
    /// change notification whose content hashes to this value is not a new external change.
    /// </summary>
    public string? LastKnownDiskHash { get; set; }

    /// <summary>External change waiting for the user (shown as an InfoBar while the tab is active).</summary>
    public ExternalChangeState ExternalChange { get; set; }
}
