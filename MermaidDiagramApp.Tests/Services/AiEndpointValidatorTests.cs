using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Spec §3.1.3 endpoint/model validation (pure).</summary>
public sealed class AiEndpointValidatorTests
{
    private static AiConfigValidation V(AiProviderKind kind, string endpoint, string? model = null) =>
        AiEndpointValidator.Validate(new AiProviderConfig(kind, endpoint, model ?? AiProviderDefaults.GetModel(kind)));

    [Fact]
    public void NullConfig_IsInvalid() => Assert.False(AiEndpointValidator.Validate(null).IsValid);

    [Theory]
    [InlineData(AiProviderKind.OpenAI, "https://api.openai.com/v1")]
    [InlineData(AiProviderKind.Anthropic, "https://api.anthropic.com")]
    [InlineData(AiProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta/")]
    [InlineData(AiProviderKind.OpenAI, "http://localhost:1234/v1")]
    [InlineData(AiProviderKind.OpenAI, "http://127.0.0.1:8080")]
    [InlineData(AiProviderKind.Anthropic, "http://127.5.6.7")]
    [InlineData(AiProviderKind.Gemini, "http://[::1]:9000")]
    [InlineData(AiProviderKind.Ollama, "http://localhost:11434")]
    [InlineData(AiProviderKind.Ollama, "https://ollama.example.com")]
    [InlineData(AiProviderKind.Ollama, "http://127.0.0.1:11434/")]
    public void ValidEndpoints(AiProviderKind kind, string endpoint)
    {
        var result = V(kind, endpoint);
        Assert.True(result.IsValid, result.Error);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI, "http://api.openai.com/v1")]
    [InlineData(AiProviderKind.Anthropic, "http://example.com")]
    [InlineData(AiProviderKind.Gemini, "http://10.0.0.5")]
    [InlineData(AiProviderKind.OpenAI, "http://192.168.1.10:1234")]
    public void KeyedProviders_RejectNonLoopbackHttp(AiProviderKind kind, string endpoint)
    {
        var result = V(kind, endpoint);
        Assert.False(result.IsValid);
        Assert.Contains("https", result.Error);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI)]
    [InlineData(AiProviderKind.Anthropic)]
    [InlineData(AiProviderKind.Gemini)]
    [InlineData(AiProviderKind.Ollama)]
    public void MetadataAddressOverHttp_IsRejected(AiProviderKind kind)
    {
        Assert.False(V(kind, "http://169.254.169.254").IsValid);
    }

    [Fact]
    public void UserInfo_IsRejected()
    {
        var result = V(AiProviderKind.OpenAI, "https://user:pw@api.openai.com");
        Assert.False(result.IsValid);
        Assert.Contains("password", result.Error);
    }

    [Fact]
    public void UserInfoWithoutPassword_IsRejected() => Assert.False(V(AiProviderKind.Ollama, "http://admin@localhost:11434").IsValid);

    [Theory]
    [InlineData("https://api.openai.com/v1?key=abc")]
    [InlineData("https://api.openai.com/v1?")]
    public void Query_IsRejected(string endpoint) => Assert.False(V(AiProviderKind.OpenAI, endpoint).IsValid);

    [Theory]
    [InlineData("https://api.openai.com/v1#frag")]
    [InlineData("https://api.openai.com/v1#")]
    public void Fragment_IsRejected(string endpoint) => Assert.False(V(AiProviderKind.OpenAI, endpoint).IsValid);

