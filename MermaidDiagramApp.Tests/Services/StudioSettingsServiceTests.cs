using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class StudioSettingsServiceTests
{
    [Fact]
    public void Defaults_WhenEmpty()
    {
        var service = new StudioSettingsService(new InMemoryKeyValueStore());
        Assert.Equal("Templates", service.LoadLastTab());
        Assert.Null(service.LoadLastKind());
    }

    [Theory]
    [InlineData("Templates")]
    [InlineData("Icons")]
    [InlineData("Snippets")]
    public void LastTab_RoundTrips(string tab)
    {
        var store = new InMemoryKeyValueStore();
        new StudioSettingsService(store).SaveLastTab(tab);
        Assert.Equal(tab, new StudioSettingsService(store).LoadLastTab());
        Assert.True(store.TryGetValue(StudioSettingsService.LastTabKey, out var raw));
        Assert.Equal(tab, raw);
    }

    [Fact]
    public void LastTab_UnknownValuesAreIgnoredOrDefault()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StudioSettingsService(store);
        service.SaveLastTab("Bogus");
        Assert.Equal(0, store.Count);

        store.Set(StudioSettingsService.LastTabKey, "nonsense");
        Assert.Equal("Templates", service.LoadLastTab());
        store.Set(StudioSettingsService.LastTabKey, 3.0);
        Assert.Equal("Templates", service.LoadLastTab());
        store.Set(StudioSettingsService.LastTabKey, " icons ");
        Assert.Equal("Icons", service.LoadLastTab());
    }

    [Fact]
    public void LastKind_RoundTripsEveryKind()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StudioSettingsService(store);
        foreach (var kind in ModernDiagramStudioService.Kinds)
        {
            service.SaveLastKind(kind);
            Assert.Equal(kind, new StudioSettingsService(store).LoadLastKind());
            store.TryGetValue(StudioSettingsService.LastKindKey, out var raw);
            Assert.Equal(kind.ToString(), raw);
        }
    }

    [Fact]
    public void LastKind_NullIsStoredAsAll()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StudioSettingsService(store);
        service.SaveLastKind(StudioDiagramKind.Packet);
        service.SaveLastKind(null);
        store.TryGetValue(StudioSettingsService.LastKindKey, out var raw);
        Assert.Equal("All", raw);
        Assert.Null(service.LoadLastKind());
    }

    [Theory]
    [InlineData("kanban", StudioDiagramKind.Kanban)]
    [InlineData(" SANKEY ", StudioDiagramKind.Sankey)]
    public void LastKind_ReadIsCaseInsensitive(string stored, StudioDiagramKind expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(StudioSettingsService.LastKindKey, stored);
        Assert.Equal(expected, new StudioSettingsService(store).LoadLastKind());
    }

    [Fact]
    public void LastKind_WrongTypesAndUnknownNamesReadAsAll()
    {
        var store = new InMemoryKeyValueStore();
        var service = new StudioSettingsService(store);
        store.Set(StudioSettingsService.LastKindKey, 2.0);
        Assert.Null(service.LoadLastKind());
        store.Set(StudioSettingsService.LastKindKey, "flowchart");
        Assert.Null(service.LoadLastKind());
        service.SaveLastKind((StudioDiagramKind)99);
        Assert.Equal("flowchart", store.TryGetValue(StudioSettingsService.LastKindKey, out var raw) ? raw : null);
    }

    [Fact]
    public void NullStore_NeverThrows()
    {
        var service = new StudioSettingsService(null);
        service.SaveLastTab("Icons");
        service.SaveLastKind(StudioDiagramKind.Block);
        Assert.Equal("Templates", service.LoadLastTab());
        Assert.Null(service.LoadLastKind());
    }

    [Fact]
    public void ThrowingStore_NeverThrows()
    {
        var service = new StudioSettingsService(new ThrowingStore());
        service.SaveLastTab("Icons");
        service.SaveLastKind(StudioDiagramKind.Block);
        Assert.Equal("Templates", service.LoadLastTab());
        Assert.Null(service.LoadLastKind());
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new InvalidOperationException("boom");
        public void Set(string key, object value) => throw new InvalidOperationException("boom");
    }
}
