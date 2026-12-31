using System;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One entry of the Split Compare target picker (<c>CompareTargetComboBox</c>): an open tab, the
/// current reference file, or "Open reference file…". <see cref="IsSeparator"/> marks the divider
/// row placed before the Browse entry.
/// </summary>
public sealed class CompareTargetItem
{
    public CompareTargetItem(CompareTargetCandidate candidate)
    {
        Candidate = candidate ?? throw new ArgumentNullException(nameof(candidate));
    }

    private CompareTargetItem()
    {
        Candidate = new CompareTargetCandidate(string.Empty, string.Empty, CompareTargetKind.Browse);
        IsSeparator = true;
    }

    /// <summary>The divider row (not selectable in practice; selecting it is ignored).</summary>
    public static CompareTargetItem Separator() => new();

    public CompareTargetCandidate Candidate { get; }

    public bool IsSeparator { get; }

    public string DisplayName => IsSeparator ? "──────────" : Candidate.DisplayName;

    public string Detail => Candidate.Detail;

    public CompareTargetKind Kind => Candidate.Kind;

    public Guid? TabId => Candidate.TabId;

    /// <summary>Full path tooltip (or the display name for Untitled / Browse).</summary>
    public string ToolTip => string.IsNullOrEmpty(Candidate.Detail) ? DisplayName : Candidate.Detail;

    public string AccessibleName => Kind switch
    {
        CompareTargetKind.Browse => DisplayName,
        CompareTargetKind.File => $"Reference file {DisplayName}",
        _ => $"Open tab {DisplayName}"
    };

    public override string ToString() => DisplayName;
}
