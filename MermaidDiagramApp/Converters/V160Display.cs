using System;
using System.Collections.Generic;
using System.Globalization;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Display helpers for v1.6 x:Bind <b>function bindings</b>
/// (<c>{x:Bind helpers:V160Display.StatusGlyph(Kind), Mode=OneWay}</c>). MainWindow.xaml must not
/// use <c>Converter={StaticResource …}</c> in x:Bind (CS1503: Window isn't a FrameworkElement),
/// so computed display values come from these pure static methods instead. No WinUI types
/// except <see cref="Visibility"/>.
/// </summary>
public static class V160Display
{
    /// <summary>U+2212 MINUS SIGN, used for "removed" counts so it lines up with "+".</summary>
    public const string Minus = "−";

    public const string NoDiagramChangesText = "No diagram changes";

    /// <summary>"+" added, "−" removed, "~" modified, "" unchanged. Colour is never the only signal.</summary>
    public static string StatusGlyph(DiagramChangeKind kind) => kind switch
    {
        DiagramChangeKind.Added => "+",
        DiagramChangeKind.Removed => Minus,
        DiagramChangeKind.Modified => "~",
        _ => string.Empty
    };

    public static string StatusText(DiagramChangeKind kind) => kind switch
    {
        DiagramChangeKind.Added => "Added",
        DiagramChangeKind.Removed => "Removed",
        DiagramChangeKind.Modified => "Modified",
        _ => "Unchanged"
    };

    /// <summary>"1 node", "3 nodes", "0 files" (negative counts show as 0).</summary>
    public static string CountBadge(int count, string noun)
    {
        if (count < 0) count = 0;
        var word = string.IsNullOrWhiteSpace(noun) ? "item" : noun.Trim();
        return count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? word : Pluralize(word));
    }

    public static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// "just now", "5 minutes ago", "1 hour ago", "yesterday", "3 days ago", "2 weeks ago",
    /// "4 months ago", "2 years ago". Dates in the future (clock skew) read "just now".
    /// </summary>
    public static string RelativeDate(DateTimeOffset date, DateTimeOffset now)
    {
        var elapsed = now - date;
        if (elapsed < TimeSpan.FromMinutes(1)) return "just now";
        if (elapsed < TimeSpan.FromHours(1)) return Ago((int)elapsed.TotalMinutes, "minute");
        if (elapsed < TimeSpan.FromDays(1)) return Ago((int)elapsed.TotalHours, "hour");

        var days = (int)elapsed.TotalDays;
        if (days == 1) return "yesterday";
        if (days < 7) return Ago(days, "day");
        if (days < 31) return Ago(days / 7, "week");
        if (days < 365) return Ago(System.Math.Max(1, days / 30), "month");
        return Ago(days / 365, "year");
    }

    /// <summary>Added badge: "+3 nodes, +1 edge"; empty when nothing was added.</summary>
    public static string AddedBadgeText(DiagramDiffSummary? summary) =>
        summary == null ? string.Empty : JoinCounts("+", summary.AddedNodes, summary.AddedEdges);

    /// <summary>Removed badge: "−2 nodes"; empty when nothing was removed.</summary>
    public static string RemovedBadgeText(DiagramDiffSummary? summary) =>
        summary == null ? string.Empty : JoinCounts(Minus, summary.RemovedNodes, summary.RemovedEdges);

    /// <summary>Modified badge: "~1 node, ~2 edges"; empty when nothing was modified.</summary>
    public static string ModifiedBadgeText(DiagramDiffSummary? summary) =>
        summary == null ? string.Empty : JoinCounts("~", summary.ModifiedNodes, summary.ModifiedEdges);

    /// <summary>
    /// The Added badge's text, which doubles as the neutral "No diagram changes" badge when the
    /// summary has no changes at all.
    /// </summary>
    public static string AddedOrNoChangesText(DiagramDiffSummary? summary) =>
        summary is { HasChanges: true } ? AddedBadgeText(summary) : NoDiagramChangesText;

    public static Visibility AddedBadgeVisibility(DiagramDiffSummary? summary) =>
        VisibleIf(summary is not { HasChanges: true } || summary.AddedNodes + summary.AddedEdges > 0);

    public static Visibility RemovedBadgeVisibility(DiagramDiffSummary? summary) =>
        VisibleIf(summary != null && summary.RemovedNodes + summary.RemovedEdges > 0);

    public static Visibility ModifiedBadgeVisibility(DiagramDiffSummary? summary) =>
        VisibleIf(summary != null && summary.ModifiedNodes + summary.ModifiedEdges > 0);

    /// <summary>Status bar badge: "Auto-export: PNG" / "Auto-export: PowerPoint" / "Auto-export failed".</summary>
    public static string AutoExportBadgeText(BatchExportFormat format, bool failed) =>
        failed ? "Auto-export failed" : "Auto-export: " + AutoExportFormatName(format);

    /// <summary>Short format name for the auto-export badge.</summary>
    public static string AutoExportFormatName(BatchExportFormat format) => format switch
    {
        BatchExportFormat.Deck => "Slide Deck",
        BatchExportFormat.Pptx => "PowerPoint",
        BatchExportFormat.Pack => "Markdown Pack",
        _ => format.ToString().ToUpperInvariant()
    };

    private static string JoinCounts(string sign, int nodes, int edges)
    {
        var parts = new List<string>(2);
        if (nodes > 0) parts.Add(sign + CountBadge(nodes, "node"));
        if (edges > 0) parts.Add(sign + CountBadge(edges, "edge"));
        return string.Join(", ", parts);
    }

    private static string Ago(int count, string unit) => CountBadge(System.Math.Max(1, count), unit) + " ago";

    private static string Pluralize(string word)
    {
        if (word.EndsWith("s", StringComparison.OrdinalIgnoreCase) || word.EndsWith("x", StringComparison.OrdinalIgnoreCase)
            || word.EndsWith("ch", StringComparison.OrdinalIgnoreCase) || word.EndsWith("sh", StringComparison.OrdinalIgnoreCase))
        {
            return word + "es";
        }
        if (word.Length > 1 && word.EndsWith("y", StringComparison.OrdinalIgnoreCase) && "aeiou".IndexOf(char.ToLowerInvariant(word[^2])) < 0)
        {
            return word[..^1] + "ies";
        }
        return word + "s";
    }
}
