using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.9 data contract (spec §7, G5): v1.8 data files keep loading, new settings are additive,
/// unpackaged storage paths are byte-identical to v1.8, plugin state defaults without a file and never
/// writes until a change, no secret reaches <c>settings.json</c>/<c>plugins-state.json</c>, a newer
/// <c>plugins-state.json</c> is read-only, and documents are never rewritten by plugin toggles.
/// </summary>
public sealed class BackwardCompatibilityV190Tests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mdd-v190-" + Guid.NewGuid().ToString("N"));

    public BackwardCompatibilityV190Tests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    // v1.8 settings.json: every v1.2–v1.8 feature key family, ints read back as double.
    private const string V18Settings = """
        {
          "EditorFontSize": 15,
          "PreviewZoom": 1.25,
          "Theme": "Dark",
          "Workspace.SidebarView": "Files",
          "Workspace.LastFolder": "C:\\repos\\docs",
          "Canvas.DefaultShape": "rounded",
          "Generator.MaxDepth": 4,
          "GitHistory.MaxCommits": 200,
          "AutoExport.OnSave": true,
          "Ai.Provider": "OpenAI",
          "Ai.Temperature": 0.2,
          "Explorer.RespectGitIgnore": true,
          "Studio.LastTab": "Templates",
          "ToolDrawer.LastTab": "Publish",
          "SubDiagram.ShowBadges": true,
          "Publish.LastProfileId": "p-abc123",
          "Publish.TimeoutSeconds": 45,
          "CoEdit.DisplayName": "Leon",
          "IconPacks.Enabled": "aws,azure",
          "MermaidLastUpdateCheckUtc": "2026-12-30T09:00:00.0000000+00:00",
          "UnknownFutureKey": { "nested": [1, 2, 3] }
        }
        """;

    private const string Secret = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static readonly SemVersion AppVersion = SemVersion.Parse("1.9.0");

    private static string WebManifest(string id, params string[] permissions) => $$"""
        {
          "manifestVersion": 1,
          "id": "{{id}}",
          "name": "Sample {{id}}",
          "version": "1.0.0",
          "publisher": "Tests",
          "tier": "web",
          "entry": "main.js",
          "minAppVersion": "1.9.0",
          "permissions": [{{string.Join(", ", permissions.Select(p => "\"" + p + "\""))}}],
          "contributes": { "commands": [ { "id": "hello", "title": "Say hello" } ] }
        }
        """;

    // ---------- 1. settings.json ----------

    [Fact]
    public void V18Settings_SavingAV19Key_KeepsEveryOldValue()
    {
        var path = WriteFile("settings.json", V18Settings);
        var before = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var store = new PortableKeyValueStore(path);

        Assert.False(store.TryGetValue("Plugins.DeveloperMode", out _));
        store.Set("Plugins.DeveloperMode", true);
        store.Set("Drawio.LastExportFormat", "drawio-svg");

        var after = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (var (key, value) in before)
        {
            Assert.True(after.ContainsKey(key), $"lost {key}");
            Assert.Equal(value!.ToJsonString(), after[key]!.ToJsonString());
        }
        Assert.True(after["Plugins.DeveloperMode"]!.GetValue<bool>());
    }

    [Fact]
    public void V18Settings_PluginSettingsService_ReturnsDefaults_AndSavingKeepsOldKeys()
    {
        var path = WriteFile("settings.json", V18Settings);
        var before = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var settings = new PluginSettingsService(new PortableKeyValueStore(path));

        Assert.False(settings.LoadDeveloperMode());
        Assert.Null(settings.LoadManagerLastSelected());
        Assert.Equal(PluginSettingsService.DefaultManagerFilter, settings.LoadManagerFilter());
        Assert.Empty(settings.LoadCommandPaletteRecent());
        Assert.Null(settings.LoadDefaultImporter(".drawio"));

        settings.SaveDeveloperMode(true);
        settings.SaveManagerFilter("problems");

        var after = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (var (key, value) in before)
        {
            Assert.Equal(value!.ToJsonString(), after[key]!.ToJsonString());
        }
        Assert.True(new PluginSettingsService(new PortableKeyValueStore(path)).LoadDeveloperMode());
    }

    // ---------- 2. session.json ----------

    [Fact]
    public void V18Session_RoundTripsAsVersion1_SixProperties()
    {
        const string v18Session = """
            {
              "version": 1,
              "activeIndex": 0,
              "tabs": [
                { "filePath": "C:\\docs\\arch.md", "previewScrollX": 0, "previewScrollY": 120 },
                { "filePath": "C:\\docs\\board.mmd" }
              ]
            }
            """;

        Assert.True(SessionService.TryParse(v18Session, out var state));
        var json = SessionService.Serialize(state);
        Assert.Equal(1, JsonNode.Parse(json)!["version"]!.GetValue<int>());
        Assert.True(SessionService.TryParse(json, out var again));
        Assert.Equal(2, again.Tabs.Count);
        Assert.Equal(1, SessionState.CurrentVersion);
        Assert.Equal(6, typeof(SessionState).GetProperties(BindingFlags.Public | BindingFlags.Instance).Length);
    }

    // ---------- 3. other v1.8 files ----------

    [Fact]
    public void V18RecentFiles_WindowState_Themes_PublishTargets_Load()
    {
        var recent = new RecentFilesService(WriteFile("recent-files.json", """
            [ { "FilePath": "C:\\docs\\a.md", "FileName": "a.md", "LastOpened": "2026-12-01T10:00:00", "Pinned": true } ]
            """));
        Assert.Equal(@"C:\docs\a.md", Assert.Single(recent.RecentFiles).FilePath);

        var window = JsonSerializer.Deserialize<WindowState>("""{ "X": 10, "Y": 20, "Width": 1400, "Height": 900, "IsMaximized": true }""");
        Assert.True(window!.IsMaximized);

        var targets = new PublishMetadataService(WriteFile(PublishMetadataService.DefaultFileName, """
            { "schemaVersion": 1, "profiles": [ { "id": "p-abc123", "name": "Team PRs", "provider": "GitHubPullRequest", "repository": "acme/api", "pullRequestNumber": 42 } ], "files": [] }
            """));
        targets.Load();
        Assert.False(targets.IsReadOnly);

        WriteFile("themes.json", """
            {
              "version": 1,
              "presets": [
                {
                  "id": "custom-abc123def4", "name": "Team Blue", "basedOn": "builtin-default", "mode": "paired", "look": "classic",
                  "light": { "primary": "#DCE7F7", "secondary": "#F3EBDD", "tertiary": "#E6F1EA", "line": "#44546A", "background": "#FFFFFF" },
                  "dark": { "primary": "#2B3A52", "secondary": "#4A3F2E", "tertiary": "#2F4537", "line": "#A8B8D0", "background": "#1E1E1E" }
                }
              ]
            }
            """);
        var themes = new ThemePresetService(_folder, new InMemoryKeyValueStore());
        Assert.False(themes.LastLoadWasCorrupt);
        Assert.Equal("Team Blue", Assert.Single(themes.GetCustom()).Name);
        Assert.Equal(ThemePresetService.BuiltIns.Count + 1, themes.GetAll().Count);
    }

    // ---------- 4./5. storage paths ----------

    public static IEnumerable<object[]> V18Files() =>
        from style in V190StorageInputs.StyleNames
        from location in new[]
        {
            ("SettingsFile", "settings.json"), ("SessionFile", "session.json"), ("RecentFilesFile", "recent-files.json"),
            ("WindowStateFile", "window-state.json"), ("ThemesFile", "themes.json"), ("SnippetsFile", "snippets.json"),
            ("AiConfigFile", "ai-config.json"), ("AiSecretsFile", "ai-secrets.dat"), ("PublishTargetsFile", "publish-targets.json"),
            ("PublishSecretsFile", "publish-secrets.dat"), ("LogsFolder", "Logs"), ("MermaidUpdateFolder", "Mermaid"),
        }
        select new object[] { style, location.Item1, location.Item2 };

    [Theory]
    [MemberData(nameof(V18Files))]
    public void Unpackaged_Writable_EveryV18Location_IsByteIdentical(string style, string property, string name)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: true);

        // v1.8: Path.Combine(AppEnvironment.LocalDataPath, FileName) with LocalDataPath = Path.Combine(AppContext.BaseDirectory, "Data")
        Assert.Equal(Path.Combine(Path.Combine(s.BaseDirectory, "Data"), name), V190StorageInputs.Get(paths, property));
        Assert.Equal(Path.Combine(s.BaseDirectory, "Assets"), paths.AssetsFolder);
    }

    [Theory]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Unpackaged_ReadOnly_IsTheV18Fallback_WithItsOwnWebView2Folder(string style)
    {
        var s = V190StorageInputs.Get(style);
        var readOnly = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: false);
        var writable = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: true);

        Assert.Equal(Path.Combine(s.LocalAppData, "MermaidDiagramApp"), readOnly.DataRoot);
        Assert.Equal(Path.Combine(readOnly.DataRoot, "WebView2"), readOnly.WebView2UserDataFolder);
        Assert.Null(writable.WebView2UserDataFolder);
    }

    // ---------- 6. no plugins-state.json ----------

    [Fact]
    public void NoStateFile_BundledEnabled_UserNeedsReview_AndNothingIsWritten()
    {
        var statePath = Path.Combine(_folder, PluginStateStore.DefaultFileName);
        var store = new PluginStateStore(statePath);
        var fs = new InMemoryPluginFileSystem()
            .AddFile("/app/bundled-plugins/drawio/plugin.json", WebManifest("com.mermaiddiagram.drawio-interop", PluginPermissionCatalog.UiNotify))
            .AddFile("/app/bundled-plugins/drawio/main.js", "// bundled")
            .AddFile("/data/plugins/acme.hello/plugin.json", WebManifest("acme.hello", PluginPermissionCatalog.UiNotify))
            .AddFile("/data/plugins/acme.hello/main.js", "// user");

        var descriptors = new PluginDiscoveryService(fs).Discover(
            new PluginDiscoveryRoots("/app/bundled-plugins", "/data/plugins"), store.Snapshot(), PluginTierPolicy.Standalone, AppVersion);

        Assert.Equal(PluginState.Enabled, descriptors.Single(d => d.Source == PluginSource.Bundled).State);
        Assert.Equal(PluginState.NeedsReview, descriptors.Single(d => d.Source == PluginSource.User).State);
        Assert.False(File.Exists(statePath));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    // ---------- 7. no secrets in settings/state ----------

    [Fact]
    public void GrantsAndSettings_NeverContainSecrets()
    {
        var settingsPath = WriteFile("settings.json", V18Settings);
        var settings = new PortableKeyValueStore(settingsPath);
        settings.Set("Plugins.DeveloperMode", true);
        settings.Set("Plugins.ManagerLastSelected", "acme.native");

        var statePath = Path.Combine(_folder, PluginStateStore.DefaultFileName);
        var store = new PluginStateStore(statePath);
        Assert.True(store.Approve("acme.native", PluginSource.User,
            new[] { PluginPermissionCatalog.DocumentRead, PluginPermissionCatalog.NetworkMediated, PluginPermissionCatalog.Secrets },
            new string('a', 64), out var error), error);

        // A plugin secret lives only in the DPAPI store (plugin-secrets.dat); simulate the value having been entered.
        var secretLikeKeyWithValue = new Regex("(?i)\"[^\"]*(token|secret|password|authorization)[^\"]*\"\\s*:\\s*(\"[^\"]+\"|[0-9tf])");
        foreach (var path in new[] { settingsPath, statePath })
        {
            var json = File.ReadAllText(path);
            Assert.DoesNotContain(Secret, json, StringComparison.Ordinal);
            Assert.False(secretLikeKeyWithValue.IsMatch(json), $"secret-like key with a value in {Path.GetFileName(path)}");
        }
        Assert.Contains("\"secrets\"", File.ReadAllText(statePath)); // the permission name is fine, it's an array item
    }

    // ---------- 8. newer plugins-state.json ----------

    [Fact]
    public void NewerStateSchema_IsReadOnly_SaveRefused_FileByteIdentical()
    {
        const string newer = """
            { "schemaVersion": 2, "plugins": { "acme.hello": { "enabled": true, "source": "user", "grantedPermissions": ["ui.notify"], "grantedHash": null, "installedUtc": null, "updatedUtc": "2027-01-01T00:00:00Z", "faults": [], "futureField": 1 } } }
            """;
        var path = WriteFile(PluginStateStore.DefaultFileName, newer);
        var bytes = File.ReadAllBytes(path);
        var store = new PluginStateStore(path);

        store.Load();

        Assert.True(store.IsReadOnly);
        Assert.False(store.SetEnabled("acme.hello", PluginSource.User, false, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.False(store.Approve("acme.other", PluginSource.User, new[] { PluginPermissionCatalog.UiNotify }, null, out _));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    // ---------- 9. command line ----------

    [Theory]
    [InlineData("a.md", true)]
    [InlineData("a.markdown", true)]
    [InlineData("a.mmd", true)]
    [InlineData("a.mmdx", true)]
    [InlineData("a.mermaid", true)]
    [InlineData("a.drawio", true)]
    [InlineData("x.drawio.svg", true)]
    [InlineData("x.drawio.xml", true)]
    [InlineData("notes.txt", false)]
    public void CommandLine_V18ExtensionsStillWork_PlusV19(string name, bool accepted)
    {
        var file = WriteFile(name, "x");

        var result = CommandLineFileArguments.Parse(new[] { file }, _folder);

        Assert.Equal(accepted, result.FilePaths.Count == 1);
        Assert.Equal(!accepted, result.Errors.Count == 1);
    }

    // ---------- 10. documents and the Mermaid resolver ----------

    [Fact]
    public void TogglingAPlugin_NeverRewritesADocument()
    {
        const string diagram = "flowchart TD\r\n  A[Start] --> B{Choice}\r\n  %% v1.8 comment\r\n";
        var doc = WriteFile("arch.mmd", diagram);
        var before = File.ReadAllBytes(doc);
        var store = new PluginStateStore(Path.Combine(_folder, PluginStateStore.DefaultFileName));

        Assert.True(store.SetEnabled("com.mermaiddiagram.drawio-interop", PluginSource.Bundled, false, out var e1), e1);
        Assert.True(store.SetEnabled("com.mermaiddiagram.drawio-interop", PluginSource.Bundled, true, out var e2), e2);

        Assert.Equal(before, File.ReadAllBytes(doc));
    }

    [Fact]
    public void MermaidResolver_UnpackagedResults_AreUnchanged()
    {
        var user = Path.Combine(_folder, "Data", "Mermaid");
        var bundled = Path.Combine(_folder, "Assets");
        Directory.CreateDirectory(user);
        Directory.CreateDirectory(bundled);
        File.WriteAllText(Path.Combine(user, MermaidVersionResolver.ScriptFileName), new string('x', 4096));
        File.WriteAllText(Path.Combine(user, MermaidVersionResolver.VersionFileName), "13.1.0");
        File.WriteAllText(Path.Combine(bundled, MermaidVersionResolver.ScriptFileName), new string('y', 4096));
        File.WriteAllText(Path.Combine(bundled, MermaidVersionResolver.VersionFileName), "13.0.0");

        var location = MermaidVersionResolver.Resolve(user, bundled);

        Assert.True(location.IsUserData);
        Assert.Equal("13.1.0", location.Version);
        Assert.Equal(location, MermaidVersionResolver.Resolve(user, bundled, allowUserData: DistributionPolicy.Standalone.AllowsMermaidRuntimeUpdates));
        Assert.Equal(MermaidVersionResolver.Resolve(MermaidVersionResolver.GetUserDataDirectory(AppEnvironment.LocalDataPath), AppEnvironment.AssetsPath),
            MermaidVersionResolver.ResolveDefault());
        Assert.Equal(MermaidVersionResolver.ResolveDefault(), MermaidVersionResolver.ResolveDefault(allowUserData: true));
    }

    [Fact]
    public void AppEnvironment_UnpackagedDataPath_IsTheV18Path()
    {
        var expected = PhysicalStorageProbe.Instance.CanWrite(Path.Combine(AppContext.BaseDirectory, "Data"))
            ? Path.Combine(AppContext.BaseDirectory, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MermaidDiagramApp");

        Assert.False(AppEnvironment.IsPackaged);
        Assert.Equal(expected, AppEnvironment.LocalDataPath);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Assets"), AppEnvironment.AssetsPath);
        var name = "v190-sub-" + Guid.NewGuid().ToString("N");
        var sub = AppEnvironment.GetLocalDataSubfolder(name);
        try
        {
            Assert.Equal(Path.Combine(AppEnvironment.LocalDataPath, name), sub);
            Assert.True(Directory.Exists(sub));
        }
        finally
        {
            Directory.Delete(sub);
        }
    }
}
