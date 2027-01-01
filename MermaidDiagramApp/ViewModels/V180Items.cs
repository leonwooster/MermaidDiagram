using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace MermaidDiagramApp.ViewModels;

/// <summary>The three tabs of the right-docked v1.8 Tool Drawer (<c>ToolDrawerSelectorBar</c>).</summary>
public enum ToolDrawerTab { Style, Icons, Publish }

/// <summary>Base for the live v1.8 items (property change notification only).</summary>
public abstract class V180ObservableItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One tile of the Icons tab grid (<c>IconGrid</c>). Display values are pre-formatted for plain-path
/// x:Bind (no converters: CS1503). <see cref="Thumbnail"/> is set on the UI thread from the sanitized
/// catalog SVG (an <c>SvgImageSource</c>); until then the tile shows <see cref="FallbackGlyph"/>.
/// </summary>
public sealed class IconTileItem : V180ObservableItem
{
    private ImageSource? _thumbnail;

    public IconTileItem(IconDefinition icon)
    {
        Icon = icon ?? throw new ArgumentNullException(nameof(icon));
        Id = icon.Id;
        Title = string.IsNullOrWhiteSpace(icon.Title) ? icon.Name : icon.Title;
        PackLabel = PackDisplayName(icon.PackId);
        ToolTip = Id;
        AccessibleName = $"{Title} ({PackLabel})";
    }

    public IconDefinition Icon { get; }

    /// <summary><c>pack:name</c>, e.g. <c>aws:lambda</c>.</summary>
    public string Id { get; }

    public string Title { get; }

    public string PackLabel { get; }

    public string ToolTip { get; }

    public string AccessibleName { get; }

    /// <summary>Segoe Fluent "shapes" glyph shown while <see cref="Thumbnail"/> is null.</summary>
    public string FallbackGlyph => "";

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (Set(ref _thumbnail, value)) Raise(nameof(FallbackVisibility));
        }
    }

    public Visibility FallbackVisibility => _thumbnail == null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>"AWS", "GCP", "Azure", "Kubernetes", "System"; local packs keep their id.</summary>
    public static string PackDisplayName(string? packId) => packId switch
    {
        "aws" => "AWS",
        "gcp" => "GCP",
        "azure" => "Azure",
        "k8s" => "Kubernetes",
        "system" => "System",
        null or "" => "Custom",
        _ => packId
    };
}

/// <summary>One macro of the Icons tab (<c>IconMacroList</c>).</summary>
public sealed class IconMacroItem
{
    public IconMacroItem(IconMacro macro)
    {
        Macro = macro ?? throw new ArgumentNullException(nameof(macro));
        Id = macro.PackId + ":" + macro.Name;
        Title = string.IsNullOrWhiteSpace(macro.Title) ? macro.Name : macro.Title;
        Description = macro.Description ?? string.Empty;
        PackLabel = IconTileItem.PackDisplayName(macro.PackId);
        PlaceholderText = macro.Placeholders.Count == 0
            ? string.Empty
            : "Fields: " + string.Join(", ", macro.Placeholders);
        AccessibleName = $"Macro {Title} ({PackLabel})";
    }

    public IconMacro Macro { get; }

    public string Id { get; }

    public string Title { get; }

    public string Description { get; }

    public string PackLabel { get; }

    public string PlaceholderText { get; }

    public string AccessibleName { get; }
}

/// <summary>A loaded local folder pack (<c>LocalIconPackList</c>): name, counts, warnings.</summary>
public sealed class LocalIconPackItem
{
    public LocalIconPackItem(IconPack pack, int warningCount)
    {
        Pack = pack ?? throw new ArgumentNullException(nameof(pack));
        PackId = pack.Id;
        DisplayName = pack.DisplayName;
        CountText = V180Display.IconCountText(pack.Icons.Count, pack.Macros.Count);
        SourceFolder = pack.SourceFolder ?? string.Empty;
        WarningCount = System.Math.Max(0, warningCount);
        WarningText = WarningCount == 0
            ? string.Empty
            : WarningCount == 1 ? "1 file skipped or cleaned" : WarningCount.ToString(CultureInfo.InvariantCulture) + " files skipped or cleaned";
        WarningVisibility = WarningCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        AccessibleName = $"{DisplayName}, {CountText}";
    }

