using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.8 data contract (spec §4): v1.7 <c>settings.json</c> / <c>session.json</c> /
/// <c>recent-files.json</c> / <c>window-state.json</c> keep loading, new settings are additive,
/// no secret reaches <c>settings.json</c> or <c>publish-targets.json</c>, and old diagrams are read
/// without being rewritten.
/// </summary>
public sealed class BackwardCompatibilityV180Tests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mdd-v180-" + Guid.NewGuid());

    public BackwardCompatibilityV180Tests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    // v1.7 settings.json as written by PortableKeyValueStore (ints come back as double)
    private const string V17Settings = """
        {
          "EditorFontSize": 15,
          "PreviewZoom": 1.25,
          "Theme": "Dark",
          "Workspace.SidebarView": "Files",
          "Workspace.LastFolder": "C:\\repos\\docs",
          "Canvas.DefaultShape": "rounded",
          "Canvas.EdgeStyle": "dotted",
          "Generator.MaxDepth": 4,
          "GitHistory.MaxCommits": 200,
          "AutoExport.OnSave": true,
          "Preview.ClickToInspect": true,
          "Ai.Provider": "OpenAI",
          "Ai.Temperature": 0.2,
          "Ai.PanelOpen": false,
          "Explorer.RespectGitIgnore": true,
          "Studio.LastTab": "Templates",
          "PrDiff.IncludeSvg": false,
          "Canvas.SeqArrow": "->>",
          "UnknownFutureKey": { "nested": [1, 2, 3] }
        }
        """;

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    #region settings.json

    [Fact]
    public void V17Settings_NewServicesReturnDefaults()
    {
        var store = new PortableKeyValueStore(WriteFile("settings.json", V17Settings));

        var drill = new SubDiagramSettingsService(store);
        Assert.True(drill.LoadShowBadges());
        Assert.True(drill.LoadAnimate());
        Assert.True(drill.LoadOpenAfterCreate());
        Assert.Equal(SubDiagramFolderMode.ParentStemSubfolder, drill.LoadDefaultFolderMode());
        Assert.Equal(SubDiagramTemplate.Flowchart, drill.LoadDefaultTemplate());

        var style = new StyleInspectorSettingsService(store);
        Assert.Equal(320, style.LoadWidth());
        Assert.Equal(StyleInspectorSettingsService.StyleTab, style.LoadLastTab());
        Assert.False(style.LoadIsOpen());
        Assert.Empty(style.LoadRecentColors());
        Assert.True(string.IsNullOrEmpty(style.LoadLastPreset()));

        var icons = new IconPackSettingsService(store);
        Assert.Empty(icons.LoadFolders());
        Assert.Equal(IconPackSettingsService.DefaultFilter, icons.LoadLastFilter());
        Assert.Equal(IconInsertMode.NodeWithIcon, icons.LoadLastInsertMode());

        var coEdit = new CoEditSettingsService(store);
        Assert.Equal(47810, coEdit.LoadPort());
        Assert.Equal(CoEditSettingsService.BindLoopback, coEdit.LoadBind());
        Assert.Equal(CoEditRole.Editor, coEdit.LoadDefaultRole());
        Assert.Equal(string.Empty, coEdit.LoadLastJoinAddress());
        Assert.Equal("system", coEdit.LoadSnapshotDefaultTheme());
        Assert.True(coEdit.LoadSnapshotIncludeSource());
    }

    [Fact]
    public void SavingV18Values_KeepsEveryOldKeyValue()
    {
        var path = WriteFile("settings.json", V17Settings);
        var before = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var store = new PortableKeyValueStore(path);

        new SubDiagramSettingsService(store).SaveDefaultTemplate(SubDiagramTemplate.Sequence);
        new StyleInspectorSettingsService(store).SaveWidth(400);
        new StyleInspectorSettingsService(store).SaveLastPreset("balanced");
        new IconPackSettingsService(store).SaveLastInsertMode(IconInsertMode.IconOnNode);

        var after = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (var (key, value) in before)
        {
            Assert.True(after.ContainsKey(key), $"lost key {key}");
            Assert.True(JsonNode.DeepEquals(value, after[key]), $"changed key {key}");
        }

        var reloaded = new PortableKeyValueStore(path);
        Assert.Equal(SubDiagramTemplate.Sequence, new SubDiagramSettingsService(reloaded).LoadDefaultTemplate());
        Assert.Equal(400, new StyleInspectorSettingsService(reloaded).LoadWidth());
        Assert.Equal(IconInsertMode.IconOnNode, new IconPackSettingsService(reloaded).LoadLastInsertMode());
    }

    [Fact]
    public void WrongTypedV18Keys_FallBackToDefaults()
    {
        var store = new PortableKeyValueStore(WriteFile("settings.json", """
            { "Drill.ShowBadges": "maybe", "ToolDrawer.Width": "wide", "IconPacks.Folders": "not json [",
              "Drill.DefaultTemplate": 42, "IconPacks.LastInsertMode": "Teleport" }
            """));

        Assert.True(new SubDiagramSettingsService(store).LoadShowBadges());
        Assert.Equal(SubDiagramTemplate.Flowchart, new SubDiagramSettingsService(store).LoadDefaultTemplate());
        Assert.Equal(320, new StyleInspectorSettingsService(store).LoadWidth());
        Assert.Empty(new IconPackSettingsService(store).LoadFolders());
        Assert.Equal(IconInsertMode.NodeWithIcon, new IconPackSettingsService(store).LoadLastInsertMode());
    }

    #endregion

    #region publish-targets.json / publish-secrets.dat

    private const string Token = "ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8";

    private static PublishTargetProfile GitHubProfile() =>
        new("p-abc123", "Team PRs", PublishProviderKind.GitHubPullRequest)
        {
            BaseUrl = "https://api.github.com",
            Repository = "acme/api",
            PullRequestNumber = 42,
        };

    [Fact]
    public void PublishProfileAndToken_NeverReachSettingsOrTargetsJson()
    {
        var settingsPath = WriteFile("settings.json", V17Settings);
        var store = new PortableKeyValueStore(settingsPath);
        new PublishSettingsService(store).SaveLastProfileId("p-abc123");
        new PublishSettingsService(store).SaveTimeoutSeconds(45);

        var targetsPath = Path.Combine(_folder, PublishMetadataService.DefaultFileName);
        var metadata = new PublishMetadataService(targetsPath);
        Assert.True(metadata.SaveProfile(GitHubProfile(), out var error), error);

        var secrets = new ProtectedFilePublishSecretStore(Path.Combine(_folder, "publish-secrets.dat"), new FakeAiDataProtector());
        Assert.True(secrets.TrySetSecret("p-abc123", Token, out var secretError), secretError);

        var secretLikeKey = new System.Text.RegularExpressions.Regex("(?i)\\\"[^\\\"]*(token|secret|password|authorization)[^\\\"]*\\\"\\s*:");
        foreach (var path in new[] { settingsPath, targetsPath })
        {
            var json = File.ReadAllText(path);
            Assert.DoesNotContain(Token, json, StringComparison.Ordinal);
            Assert.False(secretLikeKey.IsMatch(json), $"secret-like key in {Path.GetFileName(path)}");
        }
        Assert.DoesNotContain(Token, File.ReadAllText(Path.Combine(_folder, "publish-secrets.dat")), StringComparison.Ordinal);
        Assert.Equal(Token, secrets.GetSecret("p-abc123"));
    }

    [Fact]
    public void PublishTargets_NewerSchema_LoadsReadOnly_AndIsNotRewritten()
    {
        const string newer = """
            { "schemaVersion": 2, "profiles": [ { "id": "p-abc123", "name": "Future", "provider": "Notion", "pageId": "0123456789abcdef0123456789abcdef" } ], "files": [] }
            """;
        var path = WriteFile(PublishMetadataService.DefaultFileName, newer);
        var metadata = new PublishMetadataService(path);

        metadata.Load();

        Assert.True(metadata.IsReadOnly);
        Assert.False(metadata.SaveProfile(GitHubProfile() with { Id = "p-def456" }, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Equal(newer, File.ReadAllText(path));
    }

    [Fact]
    public void PublishTargets_Malformed_RenamedAndEmpty_NoThrow()
    {
        var path = WriteFile(PublishMetadataService.DefaultFileName, "{ this is not json");
        var metadata = new PublishMetadataService(path);

        metadata.Load();

        Assert.Empty(metadata.Profiles);
        Assert.False(string.IsNullOrEmpty(metadata.LastLoadWarning));
        Assert.Contains(Directory.GetFiles(_folder), f => Path.GetFileName(f).StartsWith(PublishMetadataService.DefaultFileName + PublishMetadataService.BadSuffixPrefix, StringComparison.Ordinal));
    }

    #endregion

    #region session.json, recent files, window state

    [Fact]
    public void V17Session_RoundTripsAsVersion1_SixProperties()
    {
        const string v17Session = """
            {
              "version": 1,
              "activeIndex": 1,
              "tabs": [
                { "filePath": "C:\\docs\\arch.md", "previewScrollX": 0, "previewScrollY": 120 },
                { "filePath": "C:\\docs\\flow.mmd" }
              ]
            }
            """;

        Assert.True(SessionService.TryParse(v17Session, out var state));
        Assert.Equal(1, state.Version);
        var json = SessionService.Serialize(state);
        Assert.Equal(1, JsonNode.Parse(json)!["version"]!.GetValue<int>());
        Assert.True(SessionService.TryParse(json, out var again));
        Assert.Equal(2, again.Tabs.Count);
        Assert.Equal(1, again.ActiveIndex);

        Assert.Equal(6, typeof(SessionState).GetProperties(BindingFlags.Public | BindingFlags.Instance).Length);
    }

    [Fact]
    public void V17RecentFiles_Load()
    {
        var service = new RecentFilesService(WriteFile("recent-files.json", """
            [ { "FilePath": "C:\\docs\\a.md", "FileName": "a.md", "LastOpened": "2026-12-01T10:00:00", "Pinned": true } ]
            """));
        Assert.Equal(@"C:\docs\a.md", Assert.Single(service.RecentFiles).FilePath);
    }

    [Fact]
    public void V17WindowState_Loads()
    {
        var state = JsonSerializer.Deserialize<WindowState>("""
            { "X": 10, "Y": 20, "Width": 1400, "Height": 900, "IsMaximized": false, "AiCopilotWidth": 380 }
            """);
        Assert.Equal((10, 20, 1400, 900), (state!.X, state.Y, state.Width, state.Height));
    }

    #endregion

    #region TabState and diagrams

    [Fact]
    public void TabState_NewProperties_DefaultOff_AndAreNotSerialized()
    {
        var tab = new TabState { FilePath = Path.Combine(_folder, "a.mmd"), EditorContent = "flowchart TD\n  A-->B" };
        Assert.Null(tab.DrillTrail);
        Assert.False(tab.OpenedByDrill);
        Assert.False(tab.IsTransient);

        tab.OpenedByDrill = true;
        tab.IsTransient = true;
        tab.DrillTrail = new SubDiagramNavigationStack();

        var json = SessionService.Serialize(SessionService.Capture(new[] { tab }, tab.Id));
        Assert.DoesNotContain("drill", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("transient", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, JsonNode.Parse(json)!["version"]!.GetValue<int>());
    }

    [Fact]
    public void V17ClickHrefDiagram_ParsesAsSubDiagramLink_WithoutRewrite()
    {
        const string source = "flowchart LR\n  A[Web] --> B[Payments]\n  click B href \"services/payments.mmd\" \"Open Payments\"\n";
        var service = new SubDiagramNavigationService(new CrossFileLinkResolverService(_ => true));

        var link = Assert.Single(service.ParseLinks(source, isMarkdown: false));

        Assert.Equal("B", link.NodeId);
        Assert.Equal("services/payments.mmd", link.Target);
        Assert.Equal(SubDiagramLinkSource.ClickHrefDirective, link.Source);
        // Style parsing of the same v1.7 diagram doesn't propose any edit either
        Assert.NotNull(MermaidStyleInspectorService.Parse(source, false, 0));
    }

    [Fact]
    public void V17Diagram_WithoutLayoutConfig_DetectsNoPreset() =>
        Assert.Null(MermaidLayoutPresetService.DetectPreset("flowchart LR\n  A-->B\n", false, 0));

    #endregion
}
