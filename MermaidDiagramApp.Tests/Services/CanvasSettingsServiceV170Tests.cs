using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.7 Canvas Edit tool defaults: Canvas.SeqArrow / ErLeft / ErRight / ErIdentifying / ClassRelation.</summary>
public class CanvasSettingsServiceV170Tests
{
    [Fact]
    public void Keys_MatchSpec()
    {
        Assert.Equal("Canvas.SeqArrow", CanvasSettingsService.SeqArrowKey);
        Assert.Equal("Canvas.ErLeft", CanvasSettingsService.ErLeftKey);
        Assert.Equal("Canvas.ErRight", CanvasSettingsService.ErRightKey);
        Assert.Equal("Canvas.ErIdentifying", CanvasSettingsService.ErIdentifyingKey);
        Assert.Equal("Canvas.ClassRelation", CanvasSettingsService.ClassRelationKey);
    }

    [Fact]
    public void Defaults_FromEmptyOrMissingStore()
    {
        foreach (var service in new[] { new CanvasSettingsService(new InMemoryKeyValueStore()), new CanvasSettingsService(null) })
        {
            Assert.Equal("->>", service.LoadSeqArrow());
            Assert.Equal(ErCardinality.ExactlyOne, service.LoadErLeft());
            Assert.Equal(ErCardinality.ZeroOrMore, service.LoadErRight());
            Assert.True(service.LoadErIdentifying());
            Assert.Equal(ClassRelationType.Association, service.LoadClassRelation());
        }
    }

    [Theory]
    [InlineData("->>")]
    [InlineData("-->>")]
    [InlineData("->")]
    [InlineData("-->")]
    [InlineData("-x")]
    [InlineData("--x")]
    public void SeqArrow_RoundTrips(string arrow)
    {
        var store = new InMemoryKeyValueStore();
        new CanvasSettingsService(store).SaveSeqArrow(arrow);
        Assert.True(store.TryGetValue(CanvasSettingsService.SeqArrowKey, out var raw));
        Assert.Equal(arrow, raw);
        Assert.Equal(arrow, new CanvasSettingsService(store).LoadSeqArrow());
    }

    [Theory]
    [InlineData("=>")]
    [InlineData("")]
    [InlineData(null)]
    public void SeqArrow_InvalidNotSaved(string? arrow)
    {
        var store = new InMemoryKeyValueStore();
        new CanvasSettingsService(store).SaveSeqArrow(arrow);
        Assert.Equal(0, store.Count);
    }

    [Theory]
    [InlineData(ErCardinality.ExactlyOne, "exactlyOne")]
    [InlineData(ErCardinality.ZeroOrOne, "zeroOrOne")]
    [InlineData(ErCardinality.OneOrMore, "oneOrMore")]
    [InlineData(ErCardinality.ZeroOrMore, "zeroOrMore")]
    public void ErCardinalities_RoundTripAsNames(ErCardinality value, string stored)
    {
        var store = new InMemoryKeyValueStore();
        var service = new CanvasSettingsService(store);
        service.SaveErLeft(value);
        service.SaveErRight(value);

        Assert.True(store.TryGetValue(CanvasSettingsService.ErLeftKey, out var left));
        Assert.Equal(stored, left);
        Assert.True(store.TryGetValue(CanvasSettingsService.ErRightKey, out var right));
        Assert.Equal(stored, right);
        Assert.Equal(value, new CanvasSettingsService(store).LoadErLeft());
        Assert.Equal(value, new CanvasSettingsService(store).LoadErRight());
    }

    [Fact]
    public void ErIdentifying_RoundTripAndLenient()
    {
        var store = new InMemoryKeyValueStore();
        new CanvasSettingsService(store).SaveErIdentifying(false);
        Assert.False(new CanvasSettingsService(store).LoadErIdentifying());

        store.Set(CanvasSettingsService.ErIdentifyingKey, 0d);
        Assert.False(new CanvasSettingsService(store).LoadErIdentifying());
        store.Set(CanvasSettingsService.ErIdentifyingKey, "TRUE");
        Assert.True(new CanvasSettingsService(store).LoadErIdentifying());
        store.Set(CanvasSettingsService.ErIdentifyingKey, "junk");
        Assert.True(new CanvasSettingsService(store).LoadErIdentifying());
    }

    [Theory]
    [InlineData(ClassRelationType.Inheritance, "inheritance")]
    [InlineData(ClassRelationType.Composition, "composition")]
    [InlineData(ClassRelationType.Aggregation, "aggregation")]
    [InlineData(ClassRelationType.Association, "association")]
    [InlineData(ClassRelationType.Dependency, "dependency")]
    [InlineData(ClassRelationType.Realization, "realization")]
    public void ClassRelation_RoundTripsAsName(ClassRelationType value, string stored)
    {
        var store = new InMemoryKeyValueStore();
        new CanvasSettingsService(store).SaveClassRelation(value);
        Assert.True(store.TryGetValue(CanvasSettingsService.ClassRelationKey, out var raw));
        Assert.Equal(stored, raw);
        Assert.Equal(value, new CanvasSettingsService(store).LoadClassRelation());
    }

    [Fact]
    public void WrongTypesAndUnknownNames_ReadAsDefaults()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(CanvasSettingsService.SeqArrowKey, 3d);
        store.Set(CanvasSettingsService.ErLeftKey, "many");
        store.Set(CanvasSettingsService.ErRightKey, true);
        store.Set(CanvasSettingsService.ClassRelationKey, "<|--");
        var service = new CanvasSettingsService(store);

        Assert.Equal("->>", service.LoadSeqArrow());
        Assert.Equal(ErCardinality.ExactlyOne, service.LoadErLeft());
        Assert.Equal(ErCardinality.ZeroOrMore, service.LoadErRight());
        Assert.Equal(ClassRelationType.Association, service.LoadClassRelation());
    }

    [Fact]
    public void UndefinedEnumValues_NotSaved()
    {
        var store = new InMemoryKeyValueStore();
        var service = new CanvasSettingsService(store);
        service.SaveErLeft((ErCardinality)42);
        service.SaveClassRelation((ClassRelationType)(-1));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ThrowingStore_NeverThrows()
    {
        var service = new CanvasSettingsService(new ThrowingStore());
        service.SaveSeqArrow("->");
        service.SaveErIdentifying(false);
        Assert.Equal("->>", service.LoadSeqArrow());
        Assert.True(service.LoadErIdentifying());
    }

    [Fact]
    public void V16Members_Unaffected()
    {
        var store = new InMemoryKeyValueStore();
        var service = new CanvasSettingsService(store);
        service.SaveSeqArrow("-x");
        service.SaveEdgeStyle(CanvasEdgeStyle.Dotted);
        Assert.Equal(CanvasEdgeStyle.Dotted, service.LoadEdgeStyle());
        Assert.Equal(CanvasNodeShape.Rect, service.LoadDefaultShape());
        Assert.Equal("-x", service.LoadSeqArrow());
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new InvalidOperationException("boom");
        public void Set(string key, object value) => throw new InvalidOperationException("boom");
    }
}
