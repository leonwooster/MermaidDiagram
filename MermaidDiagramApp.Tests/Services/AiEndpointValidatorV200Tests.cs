using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiEndpointValidatorV200Tests
{
    private static (string? Error, List<string> Warnings) Check(AiProviderKind kind, string? endpoint)
    {
        var warnings = new List<string>();
        var error = AiEndpointValidator.ValidateEndpoint(kind, endpoint, warnings);
        return (error, warnings);
    }

    // ---- LM Studio (Ollama rules) ----

    [Theory]
    [InlineData("http://localhost:1234/v1")]
    [InlineData("http://127.0.0.1:1234/v1")]
    [InlineData("http://[::1]:1234/v1")]
    [InlineData("https://localhost:1234/v1")]
    public void LmStudio_Loopback_IsValid_WithoutWarnings(string endpoint)
    {
        var (error, warnings) = Check(AiProviderKind.LmStudio, endpoint);
        Assert.Null(error);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("http://192.168.1.20:1234/v1")]
    [InlineData("http://10.0.0.5:1234/v1")]
    [InlineData("http://172.16.4.4:1234/v1")]
    [InlineData("http://studio.local:1234/v1")]
    public void LmStudio_HttpPrivateLan_IsValid_WithUnencryptedWarning(string endpoint)
    {
        var (error, warnings) = Check(AiProviderKind.LmStudio, endpoint);
        Assert.Null(error);
        Assert.Contains(warnings, w => w.Contains("unencrypted", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://example.com/v1")]
    [InlineData("http://8.8.8.8:1234/v1")]
    public void LmStudio_HttpPublicHost_IsRejected(string endpoint)
    {
        var (error, _) = Check(AiProviderKind.LmStudio, endpoint);
        Assert.Equal("Use https for non-local LM Studio servers.", error);
    }

    [Fact]
    public void LmStudio_HttpsPublicHost_IsValid_WithWarning()
    {
        var (error, warnings) = Check(AiProviderKind.LmStudio, "https://lm.example.com/v1");
        Assert.Null(error);
        Assert.Contains(warnings, w => w.Contains("lm.example.com", StringComparison.Ordinal));
    }

    [Fact]
    public void LmStudio_NeverGetsTheApiKeyWarning()
    {
        var (_, warnings) = Check(AiProviderKind.LmStudio, "https://lm.example.com/v1");
        Assert.DoesNotContain(warnings, w => w.Contains("API key", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://user:pw@localhost:1234/v1")]
    [InlineData("http://localhost:1234/v1?x=1")]
    [InlineData("http://localhost:1234/v1#f")]
    [InlineData("ftp://localhost:1234")]
    [InlineData("localhost:1234")]
    [InlineData("")]
    public void LmStudio_SharesGenericUrlRules(string endpoint)
    {
        Assert.NotNull(Check(AiProviderKind.LmStudio, endpoint).Error);
    }

    [Fact]
    public void Ollama_PublicHttpsHost_StillHasNoWarning()
    {
        var (error, warnings) = Check(AiProviderKind.Ollama, "https://ollama.example.com");
        Assert.Null(error);
        Assert.Empty(warnings);
        Assert.Equal("Use https for non-local Ollama servers.", Check(AiProviderKind.Ollama, "http://example.com").Error);
    }

    // ---- Offline ----

    [Fact]
    public void Offline_ExactMarker_IsValid()
    {
        var (error, warnings) = Check(AiProviderKind.Offline, "builtin://offline");
        Assert.Null(error);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("builtin://offline/")]
    [InlineData("BUILTIN://OFFLINE")]
    [InlineData(" builtin://offline")]
    [InlineData("http://localhost:11434")]
    [InlineData("builtin://other")]
    public void Offline_AnythingElse_IsInvalid(string endpoint)
    {
        Assert.Equal(AiEndpointValidator.OfflineEndpointMessage, Check(AiProviderKind.Offline, endpoint).Error);
    }

    [Fact]
    public void Offline_Blank_AsksForEndpoint()
    {
        Assert.Equal("Enter the endpoint URL.", Check(AiProviderKind.Offline, "  ").Error);
    }

    [Theory]
    [InlineData(AiProviderKind.LmStudio)]
    [InlineData(AiProviderKind.Offline)]
    public void NewKinds_DefaultConfig_Validates(AiProviderKind kind)
    {
        var validation = AiProviderDefaults.For(kind).Validate();
        Assert.True(validation.IsValid, validation.Error);
        Assert.Empty(validation.Warnings);
    }

    [Fact]
    public void Offline_ConfigWithWrongEndpoint_FailsValidate()
    {
        var validation = (AiProviderDefaults.For(AiProviderKind.Offline) with { Endpoint = "http://localhost" }).Validate();
        Assert.False(validation.IsValid);
        Assert.Equal(AiEndpointValidator.OfflineEndpointMessage, validation.Error);
    }

    // ---- Keyed providers unchanged ----

    [Theory]
    [InlineData(AiProviderKind.OpenAI, "http://example.com/v1")]
    [InlineData(AiProviderKind.Anthropic, "http://example.com")]
    [InlineData(AiProviderKind.Gemini, "http://example.com")]
    public void KeyedProviders_StillRequireHttps(AiProviderKind kind, string endpoint)
    {
        Assert.Equal("Use https for this provider (http is allowed only for localhost proxies).", Check(kind, endpoint).Error);
    }

    [Fact]
    public void KeyedProviders_CustomHost_StillWarnsAboutKey()
    {
        var (_, warnings) = Check(AiProviderKind.OpenAI, "https://proxy.example.com/v1");
        Assert.Contains("Your API key will be sent to proxy.example.com", warnings);
    }

    [Property(MaxTest = 300)]
    public bool Fuzz_NeverThrows(string? endpoint, int kindIndex)
    {
        var kinds = Enum.GetValues<AiProviderKind>();
        var kind = kinds[System.Math.Abs(kindIndex % kinds.Length)];
        Check(kind, endpoint);
        return true;
    }
}
