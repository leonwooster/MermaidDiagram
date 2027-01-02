using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.WikiRoundTripHeaderTests;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 Jira ADF round trip (§5.4): golden doc, nested extraction, depth cap, replace by id.</summary>
public sealed class JiraAdfRoundTripAdapterTests
{
    private static readonly JiraAdfRoundTripAdapter Adapter = new();
    private static readonly WikiSerializeOptions Options = new();

    [Fact]
    public void Serialize_Golden()
    {
        var text = JsonSerializer.Serialize(WikiRoundTripHeader.Compose(Payload()), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var expected = "{\"version\":1,\"type\":\"doc\",\"content\":[{\"type\":\"panel\",\"attrs\":{\"panelType\":\"info\"},\"content\":[{\"type\":\"paragraph\",\"content\":" +
                       "[{\"type\":\"text\",\"text\":\"Mermaid diagram · Checkout\",\"marks\":[{\"type\":\"strong\"}]}]}]},{\"type\":\"codeBlock\",\"attrs\":{\"language\":\"mermaid\"}," +
                       "\"content\":[{\"type\":\"text\",\"text\":" + text + "}]}]}";
        Assert.Equal(expected, Adapter.Serialize(Payload(), Options));
    }

    [Fact]
    public void Serialize_ImageReference_AndNoHeaderMode()
    {
        var withImage = Adapter.Serialize(Payload() with { Png = new byte[] { 1 } }, Options);
        Assert.Contains("\"Rendered image: mdd-checkout-flow.png\"", withImage);
        var plain = Adapter.Serialize(Payload(), Options with { IncludeHeader = false });
        Assert.DoesNotContain("mdd-wiki", plain);
        var block = Assert.Single(Adapter.Extract(plain));
        Assert.Null(block.Header);
        Assert.Equal(Source, block.Source);
    }

    [Fact]
    public void Extract_FindsCodeBlocksNestedInPanelsExpandsAndTables_AndApiWrappers()
    {
        var code = JsonNode.Parse(Adapter.Serialize(Payload(), Options))!["content"]![1]!.DeepClone();
        var doc = new JsonObject
        {
            ["version"] = 1,
            ["type"] = "doc",
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "intro" }) },
                new JsonObject
                {
                    ["type"] = "expand",
                    ["content"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "table",
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "tableRow", ["content"] = new JsonArray(new JsonObject { ["type"] = "tableCell", ["content"] = new JsonArray(code) }) })
                    })
                })
        };
        var block = Assert.Single(Adapter.Extract(doc.ToJsonString()));
        Assert.Equal(Source, block.Source);
        Assert.Equal(WikiDriftState.InSync, WikiDriftClassifier.Classify(block, Source).State);

        Assert.Single(Adapter.Extract(new JsonObject { ["id"] = "10001", ["body"] = doc.DeepClone() }.ToJsonString()));
        Assert.Single(Adapter.Extract(new JsonObject { ["fields"] = new JsonObject { ["description"] = doc.DeepClone() } }.ToJsonString()));
    }

    [Fact]
    public void Extract_HonoursTheDepthCap()
    {
        JsonNode node = JsonNode.Parse(Adapter.Serialize(Payload(), Options))!["content"]![1]!.DeepClone();
        for (var i = 0; i < 80; i++) node = new JsonObject { ["type"] = "panel", ["content"] = new JsonArray(node) };
        Assert.Empty(Adapter.Extract(new JsonObject { ["type"] = "doc", ["content"] = new JsonArray(node) }.ToJsonString()));
    }

    [Fact]
    public void Extract_JoinsTextRuns_AndHardBreaks()
    {
        var header = WikiRoundTripHeader.Build(Payload());
        var json = "{\"type\":\"doc\",\"content\":[{\"type\":\"codeBlock\",\"content\":[{\"type\":\"text\",\"text\":" + JsonSerializer.Serialize(header) + "},{\"type\":\"hardBreak\"},{\"type\":\"text\",\"text\":" + JsonSerializer.Serialize(Source) + "}]}]}";
        Assert.Equal(Source, Assert.Single(Adapter.Extract(json)).Source);
    }

    [Fact]
    public void ReplaceOrAppend_ReplacesPanelAndCode_InPlace()
    {
        var first = JsonNode.Parse(Adapter.Serialize(Payload("flowchart LR\n A"), Options))!.AsObject();
        ((JsonArray)first["content"]!).Insert(0, new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "keep" }) });
        var updated = Adapter.ReplaceOrAppend(first.ToJsonString(), Payload("flowchart LR\n A --> B"), Options);
        var content = JsonNode.Parse(updated)!["content"]!.AsArray();
        Assert.Equal(new[] { "paragraph", "panel", "codeBlock" }, content.Select(n => (string)n!["type"]!));
        Assert.Equal("flowchart LR\n A --> B", Assert.Single(Adapter.Extract(updated)).Source);

        var appended = Adapter.ReplaceOrAppend(updated, Payload("graph TD\n X", id: "second"), Options);
        Assert.Equal(5, JsonNode.Parse(appended)!["content"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    public void ReplaceOrAppend_EmptyDescription_CreatesADoc(string description)
    {
        var doc = Adapter.ReplaceOrAppend(description, Payload(), Options);
        Assert.Equal(Adapter.Serialize(Payload(), Options), doc);
    }

    [Fact]
    public void ReplaceOrAppend_InvalidJson_Throws() =>
        Assert.Throws<WikiRoundTripException>(() => Adapter.ReplaceOrAppend("{broken", Payload(), Options));

    [Fact]
    public void Registry_MapsFormatsAndFiles()
    {
        Assert.IsType<JiraAdfRoundTripAdapter>(WikiAdapterRegistry.For(WikiFormat.JiraAdf));
        Assert.IsType<NotionRoundTripAdapter>(WikiAdapterRegistry.For(WikiFormat.NotionBlocks));
        Assert.IsType<ConfluenceRoundTripAdapter>(WikiAdapterRegistry.For(WikiFormat.ConfluenceStorage));
        Assert.Equal(".jira-adf.json", WikiAdapterRegistry.FileExtension(WikiFormat.JiraAdf));
        Assert.Equal(WikiFormat.JiraAdf, WikiAdapterRegistry.DetectFormat("a.jira-adf.json"));
        Assert.Equal(WikiFormat.NotionBlocks, WikiAdapterRegistry.DetectFormat("a.notion.json"));
        Assert.Equal(WikiFormat.ConfluenceStorage, WikiAdapterRegistry.DetectFormat("a.confluence.xhtml"));
        Assert.Equal(WikiFormat.JiraAdf, WikiAdapterRegistry.DetectFormat("x.json", Adapter.Serialize(Payload(), Options)));
        Assert.Equal(WikiFormat.NotionBlocks, WikiAdapterRegistry.DetectFormat("x.json", new NotionRoundTripAdapter().Serialize(Payload(), Options)));
        Assert.Null(WikiAdapterRegistry.DetectFormat("x.txt", "hello"));
    }
}
