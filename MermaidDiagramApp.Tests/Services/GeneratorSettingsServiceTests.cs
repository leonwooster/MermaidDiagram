using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Generate from Folder settings (Generator.Mode / MaxDepth / MaxNodes / RespectGitIgnore / LastFolder).</summary>
public class GeneratorSettingsServiceTests
{
    [Fact]
    public void Defaults_FromEmptyOrMissingStore()
    {
        foreach (var service in new[] { new GeneratorSettingsService(new InMemoryKeyValueStore()), new GeneratorSettingsService(null) })
        {
            var settings = service.Load();
            Assert.Equal(GeneratorSettings.Default, settings);
            Assert.Equal(CodebaseDiagramMode.Auto, settings.Mode);
            Assert.Equal(6, settings.MaxDepth);
            Assert.Equal(150, settings.MaxNodes);
            Assert.True(settings.RespectGitIgnore);
            Assert.Null(settings.LastFolder);
        }
    }

    [Fact]
    public void Save_RoundTripsAndStoresModeByName()
    {
        var store = new InMemoryKeyValueStore();
        var saved = new GeneratorSettings(CodebaseDiagramMode.DependencyGraph, 9, 300, false, @"C:\src\shop");

        new GeneratorSettingsService(store).Save(saved);

        Assert.True(store.TryGetValue(GeneratorSettingsService.ModeKey, out var mode));
        Assert.Equal("DependencyGraph", mode);
        Assert.Equal(saved, new GeneratorSettingsService(store).Load());
    }

    [Fact]
    public void Save_ClampsLimitsAndSkipsBlankFolder()
    {
        var store = new InMemoryKeyValueStore();
        new GeneratorSettingsService(store).Save(new GeneratorSettings(CodebaseDiagramMode.ErDiagram, 99, 1, true, "   "));

        var loaded = new GeneratorSettingsService(store).Load();
        Assert.Equal(20, loaded.MaxDepth);
        Assert.Equal(10, loaded.MaxNodes);
        Assert.Null(loaded.LastFolder);
        Assert.False(store.TryGetValue(GeneratorSettingsService.LastFolderKey, out _));
    }

    [Fact]
    public void UndefinedModeIsSavedAsAuto()
    {
        var store = new InMemoryKeyValueStore();
        new GeneratorSettingsService(store).Save(GeneratorSettings.Default with { Mode = (CodebaseDiagramMode)42 });

        Assert.Equal(CodebaseDiagramMode.Auto, new GeneratorSettingsService(store).Load().Mode);
    }

    [Theory]
    [InlineData(2.0, 2)]
    [InlineData(2L, 2)]
    [InlineData(2, 2)]
    [InlineData("3", 3)]
    [InlineData(" 4.4 ", 4)]
    [InlineData(0.0, 1)]
    [InlineData(1000L, 20)]
    public void MaxDepth_ReadsAnyNumericShapeAndClamps(object stored, int expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(GeneratorSettingsService.MaxDepthKey, stored);

        Assert.Equal(expected, new GeneratorSettingsService(store).Load().MaxDepth);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData(true)]
    [InlineData("")]
    [InlineData(double.NaN)]
    public void WrongTypes_FallBackToDefaults(object wrong)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(GeneratorSettingsService.ModeKey, wrong is string ? "NotAMode" : wrong);
        store.Set(GeneratorSettingsService.MaxDepthKey, wrong);
        store.Set(GeneratorSettingsService.MaxNodesKey, wrong);
        store.Set(GeneratorSettingsService.RespectGitIgnoreKey, "maybe");
        store.Set(GeneratorSettingsService.LastFolderKey, 12.0);

        Assert.Equal(GeneratorSettings.Default, new GeneratorSettingsService(store).Load());
    }

    [Theory]
    [InlineData("classdiagram", CodebaseDiagramMode.ClassDiagram)]
    [InlineData(" FolderArchitecture ", CodebaseDiagramMode.FolderArchitecture)]
    [InlineData("2", CodebaseDiagramMode.Auto)]
    [InlineData("-1", CodebaseDiagramMode.Auto)]
    [InlineData("Nope", CodebaseDiagramMode.Auto)]
    public void Mode_ReadsNamesOnly(string stored, CodebaseDiagramMode expected)
    {
        Assert.Equal(expected, GeneratorSettingsService.ReadMode(stored, CodebaseDiagramMode.Auto));
    }

    [Fact]
    public void SaveLastFolder_StoresAloneAndIgnoresOverlongPaths()
    {
        var store = new InMemoryKeyValueStore();
        var service = new GeneratorSettingsService(store);

        service.SaveLastFolder("/home/me/repo");
        service.SaveLastFolder(new string('x', GeneratorSettingsService.MaxFolderLength + 1));
        service.SaveLastFolder(null);

        Assert.Equal("/home/me/repo", service.Load().LastFolder);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void ToOptions_CarriesChoicesAndClamps()
    {
        var options = new GeneratorSettings(CodebaseDiagramMode.ClassDiagram, 50, 5, false, null).ToOptions("/src");

        Assert.Equal("/src", options.RootPath);
        Assert.Equal(CodebaseDiagramMode.ClassDiagram, options.Mode);
        Assert.Equal(20, options.MaxDepth);
        Assert.Equal(10, options.MaxNodes);
        Assert.False(options.RespectGitIgnore);
    }

    [Fact]
    public void ThrowingStore_NeverThrows()
    {
        var service = new GeneratorSettingsService(new ThrowingStore());

        Assert.Equal(GeneratorSettings.Default, service.Load());
        service.Save(GeneratorSettings.Default with { LastFolder = "/x" });
        service.SaveLastFolder("/x");
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("boom");
        public void Set(string key, object value) => throw new IOException("boom");
        public void SetMany(IEnumerable<KeyValuePair<string, object>> values) => throw new IOException("boom");
    }
}
