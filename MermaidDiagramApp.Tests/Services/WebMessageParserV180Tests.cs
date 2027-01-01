using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.8 page→host messages (§5.3): the five new type constants and the <see cref="V180WebMessages"/>
/// readers (drill request / navigate, style target, layout preset, create sub-diagram).
/// </summary>
public class WebMessageParserV180Tests
{
    private static WebMessage Msg(string json)
    {
        Assert.True(WebMessageParser.TryParse(json, out var message));
        return message!;
    }

    private static WebMessage Msg(string type, string fields) => Msg("{\"type\":\"" + type + "\"" + (fields.Length > 0 ? "," + fields : "") + "}");

    private static string Long(int length, char c = 'a') => new(c, length);

    private const string Head = "\"docId\":\"doc-1\",\"diagramIndex\":0";

    #region Constants

    [Theory]
    [InlineData(WebMessageTypes.DrillRequest, "drillRequest")]
    [InlineData(WebMessageTypes.DrillNavigate, "drillNavigate")]
    [InlineData(WebMessageTypes.DrillBadgesVisibility, "drillBadgesVisibility")]
    [InlineData(WebMessageTypes.StyleTargetSelected, "styleTargetSelected")]
    [InlineData(WebMessageTypes.LayoutPresetRequest, "layoutPresetRequest")]
    [InlineData(WebMessageTypes.CreateSubDiagramRequest, "createSubDiagramRequest")]
    public void Constants_MatchPageContract(string constant, string expected) => Assert.Equal(expected, constant);

    [Fact]
    public void NewTypes_ParseAsTheirType()
    {
        Assert.Equal(WebMessageTypes.DrillRequest, Msg(WebMessageTypes.DrillRequest, Head).Type);
        Assert.Equal(WebMessageTypes.LayoutPresetRequest, Msg(WebMessageTypes.LayoutPresetRequest, Head).Type);
    }

    [Fact]
    public void LayoutPresetIds_MatchPresetService()
    {
        var serviceIds = MermaidLayoutPresetService.GetPresets().Select(p => p.Id).ToArray();
        Assert.Equal(serviceIds, V180WebMessages.LayoutPresetIds);
    }

    #endregion

    #region drillRequest

