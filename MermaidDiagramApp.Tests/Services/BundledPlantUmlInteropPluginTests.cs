using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The PlantUML plugin that ships in <c>bundled-plugins/plantuml-interop</c> (v2.0 spec §7.4, C3, C4, C21): its real
/// plugin.json validates with zero diagnostics through the same parser user plugins go through, every contribution it
/// declares is registered by main.js, main.js has no network/HTML sinks, the linter declares PUML001–PUML006, the
/// host service it calls is known to the request validator, and all three bundled plugins validate cleanly for
/// app 2.0.0. Files are read from disk with host separators (Windows and Linux).
/// </summary>
public class BundledPlantUmlInteropPluginTests
{
    private const string PluginId = "com.mermaiddiagram.plantuml-interop";
    private static readonly SemVersion App200 = new(2, 0, 0);

    private static string PluginFolder => Path.GetDirectoryName(
        FindRepoFile(Path.Combine("MermaidDiagramApp", "bundled-plugins", "plantuml-interop"), "plugin.json"))!;

    private static string BundledRoot => Path.GetDirectoryName(PluginFolder)!;

    private static string ManifestJson => File.ReadAllText(Path.Combine(PluginFolder, "plugin.json"));

    private static string MainJs => File.ReadAllText(Path.Combine(PluginFolder, "main.js"));

    private static PluginManifestValidationResult Parse(PluginSource source = PluginSource.Bundled, SemVersion? app = null) =>
        PluginManifestParser.Parse(ManifestJson, PluginFolder, PhysicalPluginFileSystem.Instance, app ?? App200, source);

    private static PluginManifest Manifest => Parse().Manifest!;

    [Fact]
    public void Manifest_ValidatesWithZeroDiagnostics()
    {
        var result = Parse();
        Assert.True(result.Diagnostics.Count == 0,
            "Diagnostics: " + string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}@{d.JsonPath}: {d.Message}")));
        Assert.True(result.IsValid);
        Assert.True(result.IsCompatible);
    }

    [Fact]
    public void Manifest_UsesTheReservedPrefix_SoItOnlyValidatesAsBundled()
    {
        Assert.Equal(PluginId, Manifest.Id);
        Assert.False(Parse(PluginSource.User).IsValid, "com.mermaiddiagram.* is reserved for bundled plugins");
    }

    [Fact]
    public void Manifest_IsAnOnUseWebPlugin_For200()
    {
        var manifest = Manifest;
        Assert.Equal(PluginTier.Web, manifest.Tier);
        Assert.Equal(PluginActivation.OnUse, manifest.Activation);
        Assert.Equal("main.js", manifest.Entry);
        Assert.Equal(new SemVersion(2, 0, 0), manifest.MinAppVersion);
        Assert.Null(manifest.MaxAppVersion);
        Assert.Null(manifest.Sidecar);
        Assert.Equal(new SemVersion(1, 0, 0), manifest.Version);
        Assert.True(PluginCompatibility.Check(manifest, App200).IsCompatible);
    }

    [Fact]
    public void Manifest_IsIncompatibleWith190()
    {
        var manifest = PluginManifestParser.Parse(ManifestJson, PluginFolder, PhysicalPluginFileSystem.Instance, PluginTestData.App190, PluginSource.Bundled).Manifest!;
        Assert.False(PluginCompatibility.Check(manifest, PluginTestData.App190).IsCompatible);
    }

    [Fact]
    public void Manifest_Literals_MatchTheSpec()
    {
        using var doc = JsonDocument.Parse(ManifestJson);
        var root = doc.RootElement;
        Assert.Equal("../../Assets/plugin-manifest.schema.json", root.GetProperty("$schema").GetString());
        Assert.Equal(1, root.GetProperty("manifestVersion").GetInt32());
        Assert.Equal("2.0.0", root.GetProperty("minAppVersion").GetString());
        Assert.Equal("PlantUML Interop", root.GetProperty("name").GetString());
        Assert.Equal("MermaidDiagram", root.GetProperty("publisher").GetString());
        Assert.Equal("https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PLUGIN_SDK.md", root.GetProperty("homepage").GetString());
        Assert.Equal("icon.svg", root.GetProperty("icon").GetString());
    }

