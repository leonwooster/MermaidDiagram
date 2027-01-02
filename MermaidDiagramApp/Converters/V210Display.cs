using System;
using System.Globalization;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Display helpers for the v2.1 Insights Dock, History bar and wiki round-trip UI (spec §7.7 R-XAML-1), used by
/// <c>ViewModels/V210Items.cs</c>, <c>MainWindow.V210*.cs</c> and <c>{x:Bind converters:V210Display.X(...)}</c> in DataTemplates.
/// Pure static methods (MainWindow.xaml must not use converters: CS1503); no WinUI types except <see cref="Visibility"/>.
/// </summary>
public static class V210Display
{
    /// <summary>Segoe Fluent glyph per lint / link severity (error E783, warning E7BA, info E946).</summary>
    public static string SeverityGlyph(LintSeverity severity) => severity switch
    {
        LintSeverity.Error => "",
        LintSeverity.Warn => "",
        LintSeverity.Info => "",
        _ => "",
    };

    /// <summary>Severity in words (colour is never the only channel, §7.1).</summary>
    public static string SeverityText(LintSeverity severity) => severity switch
    {
        LintSeverity.Error => "Error",
        LintSeverity.Warn => "Warning",
        LintSeverity.Info => "Info",
        _ => "Off",
    };

    /// <summary>Glyph per structural change: added E710, removed E738, modified E70F, unchanged E73E.</summary>
    public static string ChangeGlyph(DiagramChangeKind change) => change switch
    {
        DiagramChangeKind.Added => "",
        DiagramChangeKind.Removed => "",
        DiagramChangeKind.Modified => "",
        _ => "",
    };

    /// <summary>"+ Added" / "− Removed" / "~ Modified" / "Unchanged" (matches the renderer legend chips).</summary>
    public static string ChangeText(DiagramChangeKind change) => change switch
    {
        DiagramChangeKind.Added => "+ Added",
        DiagramChangeKind.Removed => "− Removed",
        DiagramChangeKind.Modified => "~ Modified",
        _ => "Unchanged",
    };

    /// <summary>Lower-case element kind for list rows ("node", "edge", "class member", …).</summary>
    public static string ElementKindText(StructuralElementKind kind) => kind switch
    {
        StructuralElementKind.Node => "node",
        StructuralElementKind.Edge => "edge",
        StructuralElementKind.Subgraph => "subgraph",
        StructuralElementKind.Participant => "participant",
        StructuralElementKind.Message => "message",
        StructuralElementKind.ClassMember => "class member",
        StructuralElementKind.ErAttribute => "attribute",
        StructuralElementKind.State => "state",
        _ => "element",
    };

    /// <summary>Comma-separated words for the <see cref="ElementChange"/> flags ("label, membership").</summary>
    public static string ElementChangeDetailsText(ElementChange details)
    {
        if (details == ElementChange.None) return string.Empty;
        var parts = new System.Collections.Generic.List<string>();
        if ((details & ElementChange.Label) != 0) parts.Add("label");
        if ((details & ElementChange.Shape) != 0) parts.Add("shape");
        if ((details & ElementChange.Style) != 0) parts.Add("style");
        if ((details & ElementChange.Membership) != 0) parts.Add("membership");
        if ((details & ElementChange.Endpoints) != 0) parts.Add("endpoints");
        if ((details & ElementChange.Order) != 0) parts.Add("order");
        if ((details & ElementChange.Members) != 0) parts.Add("members");
        if ((details & ElementChange.Type) != 0) parts.Add("type");
        return string.Join(", ", parts);
    }

    /// <summary>History timeline label per local-version reason ("Local version · Before auto-fix").</summary>
    public static string LocalVersionReasonText(LocalVersionReason reason) => reason switch
    {
        LocalVersionReason.Save => "Local version · Saved",
        LocalVersionReason.Manual => "Local version · Saved manually",
        LocalVersionReason.BeforeAutoFix => "Local version · Before auto-fix",
        LocalVersionReason.BeforeRestore => "Local version · Before restore",
        LocalVersionReason.BeforeWikiPull => "Local version · Before wiki pull",
        _ => "Local version",
    };

