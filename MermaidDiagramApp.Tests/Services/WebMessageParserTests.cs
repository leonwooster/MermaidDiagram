using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The WebView2 message bridge accepts JSON objects, JSON-encoded strings and legacy plain
/// strings, and never throws on malformed input.
/// </summary>
public class WebMessageParserTests
{
    // What WebMessageAsJson yields for postMessage({ ... })
    [Fact]
    public void TryParse_JsonObject_ReadsTypeAndProperties()
    {
        var json = """{"type":"renderComplete","renderId":42,"mode":"mermaid","cached":true}""";

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.NotNull(message);
        Assert.Equal(WebMessageTypes.RenderComplete, message!.Type);
        Assert.False(message.IsLegacy);
        Assert.Equal(42, message.GetInt64("renderId"));
        Assert.Equal("mermaid", message.GetString("mode"));
        Assert.True(message.GetBoolean("cached"));
    }

    // What WebMessageAsJson yields for postMessage(JSON.stringify({ ... }))
    [Fact]
    public void TryParse_JsonEncodedString_UnwrapsInnerObject()
    {
        var inner = """{"type":"ready","mermaidVersion":"11.4.0","mermaidSource":"data"}""";
        var json = JsonSerializer.Serialize(inner);

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Equal(WebMessageTypes.Ready, message!.Type);
        Assert.Equal("11.4.0", message.GetString("mermaidVersion"));
        Assert.Equal("data", message.GetString("mermaidSource"));
    }

    // What WebMessageAsJson yields for postMessage('MermaidReady')
    [Theory]
    [InlineData("MermaidReady")]
    [InlineData("F11_PRESSED")]
    [InlineData("ESCAPE_PRESSED")]
    public void TryParse_LegacyPlainString_IsLegacyMessage(string text)
    {
        var json = JsonSerializer.Serialize(text);

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.True(message!.IsLegacy);
        Assert.Equal(WebMessageTypes.Legacy, message.Type);
        Assert.Equal(text, message.Text);
    }

    [Fact]
    public void TryParse_RawNonJsonText_IsTreatedAsLegacy()
    {
        // Callers may pass raw strings (e.g. from TryGetWebMessageAsString)
        Assert.True(WebMessageParser.TryParse("  MermaidReady  ", out var message));
        Assert.True(message!.IsLegacy);
        Assert.Equal("MermaidReady", message.Text);
    }

