namespace MermaidDiagramApp.Models;

/// <summary>A Smart Layout preset (spec §3.2.6).</summary>
public sealed record LayoutPreset(string Id, string DisplayName, string Description,
    string? Direction,            // "TB" | "LR" | null (keep)
    string Layout,                // "dagre" | "elk"
    double NodeSpacing, double RankSpacing, double? DiagramPadding, string? Curve,
    bool RequiresElk)
{
    public bool IsAvailable { get; init; } = true;
}

public enum LayoutConfigKind { FrontMatterConfig, FrontMatterNoConfig, InitDirective, None, Unsupported }

/// <summary>Where a diagram's layout config lives. Lines are 1-based document lines (0 when absent).</summary>
public sealed record LayoutConfigLocation(LayoutConfigKind Kind, int StartLine, int EndLine, string? Reason);