    /// <summary>Timeline glyph per version kind: commit E8F1, local version E81C, working copy / disk E70F.</summary>
    public static string VersionKindGlyph(DiagramVersionKind kind) => kind switch
    {
        DiagramVersionKind.GitCommit => "",
        DiagramVersionKind.GitRef => "",
        DiagramVersionKind.LocalVersion => "",
        _ => "",
    };

    /// <summary>Compact relative time ("just now", "5 min ago", "3 h ago", "2 days ago", else yyyy-MM-dd).</summary>
    public static string RelativeTime(DateTimeOffset when, DateTimeOffset now)
    {
        var delta = now - when;
        if (delta < TimeSpan.Zero) delta = TimeSpan.Zero;
        if (delta.TotalSeconds < 60) return "just now";
        if (delta.TotalMinutes < 60) return ((int)delta.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min ago";
        if (delta.TotalHours < 24) return ((int)delta.TotalHours).ToString(CultureInfo.InvariantCulture) + " h ago";
        if (delta.TotalDays < 2) return "yesterday";
        if (delta.TotalDays < 30) return ((int)delta.TotalDays).ToString(CultureInfo.InvariantCulture) + " days ago";
        return when.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>Health grade words: A/B "Good", C "Fair", D/F "Poor" (grade letter plus words, never colour alone).</summary>
    public static string GradeWords(char grade) => char.ToUpperInvariant(grade) switch
    {
        'A' => "Good",
        'B' => "Good",
        'C' => "Fair",
        'D' => "Poor",
        'F' => "Poor",
        _ => "Not analyzed",
    };

    /// <summary>Status-bar chip text "Health B · 84".</summary>
    public static string HealthChipText(LintHealth? health) =>
        health == null ? string.Empty : "Health " + health.Grade + " · " + health.Score.ToString(CultureInfo.InvariantCulture);

    /// <summary>Narrator text "Diagram health B, 84 of 100" (§7.8).</summary>
    public static string HealthAccessibleText(LintHealth? health) =>
        health == null ? "Diagram health not analyzed"
        : "Diagram health " + health.Grade + ", " + health.Score.ToString(CultureInfo.InvariantCulture) + " of 100";

    /// <summary>"84 / 100".</summary>
    public static string HealthScoreText(LintHealth? health) =>
        health == null ? "– / 100" : health.Score.ToString(CultureInfo.InvariantCulture) + " / 100";

    /// <summary>"32 nodes · 41 edges · 3 subgraphs · ≈5 crossings" (≈ unless the count came from the rendered layout).</summary>
    public static string MetricsText(LintGraphMetrics? m)
    {
        if (m == null) return string.Empty;
        var inv = CultureInfo.InvariantCulture;
        return m.Nodes.ToString(inv) + (m.Nodes == 1 ? " node" : " nodes")
            + " · " + m.Edges.ToString(inv) + (m.Edges == 1 ? " edge" : " edges")
            + " · " + m.Subgraphs.ToString(inv) + (m.Subgraphs == 1 ? " subgraph" : " subgraphs")
            + " · " + (m.CrossingsFromLayout ? string.Empty : "≈") + m.EstimatedCrossings.ToString(inv)
            + (m.EstimatedCrossings == 1 ? " crossing" : " crossings");
    }

    /// <summary>Category meter automation name "Structure 36 of 40".</summary>
    public static string CategoryMeterName(LintCategoryScore? score)
    {
        if (score == null) return string.Empty;
        var inv = CultureInfo.InvariantCulture;
        var remaining = System.Math.Max(0, (int)System.Math.Round(score.Weight - score.Deduction, MidpointRounding.AwayFromZero));
        return score.Category + " " + remaining.ToString(inv) + " of " + score.Weight.ToString(inv);
    }

    /// <summary>Problems row location "L42 · diagram 2".</summary>
    public static string LintLocationText(int line, int diagramIndex) =>
        "L" + line.ToString(CultureInfo.InvariantCulture) + " · diagram " + diagramIndex.ToString(CultureInfo.InvariantCulture);

    /// <summary>Links header "42 documents · 118 diagrams · 310 links · 3 broken · 1 cycle".</summary>
    public static string WorkspaceSummaryText(WorkspaceGraphSummary? s)
    {
        if (s == null) return string.Empty;
        var inv = CultureInfo.InvariantCulture;
        return s.Documents.ToString(inv) + (s.Documents == 1 ? " document" : " documents")
            + " · " + s.Diagrams.ToString(inv) + (s.Diagrams == 1 ? " diagram" : " diagrams")
            + " · " + s.Links.ToString(inv) + (s.Links == 1 ? " link" : " links")
            + " · " + s.Broken.ToString(inv) + " broken"
            + " · " + s.Cycles.ToString(inv) + (s.Cycles == 1 ? " cycle" : " cycles");
    }

    /// <summary>Status-bar chip "⚠ 3 links" (empty when nothing is broken).</summary>
    public static string LinkChipText(int broken) =>
        broken <= 0 ? string.Empty : "⚠ " + broken.ToString(CultureInfo.InvariantCulture) + (broken == 1 ? " link" : " links");

    /// <summary>Changes tab summary "+3 −1 ~2 · churn 12.5 % · stability 87.5".</summary>
    public static string DiffSummaryText(StructuralDiffMetrics? m)
    {
        if (m == null) return string.Empty;
        var inv = CultureInfo.InvariantCulture;
        return "+" + m.Added.ToString(inv) + " −" + m.Removed.ToString(inv) + " ~" + m.Modified.ToString(inv)
            + (m.Renamed > 0 ? " (" + m.Renamed.ToString(inv) + " renamed)" : string.Empty)
            + " · churn " + m.ChurnPercent.ToString("0.0", inv) + " %"
            + " · stability " + m.StabilityScore.ToString("0.0", inv);
    }

    /// <summary>Wiki drift state in words for <c>WikiSyncStateText</c>.</summary>
    public static string WikiDriftText(WikiDriftState state, string providerLabel)
    {
        var where = string.IsNullOrWhiteSpace(providerLabel) ? "the wiki" : providerLabel;
        return state switch
        {
            WikiDriftState.InSync => "Up to date",
            WikiDriftState.WikiEdited => "Edited in " + where + " since your last push",
            WikiDriftState.LocalEdited => "Changed locally since your last push",
            WikiDriftState.Converged => "Both changed identically",
            WikiDriftState.Conflict => "Changed both locally and in " + where,
            WikiDriftState.NoMetadata => "No round-trip metadata: import as a new diagram",
            WikiDriftState.Damaged => "Round-trip header is damaged: re-link to a local diagram",
            WikiDriftState.Missing => "Not on the page yet: publish to create it",
            _ => string.Empty,
        };
    }

    /// <summary>Glyph per wiki drift state (in sync E73E, conflict E7BA, pull E896, push E898, else E946).</summary>
    public static string WikiDriftGlyph(WikiDriftState state) => state switch
    {
        WikiDriftState.InSync => "",
        WikiDriftState.Converged => "",
        WikiDriftState.WikiEdited => "",
        WikiDriftState.LocalEdited => "",
        WikiDriftState.Conflict => "",
        WikiDriftState.Damaged => "",
        _ => "",
    };

    /// <summary>First 12 characters of a hash (or "–").</summary>
    public static string ShortHash(string? hash) =>
        string.IsNullOrEmpty(hash) ? "–" : (hash.Length <= 12 ? hash : hash.Substring(0, 12));

    /// <summary>Visible when <paramref name="value"/> is true (x:Bind function, no converter).</summary>
    public static Visibility VisibleWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Visible when <paramref name="value"/> is not null/empty.</summary>
    public static Visibility VisibleWhenText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
}
