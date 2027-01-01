using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Models;

/// <summary>
/// Role of a co-edit participant. On the wire: <c>host</c>, <c>editor</c>, <c>viewer</c>.
/// The enum names match the <c>CoEdit.DefaultRole</c> setting values (<c>Editor</c> | <c>ReadOnlyViewer</c>).
/// </summary>
public enum CoEditRole { Editor, ReadOnlyViewer, Host }

/// <summary>Whether a <see cref="CoEditPeerEvent"/> announces a join (or role update) or a departure.</summary>
public enum CoEditPeerEventKind { Joined, Left }

/// <summary>Fixed limits and timings of the LAN co-edit protocol (§3.5.2).</summary>
public static class CoEditLimits
{
    /// <summary>Maximum number of guests (the host is not counted).</summary>
    public const int MaxPeers = 8;
    /// <summary>Largest accepted WebSocket message (frames are reassembled); larger → close 1009.</summary>
    public const int MaxMessageBytes = 1_048_576;
    /// <summary>Largest shared document, in UTF-8 bytes (900 KB).</summary>
    public const int MaxDocumentBytes = 900 * 1024;
    /// <summary>Maximum simultaneous connections still in the HTTP upgrade phase.</summary>
    public const int MaxPendingHandshakes = 16;
    /// <summary>Maximum size of the HTTP upgrade request head.</summary>
    public const int MaxHandshakeBytes = 8 * 1024;
    /// <summary>Maximum JSON nesting depth of a protocol message.</summary>
    public const int MaxJsonDepth = 8;
    public const int MaxNameLength = 40;
    public const int MaxClientLength = 40;
    public const int MaxNodeIdLength = 200;
    public const int MaxFileNameLength = 260;
    public const int MaxErrorMessageLength = 500;
    /// <summary>Display-name variants tried (<c>Ann</c>, <c>Ann (2)</c> … <c>Ann (20)</c>) before <c>name_taken</c>.</summary>
    public const int MaxNameVariants = 20;
    public const int MinPinLength = 4;
    public const int MaxPinLength = 8;

    /// <summary>Token bucket: messages per second and burst size per connection.</summary>
    public const double MessagesPerSecond = 20;
    public const double MessageBurst = 40;
    /// <summary>Rate-limit overflows within <see cref="RateOverflowWindow"/> before close 1008.</summary>
    public const int RateOverflowsBeforeClose = 3;
    public static readonly TimeSpan RateOverflowWindow = TimeSpan.FromSeconds(10);
    /// <summary>Protocol errors before close 1002.</summary>
    public const int ProtocolErrorsBeforeClose = 5;

    /// <summary>Failed joins per remote address within <see cref="FailedJoinWindow"/> before a lockout.</summary>
    public const int FailedJoinLimit = 5;
    public static readonly TimeSpan FailedJoinWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromSeconds(60);
    /// <summary>Uniform delay before every join reply (blunts timing attacks).</summary>
    public static readonly TimeSpan JoinReplyDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>History ring buffer used for three-way merges.</summary>
    public const int HistoryEntries = 64;
    public const long HistoryMaxBytes = 8L * 1024 * 1024;

    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);
    /// <summary>Host and guest document sends are coalesced (latest wins) at this interval.</summary>
    public static readonly TimeSpan DocumentCoalesceInterval = TimeSpan.FromMilliseconds(150);
    /// <summary>Cursor updates are sent at most every 100 ms (≤ 10/s).</summary>
    public static readonly TimeSpan CursorInterval = TimeSpan.FromMilliseconds(100);

    public const int DefaultPort = 47810;
    /// <summary>WebSocket subprotocol required by the handshake.</summary>
    public const string SubProtocol = "mdd-coedit.v1";
    /// <summary>Protocol version (<c>v</c> property).</summary>
    public const int ProtocolVersion = 1;
}

/// <summary>Error codes of the <c>error</c> message.</summary>
public static class CoEditErrorCodes
{
    public const string BadPin = "bad_pin";
    public const string RoomNotFound = "room_not_found";
    public const string RoomFull = "room_full";
    public const string ReadOnly = "read_only";
    public const string Stale = "stale";
    public const string TooLarge = "too_large";
    public const string RateLimited = "rate_limited";
    public const string Protocol = "protocol";
    public const string LockedOut = "locked_out";
    public const string ShuttingDown = "shutting_down";
    public const string NameTaken = "name_taken";
    public const string Removed = "removed";

    /// <summary>Every valid code.</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        BadPin, RoomNotFound, RoomFull, ReadOnly, Stale, TooLarge, RateLimited,
        Protocol, LockedOut, ShuttingDown, NameTaken, Removed
    };
}

/// <summary>Reasons carried by <c>peer_left</c>.</summary>
public static class CoEditLeaveReasons
{
    public const string Left = "left";
    public const string Removed = "removed";
    public const string Timeout = "timeout";
    public const string Error = "error";

    public static readonly IReadOnlyList<string> All = new[] { Left, Removed, Timeout, Error };
}

/// <summary>Wire type names (property <c>t</c>).</summary>
public static class CoEditMessageTypes
{
    public const string Join = "join";
    public const string Welcome = "welcome";
    public const string DocSync = "doc_sync";
    public const string CursorUpdate = "cursor_update";
    public const string PeerJoined = "peer_joined";
    public const string PeerLeft = "peer_left";
    public const string SessionState = "session_state";
    public const string Error = "error";
}

/// <summary>A participant as shown in peer lists (<c>peerId</c>, <c>name</c>, <c>role</c>, <c>color</c> 1–8).</summary>
public sealed record CoEditPeer(string PeerId, string Name, CoEditRole Role, int Color);

