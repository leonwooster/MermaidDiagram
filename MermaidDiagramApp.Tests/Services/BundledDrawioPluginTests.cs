using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The draw.io plugin that ships in <c>bundled-plugins/drawio-interop</c> (spec §3.2.1, §10.2): its real
/// plugin.json validates with zero diagnostics through the same parser user plugins go through, every
/// contribution it declares is registered by main.js, and the files a plugin folder needs exist. The
/// folder is read from disk with <see cref="PhysicalPluginFileSystem"/>, so paths use the host's own
/// separator on Windows and Linux alike.
/// </summary>
public class BundledDrawioPluginTests
{
    private const string PluginId = "com.mermaiddiagram.drawio-interop";

    private static string PluginFolder => Path.GetDirectoryName(
        FindRepoFile(Path.Combine("MermaidDiagramApp", "bundled-plugins", "drawio-interop"), "plugin.json"))!;

    private static string ManifestJson => File.ReadAllText(Path.Combine(PluginFolder, "plugin.json"));

    private static string MainJs => File.ReadAllText(Path.Combine(PluginFolder, "main.js"));

    private static PluginManifestValidationResult Parse(PluginSource source = PluginSource.Bundled) =>
        PluginManifestParser.Parse(ManifestJson, PluginFolder, PhysicalPluginFileSystem.Instance, PluginTestData.App190, source);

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
    public void Manifest_IsAnOnUseWebPlugin_ForThisAppVersion()
    {
        var manifest = Manifest;
        Assert.Equal(PluginTier.Web, manifest.Tier);
        Assert.Equal(PluginActivation.OnUse, manifest.Activation);
        Assert.Equal("main.js", manifest.Entry);
        Assert.Equal(new SemVersion(1, 9, 0), manifest.MinAppVersion);
        Assert.Null(manifest.MaxAppVersion);
        Assert.Null(manifest.Sidecar);
        Assert.True(PluginCompatibility.Check(manifest, PluginTestData.App190).IsCompatible);
    }

    [Fact]
    public void Manifest_MinAppVersionLiteral_Is_1_9_0()
    {
        using var doc = JsonDocument.Parse(ManifestJson);
        Assert.Equal("1.9.0", doc.RootElement.GetProperty("minAppVersion").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("manifestVersion").GetInt32());
    }

    [Fact]
    public void Manifest_DeclaresTheSevenPermissions()
    {
        Assert.Equal(
            new[] { "document.read", "document.write", "files.import", "files.export", "clipboard.write", "ui.notify", "host.drawio" }
                .OrderBy(p => p, StringComparer.Ordinal),
            Manifest.Permissions.OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public void Manifest_Contributions_MatchTheSpec()
    {
        var c = Manifest.Contributes;
        Assert.Equal(new[] { "drawio" }, c.Importers.Select(i => i.Id));
        Assert.Equal(new[] { "drawio", "drawio-svg" }, c.Exporters.Select(e => e.Id));
        Assert.Equal(new[] { "drawio-compat" }, c.Linters.Select(l => l.Id));
        Assert.Equal(new[] { "open-desktop", "open-web", "reimport", "copy-xml" }, c.Commands.Select(cmd => cmd.Id));
        Assert.Empty(c.Themes);
        Assert.Empty(c.IconPacks);
        Assert.Empty(c.Overlays);
        Assert.Equal(8, c.Count);

        Assert.Equal(new[] { ".drawio", ".drawio.xml", ".drawio.svg", ".xml" }, c.Importers[0].Extensions);
        Assert.True(c.Importers[0].Sniff);
        Assert.Equal(".drawio", c.Exporters[0].Extension);
        Assert.Equal(".drawio.svg", c.Exporters[1].Extension);
    }

    [Fact]
    public void Manifest_HasTheSameContributionsAsTheTestFixture()
    {
        // PluginTestData.DrawioManifest is the §3.2.1 text; the shipped file only adds "$schema" and "icon"
        var fixture = PluginManifestParser.Parse(PluginTestData.DrawioManifest, PluginFolder, PhysicalPluginFileSystem.Instance,
            PluginTestData.App190, PluginSource.Bundled).Manifest!;
        var shipped = Manifest;
        Assert.Equal(fixture.Id, shipped.Id);
        Assert.Equal(fixture.Version, shipped.Version);
        Assert.Equal(fixture.Permissions, shipped.Permissions);
        Assert.Equal(fixture.Contributes.Importers, shipped.Contributes.Importers, new JsonEquality<PluginImporterContribution>());
        Assert.Equal(fixture.Contributes.Commands, shipped.Contributes.Commands);
        Assert.Equal("icon.svg", shipped.Icon);
    }

    public static IEnumerable<object[]> ContributionRegistrations() => new[]
    {
        new object[] { "registerImporter", "drawio" },
        new object[] { "registerExporter", "drawio" },
        new object[] { "registerExporter", "drawio-svg" },
        new object[] { "registerLinter", "drawio-compat" },
        new object[] { "registerCommand", "open-desktop" },
        new object[] { "registerCommand", "open-web" },
        new object[] { "registerCommand", "reimport" },
        new object[] { "registerCommand", "copy-xml" }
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

    [Fact]
    public void MainJs_HasNoNetworkOrHtmlSinks()
    {
        var js = MainJs;
        foreach (var banned in new[] { "fetch(", "XMLHttpRequest", "WebSocket", "importScripts", "eval(", "new Function(", "innerHTML", "document.write" })
        {
            Assert.DoesNotContain(banned, js);
        }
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
    public void License_IsMit_AndReadmeNamesThePluginId()
    {
        Assert.Contains("MIT", File.ReadAllText(Path.Combine(PluginFolder, "LICENSE")));
        Assert.Equal("MIT", Manifest.License);
        Assert.Contains(PluginId, File.ReadAllText(Path.Combine(PluginFolder, "README.md")));
    }

    [Fact]
    public void Discovery_ListsTheBundledPlugin_Enabled()
    {
        var bundledRoot = Path.GetDirectoryName(PluginFolder)!;
        var descriptor = new PluginDiscoveryService(PhysicalPluginFileSystem.Instance)
            .DiscoverFolder(PluginFolder, PluginSource.Bundled, PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, PluginTestData.App190);
        Assert.True(descriptor.IsValid, string.Join("; ", descriptor.Diagnostics.Select(d => d.Code + "@" + d.JsonPath)));
        Assert.True(descriptor.IsBundled);
        Assert.Equal(PluginState.Enabled, descriptor.State);
        Assert.Equal(PluginId, descriptor.Key);
        Assert.Equal("drawio-interop", Path.GetFileName(descriptor.FolderPath.TrimEnd('/', '\\')));
        Assert.Equal("bundled-plugins", Path.GetFileName(bundledRoot));
    }

    private sealed class JsonEquality<T> : IEqualityComparer<T>
    {
        public bool Equals(T? x, T? y) => JsonSerializer.Serialize(x) == JsonSerializer.Serialize(y);

        public int GetHashCode(T obj) => JsonSerializer.Serialize(obj).GetHashCode();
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
