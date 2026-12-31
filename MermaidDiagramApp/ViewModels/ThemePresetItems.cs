using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// A preset row in Theme Studio's list: name (with "•" while it has unsaved edits), a detail such as
/// "Paired · Hand-drawn", a 5-colour swatch strip and a check when it is the applied preset. The
/// swatch colours are validated <c>#RRGGBB</c> preset data; brushes are created only by the UI.
/// </summary>
public sealed class ThemePresetItem
{
    public ThemePresetItem(ThemePreset preset, bool isActive, bool hasUnsavedChanges = false, bool appIsDark = false)
    {
        Preset = preset ?? throw new ArgumentNullException(nameof(preset));
        IsActive = isActive;
        HasUnsavedChanges = hasUnsavedChanges;
        SwatchHexes = preset.PaletteFor(appIsDark).ToArray().Select(c => c.Hex).ToArray();
    }

    public ThemePreset Preset { get; }

    public string Id => Preset.Id;

    public bool IsBuiltIn => Preset.IsBuiltIn;

    public bool IsActive { get; }

    public bool HasUnsavedChanges { get; }

    public string Name => HasUnsavedChanges ? Preset.Name + " •" : Preset.Name;

    public string Detail => Describe(Preset);

    /// <summary>Primary, secondary, tertiary, line, background (#RRGGBB).</summary>
    public IReadOnlyList<string> SwatchHexes { get; }

    public string PrimaryHex => SwatchHexes[0];
    public string SecondaryHex => SwatchHexes[1];
    public string TertiaryHex => SwatchHexes[2];
    public string LineHex => SwatchHexes[3];
    public string BackgroundHex => SwatchHexes[4];

    /// <summary>The check glyph is shown only on the applied preset.</summary>
    public Microsoft.UI.Xaml.Visibility ActiveVisibility =>
        IsActive ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string AccessibleName =>
        $"{Preset.Name}, {Detail}{(IsActive ? ", applied" : string.Empty)}{(HasUnsavedChanges ? ", unsaved changes" : string.Empty)}";

    /// <summary>"Paired · Classic", "Dark only · Hand-drawn", …</summary>
    public static string Describe(ThemePreset preset)
    {
        if (preset == null) throw new ArgumentNullException(nameof(preset));
        var mode = preset.Mode switch
        {
            ThemePresetMode.Light => "Light only",
            ThemePresetMode.Dark => "Dark only",
            _ => "Paired"
        };
        var look = preset.Look == DiagramLook.HandDrawn ? "Hand-drawn" : "Classic";
        return $"{mode} · {look}";
    }
}

/// <summary>A group of the preset list ("BUILT-IN" / "CUSTOM") for a grouped CollectionViewSource.</summary>
public sealed class ThemePresetGroup : List<ThemePresetItem>
{
    public const string BuiltInKey = "BUILT-IN";
    public const string CustomKey = "CUSTOM";

    public ThemePresetGroup(string key, IEnumerable<ThemePresetItem> items) : base(items)
    {
        Key = key;
    }

    public string Key { get; }

    /// <summary>Built-ins first, then custom presets (the custom group is omitted when empty).</summary>
    public static IReadOnlyList<ThemePresetGroup> Build(IEnumerable<ThemePresetItem> items)
    {
        var list = (items ?? Enumerable.Empty<ThemePresetItem>()).ToList();
        var groups = new List<ThemePresetGroup> { new(BuiltInKey, list.Where(i => i.IsBuiltIn)) };
        var custom = list.Where(i => !i.IsBuiltIn).ToList();
        if (custom.Count > 0) groups.Add(new ThemePresetGroup(CustomKey, custom));
        return groups;
    }
}
