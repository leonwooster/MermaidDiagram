using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class PrDiffSettingsServiceTests
{
    [Fact]
    public void Defaults_WhenStoreIsEmptyOrNull()
    {
        foreach (var service in new[] { new PrDiffSettingsService(new InMemoryKeyValueStore()), new PrDiffSettingsService(null) })
        {
            Assert.Equal(string.Empty, service.LoadLastBaseRef());
            Assert.False(service.LoadIncludeSvg());
            Assert.Equal(string.Empty, service.LoadLastOutputFolder());
        }
    }

    [Fact]
    public void RoundTrip_UsesTheSpecKeys()
    {
        var store = new InMemoryKeyValueStore();
        var service = new PrDiffSettingsService(store);
        service.SaveLastBaseRef("origin/main");
        service.SaveIncludeSvg(true);
        service.SaveLastOutputFolder(@"C:\out\pr");

        Assert.Equal("origin/main", service.LoadLastBaseRef());
        Assert.True(service.LoadIncludeSvg());
        Assert.Equal(@"C:\out\pr", service.LoadLastOutputFolder());
        Assert.True(store.TryGetValue("PrDiff.LastBaseRef", out _));
        Assert.True(store.TryGetValue("PrDiff.IncludeSvg", out _));
        Assert.True(store.TryGetValue("PrDiff.LastOutputFolder", out _));
    }

    [Fact]
    public void UnsafeRef_IsNotSaved_AndNotLoaded()
    {
        var store = new InMemoryKeyValueStore();
        var service = new PrDiffSettingsService(store);
        service.SaveLastBaseRef("main");
        service.SaveLastBaseRef("--output=x");
        Assert.Equal("main", service.LoadLastBaseRef());

        store.Set(PrDiffSettingsService.LastBaseRefKey, "a..b");
        Assert.Equal(string.Empty, service.LoadLastBaseRef());
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(0.0, false)]
    [InlineData("true", true)]
    [InlineData("nonsense", false)]
    public void IncludeSvg_IsReadLeniently(object stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(PrDiffSettingsService.IncludeSvgKey, stored);
        Assert.Equal(expected, new PrDiffSettingsService(store).LoadIncludeSvg());
    }

    [Fact]
    public void WrongTypes_GiveDefaults()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(PrDiffSettingsService.LastBaseRefKey, 42.0);
        store.Set(PrDiffSettingsService.LastOutputFolderKey, true);
        var service = new PrDiffSettingsService(store);
        Assert.Equal(string.Empty, service.LoadLastBaseRef());
        Assert.Equal(string.Empty, service.LoadLastOutputFolder());
    }

    [Fact]
    public void EmptyRef_ClearsTheValue()
    {
        var service = new PrDiffSettingsService(new InMemoryKeyValueStore());
        service.SaveLastBaseRef("develop");
        service.SaveLastBaseRef("");
        Assert.Equal(string.Empty, service.LoadLastBaseRef());
    }
}
