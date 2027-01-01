using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the Plugin Manager list (<c>PluginListView</c>). Display values are pre-formatted for
/// plain-path x:Bind (no converters: CS1503). <see cref="IsEnabled"/> is bound two-way to the row's
/// ToggleSwitch, but its setter has no side effects: <c>PluginEnabledToggle_Toggled</c> in
/// MainWindow.Plugins.cs reads it and decides (enable, disable, or open the permission review).
/// </summary>
public sealed class PluginListItem : V180ObservableItem
{
    private bool _isEnabled;

    private PluginListItem(PluginDescriptor descriptor, bool isPackaged)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        var manifest = descriptor.Manifest;
        Key = descriptor.Key;
        Id = manifest?.Id ?? descriptor.FolderName;
        Name = string.IsNullOrWhiteSpace(manifest?.Name) ? descriptor.FolderName : manifest!.Name;
        Monogram = descriptor.IsValid ? V190Display.Monogram(Name) : "!";
        VersionText = manifest?.Version.ToString() ?? string.Empty;
        PublisherText = manifest == null
            ? "Invalid manifest"
            : string.IsNullOrEmpty(VersionText) ? manifest.Publisher : $"{VersionText} · {manifest.Publisher}";
        IsBuiltIn = descriptor.Source == PluginSource.Bundled;
        BuiltInBadgeVisibility = V190Display.VisibleIf(IsBuiltIn);
        Tier = manifest?.Tier;
        TierText = Tier == null ? string.Empty : V190Display.TierLabel(Tier.Value);
        TierGlyph = Tier == null ? string.Empty : V190Display.TierGlyph(Tier.Value);
        TierBadgeVisibility = V190Display.VisibleIf(Tier != null);
        NativeBadgeVisibility = V190Display.VisibleIf(Tier == PluginTier.Sidecar);
        WebBadgeVisibility = V190Display.VisibleIf(Tier == PluginTier.Web);
        State = descriptor.State;
        StateText = V190Display.PluginStateLabel(State);
        OkChipVisibility = V190Display.ChipVisibility(State, V190Display.ToneOk);
        WarnChipVisibility = V190Display.ChipVisibility(State, V190Display.ToneWarn);
        ErrorChipVisibility = V190Display.ChipVisibility(State, V190Display.ToneError);
        NeutralChipVisibility = V190Display.ChipVisibility(State, V190Display.ToneNeutral);
        AttentionChipVisibility = V190Display.ChipVisibility(State, V190Display.ToneAttention);
        _isEnabled = V190Display.IsOnState(State);
        CanToggle = V190Display.CanToggle(State);
        IsPackaged = isPackaged;
        AccessibleName = V190Display.PluginAccessibleName(Name, VersionText, IsBuiltIn, Tier, State);
        ToggleAutomationName = "Enable " + Name;
    }

    /// <summary>Builds a row from a discovered plugin (valid or not).</summary>
    public static PluginListItem From(PluginDescriptor descriptor, bool isPackaged) => new(descriptor, isPackaged);

    public PluginDescriptor Descriptor { get; }

    /// <summary><see cref="PluginDescriptor.Key"/>: the id, or <c>folder:&lt;path&gt;</c> for invalid manifests.</summary>
    public string Key { get; }

    public string Id { get; }

    public string Name { get; }

    public string Monogram { get; }

    public string VersionText { get; }

    /// <summary>"1.0.0 · MermaidDiagram" (caption line under the name).</summary>
    public string PublisherText { get; }

    public bool IsBuiltIn { get; }

    public Visibility BuiltInBadgeVisibility { get; }

    public PluginTier? Tier { get; }

    /// <summary>"Web" / "Native" (empty for invalid manifests).</summary>
    public string TierText { get; }

    public string TierGlyph { get; }

    public Visibility TierBadgeVisibility { get; }

    public Visibility NativeBadgeVisibility { get; }

    public Visibility WebBadgeVisibility { get; }

    public PluginState State { get; }

    public string StateText { get; }

    public Visibility OkChipVisibility { get; }

    public Visibility WarnChipVisibility { get; }

    public Visibility ErrorChipVisibility { get; }

    public Visibility NeutralChipVisibility { get; }

    public Visibility AttentionChipVisibility { get; }

    /// <summary>Two-way bound to the row toggle. No side effects here (see the class remarks).</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set => Set(ref _isEnabled, value);
    }

    public bool CanToggle { get; }

    public bool IsPackaged { get; }

    /// <summary>"draw.io Interop, version 1.0.0, built-in, web plugin, enabled".</summary>
    public string AccessibleName { get; }

    /// <summary>"Enable &lt;name&gt;" for the row ToggleSwitch.</summary>
    public string ToggleAutomationName { get; }

    public override string ToString() => AccessibleName;
}

