using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>AiProviderConfig defaults, Validate delegation and AiProviderDefaults clamps.</summary>
public sealed class AiProviderConfigTests
{
    [Theory]
    [InlineData(AiProviderKind.OpenAI, "https://api.openai.com/v1", "gpt-4.1-mini", 60)]
    [InlineData(AiProviderKind.Anthropic, "https://api.anthropic.com", "claude-sonnet-5-5", 60)]
    [InlineData(AiProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-flash", 60)]
    [InlineData(AiProviderKind.Ollama, "http://localhost:11434", "llama3.1", 120)]
    public void Default_MatchesSpecTable(AiProviderKind kind, string endpoint, string model, int timeout)
    {
        var config = AiProviderConfig.Default(kind);
        Assert.Equal(kind, config.Kind);
        Assert.Equal(endpoint, config.Endpoint);
        Assert.Equal(model, config.Model);
        Assert.Equal(timeout, config.TimeoutSeconds);
        Assert.Equal(4096, config.MaxOutputTokens);
        Assert.Equal(0.2, config.Temperature);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI)]
    [InlineData(AiProviderKind.Anthropic)]
    [InlineData(AiProviderKind.Gemini)]
    [InlineData(AiProviderKind.Ollama)]
    public void Default_IsValid_WithNoWarnings(AiProviderKind kind)
    {
        var validation = AiProviderConfig.Default(kind).Validate();
        Assert.True(validation.IsValid);
        Assert.Null(validation.Error);
        Assert.Empty(validation.Warnings);
    }

    [Fact]
    public void Validate_DelegatesToEndpointValidator()
    {
        var config = AiProviderConfig.Default(AiProviderKind.OpenAI) with { Endpoint = "http://api.example.com" };
        var direct = AiEndpointValidator.Validate(config);
        var viaRecord = config.Validate();
        Assert.False(viaRecord.IsValid);
        Assert.Equal(direct.Error, viaRecord.Error);
    }

    [Fact]
    public void Validate_BadModel_IsInvalid()
    {
        var config = AiProviderConfig.Default(AiProviderKind.Ollama) with { Model = "" };
        Assert.False(config.Validate().IsValid);
    }

    [Fact]
    public void Validate_OutOfRangeNumbers_AreNotErrors()
    {
        var config = AiProviderConfig.Default(AiProviderKind.OpenAI) with { TimeoutSeconds = 0, MaxOutputTokens = -5, Temperature = 9 };
        Assert.True(config.Validate().IsValid);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 5)]
    [InlineData(60, 60)]
    [InlineData(301, 300)]
    [InlineData(int.MaxValue, 300)]
    public void ClampTimeout(int input, int expected) => Assert.Equal(expected, AiProviderDefaults.ClampTimeout(input));

    [Theory]
    [InlineData(0, 256)]
    [InlineData(4096, 4096)]
    [InlineData(20000, 16384)]
    public void ClampMaxOutputTokens(int input, int expected) => Assert.Equal(expected, AiProviderDefaults.ClampMaxOutputTokens(input));

    [Theory]
    [InlineData(-0.5, 0.0)]
    [InlineData(0.7, 0.7)]
    [InlineData(1.5, 1.0)]
    [InlineData(double.NaN, 0.2)]
    public void ClampTemperature(double input, double expected) => Assert.Equal(expected, AiProviderDefaults.ClampTemperature(input));

    [Fact]
    public void RequiresApiKey_OnlyForCloudProviders()
    {
        Assert.True(AiProviderDefaults.RequiresApiKey(AiProviderKind.OpenAI));
        Assert.True(AiProviderDefaults.RequiresApiKey(AiProviderKind.Anthropic));
        Assert.True(AiProviderDefaults.RequiresApiKey(AiProviderKind.Gemini));
        Assert.False(AiProviderDefaults.RequiresApiKey(AiProviderKind.Ollama));
    }

    [Fact]
    public void SuggestedModels_IncludeDefault()
    {
        foreach (var kind in Enum.GetValues<AiProviderKind>())
        {
            Assert.Contains(AiProviderDefaults.GetModel(kind), AiProviderDefaults.GetSuggestedModels(kind));
        }
    }

    [Fact]
    public void Record_HasNoApiKeyMember()
    {
        Assert.DoesNotContain(typeof(AiProviderConfig).GetProperties(), p => p.Name.Contains("Key", StringComparison.OrdinalIgnoreCase) && p.Name != "Kind");
    }

    [Fact]
    public void Record_WithExpression_KeepsOtherValues()
    {
        var config = AiProviderConfig.Default(AiProviderKind.Anthropic) with { Temperature = 0.9 };
        Assert.Equal(AiProviderKind.Anthropic, config.Kind);
        Assert.Equal(0.9, config.Temperature);
        Assert.Equal(60, config.TimeoutSeconds);
    }
}
