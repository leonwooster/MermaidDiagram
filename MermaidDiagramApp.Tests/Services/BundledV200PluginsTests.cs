using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The two v2.0 bundled plugins together (spec §9.4): <c>plantuml-interop</c> and <c>cloud-icons</c> validate with zero
/// diagnostics at app 2.0.0, use the reserved prefix, ship their required files and are discovered as Enabled from
/// the real <c>bundled-plugins</c> folder; plantuml's contributions match its <c>main.js</c> registrations; the
/// cloud-icons packs load, are sanitizer-stable and register end to end (C1/C2) through the registry's pack ids; and
/// all 3 bundled plugins are discovered together without a Conflict. Paths use host separators (Windows and Linux).
/// </summary>
public class BundledV200PluginsTests
{
    private static readonly SemVersion App200 = new(2, 0, 0);
    private static readonly SemVersion App190 = new(1, 9, 0);
    private const string PlantUmlId = "com.mermaiddiagram.plantuml-interop";
    private const string CloudIconsId = "com.mermaiddiagram.cloud-icons";

    private static readonly HashSet<string> AllowedSvgElements = new(StringComparer.Ordinal)
    {
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon"
    };

    public static IEnumerable<object[]> V200Plugins() => new[]
    {
        new object[] { "plantuml-interop", PlantUmlId },
        new object[] { "cloud-icons", CloudIconsId }
    };

    public static IEnumerable<object[]> RequiredFiles() => new[]
    {
        new object[] { "plantuml-interop", "plugin.json" },
        new object[] { "plantuml-interop", "main.js" },
        new object[] { "plantuml-interop", "README.md" },
        new object[] { "plantuml-interop", "LICENSE" },
        new object[] { "plantuml-interop", "icon.svg" },
        new object[] { "cloud-icons", "plugin.json" },
        new object[] { "cloud-icons", "README.md" },
        new object[] { "cloud-icons", "LICENSE" },
        new object[] { "cloud-icons", "icon.svg" },
        new object[] { "cloud-icons", Path.Combine("packs", "aws", "pack.json") },
        new object[] { "cloud-icons", Path.Combine("packs", "azure", "pack.json") },
        new object[] { "cloud-icons", Path.Combine("packs", "gcp", "pack.json") }
    };

    public static IEnumerable<object[]> Packs() => new[]
    {
        new object[] { "aws", "aws-arch" },
        new object[] { "azure", "azure-arch" },
        new object[] { "gcp", "gcp-arch" }
    };

