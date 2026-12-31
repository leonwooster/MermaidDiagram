using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.AI;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.7 data contract (spec §4): old <c>settings.json</c> / <c>session.json</c> / <c>ai-config.json</c>
/// files keep loading, new settings are additive, and no secret ever reaches <c>settings.json</c>.
/// </summary>
public sealed class BackwardCompatibilityV170Tests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());

    public BackwardCompatibilityV170Tests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    // v1.6 settings.json as written by PortableKeyValueStore (numbers saved as ints come back as double)
    private const string V16Settings = """
        {
          "EditorFontSize": 15,
          "PreviewZoom": 1.25,
          "Theme": "Dark",
          "Workspace.SidebarView": "Files",
          "Workspace.LastFolder": "C:\\repos\\docs",
          "Canvas.DefaultShape": "rounded",
          "Canvas.EdgeStyle": "dotted",
          "Canvas.HintShown": true,
          "Generator.Mode": "ClassDiagram",
          "Generator.MaxDepth": 4,
          "Generator.RespectGitIgnore": false,
          "GitHistory.MaxCommits": 200,
          "GitHistory.DimUnchanged": true,
          "AutoExport.Format": "Svg",
          "AutoExport.OnSave": true,
          "Preview.ClickToInspect": true,
          "UnknownFutureKey": { "nested": [1, 2, 3] }
        }
        """;

    private string WriteSettingsFixture()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, V16Settings);
        return path;
    }

    [Fact]
    public void V16Settings_NewServicesReturnDefaults()
    {
        var store = new PortableKeyValueStore(WriteSettingsFixture());

        var ai = new AiCopilotSettingsService(store);
        Assert.Equal(AiProviderKind.Ollama, ai.LoadProvider());
        Assert.Equal(AiProviderDefaults.GetModel(AiProviderKind.OpenAI), ai.LoadModel(AiProviderKind.OpenAI));
        Assert.Equal(AiProviderDefaults.GetEndpoint(AiProviderKind.Ollama), ai.LoadEndpoint(AiProviderKind.Ollama));
        Assert.Equal(0.2, ai.LoadTemperature(), 3);
        Assert.Equal(4096, ai.LoadMaxOutputTokens());
        Assert.False(ai.LoadPanelOpen());

        var explorer = new WorkspaceExplorerSettingsService(store);
        Assert.True(explorer.LoadRespectGitIgnore());
        Assert.True(explorer.LoadShowDiagramCounts());
        Assert.True(explorer.LoadBrokenLinksExpanded());

        var studio = new StudioSettingsService(store);
        Assert.Equal(StudioSettingsService.TemplatesTab, studio.LoadLastTab());
        Assert.Null(studio.LoadLastKind());

        var prDiff = new PrDiffSettingsService(store);
        Assert.False(prDiff.LoadIncludeSvg());

        var canvas = new CanvasSettingsService(store);
        Assert.Equal("->>", canvas.LoadSeqArrow());
        Assert.Equal(ErCardinality.ExactlyOne, canvas.LoadErLeft());
        Assert.Equal(ErCardinality.ZeroOrMore, canvas.LoadErRight());
        Assert.True(canvas.LoadErIdentifying());
        Assert.Equal(ClassRelationType.Association, canvas.LoadClassRelation());
        Assert.Equal(CanvasNodeShape.Rounded, canvas.LoadDefaultShape());
        Assert.Equal(CanvasEdgeStyle.Dotted, canvas.LoadEdgeStyle());
    }

    [Fact]
    public void SavingV17Values_KeepsEveryOldKeyValue()
    {
        var path = WriteSettingsFixture();
        var before = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var store = new PortableKeyValueStore(path);

        new AiCopilotSettingsService(store).SaveProvider(AiProviderKind.Anthropic);
        new WorkspaceExplorerSettingsService(store).SaveRespectGitIgnore(false);
        new StudioSettingsService(store).SaveLastTab(StudioSettingsService.SnippetsTab);
        new PrDiffSettingsService(store).SaveIncludeSvg(true);
        new CanvasSettingsService(store).SaveClassRelation(ClassRelationType.Inheritance);

        var after = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (var (key, value) in before)
        {
            Assert.True(after.ContainsKey(key), $"lost key {key}");
            Assert.True(JsonNode.DeepEquals(value, after[key]), $"changed key {key}");
        }
        Assert.Equal("Anthropic", after[AiCopilotSettingsService.ProviderKey]!.GetValue<string>());
        Assert.Equal(AiProviderKind.Anthropic, new AiCopilotSettingsService(new PortableKeyValueStore(path)).LoadProvider());
    }

    [Fact]
    public void SettingsJson_NeverContainsSecret()
    {
        const string secret = "sk-test-0123456789abcdefABCDEF";
        var settingsPath = WriteSettingsFixture();
        var store = new PortableKeyValueStore(settingsPath);
        var ai = new AiCopilotSettingsService(store);
        ai.SaveProvider(AiProviderKind.OpenAI);
        ai.SaveModel(AiProviderKind.OpenAI, "gpt-4.1");
        ai.SaveEndpoint(AiProviderKind.OpenAI, "https://api.openai.com/v1");

        var secrets = new ProtectedFileAiSecretStore(Path.Combine(_folder, "ai-secrets.dat"), new FakeAiDataProtector());
        Assert.True(secrets.TrySetSecret(AiProviderKind.OpenAI, secret, out var error), error);

        var json = File.ReadAllText(settingsPath);
        Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Secret", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secret, File.ReadAllText(Path.Combine(_folder, "ai-secrets.dat")), StringComparison.Ordinal);
        Assert.Equal(secret, secrets.GetSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void LegacyAiConfig_MigratesKey_BlanksField_StillDeserializes_Idempotent()
    {
        const string key = "sk-legacy-0123456789abcdefXYZ";
        var configPath = Path.Combine(_folder, "ai-config.json");
        File.WriteAllText(configPath, $$"""
            {
              "ProviderType": "OpenAI",
              "ApiKey": "{{key}}",
              "BaseUrl": "http://localhost:11434",
              "ModelName": "gpt-4o-mini",
              "TimeoutSeconds": 30,
              "MaxTokens": 2048,
              "Temperature": 0.7,
              "CustomFutureField": "keep me"
            }
            """);
        var store = new ProtectedFileAiSecretStore(Path.Combine(_folder, "ai-secrets.dat"), new FakeAiDataProtector());

        var first = AiLegacyConfigMigrator.Migrate(_folder, store);

        Assert.True(first.KeyMigrated);
        Assert.Equal(key, store.GetSecret(AiProviderKind.OpenAI));
        var text = File.ReadAllText(configPath);
        Assert.DoesNotContain(key, text, StringComparison.Ordinal);
        Assert.Contains("keep me", text, StringComparison.Ordinal);
        var legacy = JsonSerializer.Deserialize<AiConfiguration>(text);
        Assert.NotNull(legacy);
        Assert.Equal(string.Empty, legacy!.ApiKey);
        Assert.Equal("gpt-4o-mini", legacy.ModelName);
        Assert.Equal("OpenAI", legacy.ProviderType);

        var second = AiLegacyConfigMigrator.Migrate(_folder, store);
        Assert.False(second.KeyMigrated);
        Assert.False(second.FileRewritten);
        Assert.Equal(text, File.ReadAllText(configPath));
        Assert.Equal(key, store.GetSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void V16Session_RoundTripsAsVersion1()
    {
        const string v16Session = """
            {
              "version": 1,
              "activeIndex": 0,
              "tabs": [
                { "filePath": "C:\\docs\\arch.md", "previewScrollX": 0, "previewScrollY": 120 },
                { "filePath": "C:\\docs\\flow.mmd" }
              ]
            }
            """;

        Assert.True(SessionService.TryParse(v16Session, out var state));
        Assert.Equal(1, state.Version);
        Assert.Equal(2, state.Tabs.Count);

        var json = SessionService.Serialize(state);
        Assert.Equal(1, JsonNode.Parse(json)!["version"]!.GetValue<int>());
        Assert.True(SessionService.TryParse(json, out var again));
        Assert.Equal(state.Tabs.Count, again.Tabs.Count);
        Assert.Equal(state.ActiveIndex, again.ActiveIndex);
    }

    [Fact]
    public void WorkspaceTreeNode_PositionalShape_UnchangedEquality()
    {
        var children = Array.Empty<WorkspaceTreeNode>();
        var a = new WorkspaceTreeNode("a.md", "/ws/a.md", "a.md", false, children);
        var b = new WorkspaceTreeNode("a.md", "/ws/a.md", "a.md", false, children);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(0, a.DiagramCount);
        Assert.Equal(0, a.BrokenLinkCount);
        Assert.NotEqual(a, a with { DiagramCount = 2 });
        Assert.Equal(a, (a with { DiagramCount = 2 }) with { DiagramCount = 0 });
    }
}