    [Fact]
    public void Manifest_DeclaresTheSevenPermissions_IncludingHostPlantUml()
    {
        Assert.Equal(
            new[] { "document.read", "document.write", "files.import", "files.export", "clipboard.write", "ui.notify", "host.plantuml" }
                .OrderBy(p => p, StringComparer.Ordinal),
            Manifest.Permissions.OrderBy(p => p, StringComparer.Ordinal));
        Assert.Contains(PluginPermissionCatalog.HostPlantUml, Manifest.Permissions);
    }

    [Fact]
    public void Manifest_PermissionsAreAllInTheCatalog()
    {
        foreach (var permission in Manifest.Permissions)
        {
            Assert.True(PluginPermissionCatalog.IsKnown(permission), permission);
        }
    }

    [Fact]
    public void Manifest_Contributions_MatchTheSpec()
    {
        var c = Manifest.Contributes;
        Assert.Equal(new[] { "plantuml" }, c.Importers.Select(i => i.Id));
        Assert.Equal(new[] { "plantuml" }, c.Exporters.Select(e => e.Id));
        Assert.Equal(new[] { "plantuml-compat" }, c.Linters.Select(l => l.Id));
        Assert.Equal(new[] { "copy-plantuml", "paste-plantuml" }, c.Commands.Select(cmd => cmd.Id));
        Assert.Empty(c.Themes);
        Assert.Empty(c.IconPacks);
        Assert.Empty(c.Overlays);
        Assert.Equal(5, c.Count);
    }

    [Fact]
    public void Importer_DeclaresTheFivePlantUmlExtensions_AndSniffs()
    {
        var importer = Manifest.Contributes.Importers[0];
        Assert.Equal(new[] { ".puml", ".plantuml", ".pu", ".iuml", ".wsd" }, importer.Extensions);
        Assert.Equal(PlantUmlHostService.Extensions, importer.Extensions);
        Assert.True(importer.Sniff);
        Assert.False(importer.Binary);
        Assert.Equal("PlantUML Diagram", importer.Label);
    }

    [Fact]
    public void Exporter_WritesPuml_ForTheFiveConvertibleTypes()
    {
        var exporter = Manifest.Contributes.Exporters[0];
        Assert.Equal(".puml", exporter.Extension);
        Assert.Equal(new[] { "flowchart", "sequence", "class", "state", "er" }, exporter.DiagramTypes);
        Assert.False(exporter.Binary);
        foreach (var type in exporter.DiagramTypes) Assert.True(MermaidToPlantUmlConverter.IsSupportedType(type), type);
    }

    [Fact]
    public void Linter_RunsOnCheck_ForEveryType()
    {
        var linter = Manifest.Contributes.Linters[0];
        Assert.Equal(new[] { "*" }, linter.DiagramTypes);
        Assert.Equal(PluginLinterRunOn.Check, linter.RunOn);
        Assert.Equal("PlantUML compatibility", linter.Label);
    }

    [Fact]
    public void Commands_HaveTheSpecTitlesAndWhen()
    {
        var commands = Manifest.Contributes.Commands;
        Assert.Equal(new PluginCommandContribution("copy-plantuml", "Copy as PlantUML", "PlantUML", PluginCommandWhen.Diagram), commands[0]);
        Assert.Equal(new PluginCommandContribution("paste-plantuml", "Convert PlantUML from clipboard text…", "PlantUML", PluginCommandWhen.Always), commands[1]);
    }

    public static IEnumerable<object[]> ContributionRegistrations() => new[]
    {
        new object[] { "registerImporter", "plantuml" },
        new object[] { "registerExporter", "plantuml" },
        new object[] { "registerLinter", "plantuml-compat" },
        new object[] { "registerCommand", "copy-plantuml" },
        new object[] { "registerCommand", "paste-plantuml" }
    };

