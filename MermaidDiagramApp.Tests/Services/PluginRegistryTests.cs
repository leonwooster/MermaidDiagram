using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PluginTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Enabled-contribution index, routing and change diffs (spec §3.4, §3.8, C20).</summary>
public class PluginRegistryTests
{
    private const string DrawioId = "com.mermaiddiagram.drawio-interop";

    private static PluginDescriptor Drawio(PluginState state = PluginState.Enabled, string folder = "/app/b/drawio-interop")
    {
        var fs = new InMemoryPluginFileSystem().AddFile(folder + "/main.js", "x");
        var manifest = PluginManifestParser.Parse(DrawioManifest, folder, fs, App190, PluginSource.Bundled).Manifest!;
        return new PluginDescriptor(folder, PluginSource.Bundled, manifest, Array.Empty<PluginDiagnostic>(), null, state, null);
    }

    private static PluginDescriptor User(JsonObject manifestJson, PluginState state = PluginState.Enabled, string? folder = null, InMemoryPluginFileSystem? fs = null)
    {
        var id = manifestJson["id"]!.GetValue<string>();
        folder ??= "/data/plugins/" + id;
        fs ??= new InMemoryPluginFileSystem();
        var manifest = ValidManifestAt(manifestJson, folder, fs);
        return new PluginDescriptor(folder, PluginSource.User, manifest, Array.Empty<PluginDiagnostic>(), null, state, null);
    }

    private static PluginManifest ValidManifestAt(JsonObject m, string folder, InMemoryPluginFileSystem fs)
    {
        var result = Parse(m, fs, folder);
        Assert.True(result.IsValid, string.Join(";", Codes(result)));
        return result.Manifest!;
    }

    private static JsonObject Importer(string id, params string[] extensions)
    {
        var m = Minimal(id);
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("files.import", "document.write");
        m["contributes"] = new JsonObject
        {
            ["importers"] = new JsonArray(new JsonObject
            {
                ["id"] = "imp", ["label"] = "Importer " + id, ["sniff"] = true,
                ["extensions"] = new JsonArray(extensions.Select(e => (JsonNode)JsonValue.Create(e)!).ToArray()),
            }),
        };
        return m;
    }

    private static JsonObject Declarative(string id)
    {
        var m = Minimal(id, "Decl");
        m["contributes"] = new JsonObject
        {
            ["themes"] = new JsonArray(new JsonObject { ["id"] = "ocean", ["label"] = "Ocean", ["file"] = "themes\\ocean.json" }),
            ["iconPacks"] = new JsonArray(new JsonObject { ["id"] = "cloud", ["label"] = "Cloud", ["folder"] = "icons" }),
        };
        return m;
    }

    private static InMemoryPluginFileSystem DeclarativeFiles(string folder) =>
        new InMemoryPluginFileSystem().AddFile(folder + "/themes/ocean.json", "{}").AddFolder(folder + "/icons");

    private static PluginRegistry With(params PluginDescriptor[] plugins)
    {
        var registry = new PluginRegistry();
        registry.Update(plugins);
        return registry;
    }

    // ---- indexing ----

    [Fact]
    public void Empty_HasNothing()
    {
        var r = new PluginRegistry();
        Assert.Empty(r.Plugins);
        Assert.Empty(r.Importers);
        Assert.Empty(r.Commands);
        Assert.Empty(r.GetImportersFor("a.drawio"));
        Assert.Null(r.ResolveDefaultImporter("a.drawio"));
        Assert.False(r.HasProblems);
    }

    [Fact]
    public void Drawio_IndexesEveryContribution()
    {
        var r = With(Drawio());
        Assert.Single(r.Importers);
        Assert.Equal(2, r.Exporters.Count);
        Assert.Single(r.Linters);
        Assert.Equal(4, r.Commands.Count);
        Assert.Empty(r.Themes);
        Assert.Empty(r.IconPacks);
    }

    [Theory]
    [InlineData(PluginState.Disabled)]
    [InlineData(PluginState.NeedsReview)]
    [InlineData(PluginState.Invalid)]
    [InlineData(PluginState.Incompatible)]
    [InlineData(PluginState.Conflict)]
    [InlineData(PluginState.BlockedByStorePolicy)]
    [InlineData(PluginState.Suspended)]
    public void NonActiveStates_ContributeNothing(PluginState state)
    {
        var r = With(Drawio(state));
        Assert.Empty(r.Importers);
        Assert.Empty(r.Commands);
        Assert.Single(r.Plugins);
    }

    [Fact]
    public void Faulted_StillContributes() => Assert.Equal(4, With(Drawio(PluginState.Faulted)).Commands.Count);

