using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="SubDiagramSettingsService"/>: defaults, round trips, lenient reads, no throwing.</summary>
public class SubDiagramSettingsServiceTests
{
    [Fact]
    public void Defaults_WhenEmpty()
    {
        var service = new SubDiagramSettingsService(new InMemoryKeyValueStore());
        Assert.True(service.LoadShowBadges());
        Assert.True(service.LoadAnimate());
        Assert.True(service.LoadOpenAfterCreate());
        Assert.Equal(SubDiagramFolderMode.ParentStemSubfolder, service.LoadDefaultFolderMode());
        Assert.Equal(SubDiagramTemplate.Flowchart, service.LoadDefaultTemplate());
    }

    [Fact]
    public void Bools_RoundTrip()
    {
        var store = new InMemoryKeyValueStore();
        var service = new SubDiagramSettingsService(store);
        service.SaveShowBadges(false);
        service.SaveAnimate(false);
        service.SaveOpenAfterCreate(false);
        var reloaded = new SubDiagramSettingsService(store);
        Assert.False(reloaded.LoadShowBadges());
        Assert.False(reloaded.LoadAnimate());
        Assert.False(reloaded.LoadOpenAfterCreate());
        Assert.True(store.TryGetValue(SubDiagramSettingsService.ShowBadgesKey, out var raw));
        Assert.Equal(false, raw);
    }

    [Theory]
    [InlineData(SubDiagramFolderMode.SameFolder)]
    [InlineData(SubDiagramFolderMode.ParentStemSubfolder)]
    [InlineData(SubDiagramFolderMode.Custom)]
    public void FolderMode_RoundTripsAsName(SubDiagramFolderMode mode)
    {
        var store = new InMemoryKeyValueStore();
        new SubDiagramSettingsService(store).SaveDefaultFolderMode(mode);
        Assert.Equal(mode, new SubDiagramSettingsService(store).LoadDefaultFolderMode());
        Assert.True(store.TryGetValue(SubDiagramSettingsService.DefaultFolderModeKey, out var raw));
        Assert.Equal(mode.ToString(), raw);
    }

    [Theory]
    [InlineData(SubDiagramTemplate.Flowchart)]
    [InlineData(SubDiagramTemplate.Sequence)]
    [InlineData(SubDiagramTemplate.Architecture)]
    [InlineData(SubDiagramTemplate.Blank)]
    public void Template_RoundTripsAsName(SubDiagramTemplate template)
    {
        var store = new InMemoryKeyValueStore();
        new SubDiagramSettingsService(store).SaveDefaultTemplate(template);
        Assert.Equal(template, new SubDiagramSettingsService(store).LoadDefaultTemplate());
    }

    [Fact]
    public void WrongTypes_ReadAsDefaults()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(SubDiagramSettingsService.ShowBadgesKey, 0.0);
        store.Set(SubDiagramSettingsService.AnimateKey, "maybe");
        store.Set(SubDiagramSettingsService.DefaultFolderModeKey, 2.0);
        store.Set(SubDiagramSettingsService.DefaultTemplateKey, "Gantt");
        var service = new SubDiagramSettingsService(store);
        Assert.True(service.LoadShowBadges());
        Assert.True(service.LoadAnimate());
        Assert.Equal(SubDiagramFolderMode.ParentStemSubfolder, service.LoadDefaultFolderMode());
        Assert.Equal(SubDiagramTemplate.Flowchart, service.LoadDefaultTemplate());
    }

    [Fact]
    public void LenientStrings_AreAccepted()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(SubDiagramSettingsService.ShowBadgesKey, " false ");
        store.Set(SubDiagramSettingsService.DefaultFolderModeKey, "samefolder");
        store.Set(SubDiagramSettingsService.DefaultTemplateKey, " SEQUENCE ");
        var service = new SubDiagramSettingsService(store);
        Assert.False(service.LoadShowBadges());
        Assert.Equal(SubDiagramFolderMode.SameFolder, service.LoadDefaultFolderMode());
        Assert.Equal(SubDiagramTemplate.Sequence, service.LoadDefaultTemplate());
    }

    [Fact]
    public void UndefinedEnumValues_AreNotSaved()
    {
        var store = new InMemoryKeyValueStore();
        var service = new SubDiagramSettingsService(store);
        service.SaveDefaultFolderMode((SubDiagramFolderMode)42);
        service.SaveDefaultTemplate((SubDiagramTemplate)42);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void NullOrThrowingStore_NeverThrows()
    {
        foreach (var service in new[] { new SubDiagramSettingsService(null), new SubDiagramSettingsService(new ThrowingStore()) })
        {
            service.SaveShowBadges(false);
            service.SaveDefaultTemplate(SubDiagramTemplate.Blank);
            Assert.True(service.LoadShowBadges());
            Assert.Equal(SubDiagramTemplate.Flowchart, service.LoadDefaultTemplate());
        }
    }

    [Fact]
    public void Keys_AreDrillPrefixed_AndHoldNoSecrets()
    {
        var keys = new[]
        {
            SubDiagramSettingsService.ShowBadgesKey, SubDiagramSettingsService.AnimateKey, SubDiagramSettingsService.DefaultFolderModeKey,
            SubDiagramSettingsService.DefaultTemplateKey, SubDiagramSettingsService.OpenAfterCreateKey
        };
        Assert.All(keys, key => Assert.StartsWith("Drill.", key));
        Assert.All(keys, key => Assert.DoesNotMatch("(?i)token|secret|password|pin|passphrase", key));
        Assert.Equal(new[] { "Drill.ShowBadges", "Drill.Animate", "Drill.DefaultFolderMode", "Drill.DefaultTemplate", "Drill.OpenAfterCreate" }, keys);
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new InvalidOperationException("boom");
        public void Set(string key, object value) => throw new InvalidOperationException("boom");
    }
}
