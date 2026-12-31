using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class AiCopilotSettingsServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());

    public AiCopilotSettingsServiceTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Defaults_FromEmptyOrMissingStore()
    {
        foreach (var s in new[] { new AiCopilotSettingsService(new InMemoryKeyValueStore()), new AiCopilotSettingsService(null) })
        {
            Assert.Equal(AiProviderKind.Ollama, s.LoadProvider());
            Assert.Equal(AiProviderDefaults.OpenAiModel, s.LoadModel(AiProviderKind.OpenAI));
            Assert.Equal(AiProviderDefaults.AnthropicEndpoint, s.LoadEndpoint(AiProviderKind.Anthropic));
            Assert.Equal(60, s.LoadTimeoutSeconds(AiProviderKind.OpenAI));
            Assert.Equal(120, s.LoadTimeoutSeconds(AiProviderKind.Ollama));
            Assert.Equal(0.2, s.LoadTemperature());
            Assert.Equal(4096, s.LoadMaxOutputTokens());
            Assert.False(s.LoadPanelOpen());
            Assert.Equal(380, s.LoadPanelWidth());
            Assert.Equal(AiCopilotMode.Generate, s.LoadLastMode());
            Assert.True(s.LoadShowFixButton());
            Assert.Empty(s.LoadConsentedProviders());
        }
    }

    [Fact]
    public void KeyNames_MatchSpec()
    {
        Assert.Equal("AiCopilot.Provider", AiCopilotSettingsService.ProviderKey);
        Assert.Equal("AiCopilot.Model.Anthropic", AiCopilotSettingsService.GetModelKey(AiProviderKind.Anthropic));
        Assert.Equal("AiCopilot.Endpoint.Ollama", AiCopilotSettingsService.GetEndpointKey(AiProviderKind.Ollama));
        Assert.Equal("AiCopilot.TimeoutSeconds", AiCopilotSettingsService.TimeoutSecondsKey);
        Assert.Equal("AiCopilot.Temperature", AiCopilotSettingsService.TemperatureKey);
        Assert.Equal("AiCopilot.MaxOutputTokens", AiCopilotSettingsService.MaxOutputTokensKey);
        Assert.Equal("AiCopilot.PanelOpen", AiCopilotSettingsService.PanelOpenKey);
        Assert.Equal("AiCopilot.PanelWidth", AiCopilotSettingsService.PanelWidthKey);
        Assert.Equal("AiCopilot.LastMode", AiCopilotSettingsService.LastModeKey);
        Assert.Equal("AiCopilot.ShowFixButton", AiCopilotSettingsService.ShowFixButtonKey);
        Assert.Equal("AiCopilot.ConsentedProviders", AiCopilotSettingsService.ConsentedProvidersKey);
    }

    [Theory]
    [InlineData(AiProviderKind.OpenAI)]
    [InlineData(AiProviderKind.Anthropic)]
    [InlineData(AiProviderKind.Gemini)]
    [InlineData(AiProviderKind.Ollama)]
    public void Provider_RoundTripsAsName(AiProviderKind kind)
    {
        var store = new InMemoryKeyValueStore();
        var s = new AiCopilotSettingsService(store);
        s.SaveProvider(kind);
        Assert.True(store.TryGetValue(AiCopilotSettingsService.ProviderKey, out var raw));
        Assert.Equal(kind.ToString(), raw);
        Assert.Equal(kind, s.LoadProvider());
    }

    [Theory]
    [InlineData("Nope")]
    [InlineData("2")]
    [InlineData(3.0)]
    [InlineData(true)]
    [InlineData("")]
    public void Provider_WrongValues_ReadAsDefault(object value)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(AiCopilotSettingsService.ProviderKey, value);
        Assert.Equal(AiProviderKind.Ollama, new AiCopilotSettingsService(store).LoadProvider());
    }

    [Fact]
    public void ModelAndEndpoint_ArePerProvider_AndBlankRevertsToDefault()
    {
        var s = new AiCopilotSettingsService(new InMemoryKeyValueStore());
        s.SaveModel(AiProviderKind.OpenAI, "  gpt-4.1 ");
        s.SaveEndpoint(AiProviderKind.OpenAI, "http://localhost:1234/v1");
        Assert.Equal("gpt-4.1", s.LoadModel(AiProviderKind.OpenAI));
        Assert.Equal("http://localhost:1234/v1", s.LoadEndpoint(AiProviderKind.OpenAI));
        Assert.Equal(AiProviderDefaults.GeminiModel, s.LoadModel(AiProviderKind.Gemini));
        Assert.True(s.HasSavedModel(AiProviderKind.OpenAI));

        s.SaveModel(AiProviderKind.OpenAI, "   ");
        Assert.Equal(AiProviderDefaults.OpenAiModel, s.LoadModel(AiProviderKind.OpenAI));
        Assert.False(s.HasSavedModel(AiProviderKind.OpenAI));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 5)]
    [InlineData(90, 90)]
    [InlineData(301, 300)]
    [InlineData(-10, 5)]
    public void Timeout_IsClamped(int saved, int expected)
    {
        var s = new AiCopilotSettingsService(new InMemoryKeyValueStore());
        s.SaveTimeoutSeconds(saved);
        Assert.Equal(expected, s.LoadTimeoutSeconds(AiProviderKind.OpenAI));
        Assert.Equal(expected, s.LoadTimeoutSeconds(AiProviderKind.Ollama));
    }

    [Fact]
    public void Numbers_AreReadLeniently_IntsAsDouble_AndText()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(AiCopilotSettingsService.TimeoutSecondsKey, 45.0);
        store.Set(AiCopilotSettingsService.TemperatureKey, "0.7");
        store.Set(AiCopilotSettingsService.MaxOutputTokensKey, 8192.0);
        store.Set(AiCopilotSettingsService.PanelWidthKey, 500L);
        var s = new AiCopilotSettingsService(store);
        Assert.Equal(45, s.LoadTimeoutSeconds(AiProviderKind.Gemini));
        Assert.Equal(0.7, s.LoadTemperature());
        Assert.Equal(8192, s.LoadMaxOutputTokens());
        Assert.Equal(500, s.LoadPanelWidth());
    }

    [Fact]
    public void Numbers_WrongTypes_ReadAsDefaults()
    {
        var store = new InMemoryKeyValueStore();
        store.Set(AiCopilotSettingsService.TimeoutSecondsKey, "soon");
        store.Set(AiCopilotSettingsService.TemperatureKey, double.NaN);
        store.Set(AiCopilotSettingsService.MaxOutputTokensKey, true);
        store.Set(AiCopilotSettingsService.PanelWidthKey, "wide");
        var s = new AiCopilotSettingsService(store);
        Assert.Equal(120, s.LoadTimeoutSeconds(AiProviderKind.Ollama));
        Assert.Equal(0.2, s.LoadTemperature());
        Assert.Equal(4096, s.LoadMaxOutputTokens());
        Assert.Equal(380, s.LoadPanelWidth());
    }

    [Theory]
    [InlineData(-1.0, 0.0)]
    [InlineData(0.55, 0.55)]
    [InlineData(3.0, 1.0)]
    public void Temperature_IsClamped(double saved, double expected)
    {
        var s = new AiCopilotSettingsService(new InMemoryKeyValueStore());
        s.SaveTemperature(saved);
        Assert.Equal(expected, s.LoadTemperature(), 3);
    }

    [Theory]
    [InlineData(10, 256)]
    [InlineData(2048, 2048)]
    [InlineData(100000, 16384)]
    public void MaxOutputTokens_IsClamped(int saved, int expected)
    {
        var s = new AiCopilotSettingsService(new InMemoryKeyValueStore());
        s.SaveMaxOutputTokens(saved);
        Assert.Equal(expected, s.LoadMaxOutputTokens());
    }

    [Theory]
    [InlineData(100.0, 320.0)]
    [InlineData(400.0, 400.0)]
    [InlineData(2000.0, 640.0)]
    public void PanelWidth_IsClamped(double saved, double expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(AiCopilotSettingsService.PanelWidthKey, saved);
        var s = new AiCopilotSettingsService(store);
        Assert.Equal(expected, s.LoadPanelWidth());
        s.SavePanelWidth(saved);
        Assert.Equal(expected, s.LoadPanelWidth());
    }

    [Fact]
    public void PanelOpen_ShowFixButton_LastMode_RoundTrip_AndLenient()
    {
        var store = new InMemoryKeyValueStore();
        var s = new AiCopilotSettingsService(store);
        s.SavePanelOpen(true);
        s.SaveShowFixButton(false);
        s.SaveLastMode(AiCopilotMode.FixError);
        Assert.True(s.LoadPanelOpen());
        Assert.False(s.LoadShowFixButton());
        Assert.Equal(AiCopilotMode.FixError, s.LoadLastMode());
        Assert.Equal("FixError", store.TryGetValue(AiCopilotSettingsService.LastModeKey, out var raw) ? raw : null);

        store.Set(AiCopilotSettingsService.PanelOpenKey, 1.0);
        store.Set(AiCopilotSettingsService.ShowFixButtonKey, "false");
        store.Set(AiCopilotSettingsService.LastModeKey, "1");
        Assert.True(s.LoadPanelOpen());
        Assert.False(s.LoadShowFixButton());
        Assert.Equal(AiCopilotMode.Generate, s.LoadLastMode());
    }

    [Fact]
    public void Consent_AddRemove_IsCommaList_AndIgnoresUnknown()
    {
        var store = new InMemoryKeyValueStore();
        var s = new AiCopilotSettingsService(store);
        s.AddConsentedProvider(AiProviderKind.Gemini);
        s.AddConsentedProvider(AiProviderKind.OpenAI);
        s.AddConsentedProvider(AiProviderKind.OpenAI);
        Assert.Equal("OpenAI,Gemini", store.TryGetValue(AiCopilotSettingsService.ConsentedProvidersKey, out var raw) ? raw : null);
        Assert.True(s.IsProviderConsented(AiProviderKind.Gemini));
        Assert.False(s.IsProviderConsented(AiProviderKind.Anthropic));

        s.RemoveConsentedProvider(AiProviderKind.Gemini);
        Assert.Equal(new[] { AiProviderKind.OpenAI }, s.LoadConsentedProviders());

        store.Set(AiCopilotSettingsService.ConsentedProvidersKey, " anthropic , Bogus,,3, OpenAI,anthropic");
        Assert.Equal(new[] { AiProviderKind.Anthropic, AiProviderKind.OpenAI }, s.LoadConsentedProviders());
    }

    [Fact]
    public void LoadConfig_CombinesSavedValuesAndDefaults()
    {
        var s = new AiCopilotSettingsService(new InMemoryKeyValueStore());
        s.SaveModel(AiProviderKind.Anthropic, "claude-opus-5-5");
        s.SaveTemperature(0.4);
        s.SaveMaxOutputTokens(1024);
        var config = s.LoadConfig(AiProviderKind.Anthropic);
        Assert.Equal(AiProviderKind.Anthropic, config.Kind);
        Assert.Equal("claude-opus-5-5", config.Model);
        Assert.Equal(AiProviderDefaults.AnthropicEndpoint, config.Endpoint);
        Assert.Equal(60, config.TimeoutSeconds);
        Assert.Equal(0.4, config.Temperature);
        Assert.Equal(1024, config.MaxOutputTokens);
        Assert.True(config.Validate().IsValid);

        var ollama = s.LoadConfig(AiProviderKind.Ollama);
        Assert.Equal(120, ollama.TimeoutSeconds);
        Assert.Equal(AiProviderDefaults.OllamaModel, ollama.Model);
    }

    [Fact]
    public void UndefinedEnums_AreIgnoredOnSave()
    {
        var store = new InMemoryKeyValueStore();
        var s = new AiCopilotSettingsService(store);
        s.SaveProvider((AiProviderKind)42);
        s.SaveLastMode((AiCopilotMode)42);
        s.SaveModel((AiProviderKind)42, "x");
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Save_NeverWritesCredentialLikeKeyNames()
    {
        var store = new InMemoryKeyValueStore();
        var s = new AiCopilotSettingsService(store);
        foreach (var kind in Enum.GetValues<AiProviderKind>())
        {
            s.SaveProvider(kind);
            s.SaveModel(kind, "model-1");
            s.SaveEndpoint(kind, "https://example.com");
            s.AddConsentedProvider(kind);
        }
        s.SaveTimeoutSeconds(30);
        s.SaveTemperature(0.3);
        s.SaveMaxOutputTokens(2000);
        s.SavePanelOpen(true);
        s.SavePanelWidth(400);
        s.SaveLastMode(AiCopilotMode.Explain);
        s.SaveShowFixButton(false);

        var keys = typeof(AiCopilotSettingsService).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        foreach (var kind in Enum.GetValues<AiProviderKind>())
        {
            Assert.True(store.TryGetValue(AiCopilotSettingsService.GetModelKey(kind), out _));
        }
        foreach (var key in keys.Where(k => k.StartsWith("AiCopilot.", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("ApiKey", key, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Secret", key, StringComparison.OrdinalIgnoreCase);
            // "MaxOutputTokens" is the spec'd model output limit, not a credential
            Assert.DoesNotContain("Token", key.Replace("MaxOutputTokens", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void SettingsJson_AfterSavesAndTrySetSecret_HasNoSecretAndNoCredentialKeys()
    {
        var settingsPath = Path.Combine(_dir, "settings.json");
        var kv = new PortableKeyValueStore(settingsPath);
        var s = new AiCopilotSettingsService(kv);
        var secrets = new ProtectedFileAiSecretStore(Path.Combine(_dir, "ai-secrets.dat"), new FakeAiDataProtector());
        const string secret = "sk-test-SETTINGS-0123456789abcdef";

        s.SaveProvider(AiProviderKind.OpenAI);
        s.SaveModel(AiProviderKind.OpenAI, "gpt-4.1");
        Assert.True(secrets.TrySetSecret(AiProviderKind.OpenAI, secret, out _));
        s.AddConsentedProvider(AiProviderKind.OpenAI);
        s.SavePanelOpen(true);

        var json = File.ReadAllText(settingsPath);
        Assert.Contains("AiCopilot.Provider", json);
        Assert.DoesNotContain(secret, json);
        Assert.DoesNotContain("sk-test", json);
        Assert.DoesNotContain("ApiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Secret", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SourceFile_AvoidsCredentialWords()
    {
        var dir = Directory.GetCurrentDirectory();
        string? path = null;
        while (dir != null && path == null)
        {
            var candidate = Path.Combine(dir, "MermaidDiagramApp", "Services", "AiCopilotSettingsService.cs");
            if (File.Exists(candidate)) path = candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        Assert.NotNull(path);
        var source = File.ReadAllText(path!);
        Assert.DoesNotContain("ApiKey", source);
        Assert.DoesNotContain("Secret", source);
    }
}
