using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Display helpers for the v1.9 Plugin Manager and Command Palette, used from x:Bind <b>function
/// bindings</b> (<c>{x:Bind converters:V190Display.PluginStateLabel(State), Mode=OneWay}</c>) and by the
/// view models in <c>ViewModels/V190Items.cs</c>. MainWindow.xaml must not use
/// <c>Converter={StaticResource …}</c> (CS1503: Window isn't a FrameworkElement), so computed display
/// values come from these pure static methods. No WinUI types except <see cref="Visibility"/>.
/// </summary>
public static class V190Display
{
    public const string ToneOk = "ok";
    public const string ToneWarn = "warn";
    public const string ToneError = "error";
    public const string ToneNeutral = "neutral";
    public const string ToneAttention = "attention";

    /// <summary>Segoe Fluent glyphs (spec §1.1 rule 3).</summary>
    public const string PluginsGlyph = "";
    public const string WebTierGlyph = "";
    public const string NativeTierGlyph = "";
    public const string BuiltInGlyph = "";
    public const string CommandPaletteGlyph = "";
    public const string ErrorGlyph = "";
    public const string WarningGlyph = "";

    /// <summary>Text of the state chip.</summary>
    public static string PluginStateLabel(PluginState state) => state switch
    {
        PluginState.Enabled => "Enabled",
        PluginState.Disabled => "Disabled",
        PluginState.NeedsReview => "Needs review",
        PluginState.Invalid => "Invalid",
        PluginState.Incompatible => "Incompatible",
        PluginState.Conflict => "Conflict",
        PluginState.BlockedByStorePolicy => "Blocked (Store edition)",
        PluginState.Faulted => "Faulted",
        PluginState.Suspended => "Suspended",
        _ => "Unknown"
    };

    /// <summary>Colour family of the state chip: <c>ok|warn|error|neutral|attention</c> (spec §1.1 table).</summary>
    public static string PluginStateTone(PluginState state) => state switch
    {
        PluginState.Enabled => ToneOk,
        PluginState.NeedsReview or PluginState.Faulted or PluginState.Conflict => ToneWarn,
        PluginState.Invalid or PluginState.Incompatible or PluginState.Suspended => ToneError,
        PluginState.BlockedByStorePolicy => ToneAttention,
        _ => ToneNeutral
    };