    [Theory]
    [MemberData(nameof(ContributionRegistrations))]
    public void MainJs_RegistersEachDeclaredContribution(string method, string id)
    {
        Assert.Matches(new Regex(@"mermaidApp\." + method + @"\(\s*'" + Regex.Escape(id) + "'"), MainJs);
    }

    [Fact]
    public void MainJs_RegistersExactlyTheDeclaredIds()
    {
        var c = Manifest.Contributes;
        var declared = c.Importers.Select(i => "registerImporter:" + i.Id)
            .Concat(c.Exporters.Select(e => "registerExporter:" + e.Id))
            .Concat(c.Linters.Select(l => "registerLinter:" + l.Id))
            .Concat(c.Commands.Select(cmd => "registerCommand:" + cmd.Id))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
        var registered = Regex.Matches(MainJs, @"mermaidApp\.(register\w+)\(\s*'([^']+)'")
            .Select(m => m.Groups[1].Value + ":" + m.Groups[2].Value)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(declared, registered);
    }

    [Theory]
    [InlineData("fetch(")]
    [InlineData("XMLHttpRequest")]
    [InlineData("WebSocket")]
    [InlineData("importScripts")]
    [InlineData("eval(")]
    [InlineData("Function(")]
    [InlineData("innerHTML")]
    [InlineData("document.write")]
    [InlineData("localStorage")]
    [InlineData("indexedDB")]
    public void MainJs_HasNoNetworkOrHtmlSinks(string banned)
    {
        Assert.DoesNotContain(banned, MainJs);
    }

    [Fact]
    public void MainJs_IsStrict_AndOnlyInvokesThePlantUmlService()
    {
        var js = MainJs;
        Assert.Contains("'use strict';", js);
        var services = Regex.Matches(js, @"host\.invoke\(\s*'([^']+)'").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Equal(new[] { PlantUmlHostService.ServiceName }, services);
    }