    public IconPack Pack { get; }

    public string PackId { get; }

    public string DisplayName { get; }

    public string CountText { get; }

    public string SourceFolder { get; }

    public int WarningCount { get; }

    public string WarningText { get; }

    public Visibility WarningVisibility { get; }

    public string AccessibleName { get; }
}

/// <summary>A publish target profile (<c>PublishTargetCombo</c>, <c>PublishProfileList</c>). Never holds a token.</summary>
public sealed class PublishProfileItem
{
    public PublishProfileItem(PublishTargetProfile profile, bool hasToken)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Id = profile.Id;
        Name = profile.Name;
        ProviderText = V180Display.ProviderLabel(profile.Provider);
        DisplayText = ProviderText + " · " + profile.Name;
        HasToken = hasToken;
        TokenStatusText = hasToken ? "Token saved" : "No token";
        Summary = BuildSummary(profile);
        AccessibleName = $"{DisplayText}, {TokenStatusText}";
    }

    public PublishTargetProfile Profile { get; }

    public string Id { get; }

    public string Name { get; }

    public string ProviderText { get; }

    /// <summary>"Confluence Cloud · Eng Wiki".</summary>
    public string DisplayText { get; }

    public bool HasToken { get; }

    public string TokenStatusText { get; }

    /// <summary>"acme.atlassian.net · page 12345", "acme/api · PR #42", "Notion page 1a2b…".</summary>
    public string Summary { get; }

    public string AccessibleName { get; }

    internal static string BuildSummary(PublishTargetProfile profile)
    {
        switch (profile.Provider)
        {
            case PublishProviderKind.GitHubPullRequest:
                var pr = profile.PullRequestNumber is int n ? " · PR #" + n.ToString(CultureInfo.InvariantCulture) : string.Empty;
                return (profile.Repository ?? "(no repository)") + pr;
            case PublishProviderKind.Notion:
                return string.IsNullOrEmpty(profile.PageId) ? "Notion (no page)" : "Notion page " + Shorten(profile.PageId, 8);
            default:
                var host = Uri.TryCreate(profile.BaseUrl ?? string.Empty, UriKind.Absolute, out var uri) ? uri.Host : "(no base URL)";
                return string.IsNullOrEmpty(profile.PageId) ? host : host + " · page " + profile.PageId;
        }
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text.Substring(0, max) + "…";
}

/// <summary>The sync badge (<c>PublishStatusBadge</c>, picked by <see cref="PublishStatusTemplateSelector"/>).</summary>
public sealed class PublishStatusItem
{
    public PublishStatusItem(PublishSyncState state, string? detail = null)
    {
        State = state;
        Label = V180Display.PublishStateLabel(state);
        Glyph = V180Display.PublishStateGlyph(state);
        Detail = detail ?? string.Empty;
        ToolTip = string.IsNullOrWhiteSpace(Detail) ? Label : Label + ": " + Detail;
        AccessibleName = "Sync status: " + ToolTip;
    }

    public PublishSyncState State { get; }

    public string Label { get; }

    public string Glyph { get; }

    /// <summary>Extra text, e.g. the redacted error message or "edited since 10:42".</summary>
    public string Detail { get; }

    public string ToolTip { get; }

    public string AccessibleName { get; }

    /// <summary>Short status-bar text: "Synced", "Out of sync", "Publish failed", "Not published".</summary>
    public string ShortLabel => State switch
    {
        PublishSyncState.UpToDate => "Synced",
        PublishSyncState.OutOfSync => "Out of sync",
        PublishSyncState.Failed => "Publish failed",
        _ => "Not published"
    };
}

