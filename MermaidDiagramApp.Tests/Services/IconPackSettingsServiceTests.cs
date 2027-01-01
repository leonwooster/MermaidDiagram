using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class IconPackSettingsServiceTests
{
    private static string Abs(string name) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "icon-packs", name));

    [Fact]
    public void Defaults_WhenEmpty()
    {
        var service = new IconPackSettingsService(new InMemoryKeyValueStore());
        Assert.Empty(service.LoadFolders());
        Assert.Equal("all", service.LoadLastFilter());
        Assert.Equal(IconInsertMode.NodeWithIcon, service.LoadLastInsertMode());
    }

    [Fact]
    public void NullStore_NeverThrows()
    {
        var service = new IconPackSettingsService(null);
        service.SaveFolders(new[] { Abs("a") });
        service.SaveLastFilter("aws");
        Assert.Empty(service.LoadFolders());
        Assert.Equal("all", service.LoadLastFilter());
    }

    [Fact]
    public void Folders_RoundTripAsJsonString()
    {
        var store = new InMemoryKeyValueStore();
        var service = new IconPackSettingsService(store);
        service.SaveFolders(new[] { Abs("a"), Abs("b") });
        Assert.True(store.TryGetValue(IconPackSettingsService.FoldersKey, out var raw));
        Assert.IsType<string>(raw);
        Assert.Equal(new[] { Abs("a"), Abs("b") }, new IconPackSettingsService(store).LoadFolders());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"a\":1}")]
    [InlineData("[1, true, null]")]
    [InlineData("")]
    public void Folders_InvalidJson_ReadsEmpty(string json)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(IconPackSettingsService.FoldersKey, json);
        Assert.Empty(new IconPackSettingsService(store).LoadFolders());
    }

    [Fact]
    public void Folders_WrongType_ReadsEmpty()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(IconPackSettingsService.FoldersKey, 42.0);
        Assert.Empty(new IconPackSettingsService(store).LoadFolders());
    }

    [Fact]
    public void Folders_DropInvalidDuplicateAndExtraEntries()
    {
        var store = new InMemoryKeyValueStore();
        var service = new IconPackSettingsService(store, StringComparison.Ordinal);
        var input = new List<string?> { "relative/path", "", null, Abs("x"), Abs("x"), Abs("bad\u0001"), "/" + new string('a', 1100) };
        input.AddRange(Enumerable.Range(0, 30).Select(i => Abs("f" + i)));
        service.SaveFolders(input);
        var loaded = service.LoadFolders();
        Assert.Equal(IconPackSettingsService.MaxFolders, loaded.Count);
        Assert.Equal(Abs("x"), loaded[0]);
        Assert.Equal(loaded.Count, loaded.Distinct().Count());
        Assert.DoesNotContain("relative/path", loaded);
    }

    [Fact]
    public void AddAndRemoveFolder()
    {
        var service = new IconPackSettingsService(new InMemoryKeyValueStore());
        Assert.True(service.AddFolder(Abs("a")));
        Assert.False(service.AddFolder(Abs("a")));
        Assert.False(service.AddFolder("not/absolute"));
        Assert.True(service.AddFolder(Abs("b")));
        Assert.True(service.RemoveFolder(Abs("a")));
        Assert.False(service.RemoveFolder(Abs("a")));
        Assert.Equal(new[] { Abs("b") }, service.LoadFolders());
    }

    [Fact]
    public void WindowsDrivePaths_AreKeptOnAnyOs()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(IconPackSettingsService.FoldersKey, "[\"C:\\\\Icons\\\\Acme\",\"D:/packs\"]");
        Assert.Equal(new[] { "C:\\Icons\\Acme", "D:/packs" }, new IconPackSettingsService(store).LoadFolders());
    }

    [Theory]
    [InlineData("aws", "aws")]
    [InlineData("CUSTOM", "custom")]
    [InlineData("local-acme-2", "local-acme-2")]
    [InlineData(null, "all")]
    public void LastFilter_RoundTrips(string? saved, string expected)
    {
        var store = new InMemoryKeyValueStore();
        new IconPackSettingsService(store).SaveLastFilter(saved);
        Assert.Equal(expected, new IconPackSettingsService(store).LoadLastFilter());
    }

    [Theory]
    [InlineData("bad filter!")]
    [InlineData("-x")]
    public void LastFilter_InvalidStoredValue_ReadsDefault(string stored)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(IconPackSettingsService.LastFilterKey, stored);
        Assert.Equal("all", new IconPackSettingsService(store).LoadLastFilter());
        new IconPackSettingsService(store).SaveLastFilter(stored);
        Assert.Equal(stored, store.TryGetValue(IconPackSettingsService.LastFilterKey, out var raw) ? raw : null);
    }

    [Theory]
    [InlineData(IconInsertMode.NodeWithIcon)]
    [InlineData(IconInsertMode.ArchitectureService)]
    [InlineData(IconInsertMode.IconOnNode)]
    public void LastInsertMode_RoundTrips(IconInsertMode mode)
    {
        var store = new InMemoryKeyValueStore();
        new IconPackSettingsService(store).SaveLastInsertMode(mode);
        Assert.Equal(mode.ToString(), store.TryGetValue(IconPackSettingsService.LastInsertModeKey, out var raw) ? raw : null);
        Assert.Equal(mode, new IconPackSettingsService(store).LoadLastInsertMode());
    }

    [Fact]
    public void LastInsertMode_UnknownOrWrongType_ReadsDefault()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(IconPackSettingsService.LastInsertModeKey, "Teleport");
        Assert.Equal(IconInsertMode.NodeWithIcon, new IconPackSettingsService(store).LoadLastInsertMode());
        store.Set(IconPackSettingsService.LastInsertModeKey, 2.0);
        Assert.Equal(IconInsertMode.NodeWithIcon, new IconPackSettingsService(store).LoadLastInsertMode());
        new IconPackSettingsService(store).SaveLastInsertMode((IconInsertMode)99);
        Assert.Equal(2.0, store.TryGetValue(IconPackSettingsService.LastInsertModeKey, out var raw) ? raw : null);
    }

    [Fact]
    public void Keys_AreUnderIconPacksPrefix_AndNeverSecrets()
    {
        var keys = new[] { IconPackSettingsService.FoldersKey, IconPackSettingsService.LastFilterKey, IconPackSettingsService.LastInsertModeKey };
        Assert.All(keys, k => Assert.StartsWith("IconPacks.", k));
        Assert.All(keys, k => Assert.DoesNotMatch("(?i)token|secret|password|pin|passphrase", k));
    }
}
