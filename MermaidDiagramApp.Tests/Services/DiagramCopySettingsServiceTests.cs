using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// DiagramCopySettingsService (v1.6 high-DPI copy): defaults, round trip, lenient and clamped
/// <c>Copy.Scale</c> (double/long/int/text), strict bool and format names, and persistence
/// through the real settings file (ints come back as numbers of another CLR type).
/// </summary>
public sealed class DiagramCopySettingsServiceTests
{
    [Fact]
    public void EmptyStore_GivesDefaults()
    {
        var settings = new DiagramCopySettingsService(new InMemoryKeyValueStore()).Load();

        Assert.Equal(DiagramCopySettings.Default, settings);
        Assert.Equal(2f, settings.Scale);
        Assert.False(settings.Transparent);
        Assert.Equal(DiagramClipboardFormat.Png, settings.Format);
    }

    [Fact]
    public void NullStore_GivesDefaults_AndSaveIsANoOp()
    {
        var service = new DiagramCopySettingsService(null);
        service.Save(new DiagramCopySettings(4, true, DiagramClipboardFormat.Svg));
        Assert.Equal(DiagramCopySettings.Default, service.Load());
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new InMemoryKeyValueStore();
        var service = new DiagramCopySettingsService(store);

        service.Save(new DiagramCopySettings(3, true, DiagramClipboardFormat.Svg));

        Assert.Equal(new DiagramCopySettings(3, true, DiagramClipboardFormat.Svg), service.Load());
        Assert.True(store.TryGetValue(DiagramCopySettingsService.FormatKey, out var format));
        Assert.Equal("Svg", format);
    }

    [Fact]
    public void Save_ClampsTheScale()
    {
        var service = new DiagramCopySettingsService(new InMemoryKeyValueStore());
        service.Save(new DiagramCopySettings(9, false, DiagramClipboardFormat.Png));
        Assert.Equal(4f, service.Load().Scale);
    }

    [Theory]
    [InlineData(3.0, 3f)]
    [InlineData(2.5, 2.5f)]
    [InlineData(0.25, 1f)]
    [InlineData(12.0, 4f)]
    [InlineData(-1.0, 2f)]
    [InlineData(double.NaN, 2f)]
    [InlineData(double.PositiveInfinity, 2f)]
    public void Scale_FromDouble_IsClamped(double stored, float expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(DiagramCopySettingsService.ScaleKey, stored);
        Assert.Equal(expected, new DiagramCopySettingsService(store).Load().Scale);
    }

    [Fact]
    public void Scale_AcceptsLongIntAndNumericText()
    {
        Assert.Equal(3f, DiagramCopySettingsService.ReadScale(3L));
        Assert.Equal(4f, DiagramCopySettingsService.ReadScale(4));
        Assert.Equal(1.5f, DiagramCopySettingsService.ReadScale(" 1.5 "));
        Assert.Equal(2f, DiagramCopySettingsService.ReadScale("abc"));
        Assert.Equal(2f, DiagramCopySettingsService.ReadScale(true));
        Assert.Equal(2f, DiagramCopySettingsService.ReadScale(null));
    }

    [Fact]
    public void WrongTypes_GiveDefaults()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(DiagramCopySettingsService.ScaleKey, true);
        store.Set(DiagramCopySettingsService.TransparentKey, "abc");
        store.Set(DiagramCopySettingsService.FormatKey, 1L);

        Assert.Equal(DiagramCopySettings.Default, new DiagramCopySettingsService(store).Load());
    }

    [Theory]
    [InlineData("svg", DiagramClipboardFormat.Svg)]
    [InlineData(" SVG ", DiagramClipboardFormat.Svg)]
    [InlineData("Png", DiagramClipboardFormat.Png)]
    [InlineData("gif", DiagramClipboardFormat.Png)]
    [InlineData("1", DiagramClipboardFormat.Png)]
    [InlineData("", DiagramClipboardFormat.Png)]
    public void Format_ByName(string stored, DiagramClipboardFormat expected)
    {
        Assert.Equal(expected, DiagramCopySettingsService.ReadFormat(stored));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData(1L, false)]
    [InlineData(2.0, false)]
    public void Transparent_IsReadStrictly(object stored, bool expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(DiagramCopySettingsService.TransparentKey, stored);
        Assert.Equal(expected, new DiagramCopySettingsService(store).Load().Transparent);
    }

    [Fact]
    public void PersistsThroughTheSettingsFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mdapp-copy-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, "settings.json");
        try
        {
            new DiagramCopySettingsService(new PortableKeyValueStore(file)).Save(new DiagramCopySettings(3, true, DiagramClipboardFormat.Svg));
            var loaded = new DiagramCopySettingsService(new PortableKeyValueStore(file)).Load();
            Assert.Equal(new DiagramCopySettings(3, true, DiagramClipboardFormat.Svg), loaded);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { /* best effort */ }
        }
    }
}
