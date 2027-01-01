using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class CoEditSessionTests
{
    private const string Room = "K7MQ2P";
    private static readonly DateTimeOffset T0 = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static CoEditSession NewSession(string text = "graph TD\nA-->B\n", CoEditPinHash? pin = null, CoEditRole defaultRole = CoEditRole.Editor) =>
        new(Room, text, "architecture.md", true, "Hal", pin, defaultRole);

    private static CoEditJoin J(string name = "Ann", string? pin = null, CoEditRole role = CoEditRole.Editor, string room = Room) =>
        new(room, name, pin, role, "test");

    private static CoEditPeer JoinOk(CoEditSession session, string name = "Ann", CoEditRole role = CoEditRole.Editor, string? connection = null)
    {
        var result = session.Join(connection ?? Guid.NewGuid().ToString("N"), J(name, role: role), "10.0.0.5", T0);
        Assert.True(result.Success, result.Error?.Code);
        return result.Peer!;
    }

    // ---------- construction ----------

    [Fact]
    public void NewSession_StartsAtRevision1_WithHistory()
    {
        var session = NewSession();
        Assert.Equal(1, session.Revision);
        Assert.Equal(Room, session.Room);
        Assert.Single(session.History);
        Assert.Equal((1L, "graph TD\nA-->B\n"), session.History[0]);
        Assert.Single(session.Peers);
        Assert.Equal(CoEditRole.Host, session.Peers[0].Role);
    }

    [Fact]
    public void NewSession_InvalidRoom_Throws()
    {
        Assert.Throws<ArgumentException>(() => new CoEditSession("nope", "x", "a.mmd", false, "Hal"));
    }

    [Fact]
    public void NewSession_TooLargeDocument_Throws()
    {
        Assert.False(CoEditSession.IsShareable(new string('x', CoEditLimits.MaxDocumentBytes + 1)));
        Assert.Throws<ArgumentException>(() => NewSession(new string('x', CoEditLimits.MaxDocumentBytes + 1)));
    }

    [Fact]
    public void NewSession_NormalizesRoom()
    {
        Assert.Equal(Room, new CoEditSession("k7m-q2p", "x", "a.mmd", false, "Hal").Room);
    }

    // ---------- join ----------

    [Fact]
    public void Join_Success_WelcomeAndBroadcast()
    {
        var session = NewSession();
        var first = JoinOk(session, "Ann");
        var result = session.Join("c2", J("Bo"), "10.0.0.6", T0);

        Assert.True(result.Success);
        Assert.Equal("p2", result.Peer!.PeerId);
        var welcome = result.Welcome!;
        Assert.Equal(Room, welcome.Room);
        Assert.Equal(1, welcome.Doc.Revision);
        Assert.Equal("architecture.md", welcome.Doc.FileName);
        Assert.True(welcome.Doc.IsMarkdown);
        Assert.Equal(new[] { "host", first.PeerId }, welcome.Peers.Select(p => p.PeerId));

        Assert.Equal(2, result.Messages.Count);
        Assert.True(result.Messages[0].IsFor("p2"));
        Assert.IsType<CoEditWelcome>(result.Messages[0].Message);
        var broadcast = result.Messages[1];
        Assert.False(broadcast.IsFor("p2"));
        Assert.True(broadcast.IsFor(first.PeerId));
        Assert.Equal(CoEditPeerEventKind.Joined, Assert.IsType<CoEditPeerEvent>(broadcast.Message).Kind);
    }

    [Fact]
    public void Join_PeerIdsAndColorsByJoinOrder()
    {
        var session = NewSession();
        var a = JoinOk(session, "A");
        var b = JoinOk(session, "B");
        Assert.Equal(("p1", 2), (a.PeerId, a.Color));
        Assert.Equal(("p2", 3), (b.PeerId, b.Color));
        session.Leave("p1");
        var c = JoinOk(session, "C");
        Assert.Equal("p3", c.PeerId);
        Assert.Equal(2, c.Color);
    }

    [Fact]
    public void Join_WrongRoom_RoomNotFound()
    {
        var result = NewSession().Join("c1", J(room: "ABCDEF"), "10.0.0.5", T0);
        Assert.False(result.Success);
        Assert.Equal(CoEditErrorCodes.RoomNotFound, result.Error!.Code);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void Join_Pin_CorrectAccepted_WrongRejected_MissingRejected()
    {
        var session = NewSession(pin: CoEditPinHasher.Hash("2468"));
        Assert.True(session.RequiresPin);
        Assert.Equal(CoEditErrorCodes.BadPin, session.Join("c1", J(pin: "1111"), "10.0.0.5", T0).Error!.Code);
        Assert.Equal(CoEditErrorCodes.BadPin, session.Join("c2", J(pin: null), "10.0.0.5", T0).Error!.Code);
        Assert.True(session.Join("c3", J(pin: "2468"), "10.0.0.5", T0).Success);
    }

    [Fact]
    public void Join_NoPinConfigured_PinIgnored()
    {
        Assert.True(NewSession().Join("c1", J(pin: "9999"), "10.0.0.5", T0).Success);
    }

    [Fact]
    public void Join_PinVerifiedOutsideLock_IsHonoured()
    {
        var session = NewSession(pin: CoEditPinHasher.Hash("2468"));
        Assert.True(session.Join("c1", J(pin: "0000"), "10.0.0.5", T0, pinVerified: true).Success);
        Assert.Equal(CoEditErrorCodes.BadPin, session.Join("c2", J(pin: "2468"), "10.0.0.6", T0, pinVerified: false).Error!.Code);
    }

    [Fact]
    public void Join_FiveFailuresIn60s_LocksOutFor60s()
    {
        var session = NewSession(pin: CoEditPinHasher.Hash("2468"));
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(CoEditErrorCodes.BadPin, session.Join("c" + i, J(pin: "1111"), "10.0.0.9", T0.AddSeconds(i), pinVerified: false).Error!.Code);
        }
        Assert.Equal(CoEditErrorCodes.LockedOut, session.Join("c5", J(pin: "1111"), "10.0.0.9", T0.AddSeconds(5), pinVerified: false).Error!.Code);
        Assert.True(session.IsLockedOut("10.0.0.9", T0.AddSeconds(30)));
        // Even the right PIN is refused during the lockout
        Assert.Equal(CoEditErrorCodes.LockedOut, session.Join("c6", J(pin: "2468"), "10.0.0.9", T0.AddSeconds(30), pinVerified: true).Error!.Code);
        // Other addresses are unaffected
        Assert.True(session.Join("c7", J("Other", pin: "2468"), "10.0.0.10", T0.AddSeconds(30), pinVerified: true).Success);
        // After 60 s it works again
        Assert.True(session.Join("c8", J(pin: "2468"), "10.0.0.9", T0.AddSeconds(66), pinVerified: true).Success);
    }

    [Fact]
    public void Join_FailuresOutsideWindow_DoNotAccumulate()
    {
        var session = NewSession(pin: CoEditPinHasher.Hash("2468"));
        for (var i = 0; i < 8; i++)
        {
            var result = session.Join("c" + i, J(pin: "1111"), "10.0.0.9", T0.AddSeconds(i * 20), pinVerified: false);
            Assert.Equal(CoEditErrorCodes.BadPin, result.Error!.Code);
        }
    }

    [Fact]
    public void Join_WrongRoomAttempts_CountTowardLockout()
    {
        var session = NewSession();
        for (var i = 0; i < 4; i++) session.Join("c" + i, J(room: "ABCDEF"), "10.0.0.9", T0);
        Assert.Equal(CoEditErrorCodes.LockedOut, session.Join("c9", J(room: "ABCDEF"), "10.0.0.9", T0).Error!.Code);
    }

    [Fact]
    public void Join_Full_AfterEightGuests()
    {
        var session = NewSession();
        for (var i = 0; i < CoEditLimits.MaxPeers; i++) JoinOk(session, "G" + i);
        Assert.True(session.IsFull);
        var result = session.Join("c-extra", J("Late"), "10.0.0.5", T0);
        Assert.Equal(CoEditErrorCodes.RoomFull, result.Error!.Code);
        Assert.Equal(8, session.GuestCount);
    }

    [Fact]
    public void Join_EightGuests_GetValidColors()
    {
        var session = NewSession();
        var colors = Enumerable.Range(0, 8).Select(i => JoinOk(session, "G" + i).Color).ToList();
        Assert.All(colors, c => Assert.InRange(c, 1, 8));
        Assert.Equal(7, colors.Take(7).Distinct().Count());
    }

    [Fact]
    public void Join_SameConnectionTwice_Protocol()
    {
        var session = NewSession();
        Assert.True(session.Join("c1", J("A"), "10.0.0.5", T0).Success);
        Assert.Equal(CoEditErrorCodes.Protocol, session.Join("c1", J("B"), "10.0.0.5", T0).Error!.Code);
    }

    [Fact]
    public void Join_DuplicateNames_GetSuffixes_CaseInsensitive()
    {
        var session = NewSession();
        Assert.Equal("Ann", JoinOk(session, "Ann").Name);
        Assert.Equal("ann (2)", JoinOk(session, "ann").Name);
        Assert.Equal("Ann (3)", JoinOk(session, "Ann").Name);
        Assert.Equal("Hal (2)", JoinOk(session, "Hal").Name);
    }

    [Fact]
    public void Join_SuffixKeepsNameWithin40()
    {
        var session = NewSession();
        var longName = new string('x', 40);
        JoinOk(session, longName);
        var second = JoinOk(session, longName).Name;
        Assert.EndsWith(" (2)", second);
        Assert.True(second.Length <= 40);
    }

    [Fact]
    public void Join_SuffixSkipsTakenVariants()
    {
        // Host "Ann" plus guests holding (2)…(8): the next "Ann" gets the first free variant
        var session = new CoEditSession(Room, "x", "a.mmd", false, "Ann");
        for (var n = 2; n <= 8; n++) Assert.Equal($"Ann ({n})", JoinOk(session, $"Ann ({n})").Name);
        Assert.Equal("Ann (9)", JoinOk(session, "Ann").Name);
        Assert.True(session.IsFull);
    }

    [Fact]
    public void Join_ViewerRequest_GetsViewer()
    {
        var peer = JoinOk(NewSession(), "V", CoEditRole.ReadOnlyViewer);
        Assert.Equal(CoEditRole.ReadOnlyViewer, peer.Role);
    }

    [Fact]
    public void Join_DefaultRoleViewer_EditorRequestGetsViewer()
    {
        var peer = JoinOk(NewSession(defaultRole: CoEditRole.ReadOnlyViewer), "E", CoEditRole.Editor);
        Assert.Equal(CoEditRole.ReadOnlyViewer, peer.Role);
    }

    [Fact]
    public void Join_WelcomeCarriesReadOnlyFlag()
    {
        var session = NewSession();
        session.SetReadOnly(true);
        Assert.True(session.Join("c1", J(), "10.0.0.5", T0).Welcome!.ReadOnly);
    }

    // ---------- doc_sync ----------

    [Fact]
    public void DocSync_FastPath_AcceptsAndBroadcastsToEveryone()
    {
        var session = NewSession();
        var a = JoinOk(session, "A");
        var b = JoinOk(session, "B");
        var result = session.ApplyDocSync(a.PeerId, 1, "graph TD\nA-->C\n");
        Assert.True(result.Accepted);
        Assert.True(result.Changed);
        Assert.Equal(2, result.Revision);
        Assert.False(result.Merged);
        Assert.False(result.Conflict);
        Assert.Equal("graph TD\nA-->C\n", session.Text);
        var message = Assert.Single(result.Messages);
        Assert.True(message.IsFor(a.PeerId));
        Assert.True(message.IsFor(b.PeerId));
        var doc = Assert.IsType<CoEditDocBroadcast>(message.Message);
        Assert.Equal((2L, a.PeerId, false), (doc.Revision, doc.AuthorId, doc.Merged));
        Assert.Equal(a.PeerId, session.LastAuthorId);
    }

    [Fact]
    public void DocSync_IdenticalText_NoRevisionBump_AckToAuthorOnly()
    {
        var session = NewSession("same");
        var a = JoinOk(session, "A");
        JoinOk(session, "B");
        var result = session.ApplyDocSync(a.PeerId, 1, "same");
        Assert.True(result.Accepted);
        Assert.False(result.Changed);
        Assert.Equal(1, session.Revision);
        var ack = Assert.Single(result.Messages);
        Assert.Equal(CoEditAudience.One, ack.Audience);
        Assert.Equal(a.PeerId, ack.PeerId);
    }

    [Fact]
    public void DocSync_Viewer_ReadOnlyError()
    {
        var session = NewSession();
        var v = JoinOk(session, "V", CoEditRole.ReadOnlyViewer);
        var result = session.ApplyDocSync(v.PeerId, 1, "hacked");
        Assert.False(result.Accepted);
        Assert.Equal(CoEditErrorCodes.ReadOnly, result.Error!.Code);
        Assert.Equal(1, session.Revision);
        Assert.Equal(v.PeerId, Assert.Single(result.Messages).PeerId);
    }

    [Fact]
    public void DocSync_SessionReadOnly_EditorRefused_HostExempt()
    {
        var session = NewSession();
        var e = JoinOk(session, "E");
        session.SetReadOnly(true);
        Assert.Equal(CoEditErrorCodes.ReadOnly, session.ApplyDocSync(e.PeerId, 1, "x").Error!.Code);
        Assert.True(session.HostEdit("host text").Accepted);
        Assert.Equal("host text", session.Text);
    }

    [Fact]
    public void DocSync_TooLarge()
    {
        var session = NewSession();
        var e = JoinOk(session, "E");
        var result = session.ApplyDocSync(e.PeerId, 1, new string('x', CoEditLimits.MaxDocumentBytes + 1));
        Assert.Equal(CoEditErrorCodes.TooLarge, result.Error!.Code);
        Assert.Equal(1, session.Revision);
    }

    [Fact]
    public void DocSync_UnknownPeer_Protocol()
    {
        var result = NewSession().ApplyDocSync("p42", 1, "x");
        Assert.Equal(CoEditErrorCodes.Protocol, result.Error!.Code);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void DocSync_MergePath_NonOverlapping_MergedTrue()
    {
        var session = NewSession("l1\nl2\nl3\nl4\nl5\n");
        var a = JoinOk(session, "A");
        var b = JoinOk(session, "B");
        Assert.True(session.ApplyDocSync(a.PeerId, 1, "L1\nl2\nl3\nl4\nl5\n").Accepted);
        var result = session.ApplyDocSync(b.PeerId, 1, "l1\nl2\nl3\nl4\nL5\n");
        Assert.True(result.Accepted);
        Assert.True(result.Merged);
        Assert.False(result.Conflict);
        Assert.Equal(3, result.Revision);
        Assert.Equal("L1\nl2\nl3\nl4\nL5\n", session.Text);
        var doc = Assert.IsType<CoEditDocBroadcast>(Assert.Single(result.Messages).Message);
        Assert.True(doc.Merged);
        Assert.Equal(b.PeerId, doc.AuthorId);
    }

    [Fact]
    public void DocSync_ConflictPath_IncomingWinsOverlap_BroadcastIncludesAuthor()
    {
        var session = NewSession("l1\nl2\nl3\n");
        var a = JoinOk(session, "A");
        var b = JoinOk(session, "B");
        session.ApplyDocSync(a.PeerId, 1, "l1\nAAA\nl3\n");
        var result = session.ApplyDocSync(b.PeerId, 1, "l1\nBBB\nl3\n");
        Assert.True(result.Accepted);
        Assert.True(result.Conflict);
        Assert.Equal("l1\nBBB\nl3\n", session.Text);
        var message = Assert.Single(result.Messages);
        Assert.Equal(CoEditAudience.AllGuests, message.Audience);
        Assert.True(message.IsFor(b.PeerId));
        Assert.True(Assert.IsType<CoEditDocBroadcast>(message.Message).Conflict);
    }

    [Fact]
    public void DocSync_StalePath_FutureRevision()
    {
        var session = NewSession("abc");
        var a = JoinOk(session, "A");
        var result = session.ApplyDocSync(a.PeerId, 5, "zzz");
        Assert.False(result.Accepted);
        Assert.Equal(CoEditErrorCodes.Stale, result.Error!.Code);
        Assert.Equal(1, result.Error.Revision);
        Assert.Equal(2, result.Messages.Count);
        Assert.IsType<CoEditError>(result.Messages[0].Message);
        var resync = Assert.IsType<CoEditDocBroadcast>(result.Messages[1].Message);
        Assert.Equal("abc", resync.Text);
        Assert.All(result.Messages, m => Assert.Equal(a.PeerId, m.PeerId));
        Assert.Equal("abc", session.Text);
    }

    [Fact]
    public void DocSync_StalePath_BaseEvictedFromHistory()
    {
        var session = NewSession("v1");
        var a = JoinOk(session, "A");
        for (var i = 2; i <= 70; i++) session.HostEdit("v" + i);
        Assert.Equal(CoEditLimits.HistoryEntries, session.History.Count);
        Assert.Equal(CoEditErrorCodes.Stale, session.ApplyDocSync(a.PeerId, 1, "old").Error!.Code);
        Assert.Equal(70, session.Revision);
    }

    [Fact]
    public void History_BoundedByBytes()
    {
        var big = new string('x', 800 * 1024);
        var session = NewSession(big);
        for (var i = 0; i < 20; i++) session.HostEdit(big + i);
        Assert.True(session.HistoryBytes <= CoEditLimits.HistoryMaxBytes);
        Assert.True(session.History.Count < 20);
        Assert.Equal(session.Revision, session.History[^1].Revision);
    }

    [Fact]
    public void HostEdit_AlwaysCurrent_BroadcastsToGuests()
    {
        var session = NewSession("a");
        var g = JoinOk(session, "G");
        var result = session.HostEdit("b");
        Assert.True(result.Accepted);
        Assert.Equal(2, result.Revision);
        var doc = Assert.IsType<CoEditDocBroadcast>(Assert.Single(result.Messages).Message);
        Assert.Equal("host", doc.AuthorId);
        Assert.True(Assert.Single(result.Messages).IsFor(g.PeerId));
    }

    [Fact]
    public void HostEdit_NoGuests_NoMessages_NoChangeNoop()
    {
        var session = NewSession("a");
        Assert.Empty(session.HostEdit("b").Messages);
        var same = session.HostEdit("b");
        Assert.False(same.Changed);
        Assert.Equal(2, session.Revision);
    }

    [Fact]
    public void HostEdit_WithOlderBase_MergesInsteadOfOverwriting()
    {
        var session = NewSession("l1\nl2\nl3\n");
        var g = JoinOk(session, "G");
        session.ApplyDocSync(g.PeerId, 1, "l1\nl2\nGUEST\n");
        // The host editor hasn't applied revision 2 yet and edits line 1
        var result = session.HostEdit("HOST\nl2\nl3\n", 1);
        Assert.True(result.Merged);
        Assert.Equal("HOST\nl2\nGUEST\n", session.Text);
    }

    [Fact]
    public void HostEdit_TooLarge_NoMessages()
    {
        var session = NewSession("a");
        JoinOk(session, "G");
        var result = session.HostEdit(new string('x', CoEditLimits.MaxDocumentBytes + 1));
        Assert.Equal(CoEditErrorCodes.TooLarge, result.Error!.Code);
        Assert.Empty(result.Messages);
    }

    // ---------- roles, read-only, leave/remove, cursor ----------

    [Fact]
    public void SetReadOnly_SendsSessionStateToEachGuest_IdempotentNoop()
    {
        var session = NewSession();
        var a = JoinOk(session, "A");
        var v = JoinOk(session, "V", CoEditRole.ReadOnlyViewer);
        var messages = session.SetReadOnly(true);
        Assert.Equal(2, messages.Count);
        var forA = Assert.IsType<CoEditSessionState>(messages.Single(m => m.PeerId == a.PeerId).Message);
        Assert.Equal((true, CoEditRole.Editor), (forA.ReadOnly, forA.YourRole));
        var forV = Assert.IsType<CoEditSessionState>(messages.Single(m => m.PeerId == v.PeerId).Message);
        Assert.Equal(CoEditRole.ReadOnlyViewer, forV.YourRole);
        Assert.Empty(session.SetReadOnly(true));
    }

    [Fact]
    public void SetRole_TargetGetsState_OthersGetPeerUpdate_ThenEnforced()
    {
        var session = NewSession();
        var a = JoinOk(session, "A");
        var b = JoinOk(session, "B");
        var messages = session.SetRole(a.PeerId, CoEditRole.ReadOnlyViewer);
        Assert.Equal(2, messages.Count);
        Assert.Equal(CoEditRole.ReadOnlyViewer, Assert.IsType<CoEditSessionState>(messages[0].Message).YourRole);
        Assert.True(messages[1].IsFor(b.PeerId));
        Assert.False(messages[1].IsFor(a.PeerId));
        Assert.Equal(CoEditErrorCodes.ReadOnly, session.ApplyDocSync(a.PeerId, 1, "x").Error!.Code);
        Assert.Empty(session.SetRole(a.PeerId, CoEditRole.ReadOnlyViewer));
        Assert.Empty(session.SetRole("p99", CoEditRole.Editor));
        Assert.Empty(session.SetRole(a.PeerId, CoEditRole.Host));
    }

    [Fact]
    public void Remove_ErrorToPeer_PeerLeftToOthers()
    {
        var session = NewSession();
        var a = JoinOk(session, "A");
        var b = JoinOk(session, "B");
        var messages = session.Remove(a.PeerId);
        Assert.Equal(CoEditErrorCodes.Removed, Assert.IsType<CoEditError>(messages[0].Message).Code);
        Assert.Equal(a.PeerId, messages[0].PeerId);
        var left = Assert.IsType<CoEditPeerEvent>(messages[1].Message);
        Assert.Equal(CoEditLeaveReasons.Removed, left.Reason);
        Assert.True(messages[1].IsFor(b.PeerId));
        Assert.Null(session.FindPeer(a.PeerId));
        Assert.Empty(session.Remove(a.PeerId));
    }

    [Theory]
    [InlineData("left", "left")]
    [InlineData("timeout", "timeout")]
    [InlineData("error", "error")]
    [InlineData("weird", "error")]
    public void Leave_BroadcastsReason(string reason, string expected)
    {
        var session = NewSession();
        var a = JoinOk(session, "A");
        JoinOk(session, "B");
        var message = Assert.Single(session.Leave(a.PeerId, reason));
        Assert.Equal(expected, Assert.IsType<CoEditPeerEvent>(message.Message).Reason);
        Assert.False(message.IsFor(a.PeerId));
        Assert.Equal(1, session.GuestCount);
    }

    [Fact]
    public void Cursor_StoredAndBroadcastWithIdentity()
    {
        var session = NewSession();
        var a = JoinOk(session, "A");
        var b = JoinOk(session, "B");
        var message = Assert.Single(session.Cursor(a.PeerId, new CoEditCursor(12, 4, null, "node1")));
        Assert.True(message.IsFor(b.PeerId));
        Assert.False(message.IsFor(a.PeerId));
        var cursor = Assert.IsType<CoEditCursor>(message.Message);
        Assert.Equal((a.PeerId, "A", a.Color), (cursor.PeerId, cursor.Name, cursor.Color));
        var state = session.PeerStates.Single(p => p.Peer.PeerId == a.PeerId);
        Assert.Equal((12, 4, "node1"), (state.Line!.Value, state.Column!.Value, state.NodeId));
        Assert.Empty(session.Cursor("p77", new CoEditCursor(1, 1, null, null)));
    }

    [Fact]
    public void HostCursor_ToEveryone_EmptyWithoutGuests()
    {
        var session = NewSession();
        Assert.Empty(session.HostCursor(1, 1));
        JoinOk(session, "A");
        var cursor = Assert.IsType<CoEditCursor>(Assert.Single(session.HostCursor(3, 2)).Message);
        Assert.Equal("host", cursor.PeerId);
        Assert.Empty(session.HostCursor(0, 1));
    }

    [Fact]
    public void Shutdown_ErrorShuttingDownToEveryone()
    {
        var session = NewSession();
        Assert.Empty(session.Shutdown());
        JoinOk(session, "A");
        var message = Assert.Single(session.Shutdown());
        Assert.Equal(CoEditErrorCodes.ShuttingDown, Assert.IsType<CoEditError>(message.Message).Code);
        Assert.Equal(CoEditAudience.AllGuests, message.Audience);
    }

    [Fact]
    public void PeerIdForConnection_MapsAfterJoin()
    {
        var session = NewSession();
        Assert.Null(session.PeerIdForConnection("c1"));
        session.Join("c1", J(), "10.0.0.5", T0);
        Assert.Equal("p1", session.PeerIdForConnection("c1"));
    }
}
