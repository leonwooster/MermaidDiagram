using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.6 page→host messages (§5.3): the type constants and the typed, capped readers in
/// <see cref="CanvasWebMessages"/> for Canvas Edit and the diagram diff overlay. Junk, missing
/// or out-of-range fields make the reader return null.
/// </summary>
public class WebMessageParserV160Tests
{
    private static WebMessage Msg(string json)
    {
        Assert.True(WebMessageParser.TryParse(json, out var message));
        return message!;
    }

    [Fact]
    public void Constants_MatchPageContract()
    {
        Assert.Equal("canvasAddNode", WebMessageTypes.CanvasAddNode);
        Assert.Equal("canvasConnectNodes", WebMessageTypes.CanvasConnectNodes);
        Assert.Equal("canvasChangeNodeShape", WebMessageTypes.CanvasChangeNodeShape);
        Assert.Equal("canvasDeleteNode", WebMessageTypes.CanvasDeleteNode);
        Assert.Equal("canvasDeleteEdge", WebMessageTypes.CanvasDeleteEdge);
        Assert.Equal("canvasPreferences", WebMessageTypes.CanvasPreferences);
        Assert.Equal("canvasExit", WebMessageTypes.CanvasExit);
        Assert.Equal("diagramDiffExit", WebMessageTypes.DiagramDiffExit);
        Assert.Equal("diagramDiffPreferences", WebMessageTypes.DiagramDiffPreferences);
    }

    [Fact]
    public void Whitelists()
    {
        Assert.Equal(new[] { "rect", "rounded", "diamond", "database", "circle" }, CanvasWebMessages.Shapes);
        Assert.Equal(new[] { "arrow", "dotted", "thick" }, CanvasWebMessages.EdgeStyles);
    }

    [Fact]
    public void ExitMessages_ParseByType()
    {
        Assert.Equal(WebMessageTypes.CanvasExit, Msg("""{"type":"canvasExit"}""").Type);
        Assert.Equal(WebMessageTypes.DiagramDiffExit, Msg(System.Text.Json.JsonSerializer.Serialize("""{"type":"diagramDiffExit"}""")).Type);
    }

    #region canvasAddNode

    [Fact]
    public void AddNode_ReadsAllFields()
    {
        var m = CanvasWebMessages.ReadAddNode(Msg("""{"type":"canvasAddNode","docId":"doc-1","diagramIndex":2,"label":"Check stock","shape":"Diamond","id":"C1"}"""));

        Assert.Equal(new CanvasAddNodeMessage("doc-1", 2, "Check stock", "diamond", "C1"), m);
    }

    [Fact]
    public void AddNode_IdIsOptional_AndOverlongIdIsDropped()
    {
        Assert.Null(CanvasWebMessages.ReadAddNode(Msg("""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":"X","shape":"rect"}"""))!.Id);
        var longId = new string('a', 65);
        Assert.Null(CanvasWebMessages.ReadAddNode(Msg($$"""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":"X","shape":"rect","id":"{{longId}}"}"""))!.Id);
        var maxId = new string('a', 64);
        Assert.Equal(maxId, CanvasWebMessages.ReadAddNode(Msg($$"""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":"X","shape":"rect","id":"{{maxId}}"}"""))!.Id);
    }

    [Fact]
    public void AddNode_LabelIsCappedAt500()
    {
        var label = new string('x', 900);
        var m = CanvasWebMessages.ReadAddNode(Msg($$"""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":"{{label}}","shape":"circle"}"""));
        Assert.Equal(500, m!.Label.Length);
    }

