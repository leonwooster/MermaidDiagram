using System.Text;
using System.Text.Json.Nodes;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.MarketplaceTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Registry validation (spec §7.1, §8.1 "Malicious registry"): caps, ids, SemVer, sha256, URLs, permissions, categories.</summary>
public sealed class MarketplaceRegistryParserTests
{
    private static MarketplaceParseResult ParseEntry(Action<JsonObject> mutate)
    {
        var node = EntryNode();
        mutate(node);
        return MarketplaceRegistryParser.Parse(Registry(node));
    }

    private static JsonObject Latest(JsonObject node) => (JsonObject)node["latest"]!;

    [Fact]
    public void ValidRegistry_ParsesAllFields()
    {
        var result = MarketplaceRegistryParser.Parse(ValidRegistry);

        Assert.True(result.IsUsable);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(1, result.Catalog.RegistryVersion);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), result.Catalog.Generated);
        var entry = Assert.Single(result.Catalog.Plugins);
        Assert.Equal("org.example.c4-export", entry.Id);
        Assert.Equal("C4 Export", entry.Name);
        Assert.Equal("Example", entry.Publisher);
        Assert.Equal(new[] { "exporters" }, entry.Categories);
        Assert.Equal(PluginTier.Web, entry.Tier);
        Assert.Equal(new[] { "document.read", "files.export" }, entry.Permissions);
        Assert.True(entry.Verified);
        Assert.False(entry.Bundled);
        Assert.True(entry.IsDownloadable);
        Assert.Equal(SemVersion.Parse("1.2.0"), entry.Latest.Version);
        Assert.Equal(SemVersion.Parse("2.0.0"), entry.Latest.MinAppVersion);
        Assert.Null(entry.Latest.MaxAppVersion);
        Assert.Equal(Download, entry.Latest.Download);
        Assert.Equal(Sha, entry.Latest.Sha256);
        Assert.Equal(48213, entry.Latest.Size);
        Assert.Equal("2026-12-01", entry.Latest.Released);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("{}")]
    [InlineData("{\"registryVersion\":1}")]
    [InlineData("{\"registryVersion\":1,\"plugins\":{}}")]
    [InlineData("{\"registryVersion\":\"1\",\"plugins\":[]}")]
    [InlineData("{\"registryVersion\":0,\"plugins\":[]}")]
    [InlineData("{\"registryVersion\":2,\"plugins\":[]}")]
    [InlineData("{\"registryVersion\":1,\"plugins\":[],}")]
    [InlineData("{\"registryVersion\":1, /* c */ \"plugins\":[]}")]
    public void MalformedRoot_IsUnusable_AndNeverThrows(string? json)
    {
        var result = MarketplaceRegistryParser.Parse(json);

        Assert.False(result.IsUsable);
        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.IsError);
    }

    [Fact]
    public void EmptyPluginList_IsUsable()
    {
        var result = MarketplaceRegistryParser.Parse("{\"registryVersion\":1,\"plugins\":[]}");
        Assert.True(result.IsUsable);
        Assert.Empty(result.Diagnostics);
        Assert.Null(result.Catalog.Generated);
    }

    [Fact]
    public void OversizedText_IsRefused()
    {
        var padding = new string(' ', MarketplaceRegistryParser.MaxBytes);
        var result = MarketplaceRegistryParser.Parse(ValidRegistry + padding);

        Assert.False(result.IsUsable);
        Assert.Equal("E-TOO-LARGE", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void MultiByteText_IsMeasuredInUtf8Bytes()
    {
        // 400k chars of a 3-byte character = 1.2 MB of UTF-8, fewer than 1M chars.
        var description = new string('€', 400_000);
        var node = EntryNode();
        node["description"] = description;
        var result = MarketplaceRegistryParser.Parse(Registry(node));

        Assert.False(result.IsUsable);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-TOO-LARGE");
    }

    [Fact]
    public void MoreThan500Entries_KeepsFirst500()
    {
        var entries = Enumerable.Range(0, 505).Select(i => (JsonNode)EntryNode("org.example.p" + i)).ToArray();
        var result = MarketplaceRegistryParser.Parse(Registry(entries));

        Assert.True(result.IsUsable);
        Assert.Equal(500, result.Catalog.Plugins.Count);
        Assert.Equal("org.example.p499", result.Catalog.Plugins[^1].Id);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-TOO-MANY");
    }

    [Fact]
    public void DuplicateIds_KeepFirst()
    {
        var first = EntryNode();
        var second = EntryNode(version: "9.0.0");
        var result = MarketplaceRegistryParser.Parse(Registry(first, second));

        var entry = Assert.Single(result.Catalog.Plugins);
        Assert.Equal("1.2.0", entry.Latest.Version.ToString());
        Assert.Contains(result.Diagnostics, d => d.Code == "E-DUPLICATE");
    }

    [Fact]
    public void InvalidEntry_IsDropped_OthersKept_OrderPreserved()
    {
        var bad = EntryNode("org.example.bad");
        Latest(bad)["sha256"] = "XYZ";
        var result = MarketplaceRegistryParser.Parse(Registry(EntryNode("org.example.zeta"), bad, EntryNode("org.example.alpha")));

        Assert.True(result.IsUsable);
        Assert.Equal(new[] { "org.example.zeta", "org.example.alpha" }, result.Catalog.Plugins.Select(p => p.Id));
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("E-SHA256", diagnostic.Code);
        Assert.Equal("$.plugins[1].latest.sha256", diagnostic.JsonPath);
    }

    [Theory]
    [InlineData("Org.Example.Bad")]
    [InlineData("noseparator")]
    [InlineData("a.")]
    [InlineData("ab")]
    [InlineData("org..example")]
    [InlineData("org.example_bad")]
    [InlineData("host.example.thing")]
    [InlineData("mdd.example")]
    [InlineData("org.con.example")]
    [InlineData("com.mermaiddiagram.fake")]
    public void InvalidOrReservedIds_AreDropped(string id)
    {
        var result = ParseEntry(n => n["id"] = id);

        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-ID");
    }

    [Fact]
    public void ReservedPrefix_IsAllowed_OnlyWhenBundled()
    {
        var result = MarketplaceRegistryParser.Parse(Registry(BundledNode("com.mermaiddiagram.cloud-icons")));

        var entry = Assert.Single(result.Catalog.Plugins);
        Assert.True(entry.Bundled);
        Assert.False(entry.IsDownloadable);
        Assert.Null(entry.Latest.Download);
        Assert.Null(entry.Latest.Sha256);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void BundledEntry_WithDownload_IgnoresItWithWarning()
    {
        var node = EntryNode("com.mermaiddiagram.drawio-interop", bundled: true);
        var result = MarketplaceRegistryParser.Parse(Registry(node));

        var entry = Assert.Single(result.Catalog.Plugins);
        Assert.Null(entry.Latest.Download);
        Assert.Null(entry.Latest.Sha256);
        Assert.Contains(result.Diagnostics, d => d.Code == "W-BUNDLED-DOWNLOAD" && !d.IsError);
    }

    [Theory]
    [InlineData("not-a-version")]
    [InlineData("1.2.x")]
    [InlineData("")]
    [InlineData("1.2.3-")]
    public void InvalidVersion_IsDropped(string version)
    {
        var result = ParseEntry(n => Latest(n)["version"] = version);
        Assert.Empty(result.Catalog.Plugins);
    }

    [Theory]
    [InlineData("minAppVersion", "nope")]
    [InlineData("maxAppVersion", "x.y")]
    public void InvalidAppVersionBounds_AreDropped(string property, string value)
    {
        var result = ParseEntry(n => Latest(n)[property] = value);
        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-VERSION");
    }

    [Fact]
    public void MinAboveMax_IsDropped()
    {
        var result = ParseEntry(n => { Latest(n)["minAppVersion"] = "3.0.0"; Latest(n)["maxAppVersion"] = "2.0.0"; });
        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-APP-RANGE");
    }

    [Fact]
    public void MaxAppVersion_IsParsed_AndLeadingVIsAccepted()
    {
        var result = ParseEntry(n => { Latest(n)["version"] = "v1.3.0"; Latest(n)["maxAppVersion"] = "2.9.9"; });
        var entry = Assert.Single(result.Catalog.Plugins);
        Assert.Equal("1.3.0", entry.Latest.Version.ToString());
        Assert.Equal("2.9.9", entry.Latest.MaxAppVersion.ToString());
    }

    [Theory]
    [InlineData("3F2A9C1D4B5E6F708192A3B4C5D6E7F8091A2B3C4D5E6F708192A3B4C5D6E7F8")]
    [InlineData("3f2a9c1d")]
    [InlineData("3f2a9c1d4b5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f8a")]
    [InlineData("zz2a9c1d4b5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f8")]
    [InlineData(" 3f2a9c1d4b5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f")]
    public void BadSha256_IsDropped(string sha)
    {
        var result = ParseEntry(n => Latest(n)["sha256"] = sha);
        Assert.Empty(result.Catalog.Plugins);
    }

    [Theory]
    [InlineData("http://github.com/example/x.zip")]
    [InlineData("https://evil.example.com/x.zip")]
    [InlineData("https://github.com.evil.com/x.zip")]
    [InlineData("https://user:pass@github.com/x.zip")]
    [InlineData("https://github.com:8443/x.zip")]
    [InlineData("ftp://github.com/x.zip")]
    [InlineData("file:///c:/x.zip")]
    [InlineData("/relative/x.zip")]
    [InlineData("javascript:alert(1)")]
    public void DisallowedDownloadUrls_AreDropped(string url)
    {
        var result = ParseEntry(n => Latest(n)["download"] = url);
        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-URL");
    }

    [Theory]
    [InlineData("https://raw.githubusercontent.com/a/b/main/x.zip")]
    [InlineData("https://objects.githubusercontent.com/x.zip")]
    [InlineData("https://release-assets.githubusercontent.com/x.zip")]
    [InlineData("https://GitHub.com/a/b/releases/download/v1/x.zip")]
    public void AllowlistedDownloadHosts_AreAccepted(string url)
    {
        var result = ParseEntry(n => Latest(n)["download"] = url);
        Assert.Single(result.Catalog.Plugins);
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("example.com")]
    public void NonHttpsHomepage_IsDropped(string homepage)
    {
        var result = ParseEntry(n => n["homepage"] = homepage);
        Assert.Empty(result.Catalog.Plugins);
    }

    [Fact]
    public void HttpsHomepage_OnAnyHost_IsAccepted_AndOptional()
    {
        Assert.Single(ParseEntry(n => n["homepage"] = "https://docs.example.org/plugin").Catalog.Plugins);
        var without = ParseEntry(n => n.Remove("homepage"));
        Assert.Null(Assert.Single(without.Catalog.Plugins).Homepage);
    }

    [Theory]
    [InlineData("network.raw")]
    [InlineData("Document.Read")]
    [InlineData("")]
    public void UnknownPermission_IsDropped(string permission)
    {
        var result = ParseEntry(n => n["permissions"] = new JsonArray("document.read", permission));
        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-PERMISSION");
    }

    [Fact]
    public void SidecarOnlyPermission_OnWebTier_IsDropped()
    {
        var result = ParseEntry(n => n["permissions"] = new JsonArray("network.mediated"));
        Assert.Contains(result.Diagnostics, d => d.Code == "E-PERMISSION-TIER");
        Assert.Empty(result.Catalog.Plugins);
    }

    [Fact]
    public void SidecarTier_WithSidecarPermissions_IsAccepted()
    {
        var result = ParseEntry(n => { n["tier"] = "sidecar"; n["permissions"] = new JsonArray("network.mediated", "document.read"); });
        Assert.Equal(PluginTier.Sidecar, Assert.Single(result.Catalog.Plugins).Tier);
    }

    [Fact]
    public void EveryCatalogPermission_ValidForItsTier_IsAccepted()
    {
        var web = PluginPermissionCatalog.All.Where(p => p.AllowsTier(PluginTier.Web)).Select(p => (JsonNode)p.Name).ToArray();
        var result = ParseEntry(n => n["permissions"] = new JsonArray(web));
        Assert.Equal(web.Length, Assert.Single(result.Catalog.Plugins).Permissions.Count);
    }

    [Fact]
    public void DuplicatePermissions_AreCollapsed()
    {
        var result = ParseEntry(n => n["permissions"] = new JsonArray("document.read", "document.read"));
        Assert.Equal(new[] { "document.read" }, Assert.Single(result.Catalog.Plugins).Permissions);
    }

    [Theory]
    [InlineData("Exporters")]
    [InlineData("icon-packs")]
    [InlineData("plugins")]
    public void UnknownCategory_IsDropped(string category)
    {
        var result = ParseEntry(n => n["categories"] = new JsonArray(category));
        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-CATEGORY");
    }

    [Fact]
    public void AllContributionKinds_AreValidCategories()
    {
        var kinds = PluginManifestParser.ContributionKindNames.Select(k => (JsonNode)k).ToArray();
        var result = ParseEntry(n => n["categories"] = new JsonArray(kinds));
        Assert.Equal(PluginManifestParser.ContributionKindNames, Assert.Single(result.Catalog.Plugins).Categories);
    }

    [Theory]
    [InlineData("native")]
    [InlineData("Web")]
    [InlineData("")]
    public void BadTier_IsDropped(string tier)
    {
        var result = ParseEntry(n => n["tier"] = tier);
        Assert.Empty(result.Catalog.Plugins);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("name")]
    [InlineData("publisher")]
    [InlineData("tier")]
    [InlineData("latest")]
    public void MissingRequiredEntryField_IsDropped(string property)
    {
        var result = ParseEntry(n => n.Remove(property));
        Assert.Empty(result.Catalog.Plugins);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("download")]
    [InlineData("sha256")]
    [InlineData("size")]
    public void MissingRequiredReleaseField_IsDropped(string property)
    {
        var result = ParseEntry(n => Latest(n).Remove(property));
        Assert.Empty(result.Catalog.Plugins);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(52_428_801L)]
    public void SizeOutOfRange_IsDropped(long size)
    {
        var result = ParseEntry(n => Latest(n)["size"] = size);
        Assert.Empty(result.Catalog.Plugins);
        Assert.Contains(result.Diagnostics, d => d.Code == "E-SIZE");
    }

    [Fact]
    public void WrongTypes_AreDropped()
    {
        Assert.Empty(ParseEntry(n => n["name"] = 5).Catalog.Plugins);
        Assert.Empty(ParseEntry(n => n["verified"] = "yes").Catalog.Plugins);
        Assert.Empty(ParseEntry(n => n["permissions"] = "document.read").Catalog.Plugins);
        Assert.Empty(ParseEntry(n => n["categories"] = new JsonArray(1)).Catalog.Plugins);
        Assert.Empty(ParseEntry(n => n["latest"] = "1.0.0").Catalog.Plugins);
        Assert.Empty(MarketplaceRegistryParser.Parse("{\"registryVersion\":1,\"plugins\":[5,\"x\",null]}").Catalog.Plugins);
    }

    [Fact]
    public void TooLongOrControlCharText_IsDropped()
    {
        Assert.Empty(ParseEntry(n => n["name"] = new string('n', 101)).Catalog.Plugins);
        Assert.Empty(ParseEntry(n => n["description"] = new string('d', 2001)).Catalog.Plugins);
        Assert.Empty(ParseEntry(n => n["publisher"] = "Bad\u0001Pub").Catalog.Plugins);
    }

    [Fact]
    public void OptionalFields_Default()
    {
        var result = ParseEntry(n => { n.Remove("description"); n.Remove("categories"); n.Remove("verified"); n.Remove("permissions"); Latest(n).Remove("released"); Latest(n).Remove("minAppVersion"); });
        var entry = Assert.Single(result.Catalog.Plugins);
        Assert.Equal(string.Empty, entry.Description);
        Assert.Empty(entry.Categories);
        Assert.Empty(entry.Permissions);
        Assert.False(entry.Verified);
        Assert.Null(entry.Latest.Released);
        Assert.Null(entry.Latest.MinAppVersion);
    }

    [Fact]
    public void BadReleasedOrGenerated_AreWarningsOnly()
    {
        var node = EntryNode();
        Latest(node)["released"] = "yesterday";
        var json = Registry(node).Replace("2027-01-01T00:00:00Z", "soon", StringComparison.Ordinal);
        var result = MarketplaceRegistryParser.Parse(json);

        var entry = Assert.Single(result.Catalog.Plugins);
        Assert.Null(entry.Latest.Released);
        Assert.Null(result.Catalog.Generated);
        Assert.All(result.Diagnostics, d => Assert.False(d.IsError));
        Assert.Contains(result.Diagnostics, d => d.Code == "W-RELEASED");
        Assert.Contains(result.Diagnostics, d => d.Code == "W-GENERATED");
    }

    [Fact]
    public void UnknownProperties_AreIgnored()
    {
        var node = EntryNode();
        node["futureField"] = new JsonObject { ["x"] = 1 };
        Latest(node)["signature"] = "abc";
        var result = MarketplaceRegistryParser.Parse(Registry(node));
        Assert.Single(result.Catalog.Plugins);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void DeepNesting_IsRefusedWithoutThrowing()
    {
        var deep = new StringBuilder("{\"registryVersion\":1,\"plugins\":[],\"x\":");
        for (var i = 0; i < 200; i++) deep.Append('[');
        for (var i = 0; i < 200; i++) deep.Append(']');
        deep.Append('}');
        var result = MarketplaceRegistryParser.Parse(deep.ToString());
        Assert.False(result.IsUsable);
    }

    [Fact]
    public void Parse_IsDeterministic()
    {
        var json = Registry(EntryNode("org.example.b"), EntryNode("org.example.a"));
        var a = MarketplaceRegistryParser.Parse(json);
        var b = MarketplaceRegistryParser.Parse(json);
        Assert.Equal(a.Catalog.Plugins.Select(p => p.Id), b.Catalog.Plugins.Select(p => p.Id));
        Assert.Equal(a.Diagnostics, b.Diagnostics);
    }

    [Fact]
    public void Catalog_Find_IsOrdinal()
    {
        var catalog = MarketplaceRegistryParser.Parse(ValidRegistry).Catalog;
        Assert.NotNull(catalog.Find("org.example.c4-export"));
        Assert.Null(catalog.Find("ORG.EXAMPLE.C4-EXPORT"));
        Assert.Null(catalog.Find(null));
    }

    [Fact]
    public void IsValidSha256_Helper()
    {
        Assert.True(MarketplaceRegistryParser.IsValidSha256(Sha));
        Assert.False(MarketplaceRegistryParser.IsValidSha256(null));
        Assert.False(MarketplaceRegistryParser.IsValidSha256(Sha.ToUpperInvariant()));
    }

    // ---- Shipped catalogs: 0 diagnostics ----

    [Fact]
    public void OfflineCatalogAsset_ParsesWithZeroDiagnostics_AndListsTheBundledPlugins()
    {
        var path = Path.Combine(RepoRoot, "MermaidDiagramApp", "Assets", "marketplace-catalog.json");
        var result = MarketplaceRegistryParser.Parse(File.ReadAllText(path));

        Assert.True(result.IsUsable);
        Assert.Empty(result.Diagnostics);
        var bundled = result.Catalog.Plugins.Where(p => p.Bundled).Select(p => p.Id).ToArray();
        Assert.Equal(new[] { "com.mermaiddiagram.drawio-interop", "com.mermaiddiagram.plantuml-interop", "com.mermaiddiagram.cloud-icons" }, bundled);
        Assert.All(result.Catalog.Plugins.Where(p => p.Bundled), p => Assert.Null(p.Latest.Download));
        var examples = result.Catalog.Plugins.Where(p => !p.Bundled).ToList();
        Assert.InRange(examples.Count, 3, 5);
        Assert.All(examples, p => Assert.True(p.IsDownloadable));
        Assert.All(examples, p => Assert.False(PluginIdRules.IsReservedForBundled(p.Id)));

        var plantuml = result.Catalog.Find("com.mermaiddiagram.plantuml-interop")!;
        Assert.Equal("1.0.0", plantuml.Latest.Version.ToString());
        Assert.Equal(new[] { "document.read", "document.write", "files.import", "files.export", "clipboard.write", "ui.notify", "host.plantuml" }, plantuml.Permissions);
        var icons = result.Catalog.Find("com.mermaiddiagram.cloud-icons")!;
        Assert.Equal("1.0.0", icons.Latest.Version.ToString());
        Assert.Empty(icons.Permissions);
    }

    [Fact]
    public void OfflineCatalogAsset_DrawioEntry_MatchesItsPluginJson()
    {
        var root = RepoRoot;
        var catalog = MarketplaceRegistryParser.Parse(File.ReadAllText(Path.Combine(root, "MermaidDiagramApp", "Assets", "marketplace-catalog.json"))).Catalog;
        var folder = Path.Combine(root, "MermaidDiagramApp", "bundled-plugins", "drawio-interop");
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json")));
        var m = manifest.RootElement;

        var entry = catalog.Find(m.GetProperty("id").GetString())!;
        Assert.Equal(m.GetProperty("name").GetString(), entry.Name);
        Assert.Equal(m.GetProperty("version").GetString(), entry.Latest.Version.ToString());
        Assert.Equal(m.GetProperty("minAppVersion").GetString(), entry.Latest.MinAppVersion.ToString());
        Assert.Equal(m.GetProperty("permissions").EnumerateArray().Select(e => e.GetString()!), entry.Permissions);
        Assert.Equal(m.GetProperty("description").GetString(), entry.Description);
    }

    [Fact]
    public void SampleRegistry_ParsesWithZeroDiagnostics_AndHasNoBundledEntries()
    {
        var path = Path.Combine(RepoRoot, "registry", "v1", "plugins.json");
        var result = MarketplaceRegistryParser.Parse(File.ReadAllText(path));

        Assert.True(result.IsUsable);
        Assert.Empty(result.Diagnostics);
        Assert.NotEmpty(result.Catalog.Plugins);
        Assert.All(result.Catalog.Plugins, p => Assert.False(p.Bundled));
        Assert.All(result.Catalog.Plugins, p => Assert.True(MarketplaceRegistryClient.IsAllowedUrl(p.Latest.Download)));
    }

    // ---- Fuzz ----

    [Property(MaxTest = 300)]
    public bool Fuzz_RandomText_NeverThrows(string? text)
    {
        var result = MarketplaceRegistryParser.Parse(text);
        return result.Catalog != null && result.Diagnostics != null;
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_MutatedValidRegistry_NeverThrows(int seed)
    {
        var random = new Random(seed);
        var chars = ValidRegistry.ToCharArray();
        var edits = random.Next(1, 8);
        for (var i = 0; i < edits; i++)
        {
            chars[random.Next(chars.Length)] = "{}[]\",:0a \\-."[random.Next(13)];
        }
        var result = MarketplaceRegistryParser.Parse(new string(chars));
        return result.Catalog.Plugins.All(p => PluginIdRules.IsValid(p.Id, p.Bundled));
    }

    [Property(MaxTest = 100)]
    public bool Fuzz_RandomFieldValues_NeverYieldInvalidEntries(NonNull<string> id, NonNull<string> url, NonNull<string> sha)
    {
        var node = EntryNode();
        node["id"] = id.Get;
        Latest(node)["download"] = url.Get;
        Latest(node)["sha256"] = sha.Get;
        var result = MarketplaceRegistryParser.Parse(Registry(node));
        return result.Catalog.Plugins.All(p =>
            PluginIdRules.IsValid(p.Id, false) && MarketplaceRegistryClient.IsAllowedUrl(p.Latest.Download) && MarketplaceRegistryParser.IsValidSha256(p.Latest.Sha256));
    }
}
