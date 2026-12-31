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
