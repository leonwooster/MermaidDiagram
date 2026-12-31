using System;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>The user's theme choice (View &gt; Theme, toolbar toggle).</summary>
    public enum AppThemePreference
    {
        /// <summary>Follow the Windows app mode (light/dark), live.</summary>
        System,
        Light,
        Dark
    }

    /// <summary>
    /// Theme preference persistence (<c>Appearance.Theme</c> in <c>Data\settings.json</c>) and the
    /// pure mapping from preference + OS mode to the effective light/dark theme used for the
    /// chrome, the editor, the title bar and the WebView2 preview. No WinUI types, so it is unit
    /// tested directly; MainWindow.Theme.cs maps the results onto ElementTheme etc.
    /// </summary>
    public sealed class AppThemeService
    {
        public const string ThemeKey = "Appearance.Theme";

        /// <summary>Preview page background in dark mode; matches SolidBackgroundFillColorBase (#202020) so the edges blend.</summary>
        public const string DarkPreviewBackground = "#202020";

        /// <summary>Preview page background in light mode.</summary>
        public const string LightPreviewBackground = "#FFFFFF";

        private readonly IKeyValueStore? _store;

        public AppThemeService()
            : this(TryGetDefaultStore())
        {
        }

        internal AppThemeService(IKeyValueStore? store)
        {
            _store = store;
        }

        /// <summary>Saved preference; System when missing or unrecognized.</summary>
        public AppThemePreference Load()
        {
            if (_store == null) return AppThemePreference.System;
            try
            {
                return _store.TryGetValue(ThemeKey, out var value) && TryParse(value as string, out var preference)
                    ? preference
                    : AppThemePreference.System;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read theme preference: {ex.Message}");
                return AppThemePreference.System;
            }
        }

        public void Save(AppThemePreference preference)
        {
            if (_store == null) return;
            try
            {
                _store.Set(ThemeKey, ToStoredValue(preference));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save theme preference: {ex.Message}");
            }
        }

        /// <summary>True when the effective theme is dark.</summary>
        public static bool ResolveIsDark(AppThemePreference preference, bool systemIsDark) => preference switch
        {
            AppThemePreference.Light => false,
            AppThemePreference.Dark => true,
            _ => systemIsDark
        };

        /// <summary>Theme passed to the renderer page and Mermaid.</summary>
        public static ThemeMode ToPreviewTheme(AppThemePreference preference, bool systemIsDark) =>
            ResolveIsDark(preference, systemIsDark) ? ThemeMode.Dark : ThemeMode.Light;

        /// <summary>Preview background colour (also used for WebView2.DefaultBackgroundColor and exported SVG/PNG backgrounds).</summary>
        public static string PreviewBackground(bool isDark) => isDark ? DarkPreviewBackground : LightPreviewBackground;

        /// <summary>Toolbar toggle order: System → Light → Dark → System.</summary>
        public static AppThemePreference Next(AppThemePreference preference) => preference switch
        {
            AppThemePreference.System => AppThemePreference.Light,
            AppThemePreference.Light => AppThemePreference.Dark,
            _ => AppThemePreference.System
        };

        /// <summary>Segoe Fluent glyph for the toolbar toggle: monitor (System), sun (Light), moon (Dark).</summary>
        public static string Glyph(AppThemePreference preference) => preference switch
        {
            AppThemePreference.Light => "",
            AppThemePreference.Dark => "",
            _ => ""
        };

        public static string DisplayName(AppThemePreference preference) => preference switch
        {
            AppThemePreference.Light => "Light",
            AppThemePreference.Dark => "Dark",
            _ => "System"
        };

        /// <summary>Toolbar tooltip, e.g. "Theme: System (click for Light)".</summary>
        public static string ToggleToolTip(AppThemePreference preference) =>
            $"Theme: {DisplayName(preference)} (click for {DisplayName(Next(preference))})";

        public static string ToStoredValue(AppThemePreference preference) =>
            Enum.IsDefined(preference) ? preference.ToString() : AppThemePreference.System.ToString();

        /// <summary>Accepts the stored names case-insensitively ("System", "Light", "Dark"); numbers are rejected.</summary>
        public static bool TryParse(string? value, out AppThemePreference preference)
        {
            preference = AppThemePreference.System;
            if (string.IsNullOrWhiteSpace(value)) return false;
            var trimmed = value.Trim();
            if (char.IsDigit(trimmed[0]) || trimmed[0] == '-') return false;
            if (Enum.TryParse(trimmed, ignoreCase: true, out AppThemePreference parsed) && Enum.IsDefined(parsed))
            {
                preference = parsed;
                return true;
            }
            return false;
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Theme settings unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
