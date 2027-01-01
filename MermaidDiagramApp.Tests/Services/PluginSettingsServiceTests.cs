using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.9 settings.json keys (spec §7): additive, lenient, no secrets.</summary>
public class PluginSettingsServiceTests
{
    private static (PluginSettingsService Service, InMemoryKeyValueStore Store) NewService()
    {
        var store = new InMemoryKeyValueStore();
        return (new PluginSettingsService(store), store);
    }

    [Fact]
    public void Defaults_WhenEmpty()
    {
        var (s, store) = NewService();
        Assert.False(s.LoadDeveloperMode());
        Assert.Null(s.LoadManagerLastSelected());
        Assert.Equal("all", s.LoadManagerFilter());
        Assert.Null(s.LoadDefaultImporter(".drawio"));
        Assert.Empty(s.LoadCommandPaletteRecent());
        Assert.Null(s.LoadDrawioDesktopPath());
        Assert.Equal("drawio", s.LoadDrawioLastExportFormat());
        Assert.False(s.LoadDrawioImportAllPages());
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void KeyNames_MatchTheSpec()
    {
        Assert.Equal("Plugins.DeveloperMode", PluginSettingsService.DeveloperModeKey);
        Assert.Equal("Plugins.ManagerLastSelected", PluginSettingsService.ManagerLastSelectedKey);
        Assert.Equal("Plugins.ManagerFilter", PluginSettingsService.ManagerFilterKey);
        Assert.Equal("Plugins.DefaultImporter..drawio", PluginSettingsService.DefaultImporterKey(".drawio"));
        Assert.Equal("CommandPalette.Recent", PluginSettingsService.CommandPaletteRecentKey);
        Assert.Equal("Drawio.DesktopPath", PluginSettingsService.DrawioDesktopPathKey);
        Assert.Equal("Drawio.LastExportFormat", PluginSettingsService.DrawioLastExportFormatKey);
        Assert.Equal("Drawio.ImportAllPages", PluginSettingsService.DrawioImportAllPagesKey);
    }

    [Fact]
    public void RoundTrips()
    {
        var (s, store) = NewService();
        s.SaveDeveloperMode(true);
        s.SaveManagerLastSelected("acme.sample");
        s.SaveManagerFilter("problems");
        s.SaveDefaultImporter(".DRAWIO", "acme.alt/imp");
        s.SaveDrawioDesktopPath(@"C:\Tools\draw.io\draw.io.exe");
        s.SaveDrawioLastExportFormat("drawio-svg");
        s.SaveDrawioImportAllPages(true);

        var again = new PluginSettingsService(store);
        Assert.True(again.LoadDeveloperMode());
        Assert.Equal("acme.sample", again.LoadManagerLastSelected());
        Assert.Equal("problems", again.LoadManagerFilter());
        Assert.Equal("acme.alt/imp", again.LoadDefaultImporter(".drawio"));
        Assert.Equal(@"C:\Tools\draw.io\draw.io.exe", again.LoadDrawioDesktopPath());
        Assert.Equal("drawio-svg", again.LoadDrawioLastExportFormat());
        Assert.True(again.LoadDrawioImportAllPages());
    }

    [Fact]
    public void WrongTypes_ReadAsDefaults()
    {
        var (s, store) = NewService();
        store.Set(PluginSettingsService.DeveloperModeKey, "true");
        store.Set(PluginSettingsService.ManagerFilterKey, 3.0);
        store.Set(PluginSettingsService.ManagerLastSelectedKey, 1L);
        store.Set(PluginSettingsService.DrawioImportAllPagesKey, 1.0);
        store.Set(PluginSettingsService.CommandPaletteRecentKey, 5L);
        Assert.False(s.LoadDeveloperMode());
        Assert.Equal("all", s.LoadManagerFilter());
        Assert.Null(s.LoadManagerLastSelected());
        Assert.False(s.LoadDrawioImportAllPages());
        Assert.Empty(s.LoadCommandPaletteRecent());
    }

    [Fact]
    public void InvalidValues_AreIgnoredOnSave_AndRejectedOnLoad()
    {
        var (s, store) = NewService();
        s.SaveManagerFilter("everything");
        s.SaveDrawioLastExportFormat("png");
        s.SaveDefaultImporter(".drawio", "not a key");
        s.SaveDefaultImporter("drawio", "acme.alt/imp");
        s.SaveManagerLastSelected("Not An Id");
        Assert.Equal(0, store.Count);

        store.Set(PluginSettingsService.ManagerFilterKey, "bogus");
        store.Set(PluginSettingsService.DrawioLastExportFormatKey, "vsdx");
        store.Set("Plugins.DefaultImporter..drawio", "acme.alt/Imp");
        Assert.Equal("all", s.LoadManagerFilter());
        Assert.Equal("drawio", s.LoadDrawioLastExportFormat());
        Assert.Null(s.LoadDefaultImporter(".drawio"));
    }

    [Fact]
    public void BlankValues_Clear()
    {
        var (s, _) = NewService();
        s.SaveManagerLastSelected("acme.sample");
        s.SaveManagerLastSelected(null);
        Assert.Null(s.LoadManagerLastSelected());
        s.SaveDefaultImporter(".drawio", "acme.alt/imp");
        s.SaveDefaultImporter(".drawio", " ");
        Assert.Null(s.LoadDefaultImporter(".drawio"));
        s.SaveDrawioDesktopPath("x");
        s.SaveDrawioDesktopPath("");
        Assert.Null(s.LoadDrawioDesktopPath());
    }

    [Fact]
    public void Recent_IsNormalized()
    {
        var (s, store) = NewService();
        store.Set(PluginSettingsService.CommandPaletteRecentKey, "a\n\nb\na\n bad\u0001id \n" + string.Join("\n", Enumerable.Range(0, 20).Select(i => "c" + i)));
        var recent = s.LoadCommandPaletteRecent();
        Assert.Equal(8, recent.Count);
        Assert.Equal(new[] { "a", "b" }, recent.Take(2));
        Assert.DoesNotContain(recent, r => r.Contains('\u0001'));
    }

    [Theory]
    [InlineData("acme.alt/imp", true)]
    [InlineData("com.mermaiddiagram.drawio-interop/drawio", true)]
    [InlineData("acme.alt", false)]
    [InlineData("acme.alt/imp/x", false)]
    [InlineData("/imp", false)]
    [InlineData("acme.alt/Imp", false)]
    [InlineData(null, false)]
    public void IsImporterKey(string? key, bool expected) => Assert.Equal(expected, PluginSettingsService.IsImporterKey(key));

    [Fact]
    public void NullStore_NeverThrows()
    {
        var s = new PluginSettingsService(null);
        s.SaveDeveloperMode(true);
        Assert.False(s.LoadDeveloperMode());
        s.SaveCommandPaletteRecent(new[] { "a" });
        Assert.Empty(s.LoadCommandPaletteRecent());
    }

    [Fact]
    public void ThrowingStore_NeverThrows()
    {
        var s = new PluginSettingsService(new ThrowingStore());
        s.SaveDeveloperMode(true);
        Assert.False(s.LoadDeveloperMode());
        Assert.Equal("all", s.LoadManagerFilter());
    }

    [Fact]
    public void V18Keys_ArePreserved_WhenSavingV19Keys()
    {
        var store = new InMemoryKeyValueStore();
        store.Set("Publish.TimeoutSeconds", 45.0);
        store.Set("Appearance.ThemePreset", "builtin-forest-sketch");
        store.Set("ToolDrawer.LastTab", "Icons");
        var s = new PluginSettingsService(store);
        Assert.False(s.LoadDeveloperMode());
        s.SaveDeveloperMode(true);
        s.SaveManagerFilter("enabled");
        Assert.True(store.TryGetValue("Publish.TimeoutSeconds", out var timeout) && (double)timeout! == 45.0);
        Assert.True(store.TryGetValue("Appearance.ThemePreset", out var theme) && (string)theme! == "builtin-forest-sketch");
        Assert.True(store.TryGetValue("ToolDrawer.LastTab", out var tab) && (string)tab! == "Icons");
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("boom");
        public void Set(string key, object value) => throw new IOException("boom");
    }
}
