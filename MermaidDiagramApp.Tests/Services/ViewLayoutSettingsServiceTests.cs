using System.Text.Json;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for ViewLayoutSettingsService, which remembers the Outline toggle and the
/// Split / Editor Only / Preview Only panel layout toggle across launches.
/// Every test uses an in-memory store or a settings file in its own temp folder, so the
/// user's real settings.json is never read or written.
/// </summary>
public sealed class ViewLayoutSettingsServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _settingsPath;

    public ViewLayoutSettingsServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ViewLayoutSettingsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _settingsPath = Path.Combine(_root, "settings.json");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort
        }
    }

    public static IEnumerable<object[]> AllLayouts()
    {
        foreach (var outline in new[] { false, true })
        {
            foreach (var mode in Enum.GetValues<PanelLayoutMode>())
            {
                yield return new object[] { outline, mode };
            }
        }
    }

    #region Defaults (first launch)

    [Fact]
    public void Default_IsOutlineClosedSplitViewThirtySeventy()
    {
        var defaults = ViewLayoutSettings.Default;

        Assert.False(defaults.IsOutlineOpen);
        Assert.Equal(PanelLayoutMode.Split, defaults.PanelMode);
        Assert.Equal(0.3, defaults.SplitEditorRatio);
    }

    [Fact]
    public void Load_EmptyStore_ReturnsDefaults()
    {
        var service = new ViewLayoutSettingsService(new InMemoryKeyValueStore());

        Assert.Equal(ViewLayoutSettings.Default, service.Load());
    }

    [Fact]
    public void Load_NoStore_ReturnsDefaultsAndSaveDoesNotThrow()
    {
        var service = new ViewLayoutSettingsService(store: null);

        service.Save(new ViewLayoutSettings(true, PanelLayoutMode.PreviewOnly, 0.5));

        Assert.Equal(ViewLayoutSettings.Default, service.Load());
    }

    [Fact]
    public void Load_MissingSettingsFile_ReturnsDefaultsAndCreatesNoFile()
    {
        var service = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath));

        Assert.Equal(ViewLayoutSettings.Default, service.Load());
        Assert.False(File.Exists(_settingsPath));
    }

    [Fact]
    public void Default_AppliedToPanelLayout_MatchesXamlColumns()
    {
        var state = new PanelLayoutState();

        ViewLayoutSettingsService.ApplyTo(ViewLayoutSettings.Default, state);

        Assert.Equal(PanelLayoutMode.Split, state.Mode);
        Assert.Equal(PanelWidth.Star(3), state.EditorWidth);
        Assert.Equal(PanelWidth.Star(7), state.PreviewWidth);
        Assert.True(state.IsSplitterVisible);
    }

    #endregion

    #region Save / load round-trip

    [Theory]
    [MemberData(nameof(AllLayouts))]
    public void SaveThenLoad_InMemory_RoundTripsOutlineAndPanelMode(bool outline, PanelLayoutMode mode)
    {
        var store = new InMemoryKeyValueStore();
        var expected = new ViewLayoutSettings(outline, mode, 0.45);

        new ViewLayoutSettingsService(store).Save(expected);

        Assert.Equal(expected, new ViewLayoutSettingsService(store).Load());
    }

    [Theory]
    [MemberData(nameof(AllLayouts))]
    public void SaveThenLoad_ThroughSettingsFile_SurvivesRestart(bool outline, PanelLayoutMode mode)
    {
        var expected = new ViewLayoutSettings(outline, mode, 0.62);
        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Save(expected);

        // A fresh store re-reads the file, like the next app launch
        var reloaded = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();

        Assert.Equal(expected, reloaded);
    }

    [Fact]
    public void Save_WritesReadableKeysAndValues()
    {
        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath))
            .Save(new ViewLayoutSettings(true, PanelLayoutMode.PreviewOnly, 0.25));

        using var doc = JsonDocument.Parse(File.ReadAllText(_settingsPath));
        var root = doc.RootElement;
        Assert.True(root.GetProperty(ViewLayoutSettingsService.OutlineOpenKey).GetBoolean());
        Assert.Equal("PreviewOnly", root.GetProperty(ViewLayoutSettingsService.PanelModeKey).GetString());
        Assert.Equal(0.25, root.GetProperty(ViewLayoutSettingsService.SplitEditorRatioKey).GetDouble());
    }

    [Fact]
    public void Save_LaterToggleOverwritesEarlierValue()
    {
        var service = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath));
        service.Save(new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.3));
        service.Save(new ViewLayoutSettings(false, PanelLayoutMode.PreviewOnly, 0.3));

        var reloaded = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();

        Assert.False(reloaded.IsOutlineOpen);
        Assert.Equal(PanelLayoutMode.PreviewOnly, reloaded.PanelMode);
    }

    [Fact]
    public void Save_PreservesOtherSettingsInTheSameFile()
    {
        File.WriteAllText(_settingsPath, """
            {
              "MarkdownFontSize": 18,
              "ShowKeyboardShortcutTips": false,
              "Mermaid.LastAutomaticUpdateCheckUtc": "2026-12-31T12:00:00.0000000+00:00"
            }
            """);

        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath))
            .Save(new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.3));

        var store = new PortableKeyValueStore(_settingsPath);
        Assert.True(store.TryGetValue("MarkdownFontSize", out var fontSize));
        Assert.Equal(18d, Convert.ToDouble(fontSize));
        Assert.True(store.TryGetValue("ShowKeyboardShortcutTips", out var tips));
        Assert.Equal(false, tips);
        Assert.True(store.TryGetValue("Mermaid.LastAutomaticUpdateCheckUtc", out var lastCheck));
        Assert.Equal("2026-12-31T12:00:00.0000000+00:00", lastCheck);
        Assert.True(new ViewLayoutSettingsService(store).Load().IsOutlineOpen);
    }

    [Fact]
    public void Save_UsesSingleBatchedWrite()
    {
        var store = new CountingStore();

        new ViewLayoutSettingsService(store).Save(new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.4));

        Assert.Equal(1, store.SetManyCalls);
        Assert.Equal(0, store.SetCalls);
        Assert.Equal(3, store.Values.Count);
    }

    [Fact]
    public void Save_StoreThrows_DoesNotThrow()
    {
        var service = new ViewLayoutSettingsService(new ThrowingStore());

        var ex = Record.Exception(() => service.Save(ViewLayoutSettings.Default));

        Assert.Null(ex);
    }

    [Fact]
    public void Save_OutOfRangeRatio_IsClampedBeforeWriting()
    {
        var store = new InMemoryKeyValueStore();

        new ViewLayoutSettingsService(store).Save(new ViewLayoutSettings(false, PanelLayoutMode.Split, 0.99));

        Assert.Equal(ViewLayoutSettingsService.MaxSplitEditorRatio, new ViewLayoutSettingsService(store).Load().SplitEditorRatio);
    }

    #endregion

    #region Invalid / corrupt data

    [Fact]
    public void Load_StoreThrows_ReturnsDefaults()
    {
        var service = new ViewLayoutSettingsService(new ThrowingStore());

        Assert.Equal(ViewLayoutSettings.Default, service.Load());
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{ \"ViewLayout.OutlineOpen\": true, ")]
    [InlineData("[1, 2, 3]")]
    [InlineData("null")]
    [InlineData("\"just a string\"")]
    [InlineData("")]
    [InlineData("   ")]
    public void Load_CorruptSettingsFile_ReturnsDefaultsWithoutThrowing(string content)
    {
        File.WriteAllText(_settingsPath, content);

        var settings = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();

        Assert.Equal(ViewLayoutSettings.Default, settings);
    }

    [Fact]
    public void Load_BinaryGarbageFile_ReturnsDefaults()
    {
        File.WriteAllBytes(_settingsPath, new byte[] { 0xFF, 0xFE, 0x00, 0x01, 0x80, 0x7B, 0x22 });

        var settings = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();

        Assert.Equal(ViewLayoutSettings.Default, settings);
    }

    [Fact]
    public void CorruptSettingsFile_IsBackedUpBeforeBeingReplaced()
    {
        const string corrupt = "{ \"MarkdownFontSize\": 18, broken";
        File.WriteAllText(_settingsPath, corrupt);

        var service = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath));
        service.Save(new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.3));

        Assert.Equal(corrupt, File.ReadAllText(_settingsPath + ".corrupt"));
        var reloaded = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();
        Assert.True(reloaded.IsOutlineOpen);
        Assert.Equal(PanelLayoutMode.EditorOnly, reloaded.PanelMode);
    }

    [Fact]
    public void Load_WrongValueTypes_FallBackPerSetting()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.OutlineOpenKey, 42L);
        store.Set(ViewLayoutSettingsService.PanelModeKey, "PreviewOnly");
        store.Set(ViewLayoutSettingsService.SplitEditorRatioKey, "abc");

        var settings = new ViewLayoutSettingsService(store).Load();

        // A bad value only resets itself, not the other toggles
        Assert.False(settings.IsOutlineOpen);
        Assert.Equal(PanelLayoutMode.PreviewOnly, settings.PanelMode);
        Assert.Equal(ViewLayoutSettings.DefaultSplitEditorRatio, settings.SplitEditorRatio);
    }

    [Theory]
    [InlineData("Sideways")]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("99")]
    [InlineData("-1")]
    public void Load_UnknownPanelMode_FallsBackToSplit(string stored)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.PanelModeKey, stored);
        store.Set(ViewLayoutSettingsService.OutlineOpenKey, true);

        var settings = new ViewLayoutSettingsService(store).Load();

        Assert.Equal(PanelLayoutMode.Split, settings.PanelMode);
        Assert.True(settings.IsOutlineOpen);
    }

    [Theory]
    [InlineData("editoronly", PanelLayoutMode.EditorOnly)]
    [InlineData(" PreviewOnly ", PanelLayoutMode.PreviewOnly)]
    [InlineData("SPLIT", PanelLayoutMode.Split)]
    public void Load_PanelModeNames_AreCaseAndWhitespaceTolerant(string stored, PanelLayoutMode expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.PanelModeKey, stored);

        Assert.Equal(expected, new ViewLayoutSettingsService(store).Load().PanelMode);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("False", false)]
    public void Load_OutlineStoredAsString_IsAccepted(string stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.OutlineOpenKey, stored);

        Assert.Equal(expected, new ViewLayoutSettingsService(store).Load().IsOutlineOpen);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(-0.5)]
    [InlineData(5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Load_InvalidSplitRatio_FallsBackToDefault(double stored)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.SplitEditorRatioKey, stored);

        Assert.Equal(ViewLayoutSettings.DefaultSplitEditorRatio, new ViewLayoutSettingsService(store).Load().SplitEditorRatio);
    }

    [Theory]
    [InlineData(0.02, 0.1)]
    [InlineData(0.97, 0.9)]
    [InlineData(0.5, 0.5)]
    public void Load_SplitRatioNearEdges_IsClamped(double stored, double expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.SplitEditorRatioKey, stored);

        Assert.Equal(expected, new ViewLayoutSettingsService(store).Load().SplitEditorRatio);
    }

    [Fact]
    public void Load_HandEditedFileWithIntegerAndStringValues_IsAccepted()
    {
        File.WriteAllText(_settingsPath, """
            { "ViewLayout.OutlineOpen": "true", "ViewLayout.PanelMode": "EditorOnly", "ViewLayout.SplitEditorRatio": "0.4" }
            """);

        var settings = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();

        Assert.Equal(new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.4), settings);
    }

    #endregion

    #region Atomic writes

    [Fact]
    public void Save_LeavesNoTempFileBehind()
    {
        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath))
            .Save(new ViewLayoutSettings(true, PanelLayoutMode.Split, 0.3));

        Assert.True(File.Exists(_settingsPath));
        Assert.False(File.Exists(_settingsPath + ".tmp"));
    }

    [Fact]
    public void Save_StaleTempFileFromCrashedWrite_DoesNotAffectLoadOrSave()
    {
        File.WriteAllText(_settingsPath, """{ "ViewLayout.OutlineOpen": true }""");
        File.WriteAllText(_settingsPath + ".tmp", "{ half-written");

        var service = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath));
        Assert.True(service.Load().IsOutlineOpen);

        service.Save(new ViewLayoutSettings(false, PanelLayoutMode.EditorOnly, 0.3));

        var reloaded = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();
        Assert.Equal(PanelLayoutMode.EditorOnly, reloaded.PanelMode);
        Assert.False(File.Exists(_settingsPath + ".tmp"));
    }

    [Fact]
    public void Save_CreatesMissingDataFolder()
    {
        var nested = Path.Combine(_root, "Data", "nested", "settings.json");

        new ViewLayoutSettingsService(new PortableKeyValueStore(nested))
            .Save(new ViewLayoutSettings(true, PanelLayoutMode.PreviewOnly, 0.3));

        Assert.True(new ViewLayoutSettingsService(new PortableKeyValueStore(nested)).Load().IsOutlineOpen);
    }

    [Fact]
    public void Save_UnchangedValues_DoNotRewriteFile()
    {
        var settings = new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.3);
        var service = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath));
        service.Save(settings);
        var past = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_settingsPath, past);

        service.Save(settings);

        Assert.Equal(past, File.GetLastWriteTimeUtc(_settingsPath));
    }

    #endregion

    #region Startup restoration

    [Theory]
    [MemberData(nameof(AllLayouts))]
    public void Restart_RestoresPanelLayoutAndOutlineExactly(bool outline, PanelLayoutMode mode)
    {
        // Session 1: user picks a layout; the window saves it on toggle
        var session1 = new PanelLayoutState();
        session1.SetMode(mode, PanelWidth.Star(3), PanelWidth.Star(7));
        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath))
            .Save(ViewLayoutSettingsService.Capture(outline, session1));

        // Session 2: fresh window state, restored from the file at startup
        var session2 = new PanelLayoutState();
        var restored = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();
        ViewLayoutSettingsService.ApplyTo(restored, session2);

        Assert.Equal(outline, restored.IsOutlineOpen);
        Assert.Equal(mode, session2.Mode);
        Assert.Equal(session1.EditorWidth, session2.EditorWidth);
        Assert.Equal(session1.PreviewWidth, session2.PreviewWidth);
        Assert.Equal(session1.IsSplitterVisible, session2.IsSplitterVisible);
        Assert.Equal(session1.Label, session2.Label);
        Assert.Equal(session1.Glyph, session2.Glyph);
    }

    [Fact]
    public void Restore_EditorOnly_HidesPreviewAndSplitter()
    {
        var state = new PanelLayoutState();

        ViewLayoutSettingsService.ApplyTo(new ViewLayoutSettings(false, PanelLayoutMode.EditorOnly, 0.3), state);

        Assert.True(state.IsEditorVisible);
        Assert.False(state.IsPreviewVisible);
        Assert.False(state.IsSplitterVisible);
        Assert.Equal(PanelWidth.Star(1), state.EditorWidth);
        Assert.True(state.PreviewWidth.IsCollapsed);
        Assert.Equal("Editor", state.Label);
    }

    [Fact]
    public void Restore_PreviewOnly_HidesEditorAndSplitter()
    {
        var state = new PanelLayoutState();

        ViewLayoutSettingsService.ApplyTo(new ViewLayoutSettings(true, PanelLayoutMode.PreviewOnly, 0.3), state);

        Assert.False(state.IsEditorVisible);
        Assert.True(state.IsPreviewVisible);
        Assert.False(state.IsSplitterVisible);
        Assert.True(state.EditorWidth.IsCollapsed);
        Assert.Equal(PanelWidth.Star(1), state.PreviewWidth);
        Assert.Equal("Preview", state.Label);
    }

    [Fact]
    public void Restart_RemembersDraggedSplitRatio()
    {
        // Splitter dragged to 400px / 600px, then the window closes (widths captured, saved)
        var session1 = new PanelLayoutState();
        session1.CaptureSplitWidths(PanelWidth.Pixel(400), PanelWidth.Pixel(600));
        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath))
            .Save(ViewLayoutSettingsService.Capture(false, session1));

        var session2 = new PanelLayoutState();
        ViewLayoutSettingsService.ApplyTo(
            new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load(), session2);

        Assert.Equal(PanelLayoutMode.Split, session2.Mode);
        Assert.Equal(PanelWidth.Star(4), session2.EditorWidth);
        Assert.Equal(PanelWidth.Star(6), session2.PreviewWidth);
    }

    [Fact]
    public void Restart_InEditorOnly_ReturnsToSavedSplitRatioWhenSwitchingBack()
    {
        var session1 = new PanelLayoutState();
        session1.SetMode(PanelLayoutMode.EditorOnly, PanelWidth.Star(5), PanelWidth.Star(5));
        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath))
            .Save(ViewLayoutSettingsService.Capture(false, session1));

        var session2 = new PanelLayoutState();
        ViewLayoutSettingsService.ApplyTo(
            new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load(), session2);
        session2.SetMode(PanelLayoutMode.Split, session2.EditorWidth, session2.PreviewWidth);

        Assert.Equal(PanelWidth.Star(5), session2.EditorWidth);
        Assert.Equal(PanelWidth.Star(5), session2.PreviewWidth);
    }

    [Fact]
    public void Restart_AfterCorruptFile_StartsInDefaultLayout()
    {
        File.WriteAllText(_settingsPath, "{{{{");
        var state = new PanelLayoutState();

        var settings = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();
        ViewLayoutSettingsService.ApplyTo(settings, state);

        Assert.False(settings.IsOutlineOpen);
        Assert.Equal(PanelLayoutMode.Split, state.Mode);
        Assert.Equal(PanelWidth.Star(3), state.EditorWidth);
        Assert.Equal(PanelWidth.Star(7), state.PreviewWidth);
    }

    #endregion

    #region Ratio helpers

    [Theory]
    [InlineData(3, 7, PanelWidthUnit.Star, 0.3)]
    [InlineData(300, 700, PanelWidthUnit.Pixel, 0.3)]
    [InlineData(1, 1, PanelWidthUnit.Star, 0.5)]
    [InlineData(1, 99, PanelWidthUnit.Pixel, 0.1)]
    [InlineData(99, 1, PanelWidthUnit.Star, 0.9)]
    public void GetEditorRatio_SameUnits_ReturnsClampedShare(double editor, double preview, PanelWidthUnit unit, double expected)
    {
        var ratio = ViewLayoutSettingsService.GetEditorRatio(new PanelWidth(editor, unit), new PanelWidth(preview, unit));

        Assert.Equal(expected, ratio);
    }

    [Fact]
    public void GetEditorRatio_IncomparableWidths_ReturnsNull()
    {
        Assert.Null(ViewLayoutSettingsService.GetEditorRatio(PanelWidth.Pixel(300), PanelWidth.Star(7)));
        Assert.Null(ViewLayoutSettingsService.GetEditorRatio(new PanelWidth(0, PanelWidthUnit.Auto), new PanelWidth(0, PanelWidthUnit.Auto)));
        Assert.Null(ViewLayoutSettingsService.GetEditorRatio(PanelWidth.Pixel(0), PanelWidth.Pixel(600)));
    }

    [Fact]
    public void Capture_IncomparableSplitWidths_SavesDefaultRatio()
    {
        var state = new PanelLayoutState();
        state.CaptureSplitWidths(PanelWidth.Pixel(250), PanelWidth.Star(1));

        Assert.Equal(ViewLayoutSettings.DefaultSplitEditorRatio, ViewLayoutSettingsService.Capture(false, state).SplitEditorRatio);
    }

    [Theory]
    [InlineData(0.3, 3, 7)]
    [InlineData(0.45, 4.5, 5.5)]
    [InlineData(0.0, 1, 9)]
    [InlineData(double.NaN, 3, 7)]
    public void GetSplitWidths_ReturnsStarColumns(double ratio, double editor, double preview)
    {
        var (editorWidth, previewWidth) = ViewLayoutSettingsService.GetSplitWidths(ratio);

        Assert.Equal(PanelWidth.Star(editor), editorWidth);
        Assert.Equal(PanelWidth.Star(preview), previewWidth);
    }

    #endregion

    #region Synchronized scrolling

    [Fact]
    public void Default_SyncScrollIsEnabled()
    {
        Assert.True(ViewLayoutSettings.Default.IsSyncScrollEnabled);
        Assert.True(new ViewLayoutSettings(false, PanelLayoutMode.Split, 0.3).IsSyncScrollEnabled);
    }

    [Fact]
    public void Load_NoSyncScrollKey_IsEnabled()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.OutlineOpenKey, true);

        Assert.True(new ViewLayoutSettingsService(store).Load().IsSyncScrollEnabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveSyncScrollEnabled_ThenLoad_RoundTrips(bool enabled)
    {
        var store = new InMemoryKeyValueStore();

        new ViewLayoutSettingsService(store).SaveSyncScrollEnabled(enabled);

        Assert.Equal(enabled, new ViewLayoutSettingsService(store).Load().IsSyncScrollEnabled);
    }

    [Fact]
    public void SaveSyncScrollEnabled_ThroughSettingsFile_SurvivesRestart()
    {
        new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).SaveSyncScrollEnabled(false);

        var reloaded = new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load();

        Assert.False(reloaded.IsSyncScrollEnabled);
        using var doc = JsonDocument.Parse(File.ReadAllText(_settingsPath));
        Assert.False(doc.RootElement.GetProperty("ViewLayout.SyncScrollEnabled").GetBoolean());
    }

    [Fact]
    public void SyncScrollKey_HasTheDocumentedName()
    {
        Assert.Equal("ViewLayout.SyncScrollEnabled", ViewLayoutSettingsService.SyncScrollEnabledKey);
    }

    [Fact]
    public void Save_LayoutSnapshot_DoesNotOverwriteSyncScroll()
    {
        // The layout is saved on close from Capture(), which doesn't know the sync toggle
        var store = new InMemoryKeyValueStore();
        var service = new ViewLayoutSettingsService(store);
        service.SaveSyncScrollEnabled(false);

        service.Save(ViewLayoutSettingsService.Capture(true, new PanelLayoutState()));

        var reloaded = new ViewLayoutSettingsService(store).Load();
        Assert.False(reloaded.IsSyncScrollEnabled);
        Assert.True(reloaded.IsOutlineOpen);
    }

    [Fact]
    public void SaveSyncScrollEnabled_DoesNotTouchOtherLayoutValues()
    {
        var store = new InMemoryKeyValueStore();
        var service = new ViewLayoutSettingsService(store);
        service.Save(new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.4));

        service.SaveSyncScrollEnabled(false);

        Assert.Equal(new ViewLayoutSettings(true, PanelLayoutMode.EditorOnly, 0.4, IsSyncScrollEnabled: false),
            new ViewLayoutSettingsService(store).Load());
    }

    [Theory]
    [InlineData("false", false)]
    [InlineData(" True ", true)]
    [InlineData("FALSE", false)]
    public void Load_SyncScrollStoredAsString_IsParsed(string stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.SyncScrollEnabledKey, stored);

        Assert.Equal(expected, new ViewLayoutSettingsService(store).Load().IsSyncScrollEnabled);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("")]
    [InlineData("0")]
    [InlineData(0d)]
    [InlineData(1d)]
    public void Load_InvalidSyncScrollValue_FallsBackToEnabled(object stored)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(ViewLayoutSettingsService.SyncScrollEnabledKey, stored);
        store.Set(ViewLayoutSettingsService.PanelModeKey, "PreviewOnly");

        var loaded = new ViewLayoutSettingsService(store).Load();

        Assert.True(loaded.IsSyncScrollEnabled);
        // One bad value doesn't reset the others
        Assert.Equal(PanelLayoutMode.PreviewOnly, loaded.PanelMode);
    }

    [Fact]
    public void Load_CorruptSettingsFile_SyncScrollIsEnabled()
    {
        File.WriteAllText(_settingsPath, "{ \"ViewLayout.SyncScrollEnabled\": false, ");

        Assert.True(new ViewLayoutSettingsService(new PortableKeyValueStore(_settingsPath)).Load().IsSyncScrollEnabled);
    }

    [Fact]
    public void SaveSyncScrollEnabled_NoStoreOrThrowingStore_DoesNotThrow()
    {
        Assert.Null(Record.Exception(() => new ViewLayoutSettingsService(store: null).SaveSyncScrollEnabled(false)));
        Assert.Null(Record.Exception(() => new ViewLayoutSettingsService(new ThrowingStore()).SaveSyncScrollEnabled(false)));
        Assert.True(new ViewLayoutSettingsService(new ThrowingStore()).Load().IsSyncScrollEnabled);
    }

    [Fact]
    public void Capture_CarriesSyncScrollFlag()
    {
        Assert.True(ViewLayoutSettingsService.Capture(false, new PanelLayoutState()).IsSyncScrollEnabled);
        Assert.False(ViewLayoutSettingsService.Capture(false, new PanelLayoutState(), isSyncScrollEnabled: false).IsSyncScrollEnabled);
    }

    #endregion

    #region Test doubles

    private sealed class CountingStore : IKeyValueStore
    {
        public Dictionary<string, object> Values { get; } = new();
        public int SetCalls { get; private set; }
        public int SetManyCalls { get; private set; }

        public bool TryGetValue(string key, out object? value)
        {
            var found = Values.TryGetValue(key, out var stored);
            value = stored;
            return found;
        }

        public void Set(string key, object value)
        {
            SetCalls++;
            Values[key] = value;
        }

        public void SetMany(IEnumerable<KeyValuePair<string, object>> values)
        {
            SetManyCalls++;
            foreach (var pair in values)
            {
                Values[pair.Key] = pair.Value;
            }
        }
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("disk gone");

        public void Set(string key, object value) => throw new IOException("disk gone");

        public void SetMany(IEnumerable<KeyValuePair<string, object>> values) => throw new IOException("disk gone");
    }

    #endregion
}
