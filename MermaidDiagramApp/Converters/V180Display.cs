using System;
using System.Globalization;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Display helpers for v1.8 x:Bind <b>function bindings</b>
/// (<c>{x:Bind helpers:V180Display.PublishStateLabel(State), Mode=OneWay}</c>). MainWindow.xaml must not
/// use <c>Converter={StaticResource …}</c> in x:Bind (CS1503: Window isn't a FrameworkElement),
/// so computed display values come from these pure static methods instead. No WinUI types
/// except <see cref="Visibility"/>.
/// </summary>
public static class V180Display
{
    /// <summary>Status badge text of a publish target for the active diagram.</summary>
    public static string PublishStateLabel(PublishSyncState state) => state switch
    {
        PublishSyncState.UpToDate => "Up to date",
        PublishSyncState.OutOfSync => "Out of sync (edited)",
        PublishSyncState.Failed => "Publish failed",
        _ => "Never published"
    };

    /// <summary>Segoe Fluent glyph of the badge: check, edit, error, circle. Colour is never the only signal.</summary>
    public static string PublishStateGlyph(PublishSyncState state) => state switch
    {
        PublishSyncState.UpToDate => "",
        PublishSyncState.OutOfSync => "",
        PublishSyncState.Failed => "",
        _ => ""
    };

    public static string ProviderLabel(PublishProviderKind kind) => kind switch
    {
        PublishProviderKind.ConfluenceCloud => "Confluence Cloud",
        PublishProviderKind.ConfluenceServer => "Confluence Server/DC",
        PublishProviderKind.GitHubPullRequest => "GitHub PR",
        PublishProviderKind.Notion => "Notion",
        PublishProviderKind.JiraCloud => "Jira Cloud",
        _ => kind.ToString()
    };

    public static string RoleLabel(CoEditRole role) => role switch
    {
        CoEditRole.Host => "Host",
        CoEditRole.ReadOnlyViewer => "Viewer",
        _ => "Editor"
    };

    /// <summary>"Ln 12, Col 4"; "" when the peer hasn't reported a cursor yet (line or column below 1).</summary>
    public static string PeerCursorText(int line, int column) =>
        line < 1 || column < 1
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"Ln {line}, Col {column}");

    /// <summary>Up to two initials ("Dana Lee" → "DL", "dana" → "D"); "?" for a blank name.</summary>
    public static string PeerInitials(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var parts = name.Trim().Split(new[] { ' ', '\t', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
        var initials = string.Empty;
        foreach (var part in parts)
        {
            var first = char.IsSurrogate(part, 0) && part.Length > 1 ? part.Substring(0, 2) : part.Substring(0, 1);
            initials += first.ToUpperInvariant();
            if (initials.Length >= 2 || parts.Length == 1) break;
        }
        return initials.Length == 0 ? "?" : initials;
    }

    /// <summary>"42 icons · 3 macros" (singulars for one; "No icons" when both are zero).</summary>
    public static string IconCountText(int icons, int macros)
    {
        icons = System.Math.Max(0, icons);
        macros = System.Math.Max(0, macros);
        if (icons == 0 && macros == 0) return "No icons";
        var iconText = icons == 1 ? "1 icon" : icons.ToString(CultureInfo.InvariantCulture) + " icons";
        if (macros == 0) return iconText;
        var macroText = macros == 1 ? "1 macro" : macros.ToString(CultureInfo.InvariantCulture) + " macros";
        return iconText + " · " + macroText;
    }

    /// <summary>"depth 3" for a trail of three items (root = depth 1); "" below 1.</summary>
    public static string DepthText(int depth) =>
        depth < 1 ? string.Empty : "depth " + depth.ToString(CultureInfo.InvariantCulture);

    public static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility CollapsedIfEmpty(string? text) =>
        string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Menu/tooltip caption: the description, plus the ELK note when the preset needs ELK.</summary>
    public static string LayoutPresetCaption(LayoutPreset? preset)
    {
        if (preset == null) return string.Empty;
        if (!preset.IsAvailable) return preset.DisplayName + " (not available: ELK isn't bundled)";
        return preset.RequiresElk
            ? preset.Description + " Previewed with the built-in layout (ELK isn't bundled)."
            : preset.Description;
    }

    /// <summary>
    /// Arguments for the page's <c>setDrillBadgesVisible(visible, barVisible)</c>: Presentation Mode hides
    /// the badges and the breadcrumb bar (<c>false</c>); hiding badges otherwise keeps an active trail bar
    /// (<c>false, true</c>); otherwise <c>true</c>.
    /// </summary>
    public static string DrillBadgesPageArguments(bool showBadges, bool presenting)
    {
        if (presenting) return "false";
        return showBadges ? "true" : "false, true";
    }

    /// <summary>"K7MQ2P" → "K7M-Q2P" (typed without the dash); other input is returned upper-cased.</summary>
    public static string RoomCodeDisplay(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;
        var normalized = CoEditRoomCode.Normalize(code);
        return normalized.Length == 6 ? normalized.Substring(0, 3) + "-" + normalized.Substring(3) : normalized;
    }
}
