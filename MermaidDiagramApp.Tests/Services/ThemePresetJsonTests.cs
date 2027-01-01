using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The extracted preset reader (<c>ThemePresetJson</c>) keeps the v1.8 <c>themes.json</c> behaviour, and plugin presets
/// are read-only and never written to <c>themes.json</c> (spec §0.1, §3.2.2 themes).
/// </summary>
public sealed class ThemePresetJsonTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-v190-themes-" + Guid.NewGuid().ToString("N"));

    public ThemePresetJsonTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static ThemePreset Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.True(ThemePresetJson.TryRead(doc.RootElement, out var preset, out var error), error);
        return preset;
    }

    private const string Ocean = """
    { "mode": "paired", "look": "handDrawn", "fontFamily": "Georgia, serif; } body { x",
      "light": { "primary": "#DDEEFF", "secondary": "#EEFFDD", "tertiary": "#FFFFFF", "line": "#003366", "background": "#FAFCFF" },
      "dark":  { "primary": "#112233", "secondary": "#223344", "tertiary": "#334455", "line": "#AACCEE", "background": "#0A0F14" } }
    """;

    [Fact]
    public void TryRead_ReadsEveryField()
    {
        var p = Read(Ocean);
        Assert.Equal(ThemePresetMode.Paired, p.Mode);
        Assert.Equal(DiagramLook.HandDrawn, p.Look);
        Assert.Equal("#DDEEFF", p.Light.Primary.Hex);
        Assert.Equal("#0A0F14", p.Dark.Background.Hex);
        Assert.DoesNotContain(";", p.FontFamily);
        Assert.DoesNotContain("{", p.FontFamily);
    }

    [Fact]
    public void TryRead_InvalidSlots_FallBackToDefault()
    {
        var p = Read("""{ "light": { "primary": "red", "line": "#123456" } }""");
        Assert.Equal(ThemePresetService.DefaultPreset.Light.Primary, p.Light.Primary);
        Assert.Equal("#123456", p.Light.Line.Hex);
        Assert.Equal(p.Light, p.Dark); // paired copies the other palette
    }

    [Theory]
    [InlineData("light", ThemePresetMode.Light)]
    [InlineData("DARK", ThemePresetMode.Dark)]
    [InlineData("weird", ThemePresetMode.Paired)]
    public void TryRead_Modes(string mode, ThemePresetMode expected) =>
        Assert.Equal(expected, Read("{ \"mode\": \"" + mode + "\", \"dark\": { \"primary\": \"#000000\" } }").Mode);

    [Fact]
    public void TryRead_SingleModePresets_MirrorThePalette()
    {
        var dark = Read("""{ "mode": "dark", "light": { "primary": "#101010" } }""");
        Assert.Equal(dark.Light, dark.Dark);
        Assert.Equal("#101010", dark.Dark.Primary.Hex);
    }

    [Fact]
    public void TryRead_NonObject_Fails()
    {
        using var doc = JsonDocument.Parse("[1,2]");
        Assert.False(ThemePresetJson.TryRead(doc.RootElement, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void TryRead_PropertyNames_AreCaseInsensitive() =>
        Assert.Equal(ThemePresetMode.Light, Read("""{ "MODE": "light", "LIGHT": { "PRIMARY": "#ABCDEF" } }""").Mode);

    [Fact]
    public void ExistingThemesJson_StillParsesIdentically()
    {
        const string json = """
        { "version": 1, "presets": [
          { "id": "custom-abc123", "name": "Mine", "basedOn": "builtin-forest-sketch", "mode": "light", "look": "handDrawn",
            "fontFamily": "Segoe UI", "light": { "primary": "#F0F0F0", "secondary": "#E0E0E0", "tertiary": "#D0D0D0", "line": "#101010", "background": "#FFFFFF" } },
          { "id": "builtin-evil", "name": "Nope" },
          { "id": "custom-abc123", "name": "Duplicate id" },
          { "id": "custom-def456", "name": "mine" },
          { "id": "plugin:acme.x:ocean", "name": "Smuggled plugin preset" },
          { "id": "custom-ghi789", "name": "Second" }
        ] }
        """;
        Assert.True(ThemePresetService.TryParse(json, out var presets));
        Assert.Equal(new[] { "custom-abc123", "custom-ghi789" }, presets.Select(p => p.Id));
        var mine = presets[0];
        Assert.Equal("Mine", mine.Name);
        Assert.Equal("builtin-forest-sketch", mine.BasedOn);
        Assert.Equal(ThemePresetMode.Light, mine.Mode);
        Assert.Equal(DiagramLook.HandDrawn, mine.Look);
        Assert.Equal(mine.Light, mine.Dark);
        Assert.False(mine.IsBuiltIn);
        Assert.Equal(ThemePresetService.DefaultPreset.Light, presets[1].Light);
    }

    [Fact]
    public void Serialize_ThenParse_RoundTrips()
    {
        var preset = Read(Ocean) with { Id = "custom-ocean1", Name = "Ocean" };
        Assert.True(ThemePresetService.TryParse(ThemePresetService.Serialize(new[] { preset }), out var back));
        Assert.Equal(preset, Assert.Single(back));
    }

    [Fact]
    public void TryReadPluginTheme_BuildsAReadOnlyPreset()
    {
        Assert.True(ThemePresetJson.TryReadPluginTheme(Ocean, "plugin:acme.decl:ocean", "Ocean", out var preset, out var error), error);
        Assert.Equal("plugin:acme.decl:ocean", preset.Id);
        Assert.Equal("Ocean", preset.Name);
        Assert.False(preset.IsBuiltIn);
        Assert.Null(preset.BasedOn);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ nope")]
    [InlineData("[]")]
    [InlineData("{ \"mode\": \"dark\" }")]
    public void TryReadPluginTheme_Rejects(string? json) =>
        Assert.False(ThemePresetJson.TryReadPluginTheme(json, "plugin:a.b:c", "C", out _, out _));

    [Fact]
    public void TryReadPluginTheme_RejectsOver64KB() =>
        Assert.False(ThemePresetJson.TryReadPluginTheme("{\"light\":{},\"pad\":\"" + new string('x', 70_000) + "\"}", "plugin:a.b:c", "C", out _, out var error) && error.Length == 0);

    [Fact]
    public void PluginPresets_AreListed_ButNeverWrittenToThemesJson()
    {
        var service = new ThemePresetService(_root, null);
        Assert.True(ThemePresetJson.TryReadPluginTheme(Ocean, "plugin:acme.decl:ocean", "Ocean", out var preset, out _));
        var changed = 0;
        service.PresetsChanged += (_, _) => changed++;
        Assert.Equal(1, service.AddPluginPresets("acme.decl", new[] { preset }));
        Assert.Equal(1, changed);
        Assert.Contains(service.GetAll(), p => p.Id == "plugin:acme.decl:ocean");
        Assert.Equal("Ocean", service.Find("plugin:acme.decl:ocean")!.Name);

        service.SaveCustom(ThemePresetService.DefaultPreset with { Name = "My own" });
        var text = File.ReadAllText(service.FilePath);
        Assert.DoesNotContain("plugin:", text);
    }

    [Fact]
    public void PluginPresets_CantBeDeleted_OnlyForked()
    {
        var service = new ThemePresetService(_root, null);
        ThemePresetJson.TryReadPluginTheme(Ocean, "plugin:acme.decl:ocean", "Ocean", out var preset, out _);
        service.AddPluginPresets("acme.decl", new[] { preset });
        Assert.False(service.Delete("plugin:acme.decl:ocean"));
        var fork = service.SaveCustom(service.Find("plugin:acme.decl:ocean")! with { Name = "Ocean (mine)" });
        Assert.True(fork.Success);
        Assert.StartsWith("custom-", fork.Preset!.Id);
        Assert.NotNull(service.Find("plugin:acme.decl:ocean"));
    }

    [Fact]
    public void AddPluginPresets_OnlyAcceptsTheirOwnNamespace_AndReplaces()
    {
        var service = new ThemePresetService(_root, null);
        var good = ThemePresetService.DefaultPreset with { Id = "plugin:acme.decl:a", Name = "A" };
        var foreign = ThemePresetService.DefaultPreset with { Id = "plugin:acme.other:b", Name = "B" };
        var custom = ThemePresetService.DefaultPreset with { Id = "custom-zzz999", Name = "C" };
        var builtIn = ThemePresetService.DefaultPreset;
        Assert.Equal(1, service.AddPluginPresets("acme.decl", new[] { good, foreign, custom, builtIn, good }));
        Assert.Single(service.GetPluginPresets());
        Assert.False(service.GetPluginPresets()[0].IsBuiltIn);

        service.AddPluginPresets("acme.decl", new[] { good with { Id = "plugin:acme.decl:c", Name = "C2" } });
        Assert.Equal("plugin:acme.decl:c", Assert.Single(service.GetPluginPresets()).Id);
    }

    [Fact]
    public void RemovePluginPresets_RemovesOnlyThatPlugin()
    {
        var service = new ThemePresetService(_root, null);
        service.AddPluginPresets("acme.one", new[] { ThemePresetService.DefaultPreset with { Id = "plugin:acme.one:x", Name = "X" } });
        service.AddPluginPresets("acme.two", new[] { ThemePresetService.DefaultPreset with { Id = "plugin:acme.two:y", Name = "Y" } });
        Assert.Equal(1, service.RemovePluginPresets("acme.one"));
        Assert.Equal("plugin:acme.two:y", Assert.Single(service.GetPluginPresets()).Id);
        Assert.Equal(0, service.RemovePluginPresets("acme.one"));
        Assert.True(ThemePresetService.IsPluginPresetId("plugin:acme.two:y"));
        Assert.False(ThemePresetService.IsPluginPresetId("custom-abc123"));
    }

    [Fact]
    public void ActivePluginPreset_FallsBackToDefault_WhenThePluginGoes()
    {
        var store = new InMemoryKeyValueStore();
        var service = new ThemePresetService(_root, store);
        service.AddPluginPresets("acme.decl", new[] { ThemePresetService.DefaultPreset with { Id = "plugin:acme.decl:a", Name = "A" } });
        service.SaveActiveId("plugin:acme.decl:a");
        Assert.Equal("plugin:acme.decl:a", service.LoadActiveId());
        service.RemovePluginPresets("acme.decl");
        Assert.Equal(ThemePresetService.DefaultPresetId, service.LoadActiveId());
    }
}
