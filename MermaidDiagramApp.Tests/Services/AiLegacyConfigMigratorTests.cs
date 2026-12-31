using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.AI;

namespace MermaidDiagramApp.Tests.Services;

public sealed class AiLegacyConfigMigratorTests : IDisposable
{
    private const string Key = "sk-legacy-0123456789abcdefXYZ";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());
    private readonly string _secretsPath;

    public AiLegacyConfigMigratorTests()
    {
        Directory.CreateDirectory(_dir);
        _secretsPath = Path.Combine(_dir, "ai-secrets.dat");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string ConfigPath => Path.Combine(_dir, "ai-config.json");

    private ProtectedFileAiSecretStore NewStore() => new(_secretsPath, new FakeAiDataProtector());

    private void WriteLegacy(string provider, string apiKey, string model = "gpt-4o", string baseUrl = "http://localhost:11434", string extra = "")
    {
        var config = new AiConfiguration { ProviderType = provider, ApiKey = apiKey, ModelName = model, BaseUrl = baseUrl, TimeoutSeconds = 45, MaxTokens = 1000, Temperature = 0.5 };
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        if (extra.Length > 0) json = json.TrimEnd().TrimEnd('}') + "," + extra + "\n}";
        File.WriteAllText(ConfigPath, json);
    }

    [Fact]
    public void NoFile_IsNoOp()
    {
        var result = AiLegacyConfigMigrator.Migrate(_dir, NewStore());
        Assert.Equal(AiLegacyMigrationResult.None, result);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public void OpenAiKey_MovesToStore_AndFileIsBlanked()
    {
        WriteLegacy("OpenAI", Key);
        var store = NewStore();
        var result = AiLegacyConfigMigrator.Migrate(_dir, store);

        Assert.True(result.KeyMigrated);
        Assert.True(result.FileRewritten);
        Assert.Null(result.Warning);
        Assert.Equal(Key, store.GetSecret(AiProviderKind.OpenAI));
        Assert.Equal(Key, NewStore().GetSecret(AiProviderKind.OpenAI));

        var text = File.ReadAllText(ConfigPath);
        Assert.DoesNotContain(Key, text);
        Assert.Contains("\"ApiKey\": \"\"", text);
    }

    [Fact]
    public void RewrittenFile_StillDeserializesIntoLegacyShape_WithOtherFieldsKept()
    {
        WriteLegacy("OpenAI", Key, model: "gpt-4o-mini");
        AiLegacyConfigMigrator.Migrate(_dir, NewStore());

        var config = JsonSerializer.Deserialize<AiConfiguration>(File.ReadAllText(ConfigPath))!;
        Assert.Equal("", config.ApiKey);
        Assert.Equal("OpenAI", config.ProviderType);
        Assert.Equal("gpt-4o-mini", config.ModelName);
        Assert.Equal(45, config.TimeoutSeconds);
        Assert.Equal(1000, config.MaxTokens);
        Assert.Equal(0.5, config.Temperature);
    }

    [Fact]
    public void UnknownProperties_ArePreserved()
    {
        WriteLegacy("OpenAI", Key, extra: "\"FutureField\": {\"a\": [1, 2]}, \"Flag\": true");
        AiLegacyConfigMigrator.Migrate(_dir, NewStore());
        var root = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
        Assert.True(root["Flag"]!.GetValue<bool>());
        Assert.Equal(2, root["FutureField"]!["a"]!.AsArray().Count);
    }

    [Fact]
    public void RunningTwice_IsNoOp()
    {
        WriteLegacy("OpenAI", Key);
        var store = NewStore();
        AiLegacyConfigMigrator.Migrate(_dir, store);
        var afterFirst = File.ReadAllText(ConfigPath);
        var second = AiLegacyConfigMigrator.Migrate(_dir, store);

        Assert.False(second.KeyMigrated);
        Assert.False(second.FileRewritten);
        Assert.Null(second.Warning);
        Assert.Equal(afterFirst, File.ReadAllText(ConfigPath));
        Assert.Equal(Key, store.GetSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void Azure_MapsToOpenAI()
    {
        WriteLegacy("Azure", Key);
        var store = NewStore();
        Assert.True(AiLegacyConfigMigrator.Migrate(_dir, store).KeyMigrated);
        Assert.True(store.HasSecret(AiProviderKind.OpenAI));
    }

    [Theory]
    [InlineData("OpenAI", AiProviderKind.OpenAI)]
    [InlineData("openai", AiProviderKind.OpenAI)]
    [InlineData("Azure", AiProviderKind.OpenAI)]
    [InlineData("Ollama", AiProviderKind.Ollama)]
    [InlineData("Mistral", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void MapProvider(string? provider, AiProviderKind? expected)
    {
        Assert.Equal(expected, AiLegacyConfigMigrator.MapProvider(provider));
    }

    [Fact]
    public void ExistingStoreKey_IsNotOverwritten_ButFileIsStillBlanked()
    {
        var store = NewStore();
        store.TrySetSecret(AiProviderKind.OpenAI, "sk-new-v17-key-000000000", out _);
        WriteLegacy("OpenAI", Key);

        var result = AiLegacyConfigMigrator.Migrate(_dir, store);
        Assert.False(result.KeyMigrated);
        Assert.True(result.FileRewritten);
        Assert.Equal("sk-new-v17-key-000000000", store.GetSecret(AiProviderKind.OpenAI));
        Assert.DoesNotContain(Key, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void UnsupportedProvider_KeyIsSkipped_FileBlanked()
    {
        WriteLegacy("Mistral", Key);
        var store = NewStore();
        var result = AiLegacyConfigMigrator.Migrate(_dir, store);
        Assert.False(result.KeyMigrated);
        Assert.True(result.FileRewritten);
        Assert.Equal(AiLegacyConfigMigrator.UnsupportedProviderWarning, result.Warning);
        Assert.All(Enum.GetValues<AiProviderKind>(), k => Assert.False(store.HasSecret(k)));
        Assert.DoesNotContain(Key, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void EmptyKey_DoesNotRewriteFile()
    {
        WriteLegacy("Ollama", "");
        var before = File.ReadAllText(ConfigPath);
        var result = AiLegacyConfigMigrator.Migrate(_dir, NewStore());
        Assert.False(result.FileRewritten);
        Assert.Equal(before, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void InvalidKeyFormat_IsRemoved_WithWarningThatDoesNotEchoIt()
    {
        WriteLegacy("OpenAI", "not a key with spaces");
        var store = NewStore();
        var result = AiLegacyConfigMigrator.Migrate(_dir, store);
        Assert.False(result.KeyMigrated);
        Assert.True(result.FileRewritten);
        Assert.Equal(AiLegacyConfigMigrator.InvalidKeyWarning, result.Warning);
        Assert.DoesNotContain("not a key", result.Warning);
        Assert.False(store.HasSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void NonPersistentStore_KeepsLegacyFile_ButKeyUsableThisSession()
    {
        WriteLegacy("OpenAI", Key);
        var store = new InMemoryAiSecretStore();
        var result = AiLegacyConfigMigrator.Migrate(_dir, store);
        Assert.False(result.FileRewritten);
        Assert.Equal(AiLegacyConfigMigrator.NotPersistentWarning, result.Warning);
        Assert.Contains(Key, File.ReadAllText(ConfigPath));
        Assert.Equal(Key, store.GetSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void StoreSaveFailure_LeavesFileUnchanged()
    {
        WriteLegacy("OpenAI", Key);
        var before = File.ReadAllText(ConfigPath);
        var protector = new FakeAiDataProtector();
        var store = new ProtectedFileAiSecretStore(_secretsPath, protector);
        protector.FailProtect = true;

        var result = AiLegacyConfigMigrator.Migrate(_dir, store);
        Assert.False(result.KeyMigrated);
        Assert.False(result.FileRewritten);
        Assert.Equal(AiLegacyConfigMigrator.SaveFailedWarning, result.Warning);
        Assert.Equal(before, File.ReadAllText(ConfigPath));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[\"array\"]")]
    [InlineData("")]
    public void CorruptFile_NeverThrows_AndIsLeftAlone(string content)
    {
        File.WriteAllText(ConfigPath, content);
        var result = AiLegacyConfigMigrator.Migrate(_dir, NewStore());
        Assert.False(result.FileRewritten);
        Assert.Equal(AiLegacyConfigMigrator.UnreadableFileWarning, result.Warning);
        Assert.Equal(content, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void AtomicRewrite_LeavesNoTmp()
    {
        WriteLegacy("OpenAI", Key);
        AiLegacyConfigMigrator.Migrate(_dir, NewStore());
        Assert.False(File.Exists(ConfigPath + ".tmp"));
    }

    [Fact]
    public void MissingProviderType_DefaultsToOpenAI_LikeLegacyLoader()
    {
        File.WriteAllText(ConfigPath, "{\"ApiKey\":\"" + Key + "\",\"ModelName\":\"gpt-4o\"}");
        var store = NewStore();
        Assert.True(AiLegacyConfigMigrator.Migrate(_dir, store).KeyMigrated);
        Assert.True(store.HasSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void BadArguments_NeverThrow()
    {
        Assert.Equal(AiLegacyMigrationResult.None, AiLegacyConfigMigrator.Migrate("", NewStore()));
        Assert.Equal(AiLegacyMigrationResult.None, AiLegacyConfigMigrator.Migrate(_dir, null!));
        Assert.Equal(AiLegacyMigrationResult.None, AiLegacyConfigMigrator.Migrate(Path.Combine(_dir, "missing"), NewStore()));
    }

    [Fact]
    public void Settings_ModelCopiedOnlyWhenUnset()
    {
        WriteLegacy("OpenAI", Key, model: "gpt-4o");
        var kv = new InMemoryKeyValueStore();
        var settings = new AiCopilotSettingsService(kv);
        var result = AiLegacyConfigMigrator.Migrate(_dir, NewStore(), settings);
        Assert.True(result.SettingsCopied);
        Assert.Equal("gpt-4o", settings.LoadModel(AiProviderKind.OpenAI));

        settings.SaveModel(AiProviderKind.OpenAI, "gpt-4.1");
        WriteLegacy("OpenAI", "", model: "gpt-3.5-turbo");
        AiLegacyConfigMigrator.Migrate(_dir, NewStore(), settings);
        Assert.Equal("gpt-4.1", settings.LoadModel(AiProviderKind.OpenAI));
    }

    [Fact]
    public void Settings_OllamaBaseUrlAndModelCopied()
    {
        WriteLegacy("Ollama", "", model: "llama3:8b", baseUrl: "http://127.0.0.1:11500/");
        var settings = new AiCopilotSettingsService(new InMemoryKeyValueStore());
        var result = AiLegacyConfigMigrator.Migrate(_dir, NewStore(), settings);
        Assert.True(result.SettingsCopied);
        Assert.Equal("llama3:8b", settings.LoadModel(AiProviderKind.Ollama));
        Assert.Equal("http://127.0.0.1:11500", settings.LoadEndpoint(AiProviderKind.Ollama));
    }

    [Fact]
    public void Settings_InvalidBaseUrl_IsNotCopied()
    {
        WriteLegacy("Ollama", "", model: "llama3", baseUrl: "http://example.com:11434");
        var settings = new AiCopilotSettingsService(new InMemoryKeyValueStore());
        AiLegacyConfigMigrator.Migrate(_dir, NewStore(), settings);
        Assert.False(settings.HasSavedEndpoint(AiProviderKind.Ollama));
        Assert.Equal(AiProviderDefaults.OllamaEndpoint, settings.LoadEndpoint(AiProviderKind.Ollama));
    }
}
