using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>View &gt; Click to Inspect Diagram Elements persistence (Preview.ClickToInspect).</summary>
public class InspectorSettingsServiceTests
{
    [Fact]
    public void Default_IsOn()
    {
        Assert.True(new InspectorSettingsService(new InMemoryKeyValueStore()).LoadClickToInspect());
        Assert.True(new InspectorSettingsService(null).LoadClickToInspect());
    }

    [Fact]
    public void SaveAndLoad_RoundTrips()
    {
        var store = new InMemoryKeyValueStore();
        var service = new InspectorSettingsService(store);

        service.SaveClickToInspect(false);
        Assert.False(service.LoadClickToInspect());
        Assert.True(store.TryGetValue(InspectorSettingsService.ClickToInspectKey, out var raw));
        Assert.Equal(false, raw);

        service.SaveClickToInspect(true);
        Assert.True(new InspectorSettingsService(store).LoadClickToInspect());
    }

    [Theory]
    [InlineData("false", false)]
    [InlineData("FALSE", false)]
    [InlineData(" true ", true)]
    [InlineData("0", false)]
    [InlineData("junk", true)]
    public void Load_ReadsStringsLeniently(string stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(InspectorSettingsService.ClickToInspectKey, stored);
        Assert.Equal(expected, new InspectorSettingsService(store).LoadClickToInspect());
    }

    [Fact]
    public void Load_ReadsNumbersAsBooleans()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(InspectorSettingsService.ClickToInspectKey, 0.0);
        Assert.False(new InspectorSettingsService(store).LoadClickToInspect());
        store.Set(InspectorSettingsService.ClickToInspectKey, 1.0);
        Assert.True(new InspectorSettingsService(store).LoadClickToInspect());
        store.Set(InspectorSettingsService.ClickToInspectKey, double.NaN);
        Assert.True(new InspectorSettingsService(store).LoadClickToInspect());
    }

    [Fact]
    public void Load_ThrowingStore_FallsBackToDefault()
    {
        Assert.True(new InspectorSettingsService(new ThrowingStore()).LoadClickToInspect());
        new InspectorSettingsService(new ThrowingStore()).SaveClickToInspect(false); // no throw
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("boom");
        public void Set(string key, object value) => throw new IOException("boom");
    }
}