    [Fact]
    public void HasProblems_ForFaultedOrSuspended()
    {
        Assert.True(With(Drawio(PluginState.Faulted)).HasProblems);
        Assert.True(With(Drawio(PluginState.Suspended)).HasProblems);
        Assert.False(With(Drawio(PluginState.Disabled)).HasProblems);
    }

    [Fact]
    public void Keys_AreNamespaced()
    {
        var r = With(Drawio());
        Assert.Equal(DrawioId + "/drawio", r.Importers[0].Key);
        Assert.Contains(r.Commands, c => c.Key == DrawioId + "/open-desktop");
        Assert.Equal(new[] { DrawioId + "/drawio", DrawioId + "/drawio-svg" }, r.Exporters.Select(e => e.Key));
    }

    [Fact]
    public void CommandPaletteTitle_IsPluginNameColonTitle() =>
        Assert.Equal("draw.io Interop: Open in draw.io", With(Drawio()).FindCommand(DrawioId + "/open-desktop")!.PaletteTitle);

    [Fact]
    public void Commands_KeepManifestOrder_AndGroupByPlugin()
    {
        var other = User(WithCommand("acme.tools", "go", "Go"));
        var r = With(Drawio(), other);
        Assert.Equal(new[] { "open-desktop", "open-web", "reimport", "copy-xml", "go" }, r.Commands.Select(c => c.Contribution.Id));
        var groups = r.CommandsByPlugin();
        Assert.Equal(new[] { DrawioId, "acme.tools" }, groups.Select(g => g.Key));
    }

    [Fact]
    public void AvailableCommands_FollowWhen()
    {
        var r = With(Drawio());
        Assert.Empty(r.GetAvailableCommands(hasDiagram: false, bridgeActive: false));
        Assert.Equal(3, r.GetAvailableCommands(hasDiagram: true, bridgeActive: false).Count);
        Assert.Equal(4, r.GetAvailableCommands(hasDiagram: true, bridgeActive: true).Count);
        Assert.True(PluginRegistry.IsAvailable(PluginCommandWhen.Always, false, false));
    }

    // ---- importer routing ----

    [Theory]
    [InlineData("diagram.drawio")]
    [InlineData("DIAGRAM.DRAWIO")]
    [InlineData("x.drawio.svg")]
    [InlineData("x.drawio.xml")]
    [InlineData("plain.xml")]
    [InlineData(".drawio")]
    [InlineData("/home/u/docs/a.drawio")]
    [InlineData(@"C:\Users\u\a.drawio.svg")]
    public void ImporterRouting_MatchesDrawio(string file) =>
        Assert.Equal(DrawioId + "/drawio", Assert.Single(With(Drawio()).GetImportersFor(file)).Key);

    [Theory]
    [InlineData("a.svg")]
    [InlineData("a.md")]
    [InlineData("drawio")]
    [InlineData("")]
    [InlineData(null)]
    public void ImporterRouting_NoMatch(string? file) => Assert.Empty(With(Drawio()).GetImportersFor(file));

    [Fact]
    public void CandidateExtensions_LongestFirst()
    {
        Assert.Equal(new[] { ".drawio.svg", ".svg" }, PluginRegistry.CandidateExtensions("My.Drawio.SVG"));
        Assert.Equal(new[] { ".b.c", ".c" }, PluginRegistry.CandidateExtensions("a.b.c"));
        Assert.Empty(PluginRegistry.CandidateExtensions("noext"));
        Assert.Empty(PluginRegistry.CandidateExtensions(".hidden"));
    }

    [Fact]
    public void TwoImporters_SameExtension_BothListed_DiscoveryOrder()
    {
        var r = With(Drawio(), User(Importer("acme.alt", ".drawio")));
        Assert.Equal(new[] { DrawioId + "/drawio", "acme.alt/imp" }, r.GetImportersFor("a.drawio").Select(i => i.Key));
        Assert.Equal(DrawioId + "/drawio", r.ResolveDefaultImporter("a.drawio")!.Key);
    }

    [Fact]
    public void DefaultImporter_FromSettings_Wins()
    {
        var r = With(Drawio(), User(Importer("acme.alt", ".drawio")));
        var chosen = r.ResolveDefaultImporter("a.drawio", ext => ext == ".drawio" ? "acme.alt/imp" : null);
        Assert.Equal("acme.alt/imp", chosen!.Key);
    }

    [Fact]
    public void DefaultImporter_StaleSetting_FallsBackToFirst()
    {
        var r = With(Drawio());
        Assert.Equal(DrawioId + "/drawio", r.ResolveDefaultImporter("a.drawio", _ => "acme.gone/imp")!.Key);
    }