    /// <summary>Visible when <paramref name="state"/>'s tone is <paramref name="tone"/> (one of the pre-declared chip Borders).</summary>
    public static Visibility ChipVisibility(PluginState state, string tone) =>
        string.Equals(PluginStateTone(state), tone, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>States listed under the "Problems" filter and counted by the toolbar badge logic.</summary>
    public static bool IsProblemState(PluginState state) => state is PluginState.Invalid or PluginState.Incompatible
        or PluginState.Conflict or PluginState.Faulted or PluginState.Suspended or PluginState.NeedsReview
        or PluginState.BlockedByStorePolicy;

    /// <summary>The enable toggle is on for running states (Faulted/Suspended still count as "on", spec §3.1).</summary>
    public static bool IsOnState(PluginState state) => state is PluginState.Enabled or PluginState.Faulted or PluginState.Suspended;

    /// <summary>The toggle can be used: not for Invalid, Incompatible, Conflict or Store-blocked plugins.</summary>
    public static bool CanToggle(PluginState state) => state is PluginState.Enabled or PluginState.Disabled
        or PluginState.NeedsReview or PluginState.Faulted or PluginState.Suspended;

    public static string TierLabel(PluginTier tier) => tier == PluginTier.Sidecar ? "Native" : "Web";

    public static string TierBadgeText(PluginTier tier) => tier == PluginTier.Sidecar ? "Native plugin" : "Web plugin";

    public static string TierGlyph(PluginTier tier) => tier == PluginTier.Sidecar ? NativeTierGlyph : WebTierGlyph;

    public static string SourceLabel(PluginSource source) => source == PluginSource.Bundled ? "Built-in" : "Installed";

    /// <summary>Two characters for the monogram tile: the initials of the first two words, else the first two letters.</summary>
    public static string Monogram(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var words = name.Split(new[] { ' ', '-', '_', '/', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()))
            .Where(w => w.Length > 0)
            .ToList();
        if (words.Count == 0) return "?";
        if (words.Count == 1)
        {
            var word = words[0];
            return word.Length == 1 ? word.ToUpperInvariant() : char.ToUpperInvariant(word[0]) + word.Substring(1, 1);
        }
        return string.Concat(words[0][0], words[1][0]);
    }

    /// <summary>Glyph per permission (the label is always next to it, so the glyph is decoration only).</summary>
    public static string PermissionGlyph(string? permission) => permission switch
    {
        PluginPermissionCatalog.DocumentRead => "",      // Document
        PluginPermissionCatalog.DocumentWrite => "",     // Edit
        PluginPermissionCatalog.FilesImport => "",       // OpenFile
        PluginPermissionCatalog.FilesExport => "",       // Save
        PluginPermissionCatalog.ClipboardWrite => "",    // Copy
        PluginPermissionCatalog.UiNotify => "",          // Ringer
        PluginPermissionCatalog.UiOverlay => "",         // RedEye
        PluginPermissionCatalog.UiTheme => "",           // Color
        PluginPermissionCatalog.UiIconPack => "",        // Picture
        PluginPermissionCatalog.Storage => "",           // HardDrive
        PluginPermissionCatalog.HostDrawio => "",        // Preview link
        PluginPermissionCatalog.FsWorkspaceRead => "",   // Folder
        PluginPermissionCatalog.FsWorkspaceWrite => "",  // NewFolder
        PluginPermissionCatalog.NetworkMediated => "",   // Globe
        PluginPermissionCatalog.Secrets => "",           // Lock
        _ => ""                                          // Info
    };

    public static string PermissionRiskText(PluginPermissionRisk risk) => risk switch
    {
        PluginPermissionRisk.High => "High risk",
        PluginPermissionRisk.Medium => "Medium risk",
        _ => "Low risk"
    };

    /// <summary>The user-facing label of a permission (falls back to the raw name for unknown ones).</summary>
    public static string PermissionLabel(string? permission) =>
        PluginPermissionCatalog.TryGet(permission, out var info) ? info.Label : (permission ?? string.Empty);

    public static string ContributionKindLabel(PluginContributionKind kind) => kind switch
    {
        PluginContributionKind.Importer => "Importers",
        PluginContributionKind.Exporter => "Exporters",
        PluginContributionKind.Linter => "Linters",
        PluginContributionKind.Theme => "Themes",
        PluginContributionKind.IconPack => "Icon packs",
        PluginContributionKind.Command => "Commands",
        _ => "Overlays"
    };

    /// <summary>One line per contribution kind, e.g. "draw.io Diagram (.drawio, .drawio.svg)" for importers.</summary>
    public static IReadOnlyList<(PluginContributionKind Kind, string Items)> ContributionLines(PluginContributions? contributions)
    {
        var lines = new List<(PluginContributionKind, string)>();
        if (contributions == null) return lines;
        void Add(PluginContributionKind kind, IEnumerable<string> items)
        {
            var list = items.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (list.Count > 0) lines.Add((kind, string.Join(" · ", list)));
        }
        Add(PluginContributionKind.Importer, contributions.Importers.Select(i => $"{i.Label} ({string.Join(", ", i.Extensions)})"));
        Add(PluginContributionKind.Exporter, contributions.Exporters.Select(e => $"{e.Label} ({e.Extension})"));
        Add(PluginContributionKind.Linter, contributions.Linters.Select(l => l.Label));
        Add(PluginContributionKind.Theme, contributions.Themes.Select(t => t.Label));
        Add(PluginContributionKind.IconPack, contributions.IconPacks.Select(p => p.Label));
        Add(PluginContributionKind.Command, contributions.Commands.Select(c => c.Title));
        Add(PluginContributionKind.Overlay, contributions.Overlays.Select(o => o.Label));
        return lines;
    }

    /// <summary>Short summary, e.g. "1 importer, 2 exporters, 4 commands" ("Nothing" for an empty plugin).</summary>
    public static string ContributionSummary(PluginContributions? contributions)
    {
        if (contributions == null) return "Nothing";
        var parts = new List<string>();
        void Add(int count, string singular, string plural)
        {
            if (count > 0) parts.Add(count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? singular : plural));
        }
        Add(contributions.Importers.Count, "importer", "importers");
        Add(contributions.Exporters.Count, "exporter", "exporters");
        Add(contributions.Linters.Count, "linter", "linters");
        Add(contributions.Themes.Count, "theme", "themes");
        Add(contributions.IconPacks.Count, "icon pack", "icon packs");
        Add(contributions.Commands.Count, "command", "commands");
        Add(contributions.Overlays.Count, "overlay", "overlays");
        return parts.Count == 0 ? "Nothing" : string.Join(", ", parts);
    }

