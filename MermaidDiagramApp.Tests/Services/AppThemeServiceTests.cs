using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Unified theme: resolution against the OS mode, persistence (Appearance.Theme), toggle order.</summary>
public sealed class AppThemeServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mdapp-theme-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    [Theory]
    [InlineData(AppThemePreference.System, false, false)]
    [InlineData(AppThemePreference.System, true, true)]
    [InlineData(AppThemePreference.Light, false, false)]
    [InlineData(AppThemePreference.Light, true, false)]
    [InlineData(AppThemePreference.Dark, false, true)]
    [InlineData(AppThemePreference.Dark, true, true)]
    public void ResolveIsDark_EveryPreferenceAndSystemMode(AppThemePreference preference, bool systemIsDark, bool expectedDark)
    {
        Assert.Equal(expectedDark, AppThemeService.ResolveIsDark(preference, systemIsDark));
        Assert.Equal(expectedDark ? ThemeMode.Dark : ThemeMode.Light, AppThemeService.ToPreviewTheme(preference, systemIsDark));
    }

    [Fact]
    public void PreviewBackground_MatchesChromeTokens()
    {
        Assert.Equal("#202020", AppThemeService.PreviewBackground(isDark: true));
        Assert.Equal("#FFFFFF", AppThemeService.PreviewBackground(isDark: false));
    }

    [Theory]
    [InlineData("System", AppThemePreference.System)]
    [InlineData("light", AppThemePreference.Light)]
    [InlineData(" DARK ", AppThemePreference.Dark)]
    public void TryParse_AcceptsStoredNames(string value, AppThemePreference expected)
    {
        Assert.True(AppThemeService.TryParse(value, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Blue")]
    [InlineData("1")]
    [InlineData("-1")]
    [InlineData("HighContrast")]
    public void TryParse_RejectsUnknownValues(string? value)
    {
        Assert.False(AppThemeService.TryParse(value, out var parsed));
        Assert.Equal(AppThemePreference.System, parsed);
    }

    [Fact]
    public void Load_DefaultsToSystem_WhenMissingOrUnknown()
    {
        var store = new InMemoryKeyValueStore();
        Assert.Equal(AppThemePreference.System, new AppThemeService(store).Load());

        store.Set(AppThemeService.ThemeKey, "Purple");
        Assert.Equal(AppThemePreference.System, new AppThemeService(store).Load());

        store.Set(AppThemeService.ThemeKey, 2.0); // wrong type
        Assert.Equal(AppThemePreference.System, new AppThemeService(store).Load());
    }

    [Fact]
    public void Load_WithoutStore_IsSystem_AndSaveIsNoOp()
    {
        var service = new AppThemeService(null);
        service.Save(AppThemePreference.Dark);
        Assert.Equal(AppThemePreference.System, service.Load());
    }

    [Theory]
    [InlineData(AppThemePreference.System)]
    [InlineData(AppThemePreference.Light)]
    [InlineData(AppThemePreference.Dark)]
    public void SaveThenLoad_RoundTripsThroughSettingsFile(AppThemePreference preference)
    {
        var file = Path.Combine(_folder, "settings.json");
        new AppThemeService(new PortableKeyValueStore(file)).Save(preference);

        // Fresh store instance = next launch
        var loaded = new AppThemeService(new PortableKeyValueStore(file)).Load();

        Assert.Equal(preference, loaded);
        Assert.Contains($"\"{AppThemeService.ThemeKey}\"", File.ReadAllText(file));
        Assert.Contains($"\"{preference}\"", File.ReadAllText(file));
    }

    [Fact]
    public void Save_StoresTheName()
    {
        var store = new InMemoryKeyValueStore();
        new AppThemeService(store).Save(AppThemePreference.Light);

        Assert.True(store.TryGetValue("Appearance.Theme", out var value));
        Assert.Equal("Light", value);
    }

    [Fact]
    public void Next_CyclesSystemLightDark()
    {
        Assert.Equal(AppThemePreference.Light, AppThemeService.Next(AppThemePreference.System));
        Assert.Equal(AppThemePreference.Dark, AppThemeService.Next(AppThemePreference.Light));
        Assert.Equal(AppThemePreference.System, AppThemeService.Next(AppThemePreference.Dark));
    }

    [Fact]
    public void ToggleToolTip_NamesCurrentAndNext()
    {
        Assert.Equal("Theme: System (click for Light)", AppThemeService.ToggleToolTip(AppThemePreference.System));
        Assert.Equal("Theme: Dark (click for System)", AppThemeService.ToggleToolTip(AppThemePreference.Dark));
    }

    [Fact]
    public void Glyphs_AreDistinct()
    {
        var glyphs = Enum.GetValues<AppThemePreference>().Select(AppThemeService.Glyph).ToList();
        Assert.Equal(glyphs.Count, glyphs.Distinct().Count());
    }

    [Fact]
    public void ToStoredValue_UndefinedFallsBackToSystem()
    {
        Assert.Equal("System", AppThemeService.ToStoredValue((AppThemePreference)42));
    }
}