/// <summary>One permission row (details pane and install review). High-risk rows show a critical chip.</summary>
public sealed class PluginPermissionItem
{
    public PluginPermissionItem(string permission, bool isNew = false)
    {
        Name = permission ?? string.Empty;
        var known = PluginPermissionCatalog.TryGet(Name, out var info);
        Glyph = V190Display.PermissionGlyph(Name);
        Label = known ? info.Label : Name;
        Risk = known ? info.Risk : PluginPermissionRisk.High;
        RiskText = V190Display.PermissionRiskText(Risk);
        Description = known ? $"{Name} · {RiskText}" : Name;
        HighRiskVisibility = V190Display.VisibleIf(Risk == PluginPermissionRisk.High);
        IsNew = isNew;
        NewBadgeVisibility = V190Display.VisibleIf(isNew);
        AccessibleName = Label + (Risk == PluginPermissionRisk.High ? ", high risk" : string.Empty) + (isNew ? ", new" : string.Empty);
    }

    /// <summary>High-risk first, then catalog order (install review ordering).</summary>
    public static IReadOnlyList<PluginPermissionItem> FromPermissions(IEnumerable<string>? permissions, IEnumerable<string>? added = null, bool highRiskFirst = false)
    {
        var addedSet = new HashSet<string>(added ?? Array.Empty<string>(), StringComparer.Ordinal);
        var items = (permissions ?? Array.Empty<string>())
            .Distinct(StringComparer.Ordinal)
            .Select(p => new PluginPermissionItem(p, addedSet.Contains(p)))
            .ToList();
        int Order(PluginPermissionItem i)
        {
            var index = PluginPermissionCatalog.Names.ToList().IndexOf(i.Name);
            return index < 0 ? int.MaxValue : index;
        }
        return (highRiskFirst
                ? items.OrderByDescending(i => i.Risk == PluginPermissionRisk.High).ThenBy(Order)
                : items.OrderBy(Order))
            .ToList();
    }

    public string Name { get; }

    public string Glyph { get; }

    public string Label { get; }

    public PluginPermissionRisk Risk { get; }

    /// <summary>"permission.name · High risk".</summary>
    public string Description { get; }

    public string RiskText { get; }

    public Visibility HighRiskVisibility { get; }

    public bool IsNew { get; }

    /// <summary>"New" chip in the install / re-review panel (permission added since the last grant).</summary>
    public Visibility NewBadgeVisibility { get; }

    public string AccessibleName { get; }
}

/// <summary>One "Adds" row: kind label + the item labels joined.</summary>
public sealed class PluginContributionItem
{
    public PluginContributionItem(PluginContributionKind kind, string itemsText)
    {
        Kind = kind;
        KindLabel = V190Display.ContributionKindLabel(kind);
        ItemsText = itemsText ?? string.Empty;
    }

    public static IReadOnlyList<PluginContributionItem> FromContributions(PluginContributions? contributions) =>
        V190Display.ContributionLines(contributions).Select(l => new PluginContributionItem(l.Kind, l.Items)).ToList();

    public PluginContributionKind Kind { get; }

    public string KindLabel { get; }

    public string ItemsText { get; }
}

/// <summary>One "Problems" row: severity glyph (colour via the two pre-declared icons), code + JSON path, message.</summary>
public sealed class PluginDiagnosticItem
{
    public PluginDiagnosticItem(PluginDiagnostic diagnostic)
    {
        if (diagnostic == null) throw new ArgumentNullException(nameof(diagnostic));
        IsError = diagnostic.Severity == PluginDiagnosticSeverity.Error;
        SeverityGlyph = V190Display.SeverityGlyph(diagnostic.Severity);
        CodeAndPath = string.IsNullOrEmpty(diagnostic.JsonPath) ? diagnostic.Code : $"{diagnostic.Code}  {diagnostic.JsonPath}";
        Message = diagnostic.Message ?? string.Empty;
        ErrorVisibility = V190Display.VisibleIf(IsError);
        WarningVisibility = V190Display.VisibleIf(!IsError);
        AccessibleName = (IsError ? "Error " : "Warning ") + diagnostic.Code + ": " + Message;
    }

