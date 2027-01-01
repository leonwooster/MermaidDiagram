using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiProviderUiTests
{
    // ---- Tags ----

    [Theory]
    [InlineData("OpenAI", AiProviderKind.OpenAI)]
    [InlineData("Anthropic", AiProviderKind.Anthropic)]
    [InlineData("Gemini", AiProviderKind.Gemini)]
    [InlineData("Ollama", AiProviderKind.Ollama)]
    [InlineData("LmStudio", AiProviderKind.LmStudio)]
    [InlineData("Offline", AiProviderKind.Offline)]
    [InlineData(" lmstudio ", AiProviderKind.LmStudio)]
    [InlineData("OFFLINE", AiProviderKind.Offline)]
    public void FromTag_MapsEnumNames(string tag, AiProviderKind expected)
    {
        Assert.Equal(expected, AiProviderUi.FromTag(tag));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("4")]
    [InlineData("-1")]
    [InlineData("LM Studio")]
    [InlineData("Copilot")]
    public void FromTag_RejectsUnknownOrNumeric(string? tag)
    {
        Assert.Null(AiProviderUi.FromTag(tag));
    }

    [Fact]
    public void ToTag_RoundTrips_EveryKind()
    {
        foreach (var kind in Enum.GetValues<AiProviderKind>())
        {
            Assert.Equal(kind, AiProviderUi.FromTag(AiProviderUi.ToTag(kind)));
        }
        Assert.Equal(string.Empty, AiProviderUi.ToTag((AiProviderKind)99));
    }

    [Fact]
    public void PickerOrder_IsEnumOrder_AndIndexOfMatches()
    {
        Assert.Equal(Enum.GetValues<AiProviderKind>(), AiProviderUi.PickerOrder);
        Assert.Equal(4, AiProviderUi.IndexOf(AiProviderKind.LmStudio));
        Assert.Equal(5, AiProviderUi.IndexOf(AiProviderKind.Offline));
        Assert.Equal(-1, AiProviderUi.IndexOf((AiProviderKind)42));
    }

    [Fact]
    public void EnumOrdinals_AreAppendOnly()
    {
        Assert.Equal(0, (int)AiProviderKind.OpenAI);
        Assert.Equal(3, (int)AiProviderKind.Ollama);
        Assert.Equal(4, (int)AiProviderKind.LmStudio);
        Assert.Equal(5, (int)AiProviderKind.Offline);
        Assert.Equal(new[] { "Free", "CleanLayout", "LeftToRight", "GroupSubgraphs", "ReadableIds" }, Enum.GetNames<AiRefactorPreset>());
    }

    // ---- Display helpers ----

    [Theory]
    [InlineData(AiProviderKind.LmStudio, "LM Studio (local)")]
    [InlineData(AiProviderKind.Offline, "Offline (built-in rules)")]
    [InlineData(AiProviderKind.Ollama, "Ollama (local)")]
    [InlineData(AiProviderKind.OpenAI, "OpenAI")]
    public void DisplayName_PerKind(AiProviderKind kind, string expected)
    {
        Assert.Equal(expected, AiProviderUi.DisplayName(kind));
    }

    [Fact]
    public void ProviderNotes_AndVisibility()
    {
        Assert.Equal("Start the LM Studio local server (Developer tab)", AiProviderUi.ProviderNote(AiProviderKind.LmStudio));
        Assert.Equal("Offline mode uses built-in rules; no data leaves this PC.", AiProviderUi.ProviderNote(AiProviderKind.Offline));
        Assert.Equal(string.Empty, AiProviderUi.ProviderNote(AiProviderKind.OpenAI));
        Assert.False(AiProviderUi.ShowsApiKey(AiProviderKind.LmStudio));
        Assert.False(AiProviderUi.ShowsApiKey(AiProviderKind.Offline));
        Assert.True(AiProviderUi.ShowsApiKey(AiProviderKind.Gemini));
        Assert.False(AiProviderUi.ShowsEndpoint(AiProviderKind.Offline));
        Assert.True(AiProviderUi.ShowsEndpoint(AiProviderKind.LmStudio));
    }

    [Theory]
    [InlineData(AiProviderKind.Offline, "builtin://offline", true)]
    [InlineData(AiProviderKind.Offline, null, true)]
    [InlineData(AiProviderKind.LmStudio, "http://localhost:1234/v1", true)]
    [InlineData(AiProviderKind.LmStudio, "http://192.168.1.2:1234/v1", false)]
    [InlineData(AiProviderKind.Ollama, "http://127.0.0.1:11434", true)]
    [InlineData(AiProviderKind.Ollama, "https://ollama.example.com", false)]
    [InlineData(AiProviderKind.OpenAI, "http://localhost:8080/v1", false)]
    [InlineData(AiProviderKind.LmStudio, "not a url", false)]
    public void ConsentExempt_OfflineAndLoopbackLocalOnly(AiProviderKind kind, string? endpoint, bool expected)
    {
        Assert.Equal(expected, AiProviderUi.IsConsentExempt(kind, endpoint));
    }

    [Theory]
    [InlineData(1240, 3200, "1,240 chars · 3.2 s")]
    [InlineData(1, 0, "1 char · 0.0 s")]
    [InlineData(0, 50, "0 chars · 0.1 s")]
    [InlineData(-5, -100, "0 chars · 0.0 s")]
    public void FormatUsage_IsInvariant(int chars, int ms, string expected)
    {
        Assert.Equal(expected, AiProviderUi.FormatUsage(chars, TimeSpan.FromMilliseconds(ms)));
    }

    [Fact]
    public void PreviewTail_KeepsLastCharacters_WithoutSplittingSurrogates()
    {
        Assert.Equal("cde", AiProviderUi.PreviewTail("abcde", 3));
        Assert.Equal("ab", AiProviderUi.PreviewTail("ab", 3));
        Assert.Equal(string.Empty, AiProviderUi.PreviewTail(null));
        var text = "x👋yz";
        Assert.Equal("yz", AiProviderUi.PreviewTail(text, 3));
        Assert.Equal(4000, AiProviderUi.PreviewTail(new string('a', 5000)).Length);
    }

    [Theory]
    [InlineData("CleanLayout", AiRefactorPreset.CleanLayout)]
    [InlineData("readableids", AiRefactorPreset.ReadableIds)]
    [InlineData("Free", AiRefactorPreset.Free)]
    public void PresetFromTag_Maps(string tag, AiRefactorPreset expected)
    {
        Assert.Equal(expected, AiProviderUi.PresetFromTag(tag));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2")]
    [InlineData("Tidy")]
    public void PresetFromTag_RejectsUnknown(string? tag)
    {
        Assert.Null(AiProviderUi.PresetFromTag(tag));
    }

    [Fact]
    public void PresetDisplayNames_AreDistinct()
    {
        var names = Enum.GetValues<AiRefactorPreset>().Select(AiProviderUi.PresetDisplayName).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal("Clean up layout", AiProviderUi.PresetDisplayName(AiRefactorPreset.CleanLayout));
    }

    // ---- Defaults for the new kinds ----

    [Fact]
    public void Defaults_LmStudio()
    {
        var config = AiProviderDefaults.For(AiProviderKind.LmStudio);
        Assert.Equal("http://localhost:1234/v1", config.Endpoint);
        Assert.Equal("local-model", config.Model);
        Assert.Equal(AiProviderDefaults.OllamaTimeoutSeconds, config.TimeoutSeconds);
        Assert.Contains(config.Model, AiProviderDefaults.GetSuggestedModels(AiProviderKind.LmStudio));
    }

    [Fact]
    public void Defaults_Offline()
    {
        var config = AiProviderDefaults.For(AiProviderKind.Offline);
        Assert.Equal("builtin://offline", config.Endpoint);
        Assert.Equal("rules-v1", config.Model);
        Assert.Equal(AiProviderDefaults.DefaultTimeoutSeconds, config.TimeoutSeconds);
        Assert.Contains(config.Model, AiProviderDefaults.GetSuggestedModels(AiProviderKind.Offline));
    }

    [Fact]
    public void RequiresApiKey_AndIsLocal()
    {
        Assert.Equal(new[] { AiProviderKind.OpenAI, AiProviderKind.Anthropic, AiProviderKind.Gemini },
            Enum.GetValues<AiProviderKind>().Where(AiProviderDefaults.RequiresApiKey));
        Assert.Equal(new[] { AiProviderKind.Ollama, AiProviderKind.LmStudio, AiProviderKind.Offline },
            Enum.GetValues<AiProviderKind>().Where(AiProviderDefaults.IsLocal));
    }

    // ---- Settings (§9.1 keys) ----

    [Fact]
    public void Settings_NewKeys_RoundTrip_WithDefaults()
    {
        var store = new InMemoryKeyValueStore();
        var s = new AiCopilotSettingsService(store);
        Assert.True(s.LoadStreamResponses());
        Assert.Equal("unified", s.LoadDiffView());
        Assert.Equal(AiRefactorPreset.Free, s.LoadRefactorPreset());

        s.SaveStreamResponses(false);
        s.SaveDiffView("sideBySide");
        s.SaveRefactorPreset(AiRefactorPreset.GroupSubgraphs);
        Assert.False(s.LoadStreamResponses());
        Assert.Equal("sideBySide", s.LoadDiffView());
        Assert.Equal(AiRefactorPreset.GroupSubgraphs, s.LoadRefactorPreset());
        Assert.True(store.TryGetValue("AiCopilot.StreamResponses", out _));
        Assert.True(store.TryGetValue("AiCopilot.DiffView", out _));
        Assert.True(store.TryGetValue("AiCopilot.RefactorPreset", out _));
    }

    [Theory]
    [InlineData("side-by-side", "sideBySide")]
    [InlineData("SIDEBYSIDE", "sideBySide")]
    [InlineData("grid", "unified")]
    [InlineData(null, "unified")]
    public void Settings_DiffView_IsNormalized(string? value, string expected)
    {
        Assert.Equal(expected, AiCopilotSettingsService.NormalizeDiffView(value));
    }

    [Fact]
    public void Settings_BadValues_FallBack_AndUndefinedPresetIsNotSaved()
    {
        var store = new InMemoryKeyValueStore();
        store.Set("AiCopilot.StreamResponses", "maybe");
        store.Set("AiCopilot.RefactorPreset", "42");
        var s = new AiCopilotSettingsService(store);
        Assert.True(s.LoadStreamResponses());
        Assert.Equal(AiRefactorPreset.Free, s.LoadRefactorPreset());
        s.SaveRefactorPreset((AiRefactorPreset)42);
        Assert.Equal("42", store.TryGetValue("AiCopilot.RefactorPreset", out var v) ? v : null);
    }

    [Fact]
    public void Settings_LmStudio_UsesPerKindModelAndEndpointKeys_AndLocalTimeout()
    {
        var store = new InMemoryKeyValueStore();
        var s = new AiCopilotSettingsService(store);
        Assert.Equal("AiCopilot.Model.LmStudio", AiCopilotSettingsService.GetModelKey(AiProviderKind.LmStudio));
        Assert.Equal("AiCopilot.Endpoint.LmStudio", AiCopilotSettingsService.GetEndpointKey(AiProviderKind.LmStudio));
        s.SaveModel(AiProviderKind.LmStudio, "qwen2.5-7b");
        var config = s.LoadConfig(AiProviderKind.LmStudio);
        Assert.Equal("qwen2.5-7b", config.Model);
        Assert.Equal("http://localhost:1234/v1", config.Endpoint);
        Assert.Equal(AiProviderDefaults.OllamaTimeoutSeconds, config.TimeoutSeconds);
        s.SaveProvider(AiProviderKind.Offline);
        Assert.Equal(AiProviderKind.Offline, s.LoadProvider());
    }

    [Fact]
    public void Settings_NewKeyNames_HaveNoCredentialWords()
    {
        foreach (var key in new[] { AiCopilotSettingsService.StreamResponsesKey, AiCopilotSettingsService.DiffViewKey, AiCopilotSettingsService.RefactorPresetKey })
        {
            Assert.StartsWith("AiCopilot.", key);
            Assert.DoesNotContain("ApiKey", key, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Secret", key, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Token", key, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_FromTag_NeverThrows(string? tag)
    {
        var kind = AiProviderUi.FromTag(tag);
        AiProviderUi.PresetFromTag(tag);
        return kind == null || Enum.IsDefined(kind.Value);
    }
}
