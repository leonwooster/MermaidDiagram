using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Who receives an outbound co-edit message.</summary>
    public enum CoEditAudience
    {
        /// <summary>Only <see cref="CoEditOutbound.PeerId"/>.</summary>
        One,
        /// <summary>Every joined guest.</summary>
        AllGuests,
        /// <summary>Every joined guest except <see cref="CoEditOutbound.PeerId"/>.</summary>
        AllGuestsExcept
    }

    /// <summary>A message the server must send, and to whom. The host itself is never a socket recipient.</summary>
    public sealed record CoEditOutbound(CoEditMessage Message, CoEditAudience Audience, string? PeerId = null)
    {
        public static CoEditOutbound To(string peerId, CoEditMessage message) => new(message, CoEditAudience.One, peerId);
        public static CoEditOutbound Everyone(CoEditMessage message) => new(message, CoEditAudience.AllGuests);
        public static CoEditOutbound AllExcept(string peerId, CoEditMessage message) => new(message, CoEditAudience.AllGuestsExcept, peerId);

        /// <summary>True when <paramref name="peerId"/> should receive this message.</summary>
        public bool IsFor(string peerId) => Audience switch
        {
            CoEditAudience.One => PeerId == peerId,
            CoEditAudience.AllGuestsExcept => PeerId != peerId,
            _ => true
        };
    }

    /// <summary>Outcome of <see cref="CoEditSession.Join"/>.</summary>
    public sealed record CoEditJoinResult(
        bool Success,
        CoEditPeer? Peer,
        CoEditWelcome? Welcome,
        CoEditError? Error,
        IReadOnlyList<CoEditOutbound> Messages);

    /// <summary>
    /// Outcome of <see cref="CoEditSession.ApplyDocSync"/> / <see cref="CoEditSession.HostEdit(string)"/>:
    /// when <see cref="Accepted"/>, <see cref="Text"/> is the new authoritative text at <see cref="Revision"/>
    /// (<see cref="Changed"/> is false for a no-op). <see cref="Messages"/> lists what to send.
    /// </summary>
    public sealed record CoEditDocSyncResult(
        bool Accepted,
        bool Changed,
        long Revision,
        string Text,
        bool Merged,
        bool Conflict,
        CoEditError? Error,
        IReadOnlyList<CoEditOutbound> Messages);

    /// <summary>A participant's live state (the host UI shows it in the peer list).</summary>
    public sealed record CoEditPeerState(CoEditPeer Peer, string ConnectionId, string RemoteAddress, int? Line, int? Column, string? NodeId);

    /// <summary>
    /// Pure, socket-free co-edit session state machine (§3.5.3). The server calls it under one lock
    /// (it is not thread-safe itself). Holds the room, the authoritative text and revision, the peers,
    /// the read-only flag and a bounded history used for three-way merges. Every mutation returns
    /// the messages to send, so every rule is unit-testable.
    /// </summary>
    public sealed class CoEditSession
    {
        /// <summary>Peer id of the host (never a socket).</summary>
        public const string HostPeerId = "host";

        private sealed class PeerEntry
        {
            public PeerEntry(string peerId, string connectionId, string remoteAddress, string name, CoEditRole role, int color)
            {
                PeerId = peerId;
                ConnectionId = connectionId;
                RemoteAddress = remoteAddress;
                Name = name;
                Role = role;
                Color = color;
            }

            public string PeerId { get; }
            public string ConnectionId { get; }
            public string RemoteAddress { get; }
            public string Name { get; set; }
            public CoEditRole Role { get; set; }
            public int Color { get; }
            public int? Line { get; set; }
            public int? Column { get; set; }
            public string? NodeId { get; set; }

            public CoEditPeer ToPeer() => new(PeerId, Name, Role, Color);
        }

        private sealed class FailureRecord
        {
            public List<DateTimeOffset> Failures { get; } = new();
            public DateTimeOffset? LockedUntil { get; set; }
        }

        private readonly List<PeerEntry> _peers = new();
        private readonly LinkedList<(long Revision, string Text, long Bytes)> _history = new();
        private readonly Dictionary<string, FailureRecord> _failures = new(StringComparer.OrdinalIgnoreCase);
        private readonly CoEditPinHash? _pinHash;
        private long _historyBytes;
        private int _nextPeerNumber;
        private int _joinCount;

        /// <summary>
        /// Starts a session at revision 1. Throws <see cref="ArgumentException"/> for an invalid room
        /// code or a document over <see cref="CoEditLimits.MaxDocumentBytes"/> (check
        /// <see cref="IsShareable"/> first).
        /// </summary>
        public CoEditSession(
            string room,
            string? text,
            string? fileName,
            bool isMarkdown,
            string? hostName,
            CoEditPinHash? pinHash = null,
            CoEditRole defaultGuestRole = CoEditRole.Editor)
        {
            var normalized = CoEditRoomCode.Normalize(room);
            if (!CoEditRoomCode.IsValid(normalized)) throw new ArgumentException("Invalid room code.", nameof(room));
            if (!IsShareable(text)) throw new ArgumentException("The document is too large to share.", nameof(text));

            Room = normalized;
            Text = text ?? string.Empty;
            FileName = CoEditProtocol.CleanName(fileName, CoEditLimits.MaxFileNameLength) ?? "Untitled";
            IsMarkdown = isMarkdown;
            HostName = CoEditProtocol.CleanName(hostName) ?? "Host";
            _pinHash = pinHash;
            DefaultGuestRole = defaultGuestRole == CoEditRole.ReadOnlyViewer ? CoEditRole.ReadOnlyViewer : CoEditRole.Editor;
            Revision = 1;
            LastAuthorId = HostPeerId;
            AddHistory(Revision, Text);
        }

        /// <summary>True when <paramref name="text"/> fits the 900 KB document cap.</summary>
        public static bool IsShareable(string? text) => CoEditProtocol.IsDocumentWithinLimit(text);

        public string Room { get; }
        public long Revision { get; private set; }
        public string Text { get; private set; }
        public string FileName { get; }
        public bool IsMarkdown { get; }
        public string HostName { get; }
        /// <summary>Host colour slot (always 1).</summary>
        public int HostColor => 1;
        /// <summary>When true, only the host may edit.</summary>
        public bool ReadOnly { get; private set; }
        /// <summary>Role granted to guests that ask for <c>editor</c>.</summary>
        public CoEditRole DefaultGuestRole { get; }
        /// <summary>True when joins require a PIN.</summary>
        public bool RequiresPin => _pinHash != null;
        /// <summary>The PIN hash (for verification outside the server lock); null without a PIN.</summary>
        public CoEditPinHash? PinHash => _pinHash;
        /// <summary>Author of the current revision.</summary>
        public string LastAuthorId { get; private set; }
        /// <summary>Number of joined guests.</summary>
        public int GuestCount => _peers.Count;
        /// <summary>True when no more guests can join.</summary>
        public bool IsFull => _peers.Count >= CoEditLimits.MaxPeers;

        /// <summary>The host followed by every guest, in join order.</summary>
        public IReadOnlyList<CoEditPeer> Peers
        {
            get
            {
                var list = new List<CoEditPeer> { new(HostPeerId, HostName, CoEditRole.Host, HostColor) };
                list.AddRange(_peers.Select(p => p.ToPeer()));
                return list;
            }
        }

        /// <summary>Live state of each guest (connection, address, last cursor).</summary>
        public IReadOnlyList<CoEditPeerState> PeerStates =>
            _peers.Select(p => new CoEditPeerState(p.ToPeer(), p.ConnectionId, p.RemoteAddress, p.Line, p.Column, p.NodeId)).ToList();

        /// <summary>The retained (revision, text) pairs, oldest first (≤ 64 entries, ≤ 8 MB).</summary>
        public IReadOnlyList<(long Revision, string Text)> History => _history.Select(h => (h.Revision, h.Text)).ToList();

        /// <summary>Total UTF-8 bytes held by <see cref="History"/>.</summary>
        public long HistoryBytes => _historyBytes;

        /// <summary>The peer id bound to <paramref name="connectionId"/>, or null before a successful join.</summary>
        public string? PeerIdForConnection(string connectionId) => _peers.FirstOrDefault(p => p.ConnectionId == connectionId)?.PeerId;

        /// <summary>The guest with <paramref name="peerId"/>, or null.</summary>
        public CoEditPeer? FindPeer(string? peerId) => _peers.FirstOrDefault(p => p.PeerId == peerId)?.ToPeer();

        /// <summary>True when <paramref name="remoteAddress"/> is locked out at <paramref name="now"/>.</summary>
        public bool IsLockedOut(string remoteAddress, DateTimeOffset now) =>
            _failures.TryGetValue(remoteAddress ?? string.Empty, out var record) && record.LockedUntil.HasValue && now < record.LockedUntil.Value;

        /// <summary>
        /// Handles a <c>join</c>: lockout → room → PIN (5 failures per 60 s per address lock it for 60 s)
        /// → duplicate connection → full → display name (suffix <c> (2)</c> … <c> (20)</c>, else
        /// <c>name_taken</c>) → role (viewer requests are honoured; editor requests get the default guest role).
        /// <paramref name="pinVerified"/> lets the server run the slow PBKDF2 check outside its lock;
        /// null verifies here.
        /// </summary>
        public CoEditJoinResult Join(string connectionId, CoEditJoin join, string remoteAddress, DateTimeOffset now, bool? pinVerified = null)
        {
            var address = remoteAddress ?? string.Empty;
            if (join == null) return JoinFailure(CoEditErrorCodes.Protocol, "Invalid join request.");

            if (IsLockedOut(address, now))
            {
                return JoinFailure(CoEditErrorCodes.LockedOut, "Too many failed attempts. Try again in a minute.");
            }

            if (!string.Equals(CoEditRoomCode.Normalize(join.Room), Room, StringComparison.Ordinal))
            {
                return RecordFailure(address, now, CoEditErrorCodes.RoomNotFound, "That room doesn't exist.");
            }

            if (_pinHash != null)
            {
                var ok = pinVerified ?? CoEditPinHasher.Verify(_pinHash, join.Pin);
                if (!ok) return RecordFailure(address, now, CoEditErrorCodes.BadPin, "Wrong PIN.");
            }

            if (_peers.Any(p => p.ConnectionId == connectionId))
            {
                return JoinFailure(CoEditErrorCodes.Protocol, "Already joined.");
            }

            if (IsFull)
            {
                return JoinFailure(CoEditErrorCodes.RoomFull, $"The session is full ({CoEditLimits.MaxPeers} guests).");
            }

            var name = ChooseName(CoEditProtocol.CleanName(join.Name) ?? "Guest");
            if (name == null)
            {
                return JoinFailure(CoEditErrorCodes.NameTaken, "That display name is taken. Choose another name.");
            }

            _failures.Remove(address);
            var role = join.Role == CoEditRole.ReadOnlyViewer ? CoEditRole.ReadOnlyViewer : DefaultGuestRole;
            var peerId = "p" + (++_nextPeerNumber);
            var color = ChooseColor();
            _joinCount++;
            var entry = new PeerEntry(peerId, connectionId, address, name, role, color);
            var others = Peers;
            _peers.Add(entry);

            var peer = entry.ToPeer();
            var welcome = new CoEditWelcome(
                peerId, role, color, Room, ReadOnly,
                new CoEditDocument(Revision, Text, FileName, IsMarkdown),
                others, CoEditLimits.MaxMessageBytes, CoEditLimits.MaxPeers);
            var messages = new List<CoEditOutbound>
            {
                CoEditOutbound.To(peerId, welcome),
                CoEditOutbound.AllExcept(peerId, CoEditPeerEvent.JoinedFrom(peer))
            };
            return new CoEditJoinResult(true, peer, welcome, null, messages);
        }

        /// <summary>
        /// Applies a guest's <c>doc_sync</c>: read-only/viewer → <c>read_only</c>; over the cap →
        /// <c>too_large</c>; current base → accept; older base still in history → three-way merge
        /// (overlaps: incoming wins, <c>conflict:true</c>); unknown or future base → <c>stale</c> plus a
        /// <c>doc_sync</c> of the current text to the sender. Accepted changes are broadcast to every
        /// guest, the author included.
        /// </summary>
        public CoEditDocSyncResult ApplyDocSync(string peerId, long baseRevision, string? text)
        {
            var isHost = peerId == HostPeerId;
            var peer = isHost ? null : _peers.FirstOrDefault(p => p.PeerId == peerId);
            if (!isHost && peer == null)
            {
                return Refused(new CoEditError(CoEditErrorCodes.Protocol, "Join the session first."), null);
            }

            if (!isHost && (peer!.Role == CoEditRole.ReadOnlyViewer || ReadOnly))
            {
                return Refused(new CoEditError(CoEditErrorCodes.ReadOnly, "Read-only: the host controls editing.", Revision), peerId);
            }

            var incoming = text ?? string.Empty;
            if (!IsShareable(incoming))
            {
                return Refused(new CoEditError(CoEditErrorCodes.TooLarge, "The document is too large to share (900 KB maximum).", Revision), isHost ? null : peerId);
            }

            if (baseRevision == Revision)
            {
                return Accept(peerId, isHost, incoming, merged: false, conflict: false);
            }

            string? baseText = null;
            if (baseRevision < Revision)
            {
                foreach (var entry in _history)
                {
                    if (entry.Revision == baseRevision) baseText = entry.Text;
                }
            }

            if (baseText == null && isHost)
            {
                // The host is authoritative: an unknown base can't be merged, so its text wins
                return Accept(peerId, isHost, incoming, merged: false, conflict: false);
            }

            if (baseText == null)
            {
                var error = new CoEditError(CoEditErrorCodes.Stale, "The document changed. Your copy was refreshed.", Revision);
                var messages = isHost
                    ? Array.Empty<CoEditOutbound>()
                    : new[]
                    {
                        CoEditOutbound.To(peerId, error),
                        CoEditOutbound.To(peerId, new CoEditDocBroadcast(Revision, Text, LastAuthorId, false, false))
                    };
                return new CoEditDocSyncResult(false, false, Revision, Text, false, false, error, messages);
            }

            var merge = CoEditMergeService.ThreeWayMerge(baseText, Text, incoming);
            if (!IsShareable(merge.Text))
            {
                return Refused(new CoEditError(CoEditErrorCodes.TooLarge, "The merged document is too large to share (900 KB maximum).", Revision), isHost ? null : peerId);
            }
            return Accept(peerId, isHost, merge.Text, merged: true, conflict: merge.Conflict);
        }

        /// <summary>The host's own edit; the host is always current (<c>baseRevision = Revision</c>).</summary>
        public CoEditDocSyncResult HostEdit(string? text) => ApplyDocSync(HostPeerId, Revision, text);

        /// <summary>
        /// The host's edit based on the revision its editor last showed. Use this when remote patches
        /// may still be queued for the host editor: an older base is merged instead of overwriting them.
        /// </summary>
        public CoEditDocSyncResult HostEdit(string? text, long baseRevision) => ApplyDocSync(HostPeerId, baseRevision, text);

        /// <summary>Sets the session read-only flag; every guest gets <c>session_state</c>. No-op when unchanged.</summary>
        public IReadOnlyList<CoEditOutbound> SetReadOnly(bool readOnly)
        {
            if (ReadOnly == readOnly) return Array.Empty<CoEditOutbound>();
            ReadOnly = readOnly;
            return _peers.Select(p => CoEditOutbound.To(p.PeerId, new CoEditSessionState(ReadOnly, p.Role))).ToList();
        }

        /// <summary>
        /// Changes a guest's role (<see cref="CoEditRole.Editor"/> or <see cref="CoEditRole.ReadOnlyViewer"/>):
        /// the guest gets <c>session_state</c>, the others a <c>peer_joined</c> update. Empty for unknown peers or no change.
        /// </summary>
        public IReadOnlyList<CoEditOutbound> SetRole(string peerId, CoEditRole role)
        {
            var peer = _peers.FirstOrDefault(p => p.PeerId == peerId);
            if (peer == null || role == CoEditRole.Host || peer.Role == role) return Array.Empty<CoEditOutbound>();
            peer.Role = role;
            return new[]
            {
                CoEditOutbound.To(peerId, new CoEditSessionState(ReadOnly, role)),
                CoEditOutbound.AllExcept(peerId, CoEditPeerEvent.JoinedFrom(peer.ToPeer()))
            };
        }

        /// <summary>Removes a guest (host action): <c>error removed</c> to it, <c>peer_left removed</c> to the rest.</summary>
        public IReadOnlyList<CoEditOutbound> Remove(string peerId)
        {
            var peer = _peers.FirstOrDefault(p => p.PeerId == peerId);
            if (peer == null) return Array.Empty<CoEditOutbound>();
            _peers.Remove(peer);
            return new[]
            {
                CoEditOutbound.To(peerId, new CoEditError(CoEditErrorCodes.Removed, "The host removed you from the session.")),
                CoEditOutbound.AllExcept(peerId, CoEditPeerEvent.LeftFrom(peerId, CoEditLeaveReasons.Removed))
            };
        }

        /// <summary>A guest left (closed, timed out or failed): <c>peer_left</c> to the rest. Empty for unknown peers.</summary>
        public IReadOnlyList<CoEditOutbound> Leave(string peerId, string reason = CoEditLeaveReasons.Left)
        {
            var peer = _peers.FirstOrDefault(p => p.PeerId == peerId);
            if (peer == null) return Array.Empty<CoEditOutbound>();
            _peers.Remove(peer);
            var known = CoEditLeaveReasons.All.Contains(reason) ? reason : CoEditLeaveReasons.Error;
            return new[] { CoEditOutbound.AllExcept(peerId, CoEditPeerEvent.LeftFrom(peerId, known)) };
        }

        /// <summary>A guest's cursor moved: stored, then sent to the other guests with its id, name and colour.</summary>
        public IReadOnlyList<CoEditOutbound> Cursor(string peerId, CoEditCursor cursor)
        {
            var peer = _peers.FirstOrDefault(p => p.PeerId == peerId);
            if (peer == null || cursor == null) return Array.Empty<CoEditOutbound>();
            peer.Line = cursor.Line;
            peer.Column = cursor.Column;
            peer.NodeId = cursor.NodeId;
            var outgoing = cursor with { PeerId = peer.PeerId, Name = peer.Name, Color = peer.Color };
            return new[] { CoEditOutbound.AllExcept(peerId, outgoing) };
        }

        /// <summary>The host's cursor moved: sent to every guest.</summary>
        public IReadOnlyList<CoEditOutbound> HostCursor(int line, int column, int? selectionLength = null, string? nodeId = null)
        {
            if (line < 1 || column < 1 || _peers.Count == 0) return Array.Empty<CoEditOutbound>();
            var cursor = new CoEditCursor(line, column, selectionLength is >= 0 ? selectionLength : null,
                nodeId is { Length: > 0 and <= CoEditLimits.MaxNodeIdLength } ? nodeId : null)
            {
                PeerId = HostPeerId,
                Name = HostName,
                Color = HostColor
            };
            return new[] { CoEditOutbound.Everyone(cursor) };
        }

        /// <summary>Messages announcing shutdown to every guest (<c>error shutting_down</c>).</summary>
        public IReadOnlyList<CoEditOutbound> Shutdown() =>
            _peers.Count == 0
                ? Array.Empty<CoEditOutbound>()
                : new[] { CoEditOutbound.Everyone(new CoEditError(CoEditErrorCodes.ShuttingDown, "The host ended the session.")) };

        // ---------- helpers ----------

        private CoEditDocSyncResult Accept(string peerId, bool isHost, string newText, bool merged, bool conflict)
        {
            if (string.Equals(newText, Text, StringComparison.Ordinal) && !conflict)
            {
                // Nothing changed: tell a guest author the current revision so it stays in step
                var ack = isHost
                    ? Array.Empty<CoEditOutbound>()
                    : new[] { CoEditOutbound.To(peerId, new CoEditDocBroadcast(Revision, Text, LastAuthorId, merged, false)) };
                return new CoEditDocSyncResult(true, false, Revision, Text, merged, false, null, ack);
            }

            Revision++;
            Text = newText;
            LastAuthorId = peerId;
            AddHistory(Revision, Text);
            var broadcast = new CoEditDocBroadcast(Revision, Text, peerId, merged, conflict);
            var messages = _peers.Count == 0 ? Array.Empty<CoEditOutbound>() : new[] { CoEditOutbound.Everyone(broadcast) };
            return new CoEditDocSyncResult(true, true, Revision, Text, merged, conflict, null, messages);
        }

        private CoEditDocSyncResult Refused(CoEditError error, string? peerId)
        {
            var messages = peerId == null ? Array.Empty<CoEditOutbound>() : new[] { CoEditOutbound.To(peerId, error) };
            return new CoEditDocSyncResult(false, false, Revision, Text, false, false, error, messages);
        }

        private static CoEditJoinResult JoinFailure(string code, string message) =>
            new(false, null, null, new CoEditError(code, message), Array.Empty<CoEditOutbound>());

        private CoEditJoinResult RecordFailure(string address, DateTimeOffset now, string code, string message)
        {
            if (!_failures.TryGetValue(address, out var record))
            {
                record = new FailureRecord();
                _failures[address] = record;
            }
            record.Failures.RemoveAll(t => now - t >= CoEditLimits.FailedJoinWindow || t > now);
            record.Failures.Add(now);
            if (record.Failures.Count >= CoEditLimits.FailedJoinLimit)
            {
                record.LockedUntil = now + CoEditLimits.LockoutDuration;
                record.Failures.Clear();
                return JoinFailure(CoEditErrorCodes.LockedOut, "Too many failed attempts. Try again in a minute.");
            }
            return JoinFailure(code, message);
        }

        private string? ChooseName(string baseName)
        {
            bool Taken(string candidate) =>
                string.Equals(candidate, HostName, StringComparison.OrdinalIgnoreCase)
                || _peers.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase));

            if (!Taken(baseName)) return baseName;
            for (var n = 2; n <= CoEditLimits.MaxNameVariants; n++)
            {
                var suffix = $" ({n})";
                var stem = baseName.Length + suffix.Length > CoEditLimits.MaxNameLength
                    ? baseName.Substring(0, CoEditLimits.MaxNameLength - suffix.Length).TrimEnd()
                    : baseName;
                var candidate = stem + suffix;
                if (!Taken(candidate)) return candidate;
            }
            return null;
        }

        private int ChooseColor()
        {
            // Lowest slot not in use (the host holds slot 1); with more peers than slots, cycle by join order
            for (var slot = 2; slot <= CoEditPeerColors.Count; slot++)
            {
                if (!_peers.Any(p => p.Color == slot)) return slot;
            }
            return CoEditPeerColors.ForIndex(_joinCount + 1);
        }

        private void AddHistory(long revision, string text)
        {
            long bytes = Encoding.UTF8.GetByteCount(text);
            _history.AddLast((revision, text, bytes));
            _historyBytes += bytes;
            // Keep at least the current entry
            while (_history.Count > 1 && (_history.Count > CoEditLimits.HistoryEntries || _historyBytes > CoEditLimits.HistoryMaxBytes))
            {
                _historyBytes -= _history.First!.Value.Bytes;
                _history.RemoveFirst();
            }
        }
    }
}