    [Fact]
    public void MainJs_OnlyCallsKnownHostMethods()
    {
        var methods = Regex.Matches(MainJs, @"host\.invoke\(\s*'plantuml'\s*,\s*'([^']+)'").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(methods);
        foreach (var method in methods) Assert.Contains(method, PlantUmlHostService.Methods);
        Assert.Equal(new[] { "detect", "export", "import" }, methods.OrderBy(m => m, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("PUML001")]
    [InlineData("PUML002")]
    [InlineData("PUML003")]
    [InlineData("PUML004")]
    [InlineData("PUML005")]
    [InlineData("PUML006")]
    public void MainJs_LinterEmitsEachRuleCode_AndTheReadmeDocumentsIt(string code)
    {
        Assert.Contains("code: '" + code + "'", MainJs);
        Assert.Contains("`" + code + "`", File.ReadAllText(Path.Combine(PluginFolder, "README.md")));
    }

    [Fact]
    public void MainJs_PasteCommand_UsesTheDocumentApis()
    {
        var js = MainJs;
        Assert.Contains("host.getActiveDocument()", js);
        Assert.Contains("host.openNewDocument(", js);
        Assert.Contains("host.copyText(", js);
        Assert.Contains("host.notify(", js);
    }

    [Theory]
    [InlineData("plugin.json")]
    [InlineData("main.js")]
    [InlineData("README.md")]
    [InlineData("LICENSE")]
    [InlineData("icon.svg")]
    public void PluginFolder_HasFile(string file)
    {
        var path = Path.Combine(PluginFolder, file);
        Assert.True(File.Exists(path), path);
        Assert.True(new FileInfo(path).Length > 0, file + " is empty");
    }

    [Fact]
    public void PluginFolder_HasNoUnexpectedFiles()
    {
        var files = Directory.GetFiles(PluginFolder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(PluginFolder, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.Ordinal);
        Assert.Equal(new[] { "LICENSE", "README.md", "icon.svg", "main.js", "plugin.json" }, files);
    }

    [Fact]
    public void Icon_IsASmallPlainSvg()
    {
        var svg = File.ReadAllText(Path.Combine(PluginFolder, "icon.svg"));
        Assert.StartsWith("<svg", svg.TrimStart());
        Assert.True(svg.Length < 4096);
        foreach (var banned in new[] { "<script", "href", "foreignObject", "<style", "onload" }) Assert.DoesNotContain(banned, svg);
    }

    [Fact]
    public void License_IsMit_AndReadmeNamesThePluginIdAndLimits()
    {
        Assert.Contains("MIT", File.ReadAllText(Path.Combine(PluginFolder, "LICENSE")));
        Assert.Equal("MIT", Manifest.License);
        var readme = File.ReadAllText(Path.Combine(PluginFolder, "README.md"));
        Assert.Contains(PluginId, readme);
        Assert.Contains("!include", readme);
        Assert.Contains("host.plantuml", readme);
    }

    [Fact]
    public void Discovery_ListsTheBundledPlugin_Enabled()
    {
        var descriptor = new PluginDiscoveryService(PhysicalPluginFileSystem.Instance)
            .DiscoverFolder(PluginFolder, PluginSource.Bundled, PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App200);
        Assert.True(descriptor.IsValid, string.Join("; ", descriptor.Diagnostics.Select(d => d.Code + "@" + d.JsonPath)));
        Assert.True(descriptor.IsBundled);
        Assert.Equal(PluginState.Enabled, descriptor.State);
        Assert.Equal(PluginId, descriptor.Key);
        Assert.Equal("plantuml-interop", Path.GetFileName(descriptor.FolderPath.TrimEnd('/', '\\')));
        Assert.Equal("bundled-plugins", Path.GetFileName(BundledRoot));
    }

    [Fact]
    public void Discovery_StoreEdition_KeepsTheWebPluginEnabled()
    {
        var descriptor = new PluginDiscoveryService(PhysicalPluginFileSystem.Instance)
            .DiscoverFolder(PluginFolder, PluginSource.Bundled, PluginStateSnapshot.Empty, PluginTierPolicy.MicrosoftStore, App200);
        Assert.Equal(PluginState.Enabled, descriptor.State);
    }

    [Fact]
    public void HostValidator_KnowsThePlantUmlService()
    {
        Assert.Contains(PlantUmlHostService.ServiceName, PluginHostRequestValidator.DefaultServices);
        Assert.Contains("drawio", PluginHostRequestValidator.DefaultServices);
    }

    [Theory]
    [InlineData("drawio-interop")]
    [InlineData("plantuml-interop")]
    [InlineData("cloud-icons")]
    public void AllThreeBundledPlugins_ValidateWithZeroDiagnostics_For200(string folderName)
    {
        var folder = Path.Combine(BundledRoot, folderName);
        var json = File.ReadAllText(Path.Combine(folder, "plugin.json"));
        var result = PluginManifestParser.Parse(json, folder, PhysicalPluginFileSystem.Instance, App200, PluginSource.Bundled);
        Assert.True(result.Diagnostics.Count == 0,
            folderName + ": " + string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}@{d.JsonPath}: {d.Message}")));
        Assert.True(result.IsValid);
        Assert.True(result.IsCompatible);
    }

    [Fact]
    public void BundledRoot_HasExactlyTheThreePlugins()
    {
        var names = Directory.GetDirectories(BundledRoot)
            .Where(d => File.Exists(Path.Combine(d, "plugin.json")))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(new[] { "cloud-icons", "drawio-interop", "plantuml-interop" }, names);
    }

    [Fact]
    public void OfflineMarketplaceCatalog_ListsThePluginAsBundled()
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(BundledRoot))!;
        var json = File.ReadAllText(Path.Combine(root, "MermaidDiagramApp", "Assets", "marketplace-catalog.json"));
        var entry = MarketplaceRegistryParser.Parse(json).Catalog.Find(PluginId);
        Assert.NotNull(entry);
        Assert.True(entry!.Bundled);
        Assert.Equal("1.0.0", entry.Latest.Version.ToString());
    }

    private static string FindRepoFile(string folder, string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, folder, fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException($"Could not find {folder}/{fileName}");
    }
}
