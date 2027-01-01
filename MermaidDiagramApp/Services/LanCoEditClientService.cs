using System;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>A refused or failed join; <see cref="Code"/> is a <see cref="CoEditErrorCodes"/> value when the host replied.</summary>
    public sealed class CoEditClientException : Exception
    {
        public CoEditClientException(string? code, string message, Exception? inner = null) : base(message, inner)
        {
            Code = code;
        }

        /// <summary>The host's error code, or null for connection/timeout failures.</summary>
        public string? Code { get; }
    }

    /// <summary>Tunable timings of the co-edit client (defaults are the spec values).</summary>
    public sealed class LanCoEditClientOptions
    {
        public TimeSpan ConnectTimeout { get; init; } = CoEditLimits.ConnectTimeout;
        /// <summary>How long to wait for <c>welcome</c> after sending <c>join</c> (includes the host's 250 ms reply delay).</summary>
        public TimeSpan WelcomeTimeout { get; init; } = TimeSpan.FromSeconds(5);
        public TimeSpan DocumentCoalesceInterval { get; init; } = CoEditLimits.DocumentCoalesceInterval;
        public TimeSpan CursorInterval { get; init; } = CoEditLimits.CursorInterval;
        public TimeSpan KeepAliveInterval { get; init; } = CoEditLimits.KeepAliveInterval;
        /// <summary>Largest message accepted from the host (welcome JSON can exceed the document size through escaping).</summary>
        public int MaxReceiveBytes { get; init; } = 4 * CoEditLimits.MaxMessageBytes;
    }

    /// <summary>A <c>doc_sync</c> from the host. <see cref="IsOwnEcho"/>: our own change accepted verbatim (only the revision matters).</summary>
    public sealed record CoEditDocumentUpdate(long Revision, string Text, string AuthorId, bool Merged, bool Conflict, bool IsOwnEcho)
    {
        /// <summary>Never prints the document text.</summary>
        public override string ToString() => $"CoEditDocumentUpdate {{ Revision = {Revision}, Length = {Text?.Length ?? 0}, AuthorId = {AuthorId}, IsOwnEcho = {IsOwnEcho} }}";
    }

    /// <summary>Why the client disconnected: a user-facing <see cref="Reason"/>, the close status and the last host error code.</summary>
    public sealed record CoEditDisconnect(string Reason, WebSocketCloseStatus? CloseStatus, string? ErrorCode);

    /// <summary>
    /// LAN co-edit guest: <see cref="ClientWebSocket"/> with the <c>mdd-coedit.v1</c> subprotocol, no
    /// <c>Origin</c> header, 20 s keep-alive and a 5 s connect timeout. Document sends are coalesced
    /// (at most one in flight, latest wins, every 150 ms); cursor sends are limited to 10/s. Events fire
    /// on background threads. No auto-reconnect (the UI offers "Rejoin").
    /// </summary>
    public sealed class LanCoEditClientService : IAsyncDisposable
    {
        private readonly ILogger? _logger;
        private readonly LanCoEditClientOptions _options;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly object _stateGate = new();
        private readonly object _docGate = new();
        private readonly object _cursorGate = new();
        private ClientWebSocket? _socket;
        private CancellationTokenSource? _cts;
        private Task? _receiveLoop;
        private (string Text, long BaseRevision)? _pendingDoc;
        private TaskCompletionSource? _pendingDocDone;
        private bool _docPumpRunning;
        private CoEditCursor? _pendingCursor;
        private bool _cursorPumpRunning;
        private string? _lastErrorCode;
        private bool _leaving;
        private int _disconnected;

        public LanCoEditClientService(ILogger? logger = null, LanCoEditClientOptions? options = null)
        {
            _logger = logger;
            _options = options ?? new LanCoEditClientOptions();
        }

        /// <summary>The host accepted the join.</summary>
        public event EventHandler<CoEditWelcome>? Welcomed;
        /// <summary>A <c>doc_sync</c> arrived (apply with <see cref="TextPatch"/> unless identical / own echo).</summary>
        public event EventHandler<CoEditDocumentUpdate>? DocumentReceived;
        /// <summary>A peer joined, or a known peer's role changed.</summary>
        public event EventHandler<CoEditPeer>? PeerJoined;
        /// <summary>A peer left (<see cref="CoEditPeerEvent.Reason"/>).</summary>
        public event EventHandler<CoEditPeerEvent>? PeerLeft;
        /// <summary>Another participant's cursor (<see cref="CoEditCursor.PeerId"/> set).</summary>
        public event EventHandler<CoEditCursor>? CursorReceived;
        /// <summary>The host changed the read-only flag or our role.</summary>
        public event EventHandler<CoEditSessionState>? SessionStateChanged;
        /// <summary>The host reported an error (read-only, stale, rate limited, …).</summary>
        public event EventHandler<CoEditError>? ErrorReceived;
        /// <summary>The connection ended (raised once per connection).</summary>
        public event EventHandler<CoEditDisconnect>? Disconnected;

        /// <summary>True while joined.</summary>
        public bool IsConnected => _socket?.State == WebSocketState.Open && Volatile.Read(ref _disconnected) == 0;
        /// <summary>Our peer id (after welcome).</summary>
        public string? PeerId { get; private set; }
        /// <summary>Our current role.</summary>
        public CoEditRole Role { get; private set; } = CoEditRole.Editor;
        /// <summary>The session read-only flag.</summary>
        public bool SessionReadOnly { get; private set; }
        /// <summary>The latest revision seen from the host (use it as the next <c>baseRevision</c>).</summary>
        public long LastRevision
        {
            get { lock (_stateGate) return _lastRevision; }
        }

        private long _lastRevision;

        /// <summary>The client string sent in <c>join</c>, e.g. <c>MermaidDiagram/1.9.0</c>.</summary>
        public static string ClientName
        {
            get
            {
                var version = typeof(LanCoEditClientService).Assembly.GetName().Version;
                return version == null ? "MermaidDiagram" : $"MermaidDiagram/{version.Major}.{version.Minor}.{System.Math.Max(0, version.Build)}";
            }
        }

        /// <summary>
        /// Connects, sends <c>join</c> and waits for <c>welcome</c>. Throws <see cref="CoEditClientException"/>
        /// with a user-facing message (and the host's code when it replied with an error).
        /// </summary>
        public async Task<CoEditWelcome> ConnectAsync(CoEditJoinTarget target, string name, string? pin, bool wantViewer, CancellationToken cancellationToken = default)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (_socket != null) throw new InvalidOperationException("Already connected; create a new client to rejoin.");

            var cleanName = CoEditProtocol.CleanName(name) ?? "Guest";
            var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol(CoEditLimits.SubProtocol);
            socket.Options.KeepAliveInterval = _options.KeepAliveInterval;
            socket.Options.CollectHttpResponseDetails = true;
            socket.Options.Proxy = null;
            _socket = socket;
            _cts = new CancellationTokenSource();

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connectCts.CancelAfter(_options.ConnectTimeout);
                try
                {
                    await socket.ConnectAsync(new Uri(target.ToUrl()), connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    Cleanup();
                    throw new CoEditClientException(null, $"Couldn't reach {target.Host}:{target.Port} (timed out).");
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or System.Net.Http.HttpRequestException)
                {
                    var status = socket.HttpStatusCode;
                    Cleanup();
                    throw new CoEditClientException(StatusToCode(status), DescribeConnectFailure(target, status), ex);
                }
            }

            var join = new CoEditJoin(target.Room, cleanName, string.IsNullOrEmpty(pin) ? null : pin, wantViewer ? CoEditRole.ReadOnlyViewer : CoEditRole.Editor, ClientName);
            CoEditMessage? first;
            using (var welcomeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                welcomeCts.CancelAfter(_options.WelcomeTimeout);
                try
                {
                    await SendAsync(join, welcomeCts.Token).ConfigureAwait(false);
                    first = await ReceiveMessageAsync(socket, welcomeCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    Cleanup();
                    throw new CoEditClientException(null, "The host didn't answer the join request.");
                }
                catch (Exception ex) when (ex is WebSocketException or IOException)
                {
                    Cleanup();
                    throw new CoEditClientException(null, "The connection to the host was lost.", ex);
                }
            }

            if (first is CoEditError error)
            {
                Cleanup();
                throw new CoEditClientException(error.Code, error.Message.Length > 0 ? error.Message : error.Code);
            }
            if (first is not CoEditWelcome welcome)
            {
                Cleanup();
                throw new CoEditClientException(CoEditErrorCodes.Protocol, "The host sent an unexpected reply.");
            }

            PeerId = welcome.PeerId;
            Role = welcome.Role;
            SessionReadOnly = welcome.ReadOnly;
            lock (_stateGate) _lastRevision = welcome.Doc.Revision;
            _logger?.LogInformation($"Co-edit joined room as {welcome.PeerId} ({welcome.Role})");
            _receiveLoop = Task.Run(() => ReceiveLoopAsync(socket, _cts.Token));
            Raise(Welcomed, welcome);
            return welcome;
        }

        /// <summary>
        /// Queues the full local text based on <paramref name="baseRevision"/>. Sends are coalesced: at
        /// most one in flight and the latest text wins within 150 ms. The task completes once this text
        /// (or a newer one) was handed to the socket; it never faults. Texts over 900 KB raise
        /// <see cref="ErrorReceived"/> (<c>too_large</c>) locally and are not sent.
        /// </summary>
        public Task SendDocumentAsync(string text, long baseRevision)
        {
            if (!IsConnected) return Task.CompletedTask;
            if (!CoEditProtocol.IsDocumentWithinLimit(text)
                || CoEditProtocol.Serialize(new CoEditDocSync(baseRevision, text ?? string.Empty)).Length > CoEditLimits.MaxMessageBytes)
            {
                Raise(ErrorReceived, new CoEditError(CoEditErrorCodes.TooLarge, "The document is too large to share (900 KB maximum)."));
                return Task.CompletedTask;
            }

            lock (_docGate)
            {
                _pendingDoc = (text ?? string.Empty, System.Math.Max(0, baseRevision));
                _pendingDocDone ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var done = _pendingDocDone.Task;
                if (!_docPumpRunning)
                {
                    _docPumpRunning = true;
                    _ = Task.Run(DocumentPumpAsync);
                }
                return done;
            }
        }

        /// <summary>Queues a cursor update (1-based line/column); at most 10 per second, latest wins.</summary>
        public Task SendCursorAsync(int line, int column, string? nodeId = null, int? selectionLength = null)
        {
            if (!IsConnected || line < 1 || column < 1) return Task.CompletedTask;
            var cursor = new CoEditCursor(line, column, selectionLength is >= 0 ? selectionLength : null,
                nodeId is { Length: > 0 and <= CoEditLimits.MaxNodeIdLength } ? nodeId : null);
            lock (_cursorGate)
            {
                _pendingCursor = cursor;
                if (!_cursorPumpRunning)
                {
                    _cursorPumpRunning = true;
                    _ = Task.Run(CursorPumpAsync);
                }
            }
            return Task.CompletedTask;
        }

        /// <summary>Leaves the session: close 1000, wait ≤ 2 s for the host's acknowledgement, then dispose.</summary>
        public async Task LeaveAsync()
        {
            var socket = _socket;
            if (socket == null) return;
            _leaving = true;
            try
            {
                using var cts = new CancellationTokenSource(CoEditLimits.ShutdownTimeout);
                await _sendLock.WaitAsync(cts.Token).ConfigureAwait(false);
                try
                {
                    if (socket.State == WebSocketState.Open)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "left", cts.Token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _sendLock.Release();
                }
                if (_receiveLoop != null) await Task.WhenAny(_receiveLoop, Task.Delay(CoEditLimits.ShutdownTimeout)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Closing anyway
            }
            RaiseDisconnected(new CoEditDisconnect("You left the session.", WebSocketCloseStatus.NormalClosure, null));
            Cleanup();
        }

        public async ValueTask DisposeAsync()
        {
            await LeaveAsync().ConfigureAwait(false);
        }

        // ---------- internals ----------

        private async Task DocumentPumpAsync()
        {
            while (true)
            {
                (string Text, long BaseRevision) next;
                TaskCompletionSource? done;
                lock (_docGate)
                {
                    if (_pendingDoc == null || !IsConnected)
                    {
                        _pendingDocDone?.TrySetResult();
                        _pendingDocDone = null;
                        _pendingDoc = null;
                        _docPumpRunning = false;
                        return;
                    }
                    next = _pendingDoc.Value;
                    done = _pendingDocDone;
                    _pendingDoc = null;
                    _pendingDocDone = null;
                }

                try
                {
                    await SendAsync(new CoEditDocSync(next.BaseRevision, next.Text), _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
                {
                    _logger?.LogDebug($"Co-edit document send failed: {ex.GetType().Name}");
                }
                done?.TrySetResult();
                await Task.Delay(_options.DocumentCoalesceInterval).ConfigureAwait(false);
            }
        }

        private async Task CursorPumpAsync()
        {
            while (true)
            {
                CoEditCursor next;
                lock (_cursorGate)
                {
                    if (_pendingCursor == null || !IsConnected)
                    {
                        _pendingCursor = null;
                        _cursorPumpRunning = false;
                        return;
                    }
                    next = _pendingCursor;
                    _pendingCursor = null;
                }

                try
                {
                    await SendAsync(next, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
                {
                    _logger?.LogDebug($"Co-edit cursor send failed: {ex.GetType().Name}");
                }
                await Task.Delay(_options.CursorInterval).ConfigureAwait(false);
            }
        }

        private async Task SendAsync(CoEditMessage message, CancellationToken cancellationToken)
        {
            var socket = _socket ?? throw new InvalidOperationException("Not connected.");
            var bytes = Encoding.UTF8.GetBytes(CoEditProtocol.Serialize(message));
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (socket.State != WebSocketState.Open) return;
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        /// <summary>Reads one text message; null when the host closed. Oversized/binary messages throw.</summary>
        private async Task<CoEditMessage?> ReceiveMessageAsync(WebSocket socket, CancellationToken cancellationToken)
        {
            var buffer = new byte[16 * 1024];
            using var stream = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                if (result.MessageType == WebSocketMessageType.Binary) throw new WebSocketException("Unexpected binary message.");
                if (stream.Length + result.Count > _options.MaxReceiveBytes) throw new WebSocketException("Message too large.");
                stream.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;

                var json = Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
                stream.SetLength(0);
                if (CoEditProtocol.TryParse(json, CoEditDirection.ServerToClient, out var message, out _)) return message;
                _logger?.LogDebug("Co-edit: ignored an invalid message from the host");
            }
        }

        private async Task ReceiveLoopAsync(WebSocket socket, CancellationToken cancellationToken)
        {
            string reason;
            try
            {
                while (true)
                {
                    var message = await ReceiveMessageAsync(socket, cancellationToken).ConfigureAwait(false);
                    if (message == null) break;
                    Handle(message);
                }
                reason = DescribeClose(socket.CloseStatus);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                reason = _leaving ? "You left the session." : "The connection to the host was lost.";
            }

            if (socket.State == WebSocketState.CloseReceived && !_leaving)
            {
                try
                {
                    using var cts = new CancellationTokenSource(CoEditLimits.ShutdownTimeout);
                    await _sendLock.WaitAsync(cts.Token).ConfigureAwait(false);
                    try
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        _sendLock.Release();
                    }
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
                {
                    // Already gone
                }
            }

            RaiseDisconnected(new CoEditDisconnect(reason, socket.CloseStatus, _lastErrorCode));
        }

        private void Handle(CoEditMessage message)
        {
            switch (message)
            {
                case CoEditDocBroadcast doc:
                    lock (_stateGate)
                    {
                        if (doc.Revision > _lastRevision) _lastRevision = doc.Revision;
                    }
                    var ownEcho = doc.AuthorId == PeerId && !doc.Merged && !doc.Conflict;
                    Raise(DocumentReceived, new CoEditDocumentUpdate(doc.Revision, doc.Text, doc.AuthorId, doc.Merged, doc.Conflict, ownEcho));
                    break;
                case CoEditCursor cursor:
                    Raise(CursorReceived, cursor);
                    break;
                case CoEditPeerEvent peerEvent when peerEvent.Kind == CoEditPeerEventKind.Joined:
                    Raise(PeerJoined, new CoEditPeer(peerEvent.PeerId, peerEvent.Name ?? peerEvent.PeerId, peerEvent.Role, peerEvent.Color));
                    break;
                case CoEditPeerEvent peerEvent:
                    Raise(PeerLeft, peerEvent);
                    break;
                case CoEditSessionState state:
                    Role = state.YourRole;
                    SessionReadOnly = state.ReadOnly;
                    Raise(SessionStateChanged, state);
                    break;
                case CoEditError error:
                    _lastErrorCode = error.Code;
                    if (error.Code == CoEditErrorCodes.Stale && error.Revision.HasValue)
                    {
                        lock (_stateGate)
                        {
                            if (error.Revision.Value > _lastRevision) _lastRevision = error.Revision.Value;
                        }
                    }
                    Raise(ErrorReceived, error);
                    break;
            }
        }

        private string DescribeClose(WebSocketCloseStatus? status)
        {
            if (_leaving) return "You left the session.";
            if (_lastErrorCode == CoEditErrorCodes.Removed) return "The host removed you from the session.";
            return status switch
            {
                WebSocketCloseStatus.EndpointUnavailable => "The host ended the session.",
                WebSocketCloseStatus.MessageTooBig => "The change was too large to send.",
                WebSocketCloseStatus.PolicyViolation => _lastErrorCode == CoEditErrorCodes.RateLimited
                    ? "Disconnected: too many messages."
                    : "The host closed the connection.",
                _ => "The host closed the connection."
            };
        }

        private static string? StatusToCode(HttpStatusCode status) => status switch
        {
            HttpStatusCode.NotFound => CoEditErrorCodes.RoomNotFound,
            HttpStatusCode.ServiceUnavailable => CoEditErrorCodes.RoomFull,
            _ => null
        };

        private static string DescribeConnectFailure(CoEditJoinTarget target, HttpStatusCode status) => status switch
        {
            HttpStatusCode.NotFound => "That room doesn't exist on this host.",
            HttpStatusCode.ServiceUnavailable => "The session is full.",
            HttpStatusCode.Forbidden => "The host refused the connection.",
            HttpStatusCode.BadRequest => "The host rejected the connection request.",
            _ => $"Couldn't connect to {target.Host}:{target.Port}. Check the address and that the host is sharing."
        };

        private void RaiseDisconnected(CoEditDisconnect disconnect)
        {
            if (Interlocked.Exchange(ref _disconnected, 1) != 0) return;
            _logger?.LogInformation($"Co-edit disconnected: {disconnect.Reason}");
            Raise(Disconnected, disconnect);
        }

        private void Cleanup()
        {
            try
            {
                _cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed
            }
            _socket?.Dispose();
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
    }
}