/// <summary>One planned request of the Dry-Run Preview (<c>PublishDryRunList</c>); auth is already redacted.</summary>
public sealed class PublishCallItem
{
    public PublishCallItem(int number, PublishPlannedCall call)
    {
        if (call == null) throw new ArgumentNullException(nameof(call));
        Number = number;
        NumberText = number.ToString(CultureInfo.InvariantCulture) + ".";
        Method = call.Method;
        Url = call.Url;
        Purpose = call.Purpose ?? string.Empty;
        HeadersText = string.Join("\n", call.Headers.Select(h => h.Key + ": " + h.Value));
        BodyPreview = call.BodyPreview ?? string.Empty;
        SizeText = call.BodyBytes is long bytes && bytes > 0 ? FormatBytes(bytes) : string.Empty;
        AccessibleName = $"Step {number}: {Method} {Url}. {Purpose}";
    }

    public int Number { get; }

    public string NumberText { get; }

    public string Method { get; }

    public string Url { get; }

    public string Purpose { get; }

    public string HeadersText { get; }

    public string BodyPreview { get; }

    public string SizeText { get; }

    public string AccessibleName { get; }

    internal static string FormatBytes(long bytes) => bytes < 1024
        ? bytes.ToString(CultureInfo.InvariantCulture) + " B"
        : (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
}

/// <summary>A co-edit participant (<c>CoEditPeerList</c>). Identity is text + initials, never colour alone.</summary>
public sealed class CoEditPeerItem : V180ObservableItem
{
    private CoEditRole _role;
    private string _cursorText = string.Empty;
    private int _line;
    private int _column;

    public CoEditPeerItem(CoEditPeer peer, bool isSelf, bool viewerIsHost)
    {
        if (peer == null) throw new ArgumentNullException(nameof(peer));
        PeerId = peer.PeerId;
        Name = peer.Name;
        Initials = V180Display.PeerInitials(peer.Name);
        ColorSlot = CoEditPeerColors.ForIndex(peer.Color - 1);
        IsSelf = isSelf;
        _role = peer.Role;
        SelfRingVisibility = isSelf ? Visibility.Visible : Visibility.Collapsed;
        OtherRingVisibility = isSelf ? Visibility.Collapsed : Visibility.Visible;
        HostActionsVisibility = viewerIsHost && !isSelf && peer.Role != CoEditRole.Host ? Visibility.Visible : Visibility.Collapsed;
    }

    public string PeerId { get; }

    public string Name { get; }

    public string Initials { get; }

    /// <summary>1–8, the <c>--mdd-peer-N</c> slot used in the preview and gutter.</summary>
    public int ColorSlot { get; }

    public bool IsSelf { get; }

    public CoEditRole Role
    {
        get => _role;
        set
        {
            if (!Set(ref _role, value)) return;
            Raise(nameof(RoleText));
            Raise(nameof(RoleToggleText));
            Raise(nameof(AccessibleName));
        }
    }

    public string RoleText => V180Display.RoleLabel(_role) + (IsSelf ? " (you)" : string.Empty);

    /// <summary>Host action label: "Make viewer" for editors, "Make editor" for viewers.</summary>
    public string RoleToggleText => _role == CoEditRole.ReadOnlyViewer ? "Make editor" : "Make viewer";

    public int Line => _line;

    public int Column => _column;

    public string CursorText
    {
        get => _cursorText;
        private set => Set(ref _cursorText, value);
    }

    public Visibility SelfRingVisibility { get; }

    public Visibility OtherRingVisibility { get; }

    public Visibility HostActionsVisibility { get; }

    public string AccessibleName => string.IsNullOrEmpty(_cursorText)
        ? $"{Name}, {RoleText}"
        : $"{Name}, {RoleText}, {_cursorText}";

