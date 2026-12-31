using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for MermaidThemeConfigBuilder and ThemeColor: the default preset keeps the v1.4 Mermaid
/// config, other presets map to theme 'base' variables with readable text, the preview / export
/// variant rules, and JSON that is safe to splice into a script.
/// </summary>
public sealed class MermaidThemeConfigBuilderTests
{
    private static ThemePreset BuiltIn(string id) => ThemePresetService.BuiltIns.Single(p => p.Id == id);

    public static IEnumerable<object[]> AllBuiltIns() => ThemePresetService.BuiltIns.Select(p => new object[] { p.Id });

    #region ThemeColor

    [Theory]
    [InlineData("#1a2B3c", "#1A2B3C")]
    [InlineData("1a2b3c", "#1A2B3C")]
    [InlineData("#abc", "#AABBCC")]
    [InlineData("  #FFF  ", "#FFFFFF")]
    public void ThemeColor_ParsesHexForms(string input, string expected)
    {
        Assert.True(ThemeColor.TryParse(input, out var color));
        Assert.Equal(expected, color.Hex);
        Assert.Equal(expected, color.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#12")]
    [InlineData("#1234")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#GGGGGG")]
    [InlineData("red")]
    [InlineData("#12345678")]
    public void ThemeColor_RejectsInvalidValues(string? input)
    {
        Assert.False(ThemeColor.TryParse(input, out _));
    }

    [Fact]
    public void ThemeColor_Parse_ThrowsOnInvalid()
    {
        Assert.Throws<FormatException>(() => ThemeColor.Parse("nope"));
    }

    [Fact]
    public void ThemeColor_Luminance_BlackAndWhite()
    {
        Assert.Equal(0, ThemeColor.Black.RelativeLuminance, 6);
        Assert.Equal(1, ThemeColor.White.RelativeLuminance, 6);
    }

    [Fact]
    public void Palette_WithReplacesOneSlot()
    {
        var palette = ThemePresetService.DefaultPreset.Light;
        var red = ThemeColor.Parse("#FF0000");

        Assert.Equal(red, palette.With("Line", red).Line);
        Assert.Equal(palette.Primary, palette.With("line", red).Primary);
        Assert.Throws<ArgumentOutOfRangeException>(() => palette.With("accent", red));
        Assert.Equal(new[] { "primary", "secondary", "tertiary", "line", "background" }, ThemePalette.SlotNames);
    }

    #endregion

    #region Contrast helpers

    [Fact]
    public void ContrastRatio_MatchesWcagReferenceValues()
    {
        Assert.Equal(21, MermaidThemeConfigBuilder.ContrastRatio(ThemeColor.Black, ThemeColor.White), 3);
        Assert.Equal(1, MermaidThemeConfigBuilder.ContrastRatio(ThemeColor.White, ThemeColor.White), 6);
        // #767676 on white is the classic 4.54:1 grey
        Assert.Equal(4.54, MermaidThemeConfigBuilder.ContrastRatio(ThemeColor.Parse("#767676"), ThemeColor.White), 2);
        Assert.Equal(
            MermaidThemeConfigBuilder.ContrastRatio(ThemeColor.Parse("#336699"), ThemeColor.White),
            MermaidThemeConfigBuilder.ContrastRatio(ThemeColor.White, ThemeColor.Parse("#336699")), 9);
    }

    [Theory]
    [InlineData("#FFFFFF", MermaidThemeConfigBuilder.LightText)]
    [InlineData("#ECECFF", MermaidThemeConfigBuilder.LightText)]
    [InlineData("#000000", MermaidThemeConfigBuilder.DarkText)]
    [InlineData("#2B3A52", MermaidThemeConfigBuilder.DarkText)]
    public void ContrastText_PicksTheMoreReadableText(string background, string expected)
    {
        Assert.Equal(expected, MermaidThemeConfigBuilder.ContrastText(ThemeColor.Parse(background)).Hex);
    }

    [Fact]
    public void Mix_InterpolatesAndClamps()
    {
        var c = ThemeColor.Parse("#808080");
        Assert.Equal("#606060", MermaidThemeConfigBuilder.Mix(c, ThemeColor.Black, 0.25).Hex);
        Assert.Equal("#A0A0A0", MermaidThemeConfigBuilder.Mix(c, ThemeColor.White, 0.25).Hex);
        Assert.Equal(c, MermaidThemeConfigBuilder.Mix(c, ThemeColor.White, -1));
        Assert.Equal(ThemeColor.White, MermaidThemeConfigBuilder.Mix(c, ThemeColor.White, 5));
        Assert.Equal(c, MermaidThemeConfigBuilder.Mix(c, ThemeColor.White, double.NaN));
    }

    #endregion

    #region Default preset = v1.4

    [Fact]
    public void DefaultPreset_Preview_UsesMermaidDefaultAndDarkThemes_WithNoVariables()
    {
        var light = MermaidThemeConfigBuilder.ForPreview(ThemePresetService.DefaultPreset, appIsDark: false);
        var dark = MermaidThemeConfigBuilder.ForPreview(ThemePresetService.DefaultPreset, appIsDark: true);

        Assert.Equal("default", light.Theme);
        Assert.Equal("dark", dark.Theme);
        Assert.Empty(light.ThemeVariables);
        Assert.Empty(dark.ThemeVariables);
        Assert.Equal("classic", light.Look);
        Assert.Null(light.FontFamily);
        Assert.True(light.IsDefaultTheme);
        Assert.True(dark.IsDark);
        Assert.Equal(AppThemeService.LightPreviewBackground, light.Background);
        Assert.Equal(AppThemeService.DarkPreviewBackground, dark.Background);
        Assert.NotEqual(light.Signature, dark.Signature);
    }

    [Fact]
    public void DefaultPreset_Export_IsLightAndMatchesTheV14InitializeCall()
    {
        var export = MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset);

        Assert.Equal("default", export.Theme);
        Assert.False(export.IsDark);
        Assert.Equal("#FFFFFF", export.Background);
        Assert.Equal(
            """{"startOnLoad":true,"theme":"default","securityLevel":"strict"}""",
            MermaidThemeConfigBuilder.ToMermaidInitializeJson(export, startOnLoad: true));
    }

    [Fact]
    public void DefaultPreset_ConfigJson_HasNoThemeVariables()
    {
        using var json = JsonDocument.Parse(MermaidThemeConfigBuilder.ForPreview(ThemePresetService.DefaultPreset, false).ToJson());

        Assert.Equal("default", json.RootElement.GetProperty("theme").GetString());
        Assert.Empty(json.RootElement.GetProperty("themeVariables").EnumerateObject());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("fontFamily").ValueKind);
    }

    #endregion

    #region Custom presets

    [Fact]
    public void NonDefaultPreset_UsesBaseThemeWithMappedVariables()
    {
        var preset = BuiltIn("builtin-slate-editorial");
        var config = MermaidThemeConfigBuilder.ForPreview(preset, appIsDark: false);
        var v = config.ThemeVariables;
        var p = preset.Light;

        Assert.Equal("base", config.Theme);
        Assert.False(config.IsDefaultTheme);
        Assert.Equal(p.Primary.Hex, v["primaryColor"]);
        Assert.Equal(p.Secondary.Hex, v["secondaryColor"]);
        Assert.Equal(p.Tertiary.Hex, v["tertiaryColor"]);
        Assert.Equal(p.Line.Hex, v["lineColor"]);
        Assert.Equal(p.Background.Hex, v["background"]);
        Assert.Equal(p.Primary.Hex, v["mainBkg"]);
        Assert.Equal(p.Primary.Hex, v["actorBkg"]);
        Assert.Equal(p.Tertiary.Hex, v["clusterBkg"]);
        Assert.Equal(p.Tertiary.Hex, v["noteBkgColor"]);
        Assert.Equal(p.Line.Hex, v["signalColor"]);
        Assert.Equal(p.Line.Hex, v["actorLineColor"]);
        Assert.Equal(p.Background.Hex, v["edgeLabelBackground"]);
        Assert.Equal("false", v["darkMode"]);
        Assert.Equal(preset.FontFamily, v["fontFamily"]);
        Assert.Equal(preset.FontFamily, config.FontFamily);
    }

    [Fact]
    public void BorderColours_MixTowardBlackInLightAndWhiteInDark()
    {
        var preset = BuiltIn("builtin-slate-editorial");
        var light = MermaidThemeConfigBuilder.ForPreview(preset, false).ThemeVariables;
        var dark = MermaidThemeConfigBuilder.ForPreview(preset, true).ThemeVariables;

        Assert.Equal(MermaidThemeConfigBuilder.Mix(preset.Light.Primary, ThemeColor.Black, 0.25).Hex, light["primaryBorderColor"]);
        Assert.Equal(MermaidThemeConfigBuilder.Mix(preset.Dark.Secondary, ThemeColor.White, 0.25).Hex, dark["secondaryBorderColor"]);
        Assert.Equal(MermaidThemeConfigBuilder.Mix(preset.Dark.Tertiary, ThemeColor.White, 0.25).Hex, dark["tertiaryBorderColor"]);
        Assert.Equal("true", dark["darkMode"]);
    }

    [Fact]
    public void HandDrawnPreset_SetsLook()
    {
        Assert.Equal("handDrawn", MermaidThemeConfigBuilder.ForPreview(BuiltIn("builtin-forest-sketch"), false).Look);
        Assert.Equal("classic", MermaidThemeConfigBuilder.ForPreview(BuiltIn("builtin-slate-editorial"), false).Look);
    }

    [Fact]
    public void NoFont_LeavesFontFamilyOut()
    {
        var preset = BuiltIn("builtin-slate-editorial") with { Id = "custom-nofont1", FontFamily = null };
        var config = MermaidThemeConfigBuilder.ForPreview(preset, false);

        Assert.Null(config.FontFamily);
        Assert.False(config.ThemeVariables.ContainsKey("fontFamily"));
    }

    [Theory]
    [MemberData(nameof(AllBuiltIns))]
    public void BuiltIns_EveryTextAndBackgroundPairIsAtLeast4Point5To1(string id)
    {
        var preset = BuiltIn(id);
        foreach (var palette in new[] { preset.Light, preset.Dark })
        {
            foreach (var slot in new[] { palette.Primary, palette.Secondary, palette.Tertiary, palette.Background })
            {
                var text = MermaidThemeConfigBuilder.ContrastText(slot);
                Assert.True(MermaidThemeConfigBuilder.ContrastRatio(slot, text) >= 4.5, $"{id}: {text} on {slot}");
            }
            // Lines must stand out from the canvas too (WCAG non-text contrast)
            Assert.True(MermaidThemeConfigBuilder.ContrastRatio(palette.Line, palette.Background) >= 3, $"{id}: line {palette.Line} on {palette.Background}");
        }
    }

    [Fact]
    public void HighContrastPreset_IsAtLeast7To1()
    {
        var preset = BuiltIn("builtin-high-contrast");
        foreach (var palette in new[] { preset.Light, preset.Dark })
        {
            foreach (var slot in palette.ToArray())
            {
                if (slot == palette.Line) continue;
                Assert.True(MermaidThemeConfigBuilder.ContrastRatio(slot, MermaidThemeConfigBuilder.ContrastText(slot)) >= 7);
            }
            Assert.True(MermaidThemeConfigBuilder.ContrastRatio(palette.Line, palette.Background) >= 7);
        }
    }

    [Theory]
    [MemberData(nameof(AllBuiltIns))]
    public void TextVariables_ContrastWithTheirSlots(string id)
    {
        var config = MermaidThemeConfigBuilder.ForPreview(BuiltIn(id), appIsDark: true);
        if (config.IsDefaultTheme) return;
        var v = config.ThemeVariables;

        foreach (var (text, background) in new[]
        {
            ("primaryTextColor", "primaryColor"), ("secondaryTextColor", "secondaryColor"), ("tertiaryTextColor", "tertiaryColor"),
            ("textColor", "background"), ("actorTextColor", "actorBkg"), ("noteTextColor", "noteBkgColor")
        })
        {
            Assert.True(MermaidThemeConfigBuilder.ContrastRatio(ThemeColor.Parse(v[text]), ThemeColor.Parse(v[background])) >= 4.5, $"{id}: {text}");
        }
    }

    #endregion

    #region Variant rules

    [Fact]
    public void PairedPreset_PreviewFollowsAppTheme_ExportIsLight()
    {
        var preset = BuiltIn("builtin-slate-editorial");

        Assert.Equal(preset.Light.Background.Hex, MermaidThemeConfigBuilder.ForPreview(preset, false).Background);
        Assert.Equal(preset.Dark.Background.Hex, MermaidThemeConfigBuilder.ForPreview(preset, true).Background);
        var export = MermaidThemeConfigBuilder.ForExport(preset);
        Assert.False(export.IsDark);
        Assert.Equal(preset.Light.Background.Hex, export.Background);
    }

    [Fact]
    public void DarkOnlyPreset_IsDarkEverywhere_IncludingExports()
    {
        var preset = BuiltIn("builtin-midnight-neon");

        Assert.True(MermaidThemeConfigBuilder.ForPreview(preset, appIsDark: false).IsDark);
        Assert.True(MermaidThemeConfigBuilder.ForExport(preset).IsDark);
        Assert.Equal(preset.Dark.Background.Hex, MermaidThemeConfigBuilder.ForExport(preset).Background);
    }

    [Fact]
    public void LightOnlyPreset_IsLightEvenInADarkApp()
    {
        var preset = BuiltIn("builtin-warm-paper");

        var config = MermaidThemeConfigBuilder.ForPreview(preset, appIsDark: true);
        Assert.False(config.IsDark);
        Assert.Equal(preset.Light.Background.Hex, config.Background);
        Assert.Equal("false", config.ThemeVariables["darkMode"]);
    }

    [Fact]
    public void Foreground_ContrastsWithBackground()
    {
        foreach (var preset in ThemePresetService.BuiltIns)
        {
            foreach (var config in new[] { MermaidThemeConfigBuilder.ForPreview(preset, false), MermaidThemeConfigBuilder.ForPreview(preset, true), MermaidThemeConfigBuilder.ForExport(preset) })
            {
                Assert.True(MermaidThemeConfigBuilder.ContrastRatio(ThemeColor.Parse(config.Foreground), ThemeColor.Parse(config.Background)) >= 4.5, preset.Id);
            }
        }
    }

    [Fact]
    public void Signature_ChangesWithAnyEdit_AndIsStable()
    {
        var preset = BuiltIn("builtin-slate-editorial");
        var signature = MermaidThemeConfigBuilder.ForPreview(preset, false).Signature;

        Assert.Equal(signature, MermaidThemeConfigBuilder.ForPreview(preset, false).Signature);
        Assert.NotEqual(signature, MermaidThemeConfigBuilder.ForPreview(preset, true).Signature);
        Assert.NotEqual(signature, MermaidThemeConfigBuilder.ForPreview(preset with { Look = DiagramLook.HandDrawn }, false).Signature);
        Assert.NotEqual(signature, MermaidThemeConfigBuilder.ForPreview(preset with { Light = preset.Light.With("line", ThemeColor.Black) }, false).Signature);
        Assert.NotEqual(signature, MermaidThemeConfigBuilder.ForPreview(preset with { FontFamily = "Arial" }, false).Signature);
        Assert.StartsWith("builtin-slate-editorial:light:", signature);
    }

    [Fact]
    public void NullPreset_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => MermaidThemeConfigBuilder.ForPreview(null!, false));
        Assert.Throws<ArgumentNullException>(() => MermaidThemeConfigBuilder.ForExport(null!));
    }

    #endregion

    #region JSON

    [Fact]
    public void ToJson_HasTheContractProperties()
    {
        var config = MermaidThemeConfigBuilder.ForPreview(BuiltIn("builtin-forest-sketch"), true);
        using var json = JsonDocument.Parse(config.ToJson());
        var root = json.RootElement;

        Assert.Equal("base", root.GetProperty("theme").GetString());
        Assert.Equal("handDrawn", root.GetProperty("look").GetString());
        Assert.Equal(config.FontFamily, root.GetProperty("fontFamily").GetString());
        Assert.Equal(config.Background, root.GetProperty("background").GetString());
        Assert.Equal(config.Foreground, root.GetProperty("foreground").GetString());
        Assert.True(root.GetProperty("isDark").GetBoolean());
        Assert.Equal(config.Signature, root.GetProperty("signature").GetString());
        Assert.Equal(JsonValueKind.True, root.GetProperty("themeVariables").GetProperty("darkMode").ValueKind);
        Assert.Equal(config.ThemeVariables["primaryColor"], root.GetProperty("themeVariables").GetProperty("primaryColor").GetString());
    }

    [Fact]
    public void ToJson_EscapesScriptBreakingCharacters()
    {
        // A draft with an unsanitised font must still be safe inside <script>
        var preset = BuiltIn("builtin-slate-editorial") with { Id = "custom-evil01", FontFamily = "</script><script>alert('x')</script>&\u2028" };
        var json = MermaidThemeConfigBuilder.ForPreview(preset, false).ToJson();
        var init = MermaidThemeConfigBuilder.ToMermaidInitializeJson(MermaidThemeConfigBuilder.ForExport(preset), startOnLoad: false);

        foreach (var text in new[] { json, init })
        {
            Assert.DoesNotContain("<", text);
            Assert.DoesNotContain(">", text);
            Assert.DoesNotContain("'", text);
            Assert.DoesNotContain("&", text);
            Assert.DoesNotContain("\u2028", text);
            Assert.Contains("\\u003C/script\\u003E", text);
        }
        using var parsed = JsonDocument.Parse(json);
        Assert.Equal(preset.FontFamily, parsed.RootElement.GetProperty("fontFamily").GetString());
    }

    [Fact]
    public void ToMermaidInitializeJson_CustomPreset_IncludesVariablesLookAndStrictSecurity()
    {
        var config = MermaidThemeConfigBuilder.ForExport(BuiltIn("builtin-forest-sketch"));
        using var json = JsonDocument.Parse(MermaidThemeConfigBuilder.ToMermaidInitializeJson(config, startOnLoad: false));
        var root = json.RootElement;

        Assert.False(root.GetProperty("startOnLoad").GetBoolean());
        Assert.Equal("base", root.GetProperty("theme").GetString());
        Assert.Equal("strict", root.GetProperty("securityLevel").GetString());
        Assert.Equal("handDrawn", root.GetProperty("look").GetString());
        Assert.Equal(config.ThemeVariables["lineColor"], root.GetProperty("themeVariables").GetProperty("lineColor").GetString());
        Assert.Equal(config.FontFamily, root.GetProperty("fontFamily").GetString());
    }

    #endregion
}
