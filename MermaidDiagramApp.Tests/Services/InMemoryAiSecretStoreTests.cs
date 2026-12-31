using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class InMemoryAiSecretStoreTests
{
    private const string Key = "sk-test-0123456789abcdef";

    [Fact]
    public void IsNotPersistent_AndStartsEmpty()
    {
        var store = new InMemoryAiSecretStore();
        Assert.False(store.IsPersistent);
        foreach (var kind in Enum.GetValues<AiProviderKind>())
        {
            Assert.False(store.HasSecret(kind));
            Assert.Null(store.GetSecret(kind));
        }
    }

    [Fact]
    public void SetGetRemove_RoundTrip()
    {
        var store = new InMemoryAiSecretStore();
        Assert.True(store.TrySetSecret(AiProviderKind.Anthropic, "  " + Key + " ", out var error));
        Assert.Null(error);
        Assert.Equal(Key, store.GetSecret(AiProviderKind.Anthropic));
        Assert.True(store.RemoveSecret(AiProviderKind.Anthropic));
        Assert.False(store.HasSecret(AiProviderKind.Anthropic));
        Assert.False(store.RemoveSecret(AiProviderKind.Anthropic));
    }

    [Fact]
    public void KeysArePerProvider()
    {
        var store = new InMemoryAiSecretStore();
        store.TrySetSecret(AiProviderKind.OpenAI, Key, out _);
        store.TrySetSecret(AiProviderKind.Gemini, "AIzaSyTest-0123456789", out _);
        Assert.Equal(Key, store.GetSecret(AiProviderKind.OpenAI));
        Assert.Equal("AIzaSyTest-0123456789", store.GetSecret(AiProviderKind.Gemini));
        Assert.False(store.HasSecret(AiProviderKind.Anthropic));
    }

    [Theory]
    [InlineData("abc", AiSecretValidation.LengthMessage)]
    [InlineData("has a space in it", AiSecretValidation.InvalidCharactersMessage)]
    [InlineData("", AiSecretValidation.EmptyMessage)]
    [InlineData("naïve-key-123456", AiSecretValidation.InvalidCharactersMessage)]
    public void Invalid_IsRejected_WithMessageThatDoesNotEchoTheKey(string secret, string expected)
    {
        var store = new InMemoryAiSecretStore();
        Assert.False(store.TrySetSecret(AiProviderKind.OpenAI, secret, out var error));
        Assert.Equal(expected, error);
        Assert.False(store.HasSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void Validation_Boundaries_8And512()
    {
        var store = new InMemoryAiSecretStore();
        Assert.False(store.TrySetSecret(AiProviderKind.OpenAI, new string('k', 7), out _));
        Assert.True(store.TrySetSecret(AiProviderKind.OpenAI, new string('k', 8), out _));
        Assert.True(store.TrySetSecret(AiProviderKind.OpenAI, new string('k', 512), out _));
        Assert.False(store.TrySetSecret(AiProviderKind.OpenAI, new string('k', 513), out _));
        Assert.True(store.TrySetSecret(AiProviderKind.OpenAI, "!~" + new string('x', 6), out _));
    }

    [Fact]
    public void Changed_RaisedOnSetAndRemoveOnly()
    {
        var store = new InMemoryAiSecretStore();
        var count = 0;
        store.Changed += (_, _) => count++;
        store.TrySetSecret(AiProviderKind.OpenAI, Key, out _);
        store.TrySetSecret(AiProviderKind.OpenAI, "bad", out _);
        store.RemoveSecret(AiProviderKind.Ollama);
        store.RemoveSecret(AiProviderKind.OpenAI);
        Assert.Equal(2, count);
    }

    [Fact]
    public void ConcurrentWrites_DoNotThrow()
    {
        var store = new InMemoryAiSecretStore();
        Parallel.For(0, 200, i =>
        {
            var kind = (AiProviderKind)(i % 4);
            store.TrySetSecret(kind, Key + i, out _);
            store.GetSecret(kind);
            if (i % 3 == 0) store.RemoveSecret(kind);
        });
        Assert.False(store.IsPersistent);
    }
}