    [Fact]
    public void DrillRequest_Valid()
    {
        var m = V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.DrillRequest, "\"docId\":\"d\",\"diagramIndex\":2,\"nodeId\":\"Pay\""));
        Assert.NotNull(m);
        Assert.Equal("d", m!.DocId);
        Assert.Equal(2, m.DiagramIndex);
        Assert.Equal("Pay", m.NodeId);
    }

    [Theory]
    [InlineData("\"diagramIndex\":0,\"nodeId\":\"A\"")]                       // no docId
    [InlineData("\"docId\":\"  \",\"diagramIndex\":0,\"nodeId\":\"A\"")]      // blank docId
    [InlineData("\"docId\":\"d\",\"nodeId\":\"A\"")]                          // no index
    [InlineData("\"docId\":\"d\",\"diagramIndex\":-1,\"nodeId\":\"A\"")]      // negative index
    [InlineData("\"docId\":\"d\",\"diagramIndex\":\"x\",\"nodeId\":\"A\"")]   // junk index
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0")]                        // no nodeId
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0,\"nodeId\":\"   \"")]     // blank nodeId
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0,\"nodeId\":{}")]          // object nodeId
    [InlineData("\"docId\":\"d\",\"diagramIndex\":0,\"nodeId\":\"a\\u0001b\"")] // control char
    public void DrillRequest_InvalidFields_Null(string fields) =>
        Assert.Null(V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.DrillRequest, fields)));

    [Fact]
    public void DrillRequest_NodeIdOver200_RejectedNotCut()
    {
        Assert.Null(V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.DrillRequest, Head + ",\"nodeId\":\"" + Long(201) + "\"")));
        Assert.Equal(200, V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.DrillRequest, Head + ",\"nodeId\":\"" + Long(200) + "\""))!.NodeId.Length);
    }

    [Fact]
    public void DrillRequest_DocIdCutTo200()
    {
        var m = V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.DrillRequest, "\"docId\":\"" + Long(300) + "\",\"diagramIndex\":0,\"nodeId\":\"A\""));
        Assert.Equal(200, m!.DocId.Length);
    }

    [Fact]
    public void DrillRequest_NumericStringIndex_Accepted()
    {
        var m = V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.DrillRequest, "\"docId\":\"d\",\"diagramIndex\":\"3\",\"nodeId\":\"A\""));
        Assert.Equal(3, m!.DiagramIndex);
    }

    [Fact]
    public void DrillRequest_WrongType_Null()
    {
        Assert.Null(V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.CreateSubDiagramRequest, Head + ",\"nodeId\":\"A\"")));
        Assert.Null(V180WebMessages.ReadDrillRequest(null));
    }

    [Fact]
    public void DrillRequest_TrimsNodeId()
    {
        Assert.Equal("A", V180WebMessages.ReadDrillRequest(Msg(WebMessageTypes.DrillRequest, Head + ",\"nodeId\":\"  A \""))!.NodeId);
    }

    #endregion

    #region drillBadgesVisibility

    [Theory]
    [InlineData("\"visible\":false", false)]
    [InlineData("\"visible\":true", true)]
    [InlineData("\"visible\":\"false\"", false)]
    public void DrillBadgesVisibility_Valid(string fields, bool expected)
    {
        Assert.Equal(expected, V180WebMessages.ReadDrillBadgesVisibility(Msg(WebMessageTypes.DrillBadgesVisibility, fields)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"visible\":null")]
    [InlineData("\"visible\":1")]
    [InlineData("\"visible\":\"hide\"")]
    [InlineData("\"shown\":true")]
    public void DrillBadgesVisibility_MissingOrWrongType_IsNull(string fields)
    {
        Assert.Null(V180WebMessages.ReadDrillBadgesVisibility(Msg(WebMessageTypes.DrillBadgesVisibility, fields)));
    }

    [Fact]
    public void DrillBadgesVisibility_OtherType_IsNull()
    {
        Assert.Null(V180WebMessages.ReadDrillBadgesVisibility(Msg(WebMessageTypes.DrillNavigate, "\"visible\":false")));
        Assert.Null(V180WebMessages.ReadDrillBadgesVisibility(null));
    }

    #endregion

    #region drillNavigate

    [Theory]
    [InlineData("back", DrillAction.Back)]
    [InlineData("forward", DrillAction.Forward)]
    [InlineData("up", DrillAction.Up)]
    [InlineData("BACK", DrillAction.Back)]
    [InlineData(" Up ", DrillAction.Up)]
    public void DrillNavigate_Actions(string action, DrillAction expected)
    {
        var m = V180WebMessages.ReadDrillNavigate(Msg(WebMessageTypes.DrillNavigate, "\"docId\":\"d\",\"action\":\"" + action + "\""));
        Assert.Equal(expected, m!.Action);
        Assert.Null(m.Index);
    }

    [Fact]
    public void DrillNavigate_NonJumpIgnoresIndex()
    {
        var m = V180WebMessages.ReadDrillNavigate(Msg(WebMessageTypes.DrillNavigate, "\"docId\":\"d\",\"action\":\"back\",\"index\":99"));
        Assert.Null(m!.Index);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(11)]
    public void DrillNavigate_Jump_ValidIndex(int index)
    {
        var m = V180WebMessages.ReadDrillNavigate(Msg(WebMessageTypes.DrillNavigate, "\"docId\":\"d\",\"action\":\"jump\",\"index\":" + index));
        Assert.Equal(DrillAction.JumpTo, m!.Action);
        Assert.Equal(index, m.Index);
    }

    [Theory]
    [InlineData("\"docId\":\"d\",\"action\":\"jump\"")]
    [InlineData("\"docId\":\"d\",\"action\":\"jump\",\"index\":-1")]
    [InlineData("\"docId\":\"d\",\"action\":\"jump\",\"index\":12")]
    [InlineData("\"docId\":\"d\",\"action\":\"jump\",\"index\":\"x\"")]
    [InlineData("\"docId\":\"d\",\"action\":\"sideways\"")]
    [InlineData("\"docId\":\"d\"")]
    [InlineData("\"action\":\"back\"")]
    [InlineData("\"docId\":\"d\",\"action\":5")]
    public void DrillNavigate_Invalid_Null(string fields) =>
        Assert.Null(V180WebMessages.ReadDrillNavigate(Msg(WebMessageTypes.DrillNavigate, fields)));

    #endregion

    #region styleTargetSelected

    [Fact]
    public void StyleTarget_Node()
    {
        var m = V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, Head + ",\"kind\":\"node\",\"id\":\"Pay\""));
        Assert.Equal(StyleTargetMessageKind.Node, m!.Kind);
        Assert.Equal("Pay", m.Id);
        Assert.Null(m.FromId);
    }

    [Fact]
    public void StyleTarget_Subgraph()
    {
        var m = V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, Head + ",\"kind\":\"Subgraph\",\"id\":\"grp\""));
        Assert.Equal(StyleTargetMessageKind.Subgraph, m!.Kind);
        Assert.Equal("grp", m.Id);
    }

    [Fact]
    public void StyleTarget_EdgeWithOccurrence()
    {
        var m = V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, Head + ",\"kind\":\"edge\",\"from\":\"A\",\"to\":\"B\",\"occurrence\":2"));
        Assert.Equal(StyleTargetMessageKind.Edge, m!.Kind);
        Assert.Equal(("A", "B", 2), (m.FromId, m.ToId, m.Occurrence));
        Assert.Null(m.Id);
    }

    [Fact]
    public void StyleTarget_EdgeOccurrenceDefaultsToZero()
    {
        var m = V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, Head + ",\"kind\":\"edge\",\"from\":\"A\",\"to\":\"B\""));
        Assert.Equal(0, m!.Occurrence);
    }

    [Fact]
    public void StyleTarget_None()
    {
        var m = V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, Head + ",\"kind\":\"none\""));
        Assert.Equal(StyleTargetMessageKind.None, m!.Kind);
        Assert.Null(m.Id);
    }

    [Theory]
    [InlineData(",\"kind\":\"node\"")]                                   // node without id
    [InlineData(",\"kind\":\"subgraph\",\"id\":\"\"")]                    // blank id
    [InlineData(",\"kind\":\"edge\",\"from\":\"A\"")]                     // edge without to
    [InlineData(",\"kind\":\"edge\",\"to\":\"B\"")]                       // edge without from
    [InlineData(",\"kind\":\"edge\",\"from\":\"A\",\"to\":\"B\",\"occurrence\":-1")]
    [InlineData(",\"kind\":\"edge\",\"from\":\"A\",\"to\":\"B\",\"occurrence\":10001")]
    [InlineData(",\"kind\":\"edge\",\"from\":\"A\",\"to\":\"B\",\"occurrence\":\"many\"")]
    [InlineData(",\"kind\":\"class\",\"id\":\"A\"")]                      // unknown kind
    [InlineData("")]                                                     // no kind
    public void StyleTarget_Invalid_Null(string extra) =>
        Assert.Null(V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, Head + extra)));

    [Fact]
    public void StyleTarget_NegativeIndex_Null() =>
        Assert.Null(V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, "\"docId\":\"d\",\"diagramIndex\":-2,\"kind\":\"none\"")));

    [Fact]
    public void StyleTarget_IdOver200_Rejected() =>
        Assert.Null(V180WebMessages.ReadStyleTarget(Msg(WebMessageTypes.StyleTargetSelected, Head + ",\"kind\":\"node\",\"id\":\"" + Long(201) + "\"")));

    #endregion

    #region layoutPresetRequest

    [Theory]
    [InlineData("compact")]
    [InlineData("balanced")]
    [InlineData("spacious")]
    [InlineData("swimlane")]
    [InlineData("elk-hierarchical")]
    [InlineData("dagre-tb")]
    [InlineData("dagre-lr")]
    public void LayoutPreset_KnownIds(string id)
    {
        var m = V180WebMessages.ReadLayoutPresetRequest(Msg(WebMessageTypes.LayoutPresetRequest, Head + ",\"presetId\":\"" + id + "\""));
        Assert.Equal(id, m!.PresetId);
        Assert.False(m.IsRemove);
    }

    [Fact]
    public void LayoutPreset_Remove()
    {
        var m = V180WebMessages.ReadLayoutPresetRequest(Msg(WebMessageTypes.LayoutPresetRequest, Head + ",\"presetId\":\"remove\""));
        Assert.True(m!.IsRemove);
    }

    [Fact]
    public void LayoutPreset_CaseInsensitive_ReturnsLowerCase()
    {
        var m = V180WebMessages.ReadLayoutPresetRequest(Msg(WebMessageTypes.LayoutPresetRequest, Head + ",\"presetId\":\"Dagre-LR\""));
        Assert.Equal("dagre-lr", m!.PresetId);
    }

    [Theory]
    [InlineData(",\"presetId\":\"elk\"")]
    [InlineData(",\"presetId\":\"\"")]
    [InlineData(",\"presetId\":\"compact;rm\"")]
    [InlineData("")]
    public void LayoutPreset_Invalid_Null(string extra) =>
        Assert.Null(V180WebMessages.ReadLayoutPresetRequest(Msg(WebMessageTypes.LayoutPresetRequest, Head + extra)));

    [Fact]
    public void LayoutPreset_MissingIndex_Null() =>
        Assert.Null(V180WebMessages.ReadLayoutPresetRequest(Msg(WebMessageTypes.LayoutPresetRequest, "\"docId\":\"d\",\"presetId\":\"compact\"")));

    #endregion

    #region createSubDiagramRequest

    [Fact]
    public void CreateSubDiagram_Valid()
    {
        var m = V180WebMessages.ReadCreateSubDiagramRequest(Msg(WebMessageTypes.CreateSubDiagramRequest, "\"docId\":\"d\",\"diagramIndex\":1,\"nodeId\":\"Ledger\""));
        Assert.Equal(("d", 1, "Ledger"), (m!.DocId, m.DiagramIndex, m.NodeId));
    }

    [Theory]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":1")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":-1,\"nodeId\":\"A\"")]
    [InlineData("\"diagramIndex\":1,\"nodeId\":\"A\"")]
    [InlineData("\"docId\":\"d\",\"diagramIndex\":1,\"nodeId\":[1]")]
    public void CreateSubDiagram_Invalid_Null(string fields) =>
        Assert.Null(V180WebMessages.ReadCreateSubDiagramRequest(Msg(WebMessageTypes.CreateSubDiagramRequest, fields)));

    [Fact]
    public void CreateSubDiagram_NodeIdOver200_Rejected() =>
        Assert.Null(V180WebMessages.ReadCreateSubDiagramRequest(Msg(WebMessageTypes.CreateSubDiagramRequest, Head + ",\"nodeId\":\"" + Long(250) + "\"")));

    #endregion

    #region Junk

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("42")]
    public void Junk_NeverThrows(string raw)
    {
        WebMessageParser.TryParse(raw, out var message);
        Assert.Null(V180WebMessages.ReadDrillRequest(message));
        Assert.Null(V180WebMessages.ReadDrillNavigate(message));
        Assert.Null(V180WebMessages.ReadStyleTarget(message));
        Assert.Null(V180WebMessages.ReadLayoutPresetRequest(message));
        Assert.Null(V180WebMessages.ReadCreateSubDiagramRequest(message));
    }

    #endregion
}