    /// <summary>Fault line of the details pane ("Stopped after 3 errors…" when suspended, else the last fault code + time).</summary>
    public static string FaultSummary(PluginState state, IReadOnlyList<PluginFaultRecord>? faults, TimeZoneInfo? zone = null)
    {
        if (state == PluginState.Suspended) return PluginRuntimeCoordinator.SuspendedMessage;
        var last = faults?.OrderBy(f => f.Utc).LastOrDefault();
        if (last == null) return state == PluginState.Faulted ? "The last run failed. It will be retried on next use." : string.Empty;
        var local = TimeZoneInfo.ConvertTime(last.Utc, zone ?? TimeZoneInfo.Local);
        return $"Last error: {last.Code} at {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }

    /// <summary>"draw.io Interop, version 1.0.0, built-in, web plugin, enabled".</summary>
    public static string PluginAccessibleName(string? name, string? version, bool isBuiltIn, PluginTier? tier, PluginState state)
    {
        var sb = new StringBuilder(string.IsNullOrWhiteSpace(name) ? "Unnamed plugin" : name.Trim());
        if (!string.IsNullOrWhiteSpace(version)) sb.Append(", version ").Append(version);
        sb.Append(isBuiltIn ? ", built-in" : ", installed");
        if (tier != null) sb.Append(", ").Append(tier == PluginTier.Sidecar ? "native plugin" : "web plugin");
        sb.Append(", ").Append(PluginStateLabel(state).ToLowerInvariant());
        return sb.ToString();
    }

    public static string EditionLabel(bool isPackaged) => isPackaged ? "Microsoft Store edition" : "Standalone edition";

    public static string SeverityGlyph(PluginDiagnosticSeverity severity) =>
        severity == PluginDiagnosticSeverity.Error ? ErrorGlyph : WarningGlyph;

    public static string SecretStatusText(bool isSet) => isSet ? "Set" : "Not set";

    /// <summary>Location line of the details pane.</summary>
    public static string LocationText(PluginSource source, string? folderPath) =>
        source == PluginSource.Bundled ? "Built in (read-only)" : (folderPath ?? string.Empty);

    public static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility CollapsedIf(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>True when <paramref name="descriptor"/> belongs to the list filter (<c>all|enabled|builtin|installed|problems</c>).</summary>
    public static bool MatchesFilter(PluginDescriptor descriptor, string? filter)
    {
        if (descriptor == null) return false;
        return (filter ?? PluginSettingsService.DefaultManagerFilter) switch
        {
            "enabled" => IsOnState(descriptor.State),
            "builtin" => descriptor.Source == PluginSource.Bundled,
            "installed" => descriptor.Source == PluginSource.User,
            "problems" => IsProblemState(descriptor.State),
            _ => true
        };
    }

    /// <summary>Case-insensitive search over name, id, publisher and description.</summary>
    public static bool MatchesSearch(PluginDescriptor descriptor, string? query)
    {
        if (descriptor == null) return false;
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        var m = descriptor.Manifest;
        bool Has(string? s) => !string.IsNullOrEmpty(s) && s.Contains(q, StringComparison.OrdinalIgnoreCase);
        return Has(m?.Name) || Has(m?.Id) || Has(m?.Publisher) || Has(m?.Description) || Has(descriptor.FolderName);
    }

    /// <summary>Empty-state text for a filter.</summary>
    public static string EmptyStateText(string? filter) => filter == "installed"
        ? "You haven't installed any plugins yet. Plugins add importers, exporters, linters, themes, icon packs and commands."
        : "No plugins match this filter.";

    /// <summary>Shortcut column of a palette row: collapsed when there is no shortcut.</summary>
    public static Visibility ShortcutVisibility(string? shortcutText) => VisibleIf(!string.IsNullOrWhiteSpace(shortcutText));
}
