using System.Text.Json;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary><see cref="SubDiagramNavigationService.BuildDrillMapJson"/>: shape, states, titles, no paths, escaping.</summary>
public class DrillMapJsonTests
{
    private const string Root = "/ws";
    private const string Active = "/ws/system.mmd";

    private static string N(string path) => Path.GetFullPath(path);

    private static SubDiagramNavigationService Service(params string[] existing)
    {
        var set = new HashSet<string>(existing.Concat(existing.Select(N)), StringComparer.Ordinal);
        return new SubDiagramNavigationService(new CrossFileLinkResolverService(p => set.Contains(p), _ => null, StringComparison.Ordinal), _ => null);
    }

    private static JsonElement[] Build(SubDiagramNavigationService service, string text, bool isMarkdown = false, string? active = Active) =>
        JsonDocument.Parse(service.BuildDrillMapJson(text, isMarkdown, active, Root)).RootElement.EnumerateArray().ToArray();

    [Fact]
    public void SpecShape_IsCompactCamelCase()
    {
        var json = Service("/ws/services/payments.mmd").BuildDrillMapJson(
            "flowchart LR\n  Pay[Payments Service]\n  click Pay \"services/payments.mmd\" \"Open Payments Service\"\n", false, Active, Root);
        Assert.Equal("[{\"d\":0,\"id\":\"Pay\",\"title\":\"Payments Service\",\"state\":\"ok\",\"reason\":null}]", json);
    }

    [Fact]
    public void States_CoverOkBrokenBlocked()
    {
        var text = "flowchart LR\n  A --> B --> C\n  click A \"a.mmd\"\n  click B \"missing.mmd\"\n  click C \"../out.mmd\"\n";
        var items = Build(Service("/ws/a.mmd"), text);
        Assert.Equal(new[] { "ok", "broken", "blocked" }, items.Select(i => i.GetProperty("state").GetString()));
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("reason").ValueKind);
        Assert.StartsWith("Not found", items[1].GetProperty("reason").GetString());
        Assert.StartsWith(CrossFileLinkResolverService.OutsideWorkspacePrefix, items[2].GetProperty("reason").GetString());
    }

    [Fact]
    public void MarkdownWithoutDiagram_IsNotADiagram()
    {
        var items = Build(Service("/ws/notes.md"), "flowchart LR\n  A-->B\n  click A \"notes.md\"\n");
        Assert.Equal("notADiagram", items[0].GetProperty("state").GetString());
    }

    [Fact]
    public void TitleFallsBackToLabel_ThenId()
    {
        var text = "flowchart LR\n  A[Alpha Label] --> B\n  click A \"a.mmd\"\n  click B \"b.mmd\"\n";
        var items = Build(Service(), text);
        Assert.Equal("Alpha Label", items[0].GetProperty("title").GetString());
        Assert.Equal("B", items[1].GetProperty("title").GetString());
    }

    [Fact]
    public void NoPathsOrTargets_AreExposed()
    {
        var json = Service("/ws/secret-folder/a.mmd").BuildDrillMapJson(
            "flowchart LR\n  A-->B\n  click A \"secret-folder/a.mmd\"\n", false, Active, Root);
        Assert.DoesNotContain("secret-folder", json);
        Assert.DoesNotContain(".mmd", json);
    }

    [Fact]
    public void MarkdownDiagramIndexes_AreReported()
    {
        var text = "```mermaid\nflowchart LR\n  A-->B\n```\n\n```mermaid\nflowchart LR\n  C-->D\n  click D \"d.mmd\"\n```\n";
        var items = Build(Service("/ws/d.mmd"), text, isMarkdown: true);
        var item = Assert.Single(items);
        Assert.Equal(1, item.GetProperty("d").GetInt32());
        Assert.Equal("D", item.GetProperty("id").GetString());
    }

    [Fact]
    public void HtmlInTitles_IsEscaped()
    {
        var json = Service("/ws/a.mmd").BuildDrillMapJson("flowchart LR\n  A-->B\n  click A \"a.mmd\" \"<script>x</script>\"\n", false, Active, Root);
        Assert.DoesNotContain("<script>", json);
        Assert.Equal("<script>x</script>", JsonDocument.Parse(json).RootElement[0].GetProperty("title").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("flowchart LR\n  A-->B\n")]
    public void NoLinks_IsEmptyArray(string? text)
    {
        Assert.Equal("[]", Service().BuildDrillMapJson(text, false, Active, Root));
    }

    [Fact]
    public void UnsavedFile_IsBlockedWithSaveFirst()
    {
        var items = JsonDocument.Parse(Service().BuildDrillMapJson("flowchart LR\n  A-->B\n  click A \"a.mmd\"\n", false, null, null))
            .RootElement.EnumerateArray().ToArray();
        Assert.Equal("blocked", items[0].GetProperty("state").GetString());
        Assert.Equal(CrossFileLinkResolverService.SaveFirstMessage, items[0].GetProperty("reason").GetString());
    }
}