    [Fact]
    public void MoreSpecificExtension_RanksFirst()
    {
        var svgImporter = User(Importer("acme.svg", ".svg"));
        var r = With(svgImporter, Drawio());
        Assert.Equal(new[] { DrawioId + "/drawio", "acme.svg/imp" }, r.GetImportersFor("x.drawio.svg").Select(i => i.Key));
        Assert.Equal("acme.svg/imp", Assert.Single(r.GetImportersFor("x.svg")).Key);
    }

    [Fact]
    public void ImportExtensions_AreDistinct()
    {
        var r = With(Drawio(), User(Importer("acme.alt", ".drawio", ".vsdx")));
        Assert.Equal(new[] { ".drawio", ".drawio.xml", ".drawio.svg", ".xml", ".vsdx" }, r.ImportExtensions);
    }

    // ---- diagram-type routing ----

    [Theory]
    [InlineData("flowchart", 2)]
    [InlineData("state", 2)]
    [InlineData("FLOWCHART", 2)]
    [InlineData("gantt", 0)]
    [InlineData(null, 0)]
    public void Exporters_ByDiagramType(string? type, int count) => Assert.Equal(count, With(Drawio()).GetExportersFor(type).Count);

    [Theory]
    [InlineData("gantt")]
    [InlineData("flowchart")]
    [InlineData(null)]
    public void WildcardLinter_MatchesEverything(string? type) => Assert.Single(With(Drawio()).GetLintersFor(type));

    [Fact]
    public void Linters_FilterByRunOn()
    {
        var m = Minimal("acme.lint");
        m["entry"] = "main.js";
        m["activation"] = "startup";
        m["permissions"] = new JsonArray("document.read");
        m["contributes"] = new JsonObject
        {
            ["linters"] = new JsonArray(
                new JsonObject { ["id"] = "live", ["label"] = "Live", ["diagramTypes"] = new JsonArray("flowchart"), ["runOn"] = "render" },
                new JsonObject { ["id"] = "f7", ["label"] = "F7", ["diagramTypes"] = new JsonArray("flowchart") }),
        };
        var r = With(User(m));
        Assert.Equal(2, r.GetLintersFor("flowchart", PluginLinterRunOn.Check).Count);
        Assert.Equal("live", Assert.Single(r.GetLintersFor("flowchart", PluginLinterRunOn.Render)).Contribution.Id);
    }

    [Fact]
    public void Overlays_ByDiagramType()
    {
        var m = Minimal("acme.overlay");
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("document.read", "ui.overlay");
        m["contributes"] = new JsonObject
        {
            ["overlays"] = new JsonArray(new JsonObject { ["id"] = "o", ["label"] = "O", ["diagramTypes"] = new JsonArray("sequence") }),
        };
        var r = With(User(m));
        Assert.Single(r.GetOverlaysFor("sequence"));
        Assert.Empty(r.GetOverlaysFor("flowchart"));
    }

    // ---- themes and icon packs ----

    [Theory]
    [InlineData("/data/plugins/acme.decl")]
    [InlineData(@"C:\data\plugins\acme.decl")]
    public void Themes_And_IconPacks_AreIndexedWithDerivedIds(string folder)
    {
        var r = With(User(Declarative("acme.decl"), folder: folder, fs: DeclarativeFiles(folder)));
        var theme = Assert.Single(r.Themes);
        Assert.Equal("plugin:acme.decl:ocean", theme.PresetId);
        Assert.Equal(InMemoryPluginFileSystem.Key(folder + "/themes/ocean.json"), InMemoryPluginFileSystem.Key(theme.FilePath));
        var pack = Assert.Single(r.IconPacks);
        Assert.Equal(PluginIdRules.IconPackId("acme.decl", "cloud"), pack.PackId);
        Assert.Matches("^plg-[0-9a-f]{8}$", pack.PackId);
        Assert.Equal("Cloud (Decl)", pack.DisplayName);
        Assert.True(PluginPaths.AreSame(folder + "/icons", pack.FolderPath));
    }

    [Fact]
    public void WindowsFolder_UsesBackslashes()
    {
        const string folder = @"C:\data\plugins\acme.decl";
        var r = With(User(Declarative("acme.decl"), folder: folder, fs: DeclarativeFiles(folder)));
        Assert.Equal(@"C:\data\plugins\acme.decl\themes\ocean.json", r.Themes[0].FilePath);
    }

    // ---- diffs ----

