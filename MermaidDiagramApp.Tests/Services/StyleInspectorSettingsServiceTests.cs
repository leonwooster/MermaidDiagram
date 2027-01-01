using System;
using System.Linq;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="StyleInspectorSettingsService"/> (spec §3.2.8): defaults, clamps, lenient reads,
/// recent colours validation/cap/MRU, last layout preset, never a secret key.
/// </summary>
public class StyleInspectorSettingsServiceTests
{
    [Fact]
    public void Defaults_WhenEmpty()
    {
        var service = new StyleInspectorSettingsService(new InMemoryKeyValueStore());
        Assert.Equal(320, service.LoadWidth());
        Assert.Equal("Style", service.LoadLastTab());
        Assert.False(service.LoadIsOpen());
        Assert.Empty(service.LoadRecentColors());
        Assert.Null(service.LoadLastPreset());
    }

    [Fact]
    public void NullStore_NeverThrows()
    {
        var service = new StyleInspectorSettingsService(null);
        service.SaveWidth(400);
        service.SaveIsOpen(true);
        service.AddRecentColor("#fff");
        Assert.Equal(320, service.LoadWidth());
        Assert.False(service.LoadIsOpen());
    }

    [Theory]
    [InlineData(400.0, 400.0)]
    [InlineData(100.0, 280.0)]
    [InlineData(9000.0, 520.0)]
    public void Width_RoundTripsClamped(double saved, double expected)
    {
        var store = new InMemoryKeyValueStore();
        new StyleInspectorSettingsService(store).SaveWidth(saved);
        Assert.Equal(expected, new StyleInspectorSettingsService(store).LoadWidth());
        Assert.True(store.TryGetValue(StyleInspectorSettingsService.WidthKey, out var raw));
        Assert.IsType<double>(raw);
    }

    [Fact]
    public void Width_LenientReads()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StyleInspectorSettingsService(store);
        store.Set(StyleInspectorSettingsService.WidthKey, "300");
        Assert.Equal(300, service.LoadWidth());
        store.Set(StyleInspectorSettingsService.WidthKey, true);
        Assert.Equal(320, service.LoadWidth());
        store.Set(StyleInspectorSettingsService.WidthKey, 1000L);
        Assert.Equal(520, service.LoadWidth());
        service.SaveWidth(double.NaN);
        Assert.Equal(520, service.LoadWidth());
    }

    [Theory]
    [InlineData("icons", "Icons")]
    [InlineData("Publish", "Publish")]
    [InlineData("Bogus", "Style")]
    public void LastTab_KnownValuesOnly(string saved, string expected)
    {
        var store = new InMemoryKeyValueStore();
        var service = new StyleInspectorSettingsService(store);
        service.SaveLastTab(saved);
        Assert.Equal(expected, service.LoadLastTab());
        store.Set(StyleInspectorSettingsService.LastTabKey, 5.0);
        Assert.Equal("Style", service.LoadLastTab());
    }

    [Fact]
    public void IsOpen_RoundTrips_AndLenient()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StyleInspectorSettingsService(store);
        service.SaveIsOpen(true);
        Assert.True(service.LoadIsOpen());
        store.Set(StyleInspectorSettingsService.IsOpenKey, "false");
        Assert.False(service.LoadIsOpen());
        store.Set(StyleInspectorSettingsService.IsOpenKey, 1.0);
        Assert.False(service.LoadIsOpen());
    }

    [Fact]
    public void RecentColors_ValidatedDedupedCappedMostRecentFirst()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StyleInspectorSettingsService(store);
        service.SaveRecentColors(new[] { "#111", "red", "#222;x", "#111", null, "#333333" });
        Assert.Equal(new[] { "#111", "#333333" }, service.LoadRecentColors());
        Assert.True(store.TryGetValue(StyleInspectorSettingsService.RecentColorsKey, out var raw));
        Assert.Equal("#111;#333333", raw);

        for (var i = 0; i < 10; i++) service.AddRecentColor($"#00000{i}");
        var recent = service.LoadRecentColors();
        Assert.Equal(8, recent.Count);
        Assert.Equal("#000009", recent[0]);
        Assert.Equal(new[] { "#333333", "#000009" }, service.AddRecentColor("#333333").Take(2));
        Assert.Equal(8, service.AddRecentColor("not a colour").Count);

        store.Set(StyleInspectorSettingsService.RecentColorsKey, "#abc;javascript:x;#ABC;#def");
        Assert.Equal(new[] { "#abc", "#def" }, service.LoadRecentColors());
    }

    [Fact]
    public void LastPreset_KnownIdsOnly_EmptyClears()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StyleInspectorSettingsService(store);
        service.SaveLastPreset("DAGRE-LR");
        Assert.Equal("dagre-lr", service.LoadLastPreset());
        service.SaveLastPreset("bogus");
        Assert.Equal("dagre-lr", service.LoadLastPreset());
        service.SaveLastPreset(null);
        Assert.Null(service.LoadLastPreset());
        Assert.True(store.TryGetValue(StyleInspectorSettingsService.LastPresetKey, out var raw));
        Assert.Equal(string.Empty, raw);
    }

    [Fact]
    public void Keys_AreTheSpecKeys_NoSecrets()
    {
        var keys = new[]
        {
            StyleInspectorSettingsService.WidthKey, StyleInspectorSettingsService.LastTabKey, StyleInspectorSettingsService.IsOpenKey,
            StyleInspectorSettingsService.RecentColorsKey, StyleInspectorSettingsService.LastPresetKey
        };
        Assert.Equal(new[] { "ToolDrawer.Width", "ToolDrawer.LastTab", "ToolDrawer.IsOpen", "StyleInspector.RecentColors", "Layout.LastPreset" }, keys);
        foreach (var key in keys)
        {
            foreach (var word in new[] { "Secret", "Token", "Password", "Pin", "Key" })
                Assert.DoesNotContain(word, key, StringComparison.OrdinalIgnoreCase);
        }
    }
}