    [Theory]
    [InlineData("""{"type":"canvasAddNode","diagramIndex":0,"label":"X","shape":"rect"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"","diagramIndex":0,"label":"X","shape":"rect"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"d","label":"X","shape":"rect"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"d","diagramIndex":-1,"label":"X","shape":"rect"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"d","diagramIndex":"abc","label":"X","shape":"rect"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":"   ","shape":"rect"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":{"x":1},"shape":"rect"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":"X","shape":"hexagon"}""")]
    [InlineData("""{"type":"canvasAddNode","docId":"d","diagramIndex":0,"label":"X"}""")]
    [InlineData("""{"type":"canvasDeleteNode","docId":"d","diagramIndex":0,"label":"X","shape":"rect"}""")]
    public void AddNode_Junk_IsNull(string json)
    {
        Assert.Null(CanvasWebMessages.ReadAddNode(Msg(json)));
    }

    [Fact]
    public void Readers_AcceptNull()
    {
        Assert.Null(CanvasWebMessages.ReadAddNode(null));
        Assert.Null(CanvasWebMessages.ReadConnectNodes(null));
        Assert.Null(CanvasWebMessages.ReadChangeNodeShape(null));
        Assert.Null(CanvasWebMessages.ReadDeleteNode(null));
        Assert.Null(CanvasWebMessages.ReadDeleteEdge(null));
        Assert.Null(CanvasWebMessages.ReadPreferences(null));
        Assert.Null(CanvasWebMessages.ReadDiagramDiffPreferences(null));
    }

    #endregion

    #region canvasConnectNodes

    [Fact]
    public void ConnectNodes_ReadsAllFields()
    {
        var m = CanvasWebMessages.ReadConnectNodes(Msg("""{"type":"canvasConnectNodes","docId":"d","diagramIndex":1,"fromId":"A","toId":"B","edgeStyle":"dotted","label":"yes"}"""));
        Assert.Equal(new CanvasConnectNodesMessage("d", 1, "A", "B", "dotted", "yes"), m);
    }

    [Fact]
    public void ConnectNodes_LabelOptional_IdsCappedAt200()
    {
        var longId = new string('n', 300);
        var m = CanvasWebMessages.ReadConnectNodes(Msg($$"""{"type":"canvasConnectNodes","docId":"d","diagramIndex":0,"fromId":"{{longId}}","toId":7,"edgeStyle":"THICK"}"""));

        Assert.NotNull(m);
        Assert.Equal(200, m!.FromId.Length);
        Assert.Equal("7", m.ToId);
        Assert.Equal("thick", m.EdgeStyle);
        Assert.Null(m.Label);
    }

    [Theory]
    [InlineData("""{"type":"canvasConnectNodes","docId":"d","diagramIndex":0,"toId":"B","edgeStyle":"arrow"}""")]
    [InlineData("""{"type":"canvasConnectNodes","docId":"d","diagramIndex":0,"fromId":"A","toId":" ","edgeStyle":"arrow"}""")]
    [InlineData("""{"type":"canvasConnectNodes","docId":"d","diagramIndex":0,"fromId":"A","toId":"B","edgeStyle":"wavy"}""")]
    [InlineData("""{"type":"canvasConnectNodes","docId":"d","diagramIndex":0,"fromId":"A","toId":"B"}""")]
    [InlineData("""{"type":"canvasConnectNodes","docId":"d","fromId":"A","toId":"B","edgeStyle":"arrow"}""")]
    public void ConnectNodes_Junk_IsNull(string json)
    {
        Assert.Null(CanvasWebMessages.ReadConnectNodes(Msg(json)));
    }

    #endregion

    #region canvasChangeNodeShape / canvasDeleteNode / canvasDeleteEdge

    [Fact]
    public void ChangeNodeShape_ReadsAndValidates()
    {
        Assert.Equal(new CanvasChangeNodeShapeMessage("d", 0, "A", "database"),
            CanvasWebMessages.ReadChangeNodeShape(Msg("""{"type":"canvasChangeNodeShape","docId":"d","diagramIndex":0,"nodeId":"A","shape":"database"}""")));
        Assert.Null(CanvasWebMessages.ReadChangeNodeShape(Msg("""{"type":"canvasChangeNodeShape","docId":"d","diagramIndex":0,"nodeId":"A","shape":"cloud"}""")));
        Assert.Null(CanvasWebMessages.ReadChangeNodeShape(Msg("""{"type":"canvasChangeNodeShape","docId":"d","diagramIndex":0,"shape":"rect"}""")));
    }

