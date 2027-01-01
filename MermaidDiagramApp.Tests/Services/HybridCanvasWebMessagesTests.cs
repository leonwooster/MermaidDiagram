using System.Text.Json;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 <see cref="HybridCanvasWebMessages"/>: the 9 hybrid canvas page → host messages, with caps (label 500 / no
/// CR/LF, ids 200, titles 200, arrays 200, integer ranges), family checks and never-throwing parsing.
/// </summary>
public class HybridCanvasWebMessagesTests
{
    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static Dictionary<string, object?> Base(string type, string family) => new()
    {
        ["type"] = type,
        ["docId"] = "doc-1",
        ["diagramIndex"] = 2,
        ["family"] = family
    };

    private static string With(Dictionary<string, object?> fields, params (string Key, object? Value)[] extra)
    {
        var copy = new Dictionary<string, object?>(fields);
        foreach (var (key, value) in extra)
        {
            if (value is Missing) copy.Remove(key);
            else copy[key] = value;
        }
        return Json(copy);
    }

    private sealed class Missing { public static readonly Missing Value = new(); }

    // ---------------- canvasRenameLabel ----------------

    private static string Rename(string family, object target, object? label = null) =>
        With(Base(WebMessageTypes.CanvasRenameLabel, family), ("target", target), ("label", label ?? "New"));

    [Fact]
    public void Rename_Node()
    {
        var message = HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = " A " }))!;
        Assert.Equal(("doc-1", 2, "flowchart"), (message.DocId, message.DiagramIndex, message.Family));
        Assert.Equal(CanvasLabelTarget.ForNode("A"), message.Target);
        Assert.Equal("New", message.Label);
    }

    [Fact]
    public void Rename_Edge_DefaultAndExplicitOccurrence()
    {
        var a = HybridCanvasWebMessages.ReadRenameLabel(Rename("state", new { kind = "edge", from = "A", to = "B" }, ""))!;
        Assert.Equal(CanvasLabelTarget.ForEdge("A", "B", 0), a.Target);
        Assert.Equal(string.Empty, a.Label);
        var b = HybridCanvasWebMessages.ReadRenameLabel(Rename("er", new { kind = "edge", from = "A", to = "B", occ = 3 }))!;
        Assert.Equal(3, b.Target.Occurrence);
    }

    [Fact]
    public void Rename_Message_NeedsIndex()
    {
        var message = HybridCanvasWebMessages.ReadRenameLabel(Rename("sequence", new { kind = "message", index = 4 }, ""))!;
        Assert.Equal(CanvasLabelTarget.ForMessage(4), message.Target);
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("sequence", new { kind = "message" })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("sequence", new { kind = "message", index = -1 })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("sequence", new { kind = "message", index = 100001 })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("sequence", new { kind = "message", index = 1.5 })));
    }

    [Theory]
    [InlineData("node", "flowchart", true)]
    [InlineData("subgraph", "flowchart", true)]
    [InlineData("state", "state", true)]
    [InlineData("entity", "er", true)]
    [InlineData("class", "class", true)]
    [InlineData("node", "state", false)]
    [InlineData("state", "flowchart", false)]
    [InlineData("entity", "class", false)]
    [InlineData("class", "sequence", false)]
    [InlineData("participant", "sequence", false)]
    public void Rename_KindMustFitFamily(string kind, string family, bool ok) =>
        Assert.Equal(ok, HybridCanvasWebMessages.ReadRenameLabel(Rename(family, new { kind, id = "X" })) != null);

    [Fact]
    public void Rename_EdgeNotForSequence() =>
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("sequence", new { kind = "edge", from = "A", to = "B" })));

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("")]
    [InlineData("   ")]
    public void Rename_BadNodeLabels(string label) =>
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = "A" }, label)));

    [Fact]
    public void Rename_LabelCap_500NotCut()
    {
        Assert.NotNull(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = "A" }, new string('x', 500))));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = "A" }, new string('x', 501))));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = "A" }, 42)));
    }

    [Fact]
    public void Rename_IdCaps()
    {
        Assert.NotNull(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = new string('i', 200) })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = new string('i', 201) })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = "a\u0001b" })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "node", id = 5 })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", new { kind = "edge", from = "A", to = "B", occ = 10001 })));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(Rename("flowchart", "node")));
    }

    // ---------------- common fields ----------------

    [Fact]
    public void Common_DocIdCut_IndexRange_FamilyCase()
    {
        var longDoc = With(Base(WebMessageTypes.CanvasStateDelete, "STATE"), ("docId", new string('d', 300)), ("stateId", "S"));
        var message = HybridCanvasWebMessages.ReadStateDelete(longDoc)!;
        Assert.Equal(200, message.DocId.Length);
        Assert.Equal("state", message.Family);

        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "S"), ("diagramIndex", -1))));
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "S"), ("diagramIndex", "2"))));
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "S"), ("diagramIndex", 10001))));
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "S"), ("docId", " "))));
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "gantt"), ("stateId", "S"))));
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "S"), ("family", Missing.Value))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"docId\":\"d\"}")]
    [InlineData("{\"type\":5}")]
    public void Malformed_ReturnsNull(string? json)
    {
        Assert.Null(HybridCanvasWebMessages.Read(json));
        Assert.Null(HybridCanvasWebMessages.ReadRenameLabel(json));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(json));
    }

    [Fact]
    public void WrongType_ReturnsNull() =>
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateAdd, "state"), ("stateId", "S"))));

    [Fact]
    public void TooLarge_ReturnsNull() =>
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "S"), ("pad", new string(' ', 70000)))));

    [Fact]
    public void StringWrappedJson_IsAccepted()
    {
        var inner = With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "S"));
        Assert.NotNull(HybridCanvasWebMessages.ReadStateDelete(JsonSerializer.Serialize(inner)));
    }

    [Fact]
    public void Read_DispatchesAllNineTypes()
    {
        var messages = new[]
        {
            Rename("flowchart", new { kind = "node", id = "A" }),
            With(Base(WebMessageTypes.CanvasAddConnectedNode, "flowchart"), ("fromId", "A"), ("label", "L"), ("shape", "rect"), ("edgeStyle", "arrow")),
            With(Base(WebMessageTypes.CanvasMoveToSubgraph, "flowchart"), ("nodeId", "A"), ("subgraphId", "s")),
            With(Base(WebMessageTypes.CanvasAddSubgraph, "flowchart"), ("title", "T"), ("nodeIds", new[] { "A" })),
            With(Base(WebMessageTypes.CanvasSetEdgeStyle, "flowchart"), ("from", "A"), ("to", "B"), ("occ", 0), ("edgeStyle", "thick")),
            With(Base(WebMessageTypes.CanvasStateAdd, "state"), ("label", "L")),
            With(Base(WebMessageTypes.CanvasStateConnect, "state"), ("fromId", "[*]"), ("toId", "A")),
            With(Base(WebMessageTypes.CanvasStateDelete, "state"), ("stateId", "A")),
            With(Base(WebMessageTypes.CanvasStateDeleteTransition, "state"), ("from", "A"), ("to", "B"), ("occ", 1))
        };
        var types = new[]
        {
            typeof(CanvasRenameLabelMessage), typeof(CanvasAddConnectedNodeMessage), typeof(CanvasMoveToSubgraphMessage), typeof(CanvasAddSubgraphMessage),
            typeof(CanvasSetEdgeStyleMessage), typeof(CanvasStateAddMessage), typeof(CanvasStateConnectMessage), typeof(CanvasStateDeleteMessage),
            typeof(CanvasStateDeleteTransitionMessage)
        };
        for (var i = 0; i < messages.Length; i++)
        {
            var read = HybridCanvasWebMessages.Read(messages[i]);
            Assert.NotNull(read);
            Assert.IsType(types[i], read);
            Assert.Equal("doc-1", read!.DocId);
        }
        Assert.Equal(9, HybridCanvasWebMessages.MessageTypes.Count);
        Assert.All(HybridCanvasWebMessages.MessageTypes, t => Assert.True(HybridCanvasWebMessages.IsHybridCanvasType(t)));
        Assert.False(HybridCanvasWebMessages.IsHybridCanvasType(WebMessageTypes.CanvasAddNode));
    }

    // ---------------- other readers ----------------

    [Fact]
    public void AddConnected_FieldsAndWhitelists()
    {
        var baseFields = Base(WebMessageTypes.CanvasAddConnectedNode, "flowchart");
        var ok = HybridCanvasWebMessages.ReadAddConnectedNode(With(baseFields, ("fromId", "A"), ("label", "L"), ("shape", "ROUNDED"), ("edgeStyle", "Dotted"), ("edgeLabel", " yes ")))!;
        Assert.Equal(("A", "L", "rounded", "dotted", "yes"), (ok.FromId, ok.Label, ok.Shape, ok.EdgeStyle, ok.EdgeLabel));
        Assert.Null(HybridCanvasWebMessages.ReadAddConnectedNode(With(baseFields, ("fromId", "A"), ("label", "L"), ("shape", "hexagon"), ("edgeStyle", "arrow"))));
        Assert.Null(HybridCanvasWebMessages.ReadAddConnectedNode(With(baseFields, ("fromId", "A"), ("label", "L"), ("shape", "rect"), ("edgeStyle", "wavy"))));
        Assert.Null(HybridCanvasWebMessages.ReadAddConnectedNode(With(baseFields, ("fromId", "A"), ("label", "L"), ("shape", "rect"), ("edgeStyle", "arrow"), ("edgeLabel", "a\nb"))));
        Assert.Null(HybridCanvasWebMessages.ReadAddConnectedNode(With(Base(WebMessageTypes.CanvasAddConnectedNode, "state"), ("fromId", "A"), ("label", "L"), ("shape", "rect"), ("edgeStyle", "arrow"))));
        var blankEdge = HybridCanvasWebMessages.ReadAddConnectedNode(With(baseFields, ("fromId", "A"), ("label", "L"), ("shape", "rect"), ("edgeStyle", "arrow"), ("edgeLabel", "  ")))!;
        Assert.Null(blankEdge.EdgeLabel);
    }

    [Theory]
    [InlineData("flowchart", null, true, null)]
    [InlineData("flowchart", "", true, null)]
    [InlineData("state", "P", true, "P")]
    [InlineData("er", "s", false, null)]
    public void MoveToSubgraph_TopLevelAndFamilies(string family, string? subgraph, bool ok, string? expected)
    {
        var json = With(Base(WebMessageTypes.CanvasMoveToSubgraph, family), ("nodeId", "A"), ("subgraphId", subgraph));
        var message = HybridCanvasWebMessages.ReadMoveToSubgraph(json);
        Assert.Equal(ok, message != null);
        if (ok) Assert.Equal(expected, message!.SubgraphId);
    }

    [Fact]
    public void MoveToSubgraph_BadSubgraphId()
    {
        var baseFields = Base(WebMessageTypes.CanvasMoveToSubgraph, "flowchart");
        Assert.Null(HybridCanvasWebMessages.ReadMoveToSubgraph(With(baseFields, ("nodeId", "A"), ("subgraphId", 3))));
        Assert.Null(HybridCanvasWebMessages.ReadMoveToSubgraph(With(baseFields, ("nodeId", "A"), ("subgraphId", new string('s', 201)))));
        Assert.Null(HybridCanvasWebMessages.ReadMoveToSubgraph(With(baseFields, ("subgraphId", "s"))));
        Assert.NotNull(HybridCanvasWebMessages.ReadMoveToSubgraph(With(baseFields, ("nodeId", "A"), ("subgraphId", Missing.Value))));
    }

    [Fact]
    public void AddSubgraph_ArrayCapsAndDedupe()
    {
        var baseFields = Base(WebMessageTypes.CanvasAddSubgraph, "flowchart");
        var message = HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", " Group "), ("nodeIds", new[] { "A", "B", "A" })))!;
        Assert.Equal("Group", message.Title);
        Assert.Equal(new[] { "A", "B" }, message.NodeIds);
        Assert.NotNull(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", "T"), ("nodeIds", Enumerable.Range(0, 200).Select(i => "n" + i).ToArray()))));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", "T"), ("nodeIds", Enumerable.Range(0, 201).Select(i => "n" + i).ToArray()))));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", "T"), ("nodeIds", Array.Empty<string>()))));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", "T"), ("nodeIds", new object[] { "A", 1 }))));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", "T"), ("nodeIds", "A"))));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", new string('t', 201)), ("nodeIds", new[] { "A" }))));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", "a\nb"), ("nodeIds", new[] { "A" }))));
        Assert.Null(HybridCanvasWebMessages.ReadAddSubgraph(With(baseFields, ("title", " "), ("nodeIds", new[] { "A" }))));
    }

    [Fact]
    public void SetEdgeStyle_Reader()
    {
        var baseFields = Base(WebMessageTypes.CanvasSetEdgeStyle, "flowchart");
        var message = HybridCanvasWebMessages.ReadSetEdgeStyle(With(baseFields, ("from", "A"), ("to", "B"), ("occ", 2), ("edgeStyle", "THICK")))!;
        Assert.Equal(("A", "B", 2, "thick"), (message.From, message.To, message.Occurrence, message.EdgeStyle));
        Assert.Equal(0, HybridCanvasWebMessages.ReadSetEdgeStyle(With(baseFields, ("from", "A"), ("to", "B"), ("edgeStyle", "arrow")))!.Occurrence);
        Assert.Null(HybridCanvasWebMessages.ReadSetEdgeStyle(With(baseFields, ("from", "A"), ("to", "B"), ("occ", -1), ("edgeStyle", "arrow"))));
        Assert.Null(HybridCanvasWebMessages.ReadSetEdgeStyle(With(baseFields, ("from", "A"), ("to", "B"), ("occ", "1"), ("edgeStyle", "arrow"))));
    }

    [Fact]
    public void StateReaders()
    {
        var add = HybridCanvasWebMessages.ReadStateAdd(With(Base(WebMessageTypes.CanvasStateAdd, "state"), ("label", "New"), ("parentId", "P")))!;
        Assert.Equal(("New", "P"), (add.Label, add.ParentId));
        Assert.Null(HybridCanvasWebMessages.ReadStateAdd(With(Base(WebMessageTypes.CanvasStateAdd, "state"), ("label", ""))));
        Assert.Null(HybridCanvasWebMessages.ReadStateAdd(With(Base(WebMessageTypes.CanvasStateAdd, "flowchart"), ("label", "x"))));

        var connect = HybridCanvasWebMessages.ReadStateConnect(With(Base(WebMessageTypes.CanvasStateConnect, "state"), ("fromId", "A"), ("toId", "[*]"), ("label", "go")))!;
        Assert.Equal(("A", "[*]", "go"), (connect.FromId, connect.ToId, connect.Label));
        Assert.Null(HybridCanvasWebMessages.ReadStateConnect(With(Base(WebMessageTypes.CanvasStateConnect, "state"), ("fromId", "A"), ("toId", "B"), ("label", new string('x', 501)))));

        var transition = HybridCanvasWebMessages.ReadStateDeleteTransition(With(Base(WebMessageTypes.CanvasStateDeleteTransition, "state"), ("from", "__start"), ("to", "A")))!;
        Assert.Equal(("__start", "A", 0), (transition.From, transition.To, transition.Occurrence));
        Assert.Null(HybridCanvasWebMessages.ReadStateDeleteTransition(With(Base(WebMessageTypes.CanvasStateDeleteTransition, "state"), ("from", "A"), ("to", "B"), ("occ", 10001))));
        Assert.Null(HybridCanvasWebMessages.ReadStateDelete(With(Base(WebMessageTypes.CanvasStateDelete, "state"))));
    }

    [Property(MaxTest = 300)]
    public void Property_RandomJson_NeverThrows(string? raw, byte pick)
    {
        var type = HybridCanvasWebMessages.MessageTypes[pick % 9];
        var json = "{\"type\":\"" + type + "\",\"docId\":\"d\",\"diagramIndex\":0,\"family\":\"flowchart\",\"x\":" + JsonSerializer.Serialize(raw) + "," + (raw ?? string.Empty);
        HybridCanvasWebMessages.Read(json);
        HybridCanvasWebMessages.Read(raw);
        HybridCanvasWebMessages.ReadRenameLabel(raw);
        HybridCanvasWebMessages.ReadAddSubgraph(raw);
    }

    [Property(MaxTest = 200)]
    public void Property_RandomFieldValues_NeverThrow(string? a, string? b, int n, bool flag)
    {
        var fields = new Dictionary<string, object?>
        {
            ["type"] = flag ? WebMessageTypes.CanvasRenameLabel : WebMessageTypes.CanvasAddSubgraph,
            ["docId"] = a,
            ["diagramIndex"] = n,
            ["family"] = b,
            ["target"] = new Dictionary<string, object?> { ["kind"] = a, ["id"] = b, ["from"] = a, ["to"] = b, ["occ"] = n, ["index"] = n },
            ["label"] = a,
            ["title"] = b,
            ["nodeIds"] = new[] { a, b }
        };
        var message = HybridCanvasWebMessages.Read(Json(fields));
        if (message is CanvasRenameLabelMessage rename)
        {
            Assert.True(rename.Label.Length <= HybridCanvasWebMessages.MaxLabelLength);
            Assert.DoesNotContain('\n', rename.Label);
        }
    }
}
