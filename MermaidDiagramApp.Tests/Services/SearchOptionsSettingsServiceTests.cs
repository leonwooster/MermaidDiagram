using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Tests for the persisted Search view toggles (Search.MatchCase / WholeWord / Regex).</summary>
public sealed class SearchOptionsSettingsServiceTests
{
    [Fact]
    public void Load_EmptyStore_AllOff()
    {
        Assert.Equal(SearchOptionsSettings.Default, new SearchOptionsSettingsService(new InMemoryKeyValueStore()).Load());
    }

    [Fact]
    public void Load_NullStore_AllOff_AndSaveIsNoOp()
    {
        var service = new SearchOptionsSettingsService(null);
        service.Save(new SearchOptionsSettings(true, true, true));
        Assert.Equal(SearchOptionsSettings.Default, service.Load());
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new InMemoryKeyValueStore();
        var service = new SearchOptionsSettingsService(store);

        service.Save(new SearchOptionsSettings(true, false, true));

        Assert.Equal(new SearchOptionsSettings(true, false, true), new SearchOptionsSettingsService(store).Load());
        Assert.Equal(3, store.Count);
        Assert.True(store.TryGetValue(SearchOptionsSettingsService.MatchCaseKey, out var value));
        Assert.Equal(true, value);
    }

    [Fact]
    public void Keys_MatchSpec()
    {
        Assert.Equal("Search.MatchCase", SearchOptionsSettingsService.MatchCaseKey);
        Assert.Equal("Search.WholeWord", SearchOptionsSettingsService.WholeWordKey);
        Assert.Equal("Search.Regex", SearchOptionsSettingsService.RegexKey);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" false ", false)]
    [InlineData(1.0, true)]
    [InlineData(0.0, false)]
    [InlineData("1", true)]
    [InlineData("yes", false)]
    [InlineData(double.NaN, false)]
    public void Load_IsLenient(object stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(SearchOptionsSettingsService.RegexKey, stored);
        Assert.Equal(expected, new SearchOptionsSettingsService(store).Load().Regex);
    }

    [Fact]
    public void Load_ThrowingStore_AllOff()
    {
        Assert.Equal(SearchOptionsSettings.Default, new SearchOptionsSettingsService(new ThrowingStore()).Load());
        new SearchOptionsSettingsService(new ThrowingStore()).Save(new SearchOptionsSettings(true, true, true));
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("boom");
        public void Set(string key, object value) => throw new IOException("boom");
        public void SetMany(IEnumerable<KeyValuePair<string, object>> values) => throw new IOException("boom");
    }
}
