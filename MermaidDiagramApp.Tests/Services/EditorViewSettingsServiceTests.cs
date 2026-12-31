using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Preview zoom (View.PreviewZoom) and editor font size (View.EditorFontSize) persistence.</summary>
public sealed class EditorViewSettingsServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mdapp-view-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Load_Defaults_WhenNothingSaved()
    {
        var settings = new EditorViewSettingsService(new InMemoryKeyValueStore()).Load();

        Assert.Equal(1.0, settings.PreviewZoom);
        Assert.Equal(14, settings.EditorFontSize);
        Assert.Equal(EditorViewSettings.Default, settings);
    }

    [Fact]
    public void Load_WithoutStore_Defaults()
    {
        Assert.Equal(EditorViewSettings.Default, new EditorViewSettingsService(null).Load());
    }

    [Fact]
    public void SaveThenLoad_RoundTripsThroughSettingsFile()
    {
        var file = Path.Combine(_folder, "settings.json");
        new EditorViewSettingsService(new PortableKeyValueStore(file)).Save(new EditorViewSettings(1.3, 17.5));

        var loaded = new EditorViewSettingsService(new PortableKeyValueStore(file)).Load();

        Assert.Equal(1.3, loaded.PreviewZoom, 6);
        Assert.Equal(17.5, loaded.EditorFontSize, 6);
    }

    [Fact]
    public void WholeNumbers_ComeBackAsDouble_AndStillLoad()
    {
        // PortableKeyValueStore returns JSON integers as long/double; zoom 2 and font 20 are integers
        var file = Path.Combine(_folder, "settings.json");
        new EditorViewSettingsService(new PortableKeyValueStore(file)).Save(new EditorViewSettings(2, 20));

        var store = new PortableKeyValueStore(file);
        Assert.True(store.TryGetValue(EditorViewSettingsService.PreviewZoomKey, out var raw));
        Assert.IsType<double>(raw);

        var loaded = new EditorViewSettingsService(store).Load();
        Assert.Equal(2.0, loaded.PreviewZoom);
        Assert.Equal(20.0, loaded.EditorFontSize);
    }

    [Theory]
    [InlineData(10L, 3.0)]
    [InlineData(0.1, 0.5)]
    [InlineData("1.25", 1.25)]
    [InlineData(2, 2.0)]
    public void Load_ClampsAndAcceptsNumericTypes(object stored, double expectedZoom)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(EditorViewSettingsService.PreviewZoomKey, stored);

        Assert.Equal(expectedZoom, new EditorViewSettingsService(store).Load().PreviewZoom, 6);
    }

    [Theory]
    [InlineData("big")]
    [InlineData(true)]
    [InlineData(-4.0)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Load_InvalidValues_FallBackToDefault_IndependentlyPerKey(object bad)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(EditorViewSettingsService.PreviewZoomKey, bad);
        store.Set(EditorViewSettingsService.EditorFontSizeKey, 18.0);

        var loaded = new EditorViewSettingsService(store).Load();

        Assert.Equal(1.0, loaded.PreviewZoom);
        Assert.Equal(18.0, loaded.EditorFontSize);
    }

    [Theory]
    [InlineData(0.2, 0.5)]
    [InlineData(5.0, 3.0)]
    [InlineData(1.234, 1.23)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(-1, 1.0)]
    public void ClampPreviewZoom(double input, double expected)
    {
        Assert.Equal(expected, EditorViewSettingsService.ClampPreviewZoom(input), 6);
    }

    [Theory]
    [InlineData(2, 8)]
    [InlineData(100, 36)]
    [InlineData(13.26, 13.3)]
    [InlineData(double.PositiveInfinity, 14)]
    [InlineData(0, 14)]
    public void ClampEditorFontSize(double input, double expected)
    {
        Assert.Equal(expected, EditorViewSettingsService.ClampEditorFontSize(input), 6);
    }

    [Fact]
    public void Save_ClampsBeforeWriting()
    {
        var store = new InMemoryKeyValueStore();
        new EditorViewSettingsService(store).Save(new EditorViewSettings(99, 1));

        Assert.True(store.TryGetValue(EditorViewSettingsService.PreviewZoomKey, out var zoom));
        Assert.True(store.TryGetValue(EditorViewSettingsService.EditorFontSizeKey, out var size));
        Assert.Equal(3.0, zoom);
        Assert.Equal(8.0, size);
    }

    [Theory]
    [InlineData(1.0, 1, 1.1)]
    [InlineData(1.0, -1, 0.9)]
    [InlineData(1.07, 1, 1.2)]      // snaps to the 0.1 grid first (1.07 → 1.1) then steps
    [InlineData(3.0, 1, 3.0)]
    [InlineData(0.5, -1, 0.5)]
    [InlineData(2.4, 0, 1.0)]
    public void StepPreviewZoom(double current, int direction, double expected)
    {
        Assert.Equal(expected, EditorViewSettingsService.StepPreviewZoom(current, direction), 6);
    }

    [Theory]
    [InlineData(14, 1, 15)]
    [InlineData(14, -1, 13)]
    [InlineData(36, 1, 36)]
    [InlineData(8, -1, 8)]
    [InlineData(22, 0, 14)]
    [InlineData(13.6, 1, 15)]
    public void StepEditorFontSize(double current, int direction, double expected)
    {
        Assert.Equal(expected, EditorViewSettingsService.StepEditorFontSize(current, direction), 6);
    }

    [Fact]
    public void RepeatedZoomIn_EndsAtMaximum()
    {
        var zoom = 1.0;
        for (var i = 0; i < 50; i++) zoom = EditorViewSettingsService.StepPreviewZoom(zoom, 1);
        Assert.Equal(EditorViewSettingsService.MaxPreviewZoom, zoom);
    }

    [Theory]
    [InlineData(14, 100)]
    [InlineData(21, 150)]
    [InlineData(7, 57)]   // clamped to 8 first
    [InlineData(36, 257)]
    public void FontSizeToZoomPercent(double size, int expectedPercent)
    {
        Assert.Equal(expectedPercent, EditorViewSettingsService.FontSizeToZoomPercent(size));
    }

    [Theory]
    [InlineData(100, 14)]
    [InlineData(150, 21)]
    [InlineData(10, 8)]
    [InlineData(1000, 36)]
    [InlineData(0, 14)]
    public void ZoomPercentToFontSize(double percent, double expected)
    {
        Assert.Equal(expected, EditorViewSettingsService.ZoomPercentToFontSize(percent), 6);
    }

    [Fact]
    public void FontSize_ZoomPercent_RoundTrip_WholeSizes()
    {
        for (var size = 8; size <= 36; size++)
        {
            var percent = EditorViewSettingsService.FontSizeToZoomPercent(size);
            Assert.Equal(size, EditorViewSettingsService.ZoomPercentToFontSize(percent), 0);
        }
    }

    [Fact]
    public void FormatPercent_IsInvariant()
    {
        Assert.Equal("120%", EditorViewSettingsService.FormatPercent(1.2));
        Assert.Equal("50%", EditorViewSettingsService.FormatPercent(0.5));
    }
}