    [Fact]
    public void DeleteNode_ReadsAndValidates()
    {
        Assert.Equal(new CanvasDeleteNodeMessage("d", 3, "A"),
            CanvasWebMessages.ReadDeleteNode(Msg("""{"type":"canvasDeleteNode","docId":"d","diagramIndex":3,"nodeId":"A"}""")));
        Assert.Null(CanvasWebMessages.ReadDeleteNode(Msg("""{"type":"canvasDeleteNode","docId":"d","diagramIndex":3,"nodeId":null}""")));
        Assert.Null(CanvasWebMessages.ReadDeleteNode(Msg("""{"type":"canvasDeleteNode","docId":["d"],"diagramIndex":3,"nodeId":"A"}""")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(10000)]
    public void DeleteEdge_OccurrenceInRange(int occurrence)
    {
        var m = CanvasWebMessages.ReadDeleteEdge(Msg($$"""{"type":"canvasDeleteEdge","docId":"d","diagramIndex":0,"fromId":"A","toId":"B","occurrence":{{occurrence}}}"""));
        Assert.Equal(new CanvasDeleteEdgeMessage("d", 0, "A", "B", occurrence), m);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("10001")]
    [InlineData("\"abc\"")]
    [InlineData("null")]
    [InlineData("1e300")]
    public void DeleteEdge_BadOccurrence_IsNull(string occurrence)
    {
        Assert.Null(CanvasWebMessages.ReadDeleteEdge(Msg($$"""{"type":"canvasDeleteEdge","docId":"d","diagramIndex":0,"fromId":"A","toId":"B","occurrence":{{occurrence}}}""")));
    }

    [Fact]
    public void DeleteEdge_MissingOccurrence_IsNull()
    {
        Assert.Null(CanvasWebMessages.ReadDeleteEdge(Msg("""{"type":"canvasDeleteEdge","docId":"d","diagramIndex":0,"fromId":"A","toId":"B"}""")));
    }

    #endregion

    #region Preferences

    [Fact]
    public void CanvasPreferences_EitherValue()
    {
        Assert.Equal(new CanvasPreferencesMessage("rounded", "arrow"),
            CanvasWebMessages.ReadPreferences(Msg("""{"type":"canvasPreferences","shape":"rounded","edgeStyle":"arrow"}""")));
        Assert.Equal(new CanvasPreferencesMessage(null, "dotted"),
            CanvasWebMessages.ReadPreferences(Msg("""{"type":"canvasPreferences","shape":"blob","edgeStyle":"dotted"}""")));
        Assert.Null(CanvasWebMessages.ReadPreferences(Msg("""{"type":"canvasPreferences","shape":"blob"}""")));
        Assert.Null(CanvasWebMessages.ReadPreferences(Msg("""{"type":"canvasPreferences"}""")));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("\"true\"", true)]
    public void DiagramDiffPreferences_ReadsBool(string value, bool expected)
    {
        var m = CanvasWebMessages.ReadDiagramDiffPreferences(Msg($$"""{"type":"diagramDiffPreferences","dimUnchanged":{{value}}}"""));
        Assert.Equal(new DiagramDiffPreferencesMessage(expected), m);
    }

    [Theory]
    [InlineData("""{"type":"diagramDiffPreferences"}""")]
    [InlineData("""{"type":"diagramDiffPreferences","dimUnchanged":1}""")]
    [InlineData("""{"type":"diagramDiffPreferences","dimUnchanged":"abc"}""")]
    [InlineData("""{"type":"diagramDiffPreferences","dimUnchanged":null}""")]
    [InlineData("""{"type":"canvasPreferences","dimUnchanged":true}""")]
    public void DiagramDiffPreferences_Junk_IsNull(string json)
    {
        Assert.Null(CanvasWebMessages.ReadDiagramDiffPreferences(Msg(json)));
    }

    #endregion
}
