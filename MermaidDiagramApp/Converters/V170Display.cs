using System.Collections.Generic;
using System.Globalization;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Display helpers for v1.7 x:Bind <b>function bindings</b>
/// (<c>{x:Bind helpers:V170Display.DiagramBadge(DiagramCount), Mode=OneWay}</c>). MainWindow.xaml must not
/// use <c>Converter={StaticResource …}</c> in x:Bind (CS1503: Window isn't a FrameworkElement),
/// so computed display values come from these pure static methods instead. No WinUI types
/// except <see cref="Visibility"/>.
/// </summary>
public static class V170Display
{
    /// <summary>U+2212 MINUS SIGN, used for removed lines so it lines up with "+".</summary>
    public const string Minus = "−";

    /// <summary>"" for zero (no badge), else the count ("3").</summary>
    public static string DiagramBadge(int count) =>
        count <= 0 ? string.Empty : count.ToString(CultureInfo.InvariantCulture);

    /// <summary>Accessible name of the badge: "No diagrams", "1 diagram", "3 diagrams".</summary>
    public static string DiagramBadgeName(int count)
    {
        if (count <= 0) return "No diagrams";
        return count == 1 ? "1 diagram" : count.ToString(CultureInfo.InvariantCulture) + " diagrams";
    }

    /// <summary>Accessible name of the broken-link glyph: "1 broken link", "2 broken links" ("" for zero).</summary>
    public static string BrokenLinkName(int count)
    {
        if (count <= 0) return string.Empty;
        return count == 1 ? "1 broken link" : count.ToString(CultureInfo.InvariantCulture) + " broken links";
    }

    public static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public static string ProviderLabel(AiProviderKind kind) => kind switch
    {
        AiProviderKind.OpenAI => "OpenAI",
        AiProviderKind.Anthropic => "Anthropic",
        AiProviderKind.Gemini => "Gemini",
        AiProviderKind.Ollama => "Ollama (local)",
        _ => kind.ToString()
    };

    /// <summary>"+" added, "−" removed, " " unchanged. Colour is never the only signal.</summary>
    public static string DiffPrefix(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => Minus,
        _ => " "
    };

    /// <summary>"" when null or not positive, else the number.</summary>
    public static string LineNumber(int? line) =>
        line is int n && n > 0 ? n.ToString(CultureInfo.InvariantCulture) : string.Empty;

    public static string BrokenLinkReasonText(BrokenLinkReason reason) => reason switch
    {
        BrokenLinkReason.FileNotFound => "File not found",
        BrokenLinkReason.OutsideWorkspace => "Outside the workspace",
        BrokenLinkReason.AnchorNotFound => "Heading not found",
        BrokenLinkReason.DiagramNotFound => "Diagram not found",
        BrokenLinkReason.LineOutOfRange => "Line out of range",
        BrokenLinkReason.BlockedScheme => "Blocked link type",
        BrokenLinkReason.UnsupportedFileType => "Unsupported file type",
        BrokenLinkReason.InvalidPath => "Invalid path",
        BrokenLinkReason.DiagramIdNotFound => "Diagram id not found",
        BrokenLinkReason.AmbiguousWikiLink => "Ambiguous wiki link",
        BrokenLinkReason.CyclicReference => "Cyclic reference",
        _ => "Broken link"
    };

    /// <summary>"+2 −1 ~3" over nodes and edges; "No changes" when nothing changed.</summary>
    public static string ChangeBadges(DiagramDiffSummary? summary)
    {
        if (summary == null || !summary.HasChanges) return "No changes";
        var added = summary.AddedNodes + summary.AddedEdges;
        var removed = summary.RemovedNodes + summary.RemovedEdges;
        var modified = summary.ModifiedNodes + summary.ModifiedEdges;
        var parts = new List<string>(3);
        if (added > 0) parts.Add("+" + added.ToString(CultureInfo.InvariantCulture));
        if (removed > 0) parts.Add(Minus + removed.ToString(CultureInfo.InvariantCulture));
        if (modified > 0) parts.Add("~" + modified.ToString(CultureInfo.InvariantCulture));
        return string.Join(" ", parts);
    }

    public static string StudioKindLabel(StudioDiagramKind kind) => kind switch
    {
        StudioDiagramKind.Architecture => "Architecture",
        StudioDiagramKind.Kanban => "Kanban",
        StudioDiagramKind.Packet => "Packet",
        StudioDiagramKind.Block => "Block",
        StudioDiagramKind.Sankey => "Sankey",
        StudioDiagramKind.Timeline => "Timeline",
        _ => kind.ToString()
    };
}
