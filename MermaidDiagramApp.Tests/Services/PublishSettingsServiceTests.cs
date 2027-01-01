using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class PublishSettingsServiceTests
{
    [Fact]
    public void Defaults_WhenEmpty()
    {
        var service = new PublishSettingsService(new InMemoryKeyValueStore());
        Assert.Null(service.LoadLastProfileId());
        Assert.Equal(30, service.LoadTimeoutSeconds());
        Assert.False(service.LoadConfirmBeforePublish());
    }

    [Fact]
    public void NullStore_UsesDefaults_AndNeverThrows()
    {
        var service = new PublishSettingsService(null);
        service.SaveTimeoutSeconds(60);
        service.SaveLastProfileId("p-gith01");
        Assert.Equal(30, service.LoadTimeoutSeconds());
        Assert.Null(service.LoadLastProfileId());
    }

    [Fact]
    public void LastProfileId_RoundTrips_AndInvalidIsIgnored()
    {
        var store = new InMemoryKeyValueStore();
        var service = new PublishSettingsService(store);
        service.SaveLastProfileId("p-gith01");
        Assert.Equal("p-gith01", new PublishSettingsService(store).LoadLastProfileId());
        service.SaveLastProfileId("../evil");
        Assert.Equal("p-gith01", service.LoadLastProfileId());
        service.SaveLastProfileId(null);
        Assert.Null(service.LoadLastProfileId());
    }

    [Theory]
    [InlineData(45.0, 45.0)]
    [InlineData(1.0, 5.0)]
    [InlineData(500.0, 120.0)]
    [InlineData(double.NaN, 30.0)]
    public void Timeout_IsClamped_OnSave(double input, double expected)
    {
        var store = new InMemoryKeyValueStore();
        new PublishSettingsService(store).SaveTimeoutSeconds(input);
        Assert.Equal(expected, new PublishSettingsService(store).LoadTimeoutSeconds());
        Assert.True(store.TryGetValue(PublishSettingsService.TimeoutSecondsKey, out var raw));
        Assert.IsType<double>(raw);
    }

    [Fact]
    public void Timeout_LenientRead_OfWrongTypes()
    {
        var store = new InMemoryKeyValueStore();
        var service = new PublishSettingsService(store);
        store.Set(PublishSettingsService.TimeoutSecondsKey, "60");
        Assert.Equal(30, service.LoadTimeoutSeconds());
        store.Set(PublishSettingsService.TimeoutSecondsKey, 90);
        Assert.Equal(90, service.LoadTimeoutSeconds());
        store.Set(PublishSettingsService.TimeoutSecondsKey, 1000.0);
        Assert.Equal(120, service.LoadTimeoutSeconds());
    }

    [Fact]
    public void ConfirmBeforePublish_RoundTrips_AndWrongTypeIsDefault()
    {
        var store = new InMemoryKeyValueStore();
        var service = new PublishSettingsService(store);
        service.SaveConfirmBeforePublish(true);
        Assert.True(new PublishSettingsService(store).LoadConfirmBeforePublish());
        store.Set(PublishSettingsService.ConfirmBeforePublishKey, "true");
        Assert.False(service.LoadConfirmBeforePublish());
    }

    [Fact]
    public void Keys_AreUnderPublishPrefix_AndNeverSecretLike()
    {
        var keys = new[] { PublishSettingsService.LastProfileIdKey, PublishSettingsService.TimeoutSecondsKey, PublishSettingsService.ConfirmBeforePublishKey };
        Assert.All(keys, k =>
        {
            Assert.StartsWith("Publish.", k);
            Assert.DoesNotMatch("(?i)token|secret|password|pin|passphrase", k);
        });
    }

    [Fact]
    public void ThrowingStore_IsSwallowed()
    {
        var service = new PublishSettingsService(new ThrowingStore());
        service.SaveConfirmBeforePublish(true);
        Assert.False(service.LoadConfirmBeforePublish());
        Assert.Equal(30, service.LoadTimeoutSeconds());
    }

    private sealed class ThrowingStore : IKeyValueStore
    {
        public bool TryGetValue(string key, out object? value) => throw new IOException("disk");
        public void Set(string key, object value) => throw new IOException("disk");
    }
}
