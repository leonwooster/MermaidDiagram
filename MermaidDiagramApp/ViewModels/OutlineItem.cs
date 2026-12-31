using MermaidDiagramApp.Models;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the outline sidebar: a heading plus the display values its item template binds to.
/// </summary>
public sealed class OutlineItem
{
    /// <summary>Left indentation per heading level below H1, in pixels.</summary>
    public const double IndentPerLevel = 12;

    public OutlineItem(OutlineHeading heading, int index)
    {
        Heading = heading;
        Index = index;
    }

    public OutlineHeading Heading { get; }

    /// <summary>Position of the heading in the outline (0-based).</summary>
    public int Index { get; }

    public string Title => Heading.Title;

    /// <summary>H1 = 0, H2 = 12, H3 = 24, ...</summary>
    public Thickness Indent => new((Heading.Level - 1) * IndentPerLevel, 0, 0, 0);

    /// <summary>H1 and H2 are slightly bolder so the document's structure stands out.</summary>
    public Windows.UI.Text.FontWeight Weight => Heading.Level <= 2 ? FontWeights.SemiBold : FontWeights.Normal;

    public string ToolTip => $"{Heading.Title}\nLine {Heading.LineNumber}";

    public string AccessibleName => $"Heading level {Heading.Level}: {Heading.Title}, line {Heading.LineNumber}";
}
