using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class V210WebMessagesTests
{
    private static WebMessage? P(string json) => WebMessageParser.TryParse(json, out var message) ? message : null;

    [Theory]
    [InlineData(nameof(WebMessageTypes.DiagramDiffModeChanged), "diagramDiffModeChanged")]
    [InlineData(nameof(WebMessageTypes.DiagramDiffFilterChanged), "diagramDiffFilterChanged")]
    [InlineData(nameof(WebMessageTypes.DiagramDiffElementClick), "diagramDiffElementClick")]
    [InlineData(nameof(WebMessageTypes.LintHotspotClick), "lintHotspotClick")]
    public void Constants(string field, string expected) =>
        Assert.Equal(expected, typeof(WebMessageTypes).GetField(field)!.GetValue(null));

    [Theory]
    [InlineData("side", "side")]
    [InlineData("overlay", "overlay")]
    [InlineData(" overlay ", "overlay")]
    [InlineData("Overlay", null)]
    [InlineData("stacked", null)]
    public void Mode(string mode, string? expected)
    {
        var json = $"{{\"type\":\"diagramDiffModeChanged\",\"mode\":\"{mode}\"}}";
        Assert.Equal(expected, V210WebMessages.ReadDiagramDiffModeChanged(P(json))?.Mode);
        Assert.Equal(expected, V210WebMessages.ReadDiagramDiffModeChanged(json)?.Mode);
    }

    [Fact]
    public void Mode_WrongTypeOrMissing_IsNull()
    {
        Assert.Null(V210WebMessages.ReadDiagramDiffModeChanged(P("{\"type\":\"diagramDiffFilterChanged\",\"mode\":\"side\"}")));
        Assert.Null(V210WebMessages.ReadDiagramDiffModeChanged(P("{\"type\":\"diagramDiffModeChanged\"}")));
        Assert.Null(V210WebMessages.ReadDiagramDiffModeChanged((WebMessage?)null));
        Assert.Null(V210WebMessages.ReadDiagramDiffModeChanged("not json"));
        Assert.Null(V210WebMessages.ReadDiagramDiffModeChanged("[1,2]"));
    }

    [Fact]
    public void Mode_JsonEncodedString_IsUnwrapped()
    {
        var inner = "{\"type\":\"diagramDiffModeChanged\",\"mode\":\"overlay\"}";
        var wrapped = System.Text.Json.JsonSerializer.Serialize(inner);
        Assert.Equal("overlay", V210WebMessages.ReadDiagramDiffModeChanged(wrapped)?.Mode);
    }

    [Fact]
    public void Filter_Nested()
    {
        var m = V210WebMessages.ReadDiagramDiffFilterChanged("{\"type\":\"diagramDiffFilterChanged\",\"filter\":{\"added\":true,\"removed\":false,\"modified\":true,\"unchanged\":false}}");
        Assert.Equal(new DiagramDiffFilterMessage(true, false, true, false), m);
    }

    [Fact]
    public void Filter_MissingFlagsDefaultToVisible_BadTypesReject()
    {
        Assert.Equal(new DiagramDiffFilterMessage(true, true, true, false),
            V210WebMessages.ReadDiagramDiffFilterChanged("{\"type\":\"diagramDiffFilterChanged\",\"filter\":{\"unchanged\":false}}"));
        Assert.Null(V210WebMessages.ReadDiagramDiffFilterChanged("{\"type\":\"diagramDiffFilterChanged\",\"filter\":{\"added\":\"yes\"}}"));
        Assert.Null(V210WebMessages.ReadDiagramDiffFilterChanged("{\"type\":\"diagramDiffFilterChanged\",\"filter\":5}"));
    }

    [Fact]
    public void Filter_FlatWebMessage()
    {
        Assert.Equal(new DiagramDiffFilterMessage(false, true, true, true),
            V210WebMessages.ReadDiagramDiffFilterChanged(P("{\"type\":\"diagramDiffFilterChanged\",\"added\":false}")));
        Assert.Null(V210WebMessages.ReadDiagramDiffFilterChanged(P("{\"type\":\"diagramDiffFilterChanged\",\"added\":\"no\"}")));
    }

    [Fact]
    public void ElementClick()
    {
        const string json = "{\"type\":\"diagramDiffElementClick\",\"key\":\"n:Pay\",\"side\":\"after\",\"line\":42}";
        Assert.Equal(new DiagramDiffElementClickMessage("n:Pay", "after", 42), V210WebMessages.ReadDiagramDiffElementClick(P(json)));
        Assert.Equal(new DiagramDiffElementClickMessage("n:Pay", "after", 42), V210WebMessages.ReadDiagramDiffElementClick(json));
        Assert.Equal(new DiagramDiffElementClickMessage("e:A>B#0", "overlay", null),
            V210WebMessages.ReadDiagramDiffElementClick(P("{\"type\":\"diagramDiffElementClick\",\"key\":\"e:A>B#0\",\"side\":\"overlay\"}")));
    }

    [Theory]
    [InlineData("{\"type\":\"diagramDiffElementClick\",\"key\":\"\",\"side\":\"after\"}")]
    [InlineData("{\"type\":\"diagramDiffElementClick\",\"key\":\"n:A\",\"side\":\"left\"}")]
    [InlineData("{\"type\":\"diagramDiffElementClick\",\"key\":\"n:A\",\"side\":\"after\",\"line\":0}")]
    [InlineData("{\"type\":\"diagramDiffElementClick\",\"key\":\"n:A\",\"side\":\"after\",\"line\":\"x\"}")]
    [InlineData("{\"type\":\"diagramDiffElementClick\",\"key\":\"n:\\u0001\",\"side\":\"after\"}")]
    public void ElementClick_Rejects(string json)
    {
        Assert.Null(V210WebMessages.ReadDiagramDiffElementClick(P(json)));
        Assert.Null(V210WebMessages.ReadDiagramDiffElementClick(json));
    }

    [Fact]
    public void Keys_Above512_AreRejectedNotCut()
    {
        var ok = new string('k', 512);
        var tooLong = new string('k', 513);
        Assert.NotNull(V210WebMessages.ReadDiagramDiffElementClick($"{{\"type\":\"diagramDiffElementClick\",\"key\":\"{ok}\",\"side\":\"before\"}}"));
        Assert.Null(V210WebMessages.ReadDiagramDiffElementClick($"{{\"type\":\"diagramDiffElementClick\",\"key\":\"{tooLong}\",\"side\":\"before\"}}"));
    }

    [Fact]
    public void LintHotspotClick()
    {
        const string json = "{\"type\":\"lintHotspotClick\",\"docId\":\"doc-1\",\"diagramIndex\":2,\"ruleId\":\"ARCH005\",\"key\":\"n:Payments\"}";
        var expected = new LintHotspotClickMessage("doc-1", 2, "ARCH005", "n:Payments");
        Assert.Equal(expected, V210WebMessages.ReadLintHotspotClick(P(json)));
        Assert.Equal(expected, V210WebMessages.ReadLintHotspotClick(json));
    }

    [Theory]
    [InlineData("ARCH005", true)]
    [InlineData("STYLE001", true)]
    [InlineData("ER001", true)]
    [InlineData("LINK008", true)]
    [InlineData("arch005", false)]
    [InlineData("A001", false)]
    [InlineData("ARCHITE001", false)]
    [InlineData("ARCH01", false)]
    [InlineData("ARCH0001", false)]
    public void RuleIdPattern(string id, bool valid) => Assert.Equal(valid, V210WebMessages.IsValidRuleId(id));

    [Theory]
    [InlineData("{\"type\":\"lintHotspotClick\",\"docId\":\"d\",\"diagramIndex\":0,\"ruleId\":\"ARCH005\",\"key\":\"n:A\"}")]
    [InlineData("{\"type\":\"lintHotspotClick\",\"docId\":\"\",\"diagramIndex\":1,\"ruleId\":\"ARCH005\",\"key\":\"n:A\"}")]
    [InlineData("{\"type\":\"lintHotspotClick\",\"docId\":\"d\",\"diagramIndex\":1,\"ruleId\":\"nope\",\"key\":\"n:A\"}")]
    [InlineData("{\"type\":\"lintHotspotClick\",\"docId\":\"d\",\"diagramIndex\":1,\"ruleId\":\"ARCH005\"}")]
    [InlineData("{\"type\":\"diagramDiffModeChanged\",\"docId\":\"d\",\"diagramIndex\":1,\"ruleId\":\"ARCH005\",\"key\":\"n:A\"}")]
    public void LintHotspotClick_Rejects(string json)
    {
        Assert.Null(V210WebMessages.ReadLintHotspotClick(P(json)));
        Assert.Null(V210WebMessages.ReadLintHotspotClick(json));
    }

    [Fact]
    public void DocId_IsCutTo200()
    {
        var json = $"{{\"type\":\"lintHotspotClick\",\"docId\":\"{new string('d', 300)}\",\"diagramIndex\":1,\"ruleId\":\"ARCH005\",\"key\":\"n:A\"}}";
        Assert.Equal(200, V210WebMessages.ReadLintHotspotClick(json)!.DocId.Length);
    }
}
