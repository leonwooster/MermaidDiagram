using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Which side sent a message; decides how <c>doc_sync</c> and <c>cursor_update</c> are read.</summary>
    public enum CoEditDirection { Any, ClientToServer, ServerToClient }

    /// <summary>
    /// The <c>mdd-coedit.v1</c> JSON protocol (§3.5.2): camelCase objects with <c>t</c> (type) and
    /// <c>v</c> (= 1). <see cref="TryParse(string?, out CoEditMessage?, out string?)"/> validates every
    /// field (types, ranges, caps, depth ≤ 8, control characters stripped from names) and
    /// <see cref="Serialize"/> writes the canonical form. Pure; never throws.
    /// </summary>
    public static class CoEditProtocol
    {
        private static readonly JsonDocumentOptions DocumentOptions = new()
        {
            MaxDepth = CoEditLimits.MaxJsonDepth,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false
        };

        private static readonly JsonWriterOptions WriterOptions = new()
        {
            // Output only travels to our own clients over the socket, never into HTML
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Indented = false
        };

        /// <summary>
        /// Parses any message type. <c>doc_sync</c> with <c>baseRevision</c> is the client form
        /// (<see cref="CoEditDocSync"/>), with <c>revision</c> the server form (<see cref="CoEditDocBroadcast"/>).
        /// On failure <paramref name="errorCode"/> is <c>protocol</c> (or <c>too_large</c> for an oversized document).
        /// </summary>
        public static bool TryParse(string? json, out CoEditMessage? message, out string? errorCode) =>
            TryParse(json, CoEditDirection.Any, out message, out errorCode);

        /// <summary>Parses a message and additionally requires it to be valid for <paramref name="direction"/>.</summary>
        public static bool TryParse(string? json, CoEditDirection direction, out CoEditMessage? message, out string? errorCode)
        {
            message = null;
            errorCode = CoEditErrorCodes.Protocol;
            if (string.IsNullOrWhiteSpace(json)) return false;
            // A UTF-16 char is at least one UTF-8 byte: longer strings can't be within the cap
            if (json.Length > CoEditLimits.MaxMessageBytes)
            {
                errorCode = CoEditErrorCodes.TooLarge;
                return false;
            }

            try
            {
                using var document = JsonDocument.Parse(json, DocumentOptions);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!TryGetString(root, "t", out var type)) return false;
                if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number
                    || !version.TryGetInt32(out var v) || v != CoEditLimits.ProtocolVersion)
                {
                    return false;
                }

                var parsed = type switch
                {
                    CoEditMessageTypes.Join when direction != CoEditDirection.ServerToClient => ParseJoin(root),
                    CoEditMessageTypes.Welcome when direction != CoEditDirection.ClientToServer => ParseWelcome(root),
                    CoEditMessageTypes.DocSync => ParseDocSync(root, direction, ref errorCode),
                    CoEditMessageTypes.CursorUpdate => ParseCursor(root, direction),
                    CoEditMessageTypes.PeerJoined when direction != CoEditDirection.ClientToServer => ParsePeerJoined(root),
                    CoEditMessageTypes.PeerLeft when direction != CoEditDirection.ClientToServer => ParsePeerLeft(root),
                    CoEditMessageTypes.SessionState when direction != CoEditDirection.ClientToServer => ParseSessionState(root),
                    CoEditMessageTypes.Error when direction != CoEditDirection.ClientToServer => ParseError(root),
                    _ => null
                };
                if (parsed == null) return false;
                message = parsed;
                errorCode = null;
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// <summary>Canonical JSON for <paramref name="message"/>; empty string for null or an unknown message type.</summary>
        public static string Serialize(CoEditMessage? message)
        {
            if (message == null) return string.Empty;
            try
            {
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream, WriterOptions))
                {
                    writer.WriteStartObject();
                    writer.WriteString("t", message.Type);
                    writer.WriteNumber("v", CoEditLimits.ProtocolVersion);
                    if (!WriteBody(writer, message)) return string.Empty;
                    writer.WriteEndObject();
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or EncoderFallbackException)
            {
                return string.Empty;
            }
        }

        /// <summary>Wire name of a role (<c>editor</c>, <c>viewer</c>, <c>host</c>).</summary>
        public static string RoleToWire(CoEditRole role) => role switch
        {
            CoEditRole.ReadOnlyViewer => "viewer",
            CoEditRole.Host => "host",
            _ => "editor"
        };

        /// <summary>Parses a wire role; <paramref name="allowHost"/> admits <c>host</c> (peer lists only).</summary>
        public static bool TryParseRole(string? text, bool allowHost, out CoEditRole role)
        {
            switch (text)
            {
                case "editor":
                    role = CoEditRole.Editor;
                    return true;
                case "viewer":
                    role = CoEditRole.ReadOnlyViewer;
                    return true;
                case "host" when allowHost:
                    role = CoEditRole.Host;
                    return true;
                default:
                    role = CoEditRole.Editor;
                    return false;
            }
        }

        /// <summary>True for <c>host</c> or <c>p1</c> … <c>p999999</c>.</summary>
        public static bool IsValidPeerId(string? peerId)
        {
            if (peerId == "host") return true;
            if (peerId == null || peerId.Length < 2 || peerId.Length > 7 || peerId[0] != 'p' || peerId[1] == '0') return false;
            for (var i = 1; i < peerId.Length; i++)
            {
                if (!char.IsAsciiDigit(peerId[i])) return false;
            }
            return true;
        }

        /// <summary>
        /// Removes control and bidi-override characters and trims; returns null when the result is
        /// empty or longer than <paramref name="maxLength"/>.
        /// </summary>
        public static string? CleanName(string? value, int maxLength = CoEditLimits.MaxNameLength)
        {
            if (value == null) return null;
            var builder = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                if (char.IsControl(c) || IsBidiControl(c)) continue;
                builder.Append(c);
            }
            var cleaned = builder.ToString().Trim();
            return cleaned.Length == 0 || cleaned.Length > maxLength ? null : cleaned;
        }

        /// <summary>UTF-8 byte count of a document; true when it is within <see cref="CoEditLimits.MaxDocumentBytes"/>.</summary>
        public static bool IsDocumentWithinLimit(string? text) =>
            text == null || (text.Length <= CoEditLimits.MaxDocumentBytes && Encoding.UTF8.GetByteCount(text) <= CoEditLimits.MaxDocumentBytes);

        private static bool IsBidiControl(char c) =>
            c is '‎' or '‏' or '؜' || (c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩');

        // ---------- parsing ----------

        private static CoEditMessage? ParseJoin(JsonElement root)
        {
            if (!TryGetString(root, "room", out var roomText)) return null;
            var room = CoEditRoomCode.Normalize(roomText);
            if (!CoEditRoomCode.IsValid(room)) return null;

            if (!TryGetString(root, "name", out var rawName)) return null;
            var name = CleanName(rawName);
            if (name == null) return null;

            string? pin = null;
            if (root.TryGetProperty("pin", out var pinElement) && pinElement.ValueKind != JsonValueKind.Null)
            {
                if (pinElement.ValueKind != JsonValueKind.String) return null;
                pin = pinElement.GetString();
                if (!CoEditPinHasher.IsValidPin(pin)) return null;
            }

            if (!TryGetString(root, "role", out var roleText) || !TryParseRole(roleText, allowHost: false, out var role)) return null;

            var client = string.Empty;
            if (root.TryGetProperty("client", out var clientElement) && clientElement.ValueKind != JsonValueKind.Null)
            {
                if (clientElement.ValueKind != JsonValueKind.String) return null;
                var cleaned = CleanName(clientElement.GetString(), CoEditLimits.MaxClientLength);
                if (cleaned == null && !string.IsNullOrWhiteSpace(clientElement.GetString())) return null;
                client = cleaned ?? string.Empty;
            }

            return new CoEditJoin(room, name, pin, role, client);
        }

        private static CoEditMessage? ParseWelcome(JsonElement root)
        {
            if (!TryGetString(root, "peerId", out var peerId) || !IsValidPeerId(peerId) || peerId == "host") return null;
            if (!TryGetString(root, "role", out var roleText) || !TryParseRole(roleText, allowHost: false, out var role)) return null;
            if (!TryGetColor(root, "color", out var color)) return null;
            if (!TryGetString(root, "room", out var room) || !CoEditRoomCode.IsValid(room)) return null;
            if (!TryGetBool(root, "readOnly", out var readOnly)) return null;

            if (!root.TryGetProperty("doc", out var doc) || doc.ValueKind != JsonValueKind.Object) return null;
            if (!TryGetLong(doc, "revision", out var revision) || revision < 1) return null;
            if (!TryGetString(doc, "text", out var text) || !IsDocumentWithinLimit(text)) return null;
            if (!TryGetString(doc, "fileName", out var rawFileName)) return null;
            var fileName = rawFileName.Length == 0 ? string.Empty : CleanName(rawFileName, CoEditLimits.MaxFileNameLength);
            if (fileName == null) return null;
            if (!TryGetBool(doc, "isMarkdown", out var isMarkdown)) return null;

            if (!root.TryGetProperty("peers", out var peersElement) || peersElement.ValueKind != JsonValueKind.Array) return null;
            if (peersElement.GetArrayLength() > CoEditLimits.MaxPeers + 1) return null;
            var peers = new List<CoEditPeer>();
            foreach (var item in peersElement.EnumerateArray())
            {
                var peer = ParsePeer(item);
                if (peer == null) return null;
                peers.Add(peer);
            }

            if (!root.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Object) return null;
            if (!TryGetInt(limits, "maxMessageBytes", out var maxMessageBytes) || maxMessageBytes < 1) return null;
            if (!TryGetInt(limits, "maxPeers", out var maxPeers) || maxPeers < 1) return null;

            return new CoEditWelcome(peerId, role, color, room, readOnly,
                new CoEditDocument(revision, text, fileName, isMarkdown), peers, maxMessageBytes, maxPeers);
        }

        private static CoEditPeer? ParsePeer(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) return null;
            if (!TryGetString(item, "peerId", out var peerId) || !IsValidPeerId(peerId)) return null;
            if (!TryGetString(item, "name", out var rawName)) return null;
            var name = CleanName(rawName);
            if (name == null) return null;
            if (!TryGetString(item, "role", out var roleText) || !TryParseRole(roleText, allowHost: true, out var role)) return null;
            if (!TryGetColor(item, "color", out var color)) return null;
            return new CoEditPeer(peerId, name, role, color);
        }

        private static CoEditMessage? ParseDocSync(JsonElement root, CoEditDirection direction, ref string? errorCode)
        {
            var isClientForm = root.TryGetProperty("baseRevision", out _);
            if (isClientForm && direction == CoEditDirection.ServerToClient) return null;
            if (!isClientForm && direction == CoEditDirection.ClientToServer) return null;

            if (!TryGetString(root, "text", out var text)) return null;
            if (!IsDocumentWithinLimit(text))
            {
                errorCode = CoEditErrorCodes.TooLarge;
                return null;
            }

            if (isClientForm)
            {
                if (!TryGetLong(root, "baseRevision", out var baseRevision) || baseRevision < 0) return null;
                return new CoEditDocSync(baseRevision, text);
            }

            if (!TryGetLong(root, "revision", out var revision) || revision < 1) return null;
            if (!TryGetString(root, "authorId", out var authorId) || !IsValidPeerId(authorId)) return null;
            if (!TryGetBool(root, "merged", out var merged)) return null;
            if (!TryGetBool(root, "conflict", out var conflict)) return null;
            return new CoEditDocBroadcast(revision, text, authorId, merged, conflict);
        }

        private static CoEditMessage? ParseCursor(JsonElement root, CoEditDirection direction)
        {
            if (!TryGetInt(root, "line", out var line) || line < 1) return null;
            if (!TryGetInt(root, "column", out var column) || column < 1) return null;

            int? selectionLength = null;
            if (root.TryGetProperty("selectionLength", out var selection) && selection.ValueKind != JsonValueKind.Null)
            {
                if (selection.ValueKind != JsonValueKind.Number || !selection.TryGetInt32(out var value) || value < 0) return null;
                selectionLength = value;
            }

            string? nodeId = null;
            if (root.TryGetProperty("nodeId", out var node) && node.ValueKind != JsonValueKind.Null)
            {
                if (node.ValueKind != JsonValueKind.String) return null;
                nodeId = node.GetString();
                if (string.IsNullOrEmpty(nodeId) || nodeId.Length > CoEditLimits.MaxNodeIdLength) return null;
                foreach (var c in nodeId)
                {
                    if (char.IsControl(c) || IsBidiControl(c)) return null;
                }
            }

            var cursor = new CoEditCursor(line, column, selectionLength, nodeId);
            var hasPeer = root.TryGetProperty("peerId", out _);
            if (direction == CoEditDirection.ClientToServer || (direction == CoEditDirection.Any && !hasPeer))
            {
                // A client can't claim to be another peer: any identity fields are ignored
                return cursor;
            }

            if (!TryGetString(root, "peerId", out var peerId) || !IsValidPeerId(peerId)) return null;
            if (!TryGetString(root, "name", out var rawName)) return null;
            var name = CleanName(rawName);
            if (name == null) return null;
            if (!TryGetColor(root, "color", out var color)) return null;
            return cursor with { PeerId = peerId, Name = name, Color = color };
        }

        private static CoEditMessage? ParsePeerJoined(JsonElement root)
        {
            var peer = ParsePeer(root);
            return peer == null ? null : CoEditPeerEvent.JoinedFrom(peer);
        }

        private static CoEditMessage? ParsePeerLeft(JsonElement root)
        {
            if (!TryGetString(root, "peerId", out var peerId) || !IsValidPeerId(peerId)) return null;
            if (!TryGetString(root, "reason", out var reason)) return null;
            foreach (var known in CoEditLeaveReasons.All)
            {
                if (known == reason) return CoEditPeerEvent.LeftFrom(peerId, known);
            }
            return null;
        }

        private static CoEditMessage? ParseSessionState(JsonElement root)
        {
            if (!TryGetBool(root, "readOnly", out var readOnly)) return null;
            if (!TryGetString(root, "yourRole", out var roleText) || !TryParseRole(roleText, allowHost: false, out var role)) return null;
            return new CoEditSessionState(readOnly, role);
        }

        private static CoEditMessage? ParseError(JsonElement root)
        {
            if (!TryGetString(root, "code", out var code)) return null;
            string? knownCode = null;
            foreach (var known in CoEditErrorCodes.All)
            {
                if (known == code) knownCode = known;
            }
            if (knownCode == null) return null;

            var message = string.Empty;
            if (root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind != JsonValueKind.Null)
            {
                if (messageElement.ValueKind != JsonValueKind.String) return null;
                var raw = messageElement.GetString() ?? string.Empty;
                message = raw.Length == 0 ? string.Empty : CleanName(raw, CoEditLimits.MaxErrorMessageLength) ?? string.Empty;
                if (message.Length == 0 && raw.Trim().Length > 0) return null;
            }

            long? revision = null;
            if (root.TryGetProperty("revision", out var revisionElement) && revisionElement.ValueKind != JsonValueKind.Null)
            {
                if (revisionElement.ValueKind != JsonValueKind.Number || !revisionElement.TryGetInt64(out var value) || value < 0) return null;
                revision = value;
            }
            return new CoEditError(knownCode, message, revision);
        }

        private static bool TryGetString(JsonElement obj, string name, out string value)
        {
            value = string.Empty;
            if (!obj.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String) return false;
            value = element.GetString() ?? string.Empty;
            return true;
        }

        private static bool TryGetBool(JsonElement obj, string name, out bool value)
        {
            value = false;
            if (!obj.TryGetProperty(name, out var element)) return false;
            if (element.ValueKind == JsonValueKind.True) value = true;
            else if (element.ValueKind != JsonValueKind.False) return false;
            return true;
        }

        private static bool TryGetInt(JsonElement obj, string name, out int value)
        {
            value = 0;
            return obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
        }

        private static bool TryGetLong(JsonElement obj, string name, out long value)
        {
            value = 0;
            return obj.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value);
        }

        private static bool TryGetColor(JsonElement obj, string name, out int color) =>
            TryGetInt(obj, name, out color) && color >= 1 && color <= CoEditPeerColors.Count;

        // ---------- serialization ----------

        private static bool WriteBody(Utf8JsonWriter writer, CoEditMessage message)
        {
            switch (message)
            {
                case CoEditJoin join:
                    writer.WriteString("room", join.Room);
                    writer.WriteString("name", join.Name);
                    if (!string.IsNullOrEmpty(join.Pin)) writer.WriteString("pin", join.Pin);
                    writer.WriteString("role", RoleToWire(join.Role == CoEditRole.Host ? CoEditRole.Editor : join.Role));
                    writer.WriteString("client", join.Client ?? string.Empty);
                    return true;
                case CoEditWelcome welcome:
                    writer.WriteString("peerId", welcome.PeerId);
                    writer.WriteString("role", RoleToWire(welcome.Role));
                    writer.WriteNumber("color", welcome.Color);
                    writer.WriteString("room", welcome.Room);
                    writer.WriteBoolean("readOnly", welcome.ReadOnly);
                    writer.WriteStartObject("doc");
                    writer.WriteNumber("revision", welcome.Doc.Revision);
                    writer.WriteString("text", welcome.Doc.Text ?? string.Empty);
                    writer.WriteString("fileName", welcome.Doc.FileName ?? string.Empty);
                    writer.WriteBoolean("isMarkdown", welcome.Doc.IsMarkdown);
                    writer.WriteEndObject();
                    writer.WriteStartArray("peers");
                    foreach (var peer in welcome.Peers ?? Array.Empty<CoEditPeer>())
                    {
                        writer.WriteStartObject();
                        WritePeer(writer, peer);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteStartObject("limits");
                    writer.WriteNumber("maxMessageBytes", welcome.MaxMessageBytes);
                    writer.WriteNumber("maxPeers", welcome.MaxPeers);
                    writer.WriteEndObject();
                    return true;
                case CoEditDocSync sync:
                    writer.WriteNumber("baseRevision", sync.BaseRevision);
                    writer.WriteString("text", sync.Text ?? string.Empty);
                    return true;
                case CoEditDocBroadcast broadcast:
                    writer.WriteNumber("revision", broadcast.Revision);
                    writer.WriteString("text", broadcast.Text ?? string.Empty);
                    writer.WriteString("authorId", broadcast.AuthorId);
                    writer.WriteBoolean("merged", broadcast.Merged);
                    writer.WriteBoolean("conflict", broadcast.Conflict);
                    return true;
                case CoEditCursor cursor:
                    writer.WriteNumber("line", cursor.Line);
                    writer.WriteNumber("column", cursor.Column);
                    if (cursor.SelectionLength.HasValue) writer.WriteNumber("selectionLength", cursor.SelectionLength.Value);
                    if (!string.IsNullOrEmpty(cursor.NodeId)) writer.WriteString("nodeId", cursor.NodeId);
                    if (cursor.PeerId != null)
                    {
                        writer.WriteString("peerId", cursor.PeerId);
                        writer.WriteString("name", cursor.Name ?? string.Empty);
                        writer.WriteNumber("color", cursor.Color ?? 1);
                    }
                    return true;
                case CoEditPeerEvent peerEvent when peerEvent.Kind == CoEditPeerEventKind.Joined:
                    WritePeer(writer, new CoEditPeer(peerEvent.PeerId, peerEvent.Name ?? string.Empty, peerEvent.Role, peerEvent.Color));
                    return true;
                case CoEditPeerEvent peerEvent:
                    writer.WriteString("peerId", peerEvent.PeerId);
                    writer.WriteString("reason", peerEvent.Reason ?? CoEditLeaveReasons.Left);
                    return true;
                case CoEditSessionState state:
                    writer.WriteBoolean("readOnly", state.ReadOnly);
                    writer.WriteString("yourRole", RoleToWire(state.YourRole == CoEditRole.Host ? CoEditRole.Editor : state.YourRole));
                    return true;
                case CoEditError error:
                    writer.WriteString("code", error.Code);
                    writer.WriteString("message", error.Message ?? string.Empty);
                    if (error.Revision.HasValue) writer.WriteNumber("revision", error.Revision.Value);
                    return true;
                default:
                    return false;
            }
        }

        private static void WritePeer(Utf8JsonWriter writer, CoEditPeer peer)
        {
            writer.WriteString("peerId", peer.PeerId);
            writer.WriteString("name", peer.Name);
            writer.WriteString("role", RoleToWire(peer.Role));
            writer.WriteNumber("color", peer.Color);
        }
    }
}
