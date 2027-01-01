using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class IconMapJsonTests
{
    private static JsonElement Map(IconPackCatalogService catalog, string text, bool md = false) =>
        JsonDocument.Parse(catalog.BuildIconMapJson(text, md)).RootElement;

    [Fact]
    public void NoDirectives_GivesEmptyMap()
    {
        var json = new IconPackCatalogService().BuildIconMapJson("flowchart TD\n A --> B\n", false);
        Assert.Equal("{\"icons\":{},\"nodes\":[]}", json);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a diagram at all %% @icon A aws:lambda")]
    public void BadInput_GivesEmptyMap(string? text)
    {
        var json = new IconPackCatalogService().BuildIconMapJson(text, true);
        Assert.Equal("{\"icons\":{},\"nodes\":[]}", json);
    }

    [Fact]
    public void UsedIcons_AndNodes_AreListed()
    {
        var text = "flowchart LR\n  lambda1[Lambda] --> db1\n  %% @icon lambda1 aws:lambda\n  %% @icon db1 aws:rds\n";
        var map = Map(new IconPackCatalogService(), text);
        var icons = map.GetProperty("icons");
        Assert.Equal(2, icons.EnumerateObject().Count());
        Assert.Equal("0 0 24 24", icons.GetProperty("aws:lambda").GetProperty("vb").GetString());
        Assert.StartsWith("<g fill=\"none\"", icons.GetProperty("aws:lambda").GetProperty("body").GetString());
        var nodes = map.GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal(2, nodes.Count);
        Assert.Equal(0, nodes[0].GetProperty("d").GetInt32());
        Assert.Equal("lambda1", nodes[0].GetProperty("id").GetString());
        Assert.Equal("aws:lambda", nodes[0].GetProperty("icon").GetString());
        Assert.Equal("LR", nodes[0].GetProperty("dir").GetString());
    }

    [Fact]
    public void UnknownIcons_AreSkipped_AndSharedIconsListedOnce()
    {
        var text = "flowchart TD\n  A --> B --> C\n  %% @icon A aws:lambda\n  %% @icon B aws:lambda\n  %% @icon C nope:thing\n";
        var map = Map(new IconPackCatalogService(), text);
        Assert.Single(map.GetProperty("icons").EnumerateObject());
        Assert.Equal(2, map.GetProperty("nodes").GetArrayLength());
    }

    [Fact]
    public void MultipleMarkdownDiagrams_UseTheirIndexAndDirection()
    {
        var text = "```mermaid\ngraph TD\n  A\n  %% @icon A k8s:pod\n```\n\n```mermaid\nflowchart RL\n  B\n  %% @icon B k8s:service\n```\n\n```mermaid\narchitecture-beta\n  service s(server)[S]\n  %% @icon s aws:ec2\n```\n";
        var nodes = Map(new IconPackCatalogService(), text, md: true).GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal(3, nodes.Count);
        Assert.Equal((0, "TB"), (nodes[0].GetProperty("d").GetInt32(), nodes[0].GetProperty("dir").GetString()));
        Assert.Equal((1, "RL"), (nodes[1].GetProperty("d").GetInt32(), nodes[1].GetProperty("dir").GetString()));
        Assert.Equal((2, "TB"), (nodes[2].GetProperty("d").GetInt32(), nodes[2].GetProperty("dir").GetString()));
    }

    [Fact]
    public void FirstDirectivePerNodeWins()
    {
        var text = "flowchart TD\n  A\n  %% @icon A aws:s3\n  %% @icon A aws:rds\n";
        var nodes = Map(new IconPackCatalogService(), text).GetProperty("nodes").EnumerateArray().ToList();
        Assert.Single(nodes);
        Assert.Equal("aws:s3", nodes[0].GetProperty("icon").GetString());
    }

    [Fact]
    public void Json_IsSafeToSpliceIntoAScript()
    {
        var catalog = new IconPackCatalogService();
        var text = "flowchart TD\n  A\n  %% @icon A aws:lambda\n";
        var json = catalog.BuildIconMapJson(text, false);
        Assert.DoesNotContain("<", json);
        Assert.DoesNotContain("</script", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\\u003Cg", json);
    }

    [Fact]
    public void LocalPackIcons_AreIncluded()
    {
        var catalog = new IconPackCatalogService();
        catalog.AddOrReplaceLocalPack(IconPackCatalogServiceTests.LocalPack("local-acme", "Acme", Path.GetFullPath(Path.Combine(Path.GetTempPath(), "acme-map")), "api"));
        var map = Map(catalog, "flowchart TD\n  X\n  %% @icon X local-acme:api\n");
        Assert.True(map.GetProperty("icons").TryGetProperty("local-acme:api", out _));
    }

    [Fact]
    public void Output_IsCappedAt512KB()
    {
        var catalog = new IconPackCatalogService();
        var big = "<path d=\"M0 0" + string.Concat(Enumerable.Repeat("h1", 20000)) + "\" />";
        var icons = Enumerable.Range(0, 40).Select(i => new IconDefinition("local-big", "i" + i, "I" + i, new[] { "a", "b" }, IconCategory.Generic, "0 0 24 24", big, "server")).ToList();
        catalog.AddOrReplaceLocalPack(new IconPack("local-big", "Big", IconPackKind.LocalFolder, icons, Array.Empty<IconMacro>(), "/big"));
        var text = "flowchart TD\n" + string.Concat(Enumerable.Range(0, 40).Select(i => $"  N{i}\n  %% @icon N{i} local-big:i{i}\n"));
        var json = catalog.BuildIconMapJson(text, false);
        Assert.True(json.Length <= IconPackCatalogService.MaxIconMapChars);
        var map = JsonDocument.Parse(json).RootElement;
        var count = map.GetProperty("nodes").GetArrayLength();
        Assert.InRange(count, 1, 39);
        Assert.Equal(count, map.GetProperty("icons").EnumerateObject().Count());
    }
}
