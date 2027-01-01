using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class InMemoryPublishSecretStoreTests
{
    [Fact]
    public void IsNotPersistent_AndStartsEmpty()
    {
        var store = new InMemoryPublishSecretStore();
        Assert.False(store.IsPersistent);
        Assert.False(store.HasSecret("p-gith01"));
        Assert.Null(store.GetSecret("p-gith01"));
    }

    [Fact]
    public void SetGetRemove_RoundTrip()
    {
        var store = new InMemoryPublishSecretStore();
        Assert.True(store.TrySetSecret("p-gith01", " " + GitHubToken + " ", out var error), error);
        Assert.Equal(GitHubToken, store.GetSecret("p-gith01"));
        Assert.True(store.RemoveSecret("p-gith01"));
        Assert.False(store.RemoveSecret("p-gith01"));
        Assert.Null(store.GetSecret("p-gith01"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234567")]
    [InlineData("with space token")]
    public void InvalidSecrets_AreRejected(string secret)
    {
        var store = new InMemoryPublishSecretStore();
        Assert.False(store.TrySetSecret("p-gith01", secret, out var error));
        Assert.NotNull(error);
        Assert.False(store.HasSecret("p-gith01"));
    }

    [Fact]
    public void InvalidProfileId_IsRejected()
    {
        var store = new InMemoryPublishSecretStore();
        Assert.False(store.TrySetSecret("nope", GitHubToken, out var error));
        Assert.Equal(PublishSecretMessages.UnknownProfile, error);
        Assert.False(store.HasSecret("nope"));
    }

    [Fact]
    public void Changed_IsRaised_AndThrowingHandlerIsSwallowed()
    {
        var store = new InMemoryPublishSecretStore();
        var raised = 0;
        store.Changed += (_, _) => { raised++; throw new InvalidOperationException("handler"); };
        Assert.True(store.TrySetSecret("p-gith01", GitHubToken, out _));
        Assert.True(store.RemoveSecret("p-gith01"));
        Assert.Equal(2, raised);
    }

    [Fact]
    public void ProfilesAreIsolated_AndCaseSensitive()
    {
        var store = new InMemoryPublishSecretStore();
        store.TrySetSecret("p-aaaaaa", GitHubToken, out _);
        store.TrySetSecret("p-bbbbbb", NotionToken, out _);
        Assert.Equal(GitHubToken, store.GetSecret("p-aaaaaa"));
        Assert.Equal(NotionToken, store.GetSecret("p-bbbbbb"));
        Assert.Null(store.GetSecret("p-AAAAAA"));
    }
}
