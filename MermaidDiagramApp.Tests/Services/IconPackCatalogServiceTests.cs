using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class IconPackCatalogServiceTests
{
    internal static IconPack LocalPack(string id, string name, string? folder, params string[] iconNames)
    {
        var icons = iconNames.Select(n => new IconDefinition(id, n, n.ToUpperInvariant(), new[] { "custom", "thing" }, IconCategory.Generic,
            "0 0 24 24", "<path d=\"M0 0h24\" />", "server")).ToList();
        var macros = new List<IconMacro> { new(id, "edge", "Edge stack", "Edge things", "flowchart", "flowchart LR\n    a[\"${label}\"]", new[] { "label" }) };
        return new IconPack(id, name, IconPackKind.LocalFolder, icons, macros, folder);
    }

    private static string Folder(string name) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "packs", name));

    [Fact]
    public void Packs_StartWithBuiltInsInFixedOrder()
    {
        var catalog = new IconPackCatalogService();
        Assert.Equal(new[] { "aws", "gcp", "azure", "k8s", "system" }, catalog.Packs.Select(p => p.Id));
    }

    [Fact]
    public void LocalPacks_FollowBuiltIns_SortedByName()
    {
        var catalog = new IconPackCatalogService();
        Assert.True(catalog.AddOrReplaceLocalPack(LocalPack("local-zeta", "Zeta", Folder("z"), "a")));
        Assert.True(catalog.AddOrReplaceLocalPack(LocalPack("local-alpha", "alpha", Folder("a"), "b")));
        Assert.Equal(new[] { "aws", "gcp", "azure", "k8s", "system", "local-alpha", "local-zeta" }, catalog.Packs.Select(p => p.Id));
    }

    [Fact]
    public void Search_EmptyQuery_ReturnsEverythingInCatalogOrder()
    {
        var catalog = new IconPackCatalogService();
        var all = catalog.Search(null, null);
        Assert.Equal(catalog.Packs.Sum(p => p.Icons.Count), all.Count);
        Assert.Equal("aws:ec2", all[0].Id);
        Assert.Equal("system", all[^1].PackId);
    }

    [Fact]
    public void Search_ExactNameRanksFirst()
    {
        var results = new IconPackCatalogService().Search("lambda", null);
        Assert.Equal("aws:lambda", results[0].Id);
    }

    [Fact]
    public void Search_NamePrefixBeatsWordPrefixBeatsSubstring()
    {
        var results = new IconPackCatalogService().Search("cloud", null).Select(i => i.Id).ToList();
        // name prefix (cloudfront, cloudwatch, cloud-run …) before keyword/title word prefix (vpc: "cloud"? no) and substrings
        var firstNonPrefix = results.FindIndex(id => !id.Split(':')[1].StartsWith("cloud"));
        var lastPrefix = results.FindLastIndex(id => id.Split(':')[1].StartsWith("cloud"));
        Assert.True(firstNonPrefix < 0 || lastPrefix < firstNonPrefix);
        Assert.Contains("aws:cloudfront", results);
    }

    [Fact]
    public void Search_WordPrefix_MatchesTitleAndKeywords()
    {
        var results = new IconPackCatalogService().Search("serverless", null).Select(i => i.Id).ToList();
        Assert.Contains("aws:lambda", results);
        Assert.Contains("gcp:cloud-functions", results);
        Assert.Contains("azure:functions", results);
    }

    [Fact]
    public void Search_Substring_MatchesInsideWords()
    {
        var results = new IconPackCatalogService().Search("ynamo", null).Select(i => i.Id).ToList();
        Assert.Equal(new[] { "aws:dynamodb" }, results);
    }

    [Fact]
    public void Search_IsCaseInsensitive()
    {
        Assert.Equal("aws:lambda", new IconPackCatalogService().Search("LAMBDA", null)[0].Id);
    }

    [Fact]
    public void Search_MultipleTerms_MustAllMatch()
    {
        var results = new IconPackCatalogService().Search("kubernetes azure", null).Select(i => i.Id).ToList();
        Assert.Equal(new[] { "azure:aks" }, results);
    }

    [Fact]
    public void Search_MatchesPackName()
    {
        var results = new IconPackCatalogService().Search("kubernetes", "k8s");
        Assert.Equal(9, results.Count);
    }

    [Theory]
    [InlineData("aws", 14)]
    [InlineData("AWS", 14)]
    [InlineData("gcp", 9)]
    [InlineData("system", 12)]
    [InlineData("nope", 0)]
    public void Search_PackFilter(string filter, int expected)
    {
        Assert.Equal(expected, new IconPackCatalogService().Search(null, filter).Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("all")]
    [InlineData("ALL")]
    [InlineData("  ")]
    public void Search_AllFilters_ReturnEverything(string? filter)
    {
        var catalog = new IconPackCatalogService();
        Assert.Equal(catalog.Packs.Sum(p => p.Icons.Count), catalog.Search(null, filter).Count);
    }

    [Fact]
    public void Search_CustomFilter_ReturnsOnlyLocalPacks()
    {
        var catalog = new IconPackCatalogService();
        Assert.Empty(catalog.Search(null, "custom"));
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("acme"), "api", "db"));
        catalog.AddOrReplaceLocalPack(LocalPack("local-beta", "Beta", Folder("beta"), "x"));
        var results = catalog.Search(null, "custom");
        Assert.Equal(3, results.Count);
        Assert.All(results, i => Assert.StartsWith("local-", i.PackId));
    }

    [Fact]
    public void Search_RespectsMax()
    {
        var catalog = new IconPackCatalogService();
        Assert.Equal(5, catalog.Search(null, null, 5).Count);
        Assert.Empty(catalog.Search(null, null, 0));
        Assert.Empty(catalog.Search(null, null, -3));
    }

    [Fact]
    public void SearchMacros_FiltersAndMatchesDescription()
    {
        var catalog = new IconPackCatalogService();
        Assert.True(catalog.SearchMacros(null, null).Count >= 6);
        Assert.Equal(new[] { "aws:serverless-api", "aws:event-pipeline" }, catalog.SearchMacros(null, "aws").Select(m => m.Id));
        Assert.Contains(catalog.SearchMacros("dynamodb", null), m => m.Id == "aws:serverless-api");
        Assert.Empty(catalog.SearchMacros(null, "custom"));
    }

    [Fact]
    public void SearchMacros_CustomIncludesLocalMacros()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("acme"), "api"));
        Assert.Equal(new[] { "local-acme:edge" }, catalog.SearchMacros(null, "custom").Select(m => m.Id));
        Assert.Equal("local-acme:edge", catalog.FindMacro("local-acme:edge")!.Id);
        Assert.Null(catalog.FindMacro("nope:x"));
    }

    [Theory]
    [InlineData("aws:lambda", true)]
    [InlineData("k8s:pod", true)]
    [InlineData("aws:Lambda", false)]
    [InlineData("aws:../x", false)]
    [InlineData("lambda", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Find_IsExact(string? id, bool found)
    {
        Assert.Equal(found, new IconPackCatalogService().Find(id) != null);
    }

    [Fact]
    public void AddLocalPack_MakesIconsFindable_AndRemoveForgetsThem()
    {
        var catalog = new IconPackCatalogService();
        Assert.True(catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("acme"), "api")));
        Assert.NotNull(catalog.Find("local-acme:api"));
        Assert.True(catalog.RemoveLocalPack("local-acme"));
        Assert.Null(catalog.Find("local-acme:api"));
        Assert.False(catalog.RemoveLocalPack("local-acme"));
    }

    [Fact]
    public void RemoveLocalPack_CannotRemoveBuiltIns()
    {
        var catalog = new IconPackCatalogService();
        Assert.False(catalog.RemoveLocalPack("aws"));
        Assert.False(catalog.RemoveLocalPack(""));
        Assert.Equal(5, catalog.Packs.Count);
    }

    [Fact]
    public void AddLocalPack_SameFolder_Replaces()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("acme"), "api"));
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("acme"), "api", "db"));
        Assert.Equal(6, catalog.Packs.Count);
        Assert.NotNull(catalog.Find("local-acme:db"));
    }

    [Fact]
    public void AddLocalPack_SameSlugDifferentFolder_GetsSuffix()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("one/acme"), "api"));
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("two/acme"), "api"));
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("three/acme"), "api"));
        var ids = catalog.Packs.Where(p => p.Kind == IconPackKind.LocalFolder).Select(p => p.Id).OrderBy(i => i).ToList();
        Assert.Equal(new[] { "local-acme", "local-acme-2", "local-acme-3" }, ids);
        Assert.NotNull(catalog.Find("local-acme-2:api"));
        Assert.Equal("local-acme-2", catalog.Find("local-acme-2:api")!.PackId);
        Assert.Equal("local-acme-2", catalog.FindMacro("local-acme-2:edge")!.PackId);
    }

    [Fact]
    public void AddLocalPack_RescanOfSuffixedFolder_KeepsItsId()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("one/acme"), "api"));
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("two/acme"), "api"));
        catalog.AddOrReplaceLocalPack(LocalPack("local-acme", "Acme", Folder("two/acme"), "api", "extra"));
        Assert.NotNull(catalog.Find("local-acme-2:extra"));
        Assert.Equal(7, catalog.Packs.Count);
    }

    [Fact]
    public void AddLocalPack_SuffixKeepsIdWithin32Characters()
    {
        var catalog = new IconPackCatalogService();
        var id = "local-" + new string('a', 26);
        Assert.True(catalog.AddOrReplaceLocalPack(LocalPack(id, "Long", Folder("l1"), "x")));
        Assert.True(catalog.AddOrReplaceLocalPack(LocalPack(id, "Long", Folder("l2"), "x")));
        Assert.All(catalog.Packs, p => Assert.True(p.Id.Length <= 32));
        Assert.All(catalog.Search(null, "custom"), i => Assert.Matches(IconPackCatalogService.IconIdPattern, i.Id));
    }

    [Theory]
    [InlineData("aws")]
    [InlineData("acme")]
    [InlineData("local-")]
    [InlineData("local-Bad")]
    [InlineData("local-a_b")]
    public void AddLocalPack_RejectsInvalidIds(string id)
    {
        Assert.False(new IconPackCatalogService().AddOrReplaceLocalPack(LocalPack(id, "X", Folder("x"), "a")));
    }

    [Fact]
    public void AddLocalPack_RejectsBuiltInKind()
    {
        var pack = LocalPack("local-x", "X", Folder("x"), "a") with { Kind = IconPackKind.BuiltIn };
        Assert.False(new IconPackCatalogService().AddOrReplaceLocalPack(pack));
    }

    [Fact]
    public void BuildStandaloneSvg_HasNamespaceViewBoxAndSize()
    {
        var catalog = new IconPackCatalogService();
        var icon = catalog.Find("aws:lambda")!;
        var svg = catalog.BuildStandaloneSvg(icon, 48);
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" width=\"48\" height=\"48\">", svg);
        Assert.EndsWith(icon.SvgBody + "</svg>", svg);
        System.Xml.Linq.XDocument.Parse(svg);
    }

    [Theory]
    [InlineData(1, "8")]
    [InlineData(5000, "1024")]
    [InlineData(24, "24")]
    public void BuildStandaloneSvg_ClampsSize(int size, string expected)
    {
        var catalog = new IconPackCatalogService();
        Assert.Contains($"width=\"{expected}\"", catalog.BuildStandaloneSvg(catalog.Find("k8s:pod")!, size));
    }

    [Fact]
    public void BuildStandaloneSvg_ReplacesABadViewBox()
    {
        var catalog = new IconPackCatalogService();
        var icon = catalog.Find("k8s:pod")! with { ViewBox = "0 0 24 24\" onload=\"x" };
        var svg = catalog.BuildStandaloneSvg(icon);
        Assert.Contains("viewBox=\"0 0 24 24\"", svg);
        Assert.DoesNotContain("onload", svg);
    }

    [Fact]
    public async Task ConcurrentReadsDuringSwaps_NeverThrow()
    {
        var catalog = new IconPackCatalogService();
        var errors = 0;
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                catalog.AddOrReplaceLocalPack(LocalPack("local-p" + (i % 7), "P" + i, Folder("p" + (i % 7)), "a", "b"));
                if (i % 3 == 0) catalog.RemoveLocalPack("local-p" + (i % 7));
            }
        });
        var reader = Task.Run(() =>
        {
            for (var i = 0; i < 400; i++)
            {
                try
                {
                    _ = catalog.Search("a", "custom");
                    _ = catalog.Packs.Count;
                    _ = catalog.Find("local-p1:a");
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref errors);
                }
            }
        });
        await Task.WhenAll(writer, reader).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, errors);
    }
}
