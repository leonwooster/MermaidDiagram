using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class ModernDiagramStudioServiceTests
{
    public static IEnumerable<object[]> AllTemplateIds() =>
        ModernDiagramStudioService.GetTemplates().Select(t => new object[] { t.Id });

    [Fact]
    public void Kinds_AreTheSixModernKindsInOrder()
    {
        Assert.Equal(new[]
        {
            StudioDiagramKind.Architecture, StudioDiagramKind.Kanban, StudioDiagramKind.Packet,
            StudioDiagramKind.Block, StudioDiagramKind.Sankey, StudioDiagramKind.Timeline
        }, ModernDiagramStudioService.Kinds);
    }

    [Theory]
    [InlineData(StudioDiagramKind.Architecture, "architecture-beta")]
    [InlineData(StudioDiagramKind.Kanban, "kanban")]
    [InlineData(StudioDiagramKind.Packet, "packet-beta")]
    [InlineData(StudioDiagramKind.Block, "block-beta")]
    [InlineData(StudioDiagramKind.Sankey, "sankey-beta")]
    [InlineData(StudioDiagramKind.Timeline, "timeline")]
    public void HeaderKeywords_AreTheApprovedSpellings(StudioDiagramKind kind, string keyword)
    {
        Assert.Equal(keyword, ModernDiagramStudioService.GetHeaderKeyword(kind));
        Assert.Equal(kind, ModernDiagramStudioService.DetectKind(keyword + "\n"));
    }

    [Fact]
    public void Templates_AtLeastFourteenWithUniqueIds()
    {
        var templates = ModernDiagramStudioService.GetTemplates();
        Assert.True(templates.Count >= 14);
        Assert.Equal(templates.Count, templates.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Templates_HaveTheRequiredIds()
    {
        var ids = ModernDiagramStudioService.GetTemplates().Select(t => t.Id).ToHashSet();
        foreach (var id in new[]
        {
            "arch-cloud-web", "arch-internet-edge", "arch-data-pipeline", "kanban-sprint", "kanban-bug-triage",
            "packet-tcp", "packet-ipv4", "packet-custom", "block-three-tier", "block-grid",
            "sankey-energy", "sankey-budget", "timeline-roadmap", "timeline-history"
        })
        {
            Assert.Contains(id, ids);
        }
    }

    [Fact]
    public void Templates_EveryKindHasAtLeastTwo()
    {
        foreach (var kind in ModernDiagramStudioService.Kinds)
        {
            Assert.True(ModernDiagramStudioService.GetTemplates(kind).Count >= 2, kind.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(AllTemplateIds))]
    public void Template_HeaderDetectedAsItsKind(string id)
    {
        var template = ModernDiagramStudioService.GetTemplate(id)!;
        Assert.Equal(template.Kind, ModernDiagramStudioService.DetectKind(template.Code));

        var blocks = MermaidElementLocator.EnumerateBlocks(template.Code, isMarkdown: false);
        Assert.Single(blocks);
        Assert.Equal(ModernDiagramStudioService.GetLocatorType(template.Kind), blocks[0].Type);

        var markdown = "# Doc\n\n```mermaid\n" + template.Code + "```\n";
        var mdBlocks = MermaidElementLocator.EnumerateBlocks(markdown, isMarkdown: true);
        Assert.Equal(ModernDiagramStudioService.GetLocatorType(template.Kind), Assert.Single(mdBlocks).Type);
    }

    [Theory]
    [MemberData(nameof(AllTemplateIds))]
    public void Template_IsWellFormed(string id)
    {
        var template = ModernDiagramStudioService.GetTemplate(id)!;
        Assert.DoesNotContain('\r', template.Code);
        Assert.DoesNotContain('\t', template.Code);
        Assert.EndsWith("\n", template.Code);
        Assert.StartsWith(ModernDiagramStudioService.GetHeaderKeyword(template.Kind) + "\n", template.Code);
        Assert.False(string.IsNullOrWhiteSpace(template.Title));
        Assert.False(string.IsNullOrWhiteSpace(template.Description));
        Assert.NotEmpty(template.Keywords);
        Assert.DoesNotContain("```", template.Code);
    }

    [Fact]
    public void Reference_ArchCloudWeb_IsExact()
    {
        Assert.Equal(
            "architecture-beta\n    group api(cloud)[API]\n\n    service db(database)[Database] in api\n    service disk1(disk)[Storage] in api\n    service disk2(disk)[Storage] in api\n    service server(server)[Server] in api\n\n    db:L -- R:server\n    disk1:T -- B:server\n    disk2:T -- B:db\n",
            ModernDiagramStudioService.GetTemplate("arch-cloud-web")!.Code);
    }

    [Fact]
    public void Reference_KanbanSprint_IsExact()
    {
        Assert.Equal(
            "kanban\n  todo[To Do]\n    t1[Write v1.7 spec]@{ ticket: MD-101, assigned: 'alex', priority: 'High' }\n    t2[Design Copilot panel]@{ priority: 'Very High' }\n  doing[In Progress]\n    t3[Workspace Explorer]@{ assigned: 'sam' }\n  done[Done]\n    t4[Ship v1.6]\n",
            ModernDiagramStudioService.GetTemplate("kanban-sprint")!.Code);
    }

    [Fact]
    public void Reference_PacketTcp_IsExact()
    {
        Assert.Equal(
            "packet-beta\n0-15: \"Source Port\"\n16-31: \"Destination Port\"\n32-63: \"Sequence Number\"\n64-95: \"Acknowledgment Number\"\n96-99: \"Data Offset\"\n100-105: \"Reserved\"\n106: \"URG\"\n107: \"ACK\"\n108: \"PSH\"\n109: \"RST\"\n110: \"SYN\"\n111: \"FIN\"\n112-127: \"Window\"\n128-143: \"Checksum\"\n144-159: \"Urgent Pointer\"\n160-191: \"(Options and Padding)\"\n192-255: \"Data (variable length)\"\n",
            ModernDiagramStudioService.GetTemplate("packet-tcp")!.Code);
    }

    [Fact]
    public void Reference_BlockThreeTier_IsExact()
    {
        Assert.Equal(
            "block-beta\n  columns 3\n  frontend[\"Frontend\"] space api[\"API\"]\n  space:3\n  db[(\"Database\")] space cache[(\"Cache\")]\n  frontend --> api\n  api --> db\n  api --> cache\n",
            ModernDiagramStudioService.GetTemplate("block-three-tier")!.Code);
    }

    [Fact]
    public void Reference_SankeyEnergy_IsExact()
    {
        Assert.Equal(
            "sankey-beta\nSolar,Grid,120\nWind,Grid,180\nGrid,Homes,160\nGrid,Industry,140\n",
            ModernDiagramStudioService.GetTemplate("sankey-energy")!.Code);
    }

    [Fact]
    public void Reference_TimelineRoadmap_IsExact()
    {
        Assert.Equal(
            "timeline\n    title Product roadmap\n    section 2026\n        Q3 : Discovery : Prototype\n        Q4 : Beta\n    section 2027\n        Q1 : General availability\n        Q2 : Enterprise features\n",
            ModernDiagramStudioService.GetTemplate("timeline-roadmap")!.Code);
    }

    [Fact]
    public void Template_ArchInternetEdge_HasJunction_AndDataPipelineNestsGroups()
    {
        Assert.Contains("\n    junction ", ModernDiagramStudioService.GetTemplate("arch-internet-edge")!.Code);
        Assert.Matches(@"group \w+\(cloud\)\[[^\]]+\] in platform", ModernDiagramStudioService.GetTemplate("arch-data-pipeline")!.Code);
    }

    [Fact]
    public void Templates_FilterByKind()
    {
        var packets = ModernDiagramStudioService.GetTemplates(StudioDiagramKind.Packet);
        Assert.Equal(new[] { "packet-tcp", "packet-ipv4", "packet-custom" }, packets.Select(t => t.Id));
    }

    [Theory]
    [InlineData("TCP", "packet-tcp")]
    [InlineData("roadmap", "timeline-roadmap")]
    [InlineData("JUNCTION", "arch-internet-edge")]
    [InlineData("solar", "sankey-energy")]
    public void Templates_SearchMatchesTitleDescriptionAndKeywords(string query, string expectedId)
    {
        Assert.Contains(ModernDiagramStudioService.GetTemplates(query: query), t => t.Id == expectedId);
    }

    [Fact]
    public void Templates_SearchRequiresEveryTermAndRespectsKind()
    {
        Assert.Equal(new[] { "kanban-bug-triage" }, ModernDiagramStudioService.GetTemplates(query: "bug priority").Select(t => t.Id));
        Assert.Empty(ModernDiagramStudioService.GetTemplates(StudioDiagramKind.Sankey, "tcp"));
        Assert.Empty(ModernDiagramStudioService.GetTemplates(query: "no-such-template-xyz"));
        Assert.Equal(ModernDiagramStudioService.GetTemplates().Count, ModernDiagramStudioService.GetTemplates(query: "   ").Count);
    }

    [Theory]
    [InlineData("%% comment\npacket-beta\n0-7: \"A\"", StudioDiagramKind.Packet)]
    [InlineData("---\ntitle: x\n---\narchitecture-beta\n", StudioDiagramKind.Architecture)]
    [InlineData("block\n  a", StudioDiagramKind.Block)]
    [InlineData("sankey\nA,B,1", StudioDiagramKind.Sankey)]
    [InlineData("architecture\n", StudioDiagramKind.Architecture)]
    [InlineData("packet\n", StudioDiagramKind.Packet)]
    public void DetectKind_UsesLocatorTypes(string code, StudioDiagramKind expected)
    {
        Assert.Equal(expected, ModernDiagramStudioService.DetectKind(code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("flowchart TD\nA-->B")]
    [InlineData("sequenceDiagram\nA->>B: hi")]
    [InlineData("%% only a comment")]
    public void DetectKind_NullForOtherDiagrams(string? code)
    {
        Assert.Null(ModernDiagramStudioService.DetectKind(code));
    }

    [Fact]
    public void Icons_AtLeastFortyWithUniqueIdsAndEveryCategory()
    {
        var icons = ModernDiagramStudioService.GetIcons();
        Assert.True(icons.Count >= 40);
        Assert.Equal(icons.Count, icons.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count());
        foreach (var category in Enum.GetValues<StudioIconCategory>())
        {
            Assert.Contains(icons, i => i.Category == category);
        }
        Assert.All(icons, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.Label));
            Assert.False(string.IsNullOrWhiteSpace(i.Glyph));
            Assert.False(string.IsNullOrWhiteSpace(i.Snippet));
            Assert.NotEmpty(i.Kinds);
        });
    }

    [Fact]
    public void Icons_ArchitectureOffersOnlyTheFiveBuiltIns()
    {
        var arch = ModernDiagramStudioService.GetIcons(category: StudioIconCategory.ArchitectureIcons);
        Assert.Equal(10, arch.Count);
        foreach (var name in new[] { "cloud", "database", "disk", "internet", "server" })
        {
            Assert.Contains(arch, i => i.Snippet.StartsWith("service ") && i.Snippet.Contains($"({name})["));
            Assert.Contains(arch, i => i.Snippet.StartsWith("group ") && i.Snippet.Contains($"({name})["));
        }
        Assert.DoesNotContain(ModernDiagramStudioService.GetIcons(), i => i.Snippet.Contains("logos:"));
    }

    [Fact]
    public void Icons_ArchitectureIdsDoNotClashWithTemplateIds()
    {
        // Mermaid 13 rejects a duplicate service / group id ("already in use by another node"), so an icon
        // inserted into any architecture template must declare a fresh id (Pass 2 Chrome QA found disk1).
        var declared = new System.Text.RegularExpressions.Regex(@"^\s*(?:service|group|junction)\s+([A-Za-z0-9_-]+)", System.Text.RegularExpressions.RegexOptions.Multiline);
        var templateIds = ModernDiagramStudioService.GetTemplates(StudioDiagramKind.Architecture)
            .SelectMany(t => declared.Matches(t.Code).Select(m => m.Groups[1].Value)).ToHashSet();
        foreach (var icon in ModernDiagramStudioService.GetIcons(category: StudioIconCategory.ArchitectureIcons))
        {
            var id = declared.Match(icon.Snippet).Groups[1].Value;
            Assert.False(string.IsNullOrEmpty(id), icon.Id);
            Assert.DoesNotContain(id, templateIds);
        }
    }

    [Theory]
    [InlineData(StudioIconCategory.EdgeDirections, 6)]
    [InlineData(StudioIconCategory.KanbanBadges, 6)]
    [InlineData(StudioIconCategory.BlockShapes, 12)]
    [InlineData(StudioIconCategory.PacketPresets, 4)]
    [InlineData(StudioIconCategory.SankeyRows, 1)]
    [InlineData(StudioIconCategory.TimelineParts, 3)]
    public void Icons_CategoryCounts(StudioIconCategory category, int count)
    {
        Assert.Equal(count, ModernDiagramStudioService.GetIcons(category: category).Count);
    }

    [Fact]
    public void Icons_FilterByKind()
    {
        var kanban = ModernDiagramStudioService.GetIcons(kind: StudioDiagramKind.Kanban);
        Assert.Equal(6, kanban.Count);
        Assert.All(kanban, i => Assert.Equal(StudioIconCategory.KanbanBadges, i.Category));
        Assert.Contains(kanban, i => i.Snippet == "@{ priority: 'Very High' }");
        Assert.Contains(kanban, i => i.Snippet == "@{ ticket: ID-1 }");

        Assert.All(ModernDiagramStudioService.GetIcons(kind: StudioDiagramKind.Architecture),
            i => Assert.Contains(i.Category, new[] { StudioIconCategory.ArchitectureIcons, StudioIconCategory.EdgeDirections }));
    }

    [Fact]
    public void Icons_FilterByQueryAndCategoryCombined()
    {
        Assert.Contains(ModernDiagramStudioService.GetIcons("CYLINDER"), i => i.Snippet == "id[(\"cylinder\")]");
        Assert.Contains(ModernDiagramStudioService.GetIcons("junction"), i => i.Snippet == "junction j1");
        Assert.Empty(ModernDiagramStudioService.GetIcons("cylinder", StudioIconCategory.PacketPresets));
        Assert.Single(ModernDiagramStudioService.GetIcons("database", StudioIconCategory.ArchitectureIcons, StudioDiagramKind.Architecture),
            i => i.Snippet.StartsWith("service"));
        Assert.Empty(ModernDiagramStudioService.GetIcons("database", kind: StudioDiagramKind.Sankey));
    }

    [Fact]
    public void Icons_EdgeAndPacketSnippetsAreThePinnedForms()
    {
        var edges = ModernDiagramStudioService.GetIcons(category: StudioIconCategory.EdgeDirections).Select(i => i.Snippet).ToList();
        Assert.Equal(new[] { "a:R --> L:b", "a:L <-- R:b", "a:B -- T:b", "a:T <--> B:b", "a{group}:R --> L:b{group}", "junction j1" }, edges);
        var packets = ModernDiagramStudioService.GetIcons(category: StudioIconCategory.PacketPresets).Select(i => i.Snippet).ToList();
        Assert.Equal(new[] { "0-7: \"Byte\"", "0-15: \"Word\"", "0-31: \"Dword\"", "+8: \"Next byte\"" }, packets);
    }

    [Fact]
    public void SnippetDefinitions_EveryKindHasSnippetsWithUniqueIds()
    {
        var all = ModernDiagramStudioService.Kinds.SelectMany(ModernDiagramStudioService.GetSnippetDefinitions).ToList();
        Assert.Equal(12, all.Count);
        Assert.Equal(all.Count, all.Select(s => s.Id).Distinct().Count());
        foreach (var kind in ModernDiagramStudioService.Kinds)
        {
            Assert.All(ModernDiagramStudioService.GetSnippetDefinitions(kind), s => Assert.Equal(kind, s.Kind));
        }
    }

    [Fact]
    public void SnippetDefinitions_DefaultsBuildSuccessfully()
    {
        foreach (var definition in ModernDiagramStudioService.Kinds.SelectMany(ModernDiagramStudioService.GetSnippetDefinitions))
        {
            var result = ModernDiagramStudioService.BuildSnippet(definition.Id, new Dictionary<string, string?>());
            Assert.True(result.Success, definition.Id + ": " + result.Error);
            Assert.False(string.IsNullOrWhiteSpace(result.Code));
        }
    }
}