/// <summary>The shared document inside <c>welcome</c>.</summary>
public sealed record CoEditDocument(long Revision, string Text, string FileName, bool IsMarkdown)
{
    /// <summary>Never prints the document text.</summary>
    public override string ToString() => $"CoEditDocument {{ Revision = {Revision}, Length = {Text?.Length ?? 0}, FileName = {FileName}, IsMarkdown = {IsMarkdown} }}";
}

/// <summary>Base of every protocol message; <see cref="Type"/> is the wire <c>t</c> value.</summary>
public abstract record CoEditMessage
{
    /// <summary>The wire type (<c>t</c>).</summary>
    public abstract string Type { get; }
}

/// <summary><c>join</c> (C→S). The first frame of every connection.</summary>
public sealed record CoEditJoin(string Room, string Name, string? Pin, CoEditRole Role, string Client) : CoEditMessage
{
    public override string Type => CoEditMessageTypes.Join;

    /// <summary>Never prints the PIN.</summary>
    public override string ToString() => $"CoEditJoin {{ Room = {Room}, Name = {Name}, HasPin = {!string.IsNullOrEmpty(Pin)}, Role = {Role}, Client = {Client} }}";
}

/// <summary><c>welcome</c> (S→C): the granted role, colour, session flag, document and current peers.</summary>
public sealed record CoEditWelcome(
    string PeerId,
    CoEditRole Role,
    int Color,
    string Room,
    bool ReadOnly,
    CoEditDocument Doc,
    IReadOnlyList<CoEditPeer> Peers,
    int MaxMessageBytes,
    int MaxPeers) : CoEditMessage
{
    public override string Type => CoEditMessageTypes.Welcome;
}

/// <summary><c>doc_sync</c> (C→S): the full text the client has, based on <see cref="BaseRevision"/>.</summary>
public sealed record CoEditDocSync(long BaseRevision, string Text) : CoEditMessage
{
    public override string Type => CoEditMessageTypes.DocSync;

    /// <summary>Never prints the document text.</summary>
    public override string ToString() => $"CoEditDocSync {{ BaseRevision = {BaseRevision}, Length = {Text?.Length ?? 0} }}";
}

/// <summary><c>doc_sync</c> (S→C): the authoritative text at <see cref="Revision"/>.</summary>
public sealed record CoEditDocBroadcast(long Revision, string Text, string AuthorId, bool Merged, bool Conflict) : CoEditMessage
{
    public override string Type => CoEditMessageTypes.DocSync;

    /// <summary>Never prints the document text.</summary>
    public override string ToString() => $"CoEditDocBroadcast {{ Revision = {Revision}, Length = {Text?.Length ?? 0}, AuthorId = {AuthorId}, Merged = {Merged}, Conflict = {Conflict} }}";
}

/// <summary>
/// <c>cursor_update</c>. C→S carries only the position; S→C adds <see cref="PeerId"/>, <see cref="Name"/> and <see cref="Color"/>.
/// </summary>
public sealed record CoEditCursor(int Line, int Column, int? SelectionLength, string? NodeId) : CoEditMessage
{
    public override string Type => CoEditMessageTypes.CursorUpdate;
    public string? PeerId { get; init; }
    public string? Name { get; init; }
    public int? Color { get; init; }
}

/// <summary>
/// <c>peer_joined</c> (<see cref="Name"/>, <see cref="Role"/>, <see cref="Color"/>) or <c>peer_left</c> (<see cref="Reason"/>).
/// A <c>peer_joined</c> for a known peer id is a role/name update.
/// </summary>
public sealed record CoEditPeerEvent(CoEditPeerEventKind Kind, string PeerId) : CoEditMessage
{
    public override string Type => Kind == CoEditPeerEventKind.Joined ? CoEditMessageTypes.PeerJoined : CoEditMessageTypes.PeerLeft;
    public string? Name { get; init; }
    public CoEditRole Role { get; init; } = CoEditRole.Editor;
    public int Color { get; init; } = 1;
    /// <summary>One of <see cref="CoEditLeaveReasons"/> (peer_left only).</summary>
    public string? Reason { get; init; }

    /// <summary>A <c>peer_joined</c> event for <paramref name="peer"/>.</summary>
    public static CoEditPeerEvent JoinedFrom(CoEditPeer peer) =>
        new(CoEditPeerEventKind.Joined, peer.PeerId) { Name = peer.Name, Role = peer.Role, Color = peer.Color };

    /// <summary>A <c>peer_left</c> event.</summary>
    public static CoEditPeerEvent LeftFrom(string peerId, string reason) =>
        new(CoEditPeerEventKind.Left, peerId) { Reason = reason };
}

/// <summary><c>session_state</c> (S→C): the session read-only flag and the receiver's role.</summary>
public sealed record CoEditSessionState(bool ReadOnly, CoEditRole YourRole) : CoEditMessage
{
    public override string Type => CoEditMessageTypes.SessionState;
}

/// <summary><c>error</c> (S→C): one of <see cref="CoEditErrorCodes"/>, a user-facing message and an optional revision.</summary>
public sealed record CoEditError(string Code, string Message, long? Revision = null) : CoEditMessage
{
    public override string Type => CoEditMessageTypes.Error;
}

/// <summary>
/// Where a guest connects: <c>ws://{Host}:{Port}/coedit/{Room}</c>. Parsing lives in
/// <c>Services/CoEditJoinTarget.cs</c> (<c>CoEditJoinTarget.TryParse</c>).
/// </summary>
public sealed partial record CoEditJoinTarget(string Host, int Port, string Room);