    [Theory]
    [InlineData("ftp://api.openai.com")]
    [InlineData("file:///C:/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ws://localhost:11434")]
    public void NonHttpSchemes_AreRejected(string endpoint) => Assert.False(V(AiProviderKind.Ollama, endpoint).IsValid);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("api.openai.com/v1")]
    [InlineData("/v1/chat")]
    [InlineData("https://api.openai.com/v 1")]
    [InlineData("https://api.openai.com/v1\n")]
    [InlineData(" https://api.openai.com/v1")]
    [InlineData("https://api.openai.com/\tv1")]
    public void MalformedEndpoints_AreRejected(string endpoint) => Assert.False(V(AiProviderKind.OpenAI, endpoint).IsValid);

    [Fact]
    public void OverlongEndpoint_IsRejected()
    {
        var endpoint = "https://api.openai.com/" + new string('a', 2048);
        var result = V(AiProviderKind.OpenAI, endpoint);
        Assert.False(result.IsValid);
        Assert.Contains("too long", result.Error);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI, "https://my-proxy.example.com/v1", "my-proxy.example.com")]
    [InlineData(AiProviderKind.Anthropic, "https://gateway.corp/anthropic", "gateway.corp")]
    [InlineData(AiProviderKind.Gemini, "https://Proxy.Example.org", "proxy.example.org")]
    public void KeyedProviders_WarnWhenHostDiffersFromDefault(AiProviderKind kind, string endpoint, string host)
    {
        var result = V(kind, endpoint);
        Assert.True(result.IsValid);
        Assert.Contains($"Your API key will be sent to {host}", result.Warnings);
    }

    [Fact]
    public void KeyedProvider_LoopbackProxy_AlsoWarns()
    {
        var result = V(AiProviderKind.OpenAI, "http://localhost:4000");
        Assert.True(result.IsValid);
        Assert.Single(result.Warnings);
    }

    [Theory]
    [InlineData("http://10.1.2.3:11434", "10.1.2.3")]
    [InlineData("http://172.16.0.9:11434", "172.16.0.9")]
    [InlineData("http://172.31.255.1", "172.31.255.1")]
    [InlineData("http://192.168.0.50:11434", "192.168.0.50")]
    [InlineData("http://gpu-box.local:11434", "gpu-box.local")]
    public void Ollama_PrivateLanHttp_AllowedWithWarning(string endpoint, string host)
    {
        var result = V(AiProviderKind.Ollama, endpoint);
        Assert.True(result.IsValid, result.Error);
        Assert.Contains($"Diagram text is sent unencrypted to {host}", result.Warnings);
    }

    [Theory]
    [InlineData("http://ollama.example.com")]
    [InlineData("http://8.8.8.8:11434")]
    [InlineData("http://172.32.0.1")]
    [InlineData("http://172.15.0.1")]
    [InlineData("http://192.169.0.1")]
    [InlineData("http://11.0.0.1")]
    [InlineData("http://local")]
    public void Ollama_PublicHttp_IsRejected(string endpoint)
    {
        var result = V(AiProviderKind.Ollama, endpoint);
        Assert.False(result.IsValid);
        Assert.Equal("Use https for non-local Ollama servers.", result.Error);
    }

    [Fact]
    public void Ollama_Loopback_HasNoWarning()
    {
        Assert.Empty(V(AiProviderKind.Ollama, "http://localhost:11434").Warnings);
    }

    [Theory]
    [InlineData("llama3.1", true)]
    [InlineData("qwen2.5-coder:7b", true)]
    [InlineData("library/llama3:8b-instruct", true)]
    [InlineData("hf.co/user/model@sha", true)]
    [InlineData("gpt-4.1-mini", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("has space", false)]
    [InlineData("semi;colon", false)]
    [InlineData("quote\"", false)]
    [InlineData("new\nline", false)]
    [InlineData("emoji-\u00e9", false)]
    public void ModelNames(string model, bool valid)
    {
        Assert.Equal(valid, V(AiProviderKind.Ollama, "http://localhost:11434", model).IsValid);
        Assert.Equal(valid, AiEndpointValidator.ValidateModel(model) == null);
    }

    [Fact]
    public void Model_At128Chars_IsValid_At129_IsNot()
    {
        Assert.Null(AiEndpointValidator.ValidateModel(new string('m', 128)));
        Assert.NotNull(AiEndpointValidator.ValidateModel(new string('m', 129)));
    }

    [Fact]
    public void EndpointError_TakesPrecedenceOverModelError()
    {
        var result = V(AiProviderKind.OpenAI, "ftp://x", "");
        Assert.False(result.IsValid);
        Assert.Contains("https://", result.Error);
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("api.localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.255.255.254", true)]
    [InlineData("[::1]", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("128.0.0.1", false)]
    [InlineData("localhost.evil.com", false)]
    [InlineData("", false)]
    public void IsLoopbackHost(string host, bool expected) => Assert.Equal(expected, AiEndpointValidator.IsLoopbackHost(host));
}