    public static IEnumerable<object[]> AllPackSvgs()
    {
        var packs = Path.Combine(PluginFolder("cloud-icons"), "packs");
        foreach (var folder in new[] { "aws", "azure", "gcp" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(packs, folder), "*.svg").OrderBy(f => f, StringComparer.Ordinal))
            {
                yield return new object[] { folder, Path.GetFileName(file) };
            }
        }
    }

    private static string BundledRoot => Path.GetDirectoryName(Path.GetDirectoryName(
        FindRepoFile(Path.Combine("MermaidDiagramApp", "bundled-plugins", "drawio-interop"), "plugin.json"))!)!;

    private static string PluginFolder(string name) => Path.Combine(BundledRoot, name);

    private static PluginManifestValidationResult Parse(string folder, SemVersion app, PluginSource source = PluginSource.Bundled) =>
        PluginManifestParser.Parse(File.ReadAllText(Path.Combine(PluginFolder(folder), "plugin.json")), PluginFolder(folder),
            PhysicalPluginFileSystem.Instance, app, source);

    private static PluginDescriptor Discover(string folder) =>
        new PluginDiscoveryService(PhysicalPluginFileSystem.Instance)
            .DiscoverFolder(PluginFolder(folder), PluginSource.Bundled, PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App200);

    private static IReadOnlyList<PluginDescriptor> DiscoverAll(PluginTierPolicy? policy = null) =>
        new PluginDiscoveryService(PhysicalPluginFileSystem.Instance)
            .Discover(new PluginDiscoveryRoots(BundledRoot, null), PluginStateSnapshot.Empty, policy ?? PluginTierPolicy.Standalone, App200);

    private static string MainJs => File.ReadAllText(Path.Combine(PluginFolder("plantuml-interop"), "main.js"));

    // ---- both plugins ----

    [Theory]
    [MemberData(nameof(V200Plugins))]
    public void Manifest_HasZeroDiagnostics_At200(string folder, string id)
    {
        var result = Parse(folder, App200);
        Assert.True(result.IsValid);
        Assert.True(result.IsCompatible);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(id, result.Manifest!.Id);
    }

    [Theory]
    [MemberData(nameof(V200Plugins))]
    public void Manifest_UsesTheReservedPrefix_AndRequires200(string folder, string id)
    {
        Assert.StartsWith(PluginIdRules.ReservedBundledPrefix, id, StringComparison.Ordinal);
        Assert.False(Parse(folder, App200, PluginSource.User).IsValid, "the reserved prefix must be refused for user plugins");
        Assert.False(Parse(folder, App190).IsCompatible, "minAppVersion 2.0.0 must refuse 1.9.0");
        Assert.Equal(new SemVersion(1, 0, 0), Parse(folder, App200).Manifest!.Version);
    }

    [Theory]
    [MemberData(nameof(V200Plugins))]
    public void Discovery_ListsThePlugin_Enabled_FromTheRealFolder(string folder, string id)
    {
        var descriptor = Discover(folder);
        Assert.Equal(PluginState.Enabled, descriptor.State);
        Assert.Equal(PluginSource.Bundled, descriptor.Source);
        Assert.Equal(id, descriptor.Manifest!.Id);
    }

    [Theory]
    [MemberData(nameof(V200Plugins))]
    public void Discovery_KeepsThePlugin_Enabled_UnderTheStorePolicy(string folder, string id)
    {
        var descriptor = new PluginDiscoveryService(PhysicalPluginFileSystem.Instance)
            .DiscoverFolder(PluginFolder(folder), PluginSource.Bundled, PluginStateSnapshot.Empty, PluginTierPolicy.MicrosoftStore, App200);
        Assert.Equal(PluginState.Enabled, descriptor.State);
        Assert.Equal(id, descriptor.Manifest!.Id);
    }

    [Theory]
    [MemberData(nameof(RequiredFiles))]
    public void PluginFolder_HasRequiredFile(string folder, string file)
    {
        var path = Path.Combine(PluginFolder(folder), file);
        Assert.True(File.Exists(path), path);
        Assert.True(new FileInfo(path).Length > 0, path + " is empty");
    }

    [Theory]
    [MemberData(nameof(V200Plugins))]
    public void PluginIcon_IsSanitizerStable(string folder, string id)
    {
        Assert.NotNull(id);
        var text = File.ReadAllText(Path.Combine(PluginFolder(folder), "icon.svg"));
        var first = SvgSanitizer.Sanitize(text, SvgSanitizeProfile.Icon);
        Assert.True(first.Success, first.Error);
        Assert.Equal(first.Svg, SvgSanitizer.Sanitize(first.Svg, SvgSanitizeProfile.Icon).Svg);
    }

    // ---- plantuml-interop ----

    [Theory]
    [InlineData("registerImporter", "importers")]
    [InlineData("registerExporter", "exporters")]
    [InlineData("registerLinter", "linters")]
    [InlineData("registerCommand", "commands")]
    public void PlantUml_MainJsRegistrations_EqualTheManifestContributions(string method, string contributionKey)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(PluginFolder("plantuml-interop"), "plugin.json")));
        var declared = manifest.RootElement.GetProperty("contributes").GetProperty(contributionKey).EnumerateArray()
            .Select(e => e.GetProperty("id").GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var registered = Regex.Matches(MainJs, "mermaidApp\\." + method + "\\('([^']+)'").Select(m => m.Groups[1].Value)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.NotEmpty(declared);
        Assert.Equal(declared, registered);
    }

    [Theory]
    [InlineData("fetch(")]
    [InlineData("XMLHttpRequest")]
    [InlineData("WebSocket")]
    [InlineData("innerHTML")]
    [InlineData("outerHTML")]
    [InlineData("eval(")]
    [InlineData("Function(")]
    [InlineData("importScripts")]
    [InlineData("document.")]
    [InlineData("localStorage")]
    public void PlantUml_MainJs_HasNoNetworkOrHtmlSinks(string banned)
    {
        Assert.DoesNotContain(banned, MainJs, StringComparison.Ordinal);
    }

    [Fact]
    public void PlantUml_MainJs_InvokesOnlyThePlantUmlService_WithKnownMethods()
    {
        var calls = Regex.Matches(MainJs, @"host\.invoke\('([^']+)',\s*'([^']+)'").Select(m => (Service: m.Groups[1].Value, Method: m.Groups[2].Value)).ToList();
        Assert.NotEmpty(calls);
        Assert.All(calls, c => Assert.Equal(PlantUmlHostService.ServiceName, c.Service));
        Assert.All(calls, c => Assert.Contains(c.Method, PlantUmlHostService.Methods));
        Assert.Equal(PlantUmlHostService.Methods.OrderBy(x => x, StringComparer.Ordinal), calls.Select(c => c.Method).Distinct().OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void PlantUml_Permissions_AreInTheCatalog_AndIncludeHostPlantUml_WhichTheValidatorAllows()
    {
        var manifest = Parse("plantuml-interop", App200).Manifest!;
        Assert.Contains(PluginPermissionCatalog.HostPlantUml, manifest.Permissions);
        Assert.All(manifest.Permissions, p => Assert.NotNull(PluginPermissionCatalog.Find(p)));
        Assert.Contains(PlantUmlHostService.ServiceName, PluginHostRequestValidator.DefaultServices);
    }

    [Fact]
    public void PlantUml_ImporterExtensions_MatchTheHostService()
    {
        var importer = Assert.Single(Parse("plantuml-interop", App200).Manifest!.Contributes.Importers);
        Assert.Equal(PlantUmlHostService.Extensions.OrderBy(x => x, StringComparer.Ordinal), importer.Extensions.OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(importer.Extensions, e => Assert.True(PlantUmlHostService.IsPlantUmlFileName("a" + e)));
    }

    [Fact]
    public void PlantUml_Registry_ExposesTheImporterExporterLinterAndCommands()
    {
        var registry = new PluginRegistry();
        registry.Update(new[] { Discover("plantuml-interop") });
        Assert.Contains(registry.Importers, i => i.PluginId == PlantUmlId && i.Contribution.Id == "plantuml");
        Assert.Contains(registry.Exporters, i => i.PluginId == PlantUmlId && i.Contribution.Id == "plantuml");
        Assert.Contains(registry.Linters, i => i.PluginId == PlantUmlId && i.Contribution.Id == "plantuml-compat");
        Assert.Equal(new[] { "copy-plantuml", "paste-plantuml" }, registry.Commands.Where(c => c.PluginId == PlantUmlId).Select(c => c.Contribution.Id).OrderBy(x => x, StringComparer.Ordinal));
    }

    // ---- cloud-icons ----

    [Theory]
    [MemberData(nameof(Packs))]
    public void CloudIcons_PackLoads_WithAtLeast24UniqueIcons(string folder, string packId)
    {
        var result = new LocalIconPackLoaderService().LoadFolder(Path.Combine(PluginFolder("cloud-icons"), "packs", folder));
        Assert.True(result.Success, result.Error);
        Assert.True(result.Pack!.Icons.Count >= 24, folder + ": " + result.Pack.Icons.Count);
        var names = result.Pack.Icons.Select(i => i.Name).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n => Assert.Matches("^[a-z0-9-]+$", n));
        Assert.NotNull(packId);
    }

    [Theory]
    [MemberData(nameof(AllPackSvgs))]
    public void CloudIcons_Svg_IsSmallSanitizerStableAndPlain(string folder, string file)
    {
        var path = Path.Combine(PluginFolder("cloud-icons"), "packs", folder, file);
        Assert.True(new FileInfo(path).Length <= 4096, file + " is larger than 4 KB");
        var text = File.ReadAllText(path);
        var sanitized = SvgSanitizer.Sanitize(text, SvgSanitizeProfile.Icon);
        Assert.True(sanitized.Success, sanitized.Error);
        Assert.Equal(text, sanitized.Svg);
        var root = XElement.Parse(text);
        Assert.Equal("0 0 48 48", (string?)root.Attribute("viewBox"));
        foreach (var element in root.DescendantsAndSelf())
        {
            Assert.Contains(element.Name.LocalName, AllowedSvgElements);
            Assert.Null(element.Attribute("id"));
            Assert.DoesNotContain(element.Attributes(), a => a.Name.LocalName.Contains("href", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void CloudIcons_RegistryPackIds_AreTheReadableC2Ids()
    {
        var registry = new PluginRegistry();
        registry.Update(new[] { Discover("cloud-icons") });
        var packs = registry.IconPacks.Where(p => p.PluginId == CloudIconsId).ToList();
        Assert.Equal(new[] { "aws-arch", "azure-arch", "gcp-arch" }, packs.Select(p => p.PackId).OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(packs, p => Assert.True(Directory.Exists(p.FolderPath), p.FolderPath));
    }

    [Fact]
    public void CloudIcons_RegistryPacks_RegisterInTheCatalog_EndToEnd_AndBuildAnIconMap()
    {
        // The MainWindow.Plugins pipeline: registry pack → LoadFolder → RetagPluginPack → AddOrReplacePluginPack (C1)
        var registry = new PluginRegistry();
        registry.Update(new[] { Discover("cloud-icons") });
        var catalog = new IconPackCatalogService();
        foreach (var pack in registry.IconPacks)
        {
            var loaded = new LocalIconPackLoaderService().LoadFolder(pack.FolderPath);
            Assert.True(loaded.Success, loaded.Error);
            Assert.True(catalog.AddOrReplacePluginPack(IconPackCatalogService.RetagPluginPack(loaded.Pack!, pack.PackId, pack.DisplayName)), pack.PackId);
        }
        Assert.NotNull(catalog.Find("aws-arch:lambda"));
        Assert.NotNull(catalog.Find("azure-arch:key-vault"));
        Assert.NotNull(catalog.Find("gcp-arch:cloud-run"));
        Assert.Equal("aws", catalog.Find("aws:lambda")!.PackId);

        using var map = JsonDocument.Parse(catalog.BuildIconMapJson("flowchart LR\n    a --> b\n    %% @icon a aws-arch:lambda\n    %% @icon b azure-arch:functions", isMarkdown: false));
        Assert.Equal(2, map.RootElement.GetProperty("nodes").GetArrayLength());
        Assert.True(map.RootElement.GetProperty("icons").TryGetProperty("azure-arch:functions", out _));
    }

    // ---- all 3 bundled plugins ----

    [Fact]
    public void AllThreeBundledPlugins_AreDiscoveredTogether_Enabled_WithoutConflict()
    {
        var all = DiscoverAll();
        var ids = all.Where(d => d.Manifest != null).Select(d => d.Manifest!.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { CloudIconsId, "com.mermaiddiagram.drawio-interop", PlantUmlId }, ids);
        Assert.All(all, d => Assert.Equal(PluginState.Enabled, d.State));
        Assert.DoesNotContain(all, d => d.State == PluginState.Conflict);
    }

    [Fact]
    public void AllThreeBundledPlugins_HaveZeroDiagnostics_At200()
    {
        foreach (var folder in new[] { "drawio-interop", "plantuml-interop", "cloud-icons" })
        {
            var result = Parse(folder, App200);
            Assert.True(result.IsValid && result.IsCompatible, folder);
            Assert.Empty(result.Diagnostics);
        }
    }

    [Fact]
    public void BundledRoot_HasExactlyThreePluginFolders()
    {
        var folders = Directory.GetDirectories(BundledRoot).Where(d => File.Exists(Path.Combine(d, "plugin.json")))
            .Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "cloud-icons", "drawio-interop", "plantuml-interop" }, folders);
    }

    [Fact]
    public void AllThreeBundledPlugins_FeedOneRegistry_WithoutCollisions()
    {
        var registry = new PluginRegistry();
        registry.Update(DiscoverAll());
        Assert.Equal(3, registry.Plugins.Count(p => p.State == PluginState.Enabled));
        Assert.Equal(3, registry.IconPacks.Count);
        var importerKeys = registry.Importers.Select(i => i.Key).ToList();
        Assert.Equal(importerKeys.Count, importerKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(registry.Importers, i => i.PluginId == PlantUmlId);
        Assert.Contains(registry.Importers, i => i.PluginId == "com.mermaiddiagram.drawio-interop");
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
