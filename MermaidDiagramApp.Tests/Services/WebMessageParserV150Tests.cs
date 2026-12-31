using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.5.0 page→host messages: diagramElementClick, presentationState, presentationExit.</summary>
public class WebMessageParserV150Tests
{
    [Fact]
    public void Constants_MatchPageContract()
    {
        Assert.Equal("diagramElementClick", WebMessageTypes.DiagramElementClick);
        Assert.Equal("presentationState", WebMessageTypes.PresentationState);
        Assert.Equal("presentationExit", WebMessageTypes.PresentationExit);
    }

    [Fact]
    public void DiagramElementClick_ReadsAllFields()
    {
        var json = """
            {"type":"diagramElementClick","docId":"doc-1","renderId":7,"diagramIndex":2,"elementId":"A",
             "kind":"node","label":"Start","line":12,"source":"lightbox",
             "anchor":{"x":10.5,"y":20,"width":80,"height":32}}
            """;

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Equal(WebMessageTypes.DiagramElementClick, message!.Type);
        Assert.Equal("doc-1", message.GetString("docId"));
        Assert.Equal(2, message.GetInt32("diagramIndex"));
        Assert.Equal("A", message.GetString("elementId", 500));
        Assert.Equal("node", message.GetString("kind"));
        Assert.Equal("Start", message.GetString("label", 500));
        Assert.Equal(12, message.GetInt32("line"));
        Assert.Equal("lightbox", message.GetString("source"));
        Assert.Equal(new InspectAnchor(10.5, 20, 80, 32), message.GetRect("anchor"));
    }

    [Fact]
    public void DiagramElementClick_JsonEncodedString_IsUnwrapped()
    {
        var inner = """{"type":"diagramElementClick","elementId":"B","anchor":{"x":1,"y":2,"width":3,"height":4}}""";
        var json = System.Text.Json.JsonSerializer.Serialize(inner);

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Equal(WebMessageTypes.DiagramElementClick, message!.Type);
        Assert.Equal(new InspectAnchor(1, 2, 3, 4), message.GetRect("anchor"));
    }

    [Theory]
    [InlineData("""{"type":"t"}""")]
    [InlineData("""{"type":"t","anchor":null}""")]
    [InlineData("""{"type":"t","anchor":[1,2,3,4]}""")]
    [InlineData("""{"type":"t","anchor":{"x":1,"y":2,"width":3}}""")]
    [InlineData("""{"type":"t","anchor":{"x":"1","y":2,"width":3,"height":4}}""")]
    [InlineData("""{"type":"t","anchor":{"x":1,"y":2,"width":-3,"height":4}}""")]
    [InlineData("""{"type":"t","anchor":{"x":1,"y":2,"width":3,"height":-0.5}}""")]
    [InlineData("""{"type":"t","anchor":{"x":1e400,"y":2,"width":3,"height":4}}""")]
    public void GetRect_RejectsMalformedAnchors(string json)
    {
        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Null(message!.GetRect("anchor"));
    }

    [Fact]
    public void GetRect_AllowsNegativePositionAndZeroSize()
    {
        Assert.True(WebMessageParser.TryParse("""{"type":"t","anchor":{"x":-5,"y":-1,"width":0,"height":0}}""", out var message));
        Assert.Equal(new InspectAnchor(-5, -1, 0, 0), message!.GetRect("anchor"));
    }

    [Fact]
    public void GetString_WithMaxLength_CapsLongValues()
    {
        var longId = new string('x', 2000);
        Assert.True(WebMessageParser.TryParse("{\"type\":\"t\",\"elementId\":\"" + longId + "\"}", out var message));

        Assert.Equal(500, message!.GetString("elementId", 500)!.Length);
        Assert.Equal(2000, message.GetString("elementId")!.Length);
        Assert.Null(message.GetString("missing", 500));
        Assert.Equal("", message.GetString("elementId", 0));
    }

    [Fact]
    public void GetString_WithMaxLength_DoesNotSplitSurrogatePair()
    {
        Assert.True(WebMessageParser.TryParse("{\"type\":\"t\",\"label\":\"ab\\ud83d\\ude00\"}", out var message));
        Assert.Equal("ab", message!.GetString("label", 3));
        Assert.Equal("ab😀", message.GetString("label", 4));
    }

    [Fact]
    public void PresentationState_ReadsFields()
    {
        Assert.True(WebMessageParser.TryParse("""{"type":"presentationState","active":true,"index":3,"total":12,"startLine":40}""", out var message));
        Assert.Equal(WebMessageTypes.PresentationState, message!.Type);
        Assert.True(message.GetBoolean("active"));
        Assert.Equal(3, message.GetInt32("index"));
        Assert.Equal(12, message.GetInt32("total"));
        Assert.Equal(40, message.GetInt32("startLine"));
    }

    [Fact]
    public void PresentationExit_ReadsIndex()
    {
        Assert.True(WebMessageParser.TryParse("""{"type":"presentationExit","index":5}""", out var message));
        Assert.Equal(WebMessageTypes.PresentationExit, message!.Type);
        Assert.Equal(5, message.GetInt32("index"));
    }

    [Fact]
    public void LegacyMessages_HaveNoRect()
    {
        Assert.True(WebMessageParser.TryParse("\"F11_PRESSED\"", out var message));
        Assert.True(message!.IsLegacy);
        Assert.Null(message.GetRect("anchor"));
        Assert.Null(message.GetString("x", 10));
    }
}