    public void UpdateCursor(int line, int column)
    {
        _line = line;
        _column = column;
        CursorText = V180Display.PeerCursorText(line, column);
        Raise(nameof(AccessibleName));
    }
}

/// <summary>
/// A colour swatch of the Style Inspector (<c>StyleSwatchList</c>). The brush is built in code from a
/// validated hex value (never a XAML literal); it's created lazily so pure tests never touch WinRT.
/// </summary>
public sealed class StyleSwatchItem
{
    private SolidColorBrush? _brush;

    public StyleSwatchItem(string hex)
    {
        if (!TryParseHex(hex, out var color)) throw new ArgumentException("Not a #rgb / #rrggbb colour.", nameof(hex));
        Hex = hex.ToLowerInvariant();
        Color = color;
        AccessibleName = "Colour " + Hex;
    }

    public string Hex { get; }

    public Windows.UI.Color Color { get; }

    public string AccessibleName { get; }

    public SolidColorBrush Brush => _brush ??= new SolidColorBrush(Color);

    /// <summary>Parses <c>#rgb</c>, <c>#rrggbb</c>, <c>#rrggbbaa</c> (pure).</summary>
    public static bool TryParseHex(string? hex, out Windows.UI.Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex) || hex[0] != '#') return false;
        var digits = hex.Substring(1);
        if (digits.Length == 3) digits = string.Concat(digits.Select(c => new string(c, 2)));
        if (digits.Length != 6 && digits.Length != 8) return false;
        if (!uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return false;
        byte a = 255;
        if (digits.Length == 8)
        {
            a = (byte)(value & 0xFF);
            value >>= 8;
        }
        color = new Windows.UI.Color { A = a, R = (byte)((value >> 16) & 0xFF), G = (byte)((value >> 8) & 0xFF), B = (byte)(value & 0xFF) };
        return true;
    }
}

/// <summary>An entry of the Style Inspector target dropdown (<c>StyleTargetCombo</c>).</summary>
public sealed class StyleTargetItem
{
    public StyleTargetItem(StyleTarget target, string? label = null, string? from = null, string? to = null)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        DisplayText = target.Kind switch
        {
            StyleTargetKind.Edge => "Edge #" + (target.EdgeOrdinal ?? 0).ToString(CultureInfo.InvariantCulture)
                + (from != null && to != null ? "  " + from + " → " + to : string.Empty),
            StyleTargetKind.Subgraph => "Subgraph  " + target.Id + Quoted(label, target.Id),
            StyleTargetKind.ClassDef => "Class  " + target.Id,
            _ => "Node  " + target.Id + Quoted(label, target.Id)
        };
        AccessibleName = DisplayText.Replace("  ", " ");
    }

    public StyleTarget Target { get; }

    public string DisplayText { get; }

    public string AccessibleName { get; }

    public override string ToString() => DisplayText;

    private static string Quoted(string? label, string id) =>
        string.IsNullOrWhiteSpace(label) || string.Equals(label, id, StringComparison.Ordinal) ? string.Empty : " \"" + label + "\"";
}

/// <summary>"#1 System Overview" entries of the diagram pickers (Publish, Snapshot).</summary>
public sealed class DiagramChoiceItem
{
    public DiagramChoiceItem(int index, string? title)
    {
        Index = index;
        Title = string.IsNullOrWhiteSpace(title) ? "Untitled diagram" : title.Trim();
        DisplayText = "#" + (index + 1).ToString(CultureInfo.InvariantCulture) + " " + Title;
    }

    /// <summary>0-based diagram index in the document.</summary>
    public int Index { get; }

    public string Title { get; }

    public string DisplayText { get; }

    public override string ToString() => DisplayText;
}

/// <summary>A choice of the co-edit Network combo: label + <c>CoEdit.Bind</c> value (loopback, all, or an IPv4).</summary>
public sealed class CoEditBindOption
{
    public CoEditBindOption(string label, string value)
    {
        Label = label ?? string.Empty;
        Value = value ?? string.Empty;
    }

    public string Label { get; }

    public string Value { get; }

    public override string ToString() => Label;
}
