using System;
using System.Globalization;

namespace MermaidDiagramApp.Models;

/// <summary>Which palette(s) a diagram theme preset has and when each is used.</summary>
public enum ThemePresetMode
{
    /// <summary>A light and a dark palette; the preview follows the app theme.</summary>
    Paired,

    /// <summary>Always the light palette.</summary>
    Light,

    /// <summary>Always the dark palette (exports too).</summary>
    Dark
}

/// <summary>Mermaid's <c>look</c> option.</summary>
public enum DiagramLook
{
    Classic,

    /// <summary>Sketchy, hand-drawn rendering (Mermaid <c>look: 'handDrawn'</c>).</summary>
    HandDrawn
}

/// <summary>An opaque sRGB colour, parsed from and formatted as <c>#RRGGBB</c>.</summary>
public readonly record struct ThemeColor(byte R, byte G, byte B)
{
    public static ThemeColor Black { get; } = new(0, 0, 0);

    public static ThemeColor White { get; } = new(255, 255, 255);

    /// <summary>Accepts <c>#RGB</c> and <c>#RRGGBB</c> (the <c>#</c> is optional, surrounding spaces are ignored).</summary>
    public static bool TryParse(string? value, out ThemeColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var text = value.Trim();
        if (text.StartsWith('#')) text = text.Substring(1);
        if (text.Length == 3)
        {
            text = new string(new[] { text[0], text[0], text[1], text[1], text[2], text[2] });
        }
        if (text.Length != 6) return false;

        foreach (var c in text)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }

        color = new ThemeColor(
            byte.Parse(text.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(text.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(text.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        return true;
    }

    /// <summary>Parses or throws <see cref="FormatException"/>.</summary>
    public static ThemeColor Parse(string value) =>
        TryParse(value, out var color) ? color : throw new FormatException($"'{value}' is not a #RRGGBB colour.");

    /// <summary>Upper-case <c>#RRGGBB</c>.</summary>
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>WCAG 2.x relative luminance (0 = black, 1 = white).</summary>
    public double RelativeLuminance => 0.2126 * Channel(R) + 0.7152 * Channel(G) + 0.0722 * Channel(B);

    public override string ToString() => Hex;

    private static double Channel(byte value)
    {
        var c = value / 255.0;
        return c <= 0.03928 ? c / 12.92 : System.Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}

/// <summary>The five colour slots of one preset variant.</summary>
public sealed record ThemePalette(
    ThemeColor Primary,
    ThemeColor Secondary,
    ThemeColor Tertiary,
    ThemeColor Line,
    ThemeColor Background)
{
    /// <summary>Slot names in display / JSON order.</summary>
    public static readonly string[] SlotNames = { "primary", "secondary", "tertiary", "line", "background" };

    /// <summary>The slots in <see cref="SlotNames"/> order.</summary>
    public ThemeColor[] ToArray() => new[] { Primary, Secondary, Tertiary, Line, Background };

    /// <summary>Copy with one slot replaced (slot names as in <see cref="SlotNames"/>, case-insensitive).</summary>
    public ThemePalette With(string slot, ThemeColor color) => slot?.ToLowerInvariant() switch
    {
        "primary" => this with { Primary = color },
        "secondary" => this with { Secondary = color },
        "tertiary" => this with { Tertiary = color },
        "line" => this with { Line = color },
        "background" => this with { Background = color },
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unknown palette slot.")
    };
}

/// <summary>
/// A reusable diagram theme: built-in (defined in code) or custom (saved in <c>Data\themes.json</c>).
/// Both palettes are always present; single-mode presets just never use the other one.
/// </summary>
public sealed record ThemePreset
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public bool IsBuiltIn { get; init; }

    /// <summary>The preset this one was duplicated from (informational only).</summary>
    public string? BasedOn { get; init; }

    public ThemePresetMode Mode { get; init; } = ThemePresetMode.Paired;

    public DiagramLook Look { get; init; } = DiagramLook.Classic;

    /// <summary>Sanitised CSS font stack; null = Mermaid's default font.</summary>
    public string? FontFamily { get; init; }

    public ThemePalette Light { get; init; } = null!;

    public ThemePalette Dark { get; init; } = null!;

    /// <summary>The palette used when the app (or the export) is dark / light.</summary>
    public ThemePalette PaletteFor(bool appIsDark) => Mode switch
    {
        ThemePresetMode.Light => Light,
        ThemePresetMode.Dark => Dark,
        _ => appIsDark ? Dark : Light
    };

    /// <summary>
    /// Whether the variant shown for the given app theme is dark: Paired follows the app,
    /// Light / Dark force one.
    /// </summary>
    public bool IsDarkFor(bool appIsDark) => Mode switch
    {
        ThemePresetMode.Light => false,
        ThemePresetMode.Dark => true,
        _ => appIsDark
    };

    /// <summary>Exports use the light palette, except for Dark-mode presets.</summary>
    public bool ExportIsDark => Mode == ThemePresetMode.Dark;
}
