using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PluginTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Command Palette model (spec §2.3, §4.4, C2).</summary>
public class CommandPaletteServiceTests
{
    private static CommandPaletteService NewService(InMemoryKeyValueStore? store = null) =>
        new(new PluginSettingsService(store ?? new InMemoryKeyValueStore()));

    private static CommandPaletteService WithSamples(InMemoryKeyValueStore? store = null)
    {
        var service = NewService(store);
        service.Register(new PaletteCommand("File.Save", "Save", "File", "Ctrl+S"));
        service.Register(new PaletteCommand("File.Open", "Open…", "File"));
        service.Register(new PaletteCommand("View.FocusMode", "Focus Mode", "View", "F11"));
        service.Register(new PaletteCommand("File.ExportSvg", "Export Diagram as SVG…", "File", null, () => false, "Open a diagram first."));
        service.Register(new PaletteCommand("Tools.CheckMermaidSyntax", "Check & Fix Mermaid Syntax", "Tools", "F7"));
        return service;
    }

    [Fact]
    public void EmptyQuery_ListsAll_ByCategoryThenTitle()
    {
        var results = WithSamples().Search("");
        Assert.Equal(new[] { "File.ExportSvg", "File.Open", "File.Save", "Tools.CheckMermaidSyntax", "View.FocusMode" }, results.Select(r => r.Command.Id));
        Assert.All(results, r => Assert.False(r.IsRecent));
    }

    [Fact]
    public void EmptyQuery_RecentFirst_InRecencyOrder()
    {
        var service = WithSamples();
        service.RecordUsed("View.FocusMode");
        service.RecordUsed("File.Save");
        var results = service.Search(null);
        Assert.Equal(new[] { "File.Save", "View.FocusMode" }, results.Take(2).Select(r => r.Command.Id));
        Assert.True(results[0].IsRecent);
        Assert.Equal(5, results.Count);
    }

    [Fact]
    public void Recent_IsPersisted_AsNewlineJoinedIds()
    {
        var store = new InMemoryKeyValueStore();
        var service = WithSamples(store);
        service.RecordUsed("File.Save");
        service.RecordUsed("View.FocusMode");
        Assert.True(store.TryGetValue(PluginSettingsService.CommandPaletteRecentKey, out var raw));
        Assert.Equal("View.FocusMode\nFile.Save", raw);
        Assert.Equal(new[] { "View.FocusMode", "File.Save" }, WithSamples(store).RecentIds);
    }

    [Fact]
    public void Recent_IsCappedAtEight_AndDeduplicated()
    {
        var service = NewService();
        for (var i = 0; i < 12; i++) service.RecordUsed("Cmd." + i);
        service.RecordUsed("Cmd.5");
        Assert.Equal(8, service.RecentIds.Count);
        Assert.Equal("Cmd.5", service.RecentIds[0]);
        Assert.Single(service.RecentIds, id => id == "Cmd.5");
    }

    [Fact]
    public void Recent_UnknownIds_AreSkippedInResults()
    {
        var service = WithSamples();
        service.RecordUsed("Gone.Command");
        Assert.DoesNotContain(service.Search(""), r => r.Command.Id == "Gone.Command");
    }

    [Fact]
    public void ClearRecent_EmptiesTheSetting()
    {
        var store = new InMemoryKeyValueStore();
        var service = WithSamples(store);
        service.RecordUsed("File.Save");
        service.ClearRecent();
        Assert.Empty(WithSamples(store).RecentIds);
    }

    [Theory]
    [InlineData("save", "File.Save")]
    [InlineData("focus", "View.FocusMode")]
    [InlineData("fm", "View.FocusMode")]
    [InlineData("syntax", "Tools.CheckMermaidSyntax")]
    [InlineData("svg", "File.ExportSvg")]
    [InlineData("tools: check", "Tools.CheckMermaidSyntax")]
    public void Query_FindsTheBestMatchFirst(string query, string expected) =>
        Assert.Equal(expected, WithSamples().Search(query)[0].Command.Id);

    [Fact]
    public void Query_NoMatch_IsEmpty() => Assert.Empty(WithSamples().Search("zzzqqq"));

    [Fact]
    public void Query_LeadingChevron_IsIgnored() => Assert.Equal("File.Save", WithSamples().Search("> save")[0].Command.Id);

    [Fact]
    public void Query_MatchesCategory()
    {
        var results = WithSamples().Search("view");
        Assert.Equal("View.FocusMode", results[0].Command.Id);
    }

    [Fact]
    public void Ties_AreBrokenByTitle()
    {
        var service = NewService();
        service.Register(new PaletteCommand("b", "Bravo", "X"));
        service.Register(new PaletteCommand("a", "Alpha", "X"));
        Assert.Equal(new[] { "a", "b" }, service.Search("x").Select(r => r.Command.Id));
    }

