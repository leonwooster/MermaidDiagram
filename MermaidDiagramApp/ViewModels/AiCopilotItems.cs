using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the AI Copilot unified diff (<c>AiDiffList</c>). Every display value is
/// pre-formatted so the DataTemplates bind plain paths only (no converters: CS1503).
/// </summary>
public sealed class AiDiffLineItem
{
    public AiDiffLineItem(DiffLine line)
    {
        Kind = line.Kind;
        Prefix = V170Display.DiffPrefix(line.Kind);
        LeftNumberText = V170Display.LineNumber(line.LeftLineNumber);
        RightNumberText = V170Display.LineNumber(line.RightLineNumber);
        Text = line.Text ?? string.Empty;
        var what = line.Kind switch
        {
            DiffLineKind.Added => "Added",
            DiffLineKind.Removed => "Removed",
            _ => "Unchanged"
        };
        var number = line.Kind == DiffLineKind.Removed ? LeftNumberText : RightNumberText;
        AccessibleName = string.IsNullOrEmpty(number) ? $"{what}: {Text}" : $"{what} line {number}: {Text}";
    }

    public DiffLineKind Kind { get; }

    public string Prefix { get; }

    public string LeftNumberText { get; }

    public string RightNumberText { get; }

    public string Text { get; }

    public string AccessibleName { get; }
}

/// <summary>A quick-prompt chip of the Copilot panel (filled in code per mode).</summary>
public sealed class AiChipItem
{
    public AiChipItem(string label, string value)
    {
        Label = label ?? string.Empty;
        Value = value ?? string.Empty;
    }

    public string Label { get; }

    /// <summary>Text appended to the prompt, or a preferred diagram type for Generate chips.</summary>
    public string Value { get; }
}

/// <summary>
/// One row of the AI Copilot side-by-side review (<c>AiSideBySideList</c> in <c>AiDiffReviewDialog</c>),
/// from <see cref="MarkdownDiffService.BuildSideBySideRows"/>: current on the left, proposed on the
/// right. Pre-formatted for plain-path x:Bind (no converters: CS1503).
/// </summary>
public sealed class AiSideBySideRowItem
{
    public AiSideBySideRowItem(SideBySideDiffRow row)
    {
        var left = row?.Left;
        var right = row?.Right;
        LeftNumberText = V170Display.LineNumber(left?.LeftLineNumber);
        RightNumberText = V170Display.LineNumber(right?.RightLineNumber);
        LeftText = left?.Text ?? string.Empty;
        RightText = right?.Text ?? string.Empty;
        var leftChanged = left?.Kind == DiffLineKind.Removed;
        var rightChanged = right?.Kind == DiffLineKind.Added;
        LeftPrefix = leftChanged ? V170Display.DiffPrefix(DiffLineKind.Removed) : string.Empty;
        RightPrefix = rightChanged ? V170Display.DiffPrefix(DiffLineKind.Added) : string.Empty;
        LeftChangedVisibility = V170Display.VisibleIf(leftChanged);
        RightChangedVisibility = V170Display.VisibleIf(rightChanged);

        var leftPart = left == null ? "no current line" : $"{(leftChanged ? "removed" : "current")} line {LeftNumberText}: {LeftText}";
        var rightPart = right == null ? "no proposed line" : $"{(rightChanged ? "added" : "proposed")} line {RightNumberText}: {RightText}";
        AccessibleName = $"{leftPart}; {rightPart}";
    }

    public string LeftNumberText { get; }

    public string RightNumberText { get; }

    public string LeftPrefix { get; }

    public string RightPrefix { get; }

    public string LeftText { get; }

    public string RightText { get; }

    public Microsoft.UI.Xaml.Visibility LeftChangedVisibility { get; }

    public Microsoft.UI.Xaml.Visibility RightChangedVisibility { get; }

    public string AccessibleName { get; }
}

/// <summary>
/// One hunk of the in-panel per-hunk review (<c>AiHunkList</c>, v2.0) from <see cref="AiDiffHunkService.Split"/>.
/// <see cref="IsAccepted"/> is two-way bound to the row's CheckBox (raises <see cref="PropertyChanged"/>);
/// the other values are pre-formatted for plain-path x:Bind (no converters: CS1503).
/// </summary>
public sealed class AiDiffHunkItem : INotifyPropertyChanged
{
    private bool _isAccepted;

    public AiDiffHunkItem(AiDiffHunk hunk, bool isAccepted = true)
    {
        Hunk = hunk ?? new AiDiffHunk(0, 1, 0, System.Array.Empty<string>(), System.Array.Empty<string>());
        _isAccepted = isAccepted;
        var removed = Hunk.Lines.Count(l => l.Kind == DiffLineKind.Removed);
        var added = Hunk.Lines.Count(l => l.Kind == DiffLineKind.Added);
        if (Hunk.Lines.Count == 0)
        {
            removed = Hunk.Removed.Count;
            added = Hunk.Added.Count;
        }
        Id = Hunk.Id;
        HeaderText = string.Format(CultureInfo.InvariantCulture, "Change {0} · line {1}", Hunk.Id + 1, Hunk.OriginalStart);
        CountsText = string.Format(CultureInfo.InvariantCulture, "+{0} −{1}", added, removed);
        RemovedText = string.Join("\n", Hunk.Lines.Count > 0
            ? Hunk.Lines.Where(l => l.Kind == DiffLineKind.Removed).Select(l => "- " + l.Text)
            : Hunk.Removed.Select(l => "- " + l));
        AddedText = string.Join("\n", Hunk.Lines.Count > 0
            ? Hunk.Lines.Where(l => l.Kind == DiffLineKind.Added).Select(l => "+ " + l.Text)
            : Hunk.Added.Select(l => "+ " + l));
        Rows = Hunk.Lines.Select(l => new AiDiffLineItem(l)).ToList();
        AccessibleName = string.Format(CultureInfo.InvariantCulture, "Change {0} at line {1}: {2} added, {3} removed",
            Hunk.Id + 1, Hunk.OriginalStart, added, removed);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AiDiffHunk Hunk { get; }

    public int Id { get; }

    /// <summary>Whether this hunk is applied by "Apply selected" (default true).</summary>
    public bool IsAccepted
    {
        get => _isAccepted;
        set
        {
            if (_isAccepted == value) return;
            _isAccepted = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAccepted)));
        }
    }

    public string HeaderText { get; }

    public string CountsText { get; }

    public string RemovedText { get; }

    public string AddedText { get; }

    /// <summary>The hunk's diff rows (unchanged lines inside a merged hunk included).</summary>
    public IReadOnlyList<AiDiffLineItem> Rows { get; }

    public string AccessibleName { get; }

    /// <summary>The ids of the accepted items (for <see cref="AiDiffHunkService.Apply"/>).</summary>
    public static IReadOnlySet<int> AcceptedIds(IEnumerable<AiDiffHunkItem>? items) =>
        new HashSet<int>((items ?? Enumerable.Empty<AiDiffHunkItem>()).Where(i => i != null && i.IsAccepted).Select(i => i.Id));
}
