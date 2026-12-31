using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.6 persistence contract (§4): files written by v1.5 (and minimal v1.2-era files), including
/// unknown extra properties, still load without exceptions or data loss through SessionService,
/// RecentFilesService, the window-state model, ThemePresetService and PortableKeyValueStore; and
/// every new v1.6 settings service returns its defaults from an empty store and from wrong types
/// ("abc", true for numbers, 2.0 double for ints).
/// </summary>
public sealed class BackwardCompatibilityV160Tests : IDisposable
{
    private readonly string _folder;

    public BackwardCompatibilityV160Tests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "mdapp-compat160-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    private string Write(string name, string json)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, json);
        return path;
    }

    #region session.json

    private const string SessionV15 = """
        {
          "version": 1,
          "activeIndex": 1,
          "tabs": [
            { "filePath": "C:\\docs\\a.md", "previewScrollX": 0, "previewScrollY": 120.5, "editorFirstLine": 7, "editorVerticalScroll": 88.5 },
            { "filePath": "C:\\docs\\flow.mmd", "previewScrollX": 4, "previewScrollY": 0, "editorFirstLine": 0, "editorVerticalScroll": 0, "canvasMode": true }
          ],
          "splitCompare": { "isOpen": true, "source": "tab", "filePath": "C:\\docs\\b.md", "view": "source", "ratio": 0.4 },
          "recentlyClosed": [ { "filePath": "C:\\docs\\old.md", "index": 2, "editorFirstLine": 3, "editorVerticalScroll": 1, "previewScrollX": 0, "previewScrollY": 9 } ],
          "diagramHistory": { "open": true },
          "autoExportEnabled": true
        }
        """;

    [Fact]
    public void Session_V15WithUnknownProperties_LoadsWithoutLoss()
    {
        var state = new SessionService(Write("session.json", SessionV15)).Load();

        Assert.Equal(1, state.Version);
        Assert.Equal(1, state.ActiveIndex);
        Assert.Equal(new[] { @"C:\docs\a.md", @"C:\docs\flow.mmd" }, state.Tabs.Select(t => t.FilePath));
        Assert.Equal(120.5, state.Tabs[0].PreviewScrollY);
        Assert.Equal(7, state.Tabs[0].EditorFirstLine);
        Assert.Equal(88.5, state.Tabs[0].EditorVerticalScroll);
        Assert.NotNull(state.SplitCompare);
        Assert.Equal(@"C:\docs\b.md", state.SplitCompare!.FilePath);
        Assert.Equal(@"C:\docs\old.md", Assert.Single(state.RecentlyClosed).FilePath);
    }

    [Fact]
    public void Session_V12Minimal_Loads()
    {
        var state = new SessionService(Write("session.json", """{ "tabs": [ { "filePath": "C:\\a.md" } ] }""")).Load();

        Assert.Equal(@"C:\a.md", Assert.Single(state.Tabs).FilePath);
        Assert.Null(state.SplitCompare);
        Assert.Empty(state.RecentlyClosed);
    }

    [Fact]
    public void Session_SaveKeepsVersion1()
    {
        var state = new SessionService(Write("session.json", SessionV15)).Load();
        var json = SessionService.Serialize(state);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
    }

    #endregion

    #region recent-files.json

    [Fact]
    public void RecentFiles_V15WithUnknownProperties_Loads()
    {
        var path = Write("recent-files.json", """
            [
              { "FilePath": "C:\\docs\\a.md", "FileName": "a.md", "LastOpened": "2026-11-01T10:00:00", "Pinned": true },
              { "FilePath": "C:\\docs\\b.mmd", "FileName": "b.mmd", "LastOpened": "2026-10-01T10:00:00", "Extra": { "x": 1 } }
            ]
            """);

        var service = new RecentFilesService(path);

        Assert.Equal(new[] { @"C:\docs\a.md", @"C:\docs\b.mmd" }, service.RecentFiles.Select(f => f.FilePath));
        Assert.Equal("a.md", service.RecentFiles[0].FileName);
    }

    [Fact]
    public void RecentFiles_V12Minimal_Loads()
    {
        var service = new RecentFilesService(Write("recent-files.json", """[ { "FilePath": "C:\\x.md" } ]"""));
        Assert.Equal(@"C:\x.md", Assert.Single(service.RecentFiles).FilePath);
    }

    #endregion

    #region window-state.json

    // WindowStateManager reads the fixed Data\window-state.json path with exactly this call, so
    // the model's deserialization is what has to stay compatible.
    [Fact]
    public void WindowState_V15WithUnknownProperties_Loads()
    {
        var state = JsonSerializer.Deserialize<WindowState>("""
            { "X": 10, "Y": 20, "Width": 1400, "Height": 900, "IsMaximized": true, "EditorColumnWidth": 512.5, "DiagramHistoryOpen": false }
            """);

        Assert.NotNull(state);
        Assert.Equal((10, 20, 1400, 900, true), (state!.X, state.Y, state.Width, state.Height, state.IsMaximized));
    }

    [Fact]
    public void WindowState_V12Minimal_Loads()
    {
        var state = JsonSerializer.Deserialize<WindowState>("""{ "Width": 800, "Height": 600 }""");
        Assert.Equal((800, 600, false), (state!.Width, state.Height, state.IsMaximized));
    }

    #endregion

    #region themes.json

    [Fact]
    public void Themes_V15WithUnknownProperties_Loads()
    {
        Write("themes.json", """
            {
              "version": 1,
              "presets": [
                {
                  "id": "custom-abc123def4", "name": "Team Blue", "basedOn": "builtin-default", "mode": "paired",
                  "look": "classic", "fontFamily": "Georgia, serif",
                  "light": { "primary": "#DCE7F7", "secondary": "#F3EBDD", "tertiary": "#E6F1EA", "line": "#44546A", "background": "#FFFFFF" },
                  "dark": { "primary": "#2B3A52", "secondary": "#4A3F2E", "tertiary": "#2F4537", "line": "#A8B8D0", "background": "#1E1E1E" },
                  "pptxAccent": "#123456"
                }
              ],
              "autoExportTheme": "custom-abc123def4"
            }
            """);

        var service = new ThemePresetService(_folder, new InMemoryKeyValueStore());
        var preset = Assert.Single(service.GetCustom());

        Assert.False(service.LastLoadWasCorrupt);
        Assert.Equal("custom-abc123def4", preset.Id);
        Assert.Equal("Team Blue", preset.Name);
        Assert.Equal("#DCE7F7", preset.Light.Primary.Hex);
        Assert.Equal("#1E1E1E", preset.Dark.Background.Hex);
        Assert.True(service.TryResolve("Team Blue", out _));
    }

    [Fact]
    public void Themes_MissingFile_GivesBuiltInsOnly()
    {
        var service = new ThemePresetService(_folder, null);
        Assert.Empty(service.GetCustom());
        Assert.Equal(ThemePresetService.BuiltIns.Count, service.GetAll().Count);
    }

    #endregion

    #region settings.json

    [Fact]
    public void Settings_V15File_KeepsOldKeys_AndNewServicesDefault()
    {
        var file = Write("settings.json", """
            {
              "Preview.ClickToInspect": false,
              "Editor.FontSize": 17.5,
              "Export.LastFormat": "Deck",
              "Appearance.ThemePreset": "builtin-forest-sketch",
              "Some.Future.Key": { "nested": [1, 2, 3] }
            }
            """);
        var store = new PortableKeyValueStore(file);

        Assert.True(store.TryGetValue("Export.LastFormat", out var lastFormat));
        Assert.Equal("Deck", lastFormat);
        Assert.False(new InspectorSettingsService(store).LoadClickToInspect());
        Assert.Equal(AutoExportSettings.Default, new AutoExportSettingsService(store).Load());
        Assert.Equal(DiagramCopySettings.Default, new DiagramCopySettingsService(store).Load());
        Assert.Equal(GeneratorSettings.Default, new GeneratorSettingsService(store).Load());
    }

    [Fact]
    public void Settings_V16Save_DoesNotDisturbOldKeys()
    {
        var file = Write("settings.json", """{ "Preview.ClickToInspect": false, "Unknown": "keep me" }""");

        new DiagramCopySettingsService(new PortableKeyValueStore(file)).Save(new DiagramCopySettings(3, true, DiagramClipboardFormat.Png));
        new AutoExportSettingsService(new PortableKeyValueStore(file)).Save(AutoExportSettings.Default);

        var reloaded = new PortableKeyValueStore(file);
        Assert.True(reloaded.TryGetValue("Unknown", out var unknown));
        Assert.Equal("keep me", unknown);
        Assert.False(new InspectorSettingsService(reloaded).LoadClickToInspect());
        Assert.Equal(3f, new DiagramCopySettingsService(reloaded).Load().Scale);
    }

    [Fact]
    public void Settings_CorruptFile_GivesDefaults()
    {
        var store = new PortableKeyValueStore(Write("settings.json", "{ not json"));
        Assert.Equal(AutoExportSettings.Default, new AutoExportSettingsService(store).Load());
        Assert.Equal(DiagramCopySettings.Default, new DiagramCopySettingsService(store).Load());
        Assert.Equal(GeneratorSettings.Default, new GeneratorSettingsService(store).Load());
    }

    #endregion

    #region New v1.6 settings services: defaults from empty and wrong-typed stores

    private static IEnumerable<object> WrongValues() => new object[] { "abc", true, 2.0, -7L, "" };

    [Fact]
    public void AutoExportSettings_EmptyAndWrongTypes_GiveDefaults()
    {
        Assert.Equal(AutoExportSettings.Default, new AutoExportSettingsService(new InMemoryKeyValueStore()).Load());

        string[] keys =
        {
            AutoExportSettingsService.FormatKey, AutoExportSettingsService.OutputFolderKey, AutoExportSettingsService.ThemePresetIdKey,
            AutoExportSettingsService.OnSaveKey, AutoExportSettingsService.OnExternalChangeKey, AutoExportSettingsService.ScopeKey,
            AutoExportSettingsService.PackAsFolderKey
        };
        foreach (var wrong in WrongValues())
        {
            var store = new InMemoryKeyValueStore();
            foreach (var key in keys)
            {
                // Text is a valid folder / theme value: only non-text is "wrong" for those two
                if (wrong is string && key is AutoExportSettingsService.OutputFolderKey or AutoExportSettingsService.ThemePresetIdKey) continue;
                // A bool is the right type for the three switches; "abc" etc. cover them
                if (wrong is bool && key is AutoExportSettingsService.OnSaveKey or AutoExportSettingsService.OnExternalChangeKey
                    or AutoExportSettingsService.PackAsFolderKey) continue;
                store.Set(key, wrong);
            }
            Assert.Equal(AutoExportSettings.Default, new AutoExportSettingsService(store).Load());
        }
    }

    [Fact]
    public void DiagramCopySettings_EmptyAndWrongTypes_GiveDefaults()
    {
        Assert.Equal(DiagramCopySettings.Default, new DiagramCopySettingsService(new InMemoryKeyValueStore()).Load());

        foreach (var wrong in new object[] { "abc", true, -7L, "" })
        {
            var store = new InMemoryKeyValueStore();
            store.Set(DiagramCopySettingsService.ScaleKey, wrong);
            store.Set(DiagramCopySettingsService.TransparentKey, wrong is bool ? "abc" : wrong);
            store.Set(DiagramCopySettingsService.FormatKey, wrong);
            Assert.Equal(DiagramCopySettings.Default, new DiagramCopySettingsService(store).Load());
        }

        // A double where an int-like scale is expected is still read (C12): 2.0 → 2x
        var doubles = new InMemoryKeyValueStore();
        doubles.Set(DiagramCopySettingsService.ScaleKey, 2.0);
        doubles.Set(DiagramCopySettingsService.TransparentKey, 2.0);
        doubles.Set(DiagramCopySettingsService.FormatKey, 2.0);
        Assert.Equal(DiagramCopySettings.Default, new DiagramCopySettingsService(doubles).Load());
    }

    [Fact]
    public void CanvasSettings_EmptyAndWrongTypes_GiveDefaults()
    {
        var empty = new CanvasSettingsService(new InMemoryKeyValueStore());
        Assert.Equal(CanvasSettingsService.DefaultShape, empty.LoadDefaultShape());
        Assert.Equal(CanvasSettingsService.DefaultEdgeStyle, empty.LoadEdgeStyle());
        Assert.Equal(CanvasSettingsService.DefaultHintShown, empty.LoadHintShown());

        foreach (var wrong in new object[] { "abc", true, 2.0, 3L, "" })
        {
            var store = new InMemoryKeyValueStore();
            store.Set(CanvasSettingsService.DefaultShapeKey, wrong);
            store.Set(CanvasSettingsService.EdgeStyleKey, wrong);
            // Numbers are a lenient bool (ReadBool: non-zero → true), so only text is "wrong" for the switch
            store.Set(CanvasSettingsService.HintShownKey, wrong is string ? wrong : "abc");
            var service = new CanvasSettingsService(store);
            Assert.Equal(CanvasSettingsService.DefaultShape, service.LoadDefaultShape());
            Assert.Equal(CanvasSettingsService.DefaultEdgeStyle, service.LoadEdgeStyle());
            Assert.Equal(CanvasSettingsService.DefaultHintShown, service.LoadHintShown());
        }
    }

    [Fact]
    public void GitHistorySettings_EmptyAndWrongTypes_GiveDefaults()
    {
        var empty = new GitHistorySettingsService(new InMemoryKeyValueStore());
        Assert.Equal(GitHistorySettingsService.DefaultMaxCommits, empty.LoadMaxCommits());
        Assert.Equal(GitHistorySettingsService.DefaultDimUnchanged, empty.LoadDimUnchanged());

        foreach (var wrong in new object[] { "abc", true, "" })
        {
            var store = new InMemoryKeyValueStore();
            store.Set(GitHistorySettingsService.MaxCommitsKey, wrong);
            store.Set(GitHistorySettingsService.DimUnchangedKey, wrong is bool ? "abc" : wrong);
            var service = new GitHistorySettingsService(store);
            Assert.Equal(GitHistorySettingsService.DefaultMaxCommits, service.LoadMaxCommits());
            Assert.Equal(GitHistorySettingsService.DefaultDimUnchanged, service.LoadDimUnchanged());
        }

        // PortableKeyValueStore hands ints back as double after a reload (C12)
        var doubles = new InMemoryKeyValueStore();
        doubles.Set(GitHistorySettingsService.MaxCommitsKey, 20.0);
        Assert.Equal(20, new GitHistorySettingsService(doubles).LoadMaxCommits());
    }

    [Fact]
    public void GeneratorSettings_EmptyAndWrongTypes_GiveDefaults()
    {
        Assert.Equal(GeneratorSettings.Default, new GeneratorSettingsService(new InMemoryKeyValueStore()).Load());

        foreach (var wrong in new object[] { "abc", true, "" })
        {
            var store = new InMemoryKeyValueStore();
            store.Set(GeneratorSettingsService.ModeKey, wrong);
            store.Set(GeneratorSettingsService.MaxDepthKey, wrong);
            store.Set(GeneratorSettingsService.MaxNodesKey, wrong);
            store.Set(GeneratorSettingsService.RespectGitIgnoreKey, wrong is bool ? "abc" : wrong);
            store.Set(GeneratorSettingsService.LastFolderKey, 2.0);
            Assert.Equal(GeneratorSettings.Default, new GeneratorSettingsService(store).Load());
        }

        // PortableKeyValueStore hands ints back as double after a reload (C12)
        var doubles = new InMemoryKeyValueStore();
        doubles.Set(GeneratorSettingsService.MaxDepthKey, 8.0);
        doubles.Set(GeneratorSettingsService.MaxNodesKey, 200.0);
        var loaded = new GeneratorSettingsService(doubles).Load();
        Assert.Equal(8, loaded.MaxDepth);
        Assert.Equal(200, loaded.MaxNodes);
    }

    #endregion
}
