using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The Mermaid settings for one preset variant, plus the page colours that go with it.
    /// <paramref name="Theme"/> is <c>default</c> / <c>dark</c> for the built-in default preset
    /// (no <paramref name="ThemeVariables"/>, exactly the v1.4 look) and <c>base</c> otherwise.
    /// <paramref name="Signature"/> changes whenever the rendered output would, so the page can
    /// key its caches on it.
    /// </summary>
    public sealed record MermaidThemeConfig(
        string Theme,
        IReadOnlyDictionary<string, string> ThemeVariables,
        string Look,
        string? FontFamily,
        string Background,
        string Foreground,
        bool IsDark,
        string Signature)
    {
        /// <summary>True for the built-in default preset: Mermaid's own theme, nothing overridden.</summary>
        public bool IsDefaultTheme => ThemeVariables.Count == 0 && Theme is "default" or "dark";

        /// <summary>The <c>setDiagramThemePreset(cfg)</c> argument (see <see cref="MermaidThemeConfigBuilder.ToJson"/>).</summary>
        public string ToJson() => MermaidThemeConfigBuilder.ToJson(this);
    }

    /// <summary>
    /// Maps a <see cref="ThemePreset"/> to Mermaid configuration: the variant for the preview
    /// (follows the app theme for Paired presets) or for exports (light, except Dark-mode presets),
    /// derived theme variables (borders, contrasting text colours) and safe JSON for the page.
    /// </summary>
    public static class MermaidThemeConfigBuilder
    {
        public const string DarkText = "#F5F5F5";
        public const string LightText = "#1F1F1F";

        /// <summary>Page colours of the default preset (match today's preview / standalone HTML).</summary>
        public const string DefaultLightBackground = AppThemeService.LightPreviewBackground;
        public const string DefaultLightForeground = "#24292F";
        public const string DefaultDarkBackground = AppThemeService.DarkPreviewBackground;
        public const string DefaultDarkForeground = DarkText;

        private static readonly ThemeColor DarkTextColor = ThemeColor.Parse(DarkText);
        private static readonly ThemeColor LightTextColor = ThemeColor.Parse(LightText);

        /// <summary>The preview variant: Paired presets follow <paramref name="appIsDark"/>.</summary>
        public static MermaidThemeConfig ForPreview(ThemePreset preset, bool appIsDark)
        {
            if (preset == null) throw new ArgumentNullException(nameof(preset));
            return Build(preset, preset.IsDarkFor(appIsDark));
        }

        /// <summary>The export variant: the light palette, unless the preset is Dark-only.</summary>
        public static MermaidThemeConfig ForExport(ThemePreset preset)
        {
            if (preset == null) throw new ArgumentNullException(nameof(preset));
            return Build(preset, preset.ExportIsDark);
        }

        private static MermaidThemeConfig Build(ThemePreset preset, bool isDark)
        {
            if (string.Equals(preset.Id, ThemePresetService.DefaultPresetId, StringComparison.Ordinal))
            {
                return new MermaidThemeConfig(
                    isDark ? "dark" : "default",
                    new Dictionary<string, string>(),
                    "classic",
                    null,
                    isDark ? DefaultDarkBackground : DefaultLightBackground,
                    isDark ? DefaultDarkForeground : DefaultLightForeground,
                    isDark,
                    ThemePresetService.DefaultPresetId + ":" + (isDark ? "dark" : "light"));
            }

            var palette = isDark ? preset.Dark : preset.Light;
            var border = isDark ? ThemeColor.White : ThemeColor.Black;
            var font = string.IsNullOrWhiteSpace(preset.FontFamily) ? null : preset.FontFamily;
            var look = preset.Look == DiagramLook.HandDrawn ? "handDrawn" : "classic";

            var variables = new Dictionary<string, string>
            {
                ["darkMode"] = isDark ? "true" : "false",
                ["background"] = palette.Background.Hex,
                ["primaryColor"] = palette.Primary.Hex,
                ["secondaryColor"] = palette.Secondary.Hex,
                ["tertiaryColor"] = palette.Tertiary.Hex,
                ["lineColor"] = palette.Line.Hex,
                ["primaryBorderColor"] = Mix(palette.Primary, border, 0.25).Hex,
                ["secondaryBorderColor"] = Mix(palette.Secondary, border, 0.25).Hex,
                ["tertiaryBorderColor"] = Mix(palette.Tertiary, border, 0.25).Hex,
                ["primaryTextColor"] = ContrastText(palette.Primary).Hex,
                ["secondaryTextColor"] = ContrastText(palette.Secondary).Hex,
                ["tertiaryTextColor"] = ContrastText(palette.Tertiary).Hex,
                ["textColor"] = ContrastText(palette.Background).Hex,
                ["mainBkg"] = palette.Primary.Hex,
                ["actorBkg"] = palette.Primary.Hex,
                ["actorTextColor"] = ContrastText(palette.Primary).Hex,
                ["clusterBkg"] = palette.Tertiary.Hex,
                ["noteBkgColor"] = palette.Tertiary.Hex,
                ["noteTextColor"] = ContrastText(palette.Tertiary).Hex,
                ["signalColor"] = palette.Line.Hex,
                ["actorLineColor"] = palette.Line.Hex,
                ["edgeLabelBackground"] = palette.Background.Hex
            };
            if (font != null) variables["fontFamily"] = font;

            var foreground = ContrastText(palette.Background).Hex;
            var signature = preset.Id + ":" + (isDark ? "dark" : "light") + ":" + Hash(look + "|" + font + "|"
                + string.Join(";", variables.Select(pair => pair.Key + "=" + pair.Value)));

            return new MermaidThemeConfig("base", variables, look, font, palette.Background.Hex, foreground, isDark, signature);
        }

        /// <summary>
        /// <c>{theme, themeVariables, look, fontFamily, background, foreground, isDark, signature}</c>,
        /// serialised with the default System.Text.Json encoder (escapes &lt; &gt; &amp; ' and
        /// U+2028/U+2029), so it can be spliced into a script as a JS literal.
        /// </summary>
        public static string ToJson(MermaidThemeConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["theme"] = config.Theme,
                ["themeVariables"] = ToVariableValues(config.ThemeVariables),
                ["look"] = config.Look,
                ["fontFamily"] = config.FontFamily,
                ["background"] = config.Background,
                ["foreground"] = config.Foreground,
                ["isDark"] = config.IsDark,
                ["signature"] = config.Signature
            });
        }

        /// <summary>
        /// Options for <c>mermaid.initialize</c> in exported HTML: start-up flag, strict security
        /// level, theme, and (for non-default presets) theme variables and look. Safe to embed in a
        /// script element (default encoder).
        /// </summary>
        public static string ToMermaidInitializeJson(MermaidThemeConfig config, bool startOnLoad)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            var options = new Dictionary<string, object?>
            {
                ["startOnLoad"] = startOnLoad,
                ["theme"] = config.Theme,
                ["securityLevel"] = "strict"
            };
            if (!config.IsDefaultTheme)
            {
                options["look"] = config.Look;
                options["themeVariables"] = ToVariableValues(config.ThemeVariables);
                if (config.FontFamily != null) options["fontFamily"] = config.FontFamily;
            }
            return JsonSerializer.Serialize(options);
        }

        /// <summary>Whichever of <see cref="LightText"/> / <see cref="DarkText"/> contrasts more with <paramref name="background"/>.</summary>
        public static ThemeColor ContrastText(ThemeColor background) =>
            ContrastRatio(background, LightTextColor) >= ContrastRatio(background, DarkTextColor) ? LightTextColor : DarkTextColor;

        /// <summary>WCAG 2.x contrast ratio (1–21).</summary>
        public static double ContrastRatio(ThemeColor a, ThemeColor b)
        {
            var la = a.RelativeLuminance;
            var lb = b.RelativeLuminance;
            var lighter = System.Math.Max(la, lb);
            var darker = System.Math.Min(la, lb);
            return (lighter + 0.05) / (darker + 0.05);
        }

        /// <summary>Linear sRGB-space mix: <paramref name="amount"/> 0 = <paramref name="color"/>, 1 = <paramref name="toward"/>.</summary>
        public static ThemeColor Mix(ThemeColor color, ThemeColor toward, double amount)
        {
            var t = double.IsFinite(amount) ? System.Math.Clamp(amount, 0, 1) : 0;
            static byte Lerp(byte from, byte to, double t) => (byte)System.Math.Round(from + (to - from) * t, MidpointRounding.AwayFromZero);
            return new ThemeColor(Lerp(color.R, toward.R, t), Lerp(color.G, toward.G, t), Lerp(color.B, toward.B, t));
        }

        /// <summary>Theme variables as JSON values: <c>darkMode</c> becomes a boolean, everything else a string.</summary>
        private static Dictionary<string, object> ToVariableValues(IReadOnlyDictionary<string, string> variables)
        {
            var result = new Dictionary<string, object>();
            foreach (var pair in variables)
            {
                result[pair.Key] = pair.Key == "darkMode" ? pair.Value == "true" : pair.Value;
            }
            return result;
        }

        private static string Hash(string text)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
            return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
        }
    }
}