    /// <summary>Errors first, then warnings (stable).</summary>
    public static IReadOnlyList<PluginDiagnosticItem> FromDiagnostics(IEnumerable<PluginDiagnostic>? diagnostics) =>
        (diagnostics ?? Array.Empty<PluginDiagnostic>())
            .OrderBy(d => d.Severity == PluginDiagnosticSeverity.Error ? 0 : 1)
            .Select(d => new PluginDiagnosticItem(d))
            .ToList();

    public string SeverityGlyph { get; }

    public string CodeAndPath { get; }

    public string Message { get; }

    public bool IsError { get; }

    public Visibility ErrorVisibility { get; }

    public Visibility WarningVisibility { get; }

    public string AccessibleName { get; }
}

/// <summary>
/// One declared sidecar secret (<c>sidecar.secrets[]</c>). Only the Set / Not set status is shown; the value
/// is never held by the view model (it goes from <c>PluginSecretPasswordBox</c> straight to the store).
/// </summary>
public sealed class PluginSecretItem : V180ObservableItem
{
    private bool _isSet;
    private string _statusText;

    public PluginSecretItem(string pluginId, string name, string label, bool isSet)
    {
        PluginId = pluginId ?? string.Empty;
        Name = name ?? string.Empty;
        Label = string.IsNullOrWhiteSpace(label) ? Name : label;
        _isSet = isSet;
        _statusText = V190Display.SecretStatusText(isSet);
        SetButtonName = "Set " + Label;
        ClearButtonName = "Clear " + Label;
    }

    public string PluginId { get; }

    public string Name { get; }

    public string Label { get; }

    public bool IsSet
    {
        get => _isSet;
        set
        {
            if (Set(ref _isSet, value)) StatusText = V190Display.SecretStatusText(value);
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public string SetButtonName { get; }

    public string ClearButtonName { get; }
}

/// <summary>
/// One Command Palette row (<c>CommandPaletteListView</c>, MainWindow.CommandPalette.cs). Unavailable commands
/// stay listed, dimmed, with the reason in <see cref="ReasonText"/> (spec §4.4).
/// </summary>
public sealed class CommandPaletteItem
{
    public CommandPaletteItem(string commandKey, string title, string? category, string? shortcutText, string glyph,
        bool isAvailable = true, string? unavailableReason = null, bool isRecent = false)
    {
        CommandKey = commandKey ?? string.Empty;
        Title = title ?? string.Empty;
        CategoryText = category ?? string.Empty;
        ShortcutText = shortcutText ?? string.Empty;
        ShortcutVisibility = V190Display.ShortcutVisibility(shortcutText);
        Glyph = string.IsNullOrEmpty(glyph) ? V190Display.CommandPaletteGlyph : glyph;
        IsAvailable = isAvailable;
        ReasonText = isAvailable ? string.Empty : (unavailableReason ?? "Not available right now.");
        ReasonVisibility = V190Display.VisibleIf(!isAvailable);
        ItemOpacity = isAvailable ? 1.0 : 0.5;
        IsRecent = isRecent;
        var label = string.IsNullOrEmpty(CategoryText) ? Title : CategoryText + ": " + Title;
        AccessibleName = label
            + (string.IsNullOrEmpty(ShortcutText) ? string.Empty : ", " + ShortcutText)
            + (isAvailable ? string.Empty : ", unavailable: " + ReasonText);
    }

    /// <summary>Row for a ranked <see cref="PaletteMatch"/> (plugin commands get the Plugins glyph).</summary>
    public static CommandPaletteItem From(PaletteMatch match)
    {
        if (match == null) throw new ArgumentNullException(nameof(match));
        var c = match.Command;
        return new CommandPaletteItem(c.Id, c.Title, c.Category, c.ShortcutText,
            c.IsPlugin ? V190Display.PluginsGlyph : V190Display.CommandPaletteGlyph,
            match.IsEnabled, match.DisabledReason, match.IsRecent);
    }

    public string CommandKey { get; }

    public string Title { get; }

    public string CategoryText { get; }

    public string ShortcutText { get; }

    public Visibility ShortcutVisibility { get; }

    public string Glyph { get; }

    public bool IsAvailable { get; }

    public string ReasonText { get; }

    public Visibility ReasonVisibility { get; }

    public double ItemOpacity { get; }

    public bool IsRecent { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}
