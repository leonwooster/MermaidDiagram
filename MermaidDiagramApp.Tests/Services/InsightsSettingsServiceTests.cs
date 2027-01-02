using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class InsightsSettingsServiceTests
{
    [Fact]
    public void Keys_AreThePinnedNames()
    {
        Assert.Equal("Insights.DockOpen", InsightsSettingsService.DockOpenKey);
        Assert.Equal("Insights.DockHeight", InsightsSettingsService.DockHeightKey);
        Assert.Equal("Insights.Tab", InsightsSettingsService.TabKey);
        Assert.Equal("Lint.ShowHotspots", InsightsSettingsService.ShowHotspotsKey);
        Assert.Equal("History.DiffMode", InsightsSettingsService.DiffModeKey);
        Assert.Equal("History.LocalVersionsEnabled", InsightsSettingsService.LocalVersionsEnabledKey);
    }

    [Fact]
    public void Defaults_WhenEmpty()
    {
        var s = new InsightsSettingsService(new InMemoryKeyValueStore());
        Assert.False(s.LoadDockOpen());
        Assert.Equal(260, s.LoadDockHeight());
        Assert.Equal("Problems", s.LoadTab());
        Assert.True(s.LoadShowHotspots());
        Assert.Equal("side", s.LoadDiffMode());
        Assert.True(s.LoadLocalVersionsEnabled());
    }

    [Fact]
    public void NullStore_KeepsDefaults_AndNeverThrows()
    {
        var s = new InsightsSettingsService(null);
        s.SaveDockOpen(true);
        s.SaveTab("Links");
        Assert.False(s.LoadDockOpen());
        Assert.Equal("Problems", s.LoadTab());
    }

    [Fact]
    public void RoundTrips()
    {
        var store = new InMemoryKeyValueStore();
        var s = new InsightsSettingsService(store);
        s.SaveDockOpen(true);
        s.SaveDockHeight(333);
        s.SaveTab("changes");
        s.SaveShowHotspots(false);
        s.SaveDiffMode("OVERLAY");
        s.SaveLocalVersionsEnabled(false);
        var t = new InsightsSettingsService(store);
        Assert.True(t.LoadDockOpen());
        Assert.Equal(333, t.LoadDockHeight());
        Assert.Equal("Changes", t.LoadTab());
        Assert.False(t.LoadShowHotspots());
        Assert.Equal("overlay", t.LoadDiffMode());
        Assert.False(t.LoadLocalVersionsEnabled());
    }

    [Theory]
    [InlineData(10.0, 140.0)]
    [InlineData(140.0, 140.0)]
    [InlineData(5000.0, 2000.0)]
    [InlineData(420.26, 420.3)]
    public void Height_IsClamped(double saved, double expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(InsightsSettingsService.DockHeightKey, saved);
        Assert.Equal(expected, new InsightsSettingsService(store).LoadDockHeight());
    }

    [Fact]
    public void Height_AcceptsIntsLongsAndStrings_RejectsJunk()
    {
        var store = new InMemoryKeyValueStore();
        var s = new InsightsSettingsService(store);
        store.Set(InsightsSettingsService.DockHeightKey, 300);
        Assert.Equal(300, s.LoadDockHeight());
        store.Set(InsightsSettingsService.DockHeightKey, 301L);
        Assert.Equal(301, s.LoadDockHeight());
        store.Set(InsightsSettingsService.DockHeightKey, "302");
        Assert.Equal(302, s.LoadDockHeight());
        store.Set(InsightsSettingsService.DockHeightKey, double.NaN);
        Assert.Equal(260, s.LoadDockHeight());
        store.Set(InsightsSettingsService.DockHeightKey, true);
        Assert.Equal(260, s.LoadDockHeight());
        s.SaveDockHeight(double.PositiveInfinity);
        Assert.Equal(true, store.TryGetValue(InsightsSettingsService.DockHeightKey, out var v) && v is bool);
    }

    [Fact]
    public void UnknownValues_AreIgnoredOnSave_AndFallBackOnLoad()
    {
        var store = new InMemoryKeyValueStore();
        var s = new InsightsSettingsService(store);
        s.SaveTab("Nope");
        s.SaveDiffMode("stacked");
        Assert.Equal(0, store.Count);
        store.Set(InsightsSettingsService.TabKey, "bogus");
        store.Set(InsightsSettingsService.DiffModeKey, 3.0);
        store.Set(InsightsSettingsService.ShowHotspotsKey, "false");
        Assert.Equal("Problems", s.LoadTab());
        Assert.Equal("side", s.LoadDiffMode());
        Assert.True(s.LoadShowHotspots());
    }
}
