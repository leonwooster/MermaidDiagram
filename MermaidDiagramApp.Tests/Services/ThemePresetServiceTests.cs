using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for ThemePresetService: built-ins, themes.json (missing / corrupt / partial / hostile
/// files, always in a per-test temp folder), custom preset CRUD, id and name rules, the 50 preset
/// limit, resolving by id / slug / name, and the active preset setting.
/// </summary>
public sealed class ThemePresetServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _filePath;
    private readonly InMemoryKeyValueStore _store = new();
    private int _nextId;

    public ThemePresetServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ThemePresetServiceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _filePath = Path.Combine(_root, "themes.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private ThemePresetService CreateService() => new(_root, _store, () => $"custom-test{++_nextId:D4}");

    private static ThemePreset CustomDraft(string name, ThemePresetMode mode = ThemePresetMode.Paired) =>
        ThemePresetService.BuiltIns[1] with { Id = string.Empty, Name = name, IsBuiltIn = false, Mode = mode };

    private void WriteFile(string json) => File.WriteAllText(_filePath, json);

    #region Built-ins

    [Fact]
    public void BuiltIns_AreTheSixSpecPresets_InMenuOrder()
    {
        Assert.Equal(new[]
        {
            "builtin-default", "builtin-slate-editorial", "builtin-forest-sketch",
            "builtin-midnight-neon", "builtin-warm-paper", "builtin-high-contrast"
        }, ThemePresetService.BuiltIns.Select(p => p.Id));
        Assert.All(ThemePresetService.BuiltIns, p => Assert.True(p.IsBuiltIn));
        Assert.Same(ThemePresetService.BuiltIns[0], ThemePresetService.DefaultPreset);
    }

    [Fact]
    public void BuiltIns_ModesLooksAndFonts_MatchTheSpec()
    {
        var byId = ThemePresetService.BuiltIns.ToDictionary(p => p.Id);

        Assert.Equal(ThemePresetMode.Paired, byId["builtin-default"].Mode);
        Assert.Null(byId["builtin-default"].FontFamily);
        Assert.Equal(DiagramLook.HandDrawn, byId["builtin-forest-sketch"].Look);
        Assert.Equal(ThemePresetMode.Dark, byId["builtin-midnight-neon"].Mode);
        Assert.Equal(ThemePresetMode.Light, byId["builtin-warm-paper"].Mode);
        Assert.Equal("Georgia, 'Times New Roman', serif", byId["builtin-slate-editorial"].FontFamily);
        Assert.All(ThemePresetService.BuiltIns.Where(p => p.Id != "builtin-forest-sketch"), p => Assert.Equal(DiagramLook.Classic, p.Look));
    }

    [Fact]
    public void BuiltIns_HaveUniqueNames()
    {
        Assert.Equal(ThemePresetService.BuiltIns.Count, ThemePresetService.BuiltIns.Select(p => p.Name.ToLowerInvariant()).Distinct().Count());
    }

    [Fact]
    public void SampleDiagrams_StartWithFlowchart_AndCoverFourKinds()
    {
        Assert.Equal(new[] { "Flowchart", "Sequence", "State", "Class" }, ThemePresetService.SampleDiagrams.Select(s => s.Key));
        Assert.StartsWith("flowchart", ThemePresetService.SampleDiagrams[0].Value);
        Assert.StartsWith("sequenceDiagram", ThemePresetService.SampleDiagrams[1].Value);
    }

    #endregion

    #region Loading

    [Fact]
    public void MissingFile_GivesBuiltInsOnly_NoCorruptFlag()
    {
        var service = CreateService();

        Assert.Equal(ThemePresetService.BuiltIns.Select(p => p.Id), service.GetAll().Select(p => p.Id));
        Assert.Empty(service.GetCustom());
        Assert.False(service.LastLoadWasCorrupt);
    }

    [Fact]
    public void CorruptFile_IsMovedAside_AndFlagged()
    {
        WriteFile("{ not json");
        var service = CreateService();

        Assert.Empty(service.GetCustom());
        Assert.True(service.LastLoadWasCorrupt);
        Assert.True(File.Exists(_filePath + ".corrupt"));
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void CorruptFile_ReplacesAnOlderBackup()
    {
        File.WriteAllText(_filePath + ".corrupt", "old backup");
        WriteFile("[1, 2");
        CreateService().GetAll();

        Assert.Equal("[1, 2", File.ReadAllText(_filePath + ".corrupt"));
    }

    [Fact]
    public void NonObjectJson_IsCorrupt()
    {
        WriteFile("[]");
        var service = CreateService();
        service.GetAll();
        Assert.True(service.LastLoadWasCorrupt);
    }

    [Fact]
    public void ValidFile_LoadsCustomPresets_WithCommentsTrailingCommasAndAnyCase()
    {
        WriteFile("""
            {
              // written by a newer build
              "Version": 3,
              "futureField": { "x": 1 },
              "PRESETS": [
                {
                  "ID": "custom-7f3a9c",
                  "Name": "Team Blue",
                  "basedOn": "builtin-slate-editorial",
                  "mode": "PAIRED",
                  "look": "handdrawn",
                  "fontFamily": "Georgia, serif",
                  "light": { "primary": "#DCE7F7", "secondary": "#F3EBDD", "tertiary": "#E6F1EA", "line": "#44546A", "background": "#FFFFFF", },
                  "dark":  { "primary": "#2B3A52", "secondary": "#4A3F2E", "tertiary": "#2F4537", "line": "#A8B8D0", "background": "#1E1E1E" },
                  "unknown": true,
                },
              ],
            }
            """);

        var preset = Assert.Single(CreateService().GetCustom());

        Assert.Equal("custom-7f3a9c", preset.Id);
        Assert.Equal("Team Blue", preset.Name);
        Assert.False(preset.IsBuiltIn);
        Assert.Equal("builtin-slate-editorial", preset.BasedOn);
        Assert.Equal(ThemePresetMode.Paired, preset.Mode);
        Assert.Equal(DiagramLook.HandDrawn, preset.Look);
        Assert.Equal("Georgia, serif", preset.FontFamily);
        Assert.Equal("#DCE7F7", preset.Light.Primary.Hex);
        Assert.Equal("#1E1E1E", preset.Dark.Background.Hex);
    }

    [Theory]
    [InlineData("builtin-hack")]
    [InlineData("BUILTIN-default")]
    [InlineData("custom-")]
    [InlineData("custom-abc")]          // fewer than 6 characters
    [InlineData("custom-ABCDEF")]       // upper case
    [InlineData("custom-abc def")]
    [InlineData("custom-../../evil")]
    [InlineData("mine-123456")]
    [InlineData("custom-abcdefghijklmnopqrstuvwxyz0123456")] // more than 32
    public void InvalidIds_AreDropped(string id)
    {
        WriteFile(JsonSerializer.Serialize(new { version = 1, presets = new[] { new { id, name = "X" } } }));
        Assert.Empty(CreateService().GetCustom());
    }

    [Fact]
    public void DuplicateIdsAndNames_FirstWins_BuiltInNamesRejected()
    {
        WriteFile("""
            { "presets": [
              { "id": "custom-aaaaaa", "name": "One" },
              { "id": "custom-aaaaaa", "name": "Two" },
              { "id": "custom-bbbbbb", "name": "one" },
              { "id": "custom-cccccc", "name": "Slate Editorial" },
              { "id": "custom-dddddd", "name": "Four" }
            ] }
            """);

        Assert.Equal(new[] { "One", "Four" }, CreateService().GetCustom().Select(p => p.Name));
    }

    [Theory]
    [InlineData("""{ "id": "custom-aaaaaa" }""")]
    [InlineData("""{ "id": "custom-aaaaaa", "name": "   " }""")]
    [InlineData("""{ "id": "custom-aaaaaa", "name": 42 }""")]
    [InlineData("""{ "id": 7, "name": "X" }""")]
    [InlineData("\"custom-aaaaaa\"")]
    [InlineData("null")]
    public void PresetsWithoutIdOrName_AreDropped(string item)
    {
        WriteFile("{ \"presets\": [" + item + "] }");
        var service = CreateService();
        Assert.Empty(service.GetCustom());
        Assert.False(service.LastLoadWasCorrupt);
    }

    [Fact]
    public void NameLongerThanSixty_IsDropped()
    {
        WriteFile(JsonSerializer.Serialize(new { presets = new[] { new { id = "custom-aaaaaa", name = new string('n', 61) } } }));
        Assert.Empty(CreateService().GetCustom());
    }

    [Fact]
    public void UnknownModeAndLook_FallBackToPairedAndClassic()
    {
        WriteFile("""{ "presets": [ { "id": "custom-aaaaaa", "name": "X", "mode": "sepia", "look": 3 } ] }""");

        var preset = Assert.Single(CreateService().GetCustom());
        Assert.Equal(ThemePresetMode.Paired, preset.Mode);
        Assert.Equal(DiagramLook.Classic, preset.Look);
    }

    [Fact]
    public void InvalidColourSlot_FallsBackToTheDefaultPresetSlot_PresetStillLoads()
    {
        WriteFile("""
            { "presets": [ { "id": "custom-aaaaaa", "name": "X",
              "light": { "primary": "red", "secondary": "#abc", "tertiary": "#12345", "line": 5, "background": "#FFFFFF" },
              "dark":  { "primary": "#000000", "secondary": "#000000", "tertiary": "#000000", "line": "#zzzzzz", "background": "#000000" } } ] }
            """);

        var preset = Assert.Single(CreateService().GetCustom());
        var fallback = ThemePresetService.DefaultPreset;

        Assert.Equal(fallback.Light.Primary, preset.Light.Primary);
        Assert.Equal("#AABBCC", preset.Light.Secondary.Hex);
        Assert.Equal(fallback.Light.Tertiary, preset.Light.Tertiary);
        Assert.Equal(fallback.Light.Line, preset.Light.Line);
        Assert.Equal(fallback.Dark.Line, preset.Dark.Line);
    }

    [Fact]
    public void PairedPresetMissingAPalette_CopiesThePresentOne()
    {
        WriteFile("""{ "presets": [ { "id": "custom-aaaaaa", "name": "X", "mode": "paired", "dark": { "primary": "#101010", "secondary": "#202020", "tertiary": "#303030", "line": "#E0E0E0", "background": "#000000" } } ] }""");

        var preset = Assert.Single(CreateService().GetCustom());
        Assert.Equal(preset.Dark, preset.Light);
        Assert.Equal("#101010", preset.Light.Primary.Hex);
    }

    [Fact]
    public void SingleModePreset_IgnoresTheOtherPalette()
    {
        WriteFile("""
            { "presets": [ { "id": "custom-aaaaaa", "name": "X", "mode": "light",
              "light": { "primary": "#F0F0F0", "secondary": "#F0F0F0", "tertiary": "#F0F0F0", "line": "#333333", "background": "#FFFFFF" },
              "dark":  { "primary": "#000000", "secondary": "#000000", "tertiary": "#000000", "line": "#FFFFFF", "background": "#000000" } } ] }
            """);

        var preset = Assert.Single(CreateService().GetCustom());
        Assert.Equal(preset.Light, preset.Dark);
        Assert.Equal("#F0F0F0", preset.PaletteFor(appIsDark: true).Primary.Hex);
    }

    [Fact]
    public void PresetWithNoPalettes_UsesTheDefaultPalettes()
    {
        WriteFile("""{ "presets": [ { "id": "custom-aaaaaa", "name": "X" } ] }""");

        var preset = Assert.Single(CreateService().GetCustom());
        Assert.Equal(ThemePresetService.DefaultPreset.Light, preset.Light);
        Assert.Equal(ThemePresetService.DefaultPreset.Dark, preset.Dark);
    }

    [Fact]
    public void FontFamily_IsSanitisedOnLoad()
    {
        WriteFile("""{ "presets": [ { "id": "custom-aaaaaa", "name": "X", "fontFamily": "Arial; } body { background: url(x) </style>" } ] }""");

        var font = Assert.Single(CreateService().GetCustom()).FontFamily;
        Assert.NotNull(font);
        Assert.DoesNotContain(";", font);
        Assert.DoesNotContain("{", font);
        Assert.DoesNotContain("<", font);
        Assert.DoesNotContain("(", font);
    }

    [Fact]
    public void MoreThanFiftyPresets_OnlyFiftyAreRead()
    {
        var presets = Enumerable.Range(0, 60).Select(i => new { id = $"custom-p{i:D6}", name = $"Preset {i}" });
        WriteFile(JsonSerializer.Serialize(new { version = 1, presets }));

        var custom = CreateService().GetCustom();
        Assert.Equal(ThemePresetService.MaxCustomPresets, custom.Count);
        Assert.Equal("Preset 49", custom[^1].Name);
    }

    [Fact]
    public void MissingPresetsArray_IsAnEmptyValidFile()
    {
        WriteFile("""{ "version": 1 }""");
        var service = CreateService();
        Assert.Empty(service.GetCustom());
        Assert.False(service.LastLoadWasCorrupt);
    }

    #endregion

    #region Saving

    [Fact]
    public void SaveCustom_ForksABuiltIn_WithANewIdAndBasedOn()
    {
        var service = CreateService();
        var edited = ThemePresetService.BuiltIns[2] with { Name = "My Forest" };

        var result = service.SaveCustom(edited);

        Assert.True(result.Success);
        Assert.True(result.Persisted);
        Assert.Equal("custom-test0001", result.Preset!.Id);
        Assert.False(result.Preset.IsBuiltIn);
        Assert.Equal("builtin-forest-sketch", result.Preset.BasedOn);
        Assert.Equal(DiagramLook.HandDrawn, result.Preset.Look);
        Assert.Equal(7, service.GetAll().Count);
    }

    [Fact]
    public void SaveCustom_RoundTripsThroughThemesJson_WithoutBuiltIns()
    {
        var service = CreateService();
        service.SaveCustom(CustomDraft("Team Blue") with { Look = DiagramLook.HandDrawn, FontFamily = "Georgia, serif" });

        var json = File.ReadAllText(_filePath);
        Assert.DoesNotContain("builtin-default", json);
        Assert.Contains("\"version\": 1", json);
        Assert.Contains("\"handDrawn\"", json);
        Assert.Contains("\"paired\"", json);

        var reloaded = CreateService().GetCustom();
        var preset = Assert.Single(reloaded);
        Assert.Equal(service.GetCustom()[0], preset);
    }

    [Fact]
    public void SaveCustom_WritesUtf8WithoutBomAndNoTempFileLeft()
    {
        var service = CreateService();
        service.SaveCustom(CustomDraft("Équipe Ünïcode"));

        var bytes = File.ReadAllBytes(_filePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Contains("Équipe Ünïcode", File.ReadAllText(_filePath));
        Assert.False(File.Exists(_filePath + ".tmp"));
    }

    [Fact]
    public void SaveCustom_ExistingId_UpdatesInPlace()
    {
        var service = CreateService();
        var saved = service.SaveCustom(CustomDraft("Team Blue")).Preset!;

        var result = service.SaveCustom(saved with { Name = "Team Navy", Mode = ThemePresetMode.Dark });

        Assert.True(result.Success);
        Assert.Equal(saved.Id, result.Preset!.Id);
        var only = Assert.Single(service.GetCustom());
        Assert.Equal("Team Navy", only.Name);
        Assert.Equal(ThemePresetMode.Dark, only.Mode);
    }

    [Fact]
    public void SaveCustom_KeepingItsOwnName_IsAllowed()
    {
        var service = CreateService();
        var saved = service.SaveCustom(CustomDraft("Team Blue")).Preset!;

        Assert.True(service.SaveCustom(saved with { Look = DiagramLook.HandDrawn }).Success);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Slate Editorial")]
    [InlineData("slate editorial")]
    public void SaveCustom_InvalidOrTakenName_IsRejected(string name)
    {
        var service = CreateService();

        var result = service.SaveCustom(CustomDraft(name));

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Empty(service.GetCustom());
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void SaveCustom_NameTooLong_IsRejected()
    {
        var result = CreateService().SaveCustom(CustomDraft(new string('x', 61)));
        Assert.False(result.Success);
        Assert.Contains("60", result.Error);
    }

    [Fact]
    public void SaveCustom_DuplicateCustomName_IsRejected()
    {
        var service = CreateService();
        service.SaveCustom(CustomDraft("Team Blue"));

        Assert.Equal("A preset with this name already exists", service.SaveCustom(CustomDraft("TEAM BLUE")).Error);
    }

    [Fact]
    public void SaveCustom_TrimsNameAndSanitisesFont()
    {
        var saved = CreateService().SaveCustom(CustomDraft("  Spaced  ") with { FontFamily = "Arial</style><script>" }).Preset!;

        Assert.Equal("Spaced", saved.Name);
        Assert.Equal("Arialstylescript", saved.FontFamily);
    }

    [Fact]
    public void SaveCustom_AtTheLimit_IsRejected_ButUpdatesStillWork()
    {
        var service = CreateService();
        for (var i = 0; i < ThemePresetService.MaxCustomPresets; i++)
        {
            Assert.True(service.SaveCustom(CustomDraft($"P{i}")).Success);
        }

        Assert.True(service.IsAtLimit);
        Assert.Equal("Preset limit reached", service.SaveCustom(CustomDraft("One more")).Error);
        var first = service.GetCustom()[0];
        Assert.True(service.SaveCustom(first with { Name = "Renamed" }).Success);
        Assert.Null(service.Duplicate(first.Id));
    }

    [Fact]
    public void SaveCustom_WriteFailure_KeepsPresetForTheSession()
    {
        // A directory where the file should be makes the atomic move fail
        Directory.CreateDirectory(_filePath);
        var service = CreateService();

        var result = service.SaveCustom(CustomDraft("Team Blue"));

        Assert.True(result.Success);
        Assert.False(result.Persisted);
        Assert.False(service.LastSaveSucceeded);
        Assert.Single(service.GetCustom());
    }

    [Fact]
    public void GeneratedIds_AreNormalised_AndCollisionsAvoided()
    {
        var ids = new Queue<string>(new[] { "Custom-AB CD!!12", "custom-abcd12", "zzzzzzzz" });
        var service = new ThemePresetService(_root, _store, () => ids.Dequeue());

        var first = service.SaveCustom(CustomDraft("One")).Preset!;
        var second = service.SaveCustom(CustomDraft("Two")).Preset!;

        Assert.Equal("custom-abcd12", first.Id);
        Assert.Equal("custom-zzzzzzzz", second.Id);
    }

    [Fact]
    public void DefaultIdGenerator_ProducesValidUniqueIds()
    {
        var service = new ThemePresetService(_root, _store);
        var a = service.SaveCustom(CustomDraft("A")).Preset!.Id;
        var b = service.SaveCustom(CustomDraft("B")).Preset!.Id;

        Assert.Matches("^custom-[a-z0-9-]{6,32}$", a);
        Assert.NotEqual(a, b);
    }

    #endregion

    #region Duplicate / delete

    [Fact]
    public void Duplicate_BuiltIn_CreatesCopyOfName()
    {
        var service = CreateService();

        var copy = service.Duplicate("builtin-warm-paper")!;

        Assert.Equal("Copy of Warm Paper", copy.Name);
        Assert.StartsWith("custom-", copy.Id);
        Assert.False(copy.IsBuiltIn);
        Assert.Equal("builtin-warm-paper", copy.BasedOn);
        Assert.Equal(ThemePresetMode.Light, copy.Mode);
        Assert.True(File.Exists(_filePath));
    }

    [Fact]
    public void Duplicate_Twice_AddsNumberedSuffix()
    {
        var service = CreateService();

        service.Duplicate("builtin-default");
        var second = service.Duplicate("builtin-default")!;
        var third = service.Duplicate("builtin-default")!;

        Assert.Equal("Copy of Default (Light / Dark) (2)", second.Name);
        Assert.Equal("Copy of Default (Light / Dark) (3)", third.Name);
    }

    [Fact]
    public void Duplicate_LongName_StaysWithinSixtyCharacters()
    {
        var service = CreateService();
        var source = service.SaveCustom(CustomDraft(new string('a', 60))).Preset!;

        var copy1 = service.Duplicate(source.Id)!;
        var copy2 = service.Duplicate(source.Id)!;

        Assert.True(copy1.Name.Length <= 60);
        Assert.True(copy2.Name.Length <= 60);
        Assert.EndsWith("(2)", copy2.Name);
        Assert.Equal(source.Id, copy1.BasedOn);
    }

    [Fact]
    public void Duplicate_UnknownId_ReturnsNull()
    {
        Assert.Null(CreateService().Duplicate("builtin-nope"));
    }

    [Fact]
    public void Delete_CustomPreset_RemovesItFromDisk()
    {
        var service = CreateService();
        var saved = service.SaveCustom(CustomDraft("Team Blue")).Preset!;

        Assert.True(service.Delete(saved.Id));
        Assert.Empty(service.GetCustom());
        Assert.Empty(CreateService().GetCustom());
    }

    [Fact]
    public void Delete_BuiltInOrUnknown_ReturnsFalse()
    {
        var service = CreateService();
        Assert.False(service.Delete("builtin-default"));
        Assert.False(service.Delete("custom-unknown1"));
        Assert.False(service.Delete(""));
        Assert.Equal(6, service.GetAll().Count);
    }

    [Fact]
    public void PresetsChanged_IsRaisedForSaveDeleteAndReload()
    {
        var service = CreateService();
        var raised = 0;
        service.PresetsChanged += (_, _) => raised++;

        var saved = service.SaveCustom(CustomDraft("A")).Preset!;
        service.Delete(saved.Id);
        service.Reload();

        Assert.Equal(3, raised);
    }

    [Fact]
    public void Reload_PicksUpExternalChanges()
    {
        var service = CreateService();
        Assert.Empty(service.GetCustom());

        WriteFile("""{ "presets": [ { "id": "custom-aaaaaa", "name": "From elsewhere" } ] }""");
        service.Reload();

        Assert.Equal("From elsewhere", Assert.Single(service.GetCustom()).Name);
    }

    #endregion

    #region Resolve / active preset

    [Theory]
    [InlineData("builtin-forest-sketch")]
    [InlineData("forest-sketch")]
    [InlineData("FOREST-SKETCH")]
    [InlineData("Forest Sketch")]
    [InlineData("  forest sketch ")]
    public void TryResolve_ByIdSlugOrName(string value)
    {
        Assert.True(CreateService().TryResolve(value, out var preset));
        Assert.Equal("builtin-forest-sketch", preset.Id);
    }

    [Fact]
    public void TryResolve_CustomByIdOrName()
    {
        var service = CreateService();
        var saved = service.SaveCustom(CustomDraft("Team Blue")).Preset!;

        Assert.True(service.TryResolve(saved.Id, out var byId));
        Assert.True(service.TryResolve("team blue", out var byName));
        Assert.Equal(saved.Id, byId.Id);
        Assert.Equal(saved.Id, byName.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("neon")]
    [InlineData("builtin-")]
    public void TryResolve_Unknown_ReturnsFalseAndDefault(string? value)
    {
        Assert.False(CreateService().TryResolve(value, out var preset));
        Assert.Equal(ThemePresetService.DefaultPresetId, preset.Id);
    }

    [Fact]
    public void CliNames_AndUnknownMessage_ListSlugsThenCustomIds()
    {
        var service = CreateService();
        var saved = service.SaveCustom(CustomDraft("Team Blue")).Preset!;

        Assert.Equal(new[] { "default", "slate-editorial", "forest-sketch", "midnight-neon", "warm-paper", "high-contrast", saved.Id }, service.GetCliThemeNames());
        Assert.Equal(
            $"Unknown theme 'x'. Available: default, slate-editorial, forest-sketch, midnight-neon, warm-paper, high-contrast, {saved.Id}",
            service.DescribeUnknownTheme("x"));
    }

    [Fact]
    public void ActiveId_DefaultsAndRoundTrips()
    {
        var service = CreateService();
        Assert.Equal(ThemePresetService.DefaultPresetId, service.LoadActiveId());

        service.SaveActiveId("builtin-midnight-neon");

        Assert.Equal("builtin-midnight-neon", _store.TryGetValue(ThemePresetService.ActivePresetKey, out var raw) ? raw : null);
        Assert.Equal("builtin-midnight-neon", service.LoadActiveId());
        Assert.Equal("builtin-midnight-neon", service.GetActivePreset().Id);
    }

    [Fact]
    public void ActiveId_UnknownOrDeleted_FallsBackToDefaultSilently()
    {
        var service = CreateService();
        var saved = service.SaveCustom(CustomDraft("Team Blue")).Preset!;
        service.SaveActiveId(saved.Id);
        Assert.Equal(saved.Id, service.LoadActiveId());

        service.Delete(saved.Id);
        Assert.Equal(ThemePresetService.DefaultPresetId, service.LoadActiveId());

        _store.Set(ThemePresetService.ActivePresetKey, 42.0);
        Assert.Equal(ThemePresetService.DefaultPresetId, service.LoadActiveId());

        service.SaveActiveId("does-not-exist");
        Assert.Equal(ThemePresetService.DefaultPresetId, _store.TryGetValue(ThemePresetService.ActivePresetKey, out var raw) ? raw : null);
    }

    [Fact]
    public void NullStore_KeepsDefaults()
    {
        var service = new ThemePresetService(_root, null);
        service.SaveActiveId("builtin-warm-paper");
        Assert.Equal(ThemePresetService.DefaultPresetId, service.LoadActiveId());
    }

    #endregion

    #region Helpers

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("Georgia, 'Times New Roman', serif", "Georgia, 'Times New Roman', serif")]
    [InlineData("\"Segoe UI\",  sans-serif", "\"Segoe UI\", sans-serif")]
    [InlineData("Arial;color:red", "Arialcolorred")]
    [InlineData(";;;", null)]
    [InlineData("Font\tName\nX", "Font Name X")]
    public void SanitizeFontFamily_KeepsOnlySafeCharacters(string? input, string? expected)
    {
        Assert.Equal(expected, ThemePresetService.SanitizeFontFamily(input));
    }

    [Fact]
    public void SanitizeFontFamily_CapsAtTwoHundredCharacters()
    {
        Assert.Equal(200, ThemePresetService.SanitizeFontFamily(new string('a', 500))!.Length);
    }

    [Fact]
    public void ValidateName_ExcludingItself()
    {
        var service = CreateService();
        var saved = service.SaveCustom(CustomDraft("Team Blue")).Preset!;

        Assert.Null(service.ValidateName("Team Blue", saved.Id));
        Assert.NotNull(service.ValidateName("Team Blue"));
        Assert.NotNull(service.ValidateName("High Contrast"));
        Assert.Null(service.ValidateName("Fresh"));
    }

    [Fact]
    public void Constructor_AcceptsFileOrDirectory()
    {
        Assert.Equal(_filePath, new ThemePresetService(_root, null).FilePath);
        Assert.Equal(Path.Combine(_root, "x.json"), new ThemePresetService(Path.Combine(_root, "x.json"), null).FilePath);
        Assert.Throws<ArgumentException>(() => new ThemePresetService(" ", null));
    }

    #endregion
}
