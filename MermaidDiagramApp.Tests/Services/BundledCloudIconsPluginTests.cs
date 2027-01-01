using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The declarative cloud-icons plugin that ships in <c>bundled-plugins/cloud-icons</c> (v2.0 spec §7.5, C1, C2, C20):
/// the manifest validates with zero diagnostics, each pack loads through <see cref="LocalIconPackLoaderService"/>
/// with the exact spec icon lists, every SVG is a small, plain, sanitizer-stable original glyph, and the packs
/// register end to end in <see cref="IconPackCatalogService"/> under the readable ids <c>aws-arch</c>,
/// <c>azure-arch</c> and <c>gcp-arch</c>. Files are read from disk with host separators (Windows and Linux).
/// </summary>
public class BundledCloudIconsPluginTests
{
    private const string PluginId = "com.mermaiddiagram.cloud-icons";
    private const string PluginName = "Cloud Architecture Icons";
    private static readonly SemVersion App200 = new(2, 0, 0);

    private static readonly string[] AwsIcons =
    {
        "ec2", "lambda", "ecs", "eks", "fargate", "s3", "ebs", "efs", "rds", "aurora", "dynamodb", "elasticache", "sqs", "sns",
        "eventbridge", "kinesis", "api-gateway", "cloudfront", "route53", "vpc", "elb", "iam", "cognito", "cloudwatch",
        "step-functions", "secrets-manager"
    };

    private static readonly string[] AzureIcons =
    {
        "virtual-machine", "functions", "app-service", "aks", "container-apps", "container-instances", "blob-storage", "files",
        "sql-database", "cosmos-db", "cache-redis", "service-bus", "event-grid", "event-hubs", "api-management", "front-door",
        "cdn", "dns", "vnet", "load-balancer", "application-gateway", "entra-id", "key-vault", "monitor", "logic-apps"
    };

    private static readonly string[] GcpIcons =
    {
        "compute-engine", "cloud-functions", "cloud-run", "gke", "app-engine", "cloud-storage", "persistent-disk", "filestore",
        "cloud-sql", "spanner", "firestore", "bigtable", "memorystore", "pubsub", "eventarc", "api-gateway", "cloud-cdn",
        "cloud-dns", "vpc", "load-balancing", "iam", "secret-manager", "cloud-monitoring", "workflows", "bigquery"
    };

    private static readonly HashSet<string> AllowedElements = new(StringComparer.Ordinal)
    {
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon"
    };

    private static readonly HashSet<string> AllowedAttributes = new(StringComparer.Ordinal)
    {
        "xmlns", "viewBox", "d", "x", "y", "width", "height", "rx", "ry", "cx", "cy", "r", "x1", "y1", "x2", "y2", "points",
        "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin"
    };

    private static string PluginFolder => Path.GetDirectoryName(
        FindRepoFile(Path.Combine("MermaidDiagramApp", "bundled-plugins", "cloud-icons"), "plugin.json"))!;

    private static string ManifestJson => File.ReadAllText(Path.Combine(PluginFolder, "plugin.json"));

    private static PluginManifestValidationResult Parse(PluginSource source = PluginSource.Bundled) =>
        PluginManifestParser.Parse(ManifestJson, PluginFolder, PhysicalPluginFileSystem.Instance, App200, source);

    private static PluginManifest Manifest => Parse().Manifest!;

    public static IEnumerable<object[]> PackFolders() => new[]
    {
        new object[] { "aws", "aws-arch", "AWS Architecture" },
        new object[] { "azure", "azure-arch", "Azure Architecture" },
        new object[] { "gcp", "gcp-arch", "Google Cloud Architecture" }
    };

    private static string[] ExpectedIcons(string folder) => folder switch
    {
        "aws" => AwsIcons,
        "azure" => AzureIcons,
        _ => GcpIcons
    };

    private static string PackPath(string folder) => Path.Combine(PluginFolder, "packs", folder);

    private static IconPackLoadResult Load(string folder) => new LocalIconPackLoaderService().LoadFolder(PackPath(folder));

