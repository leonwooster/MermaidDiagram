using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// AutoExportSettingsService (v1.6 Watch &amp; Auto-Export): defaults, round trip of every
/// <c>AutoExport.*</c> key, wrong types and unknown names falling back, and the rule that the
/// enabled state is never persisted.
/// </summary>
public sealed class AutoExportSettingsServiceTests
{
    [Fact]
    public void EmptyStore_GivesDefaults()
    {
        var settings = new AutoExportSettingsService(new InMemoryKeyValueStore()).Load();

        Assert.Equal(AutoExportScope.Active, settings.Scope);
        Assert.Equal(BatchExportFormat.Png, settings.Profile.Format);
        Assert.Equal(string.Empty, settings.Profile.OutputFolder);
        Assert.Null(settings.Profile.ThemePresetId);
        Assert.True(settings.Profile.OnSave);
        Assert.True(settings.Profile.OnExternalChange);
        Assert.False(settings.Profile.PackAsFolder);
        Assert.False(settings.Profile.DiagramsOnly);
        Assert.Equal(AutoExportSettings.Default, settings);
    }

    [Fact]
    public void NullStore_GivesDefaults()
    {
        var service = new AutoExportSettingsService(null);
        service.Save(new AutoExportSettings(new AutoExportProfile(BatchExportFormat.Pptx, "x"), AutoExportScope.All));
        Assert.Equal(AutoExportSettings.Default, service.Load());
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new InMemoryKeyValueStore();
        var service = new AutoExportSettingsService(store);
        var profile = new AutoExportProfile(BatchExportFormat.Pack, @"C:\docs\exports")
        {
            ThemePresetId = "builtin-forest-sketch",
            OnSave = false,
            OnExternalChange = true,
            PackAsFolder = true
        };

        service.Save(new AutoExportSettings(profile, AutoExportScope.All));
        var loaded = service.Load();

        Assert.Equal(profile, loaded.Profile);
        Assert.Equal(AutoExportScope.All, loaded.Scope);
        Assert.True(store.TryGetValue(AutoExportSettingsService.FormatKey, out var format));
        Assert.Equal("Pack", format);
        Assert.True(store.TryGetValue(AutoExportSettingsService.ScopeKey, out var scope));
        Assert.Equal("All", scope);
    }

    [Fact]
    public void EnabledState_IsNeverStored()
    {
        var store = new InMemoryKeyValueStore();
        new AutoExportSettingsService(store).Save(AutoExportSettings.Default);

        Assert.Equal(7, store.Count);
        Assert.False(store.TryGetValue("AutoExport.Enabled", out _));
        Assert.False(store.TryGetValue("AutoExport.IsEnabled", out _));
    }

    [Fact]
    public void BlankTheme_LoadsAsNull()
    {
        var store = new InMemoryKeyValueStore();
        var service = new AutoExportSettingsService(store);
        service.Save(new AutoExportSettings(new AutoExportProfile(BatchExportFormat.Svg, "out") { ThemePresetId = "  " }, AutoExportScope.Active));

        Assert.Null(service.Load().Profile.ThemePresetId);
    }

    [Theory]
    [InlineData("png", BatchExportFormat.Png)]
    [InlineData("PPTX", BatchExportFormat.Pptx)]
    [InlineData(" Deck ", BatchExportFormat.Deck)]
    [InlineData("gif", BatchExportFormat.Png)]
    [InlineData("2", BatchExportFormat.Png)]
    [InlineData("-1", BatchExportFormat.Png)]
    [InlineData("", BatchExportFormat.Png)]
    public void Format_ByNameOnly(string stored, BatchExportFormat expected)
    {
        Assert.Equal(expected, AutoExportSettingsService.ReadFormat(stored));
    }

    [Fact]
    public void WrongTypes_GiveDefaults()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(AutoExportSettingsService.FormatKey, 3L);
        store.Set(AutoExportSettingsService.OutputFolderKey, true);
        store.Set(AutoExportSettingsService.ThemePresetIdKey, 2.0);
        store.Set(AutoExportSettingsService.OnSaveKey, "abc");
        store.Set(AutoExportSettingsService.OnExternalChangeKey, 0L);
        store.Set(AutoExportSettingsService.ScopeKey, "everything");
        store.Set(AutoExportSettingsService.PackAsFolderKey, "abc");

        Assert.Equal(AutoExportSettings.Default, new AutoExportSettingsService(store).Load());
    }

    [Fact]
    public void OverlongFolder_IsIgnored()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(AutoExportSettingsService.OutputFolderKey, new string('x', AutoExportSettingsService.MaxStoredTextLength + 1));
        Assert.Equal(string.Empty, new AutoExportSettingsService(store).Load().Profile.OutputFolder);
    }

    [Fact]
    public void PersistsThroughTheSettingsFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mdapp-autoexport-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, "settings.json");
        try
        {
            var profile = new AutoExportProfile(BatchExportFormat.Pptx, Path.Combine(folder, "out")) { OnExternalChange = false };
            new AutoExportSettingsService(new PortableKeyValueStore(file)).Save(new AutoExportSettings(profile, AutoExportScope.All));

            var loaded = new AutoExportSettingsService(new PortableKeyValueStore(file)).Load();

            Assert.Equal(profile, loaded.Profile);
            Assert.Equal(AutoExportScope.All, loaded.Scope);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { /* best effort */ }
        }
    }
}
