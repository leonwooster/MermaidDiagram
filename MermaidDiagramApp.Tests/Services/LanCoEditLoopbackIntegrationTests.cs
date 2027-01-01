using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Real sockets on 127.0.0.1 with port 0 (safe under parallel test runs): a real <see cref="LanCoEditServerService"/>
/// against real <see cref="ClientWebSocket"/>s and raw <see cref="TcpClient"/>s. Every await has a ≤ 5 s timeout.
/// </summary>
public class LanCoEditLoopbackIntegrationTests
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);
    private const string BaseText = "graph TD\nA-->B\nB-->C\n";

    private static LanCoEditServerOptions Fast(Action<LanCoEditServerOptionsBuilder>? configure = null)
    {
        var builder = new LanCoEditServerOptionsBuilder();
        configure?.Invoke(builder);
        return new LanCoEditServerOptions
        {
            JoinReplyDelay = builder.JoinReplyDelay,
            JoinTimeout = builder.JoinTimeout,
            HandshakeTimeout = builder.HandshakeTimeout,
            ShutdownTimeout = TimeSpan.FromSeconds(2)
        };
    }

    private sealed class LanCoEditServerOptionsBuilder
    {
        public TimeSpan JoinReplyDelay { get; set; } = TimeSpan.Zero;
        public TimeSpan JoinTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(5);
    }

    private static CoEditSession NewSession(string text = BaseText, string? pin = null, CoEditRole defaultRole = CoEditRole.Editor) =>
        new(CoEditRoomCode.Generate(), text, "architecture.md", true, "Hal", pin == null ? null : CoEditPinHasher.Hash(pin), defaultRole);

    private static async Task<LanCoEditServerService> StartAsync(CoEditSession session, LanCoEditServerOptions? options = null)
    {
        var server = new LanCoEditServerService(session, IPAddress.Loopback, 0, null, options ?? Fast());
        await server.StartAsync().WaitAsync(T);
        Assert.True(server.Port > 0);
        return server;
    }

    private static CoEditJoinTarget Target(LanCoEditServerService server) => new("127.0.0.1", server.Port, server.Session.Room);

    private static async Task<LanCoEditClientService> JoinAsync(LanCoEditServerService server, string name, string? pin = null, bool viewer = false)
    {
        var client = new LanCoEditClientService();
        using var cts = new CancellationTokenSource(T);
        await client.ConnectAsync(Target(server), name, pin, viewer, cts.Token).WaitAsync(T);
        return client;
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > T) throw new TimeoutException("Timed out waiting for: " + what);
            await Task.Delay(10);
        }
    }

    private static async Task<ClientWebSocket> RawConnectAsync(LanCoEditServerService server)
    {
        var ws = new ClientWebSocket();
        ws.Options.AddSubProtocol("mdd-coedit.v1");
        using var cts = new CancellationTokenSource(T);
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/coedit/{server.Session.Room}"), cts.Token);
        Assert.Equal("mdd-coedit.v1", ws.SubProtocol);
        return ws;
    }

    private static async Task SendTextAsync(WebSocket ws, string text)
    {
        using var cts = new CancellationTokenSource(T);
        await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cts.Token);
    }

    private static string JoinJson(string room, string name = "Raw") =>
        CoEditProtocol.Serialize(new CoEditJoin(room, name, null, CoEditRole.Editor, "test"));

    /// <summary>Reads messages until the server closes; returns them and the close status.</summary>
    private static async Task<(List<string> Messages, WebSocketCloseStatus? Status)> ReadUntilCloseAsync(WebSocket ws)
    {
        var messages = new List<string>();
        var buffer = new byte[64 * 1024];
        using var cts = new CancellationTokenSource(T);
        using var current = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, cts.Token);
            if (result.MessageType == WebSocketMessageType.Close) return (messages, result.CloseStatus);
            current.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                messages.Add(Encoding.UTF8.GetString(current.ToArray()));
                current.SetLength(0);
            }
        }
    }

    private static async Task<string> ReadOneAsync(WebSocket ws)
    {
        var buffer = new byte[64 * 1024];
        using var cts = new CancellationTokenSource(T);
        using var current = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, cts.Token);
            Assert.NotEqual(WebSocketMessageType.Close, result.MessageType);
            current.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) return Encoding.UTF8.GetString(current.ToArray());
        }
    }

    private static async Task<string> RawHttpAsync(int port, string request)
    {
        using var tcp = new TcpClient();
        using var cts = new CancellationTokenSource(T);
        await tcp.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        var stream = tcp.GetStream();
        if (request.Length > 0) await stream.WriteAsync(Encoding.ASCII.GetBytes(request), cts.Token);
        var buffer = new byte[4096];
        var response = new StringBuilder();
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, cts.Token);
            }
            catch (IOException)
            {
                break;
            }
            if (read == 0) break;
            response.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
        return response.ToString();
    }

    private static string UpgradeRequest(LanCoEditServerService server, string? path = null, params string[] extraHeaders)
    {
        var builder = new StringBuilder();
        builder.Append($"GET {path ?? "/coedit/" + server.Session.Room} HTTP/1.1\r\n");
        builder.Append($"Host: 127.0.0.1:{server.Port}\r\n");
        builder.Append("Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\n");
        builder.Append("Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Protocol: mdd-coedit.v1\r\n");
        foreach (var header in extraHeaders) builder.Append(header).Append("\r\n");
        builder.Append("\r\n");
        return builder.ToString();
    }

    // ---------- scenarios ----------

    [Fact]
    public async Task Join_ReceivesWelcome_HostSeesPeer()
    {
        var session = NewSession();
        await using var server = await StartAsync(session);
        var joined = new ConcurrentQueue<CoEditPeer>();
        server.PeerJoined += (_, p) => joined.Enqueue(p);

        await using var client = await JoinAsync(server, "Ann");
        Assert.Equal("p1", client.PeerId);
        Assert.Equal(CoEditRole.Editor, client.Role);
        Assert.Equal(1, client.LastRevision);
        await Until(() => joined.Count == 1, "host PeerJoined");
        Assert.Equal("Ann", joined.Single().Name);
        Assert.Equal(2, server.Peers.Count);
        Assert.Equal(IPAddress.Loopback, server.BindAddress);
    }

    [Fact]
    public async Task Welcome_CarriesDocumentAndPeers()
    {
        await using var server = await StartAsync(NewSession());
        await using var first = await JoinAsync(server, "Ann");
        CoEditWelcome? welcome = null;
        var second = new LanCoEditClientService();
        second.Welcomed += (_, w) => welcome = w;
        using var cts = new CancellationTokenSource(T);
        var returned = await second.ConnectAsync(Target(server), "Bo", null, false, cts.Token).WaitAsync(T);
        await using (second)
        {
            Assert.Same(returned, welcome);
            Assert.Equal(BaseText, returned.Doc.Text);
            Assert.Equal("architecture.md", returned.Doc.FileName);
            Assert.True(returned.Doc.IsMarkdown);
            Assert.Equal(new[] { "host", "p1" }, returned.Peers.Select(p => p.PeerId));
            Assert.Equal(CoEditLimits.MaxMessageBytes, returned.MaxMessageBytes);
        }
    }

    [Fact]
    public async Task TwoEditors_Converge_FastAndMergePaths()
    {
        await using var server = await StartAsync(NewSession());
        var hostChanges = new ConcurrentQueue<CoEditRemoteDocumentChange>();
        server.RemoteDocumentChanged += (_, c) => hostChanges.Enqueue(c);
        await using var a = await JoinAsync(server, "Ann");
        await using var b = await JoinAsync(server, "Bo");
        CoEditDocumentUpdate? lastA = null, lastB = null;
        a.DocumentReceived += (_, d) => lastA = d;
        b.DocumentReceived += (_, d) => lastB = d;

        // Fast path: A edits line 2 at the current revision
        await a.SendDocumentAsync("graph TD\nA-->X\nB-->C\n", a.LastRevision).WaitAsync(T);
        await Until(() => lastB?.Revision == 2, "B receives A's edit");
        Assert.Equal("graph TD\nA-->X\nB-->C\n", lastB!.Text);
        Assert.False(lastB.IsOwnEcho);
        await Until(() => lastA?.Revision == 2, "A's own echo");
        Assert.True(lastA!.IsOwnEcho);

        // Merge path: B edits line 3 based on the stale revision 1
        await b.SendDocumentAsync("graph TD\nA-->B\nB-->Y\n", 1).WaitAsync(T);
        await Until(() => lastA?.Revision == 3 && lastB?.Revision == 3, "both get the merged text");
        const string merged = "graph TD\nA-->X\nB-->Y\n";
        Assert.Equal(merged, lastA!.Text);
        Assert.Equal(merged, lastB!.Text);
        Assert.True(lastB.Merged);
        Assert.False(lastB.Conflict);
        Assert.Equal(merged, server.Session.Text);
        await Until(() => hostChanges.Count == 2, "host RemoteDocumentChanged ×2");
        Assert.Equal(merged, hostChanges.Last().Text);
        Assert.Equal("Bo", hostChanges.Last().AuthorName);
    }

    [Fact]
    public async Task HostEdit_ReachesGuests()
    {
        await using var server = await StartAsync(NewSession());
        await using var a = await JoinAsync(server, "Ann");
        CoEditDocumentUpdate? last = null;
        a.DocumentReceived += (_, d) => last = d;
        var result = server.HostEdit("graph LR\nQ-->R\n");
        Assert.True(result.Accepted);
        await Until(() => last != null, "guest gets host edit");
        Assert.Equal("host", last!.AuthorId);
        Assert.Equal("graph LR\nQ-->R\n", last.Text);
        Assert.Equal(2, a.LastRevision);
    }

    [Fact]
    public async Task Viewer_WriteRefused()
    {
        await using var server = await StartAsync(NewSession());
        await using var viewer = await JoinAsync(server, "Vic", viewer: true);
        Assert.Equal(CoEditRole.ReadOnlyViewer, viewer.Role);
        var errors = new ConcurrentQueue<CoEditError>();
        viewer.ErrorReceived += (_, e) => errors.Enqueue(e);
        await viewer.SendDocumentAsync("hijacked", viewer.LastRevision).WaitAsync(T);
        await Until(() => !errors.IsEmpty, "read_only error");
        Assert.Equal(CoEditErrorCodes.ReadOnly, errors.Single().Code);
        Assert.Equal(BaseText, server.Session.Text);
    }

    [Fact]
    public async Task SessionReadOnly_NotifiesAndRefusesEditors()
    {
        await using var server = await StartAsync(NewSession());
        await using var a = await JoinAsync(server, "Ann");
        CoEditSessionState? state = null;
        var errors = new ConcurrentQueue<CoEditError>();
        a.SessionStateChanged += (_, s) => state = s;
        a.ErrorReceived += (_, e) => errors.Enqueue(e);
        server.SetReadOnly(true);
        await Until(() => state != null, "session_state");
        Assert.True(state!.ReadOnly);
        Assert.True(a.SessionReadOnly);
        await a.SendDocumentAsync("nope", a.LastRevision).WaitAsync(T);
        await Until(() => !errors.IsEmpty, "read_only error");
        Assert.Equal(CoEditErrorCodes.ReadOnly, errors.Single().Code);
    }

    [Fact]
    public async Task BadPin_Refused_CorrectPinAccepted()
    {
        await using var server = await StartAsync(NewSession(pin: "2468"));
        var rejections = new ConcurrentQueue<CoEditJoinRejection>();
        server.JoinRejected += (_, r) => rejections.Enqueue(r);
        var bad = new LanCoEditClientService();
        var ex = await Assert.ThrowsAsync<CoEditClientException>(() => bad.ConnectAsync(Target(server), "Eve", "1111", false).WaitAsync(T));
        Assert.Equal(CoEditErrorCodes.BadPin, ex.Code);
        Assert.DoesNotContain("1111", ex.Message);
        await Until(() => !rejections.IsEmpty, "JoinRejected");
        Assert.Equal(CoEditErrorCodes.BadPin, rejections.Single().Code);

        await using var good = await JoinAsync(server, "Ann", "2468");
        Assert.True(good.IsConnected);
    }

    [Fact]
    public async Task RoomFull_NinthGuestRefused()
    {
        await using var server = await StartAsync(NewSession());
        var clients = await Task.WhenAll(Enumerable.Range(0, CoEditLimits.MaxPeers).Select(i => JoinAsync(server, "G" + i))).WaitAsync(T);
        try
        {
            Assert.Equal(CoEditLimits.MaxPeers, server.Session.GuestCount);
            var late = new LanCoEditClientService();
            var ex = await Assert.ThrowsAsync<CoEditClientException>(() => late.ConnectAsync(Target(server), "Late", null, false).WaitAsync(T));
            Assert.Equal(CoEditErrorCodes.RoomFull, ex.Code);
        }
        finally
        {
            await Task.WhenAll(clients.Select(c => c.LeaveAsync())).WaitAsync(T);
        }
    }

    [Fact]
    public async Task MessageOverOneMegabyte_Close1009()
    {
        await using var server = await StartAsync(NewSession());
        using var ws = await RawConnectAsync(server);
        await SendTextAsync(ws, JoinJson(server.Session.Room));
        Assert.Contains("\"t\":\"welcome\"", await ReadOneAsync(ws));
        var big = new string('x', CoEditLimits.MaxMessageBytes + 1);
        await SendTextAsync(ws, big);
        var (_, status) = await ReadUntilCloseAsync(ws);
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, status);
    }

    [Fact]
    public async Task BinaryFrame_Close1003()
    {
        await using var server = await StartAsync(NewSession());
        using var ws = await RawConnectAsync(server);
        using var cts = new CancellationTokenSource(T);
        await ws.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, cts.Token);
        var (_, status) = await ReadUntilCloseAsync(ws);
        Assert.Equal(WebSocketCloseStatus.InvalidMessageType, status);
    }

    [Fact]
    public async Task OriginHeader_Refused403()
    {
        await using var server = await StartAsync(NewSession());
        var response = await RawHttpAsync(server.Port, UpgradeRequest(server, null, "Origin: http://evil.example"));
        Assert.StartsWith("HTTP/1.1 403", response);
        Assert.Equal(0, server.Session.GuestCount);
    }

    [Fact]
    public async Task PlainHttpGet_400_WrongRoom_404()
    {
        await using var server = await StartAsync(NewSession());
        Assert.StartsWith("HTTP/1.1 400", await RawHttpAsync(server.Port, "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 404", await RawHttpAsync(server.Port, UpgradeRequest(server, "/coedit/ZZZZZZ")));
    }

    [Fact]
    public async Task SlowHandshake_TimesOutWith400_PendingSlotsReleased()
    {
        await using var server = await StartAsync(NewSession(), Fast(o => o.HandshakeTimeout = TimeSpan.FromMilliseconds(300)));
        var response = await RawHttpAsync(server.Port, "GET /coedit/");
        Assert.StartsWith("HTTP/1.1 400", response);
        await Until(() => server.PendingHandshakes == 0, "pending handshakes released");
    }

    [Fact]
    public async Task PendingHandshakes_CappedAt16()
    {
        await using var server = await StartAsync(NewSession(), Fast(o => o.HandshakeTimeout = TimeSpan.FromSeconds(4)));
        var sockets = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 20; i++)
            {
                var tcp = new TcpClient();
                using var cts = new CancellationTokenSource(T);
                await tcp.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
                sockets.Add(tcp);
            }
            await Until(() => server.PendingHandshakes == CoEditLimits.MaxPendingHandshakes, "16 pending");

            // The connections beyond the cap are closed right away (read returns 0); the others stay pending
            static async Task<bool> IsClosedAsync(TcpClient tcp)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try
                {
                    return await tcp.GetStream().ReadAsync(new byte[1], cts.Token) == 0;
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch (IOException)
                {
                    return true;
                }
            }
            var results = await Task.WhenAll(sockets.Select(IsClosedAsync)).WaitAsync(T);
            var closed = results.Count(r => r);
            Assert.Equal(20 - CoEditLimits.MaxPendingHandshakes, closed);
        }
        finally
        {
            foreach (var tcp in sockets) tcp.Dispose();
        }
    }

    [Fact]
    public async Task RateLimit_ErrorThenClose1008()
    {
        await using var server = await StartAsync(NewSession());
        using var ws = await RawConnectAsync(server);
        await SendTextAsync(ws, JoinJson(server.Session.Room));
        await ReadOneAsync(ws);
        var cursor = CoEditProtocol.Serialize(new CoEditCursor(1, 1, null, null));
        try
        {
            for (var i = 0; i < 120; i++) await SendTextAsync(ws, cursor);
        }
        catch (WebSocketException)
        {
            // The server may already have closed
        }
        var (messages, status) = await ReadUntilCloseAsync(ws);
        Assert.Contains(messages, m => m.Contains("\"code\":\"rate_limited\""));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, status);
    }

    [Fact]
    public async Task FiveProtocolErrors_Close1002()
    {
        await using var server = await StartAsync(NewSession());
        using var ws = await RawConnectAsync(server);
        for (var i = 0; i < 5; i++) await SendTextAsync(ws, "{not json");
        var (messages, status) = await ReadUntilCloseAsync(ws);
        Assert.Equal(4, messages.Count(m => m.Contains("\"code\":\"protocol\"")));
        Assert.Equal(WebSocketCloseStatus.ProtocolError, status);
    }

    [Fact]
    public async Task FirstFrameMustBeJoin()
    {
        await using var server = await StartAsync(NewSession());
        using var ws = await RawConnectAsync(server);
        await SendTextAsync(ws, CoEditProtocol.Serialize(new CoEditDocSync(1, "sneaky")));
        var reply = await ReadOneAsync(ws);
        Assert.Contains("\"code\":\"protocol\"", reply);
        Assert.Equal(BaseText, server.Session.Text);
    }

    [Fact]
    public async Task JoinTimeout_Close1008()
    {
        await using var server = await StartAsync(NewSession(), Fast(o => o.JoinTimeout = TimeSpan.FromMilliseconds(300)));
        using var ws = await RawConnectAsync(server);
        var (_, status) = await ReadUntilCloseAsync(ws);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, status);
        Assert.Equal(0, server.Session.GuestCount);
    }

    [Fact]
    public async Task StaleBase_ErrorAndResync()
    {
        await using var server = await StartAsync(NewSession());
        using var ws = await RawConnectAsync(server);
        await SendTextAsync(ws, JoinJson(server.Session.Room));
        await ReadOneAsync(ws);
        await SendTextAsync(ws, CoEditProtocol.Serialize(new CoEditDocSync(99, "future")));
        Assert.Contains("\"code\":\"stale\"", await ReadOneAsync(ws));
        var resync = await ReadOneAsync(ws);
        Assert.True(CoEditProtocol.TryParse(resync, out var message, out _));
        Assert.Equal(BaseText, Assert.IsType<CoEditDocBroadcast>(message).Text);
    }

    [Fact]
    public async Task Cursor_RelayedToPeersAndHost()
    {
        await using var server = await StartAsync(NewSession());
        var hostCursors = new ConcurrentQueue<CoEditPeerCursor>();
        server.CursorMoved += (_, c) => hostCursors.Enqueue(c);
        await using var a = await JoinAsync(server, "Ann");
        await using var b = await JoinAsync(server, "Bo");
        CoEditCursor? seen = null;
        b.CursorReceived += (_, c) => seen = c;
        await a.SendCursorAsync(3, 5, "B").WaitAsync(T);
        await Until(() => seen != null && !hostCursors.IsEmpty, "cursor relayed");
        Assert.Equal((a.PeerId, 3, 5, "B"), (seen!.PeerId, seen.Line, seen.Column, seen.NodeId));
        Assert.Equal("Ann", hostCursors.Single().Peer.Name);
    }

    [Fact]
    public async Task Leave_BroadcastsPeerLeft()
    {
        await using var server = await StartAsync(NewSession());
        var hostLeft = new ConcurrentQueue<CoEditPeerDeparture>();
        server.PeerLeft += (_, d) => hostLeft.Enqueue(d);
        var a = await JoinAsync(server, "Ann");
        await using var b = await JoinAsync(server, "Bo");
        CoEditPeerEvent? left = null;
        b.PeerLeft += (_, e) => left = e;
        CoEditDisconnect? aGone = null;
        a.Disconnected += (_, d) => aGone = d;
        await a.LeaveAsync().WaitAsync(T);
        await Until(() => left != null && !hostLeft.IsEmpty, "peer_left");
        Assert.Equal(("p1", CoEditLeaveReasons.Left), (left!.PeerId, left.Reason));
        Assert.Equal(CoEditLeaveReasons.Left, hostLeft.Single().Reason);
        Assert.Equal("You left the session.", aGone!.Reason);
        await Until(() => server.Session.GuestCount == 1, "guest removed from session");
    }

    [Fact]
    public async Task RemovePeer_RemovedGuestDisconnected_OthersNotified()
    {
        await using var server = await StartAsync(NewSession());
        await using var a = await JoinAsync(server, "Ann");
        await using var b = await JoinAsync(server, "Bo");
        CoEditDisconnect? aGone = null;
        CoEditPeerEvent? left = null;
        a.Disconnected += (_, d) => aGone = d;
        b.PeerLeft += (_, e) => left = e;
        server.RemovePeer(a.PeerId!);
        await Until(() => aGone != null && left != null, "removal");
        Assert.Equal(CoEditErrorCodes.Removed, aGone!.ErrorCode);
        Assert.Equal("The host removed you from the session.", aGone.Reason);
        Assert.Equal(CoEditLeaveReasons.Removed, left!.Reason);
    }

    [Fact]
    public async Task HostStop_ShuttingDownAnd1001ToAll_Idempotent()
    {
        var server = await StartAsync(NewSession());
        var a = await JoinAsync(server, "Ann");
        var b = await JoinAsync(server, "Bo");
        var disconnects = new ConcurrentQueue<CoEditDisconnect>();
        var errors = new ConcurrentQueue<CoEditError>();
        foreach (var c in new[] { a, b })
        {
            c.Disconnected += (_, d) => disconnects.Enqueue(d);
            c.ErrorReceived += (_, e) => errors.Enqueue(e);
        }
        var stopped = false;
        server.Stopped += (_, _) => stopped = true;

        var sw = Stopwatch.StartNew();
        var stop1 = server.StopAsync();
        var stop2 = server.StopAsync();
        Assert.Same(stop1, stop2);
        await stop1.WaitAsync(T);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4));
        await Until(() => disconnects.Count == 2, "both guests disconnected");
        Assert.All(disconnects, d => Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, d.CloseStatus));
        Assert.All(disconnects, d => Assert.Equal("The host ended the session.", d.Reason));
        Assert.Equal(2, errors.Count(e => e.Code == CoEditErrorCodes.ShuttingDown));
        Assert.True(stopped);
        Assert.False(server.IsRunning);
        await server.StopAsync().WaitAsync(T);
        await server.DisposeAsync().AsTask().WaitAsync(T);
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task PortInUse_ClearError()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        try
        {
            var port = ((IPEndPoint)blocker.LocalEndpoint).Port;
            await using var server = new LanCoEditServerService(NewSession(), IPAddress.Loopback, port, null, Fast());
            var ex = await Assert.ThrowsAsync<CoEditServerException>(() => server.StartAsync().WaitAsync(T));
            Assert.Contains($"Port {port} is in use or blocked; choose another port", ex.Message);
        }
        finally
        {
            blocker.Stop();
        }
    }

    [Fact]
    public async Task ClientConnectToClosedPort_FailsFast()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var client = new LanCoEditClientService();
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<CoEditClientException>(() =>
            client.ConnectAsync(new CoEditJoinTarget("127.0.0.1", port, "ABC234"), "Ann", null, false).WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.Null(ex.Code);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(7));
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task DefaultJoinReplyDelay_Applied()
    {
        await using var server = await StartAsync(NewSession(), new LanCoEditServerOptions());
        var sw = Stopwatch.StartNew();
        await using var client = await JoinAsync(server, "Ann");
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(240), sw.Elapsed.ToString());
    }

    [Fact]
    public async Task DocumentSends_AreCoalesced_LatestWins()
    {
        await using var server = await StartAsync(NewSession());
        var hostChanges = new ConcurrentQueue<CoEditRemoteDocumentChange>();
        server.RemoteDocumentChanged += (_, c) => hostChanges.Enqueue(c);
        await using var a = await JoinAsync(server, "Ann");
        var tasks = new List<Task>();
        for (var i = 0; i < 20; i++) tasks.Add(a.SendDocumentAsync(BaseText + "%% edit " + i + "\n", 1));
        await Task.WhenAll(tasks).WaitAsync(T);
        await Until(() => server.Session.Text == BaseText + "%% edit 19\n", "latest text wins");
        Assert.True(hostChanges.Count < 20, $"sent {hostChanges.Count} times");
    }
}