    public static IEnumerable<object[]> AllSvgFiles()
    {
        var root = Path.Combine(PluginFolder, "packs");
        foreach (var folder in new[] { "aws", "azure", "gcp" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, folder), "*.svg").OrderBy(f => f, StringComparer.Ordinal))
            {
                yield return new object[] { folder + "/" + Path.GetFileName(file) };
            }
        }
    }

    private static string SvgPath(string relative) => Path.Combine(PluginFolder, "packs", relative.Split('/')[0], relative.Split('/')[1]);

    // ---- Manifest ----

    [Fact]
    public void Manifest_ValidatesWithZeroDiagnostics_AtAppVersion200()
    {
        var result = Parse();
        Assert.True(result.Diagnostics.Count == 0,
            "Diagnostics: " + string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}@{d.JsonPath}: {d.Message}")));
        Assert.True(result.IsValid);
        Assert.True(result.IsCompatible);
    }

    [Fact]
    public void Manifest_IsIncompatibleWithApp190()
    {
        var result = PluginManifestParser.Parse(ManifestJson, PluginFolder, PhysicalPluginFileSystem.Instance, new SemVersion(1, 9, 0), PluginSource.Bundled);
        Assert.False(result.IsCompatible);
    }

    [Fact]
    public void Manifest_UsesTheReservedPrefix_SoItOnlyValidatesAsBundled()
    {
        Assert.Equal(PluginId, Manifest.Id);
        Assert.False(Parse(PluginSource.User).IsValid, "com.mermaiddiagram.* is reserved for bundled plugins");
    }

    [Fact]
    public void Manifest_IsDeclarative_NoEntry_NoPermissions()
    {
        var m = Manifest;
        Assert.Equal(PluginName, m.Name);
        Assert.Equal(PluginTier.Web, m.Tier);
        Assert.Equal(PluginActivation.OnUse, m.Activation);
        Assert.Null(m.Entry);
        Assert.Empty(m.Permissions);
        Assert.Equal(new SemVersion(2, 0, 0), m.MinAppVersion);
        Assert.Equal("MIT", m.License);
        Assert.Equal("icon.svg", m.Icon);
        using var doc = JsonDocument.Parse(ManifestJson);
        Assert.False(doc.RootElement.TryGetProperty("entry", out _));
        Assert.Equal("2.0.0", doc.RootElement.GetProperty("minAppVersion").GetString());
        Assert.Equal("1.0.0", doc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public void Manifest_ContributesExactlyTheThreeIconPacks()
    {
        var c = Manifest.Contributes;
        Assert.Equal(new[] { "aws-arch", "azure-arch", "gcp-arch" }, c.IconPacks.Select(p => p.Id));
        Assert.Equal(new[] { "AWS Architecture", "Azure Architecture", "Google Cloud Architecture" }, c.IconPacks.Select(p => p.Label));
        Assert.Equal(new[] { "packs/aws", "packs/azure", "packs/gcp" }, c.IconPacks.Select(p => p.Folder));
        Assert.Empty(c.Importers);
        Assert.Empty(c.Exporters);
        Assert.Empty(c.Linters);
        Assert.Empty(c.Commands);
        Assert.Empty(c.Themes);
        Assert.Empty(c.Overlays);
        Assert.Equal(3, c.Count);
    }

    [Fact]
    public void Discovery_ListsTheBundledPlugin_Enabled()
    {
        var descriptor = new PluginDiscoveryService(PhysicalPluginFileSystem.Instance)
            .DiscoverFolder(PluginFolder, PluginSource.Bundled, PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App200);
        Assert.True(descriptor.IsValid, string.Join("; ", descriptor.Diagnostics.Select(d => d.Code + "@" + d.JsonPath)));
        // Same as drawio-interop: the spec folder name is short, so only the folder-name hint may appear.
        Assert.All(descriptor.Diagnostics, d => Assert.Equal("W-FOLDER-NAME", d.Code));
        Assert.True(descriptor.IsBundled);
        Assert.Equal(PluginState.Enabled, descriptor.State);
        Assert.Equal(PluginId, descriptor.Key);
        Assert.Equal("cloud-icons", Path.GetFileName(descriptor.FolderPath.TrimEnd('/', '\\')));
    }

    [Theory]
    [InlineData("plugin.json")]
    [InlineData("README.md")]
    [InlineData("LICENSE")]
    [InlineData("icon.svg")]
    [InlineData("packs/aws/pack.json")]
    [InlineData("packs/azure/pack.json")]
    [InlineData("packs/gcp/pack.json")]
    public void PluginFolder_HasFile(string file)
    {
        var path = Path.Combine(new[] { PluginFolder }.Concat(file.Split('/')).ToArray());
        Assert.True(File.Exists(path), path);
        Assert.True(new FileInfo(path).Length > 0, file + " is empty");
    }

    [Fact]
    public void PluginFolder_HasNoCode()
    {
        var code = Directory.GetFiles(PluginFolder, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(code);
    }

    [Fact]
    public void License_IsMit_SameTextAsDrawioInterop()
    {
        var license = File.ReadAllText(Path.Combine(PluginFolder, "LICENSE"));
        Assert.StartsWith("MIT License", license);
        var drawio = File.ReadAllText(Path.Combine(Path.GetDirectoryName(PluginFolder)!, "drawio-interop", "LICENSE"));
        Assert.Equal(drawio, license);
    }

    [Fact]
    public void Readme_NamesThePlugin_AndHasATrademarkDisclaimer()
    {
        var readme = File.ReadAllText(Path.Combine(PluginFolder, "README.md"));
        Assert.Contains(PluginId, readme);
        Assert.Contains("Trademark disclaimer", readme);
        Assert.Contains("original", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not", readme);
        Assert.Contains("trademarks of their respective owners", readme);
        foreach (var vendor in new[] { "Amazon", "Microsoft", "Google" }) Assert.Contains(vendor, readme);
        Assert.Contains("aws-arch:lambda", readme);
    }

    [Fact]
    public void PluginIcon_IsSanitizerClean()
    {
        var result = SvgSanitizer.Sanitize(File.ReadAllText(Path.Combine(PluginFolder, "icon.svg")), SvgSanitizeProfile.Icon);
        Assert.True(result.Success, result.Error);
        Assert.Empty(result.Removed);
    }

    // ---- Packs through the real loader ----

    [Theory]
    [MemberData(nameof(PackFolders))]
    public void Pack_LoadsWithoutWarnings_AndHasTheExactSpecIcons(string folder, string packId, string name)
    {
        var result = Load(folder);
        Assert.True(result.Success, result.Error);
        Assert.True(result.Warnings.Count == 0, string.Join("; ", result.Warnings.Select(w => w.RelativePath + ": " + w.Message)));
        var pack = result.Pack!;
        Assert.Equal(name, pack.DisplayName);
        Assert.Equal(IconPackCatalogService.LocalPackPrefix + packId, pack.Id); // the loader's id, re-tagged by the host
        Assert.True(pack.Icons.Count >= 24);
        Assert.Equal(ExpectedIcons(folder), pack.Icons.Select(i => i.Name));
    }

    [Theory]
    [MemberData(nameof(PackFolders))]
    public void Pack_IconNames_AreUniqueAndSlugShaped_AndMatchFileNames(string folder, string packId, string name)
    {
        _ = packId; _ = name;
        var pack = Load(folder).Pack!;
        Assert.Equal(pack.Icons.Count, pack.Icons.Select(i => i.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(pack.Icons, i => Assert.Matches("^[a-z0-9-]+$", i.Name));
        var files = Directory.GetFiles(PackPath(folder), "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(f => f, StringComparer.Ordinal);
        Assert.Equal(ExpectedIcons(folder).OrderBy(f => f, StringComparer.Ordinal), files);
    }

    [Theory]
    [MemberData(nameof(PackFolders))]
    public void Pack_Icons_HaveTitlesKeywordsCategoriesAndFallbacks(string folder, string packId, string name)
    {
        _ = packId; _ = name;
        var pack = Load(folder).Pack!;
        Assert.All(pack.Icons, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.Title));
            Assert.NotEqual(i.Name, i.Title);
            Assert.NotEmpty(i.Keywords);
            Assert.Equal("0 0 48 48", i.ViewBox);
            Assert.Contains(i.ArchitectureFallback, BuiltInIconPacks.ArchitectureFallbacks);
        });
        // The manifest declares real categories (Generic is only the loader's default for unknown values).
        Assert.DoesNotContain(pack.Icons, i => i.Category == IconCategory.Generic);
        Assert.True(pack.Icons.Select(i => i.Category).Distinct().Count() >= 6);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(PackPath(folder), "pack.json")));
        foreach (var icon in doc.RootElement.GetProperty("icons").EnumerateArray())
        {
            Assert.True(Enum.TryParse<IconCategory>(icon.GetProperty("category").GetString(), false, out _));
        }
    }

    [Theory]
    [MemberData(nameof(PackFolders))]
    public void Pack_HasTwoFlowchartMacros_ThatReferenceExistingIcons(string folder, string packId, string name)
    {
        _ = name;
        var pack = Load(folder).Pack!;
        Assert.Equal(2, pack.Macros.Count);
        var iconNames = pack.Icons.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var macro in pack.Macros)
        {
            Assert.Equal("flowchart", macro.DiagramKind);
            Assert.False(string.IsNullOrWhiteSpace(macro.Title));
            Assert.False(string.IsNullOrWhiteSpace(macro.Description));
            Assert.Equal(IconPackCatalogService.FindPlaceholders(macro.Template).OrderBy(p => p, StringComparer.Ordinal),
                macro.Placeholders.OrderBy(p => p, StringComparer.Ordinal));
            var directives = macro.Template.Split('\n')
                .Select(l => IconPackCatalogService.IconDirectiveLine.Match(l)).Where(m => m.Success).ToList();
            Assert.True(directives.Count >= 3, macro.Name);
            foreach (var d in directives)
            {
                var iconId = d.Groups["icon"].Value;
                Assert.StartsWith(packId + ":", iconId);
                Assert.Contains(iconId.Substring(packId.Length + 1), iconNames);
                Assert.Matches(@"\b" + Regex.Escape(d.Groups["id"].Value) + @"\[", macro.Template);
            }
        }
    }

    // ---- SVG rules (C20) ----

    [Fact]
    public void Packs_HaveAtLeast76Svgs()
    {
        Assert.Equal(26 + 25 + 25, AllSvgFiles().Count());
    }

    [Theory]
    [MemberData(nameof(AllSvgFiles))]
    public void Svg_IsSmallPlainAndSanitizerStable(string relative)
    {
        var path = SvgPath(relative);
        Assert.True(new FileInfo(path).Length <= 4096, relative + " is larger than 4 KB");
        var text = File.ReadAllText(path);

        var first = SvgSanitizer.Sanitize(text, SvgSanitizeProfile.Icon);
        Assert.True(first.Success, first.Error);
        Assert.Empty(first.Removed);
        Assert.Equal(text, first.Svg);
        var second = SvgSanitizer.Sanitize(first.Svg, SvgSanitizeProfile.Icon);
        Assert.Equal(first.Svg, second.Svg);

        var root = XElement.Parse(text);
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("0 0 48 48", (string?)root.Attribute("viewBox"));
        foreach (var element in root.DescendantsAndSelf())
        {
            Assert.Contains(element.Name.LocalName, AllowedElements);
            Assert.Equal("http://www.w3.org/2000/svg", element.Name.NamespaceName);
            foreach (var attr in element.Attributes())
            {
                Assert.Contains(attr.Name.LocalName, AllowedAttributes);
                Assert.True(attr.Name.NamespaceName.Length == 0 || attr.IsNamespaceDeclaration, relative + ": " + attr.Name);
            }
            Assert.Null(element.Attribute("id"));
            Assert.Null(element.Attribute("style"));
        }
        foreach (var banned in new[] { "href", "xlink", "<style", "<script", "foreignObject", "filter", "url(", "http:", "https:", "data:", "<!" })
        {
            Assert.DoesNotContain(banned, text.Replace("xmlns=\"http://www.w3.org/2000/svg\"", string.Empty));
        }
    }

    [Theory]
    [MemberData(nameof(PackFolders))]
    public void Pack_UsesOneAccentTile_PerPack(string folder, string packId, string name)
    {
        _ = packId; _ = name;
        var accents = Directory.GetFiles(PackPath(folder), "*.svg")
            .Select(f => XElement.Parse(File.ReadAllText(f)).Elements().First())
            .Select(tile => { Assert.Equal("rect", tile.Name.LocalName); return (string?)tile.Attribute("fill"); })
            .Distinct().ToList();
        Assert.Single(accents);
        Assert.Matches("^#[0-9a-f]{6}$", accents[0]!);
    }

    [Fact]
    public void Packs_UseDistinctAccents()
    {
        var accents = new[] { "aws", "azure", "gcp" }
            .Select(f => (string?)XElement.Parse(File.ReadAllText(Directory.GetFiles(PackPath(f), "*.svg").OrderBy(x => x, StringComparer.Ordinal).First())).Elements().First().Attribute("fill"))
            .ToList();
        Assert.Equal(3, accents.Distinct().Count());
    }

    // ---- C1/C2 end to end ----

    [Fact]
    public void PackIds_ResolveToReadableIds_ThroughThe3ArgIconPackId()
    {
        var ids = Manifest.Contributes.IconPacks.Select(p => PluginIdRules.IconPackId(PluginId, p.Id, PluginSource.Bundled)).ToList();
        Assert.Equal(new[] { "aws-arch", "azure-arch", "gcp-arch" }, ids);
        // A user copy of the same manifest (if it could exist) would get hashed ids.
        Assert.All(Manifest.Contributes.IconPacks, p => Assert.StartsWith("plg-", PluginIdRules.IconPackId(PluginId, p.Id, PluginSource.User)));
    }

    [Fact]
    public void Packs_RegisterInTheCatalog_EndToEnd()
    {
        var catalog = new IconPackCatalogService();
        foreach (var contribution in Manifest.Contributes.IconPacks)
        {
            PluginIdRules.TryNormalizeRelativePath(contribution.Folder, out var segments);
            var folder = Path.Combine(new[] { PluginFolder }.Concat(segments).ToArray());
            var result = new LocalIconPackLoaderService().LoadFolder(folder);
            Assert.True(result.Success, result.Error);
            var packId = PluginIdRules.IconPackId(PluginId, contribution.Id, PluginSource.Bundled);
            var retagged = IconPackCatalogService.RetagPluginPack(result.Pack!, packId, contribution.Label + " (" + PluginName + ")");
            Assert.False(catalog.AddOrReplaceLocalPack(retagged), "the v1.9 path must still refuse plugin ids");
            Assert.True(catalog.AddOrReplacePluginPack(retagged), packId);
        }

        Assert.Equal(new[] { "AWS Architecture (Cloud Architecture Icons)", "Azure Architecture (Cloud Architecture Icons)", "Google Cloud Architecture (Cloud Architecture Icons)" },
            catalog.Packs.Where(p => p.Id.EndsWith("-arch", StringComparison.Ordinal)).Select(p => p.DisplayName));
        Assert.Equal(26 + 25 + 25, catalog.Packs.Where(p => p.Id.EndsWith("-arch", StringComparison.Ordinal)).Sum(p => p.Icons.Count));
        foreach (var id in new[] { "aws-arch:lambda", "aws-arch:secrets-manager", "azure-arch:virtual-machine", "azure-arch:logic-apps", "gcp-arch:bigquery", "gcp-arch:cloud-run" })
        {
            Assert.NotNull(catalog.Find(id));
        }
        Assert.NotNull(catalog.FindMacro("aws-arch:serverless-api"));
        Assert.Equal(6, catalog.SearchMacros(null, IconPackCatalogService.CustomFilter).Count);
        // built-ins are untouched
        Assert.Equal("aws", catalog.Find("aws:lambda")!.PackId);

        var map = catalog.BuildIconMapJson("flowchart LR\n    fn[Fn] --> db[(Db)]\n    %% @icon fn aws-arch:lambda\n    %% @icon db gcp-arch:spanner", isMarkdown: false);
        using var doc = JsonDocument.Parse(map);
        var icons = doc.RootElement.GetProperty("icons");
        Assert.Equal("0 0 48 48", icons.GetProperty("aws-arch:lambda").GetProperty("vb").GetString());
        Assert.True(icons.TryGetProperty("gcp-arch:spanner", out _));
        Assert.Equal(2, doc.RootElement.GetProperty("nodes").GetArrayLength());
    }

    [Fact]
    public void Macros_ExpandThroughThePlanner()
    {
        var catalog = new IconPackCatalogService();
        var pack = IconPackCatalogService.RetagPluginPack(Load("aws").Pack!, "aws-arch", "AWS Architecture (Cloud Architecture Icons)");
        Assert.True(catalog.AddOrReplacePluginPack(pack));
        var macro = catalog.FindMacro("aws-arch:serverless-api")!;
        var values = macro.Placeholders.ToDictionary(p => p, p => "Value " + p, StringComparer.Ordinal);
        var plan = catalog.PlanMacro(string.Empty, false, 1, 1, macro, values);
        Assert.True(plan.Success, plan.Error);
        Assert.NotNull(plan.Edit);
        Assert.Contains(plan.Edit!.NewLines, l => l.Contains("%% @icon fn aws-arch:lambda", StringComparison.Ordinal));
        Assert.Contains(plan.Edit.NewLines, l => l.Contains("Value api", StringComparison.Ordinal));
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
