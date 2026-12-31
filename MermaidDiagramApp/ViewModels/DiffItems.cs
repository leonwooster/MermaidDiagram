using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the Compare with HEAD / Saved File view: a diff line, or a collapsed run of
/// unchanged lines ("⋯ 12 unchanged lines") when only the changes are shown.
/// </summary>
public sealed class DiffRowItem
{
    private DiffRowItem(DiffLine? line, int hiddenLines)
    {
        Line = line;
        HiddenLines = hiddenLines;
    }

    public DiffLine? Line { get; }

    /// <summary>Unchanged lines collapsed into this row (0 for a real line).</summary>
    public int HiddenLines { get; }

    public bool IsGap => Line == null;

    public DiffLineKind Kind => Line?.Kind ?? DiffLineKind.Unchanged;

    public string LeftNumber => Line?.LeftLineNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public string RightNumber => Line?.RightLineNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public string Marker => Kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "−",
        _ => string.Empty
    };

    public string Text => IsGap
        ? $"⋯ {HiddenLines} unchanged line{(HiddenLines == 1 ? string.Empty : "s")}"
        : Line!.Text;

    // One background / marker layer per kind so the colours come from {ThemeResource} brushes
    public Visibility AddedVisibility => Kind == DiffLineKind.Added && !IsGap ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RemovedVisibility => Kind == DiffLineKind.Removed && !IsGap ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LineVisibility => IsGap ? Visibility.Collapsed : Visibility.Visible;

    public Visibility GapVisibility => IsGap ? Visibility.Visible : Visibility.Collapsed;

    public string AccessibleName => IsGap
        ? Text
        : Kind switch
        {
            DiffLineKind.Added => $"Added line {RightNumber}: {Text}",
            DiffLineKind.Removed => $"Removed line {LeftNumber}: {Text}",
            _ => $"Line {RightNumber}: {Text}"
        };

    /// <summary>
    /// Rows for <paramref name="result"/>. With <paramref name="contextLines"/> null every line is
    /// shown; otherwise unchanged lines further than that from a change collapse into gap rows.
    /// </summary>
    public static IReadOnlyList<DiffRowItem> BuildRows(DiffResult result, int? contextLines)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));

        var lines = result.Lines;
        var rows = new List<DiffRowItem>(lines.Count);
        if (contextLines == null || !result.Summary.HasChanges)
        {
            foreach (var line in lines) rows.Add(new DiffRowItem(line, 0));
            return rows;
        }

        var context = System.Math.Max(0, contextLines.Value);
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == DiffLineKind.Unchanged) continue;
            var from = System.Math.Max(0, i - context);
            var to = System.Math.Min(lines.Count - 1, i + context);
            for (var k = from; k <= to; k++) keep[k] = true;
        }

        var hidden = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (keep[i])
            {
                if (hidden > 0)
                {
                    rows.Add(new DiffRowItem(null, hidden));
                    hidden = 0;
                }
                rows.Add(new DiffRowItem(lines[i], 0));
            }
            else
            {
                hidden++;
            }
        }
        if (hidden > 0) rows.Add(new DiffRowItem(null, hidden));
        return rows;
    }
}
