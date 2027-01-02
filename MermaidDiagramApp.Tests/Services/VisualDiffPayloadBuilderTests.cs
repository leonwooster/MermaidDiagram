using System.Text.Json;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public sealed class VisualDiffPayloadBuilderTests
{
    private static readonly StructuralDiagramDiff Diff = StructuralDiffEngine.CompareDiagram(
        "flowchart LR\n  subgraph G [Old]\n    A\n  end\n  A --> B\n", "flowchart LR\n  subgraph G [New]\n    A\n  end\n  A --> C\n");

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Highlights_AreASupersetOfTheV16Payload()
    {
        var payload = Parse(VisualDiffPayloadBuilder.Build(Diff, VisualDiffMode.Side, null, "T", "before", "after"));
        var legacy = Parse(MermaidDiagramDiffService.BuildHighlightPayload(Diff.Legacy));
        var highlights = payload.GetProperty("highlights");
        foreach (var p in legacy.EnumerateObject())
        {
            Assert.Equal(p.Value.GetRawText(), highlights.GetProperty(p.Name).GetRawText());
        }

        Assert.Equal("modified", highlights.GetProperty("subgraphs").GetProperty("G").GetString());
    }

    [Fact]
    public void V16PageKeys_ArePresent()
    {
        var payload = Parse(VisualDiffPayloadBuilder.Build(Diff, VisualDiffMode.Side, null, "Title", "main", "Working copy", dimUnchanged: true));
        Assert.Equal("Title", payload.GetProperty("title").GetString());
        Assert.Equal(Diff.BeforeCode, payload.GetProperty("before").GetProperty("code").GetString());
        Assert.Equal("main", payload.GetProperty("before").GetProperty("label").GetString());
        Assert.Equal("Working copy", payload.GetProperty("after").GetProperty("label").GetString());
        Assert.True(payload.GetProperty("structural").GetBoolean());
        Assert.Equal("flowchart", payload.GetProperty("diagramType").GetString());
        Assert.True(payload.GetProperty("dimUnchanged").GetBoolean());
    }

    [Fact]
    public void NewKeys_ModeFilterOverlayChanges()
    {
        var filter = new VisualDiffFilter(Unchanged: false);
        var payload = Parse(VisualDiffPayloadBuilder.Build(Diff, VisualDiffMode.Overlay, filter, "T", "a", "b"));
        Assert.Equal("overlay", payload.GetProperty("mode").GetString());
        var f = payload.GetProperty("filter");
        Assert.True(f.GetProperty("added").GetBoolean());
        Assert.False(f.GetProperty("unchanged").GetBoolean());
        var overlay = payload.GetProperty("overlay");
        Assert.Contains("A --> B", overlay.GetProperty("code").GetString());
        Assert.Equal("removed", overlay.GetProperty("nodes").GetProperty("B").GetString());
        Assert.Equal(2, overlay.GetProperty("edges").GetArrayLength());
        Assert.Equal("modified", overlay.GetProperty("subgraphs").GetProperty("G").GetString());
        var changes = payload.GetProperty("changes").EnumerateArray().ToList();
        Assert.Equal(Diff.Changes.Count, changes.Count);
        Assert.Contains(changes, c => c.GetProperty("key").GetString() == "C" && c.GetProperty("kind").GetString() == "node"
                                      && c.GetProperty("change").GetString() == "added" && c.GetProperty("line").GetInt32() == 5);
    }

    [Fact]
    public void FilterDefaults_AllTrue_AndModeSide()
    {
        var payload = Parse(VisualDiffPayloadBuilder.Build(Diff, VisualDiffMode.Side, null, "T", "a", "b"));
        Assert.Equal("side", payload.GetProperty("mode").GetString());
        foreach (var name in new[] { "added", "removed", "modified", "unchanged" }) Assert.True(payload.GetProperty("filter").GetProperty(name).GetBoolean());
    }

    [Fact]
    public void NonStructural_OverlayIsNull()
    {
        var d = StructuralDiffEngine.CompareDiagram("mindmap\n  a\n", "mindmap\n  b\n");
        var payload = Parse(VisualDiffPayloadBuilder.Build(d, VisualDiffMode.Overlay, null, "T", "a", "b"));
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("overlay").ValueKind);
        Assert.False(payload.GetProperty("structural").GetBoolean());
    }

    [Fact]
    public void ScriptBreakingText_IsEscaped()
    {
        var d = StructuralDiffEngine.CompareDiagram("graph TD\n  A[\"</script>\"]\n", "graph TD\n  A[x]\n");
        var json = VisualDiffPayloadBuilder.Build(d, VisualDiffMode.Side, null, "</script>", "a", "b");
        Assert.DoesNotContain("</script>", json);
    }

    [Theory]
    [InlineData("side", true, VisualDiffMode.Side)]
    [InlineData("overlay", true, VisualDiffMode.Overlay)]
    [InlineData("Overlay", false, VisualDiffMode.Side)]
    [InlineData(null, false, VisualDiffMode.Side)]
    public void TryParseMode(string? value, bool ok, VisualDiffMode expected)
    {
        Assert.Equal(ok, VisualDiffPayloadBuilder.TryParseMode(value, out var mode));
        Assert.Equal(expected, mode);
    }
}
