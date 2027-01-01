using System.Text.RegularExpressions;
using System.Xml.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class BuiltInIconPacksTests
{
    private static readonly IReadOnlyList<IconPack> Packs = BuiltInIconPacks.Packs;
    private static IEnumerable<IconDefinition> AllIcons => Packs.SelectMany(p => p.Icons);

    [Fact]
    public void PackOrder_IsAwsGcpAzureK8sSystem()
    {
        Assert.Equal(new[] { "aws", "gcp", "azure", "k8s", "system" }, Packs.Select(p => p.Id));
        Assert.All(Packs, p => Assert.Equal(IconPackKind.BuiltIn, p.Kind));
        Assert.All(Packs, p => Assert.Null(p.SourceFolder));
    }

    [Theory]
    [InlineData("aws", 14)]
    [InlineData("gcp", 9)]
    [InlineData("azure", 7)]
    [InlineData("k8s", 9)]
    [InlineData("system", 12)]
    public void PackMeetsMinimumCount(string packId, int minimum)
    {
        Assert.True(Packs.Single(p => p.Id == packId).Icons.Count >= minimum);
    }

    [Fact]
    public void AtLeast51IconsInTotal() => Assert.True(AllIcons.Count() >= 51);

    [Theory]
    [InlineData("aws", "ec2,lambda,s3,rds,dynamodb,api-gateway,sqs,sns,cloudfront,ecs,eks,vpc,iam,cloudwatch")]
    [InlineData("gcp", "compute-engine,cloud-run,cloud-storage,cloud-sql,bigquery,pubsub,gke,cloud-functions,cloud-cdn")]
    [InlineData("azure", "app-service,functions,blob-storage,cosmos-db,aks,service-bus,key-vault")]
    [InlineData("k8s", "pod,deployment,service,ingress,configmap,secret,statefulset,cronjob,namespace")]
    [InlineData("system", "client,browser,mobile,load-balancer,cache,queue,database,auth,monitoring,cdn,server,user")]
    public void PackHasTheSpecifiedNames(string packId, string names)
    {
        var actual = Packs.Single(p => p.Id == packId).Icons.Select(i => i.Name).ToHashSet();
        foreach (var name in names.Split(',')) Assert.Contains(name, actual);
    }

    [Fact]
    public void IconIds_AreUnique_AndMatchThePattern()
    {
        var ids = AllIcons.Select(i => i.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches(IconPackCatalogService.IconIdPattern, id));
        Assert.All(AllIcons, i => Assert.Matches("^[a-z0-9][a-z0-9-]{0,63}$", i.Name));
    }

    [Fact]
    public void EveryIcon_HasAtLeastTwoKeywords_AndATitle()
    {
        Assert.All(AllIcons, i => Assert.True(i.Keywords.Count >= 2, i.Id));
        Assert.All(AllIcons, i => Assert.False(string.IsNullOrWhiteSpace(i.Title)));
    }

    [Fact]
    public void EveryFallback_IsAMermaidBuiltInArchitectureIcon()
    {
        var allowed = new[] { "server", "database", "disk", "cloud", "internet" };
        Assert.All(AllIcons, i => Assert.Contains(i.ArchitectureFallback, allowed));
        Assert.All(AllIcons, i => Assert.True(Enum.IsDefined(i.Category)));
    }

    [Fact]
    public void EveryBody_SanitizesToItself()
    {
        var catalog = new IconPackCatalogService();
        foreach (var icon in AllIcons)
        {
            var result = SvgSanitizer.Sanitize(catalog.BuildStandaloneSvg(icon), SvgSanitizeProfile.Icon);
            Assert.True(result.Success, icon.Id);
            Assert.Empty(result.Removed);
            Assert.True(SvgSanitizer.TrySplitIcon(result.Svg, out var viewBox, out var body));
            Assert.Equal(icon.ViewBox, viewBox);
            Assert.Equal(icon.SvgBody, body);
        }
    }

    [Fact]
    public void EveryBody_IsALineGlyphWithAtMostThreePaths()
    {
        foreach (var icon in AllIcons)
        {
            Assert.Equal("0 0 24 24", icon.ViewBox);
            var group = XElement.Parse(icon.SvgBody);
            Assert.Equal("g", group.Name.LocalName);
            Assert.Equal("none", (string?)group.Attribute("fill"));
            Assert.Equal("currentColor", (string?)group.Attribute("stroke"));
            Assert.Equal("1.75", (string?)group.Attribute("stroke-width"));
            var paths = group.Elements().ToList();
            Assert.InRange(paths.Count, 1, 3);
            Assert.All(paths, p => Assert.Equal("path", p.Name.LocalName));
            Assert.All(paths, p => Assert.Matches(@"^M[0-9A-Za-z .,\-]+$", (string)p.Attribute("d")!));
        }
    }

    [Fact]
    public void Bodies_AreDistinctWithinEachPack()
    {
        foreach (var pack in Packs)
        {
            Assert.Equal(pack.Icons.Count, pack.Icons.Select(i => i.SvgBody).Distinct().Count());
        }
    }

    [Fact]
    public void Bodies_StayInsideTheViewBox()
    {
        var number = new Regex(@"-?\d*\.?\d+");
        foreach (var icon in AllIcons)
        {
            // Absolute move-to coordinates are inside 0..24 (a cheap sanity check of the authoring).
            foreach (Match m in Regex.Matches(icon.SvgBody, @"M(?<x>-?\d*\.?\d+)[ ,](?<y>-?\d*\.?\d+)"))
            {
                Assert.InRange(double.Parse(m.Groups["x"].Value, System.Globalization.CultureInfo.InvariantCulture), 0, 24);
                Assert.InRange(double.Parse(m.Groups["y"].Value, System.Globalization.CultureInfo.InvariantCulture), 0, 24);
            }
            Assert.Matches(number, icon.SvgBody);
        }
    }

    [Fact]
    public void AtLeastSixMacros_WithTheSpecifiedIds()
    {
        var ids = Packs.SelectMany(p => p.Macros).Select(m => m.Id).ToList();
        Assert.True(ids.Count >= 6);
        foreach (var id in new[] { "system:three-tier-web", "aws:serverless-api", "aws:event-pipeline", "gcp:cloud-run-service", "azure:web-app-with-db", "k8s:deployment-service-ingress" })
        {
            Assert.Contains(id, ids);
        }
    }

    [Fact]
    public void Macros_DeclareExactlyThePlaceholdersTheyUse()
    {
        foreach (var macro in Packs.SelectMany(p => p.Macros))
        {
            Assert.Equal(macro.Placeholders.OrderBy(p => p), IconPackCatalogService.FindPlaceholders(macro.Template).OrderBy(p => p));
            Assert.Equal("flowchart", macro.DiagramKind);
            Assert.False(string.IsNullOrWhiteSpace(macro.Description));
        }
    }

    [Fact]
    public void Macros_OnlyReferenceKnownIcons()
    {
        var catalog = new IconPackCatalogService();
        foreach (var macro in Packs.SelectMany(p => p.Macros))
        {
            var directives = Regex.Matches(macro.Template, @"%% @icon (\S+) (\S+)");
            Assert.NotEmpty(directives);
            foreach (Match d in directives) Assert.NotNull(catalog.Find(d.Groups[2].Value));
        }
    }

    [Fact]
    public void Macros_ExpandToValidFlowcharts()
    {
        var catalog = new IconPackCatalogService();
        foreach (var macro in Packs.SelectMany(p => p.Macros))
        {
            var values = macro.Placeholders.ToDictionary(p => p, p => "Label " + p);
            var plan = catalog.PlanMacro(string.Empty, false, 1, 1, macro, values);
            Assert.True(plan.Success, macro.Id + ": " + plan.Error);
            var text = MermaidSourceEditService.Apply(string.Empty, plan.Edit!);
            Assert.DoesNotContain("${", text);
            var blocks = MermaidElementLocator.EnumerateBlocks(text, false);
            Assert.Equal("flowchart", blocks.Single().Type);
        }
    }
}