    [Fact]
    public void Update_RaisesChanged_WithAddedKeys()
    {
        var r = new PluginRegistry();
        PluginRegistryChangedEventArgs? args = null;
        r.Changed += (_, e) => args = e;
        r.Update(new[] { Drawio() });
        Assert.NotNull(args);
        Assert.Contains("importer:" + DrawioId + "/drawio", args!.Added);
        Assert.Contains("command:" + DrawioId + "/copy-xml", args.Added);
        Assert.Equal(8, args.Added.Count);
        Assert.Empty(args.Removed);
        Assert.Equal(new[] { DrawioId }, args.ChangedPlugins);
    }

    [Fact]
    public void Disable_RemovesEverything()
    {
        var r = With(Drawio());
        var args = r.UpdatePlugin(Drawio(PluginState.Disabled));
        Assert.Equal(8, args.Removed.Count);
        Assert.Empty(args.Added);
        Assert.Empty(r.Commands);
        Assert.Equal(PluginState.Disabled, Assert.Single(r.Plugins).State);
    }

    [Fact]
    public void SameList_NoEvent()
    {
        var r = With(Drawio());
        var raised = false;
        r.Changed += (_, _) => raised = true;
        var args = r.Update(new[] { Drawio() });
        Assert.True(args.IsEmpty);
        Assert.False(raised);
    }

    [Fact]
    public void Reload_WithChangedCommands_DiffsPrecisely()
    {
        var before = User(WithCommand("acme.tools", "go", "Go"));
        var r = With(before);
        var m = WithCommand("acme.tools", "go", "Go");
        ((JsonArray)m["contributes"]!["commands"]!).Add(new JsonObject { ["id"] = "stop", ["title"] = "Stop" });
        var args = r.UpdatePlugin(User(m));
        Assert.Equal(new[] { "command:acme.tools/stop" }, args.Added);
        Assert.Empty(args.Removed);
        Assert.Equal(new[] { "acme.tools" }, args.ChangedPlugins);
    }

    [Fact]
    public void RemovedThemesAndPacks_AreReported()
    {
        const string folder = "/data/plugins/acme.decl";
        var r = With(User(Declarative("acme.decl"), folder: folder, fs: DeclarativeFiles(folder)));
        var args = r.RemovePlugin(folder);
        Assert.Equal("plugin:acme.decl:ocean", Assert.Single(args.RemovedThemes).PresetId);
        Assert.Equal(PluginIdRules.IconPackId("acme.decl", "cloud"), Assert.Single(args.RemovedIconPacks).PackId);
        Assert.Empty(r.Plugins);
    }

    [Fact]
    public void RemovePlugin_AcceptsOtherSeparatorStyle()
    {
        var r = With(User(Minimal("acme.sample"), folder: @"C:\data\plugins\acme.sample"));
        r.RemovePlugin("C:/data/plugins/acme.sample/");
        Assert.Empty(r.Plugins);
    }

    [Fact]
    public void StateChangeOnly_IsAChangedPlugin()
    {
        var r = With(User(Minimal("acme.sample"), PluginState.NeedsReview));
        var args = r.UpdatePlugin(User(Minimal("acme.sample"), PluginState.Disabled));
        Assert.Equal(new[] { "acme.sample" }, args.ChangedPlugins);
        Assert.Empty(args.Added);
    }

    [Fact]
    public void DuplicateIds_OnlyFirstContributes()
    {
        var first = User(WithCommand("acme.dup", "go", "Go"), folder: "/data/plugins/a");
        var second = User(WithCommand("acme.dup", "go", "Go"), folder: "/data/plugins/b");
        var r = With(first, second);
        Assert.Single(r.Commands);
    }

    [Fact]
    public void Find_ByPluginId_IgnoresConflicts()
    {
        var conflict = User(Minimal("acme.x"), PluginState.Conflict, "/data/plugins/b");
        var owner = User(Minimal("acme.x"), PluginState.Enabled, "/data/plugins/a");
        var r = With(conflict, owner);
        Assert.Equal("/data/plugins/a", r.Find("acme.x")!.FolderPath);
        Assert.Null(r.Find("acme.none"));
    }

    [Fact]
    public void Lookup_ByKey()
    {
        var r = With(Drawio());
        Assert.NotNull(r.FindImporter(DrawioId + "/drawio"));
        Assert.NotNull(r.FindExporter(DrawioId + "/drawio-svg"));
        Assert.Null(r.FindExporter("nope/drawio"));
        Assert.Null(r.FindCommand(null));
    }

    [Fact]
    public void ExportersOrdered_ByDiscoveryThenLabel()
    {
        var r = With(Drawio());
        Assert.Equal(new[] { "draw.io Diagram", "Editable SVG for draw.io" }, r.Exporters.Select(e => e.Contribution.Label));
    }
}
