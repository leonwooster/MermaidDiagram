using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>Thrown by <see cref="LanCoEditServerService.StartAsync"/> when the listener can't start; the message is user-facing.</summary>
    public sealed class CoEditServerException : Exception
    {
        public CoEditServerException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>Tunable timings of the co-edit server (defaults are the spec values; tests shorten some).</summary>
    public sealed class LanCoEditServerOptions
    {
        public TimeSpan HandshakeTimeout { get; init; } = CoEditLimits.HandshakeTimeout;
        public TimeSpan JoinTimeout { get; init; } = CoEditLimits.JoinTimeout;
        public TimeSpan JoinReplyDelay { get; init; } = CoEditLimits.JoinReplyDelay;
        public TimeSpan ShutdownTimeout { get; init; } = CoEditLimits.ShutdownTimeout;
        public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(20);
        /// <summary>Largest accepted message (1 MB); larger → close 1009.</summary>
        public int MaxMessageBytes { get; init; } = CoEditLimits.MaxMessageBytes;
        /// <summary>Clock used for lockouts and rate limits.</summary>
        public Func<DateTimeOffset>? Clock { get; init; }
    }

    /// <summary>A guest's document change accepted by the session (raise on the UI thread via the dispatcher).</summary>
    public sealed record CoEditRemoteDocumentChange(long Revision, string Text, string AuthorId, string AuthorName, bool Merged, bool Conflict)
    {
        /// <summary>Never prints the document text.</summary>
        public override string ToString() => $"CoEditRemoteDocumentChange {{ Revision = {Revision}, Length = {Text?.Length ?? 0}, AuthorId = {AuthorId} }}";
    }

    /// <summary>A guest's cursor position.</summary>
    public sealed record CoEditPeerCursor(CoEditPeer Peer, int Line, int Column, int? SelectionLength, string? NodeId);

    /// <summary>A guest left (<see cref="CoEditLeaveReasons"/>).</summary>
    public sealed record CoEditPeerDeparture(CoEditPeer Peer, string Reason);

    /// <summary>A refused join (for an unobtrusive host notice). Never carries the attempted PIN.</summary>
    public sealed record CoEditJoinRejection(string RemoteAddress, string Code, string? Name);

    /// <summary>
    /// LAN co-edit host (§3.5.2): a <see cref="TcpListener"/> (http.sys listeners need a URL ACL
    /// to bind a LAN address — C11) bound to <see cref="IPAddress.Loopback"/> by default, a minimal RFC 6455
    /// upgrade (<see cref="WebSocketHandshake"/>), then <see cref="WebSocket.CreateFromStream(Stream, WebSocketCreationOptions)"/>.
    /// Enforces the limits (8 guests, 16 pending handshakes, 1 MB messages → 1009, text only → 1003,
    /// rate limit → <c>rate_limited</c> then 1008, 5 protocol errors → 1002, first frame <c>join</c> within 10 s)
    /// and routes every message through the pure <see cref="CoEditSession"/> under one lock.
    /// Events fire on background threads. Never logs PINs or document text.
    /// </summary>
    public sealed class LanCoEditServerService : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly object _stopGate = new();
        private readonly CoEditSession _session;
        private readonly IPAddress _bindAddress;
        private readonly int _requestedPort;
        private readonly ILogger? _logger;
        private readonly LanCoEditServerOptions _options;
        private readonly Func<DateTimeOffset> _clock;
        private readonly ConcurrentDictionary<string, Connection> _connections = new();
        private readonly CancellationTokenSource _acceptCts = new();
        private readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        private TcpListener? _listener;
        private Task? _acceptLoop;
        private Task? _stopTask;
        private int _pendingHandshakes;
        private long _connectionCounter;
        private volatile bool _stopping;

        /// <summary>
        /// Creates a host for <paramref name="session"/>. <paramref name="bindAddress"/> null means
        /// <see cref="IPAddress.Loopback"/>; <paramref name="port"/> 0 picks any free port (see <see cref="Port"/> after start).
        /// </summary>
        public LanCoEditServerService(
            CoEditSession session,
            IPAddress? bindAddress = null,
            int port = CoEditLimits.DefaultPort,
            ILogger? logger = null,
            LanCoEditServerOptions? options = null)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _bindAddress = bindAddress ?? IPAddress.Loopback;
            _requestedPort = port;
            _logger = logger;
            _options = options ?? new LanCoEditServerOptions();
            _clock = _options.Clock ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>A guest's accepted document change (the host applies it as one undoable patch).</summary>
        public event EventHandler<CoEditRemoteDocumentChange>? RemoteDocumentChanged;
        /// <summary>A guest moved its cursor.</summary>
        public event EventHandler<CoEditPeerCursor>? CursorMoved;
        /// <summary>A guest joined (or its role changed: same peer id).</summary>
        public event EventHandler<CoEditPeer>? PeerJoined;
        /// <summary>A guest left, was removed or dropped.</summary>
        public event EventHandler<CoEditPeerDeparture>? PeerLeft;
        /// <summary>The peer list changed (host first, then guests in join order).</summary>
        public event EventHandler<IReadOnlyList<CoEditPeer>>? PeersChanged;
        /// <summary>A join was refused (bad PIN, lockout, full, …).</summary>
        public event EventHandler<CoEditJoinRejection>? JoinRejected;
        /// <summary>The server stopped (after <see cref="StopAsync"/>).</summary>
        public event EventHandler? Stopped;

        /// <summary>The session this server hosts.</summary>
        public CoEditSession Session => _session;
        /// <summary>The address the listener binds.</summary>
        public IPAddress BindAddress => _bindAddress;
        /// <summary>The actual bound port (valid after <see cref="StartAsync"/>; the requested port before).</summary>
        public int Port { get; private set; }
        /// <summary>True between a successful start and stop.</summary>
        public bool IsRunning => _listener != null && !_stopping;
        /// <summary>Connections in the upgrade phase.</summary>
        public int PendingHandshakes => Volatile.Read(ref _pendingHandshakes);

        /// <summary>Snapshot of the peer list (host first).</summary>
        public IReadOnlyList<CoEditPeer> Peers
        {
            get { lock (_gate) return _session.Peers; }
        }

        /// <summary>Snapshot of the guests' live state (cursor lines etc.).</summary>
        public IReadOnlyList<CoEditPeerState> PeerStates
        {
            get { lock (_gate) return _session.PeerStates; }
        }

        /// <summary>Current authoritative revision.</summary>
        public long Revision
        {
            get { lock (_gate) return _session.Revision; }
        }

        /// <summary>The invite URL for <paramref name="host"/> (an address shown to the user), e.g. <c>ws://192.168.1.20:47810/coedit/K7MQ2P</c>.</summary>
        public string GetInviteUrl(string host) => new CoEditJoinTarget(host, Port, _session.Room).ToUrl();

        /// <summary>
        /// Starts listening. Throws <see cref="CoEditServerException"/> ("Port N is in use or blocked;
        /// choose another port") when the port can't be bound.
        /// </summary>
        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_stopping) throw new InvalidOperationException("The server was stopped.");
            if (_listener != null) return Task.CompletedTask;

            var listener = new TcpListener(_bindAddress, _requestedPort);
            try
            {
                listener.Start(backlog: 32);
            }
            catch (SocketException ex)
            {
                try { listener.Stop(); } catch (SocketException) { }
                _logger?.LogWarning($"Co-edit host could not listen on port {_requestedPort}: {ex.SocketErrorCode}");
                throw new CoEditServerException($"Port {_requestedPort} is in use or blocked; choose another port.", ex);
            }

            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _logger?.LogInformation($"Co-edit host listening on {_bindAddress}:{Port}");
            _acceptLoop = Task.Run(AcceptLoopAsync);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Stops the host: <c>error shutting_down</c> and close 1001 to every guest, waits ≤ 2 s, then
        /// disposes sockets and the listener. Idempotent (every call returns the same task).
        /// </summary>
        public Task StopAsync()
        {
            lock (_stopGate)
            {
                return _stopTask ??= StopCoreAsync();
            }
        }

        public ValueTask DisposeAsync() => new(StopAsync());

        /// <summary>The host's own edit (base = current revision). Broadcasts accepted changes to every guest.</summary>
        public CoEditDocSyncResult HostEdit(string text)
        {
            CoEditDocSyncResult result;
            lock (_gate)
            {
                result = _session.HostEdit(text);
                Dispatch(result.Messages);
            }
            return result;
        }

        /// <summary>The host's edit based on the revision its editor last showed (merged when older).</summary>
        public CoEditDocSyncResult HostEdit(string text, long baseRevision)
        {
            CoEditDocSyncResult result;
            lock (_gate)
            {
                result = _session.HostEdit(text, baseRevision);
                Dispatch(result.Messages);
            }
            return result;
        }

        /// <summary>Broadcasts the host's cursor.</summary>
        public void HostCursor(int line, int column, int? selectionLength = null, string? nodeId = null)
        {
            lock (_gate) Dispatch(_session.HostCursor(line, column, selectionLength, nodeId));
        }

        /// <summary>"Everyone else is read-only".</summary>
        public void SetReadOnly(bool readOnly)
        {
            lock (_gate) Dispatch(_session.SetReadOnly(readOnly));
        }

        /// <summary>Makes a guest an editor or a read-only viewer.</summary>
        public void SetRole(string peerId, CoEditRole role)
        {
            CoEditPeer? updated = null;
            IReadOnlyList<CoEditPeer> peers;
            lock (_gate)
            {
                var messages = _session.SetRole(peerId, role);
                Dispatch(messages);
                if (messages.Count > 0) updated = _session.FindPeer(peerId);
                peers = _session.Peers;
            }
            if (updated != null)
            {
                Raise(PeerJoined, updated);
                Raise(PeersChanged, peers);
            }
        }

        /// <summary>Removes a guest: it gets <c>error removed</c> and close 1008; the others get <c>peer_left removed</c>.</summary>
        public void RemovePeer(string peerId)
        {
            CoEditPeer? removed;
            IReadOnlyList<CoEditPeer> peers;
            lock (_gate)
            {
                removed = _session.FindPeer(peerId);
                if (removed == null) return;
                Dispatch(_session.Remove(peerId));
                foreach (var connection in _connections.Values.Where(c => c.PeerId == peerId))
                {
                    connection.LeaveHandled = true;
                    CloseConnection(connection, WebSocketCloseStatus.PolicyViolation, CoEditErrorCodes.Removed);
                }
                peers = _session.Peers;
            }
            _logger?.LogInformation($"Co-edit peer {peerId} removed by the host");
            Raise(PeerLeft, new CoEditPeerDeparture(removed, CoEditLeaveReasons.Removed));
            Raise(PeersChanged, peers);
        }

        // ---------- accept + handshake ----------

        private async Task AcceptLoopAsync()
        {
            var listener = _listener!;
            var token = _acceptCts.Token;
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    if (token.IsCancellationRequested) break;
                    _logger?.LogWarning($"Co-edit accept failed: {ex.SocketErrorCode}");
                    continue;
                }

                if (Interlocked.Increment(ref _pendingHandshakes) > CoEditLimits.MaxPendingHandshakes)
                {
                    Interlocked.Decrement(ref _pendingHandshakes);
                    client.Dispose();
                    continue;
                }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            var handshakePending = true;
            Connection? connection = null;
            try
            {
                client.NoDelay = true;
                var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                if (remote != null && remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
                var remoteAddress = remote?.ToString() ?? "unknown";
                var stream = client.GetStream();
                var token = _acceptCts.Token;

                var (status, head) = await WebSocketHandshake.ReadRequestHeadAsync(
                    stream, CoEditLimits.MaxHandshakeBytes, _options.HandshakeTimeout, token).ConfigureAwait(false);
                if (status != HandshakeReadStatus.Ok)
                {
                    if (status is HandshakeReadStatus.TooLarge or HandshakeReadStatus.Timeout)
                    {
                        await TryWriteAsync(stream, WebSocketHandshake.BuildErrorResponse(400), token).ConfigureAwait(false);
                    }
                    return;
                }

                bool full;
                lock (_gate) full = _session.IsFull;
                var request = WebSocketHandshake.ParseRequestHead(head);
                var result = WebSocketHandshake.Validate(request, _session.Room, full || _stopping);
                if (!result.Success)
                {
                    _logger?.LogInformation($"Co-edit handshake from {remoteAddress} refused: {result.StatusCode}");
                    await TryWriteAsync(stream, WebSocketHandshake.BuildErrorResponse(result.StatusCode), token).ConfigureAwait(false);
                    return;
                }

                await WebSocketHandshake.WriteResponseAsync(
                    stream, WebSocketHandshake.BuildSwitchingProtocolsResponse(result.AcceptKey!), token).ConfigureAwait(false);

                var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
                {
                    IsServer = true,
                    SubProtocol = "mdd-coedit.v1",
                    KeepAliveInterval = _options.KeepAliveInterval
                });

                Interlocked.Decrement(ref _pendingHandshakes);
                handshakePending = false;

                var id = "c" + Interlocked.Increment(ref _connectionCounter);
                connection = new Connection(id, remoteAddress, socket, _clock);
                _connections[id] = connection;
                if (_stopping)
                {
                    CloseConnection(connection, WebSocketCloseStatus.EndpointUnavailable, CoEditErrorCodes.ShuttingDown);
                }
                await RunConnectionAsync(connection).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or WebSocketException or InvalidOperationException)
            {
                _logger?.LogDebug($"Co-edit connection ended: {ex.GetType().Name}");
            }
            finally
            {
                if (handshakePending) Interlocked.Decrement(ref _pendingHandshakes);
                if (connection != null)
                {
                    _connections.TryRemove(connection.Id, out _);
                    connection.Socket.Dispose();
                }
                client.Dispose();
            }
        }

        private static async Task TryWriteAsync(Stream stream, string response, CancellationToken token)
        {
            try
            {
                await WebSocketHandshake.WriteResponseAsync(stream, response, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException)
            {
                // The peer went away; nothing to report
            }
        }

        // ---------- connection ----------

        private sealed class Connection
        {
            public Connection(string id, string remoteAddress, WebSocket socket, Func<DateTimeOffset> clock)
            {
                Id = id;
                RemoteAddress = remoteAddress;
                Socket = socket;
                Bucket = new TokenBucket(CoEditLimits.MessagesPerSecond, CoEditLimits.MessageBurst, clock);
                Queue = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(512)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait
                });
            }

            public string Id { get; }
            public string RemoteAddress { get; }
            public WebSocket Socket { get; }
            public TokenBucket Bucket { get; }
            public Channel<Outgoing> Queue { get; }
            public CancellationTokenSource Cts { get; } = new();
            public List<DateTimeOffset> Overflows { get; } = new();
            public int ProtocolErrors { get; set; }
            public string? PeerId { get; set; }
            public bool Closing { get; set; }
            public bool LeaveHandled { get; set; }
            public string LeaveReason { get; set; } = CoEditLeaveReasons.Left;
        }

        private readonly record struct Outgoing(string? Json, WebSocketCloseStatus? CloseStatus, string? CloseDescription);

        private async Task RunConnectionAsync(Connection connection)
        {
            var sendLoop = Task.Run(() => SendLoopAsync(connection));
            using var joinTimer = new CancellationTokenSource(_options.JoinTimeout);
            using var joinRegistration = joinTimer.Token.Register(() =>
            {
                lock (_gate)
                {
                    if (connection.PeerId == null)
                    {
                        connection.LeaveReason = CoEditLeaveReasons.Timeout;
                        CloseConnection(connection, WebSocketCloseStatus.PolicyViolation, "join timeout");
                    }
                }
            });

            try
            {
                await ReceiveLoopAsync(connection).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                connection.LeaveReason = CoEditLeaveReasons.Error;
            }

            CoEditPeerDeparture? departure = null;
            IReadOnlyList<CoEditPeer>? peers = null;
            lock (_gate)
            {
                if (connection.PeerId != null && !connection.LeaveHandled)
                {
                    var peer = _session.FindPeer(connection.PeerId);
                    var messages = _session.Leave(connection.PeerId, connection.LeaveReason);
                    Dispatch(messages);
                    if (peer != null)
                    {
                        departure = new CoEditPeerDeparture(peer, connection.LeaveReason);
                        peers = _session.Peers;
                    }
                }
                connection.LeaveHandled = true;
                if (!connection.Closing)
                {
                    connection.Closing = true;
                    connection.Queue.Writer.TryComplete();
                }
            }

            if (departure != null)
            {
                _logger?.LogInformation($"Co-edit peer {departure.Peer.PeerId} left ({departure.Reason})");
                Raise(PeerLeft, departure);
                Raise(PeersChanged, peers!);
            }

            await Task.WhenAny(sendLoop, Task.Delay(_options.ShutdownTimeout)).ConfigureAwait(false);
            connection.Cts.Cancel();
            connection.Socket.Abort();
            try
            {
                await sendLoop.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Aborted
            }
            connection.Cts.Dispose();
        }

        private async Task ReceiveLoopAsync(Connection connection)
        {
            var socket = connection.Socket;
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            var tooBig = false;
            var binary = false;

            while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), connection.Cts.Token).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    lock (_gate)
                    {
                        // The guest started the close: answer it
                        if (!connection.Closing) CloseConnection(connection, WebSocketCloseStatus.NormalClosure, "bye");
                    }
                    return;
                }

                bool closing;
                lock (_gate) closing = connection.Closing;
                if (closing)
                {
                    // Draining until the guest acknowledges our close
                    continue;
                }

                if (received.MessageType == WebSocketMessageType.Binary) binary = true;
                if (!binary && !tooBig)
                {
                    if (message.Length + received.Count > _options.MaxMessageBytes) tooBig = true;
                    else message.Write(buffer, 0, received.Count);
                }

                if (!received.EndOfMessage) continue;

                if (binary)
                {
                    lock (_gate) CloseConnection(connection, WebSocketCloseStatus.InvalidMessageType, "text frames only");
                }
                else if (tooBig)
                {
                    lock (_gate) CloseConnection(connection, WebSocketCloseStatus.MessageTooBig, CoEditErrorCodes.TooLarge);
                }
                else
                {
                    await ProcessMessageAsync(connection, message.GetBuffer(), (int)message.Length).ConfigureAwait(false);
                }
                message.SetLength(0);
                tooBig = false;
                binary = false;
            }
        }

        private async Task ProcessMessageAsync(Connection connection, byte[] bytes, int length)
        {
            string? json;
            try
            {
                json = _strictUtf8.GetString(bytes, 0, length);
            }
            catch (DecoderFallbackException)
            {
                json = null;
            }

            CoEditMessage? message = null;
            string? errorCode = CoEditErrorCodes.Protocol;
            var parsed = json != null && CoEditProtocol.TryParse(json, CoEditDirection.ClientToServer, out message, out errorCode);
            var cost = message is CoEditDocSync ? 2 : 1;

            lock (_gate)
            {
                if (!connection.Bucket.TryTake(cost))
                {
                    var now = _clock();
                    connection.Overflows.RemoveAll(t => now - t > CoEditLimits.RateOverflowWindow);
                    connection.Overflows.Add(now);
                    if (connection.Overflows.Count >= CoEditLimits.RateOverflowsBeforeClose)
                    {
                        _logger?.LogInformation($"Co-edit connection {connection.Id} closed: rate limit");
                        CloseConnection(connection, WebSocketCloseStatus.PolicyViolation, CoEditErrorCodes.RateLimited);
                    }
                    else
                    {
                        Enqueue(connection, new CoEditError(CoEditErrorCodes.RateLimited, "Too many messages; slow down."));
                    }
                    return;
                }

                if (!parsed || message == null)
                {
                    if (errorCode == CoEditErrorCodes.TooLarge)
                    {
                        Enqueue(connection, new CoEditError(CoEditErrorCodes.TooLarge, "The document is too large to share (900 KB maximum)."));
                    }
                    else
                    {
                        ProtocolError(connection, "Invalid message.");
                    }
                    return;
                }
            }

            if (connection.PeerId == null)
            {
                if (message is CoEditJoin join) await HandleJoinAsync(connection, join).ConfigureAwait(false);
                else lock (_gate) ProtocolError(connection, "The first message must be join.");
                return;
            }

            switch (message)
            {
                case CoEditDocSync sync:
                    HandleDocSync(connection, sync);
                    break;
                case CoEditCursor cursor:
                    HandleCursor(connection, cursor);
                    break;
                default:
                    lock (_gate) ProtocolError(connection, "Unexpected message.");
                    break;
            }
        }

        private async Task HandleJoinAsync(Connection connection, CoEditJoin join)
        {
            // PBKDF2 is deliberately slow: verify outside the session lock
            var pinHash = _session.PinHash;
            var pinVerified = pinHash == null || CoEditPinHasher.Verify(pinHash, join.Pin);
            if (_options.JoinReplyDelay > TimeSpan.Zero)
            {
                await Task.Delay(_options.JoinReplyDelay, connection.Cts.Token).ConfigureAwait(false);
            }

            CoEditJoinResult result;
            IReadOnlyList<CoEditPeer> peers;
            lock (_gate)
            {
                if (connection.Closing) return;
                result = _stopping
                    ? new CoEditJoinResult(false, null, null, new CoEditError(CoEditErrorCodes.ShuttingDown, "The host ended the session."), Array.Empty<CoEditOutbound>())
                    : _session.Join(connection.Id, join, connection.RemoteAddress, _clock(), pinVerified);
                if (result.Success)
                {
                    connection.PeerId = result.Peer!.PeerId;
                    Dispatch(result.Messages);
                }
                else
                {
                    Enqueue(connection, result.Error!);
                    CloseConnection(connection, WebSocketCloseStatus.PolicyViolation, result.Error!.Code);
                }
                peers = _session.Peers;
            }

            if (result.Success)
            {
                _logger?.LogInformation($"Co-edit peer {result.Peer!.PeerId} joined from {connection.RemoteAddress} as {result.Peer.Role}");
                Raise(PeerJoined, result.Peer!);
                Raise(PeersChanged, peers);
            }
            else
            {
                _logger?.LogInformation($"Co-edit join from {connection.RemoteAddress} refused: {result.Error!.Code}");
                Raise(JoinRejected, new CoEditJoinRejection(connection.RemoteAddress, result.Error!.Code, join.Name));
            }
        }

        private void HandleDocSync(Connection connection, CoEditDocSync sync)
        {
            CoEditDocSyncResult result;
            CoEditPeer? author;
            lock (_gate)
            {
                result = _session.ApplyDocSync(connection.PeerId!, sync.BaseRevision, sync.Text);
                Dispatch(result.Messages);
                author = _session.FindPeer(connection.PeerId);
            }

            if (result.Accepted && result.Changed)
            {
                Raise(RemoteDocumentChanged, new CoEditRemoteDocumentChange(
                    result.Revision, result.Text, connection.PeerId!, author?.Name ?? connection.PeerId!, result.Merged, result.Conflict));
            }
        }

        private void HandleCursor(Connection connection, CoEditCursor cursor)
        {
            CoEditPeer? peer;
            lock (_gate)
            {
                Dispatch(_session.Cursor(connection.PeerId!, cursor));
                peer = _session.FindPeer(connection.PeerId);
            }
            if (peer != null)
            {
                Raise(CursorMoved, new CoEditPeerCursor(peer, cursor.Line, cursor.Column, cursor.SelectionLength, cursor.NodeId));
            }
        }

        // Caller holds _gate
        private void ProtocolError(Connection connection, string text)
        {
            connection.ProtocolErrors++;
            if (connection.ProtocolErrors >= CoEditLimits.ProtocolErrorsBeforeClose)
            {
                _logger?.LogInformation($"Co-edit connection {connection.Id} closed: protocol errors");
                CloseConnection(connection, WebSocketCloseStatus.ProtocolError, CoEditErrorCodes.Protocol);
            }
            else
            {
                Enqueue(connection, new CoEditError(CoEditErrorCodes.Protocol, text));
            }
        }

        // Caller holds _gate
        private void Dispatch(IReadOnlyList<CoEditOutbound> messages)
        {
            foreach (var outbound in messages)
            {
                var json = CoEditProtocol.Serialize(outbound.Message);
                if (json.Length == 0) continue;
                foreach (var connection in _connections.Values)
                {
                    if (connection.PeerId != null && outbound.IsFor(connection.PeerId)) EnqueueJson(connection, json);
                }
            }
        }

        // Caller holds _gate
        private void Enqueue(Connection connection, CoEditMessage message)
        {
            var json = CoEditProtocol.Serialize(message);
            if (json.Length > 0) EnqueueJson(connection, json);
        }

        // Caller holds _gate
        private void EnqueueJson(Connection connection, string json)
        {
            if (connection.Closing) return;
            if (!connection.Queue.Writer.TryWrite(new Outgoing(json, null, null)))
            {
                // A guest that can't keep up is dropped rather than buffering without bound
                connection.LeaveReason = CoEditLeaveReasons.Error;
                connection.Closing = true;
                connection.Queue.Writer.TryComplete();
                connection.Cts.Cancel();
            }
        }

        // Caller holds _gate (or the connection is not yet shared)
        private void CloseConnection(Connection connection, WebSocketCloseStatus status, string description)
        {
            if (connection.Closing) return;
            connection.Closing = true;
            if (!connection.Queue.Writer.TryWrite(new Outgoing(null, status, description)))
            {
                connection.Cts.Cancel();
            }
            connection.Queue.Writer.TryComplete();

            // If the guest never acknowledges the close, abort after the shutdown timeout
            var cts = connection.Cts;
            _ = Task.Delay(_options.ShutdownTimeout).ContinueWith(_ =>
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Connection already finished
                }
            }, TaskScheduler.Default);
        }

        private async Task SendLoopAsync(Connection connection)
        {
            var socket = connection.Socket;
            var reader = connection.Queue.Reader;
            try
            {
                while (await reader.WaitToReadAsync(connection.Cts.Token).ConfigureAwait(false))
                {
                    while (reader.TryRead(out var item))
                    {
                        if (item.CloseStatus.HasValue)
                        {
                            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                            {
                                await socket.CloseOutputAsync(item.CloseStatus.Value, item.CloseDescription, connection.Cts.Token).ConfigureAwait(false);
                            }
                            return;
                        }
                        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
                        var bytes = Encoding.UTF8.GetBytes(item.Json!);
                        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, connection.Cts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                connection.LeaveReason = CoEditLeaveReasons.Error;
                try
                {
                    connection.Cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already finished
                }
            }
        }

        // ---------- stop ----------

        private async Task StopCoreAsync()
        {
            _stopping = true;
            try
            {
                _acceptCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed
            }
            try
            {
                _listener?.Stop();
            }
            catch (SocketException)
            {
                // Already stopped
            }

            List<Connection> connections;
            lock (_gate)
            {
                Dispatch(_session.Shutdown());
                connections = _connections.Values.ToList();
                foreach (var connection in connections)
                {
                    connection.LeaveHandled = true;
                    CloseConnection(connection, WebSocketCloseStatus.EndpointUnavailable, CoEditErrorCodes.ShuttingDown);
                }
            }

            var deadline = DateTime.UtcNow + _options.ShutdownTimeout;
            while (!_connections.IsEmpty && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20).ConfigureAwait(false);
            }

            foreach (var connection in _connections.Values)
            {
                try
                {
                    connection.Cts.Cancel();
                    connection.Socket.Abort();
                }
                catch (ObjectDisposedException)
                {
                    // Finished meanwhile
                }
            }

            if (_acceptLoop != null)
            {
                await Task.WhenAny(_acceptLoop, Task.Delay(500)).ConfigureAwait(false);
            }

            if (_listener != null) _logger?.LogInformation("Co-edit host stopped");
            Raise(Stopped, EventArgs.Empty);
        }

        private void Raise<T>(EventHandler<T>? handler, T args)
        {
            if (handler == null) return;
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning($"Co-edit event handler failed: {ex.GetType().Name}");
            }
        }

        private void Raise(EventHandler? handler, EventArgs args)
        {
            if (handler == null) return;
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning($"Co-edit event handler failed: {ex.GetType().Name}");
            }
        }
    }
}
