using System.Text.Json;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.WikiRoundTripHeaderTests;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 Notion block JSON round trip (§5.4): shape, chunking, extract from API results, replace by id.</summary>
public sealed class NotionRoundTripAdapterTests
{
    private static readonly NotionRoundTripAdapter Adapter = new();
    private static readonly WikiSerializeOptions Options = new();

    [Fact]
    public void Serialize_Golden()
    {
        var header = WikiRoundTripHeader.Build(Payload());
        var expected = "{\"children\":[{\"object\":\"block\",\"type\":\"callout\",\"callout\":{\"rich_text\":[{\"type\":\"text\",\"text\":{\"content\":\"Mermaid diagram · Checkout\"}}]," +
                       "\"icon\":{\"type\":\"emoji\",\"emoji\":\"\\uD83E\\uDDDC\"}}},{\"object\":\"block\",\"type\":\"code\",\"code\":{\"language\":\"mermaid\",\"rich_text\":" +
                       "[{\"type\":\"text\",\"text\":{\"content\":" + JsonSerializer.Serialize(header + "\n" + Source, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "}}]}}]}";
        Assert.Equal(expected, Adapter.Serialize(Payload(), Options));
    }

    [Fact]
    public void ImageBlock_OnlyForAnHttpsUrl()
    {
        Assert.DoesNotContain("\"image\"", Adapter.Serialize(Payload(), Options with { ImageUrl = "http://cdn.example/a.png" }));
        var json = Adapter.Serialize(Payload(), Options with { ImageUrl = "https://cdn.example/mdd-checkout-flow.png" });
        using var doc = JsonDocument.Parse(json);
        var children = doc.RootElement.GetProperty("children");
        Assert.Equal(new[] { "callout", "image", "code" }, children.EnumerateArray().Select(c => c.GetProperty("type").GetString()));
        Assert.Equal("https://cdn.example/mdd-checkout-flow.png", children[1].GetProperty("image").GetProperty("external").GetProperty("url").GetString());
    }

    [Fact]
    public void LongSource_IsChunked_AndRoundTrips()
    {
        var source = "flowchart LR\n" + string.Join("\n", Enumerable.Range(0, 400).Select(i => $"  N{i}[\"Node {i} 🧜\"] --> N{i + 1}"));
        var json = Adapter.Serialize(Payload(source), Options);
        using var doc = JsonDocument.Parse(json);
        var chunks = doc.RootElement.GetProperty("children")[1].GetProperty("code").GetProperty("rich_text").EnumerateArray()
            .Select(c => c.GetProperty("text").GetProperty("content").GetString()!).ToList();
        Assert.True(chunks.Count > 3);
        Assert.All(chunks, c => Assert.True(c.Length <= NotionRoundTripAdapter.MaxChunkChars));
        Assert.StartsWith(WikiRoundTripHeader.Prefix, chunks[0]);
        var block = Assert.Single(Adapter.Extract(json));
        Assert.Equal(source, block.Source);
    }

    [Fact]
    public void Extract_FromApiResults_WithPlainTextRechunkedByNotion()
    {
        var text = WikiRoundTripHeader.Compose(Payload());
        var api = JsonSerializer.Serialize(new
        {
            @object = "list",
            results = new object[]
            {
                new { @object = "block", id = "p1", type = "paragraph", paragraph = new { rich_text = new[] { new { plain_text = "Hello" } } } },
                new { @object = "block", id = "c1", type = "code", code = new { language = "mermaid", rich_text = new[]
                {
                    new { plain_text = text.Substring(0, 30) }, new { plain_text = text.Substring(30) }
                } } }
            },
            has_more = false
        });
        var block = Assert.Single(Adapter.Extract(api));
        Assert.Equal(Source, block.Source);
        Assert.Equal("checkout-flow", block.Header!.DiagramId);
        Assert.Contains("\"c1\"", block.RawBlock);
    }

    [Fact]
    public void Extract_NestedChildren_AndHeaderlessMermaid()
    {
        var nested = "{\"results\":[{\"type\":\"toggle\",\"toggle\":{\"rich_text\":[],\"children\":[{\"type\":\"code\",\"code\":{\"language\":\"mermaid\",\"rich_text\":[{\"plain_text\":\"graph TD\\n A\"}]}}]}}]}";
        var block = Assert.Single(Adapter.Extract(nested));
        Assert.Null(block.Header);
        Assert.Equal("graph TD\n A", block.Source);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"results\":[{\"type\":\"code\",\"code\":{\"language\":\"python\",\"rich_text\":[{\"plain_text\":\"print(1)\"}]}}]}")]
    public void Extract_NothingToFind(string json) => Assert.Empty(Adapter.Extract(json));

    [Fact]
    public void ReplaceOrAppend_ReplacesCalloutAndCode_KeepsTheRest()
    {
        var original = Adapter.Serialize(Payload("flowchart LR\n A"), Options with { ImageUrl = "https://cdn.example/a.png" });
        using var originalDoc = JsonDocument.Parse(original);
        var list = new List<object> { JsonDocument.Parse("{\"type\":\"paragraph\",\"paragraph\":{\"rich_text\":[{\"plain_text\":\"Keep me\"}]}}").RootElement };
        list.AddRange(originalDoc.RootElement.GetProperty("children").EnumerateArray().Select(e => (object)e.Clone()));
        var doc = JsonSerializer.Serialize(new { results = list });

        var updated = Adapter.ReplaceOrAppend(doc, Payload("flowchart LR\n A --> B"), Options);
        using var parsed = JsonDocument.Parse(updated);
        var types = parsed.RootElement.GetProperty("results").EnumerateArray().Select(b => b.GetProperty("type").GetString()).ToList();
        Assert.Equal(new[] { "paragraph", "callout", "code" }, types);
        Assert.Equal("flowchart LR\n A --> B", Assert.Single(Adapter.Extract(updated)).Source);

        var appended = Adapter.ReplaceOrAppend(updated, Payload("graph TD\n X", id: "second"), Options);
        Assert.Equal(2, Adapter.Extract(appended).Count);
        Assert.Throws<WikiRoundTripException>(() => Adapter.ReplaceOrAppend("[oops", Payload(), Options));
    }
}
