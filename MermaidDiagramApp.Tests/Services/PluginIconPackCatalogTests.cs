using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 C1/C2 regressions: plugin icon packs register in <see cref="IconPackCatalogService"/>
/// (<c>AddOrReplacePluginPack</c>), bundled plugins keep readable pack ids
/// (<see cref="PluginIdRules.IconPackId(string, string, PluginSource)"/>), and the local-pack rules are unchanged.
/// </summary>
public class PluginIconPackCatalogTests
{
    private const string Bundled = "com.mermaiddiagram.cloud-icons";

    private static IconPack Pack(string id, string name = "Plugin pack", IconPackKind kind = IconPackKind.LocalFolder, string? folder = null, params string[] icons)
    {
        var names = icons.Length == 0 ? new[] { "alpha", "beta" } : icons;
        var defs = names.Select(n => new IconDefinition(id, n, n, new[] { "k" }, IconCategory.Generic, "0 0 48 48", "<path d=\"M0 0h48\" />", "server")).ToList();
        var macros = new List<IconMacro> { new(id, "stack", "Stack", "A stack", "flowchart", "flowchart LR\n    a[\"${label}\"]", new[] { "label" }) };
        return new IconPack(id, name, kind, defs, macros, folder);
    }

    private static string Folder(string name) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "md200-plugin-packs", name));

    // ---- PluginIdRules.IconPackId 3-arg (C2) ----

    [Theory]
    [InlineData("aws-arch")]
    [InlineData("azure-arch")]
    [InlineData("gcp-arch")]
    [InlineData("ab")]
    [InlineData("a1-2-3")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345")] // 32 chars
    public void IconPackId_BundledReservedPrefix_ReadableId_IsVerbatim(string packId)
    {
        Assert.Equal(packId, PluginIdRules.IconPackId(Bundled, packId, PluginSource.Bundled));
        Assert.True(PluginIdRules.IsReadableBundledIconPackId(Bundled, packId, PluginSource.Bundled));
    }

    [Theory]
    [InlineData("aws")]
    [InlineData("gcp")]
    [InlineData("azure")]
    [InlineData("k8s")]
    [InlineData("system")]
    [InlineData("local-x")]
    [InlineData("local-aws")]
    [InlineData("plg-x")]
    [InlineData("plg-1a2b3c4d")]
    [InlineData("Aws-Arch")]
    [InlineData("1abc")]
    [InlineData("-abc")]
    [InlineData("a")]
    [InlineData("aws_arch")]
    [InlineData("aws arch")]
    [InlineData("aws.arch")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")] // 33 chars
    [InlineData("aws-arch\n")]
    [InlineData("")]
    public void IconPackId_BundledButNotReadable_FallsBackToHash(string packId)
    {
        var result = PluginIdRules.IconPackId(Bundled, packId, PluginSource.Bundled);
        Assert.Equal(PluginIdRules.IconPackId(Bundled, packId), result);
        Assert.Matches("^plg-[0-9a-f]{8}$", result);
    }

    [Theory]
    [InlineData("com.mermaiddiagram.cloud-icons", PluginSource.User)]
    [InlineData("acme.cloud-icons", PluginSource.Bundled)]
    [InlineData("acme.cloud-icons", PluginSource.User)]
    [InlineData("com.mermaiddiagramx.icons", PluginSource.Bundled)]
    [InlineData("org.mermaiddiagram.icons", PluginSource.Bundled)]
    public void IconPackId_NonBundledSourceOrForeignPrefix_IsHashed(string pluginId, PluginSource source)
    {
        var result = PluginIdRules.IconPackId(pluginId, "aws-arch", source);
        Assert.Equal(PluginIdRules.IconPackId(pluginId, "aws-arch"), result);
        Assert.StartsWith("plg-", result);
        Assert.False(PluginIdRules.IsReadableBundledIconPackId(pluginId, "aws-arch", source));
    }

    [Fact]
    public void IconPackId_TwoArg_IsUnchanged()
    {
        // Same formula as v1.9: plg- + first 4 bytes of SHA-256("pluginId/packId") as lowercase hex.
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Bundled + "/aws-arch"));
        Assert.Equal("plg-" + Convert.ToHexString(bytes, 0, 4).ToLowerInvariant(), PluginIdRules.IconPackId(Bundled, "aws-arch"));
    }

    [Fact]
    public void IconPackId_NullInputs_DoNotThrow()
    {
        Assert.StartsWith("plg-", PluginIdRules.IconPackId(null!, null!, PluginSource.Bundled));
        Assert.StartsWith("plg-", PluginIdRules.IconPackId(Bundled, null!, PluginSource.Bundled));
    }

    [Fact]
    public void BuiltInPackIds_AreNeverReadablePluginIds()
    {
        foreach (var id in BuiltInIconPacks.PackOrder)
        {
            Assert.False(PluginIdRules.IsReadableIconPackId(id), id);
            Assert.False(IconPackCatalogService.IsPluginPackId(id), id);
        }
    }

    // ---- AddOrReplacePluginPack (C1) ----

    [Theory]
    [InlineData("plg-1a2b3c4d")]
    [InlineData("plg-00000000")]
    [InlineData("aws-arch")]
    [InlineData("azure-arch")]
    [InlineData("gcp-arch")]
    public void AddOrReplacePluginPack_AcceptsPluginIds(string id)
    {
        var catalog = new IconPackCatalogService();
        Assert.True(catalog.AddOrReplacePluginPack(Pack(id)));
        Assert.Contains(catalog.Packs, p => p.Id == id);
        Assert.NotNull(catalog.Find(id + ":alpha"));
        Assert.NotNull(catalog.FindMacro(id + ":stack"));
    }

    [Theory]
    [InlineData("local-x")]
    [InlineData("local-aws-arch")]
    [InlineData("aws")]
    [InlineData("gcp")]
    [InlineData("azure")]
    [InlineData("k8s")]
    [InlineData("system")]
    [InlineData("plg-x")]
    [InlineData("plg-1A2B3C4D")]
    [InlineData("plg-1a2b3c4")]
    [InlineData("plg-1a2b3c4d5")]
    [InlineData("AWS-ARCH")]
    [InlineData("has space")]
    [InlineData("")]
    public void AddOrReplacePluginPack_RejectsOtherIds(string id)
    {
        var catalog = new IconPackCatalogService();
        var before = catalog.Packs.Count;
        Assert.False(catalog.AddOrReplacePluginPack(Pack(id)));
        Assert.Equal(before, catalog.Packs.Count);
    }

    [Fact]
    public void AddOrReplacePluginPack_RejectsNullBuiltInKindAndMissingLists()
    {
        var catalog = new IconPackCatalogService();
        Assert.False(catalog.AddOrReplacePluginPack(null!));
        Assert.False(catalog.AddOrReplacePluginPack(Pack("aws-arch", kind: IconPackKind.BuiltIn)));
        Assert.False(catalog.AddOrReplacePluginPack(Pack("aws-arch") with { Icons = null! }));
        Assert.False(catalog.AddOrReplacePluginPack(Pack("aws-arch") with { Macros = null! }));
        Assert.False(catalog.AddOrReplacePluginPack(Pack("aws-arch") with { Id = null! }));
    }

    [Fact]
    public void AddOrReplacePluginPack_SameId_Replaces_WithoutSuffix()
    {
        var catalog = new IconPackCatalogService();
        Assert.True(catalog.AddOrReplacePluginPack(Pack("aws-arch", "First", folder: Folder("a"), icons: "one")));
        Assert.True(catalog.AddOrReplacePluginPack(Pack("aws-arch", "Second", folder: Folder("b"), icons: "two")));
        var packs = catalog.Packs.Where(p => p.Id.StartsWith("aws-arch", StringComparison.Ordinal)).ToList();
        Assert.Single(packs);
        Assert.Equal("Second", packs[0].DisplayName);
        Assert.Null(catalog.Find("aws-arch:one"));
        Assert.NotNull(catalog.Find("aws-arch:two"));
    }

    [Fact]
    public void AddOrReplacePluginPack_AlignsIconAndMacroPackIds()
    {
        var catalog = new IconPackCatalogService();
        var stale = Pack("local-cloud") with { Id = "gcp-arch" };
        Assert.True(catalog.AddOrReplacePluginPack(stale));
        var pack = catalog.Packs.Single(p => p.Id == "gcp-arch");
        Assert.All(pack.Icons, i => Assert.Equal("gcp-arch", i.PackId));
        Assert.All(pack.Macros, m => Assert.Equal("gcp-arch", m.PackId));
        Assert.NotNull(catalog.Find("gcp-arch:beta"));
    }

    [Fact]
    public void PluginPacks_ComeAfterBuiltIns_AndMatchTheCustomFilter()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplacePluginPack(Pack("aws-arch", "AWS Architecture (Cloud Architecture Icons)"));
        Assert.Equal(BuiltInIconPacks.PackOrder, catalog.Packs.Take(BuiltInIconPacks.PackOrder.Count).Select(p => p.Id));
        Assert.Equal("aws-arch", catalog.Packs.Last().Id);
        Assert.Contains(catalog.Search("alpha", IconPackCatalogService.CustomFilter), i => i.Id == "aws-arch:alpha");
        Assert.Contains(catalog.Search("alpha", "aws-arch"), i => i.Id == "aws-arch:alpha");
    }

    [Fact]
    public void PluginPack_DoesNotShadowBuiltInIcons()
    {
        var catalog = new IconPackCatalogService();
        var builtInLambda = catalog.Find("aws:lambda");
        Assert.NotNull(builtInLambda);
        catalog.AddOrReplacePluginPack(Pack("aws-arch", icons: "lambda"));
        Assert.Same(builtInLambda, catalog.Find("aws:lambda"));
        Assert.Equal("aws-arch", catalog.Find("aws-arch:lambda")!.PackId);
    }

    [Fact]
    public void RemovePluginPack_RemovesOnlyPluginIds()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplacePluginPack(Pack("plg-1a2b3c4d"));
        catalog.AddOrReplaceLocalPack(Pack("local-mine", folder: Folder("mine")));
        Assert.False(catalog.RemovePluginPack("local-mine"));
        Assert.False(catalog.RemovePluginPack("aws"));
        Assert.False(catalog.RemovePluginPack(null));
        Assert.False(catalog.RemovePluginPack("azure-arch")); // not registered
        Assert.True(catalog.RemovePluginPack("plg-1a2b3c4d"));
        Assert.DoesNotContain(catalog.Packs, p => p.Id == "plg-1a2b3c4d");
        Assert.Contains(catalog.Packs, p => p.Id == "local-mine");
        Assert.Contains(catalog.Packs, p => p.Id == "aws");
    }

    [Fact]
    public void RemoveLocalPack_AlsoRemovesPluginPacks_AsUsedByTheHost()
    {
        // MainWindow.Plugins.cs removes stale plugin packs with RemoveLocalPack(packId).
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplacePluginPack(Pack("aws-arch"));
        Assert.True(catalog.RemoveLocalPack("aws-arch"));
        Assert.Null(catalog.Find("aws-arch:alpha"));
    }

    [Fact]
    public void RetagPluginPack_SetsIdDisplayNameIconsAndMacros()
    {
        var loaded = Pack("local-aws", "aws", folder: Folder("aws"));
        var retagged = IconPackCatalogService.RetagPluginPack(loaded, "aws-arch", "AWS Architecture (Cloud Architecture Icons)");
        Assert.Equal("aws-arch", retagged.Id);
        Assert.Equal("AWS Architecture (Cloud Architecture Icons)", retagged.DisplayName);
        Assert.Equal(IconPackKind.LocalFolder, retagged.Kind);
        Assert.Equal(loaded.SourceFolder, retagged.SourceFolder);
        Assert.All(retagged.Icons, i => Assert.Equal("aws-arch", i.PackId));
        Assert.All(retagged.Macros, m => Assert.Equal("aws-arch", m.PackId));
        Assert.Equal(loaded.Icons.Select(i => i.Name), retagged.Icons.Select(i => i.Name));
    }

    // ---- The v1.9 path the host used (C1 bug) and local-pack rules stay as they were ----

    [Fact]
    public void AddOrReplaceLocalPack_StillRejectsPluginIds_TheC1Bug()
    {
        var catalog = new IconPackCatalogService();
        Assert.False(catalog.AddOrReplaceLocalPack(Pack("plg-1a2b3c4d")));
        Assert.False(catalog.AddOrReplaceLocalPack(Pack("aws-arch")));
        Assert.True(catalog.AddOrReplacePluginPack(Pack("plg-1a2b3c4d")));
    }

    [Fact]
    public void AddOrReplaceLocalPack_Unchanged_AcceptsLocalAndSuffixesCollisions()
    {
        var catalog = new IconPackCatalogService();
        Assert.True(catalog.AddOrReplaceLocalPack(Pack("local-team", folder: Folder("one"))));
        Assert.True(catalog.AddOrReplaceLocalPack(Pack("local-team", folder: Folder("two"))));
        Assert.Contains(catalog.Packs, p => p.Id == "local-team");
        Assert.Contains(catalog.Packs, p => p.Id == "local-team-2");
        Assert.False(catalog.AddOrReplaceLocalPack(Pack("aws")));
        Assert.False(catalog.AddOrReplaceLocalPack(Pack("local-x", kind: IconPackKind.BuiltIn)));
    }

    [Fact]
    public void LocalRescanOfTheSameFolder_DoesNotEvictAPluginPack()
    {
        var folder = Folder("shared");
        var catalog = new IconPackCatalogService();
        Assert.True(catalog.AddOrReplacePluginPack(Pack("aws-arch", folder: folder)));
        Assert.True(catalog.AddOrReplaceLocalPack(Pack("local-shared", folder: folder)));
        Assert.Contains(catalog.Packs, p => p.Id == "aws-arch");
        Assert.Contains(catalog.Packs, p => p.Id == "local-shared");
    }

    [Fact]
    public void PluginAndLocalPacks_Coexist_AndIconMapResolvesPluginIcons()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplacePluginPack(Pack("aws-arch", icons: "lambda"));
        catalog.AddOrReplaceLocalPack(Pack("local-mine", folder: Folder("m"), icons: "thing"));
        var json = catalog.BuildIconMapJson("flowchart LR\n    fn[Fn] --> t[T]\n    %% @icon fn aws-arch:lambda\n    %% @icon t local-mine:thing", isMarkdown: false);
        Assert.Contains("aws-arch:lambda", json);
        Assert.Contains("local-mine:thing", json);
    }

    [Fact]
    public void IconIdPattern_AcceptsReadablePluginIconIds()
    {
        Assert.Matches(IconPackCatalogService.IconIdPattern, "aws-arch:lambda");
        Assert.Matches(IconPackCatalogService.IconIdPattern, "azure-arch:virtual-machine");
        Assert.Matches(IconPackCatalogService.IconIdPattern, "plg-1a2b3c4d:lambda");
    }
}