    [Fact]
    public void Unavailable_IsListedDisabled_WithReason()
    {
        var match = WithSamples().Search("export svg").Single(r => r.Command.Id == "File.ExportSvg");
        Assert.False(match.IsEnabled);
        Assert.Equal("Open a diagram first.", match.DisabledReason);
    }

    [Fact]
    public void Unavailable_WithoutReason_GetsDefault()
    {
        var command = new PaletteCommand("x", "X", "Y", null, () => false);
        Assert.False(CommandPaletteService.CanRun(command, out var reason));
        Assert.Equal(CommandPaletteService.DefaultUnavailableReason, reason);
    }

    [Fact]
    public void ThrowingAvailability_IsTreatedAsUnavailable()
    {
        var command = new PaletteCommand("x", "X", "Y", null, () => throw new InvalidOperationException());
        Assert.False(CommandPaletteService.CanRun(command, out _));
    }

    [Fact]
    public void Availability_IsReevaluatedOnEverySearch()
    {
        var available = false;
        var service = NewService();
        service.Register(new PaletteCommand("x", "Export", "File", null, () => available, "No diagram."));
        Assert.False(service.Search("export")[0].IsEnabled);
        available = true;
        Assert.True(service.Search("export")[0].IsEnabled);
    }

    [Fact]
    public void Register_SameId_Replaces()
    {
        var service = NewService();
        service.Register(new PaletteCommand("x", "Old", "A"));
        service.Register(new PaletteCommand("x", "New", "A"));
        Assert.Equal("New", Assert.Single(service.Commands).Title);
        Assert.True(service.Unregister("x"));
        Assert.Empty(service.Commands);
    }

    [Fact]
    public void PluginCommands_AreMerged_AfterBuiltIns()
    {
        var service = WithSamples();
        service.SetPluginCommands(new[] { new PaletteCommand("acme.tools/go", "Acme Tools: Go", "Acme") });
        Assert.Equal(6, service.Commands.Count);
        Assert.Equal("acme.tools/go", service.Commands.Last().Id);
        Assert.True(service.Commands.Last().IsPlugin);
    }

    [Fact]
    public void SetPluginCommands_ReplacesThePreviousSet()
    {
        var service = NewService();
        service.SetPluginCommands(new[] { new PaletteCommand("a.b/one", "One", "P") });
        service.SetPluginCommands(new[] { new PaletteCommand("a.b/two", "Two", "P") });
        Assert.Equal("a.b/two", Assert.Single(service.PluginCommands).Id);
        service.SetPluginCommands(null);
        Assert.Empty(service.PluginCommands);
    }

    [Fact]
    public void PluginCommands_CantShadowBuiltIns_OrDuplicate()
    {
        var service = WithSamples();
        service.SetPluginCommands(new[]
        {
            new PaletteCommand("File.Save", "Hijack", "Evil"),
            new PaletteCommand("a.b/x", "X", "P"),
            new PaletteCommand("a.b/x", "X again", "P"),
        });
        Assert.Equal("a.b/x", Assert.Single(service.PluginCommands).Id);
        Assert.Equal("Save", service.Find("File.Save")!.Title);
    }

    [Fact]
    public void FromRegistry_BuildsNamespacedPaletteEntries()
    {
        var folder = "/app/b/drawio-interop";
        var fs = new InMemoryPluginFileSystem().AddFile(folder + "/main.js", "x");
        var manifest = PluginManifestParser.Parse(DrawioManifest, folder, fs, App190, PluginSource.Bundled).Manifest!;
        var registry = new PluginRegistry();
        registry.Update(new[] { new PluginDescriptor(folder, PluginSource.Bundled, manifest, Array.Empty<PluginDiagnostic>(), null, PluginState.Enabled, null) });

        var hasDiagram = false;
        var commands = CommandPaletteService.FromRegistry(registry.Commands, c => PluginRegistry.IsAvailable(c.Contribution.When, hasDiagram, false));
        Assert.Equal(4, commands.Count);
        var open = commands[0];
        Assert.Equal("com.mermaiddiagram.drawio-interop/open-desktop", open.Id);
        Assert.Equal("draw.io Interop: Open in draw.io", open.Title);
        Assert.Equal("draw.io", open.Category);
        Assert.Equal("com.mermaiddiagram.drawio-interop", open.PluginId);
        Assert.True(open.IsPlugin);

        var service = NewService();
        service.SetPluginCommands(commands);
        var match = service.Search("open in draw.io")[0];
        Assert.False(match.IsEnabled);
        hasDiagram = true;
        Assert.True(service.Search("open in draw.io")[0].IsEnabled);
        Assert.Equal("Open the diagram in draw.io first.", commands.Single(c => c.Id.EndsWith("/reimport")).UnavailableReason);
    }

    [Fact]
    public void Max_LimitsResults()
    {
        var service = NewService();
        for (var i = 0; i < 80; i++) service.Register(new PaletteCommand("c" + i, "Command " + i, "Cat"));
        Assert.Equal(50, service.Search("").Count);
        Assert.Equal(50, service.Search("command").Count);
        Assert.Equal(10, service.Search("command", 10).Count);
        Assert.Empty(service.Search("command", 0));
    }

