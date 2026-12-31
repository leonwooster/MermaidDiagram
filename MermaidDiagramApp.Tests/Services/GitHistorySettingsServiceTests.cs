using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Diagram History settings: GitHistory.MaxCommits (50, 1..500) and GitHistory.DimUnchanged (on).</summary>
public class GitHistorySettingsServiceTests
{
    [Fact]
    public void Defaults()
    {
        var service = new GitHistorySettingsService(new InMemoryKeyValueStore());
        Assert.Equal(50, service.LoadMaxCommits());
        Assert.True(service.LoadDimUnchanged());

        var noStore = new GitHistorySettingsService(null);
        Assert.Equal(50, noStore.LoadMaxCommits());
        Assert.True(noStore.LoadDimUnchanged());
        noStore.SaveMaxCommits(10);
        noStore.SaveDimUnchanged(false);
    }

    [Fact]
    public void SaveAndLoad_RoundTrips()
    {
        var store = new InMemoryKeyValueStore();
        var service = new GitHistorySettingsService(store);

        service.SaveMaxCommits(120);
        service.SaveDimUnchanged(false);

        var reloaded = new GitHistorySettingsService(store);
        Assert.Equal(120, reloaded.LoadMaxCommits());
        Assert.False(reloaded.LoadDimUnchanged());
        Assert.True(store.TryGetValue(GitHistorySettingsService.MaxCommitsKey, out var raw));
        Assert.Equal(120, raw);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(501, 500)]
    [InlineData(int.MaxValue, 500)]
    public void Save_Clamps(int requested, int expected)
    {
        var store = new InMemoryKeyValueStore();
        new GitHistorySettingsService(store).SaveMaxCommits(requested);
        Assert.Equal(expected, new GitHistorySettingsService(store).LoadMaxCommits());
    }

    [Theory]
    [InlineData(75.0, 75)]
    [InlineData(74.6, 75)]
    [InlineData(9999.0, 500)]
    [InlineData(0.0, 1)]
    [InlineData(double.NaN, 50)]
    [InlineData(double.PositiveInfinity, 50)]
    public void Load_ReadsDoubles(double stored, int expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(GitHistorySettingsService.MaxCommitsKey, stored);
        Assert.Equal(expected, new GitHistorySettingsService(store).LoadMaxCommits());
    }

    [Fact]
    public void Load_ReadsLongsAndStrings()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(GitHistorySettingsService.MaxCommitsKey, 200L);
        Assert.Equal(200, new GitHistorySettingsService(store).LoadMaxCommits());
        store.Set(GitHistorySettingsService.MaxCommitsKey, long.MaxValue);
        Assert.Equal(500, new GitHistorySettingsService(store).LoadMaxCommits());
        store.Set(GitHistorySettingsService.MaxCommitsKey, " 30 ");
        Assert.Equal(30, new GitHistorySettingsService(store).LoadMaxCommits());
        store.Set(GitHistorySettingsService.MaxCommitsKey, "lots");
        Assert.Equal(50, new GitHistorySettingsService(store).LoadMaxCommits());
        store.Set(GitHistorySettingsService.MaxCommitsKey, true);
        Assert.Equal(50, new GitHistorySettingsService(store).LoadMaxCommits());
    }

    [Theory]
    [InlineData("false", false)]
    [InlineData("TRUE", true)]
    [InlineData("0", false)]
    [InlineData("junk", true)]
    public void DimUnchanged_ReadsStringsLeniently(string stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(GitHistorySettingsService.DimUnchangedKey, stored);
        Assert.Equal(expected, new GitHistorySettingsService(store).LoadDimUnchanged());
    }

    [Fact]
    public void ThrowingStore_FallsBackToDefaults()
    {
        var service = new GitHistorySettingsService(new ThrowingStore());
        Assert.Equal(50, service.LoadMaxCommits());
        Assert.True(service.LoadDimUnchanged());
        service.SaveMaxCommits(5);
        service.SaveDimUnchanged(false);
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("locked");
        public void Set(string key, object value) => throw new IOException("locked");
    }
}
