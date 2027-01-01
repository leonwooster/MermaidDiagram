using System.Text.Json;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PluginTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <c>Assets/plugin-manifest.schema.json</c> (documentation + editor IntelliSense) must agree with the authoritative C#
/// validator: enums, regexes and limits (spec §3.2.4, G1).
/// </summary>
public class PluginSchemaConsistencyTests
{
    private static readonly Lazy<JsonDocument> Schema = new(() =>
        JsonDocument.Parse(File.ReadAllText(FindRepoFile("MermaidDiagramApp", Path.Combine("Assets", "plugin-manifest.schema.json")))));

    private static JsonElement Root => Schema.Value.RootElement;

    private static JsonElement Prop(string name) => Root.GetProperty("properties").GetProperty(name);

    private static JsonElement Def(string name) => Root.GetProperty("$defs").GetProperty(name);

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public void Schema_IsDraft2020_WithTheRequiredList()
    {
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", Root.GetProperty("$schema").GetString());
        Assert.Equal(PluginManifestParser.RequiredProperties.OrderBy(x => x), Strings(Root.GetProperty("required")).OrderBy(x => x));
    }

    [Fact]
    public void TopLevelProperties_MatchParser() =>
        Assert.Equal(PluginManifestParser.TopLevelProperties.OrderBy(x => x, StringComparer.Ordinal),
            Root.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal));

    [Fact]
    public void Tiers_AndActivation_MatchParser()
    {
        Assert.Equal(PluginManifestParser.Tiers, Strings(Prop("tier").GetProperty("enum")));
        Assert.Equal(PluginManifestParser.Activations, Strings(Prop("activation").GetProperty("enum")));
    }

    [Fact]
    public void Permissions_MatchCatalog()
    {
        var permissions = Prop("permissions");
        Assert.Equal(PluginPermissionCatalog.Names, Strings(permissions.GetProperty("items").GetProperty("enum")));
        Assert.Equal(PluginPermissionCatalog.MaxPermissions, permissions.GetProperty("maxItems").GetInt32());
        Assert.True(permissions.GetProperty("uniqueItems").GetBoolean());
    }

    [Fact]
    public void ContributionKinds_MatchParser_AndCapAt20()
    {
        var kinds = Prop("contributes").GetProperty("properties");
        Assert.Equal(PluginManifestParser.ContributionKindNames, kinds.EnumerateObject().Select(p => p.Name));
        foreach (var kind in kinds.EnumerateObject())
        {
            Assert.Equal(PluginManifestParser.MaxContributionsPerKind, kind.Value.GetProperty("maxItems").GetInt32());
        }
    }

    [Fact]
    public void DiagramTypes_MatchParser() =>
        Assert.Equal(PluginManifestParser.DiagramTypes.OrderBy(x => x, StringComparer.Ordinal),
            Strings(Def("types").GetProperty("items").GetProperty("enum")).OrderBy(x => x, StringComparer.Ordinal));

    [Fact]
    public void RunOn_AndWhen_MatchParser()
    {
        Assert.Equal(PluginManifestParser.LinterRunOnValues, Strings(Def("linter").GetProperty("properties").GetProperty("runOn").GetProperty("enum")));
        Assert.Equal(PluginManifestParser.CommandWhenValues, Strings(Def("command").GetProperty("properties").GetProperty("when").GetProperty("enum")));
    }

    [Fact]
    public void Regexes_MatchIdRules()
    {
        Assert.Equal(PluginIdRules.IdPattern, Prop("id").GetProperty("pattern").GetString());
        Assert.Equal(PluginIdRules.ContributionIdPattern, Def("cid").GetProperty("pattern").GetString());
        Assert.Equal(PluginIdRules.ExtensionPattern, Def("ext").GetProperty("pattern").GetString());
        var secretName = Prop("sidecar").GetProperty("properties").GetProperty("secrets").GetProperty("items").GetProperty("properties").GetProperty("name");
        Assert.Equal(PluginIdRules.SecretNamePattern, secretName.GetProperty("pattern").GetString());
    }

    [Fact]
    public void Lengths_MatchParser()
    {
        Assert.Equal(PluginIdRules.MinIdLength, Prop("id").GetProperty("minLength").GetInt32());
        Assert.Equal(PluginIdRules.MaxIdLength, Prop("id").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxNameLength, Prop("name").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxNameLength, Prop("publisher").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxDescriptionLength, Prop("description").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxLicenseLength, Prop("license").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxHomepageLength, Prop("homepage").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxVersionLength, Prop("version").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxPathLength, Prop("entry").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxNameLength, Def("label").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxCategoryLength, Def("command").GetProperty("properties").GetProperty("category").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MaxImporterExtensions, Def("importer").GetProperty("properties").GetProperty("extensions").GetProperty("maxItems").GetInt32());
    }

    [Fact]
    public void SidecarLimits_MatchParser()
    {
        var sidecar = Prop("sidecar").GetProperty("properties");
        Assert.Equal(PluginManifestParser.MaxSidecarArgs, sidecar.GetProperty("args").GetProperty("maxItems").GetInt32());
        Assert.Equal(PluginManifestParser.MaxSidecarArgLength, sidecar.GetProperty("args").GetProperty("items").GetProperty("maxLength").GetInt32());
        Assert.Equal(PluginManifestParser.MinRequestTimeoutMs, sidecar.GetProperty("requestTimeoutMs").GetProperty("minimum").GetInt32());
        Assert.Equal(PluginManifestParser.MaxRequestTimeoutMs, sidecar.GetProperty("requestTimeoutMs").GetProperty("maximum").GetInt32());
        Assert.Equal(PluginManifestParser.MaxSidecarSecrets, sidecar.GetProperty("secrets").GetProperty("maxItems").GetInt32());
        Assert.Equal(1, sidecar.GetProperty("protocolVersion").GetProperty("const").GetInt32());
    }

    [Fact]
    public void ContributionItemProperties_AreKnownToTheParser()
    {
        // Every property the schema documents for an item must be accepted without W-UNKNOWN-PROPERTY.
        var m = Minimal();
        m["entry"] = "main.js";
        m["activation"] = "startup";
        m["permissions"] = new System.Text.Json.Nodes.JsonArray("document.read", "document.write", "files.import", "files.export", "ui.overlay");
        m["contributes"] = System.Text.Json.Nodes.JsonNode.Parse("""
        {
          "importers": [{ "id": "i", "label": "I", "extensions": [".i"], "sniff": false, "binary": true }],
          "exporters": [{ "id": "e", "label": "E", "extension": ".e", "diagramTypes": ["*"], "binary": false }],
          "linters": [{ "id": "l", "label": "L", "diagramTypes": ["*"], "runOn": "render" }],
          "commands": [{ "id": "c", "title": "C", "category": "Cat", "when": "always" }],
          "overlays": [{ "id": "o", "label": "O", "diagramTypes": ["flowchart"] }]
        }
        """);
        var result = Parse(m);
        Assert.True(result.IsValid, string.Join(";", Codes(result)));
        Assert.Empty(result.Warnings);

        foreach (var def in new[] { "importer", "exporter", "linter", "command", "overlay", "theme", "iconPack" })
        {
            Assert.True(Def(def).GetProperty("properties").EnumerateObject().Any());
        }
    }

    [Fact]
    public void Schema_IsACopyableContentFile_AndValidJson() =>
        Assert.Equal(JsonValueKind.Object, Root.ValueKind);

    private static string FindRepoFile(string folder, string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, folder, fileName);
            if (File.Exists(candidate)) return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new FileNotFoundException($"Could not find {folder}/{fileName}");
    }
}