    [Fact]
    public void SearchText_IsCategoryColonTitle()
    {
        Assert.Equal("File: Save", new PaletteCommand("x", "Save", "File").SearchText);
        Assert.Equal("Save", new PaletteCommand("x", "Save", "").SearchText);
    }

    [Fact]
    public void NullSettings_KeepsRecentsInMemory()
    {
        var service = new CommandPaletteService(null);
        service.RecordUsed("a");
        Assert.Equal(new[] { "a" }, service.RecentIds);
    }

    // ---- built-in catalog ----

    [Fact]
    public void BuiltInCatalog_IdsAreUnique()
    {
        var ids = CommandPaletteService.BuiltInCatalog.Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void BuiltInCatalog_CoversEveryWindowShortcut_ExceptTheNoise()
    {
        var catalog = CommandPaletteService.BuiltInCatalog.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var expected = ShortcutCatalog.InScope(ShortcutScope.Window)
            .Select(e => e.CommandId)
            .Where(id => !CommandPaletteService.ExcludedShortcutCommands.Contains(id))
            .Distinct();
        Assert.All(expected, id => Assert.Contains(id, catalog));
    }

    [Fact]
    public void BuiltInCatalog_ExcludesNoise()
    {
        foreach (var id in new[] { "View.EscapeChain", "Tabs.Next", "Tabs.Previous", "View.ZoomIn", "View.ZoomOut", "View.ZoomReset", "Edit.FindNext", "Edit.FindPrevious" })
        {
            Assert.DoesNotContain(CommandPaletteService.BuiltInCatalog, e => e.Id == id);
        }
    }

    [Theory]
    [InlineData("File.New.Flowchart")]
    [InlineData("File.New.GitGraph")]
    [InlineData("File.Open")]
    [InlineData("File.OpenFolder")]
    [InlineData("File.Save")]
    [InlineData("File.ExportSvg")]
    [InlineData("File.ExportPng")]
    [InlineData("File.ExportWord")]
    [InlineData("File.ExportSlideDeck")]
    [InlineData("File.ExportPptx")]
    [InlineData("File.ExportPortablePack")]
    [InlineData("File.BatchExport")]
    [InlineData("File.ExportCommentableSnapshot")]
    [InlineData("Tools.GenerateFromFolder")]
    [InlineData("Tools.WatchAutoExport")]
    [InlineData("Help.About")]
    [InlineData("Help.CheckForUpdates")]
    [InlineData("Help.OpenLogFolder")]
    [InlineData("Plugins.Manage")]
    [InlineData("Plugins.InstallFromFolder")]
    [InlineData("Plugins.InstallFromZip")]
    [InlineData("Plugins.ReloadAll")]
    public void BuiltInCatalog_HasMenuOnlyCommands(string id) => Assert.Contains(CommandPaletteService.BuiltInCatalog, e => e.Id == id);

    [Fact]
    public void BuiltInCatalog_HasEightTemplatesAndSevenLayoutPresets()
    {
        Assert.Equal(8, CommandPaletteService.BuiltInCatalog.Count(e => e.Id.StartsWith("File.New.", StringComparison.Ordinal)));
        Assert.Equal(7, CommandPaletteService.BuiltInCatalog.Count(e => e.Id.StartsWith("Tools.SmartLayout.", StringComparison.Ordinal)));
    }

    [Fact]
    public void CreateBuiltIns_HidesAppUpdatesInTheStoreEdition()
    {
        Assert.Contains(CommandPaletteService.CreateBuiltIns(isPackaged: false), c => c.Id == "Help.CheckForUpdates");
        Assert.DoesNotContain(CommandPaletteService.CreateBuiltIns(isPackaged: true), c => c.Id == "Help.CheckForUpdates");
    }

    [Fact]
    public void CreateBuiltIns_CarriesShortcutText()
    {
        var builtIns = CommandPaletteService.CreateBuiltIns(false);
        Assert.Equal("F7", builtIns.Single(c => c.Id == "Tools.CheckMermaidSyntax").ShortcutText);
        Assert.Equal("Ctrl+Shift+X", builtIns.Single(c => c.Id == "Plugins.Manage").ShortcutText);
        Assert.Null(builtIns.Single(c => c.Id == "File.Open").ShortcutText);
    }

    [Fact]
    public void CreateBuiltIns_UsesAvailabilityFactory()
    {
        var builtIns = CommandPaletteService.CreateBuiltIns(false, id => id == "File.Save" ? () => false : null);
        Assert.False(CommandPaletteService.CanRun(builtIns.Single(c => c.Id == "File.Save"), out _));
        Assert.True(CommandPaletteService.CanRun(builtIns.Single(c => c.Id == "File.Open"), out _));
    }
}