    [Fact]
    public void TryParse_StringThatLooksLikeBrokenJson_FallsBackToLegacyText()
    {
        var json = JsonSerializer.Serialize("{not really json");

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.True(message!.IsLegacy);
        Assert.Equal("{not really json", message.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[1,2,3]")]
    [InlineData("{}")]
    [InlineData("{\"type\":42}")]
    [InlineData("{\"type\":\"\"}")]
    [InlineData("{\"type\":null}")]
    [InlineData("{\"noType\":\"x\"}")]
    public void TryParse_EmptyOrTypelessInput_ReturnsFalse(string? json)
    {
        Assert.False(WebMessageParser.TryParse(json, out var message));
        Assert.Null(message);
    }

    [Theory]
    [InlineData("{\"type\":\"ready\"")]
    [InlineData("{'type':'ready'}")]
    [InlineData("{\"type\":\"ready\",}")]
    public void TryParse_MalformedJsonObject_NeverThrows(string json)
    {
        var exception = Record.Exception(() => WebMessageParser.TryParse(json, out _));
        Assert.Null(exception);
    }

    [Fact]
    public void TryParse_DeeplyNestedJsonStrings_StopsUnwrappingAndNeverThrows()
    {
        var json = """{"type":"log","message":"x"}""";
        for (var i = 0; i < 6; i++)
        {
            json = JsonSerializer.Serialize(json);
        }

        var exception = Record.Exception(() => WebMessageParser.TryParse(json, out _));
        Assert.Null(exception);
    }

    [Fact]
    public void Accessors_AreLenientAboutTypes()
    {
        var json = """{"type":"scrollToLine","line":"17","big":1e30,"flag":"true","nothing":null,"real":12.9}""";

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Equal(17, message!.GetInt32("line"));
        Assert.Null(message.GetInt32("big"));         // out of int range
        Assert.True(message.GetBoolean("flag"));      // boolean as string
        Assert.Null(message.GetString("nothing"));    // explicit null
        Assert.False(message.HasProperty("nothing"));
        Assert.Equal(12, message.GetInt64("real"));   // truncated
        Assert.Null(message.GetString("missing"));
        Assert.True(message.GetBoolean("missing", defaultValue: true));
    }

    [Fact]
    public void ToKeyboardEvent_MapsKeypressMessage()
    {
        var json = """{"type":"keypress","key":"F5","ctrlKey":true,"shiftKey":false,"altKey":false}""";

        Assert.True(WebMessageParser.TryParse(json, out var message));
        var key = message!.ToKeyboardEvent();

        Assert.Equal(WebMessageTypes.KeyPress, key.Type);
        Assert.Equal("F5", key.Key);
        Assert.True(key.CtrlKey);
        Assert.False(key.ShiftKey);
        Assert.False(key.AltKey);
    }

    [Fact]
    public void LegacyMessage_HasNoProperties()
    {
        Assert.True(WebMessageParser.TryParse("\"MermaidReady\"", out var message));
        Assert.Null(message!.GetString("type"));
        Assert.Null(message.GetInt64("renderId"));
    }

    // ---------- Sync Scroll messages (v1.4.0) ----------

    [Fact]
    public void PreviewScroll_ReadsFractionAndTopLine()
    {
        Assert.True(WebMessageParser.TryParse("""{"type":"previewScroll","fraction":0.375,"topLine":42}""", out var message));
        Assert.Equal(WebMessageTypes.PreviewScroll, message!.Type);
        Assert.Equal(0.375, message.GetDouble("fraction"));
        Assert.Equal(42, message.GetInt32("topLine"));
    }

    [Theory]
    [InlineData("""{"type":"previewScroll"}""")]
    [InlineData("""{"type":"previewScroll","fraction":null}""")]
    [InlineData("""{"type":"previewScroll","fraction":"abc"}""")]
    [InlineData("""{"type":"previewScroll","fraction":{}}""")]
    public void GetDouble_MissingOrInvalid_IsNull(string json)
    {
        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Null(message!.GetDouble("fraction"));
    }

    [Fact]
    public void GetDouble_AcceptsNumericStrings_Invariantly()
    {
        Assert.True(WebMessageParser.TryParse("""{"type":"previewScroll","fraction":"0.5"}""", out var message));
        Assert.Equal(0.5, message!.GetDouble("fraction"));
    }

    [Fact]
    public void ScrollAnchors_ReadPairsAndObjects_SkippingMalformedEntries()
    {
        var json = """{"type":"previewScrollAnchors","anchors":[[3,0.1],[10,0.4],{"line":20,"fraction":0.8},[5],"x",[-1,0.2],[7,"0.3"],[30,1]]}""";

        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Equal(WebMessageTypes.PreviewScrollAnchors, message!.Type);
        var anchors = message.GetScrollSyncAnchors("anchors");

        Assert.Equal(new[]
        {
            new ScrollSyncAnchor(3, 0.1),
            new ScrollSyncAnchor(10, 0.4),
            new ScrollSyncAnchor(20, 0.8),
            new ScrollSyncAnchor(30, 1.0)
        }, anchors);
    }

    [Theory]
    [InlineData("""{"type":"previewScrollAnchors"}""")]
    [InlineData("""{"type":"previewScrollAnchors","anchors":null}""")]
    [InlineData("""{"type":"previewScrollAnchors","anchors":"[[1,0.5]]"}""")]
    [InlineData("""{"type":"previewScrollAnchors","anchors":[]}""")]
    public void ScrollAnchors_MissingOrNotAnArray_IsEmpty(string json)
    {
        Assert.True(WebMessageParser.TryParse(json, out var message));
        Assert.Empty(message!.GetScrollSyncAnchors("anchors"));
    }
}
