using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class CoEditProtocolTests
{
    private static CoEditMessage Parse(string json, CoEditDirection direction = CoEditDirection.Any)
    {
        Assert.True(CoEditProtocol.TryParse(json, direction, out var message, out var error), $"expected valid: {json} ({error})");
        Assert.Null(error);
        return message!;
    }

    private static string Fails(string? json, CoEditDirection direction = CoEditDirection.Any)
    {
        Assert.False(CoEditProtocol.TryParse(json, direction, out var message, out var error), $"expected invalid: {json}");
        Assert.Null(message);
        Assert.NotNull(error);
        return error!;
    }

    private static T RoundTrip<T>(T message) where T : CoEditMessage
    {
        var json = CoEditProtocol.Serialize(message);
        Assert.False(string.IsNullOrEmpty(json));
        return Assert.IsType<T>(Parse(json));
    }

    // ---------- join ----------

    [Fact]
    public void Join_Valid_ParsesAllFields()
    {
        var join = Assert.IsType<CoEditJoin>(Parse("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","pin":"1234","role":"viewer","client":"MermaidDiagram/1.8.0"}"""));
        Assert.Equal("K7MQ2P", join.Room);
        Assert.Equal("Ann", join.Name);
        Assert.Equal("1234", join.Pin);
        Assert.Equal(CoEditRole.ReadOnlyViewer, join.Role);
        Assert.Equal("MermaidDiagram/1.8.0", join.Client);
    }

    [Fact]
    public void Join_RoomIsNormalized_AndPinAndClientOptional()
    {
        var join = Assert.IsType<CoEditJoin>(Parse("""{"t":"join","v":1,"room":"k7m-q2p","name":"Ann","role":"editor"}"""));
        Assert.Equal("K7MQ2P", join.Room);
        Assert.Null(join.Pin);
        Assert.Equal(string.Empty, join.Client);
        Assert.Equal(CoEditRole.Editor, join.Role);
    }

    [Fact]
    public void Join_ControlCharactersStrippedFromName()
    {
        var join = Assert.IsType<CoEditJoin>(Parse("{\"t\":\"join\",\"v\":1,\"room\":\"K7MQ2P\",\"name\":\"  A\\u0000n\\u202En\\t \",\"role\":\"editor\"}"));
        Assert.Equal("Ann", join.Name);
    }

    [Theory]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2","name":"Ann","role":"editor"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2I","name":"Ann","role":"editor"}""")]
    [InlineData("""{"t":"join","v":1,"name":"Ann","role":"editor"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"","role":"editor"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"   ","role":"editor"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","role":"editor"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"host"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"admin"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"editor","pin":"123"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"editor","pin":"123456789"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"editor","pin":"12a4"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"editor","pin":1234}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":42,"role":"editor"}""")]
    [InlineData("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"editor","client":7}""")]
    public void Join_Invalid_IsProtocolError(string json)
    {
        Assert.Equal(CoEditErrorCodes.Protocol, Fails(json));
    }

    [Fact]
    public void Join_NameOver40Chars_Rejected_40Accepted()
    {
        var forty = new string('a', 40);
        Assert.IsType<CoEditJoin>(Parse($$"""{"t":"join","v":1,"room":"K7MQ2P","name":"{{forty}}","role":"editor"}"""));
        Fails($$"""{"t":"join","v":1,"room":"K7MQ2P","name":"{{forty}}b","role":"editor"}""");
    }

    [Fact]
    public void Join_ClientOver40Chars_Rejected()
    {
        Fails($$"""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"editor","client":"{{new string('c', 41)}}"}""");
    }

    [Fact]
    public void Join_NotAcceptedFromServer()
    {
        Fails("""{"t":"join","v":1,"room":"K7MQ2P","name":"Ann","role":"editor"}""", CoEditDirection.ServerToClient);
    }

    [Fact]
    public void Join_ToString_NeverPrintsPin()
    {
        var join = new CoEditJoin("K7MQ2P", "Ann", "987654", CoEditRole.Editor, "x");
        Assert.DoesNotContain("987654", join.ToString());
    }

    [Fact]
    public void Join_RoundTrips()
    {
        var back = RoundTrip(new CoEditJoin("K7MQ2P", "Ann", "4321", CoEditRole.ReadOnlyViewer, "MermaidDiagram/1.8.0"));
        Assert.Equal("4321", back.Pin);
        Assert.Equal(CoEditRole.ReadOnlyViewer, back.Role);
    }

    // ---------- envelope ----------

    [Theory]
    [InlineData("""{"v":1,"room":"K7MQ2P"}""")]
    [InlineData("""{"t":"join","room":"K7MQ2P","name":"Ann","role":"editor"}""")]
    [InlineData("""{"t":"join","v":2,"room":"K7MQ2P","name":"Ann","role":"editor"}""")]
    [InlineData("""{"t":"join","v":"1","room":"K7MQ2P","name":"Ann","role":"editor"}""")]
    [InlineData("""{"t":"join","v":1.5,"room":"K7MQ2P","name":"Ann","role":"editor"}""")]
    [InlineData("""{"t":5,"v":1}""")]
    [InlineData("""{"t":"teleport","v":1}""")]
    [InlineData("""{"t":"JOIN","v":1,"room":"K7MQ2P","name":"Ann","role":"editor"}""")]
    [InlineData("""[1,2,3]""")]
    [InlineData("\"join\"")]
    [InlineData("null")]
    [InlineData("{not json")]
    [InlineData("""{"t":"join","v":1,} """)]
    [InlineData("""{"t":"join","v":1 /* c */}""")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Envelope_Invalid_IsProtocolError(string? json)
    {
        Assert.Equal(CoEditErrorCodes.Protocol, Fails(json));
    }

    [Fact]
    public void Depth_EightAllowed_NineRejected()
    {
        // root(1) + 6 nested objects = depth 7 under "x" → OK; deeper than 8 → rejected
        var ok = "{\"t\":\"cursor_update\",\"v\":1,\"line\":1,\"column\":1,\"x\":" + new string('[', 7) + new string(']', 7) + "}";
        Assert.IsType<CoEditCursor>(Parse(ok));
        var deep = "{\"t\":\"cursor_update\",\"v\":1,\"line\":1,\"column\":1,\"x\":" + new string('[', 8) + new string(']', 8) + "}";
        Fails(deep);
    }

    [Fact]
    public void TooLongMessage_IsTooLarge()
    {
        var json = "{\"t\":\"doc_sync\",\"v\":1,\"baseRevision\":1,\"text\":\"" + new string('a', CoEditLimits.MaxMessageBytes) + "\"}";
        Assert.Equal(CoEditErrorCodes.TooLarge, Fails(json));
    }

    [Fact]
    public void Serialize_StartsWithTypeAndVersion_CamelCase()
    {
        var json = CoEditProtocol.Serialize(new CoEditDocSync(3, "x"));
        Assert.StartsWith("{\"t\":\"doc_sync\",\"v\":1,", json);
        Assert.Contains("\"baseRevision\":3", json);
    }

    [Fact]
    public void Serialize_Null_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, CoEditProtocol.Serialize(null));
    }

    // ---------- doc_sync ----------

    [Fact]
    public void DocSync_ClientForm()
    {
        var sync = Assert.IsType<CoEditDocSync>(Parse("""{"t":"doc_sync","v":1,"baseRevision":0,"text":"graph TD\nA-->B"}""", CoEditDirection.ClientToServer));
        Assert.Equal(0, sync.BaseRevision);
        Assert.Equal("graph TD\nA-->B", sync.Text);
    }

    [Fact]
    public void DocSync_ServerForm()
    {
        var doc = Assert.IsType<CoEditDocBroadcast>(Parse("""{"t":"doc_sync","v":1,"revision":7,"text":"x","authorId":"p2","merged":true,"conflict":false}""", CoEditDirection.ServerToClient));
        Assert.Equal(7, doc.Revision);
        Assert.Equal("p2", doc.AuthorId);
        Assert.True(doc.Merged);
        Assert.False(doc.Conflict);
    }

    [Theory]
    [InlineData("""{"t":"doc_sync","v":1,"baseRevision":-1,"text":"x"}""")]
    [InlineData("""{"t":"doc_sync","v":1,"baseRevision":"3","text":"x"}""")]
    [InlineData("""{"t":"doc_sync","v":1,"baseRevision":1.5,"text":"x"}""")]
    [InlineData("""{"t":"doc_sync","v":1,"baseRevision":1}""")]
    [InlineData("""{"t":"doc_sync","v":1,"baseRevision":1,"text":null}""")]
    [InlineData("""{"t":"doc_sync","v":1,"baseRevision":1,"text":5}""")]
    [InlineData("""{"t":"doc_sync","v":1,"revision":2,"text":"x","authorId":"p1","merged":false,"conflict":false}""")]
    public void DocSync_InvalidFromClient(string json)
    {
        Fails(json, CoEditDirection.ClientToServer);
    }

    [Theory]
    [InlineData("""{"t":"doc_sync","v":1,"revision":0,"text":"x","authorId":"p1","merged":false,"conflict":false}""")]
    [InlineData("""{"t":"doc_sync","v":1,"revision":2,"text":"x","authorId":"q1","merged":false,"conflict":false}""")]
    [InlineData("""{"t":"doc_sync","v":1,"revision":2,"text":"x","authorId":"p1","merged":"no","conflict":false}""")]
    [InlineData("""{"t":"doc_sync","v":1,"revision":2,"text":"x","authorId":"p1","merged":false}""")]
    [InlineData("""{"t":"doc_sync","v":1,"baseRevision":2,"text":"x"}""")]
    public void DocSync_InvalidFromServer(string json)
    {
        Fails(json, CoEditDirection.ServerToClient);
    }

    [Fact]
    public void DocSync_OverDocumentCap_IsTooLarge()
    {
        var text = new string('x', CoEditLimits.MaxDocumentBytes + 1);
        var json = CoEditProtocol.Serialize(new CoEditDocSync(1, text));
        Assert.Equal(CoEditErrorCodes.TooLarge, Fails(json));
    }

    [Fact]
    public void DocSync_MultiByteTextCountsUtf8Bytes()
    {
        // 310,000 × 3-byte chars ≈ 930 KB of UTF-8, fewer than 900 K UTF-16 chars
        var text = new string('€', 310_000);
        Assert.False(CoEditProtocol.IsDocumentWithinLimit(text));
        Assert.True(CoEditProtocol.IsDocumentWithinLimit(new string('€', 300_000)));
    }

    [Fact]
    public void DocSync_SpecialCharacters_RoundTrip()
    {
        var text = "graph TD\r\n  A[\"quote \\\" back\\slash\"] --> B{{😀 emoji}}\n\t<script>\u0001";
        var back = RoundTrip(new CoEditDocSync(5, text));
        Assert.Equal(text, back.Text);
        var broadcast = RoundTrip(new CoEditDocBroadcast(9, text, "host", false, true));
        Assert.Equal(text, broadcast.Text);
        Assert.True(broadcast.Conflict);
    }

    [Fact]
    public void DocSync_LoneSurrogate_StillSerializes()
    {
        var json = CoEditProtocol.Serialize(new CoEditDocSync(1, "a\uD800b"));
        Assert.False(string.IsNullOrEmpty(json));
        var back = Assert.IsType<CoEditDocSync>(Parse(json));
        Assert.Equal(3, back.Text.Length);
    }

    [Fact]
    public void DocSync_ToString_HidesText()
    {
        Assert.DoesNotContain("secret-diagram", new CoEditDocSync(1, "secret-diagram").ToString());
        Assert.DoesNotContain("secret-diagram", new CoEditDocBroadcast(1, "secret-diagram", "p1", false, false).ToString());
    }

    // ---------- cursor_update ----------

    [Fact]
    public void Cursor_ClientForm_IgnoresClaimedIdentity()
    {
        var cursor = Assert.IsType<CoEditCursor>(Parse("""{"t":"cursor_update","v":1,"line":12,"column":4,"selectionLength":3,"nodeId":"A","peerId":"p9","name":"Mallory","color":3}""", CoEditDirection.ClientToServer));
        Assert.Equal(12, cursor.Line);
        Assert.Equal(4, cursor.Column);
        Assert.Equal(3, cursor.SelectionLength);
        Assert.Equal("A", cursor.NodeId);
        Assert.Null(cursor.PeerId);
        Assert.Null(cursor.Name);
    }

    [Fact]
    public void Cursor_ServerForm_RoundTrips()
    {
        var back = RoundTrip(new CoEditCursor(3, 9, null, "node_1") { PeerId = "p2", Name = "Bo", Color = 4 });
        Assert.Equal("p2", back.PeerId);
        Assert.Equal("Bo", back.Name);
        Assert.Equal(4, back.Color);
        Assert.Null(back.SelectionLength);
    }

    [Theory]
    [InlineData("""{"t":"cursor_update","v":1,"line":0,"column":1}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":1,"column":0}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":"1","column":1}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":1,"column":1,"selectionLength":-1}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":1,"column":1,"nodeId":""}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":1,"column":1,"nodeId":"a\u0007b"}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":99999999999,"column":1}""")]
    [InlineData("""{"t":"cursor_update","v":1,"column":1}""")]
    public void Cursor_Invalid(string json)
    {
        Fails(json, CoEditDirection.ClientToServer);
    }

    [Fact]
    public void Cursor_NodeIdCap200()
    {
        Assert.IsType<CoEditCursor>(Parse($$"""{"t":"cursor_update","v":1,"line":1,"column":1,"nodeId":"{{new string('n', 200)}}"}"""));
        Fails($$"""{"t":"cursor_update","v":1,"line":1,"column":1,"nodeId":"{{new string('n', 201)}}"}""");
    }

    [Theory]
    [InlineData("""{"t":"cursor_update","v":1,"line":1,"column":1,"peerId":"p1","name":"A","color":9}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":1,"column":1,"peerId":"p1","name":"A"}""")]
    [InlineData("""{"t":"cursor_update","v":1,"line":1,"column":1}""")]
    public void Cursor_ServerFormRequiresIdentity(string json)
    {
        Fails(json, CoEditDirection.ServerToClient);
    }

    // ---------- welcome ----------

    private static CoEditWelcome SampleWelcome() => new(
        "p3", CoEditRole.Editor, 3, "K7MQ2P", true,
        new CoEditDocument(12, "graph LR\nA-->B\n", "architecture.md", true),
        new[] { new CoEditPeer("host", "Host Person", CoEditRole.Host, 1), new CoEditPeer("p1", "Ann", CoEditRole.ReadOnlyViewer, 2) },
        CoEditLimits.MaxMessageBytes, CoEditLimits.MaxPeers);

    [Fact]
    public void Welcome_RoundTrips()
    {
        var back = RoundTrip(SampleWelcome());
        Assert.Equal("p3", back.PeerId);
        Assert.Equal(3, back.Color);
        Assert.True(back.ReadOnly);
        Assert.Equal(12, back.Doc.Revision);
        Assert.Equal("graph LR\nA-->B\n", back.Doc.Text);
        Assert.Equal("architecture.md", back.Doc.FileName);
        Assert.True(back.Doc.IsMarkdown);
        Assert.Equal(2, back.Peers.Count);
        Assert.Equal(CoEditRole.Host, back.Peers[0].Role);
        Assert.Equal(CoEditRole.ReadOnlyViewer, back.Peers[1].Role);
        Assert.Equal(CoEditLimits.MaxMessageBytes, back.MaxMessageBytes);
        Assert.Equal(8, back.MaxPeers);
    }

    [Fact]
    public void Welcome_JsonShape()
    {
        using var doc = JsonDocument.Parse(CoEditProtocol.Serialize(SampleWelcome()));
        var root = doc.RootElement;
        Assert.Equal("welcome", root.GetProperty("t").GetString());
        Assert.Equal("editor", root.GetProperty("role").GetString());
        Assert.Equal(12, root.GetProperty("doc").GetProperty("revision").GetInt64());
        Assert.Equal("host", root.GetProperty("peers")[0].GetProperty("role").GetString());
        Assert.Equal(8, root.GetProperty("limits").GetProperty("maxPeers").GetInt32());
    }

    [Fact]
    public void Welcome_NotAcceptedFromClient()
    {
        Fails(CoEditProtocol.Serialize(SampleWelcome()), CoEditDirection.ClientToServer);
    }

    [Theory]
    [InlineData("\"color\":3", "\"color\":0")]
    [InlineData("\"peerId\":\"p3\"", "\"peerId\":\"host\"")]
    [InlineData("\"revision\":12", "\"revision\":0")]
    [InlineData("\"readOnly\":true", "\"readOnly\":1")]
    [InlineData("\"maxPeers\":8", "\"maxPeers\":0")]
    [InlineData("\"room\":\"K7MQ2P\"", "\"room\":\"nope\"")]
    public void Welcome_InvalidFields(string find, string replace)
    {
        var json = CoEditProtocol.Serialize(SampleWelcome());
        Assert.Contains(find, json);
        Fails(json.Replace(find, replace));
    }

    [Fact]
    public void Welcome_TooManyPeers_Rejected()
    {
        var peers = Enumerable.Range(1, CoEditLimits.MaxPeers + 2).Select(i => new CoEditPeer("p" + i, "N" + i, CoEditRole.Editor, 1)).ToArray();
        var json = CoEditProtocol.Serialize(SampleWelcome() with { Peers = peers });
        Fails(json);
    }

    // ---------- peer events, session_state, error ----------

    [Fact]
    public void PeerJoined_RoundTrips()
    {
        var back = RoundTrip(CoEditPeerEvent.JoinedFrom(new CoEditPeer("p4", "Dee", CoEditRole.ReadOnlyViewer, 5)));
        Assert.Equal(CoEditPeerEventKind.Joined, back.Kind);
        Assert.Equal("peer_joined", back.Type);
        Assert.Equal("Dee", back.Name);
        Assert.Equal(CoEditRole.ReadOnlyViewer, back.Role);
        Assert.Equal(5, back.Color);
    }

    [Theory]
    [InlineData("left")]
    [InlineData("removed")]
    [InlineData("timeout")]
    [InlineData("error")]
    public void PeerLeft_EveryReason_RoundTrips(string reason)
    {
        var back = RoundTrip(CoEditPeerEvent.LeftFrom("p2", reason));
        Assert.Equal(CoEditPeerEventKind.Left, back.Kind);
        Assert.Equal(reason, back.Reason);
    }

    [Fact]
    public void PeerLeft_UnknownReason_Rejected()
    {
        Fails("""{"t":"peer_left","v":1,"peerId":"p2","reason":"vanished"}""");
    }

    [Fact]
    public void SessionState_RoundTrips()
    {
        var back = RoundTrip(new CoEditSessionState(true, CoEditRole.ReadOnlyViewer));
        Assert.True(back.ReadOnly);
        Assert.Equal(CoEditRole.ReadOnlyViewer, back.YourRole);
        Fails("""{"t":"session_state","v":1,"readOnly":true,"yourRole":"host"}""");
    }

    [Theory]
    [InlineData("bad_pin")]
    [InlineData("room_not_found")]
    [InlineData("room_full")]
    [InlineData("read_only")]
    [InlineData("stale")]
    [InlineData("too_large")]
    [InlineData("rate_limited")]
    [InlineData("protocol")]
    [InlineData("locked_out")]
    [InlineData("shutting_down")]
    [InlineData("name_taken")]
    [InlineData("removed")]
    public void Error_EveryCode_RoundTrips(string code)
    {
        var back = RoundTrip(new CoEditError(code, "Something happened.", 4));
        Assert.Equal(code, back.Code);
        Assert.Equal("Something happened.", back.Message);
        Assert.Equal(4, back.Revision);
    }

    [Theory]
    [InlineData("""{"t":"error","v":1,"code":"kaboom","message":"x"}""")]
    [InlineData("""{"t":"error","v":1,"message":"x"}""")]
    [InlineData("""{"t":"error","v":1,"code":"stale","message":"x","revision":-2}""")]
    [InlineData("""{"t":"error","v":1,"code":"stale","message":"x","revision":"2"}""")]
    public void Error_Invalid(string json)
    {
        Fails(json);
    }

    [Theory]
    [InlineData("host", true)]
    [InlineData("p1", true)]
    [InlineData("p123456", true)]
    [InlineData("p0", false)]
    [InlineData("p", false)]
    [InlineData("p1234567", false)]
    [InlineData("P1", false)]
    [InlineData("px", false)]
    [InlineData(null, false)]
    public void PeerIdFormat(string? id, bool valid)
    {
        Assert.Equal(valid, CoEditProtocol.IsValidPeerId(id));
    }

    [Fact]
    public void ServerOnlyTypes_RejectedFromClient()
    {
        Fails(CoEditProtocol.Serialize(new CoEditError("stale", "x")), CoEditDirection.ClientToServer);
        Fails(CoEditProtocol.Serialize(new CoEditSessionState(false, CoEditRole.Editor)), CoEditDirection.ClientToServer);
        Fails(CoEditProtocol.Serialize(CoEditPeerEvent.LeftFrom("p1", "left")), CoEditDirection.ClientToServer);
    }

    [Fact]
    public void TryParse_NeverThrows_OnJunk()
    {
        var rng = new Random(1234);
        for (var i = 0; i < 300; i++)
        {
            var chars = new char[rng.Next(0, 60)];
            for (var k = 0; k < chars.Length; k++) chars[k] = "{}[]\":,tv1joinroomx\\ \u0000é😀"[rng.Next(0, 24)];
            CoEditProtocol.TryParse(new string(chars), out _, out _);
        }
    }
}
