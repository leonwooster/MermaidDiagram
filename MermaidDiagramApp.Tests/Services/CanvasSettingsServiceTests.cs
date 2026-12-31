using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Canvas Edit defaults persistence (Canvas.DefaultShape / Canvas.EdgeStyle / Canvas.HintShown).</summary>
public class CanvasSettingsServiceTests
{
    [Fact]
    public void Defaults_FromEmptyOrMissingStore()
    {
        foreach (var service in new[] { new CanvasSettingsService(new InMemoryKeyValueStore()), new CanvasSettingsService(null) })
        {
            Assert.Equal(CanvasNodeShape.Rect, service.LoadDefaultShape());
            Assert.Equal(CanvasEdgeStyle.Arrow, service.LoadEdgeStyle());
            Assert.False(service.LoadHintShown());
        }
    }

    [Theory]
    [InlineData(CanvasNodeShape.Rect, "rect")]
    [InlineData(CanvasNodeShape.Rounded, "rounded")]
    [InlineData(CanvasNodeShape.Diamond, "diamond")]
    [InlineData(CanvasNodeShape.Database, "database")]
    [InlineData(CanvasNodeShape.Circle, "circle")]
    public void DefaultShape_RoundTripsAsName(CanvasNodeShape shape, string stored)
    {
        var store = new InMemoryKeyValueStore();
        new CanvasSettingsService(store).SaveDefaultShape(shape);

        Assert.True(store.TryGetValue(CanvasSettingsService.DefaultShapeKey, out var raw));
        Assert.Equal(stored, raw);
        Assert.Equal(shape, new CanvasSettingsService(store).LoadDefaultShape());
    }

    [Theory]
    [InlineData(CanvasEdgeStyle.Arrow, "arrow")]
    [InlineData(CanvasEdgeStyle.Dotted, "dotted")]
    [InlineData(CanvasEdgeStyle.Thick, "thick")]
    public void EdgeStyle_RoundTripsAsName(CanvasEdgeStyle style, string stored)
    {
        var store = new InMemoryKeyValueStore();
        new CanvasSettingsService(store).SaveEdgeStyle(style);

        Assert.True(store.TryGetValue(CanvasSettingsService.EdgeStyleKey, out var raw));
        Assert.Equal(stored, raw);
        Assert.Equal(style, new CanvasSettingsService(store).LoadEdgeStyle());
    }

    [Fact]
    public void HintShown_RoundTrips()
    {
        var store = new InMemoryKeyValueStore();
        var service = new CanvasSettingsService(store);
        service.SaveHintShown(true);
        Assert.True(new CanvasSettingsService(store).LoadHintShown());
        service.SaveHintShown(false);
        Assert.False(service.LoadHintShown());
    }

    [Theory]
    [InlineData(" DIAMOND ", CanvasNodeShape.Diamond)]
    [InlineData("square", CanvasNodeShape.Rect)]
    [InlineData("", CanvasNodeShape.Rect)]
    public void DefaultShape_ReadsNamesLeniently(string stored, CanvasNodeShape expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(CanvasSettingsService.DefaultShapeKey, stored);
        Assert.Equal(expected, new CanvasSettingsService(store).LoadDefaultShape());
    }

    [Fact]
    public void WrongTypes_ReadAsDefaults()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(CanvasSettingsService.DefaultShapeKey, 2.0);
        store.Set(CanvasSettingsService.EdgeStyleKey, true);
        store.Set(CanvasSettingsService.HintShownKey, "abc");
        var service = new CanvasSettingsService(store);

        Assert.Equal(CanvasNodeShape.Rect, service.LoadDefaultShape());
        Assert.Equal(CanvasEdgeStyle.Arrow, service.LoadEdgeStyle());
        Assert.False(service.LoadHintShown());
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("FALSE", false)]
    [InlineData(1.0, true)]
    [InlineData(0L, false)]
    public void HintShown_ReadsLeniently(object stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(CanvasSettingsService.HintShownKey, stored);
        Assert.Equal(expected, new CanvasSettingsService(store).LoadHintShown());
    }

    [Fact]
    public void UndefinedEnumValues_AreNotSaved()
    {
        var store = new InMemoryKeyValueStore();
        var service = new CanvasSettingsService(store);
        service.SaveDefaultShape((CanvasNodeShape)42);
        service.SaveEdgeStyle((CanvasEdgeStyle)42);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ThrowingStore_NeverThrows()
    {
        var service = new CanvasSettingsService(new ThrowingStore());
        Assert.Equal(CanvasNodeShape.Rect, service.LoadDefaultShape());
        Assert.Equal(CanvasEdgeStyle.Arrow, service.LoadEdgeStyle());
        Assert.False(service.LoadHintShown());
        service.SaveDefaultShape(CanvasNodeShape.Circle);
        service.SaveEdgeStyle(CanvasEdgeStyle.Thick);
        service.SaveHintShown(true);
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("boom");
        public void Set(string key, object value) => throw new IOException("boom");
    }
}
