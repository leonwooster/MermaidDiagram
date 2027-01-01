using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>A parsed HTTP request head (request line + headers; header names are case-insensitive, repeats joined with ", ").</summary>
    internal sealed record WebSocketHandshakeRequest(string Method, string Path, string Version, IReadOnlyDictionary<string, string> Headers)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>Handshake decision: <see cref="StatusCode"/> 101 (with <see cref="AcceptKey"/>), 400, 403, 404 or 503.</summary>
    internal sealed record WebSocketHandshakeResult(int StatusCode, string Reason, string? AcceptKey)
    {
        public bool Success => StatusCode == 101;
    }

    /// <summary>How reading the request head ended.</summary>
    internal enum HandshakeReadStatus { Ok, TooLarge, Timeout, Closed }

    /// <summary>
    /// Minimal RFC 6455 server handshake for the co-edit host (C11: a plain <c>TcpListener</c>, which needs no URL ACL to bind a LAN address).
    /// Requires <c>GET /coedit/{ROOM} HTTP/1.1</c>, <c>Upgrade: websocket</c>, <c>Connection: Upgrade</c>,
    /// <c>Sec-WebSocket-Version: 13</c>, a 16-byte base64 <c>Sec-WebSocket-Key</c>, the
    /// <c>mdd-coedit.v1</c> subprotocol and <b>no <c>Origin</c> header</b> (C12: browsers always send one,
    /// so cross-site pages are refused with 403). Missing/invalid headers → 400, wrong path/room → 404,
    /// full → 503. Pure parse/validate functions plus stream helpers (head ≤ 8 KB within 5 s).
    /// </summary>
    internal static class WebSocketHandshake
    {
        /// <summary>RFC 6455 §1.3 GUID appended to the client key.</summary>
        public const string AcceptGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        /// <summary>The only subprotocol accepted.</summary>
        public const string SubProtocol = "mdd-coedit.v1";

        /// <summary>Request path prefix; the room code follows.</summary>
        public const string PathPrefix = "/coedit/";

        /// <summary><c>base64(SHA1(key + GUID))</c>.</summary>
        public static string ComputeAcceptKey(string key)
        {
            var hash = SHA1.HashData(Encoding.ASCII.GetBytes((key ?? string.Empty).Trim() + AcceptGuid));
            return Convert.ToBase64String(hash);
        }

        /// <summary>Parses a request head (up to and excluding the blank line); null when malformed.</summary>
        public static WebSocketHandshakeRequest? ParseRequestHead(string? head)
        {
            if (string.IsNullOrEmpty(head)) return null;
            var lines = head.Replace("\r\n", "\n").Split('\n');
            var requestLine = lines[0].Split(' ');
            if (requestLine.Length != 3 || requestLine[0].Length == 0 || requestLine[1].Length == 0) return null;

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Length == 0) break;
                // Obsolete folded continuation lines are refused
                if (line[0] == ' ' || line[0] == '\t') return null;
                var colon = line.IndexOf(':');
                if (colon <= 0) return null;
                var name = line.Substring(0, colon).Trim();
                var value = line.Substring(colon + 1).Trim();
                if (name.Length == 0 || name.IndexOf(' ') >= 0) return null;
                headers[name] = headers.TryGetValue(name, out var existing) ? existing + ", " + value : value;
            }
            return new WebSocketHandshakeRequest(requestLine[0], requestLine[1], requestLine[2], headers);
        }

        /// <summary>
        /// Validates a request for room <paramref name="expectedRoom"/>. Order: malformed → 400;
        /// any <c>Origin</c> header → 403; method/version/upgrade headers/key/subprotocol → 400;
        /// path or room → 404; <paramref name="roomFull"/> → 503; otherwise 101.
        /// </summary>
        public static WebSocketHandshakeResult Validate(WebSocketHandshakeRequest? request, string expectedRoom, bool roomFull = false)
        {
            if (request == null) return Fail(400, "Malformed request");

            // C12: cross-site WebSocket hijacking guard — browsers always send Origin, ClientWebSocket never does
            if (request.Headers.ContainsKey("Origin")) return Fail(403, "Origin not allowed");

            if (!string.Equals(request.Method, "GET", StringComparison.Ordinal)) return Fail(400, "GET required");
            if (!string.Equals(request.Version, "HTTP/1.1", StringComparison.Ordinal)) return Fail(400, "HTTP/1.1 required");
            if (!HasToken(request.Header("Upgrade"), "websocket")) return Fail(400, "Upgrade: websocket required");
            if (!HasToken(request.Header("Connection"), "Upgrade")) return Fail(400, "Connection: Upgrade required");
            if (!string.Equals(request.Header("Sec-WebSocket-Version")?.Trim(), "13", StringComparison.Ordinal)) return Fail(400, "Sec-WebSocket-Version 13 required");

            var key = request.Header("Sec-WebSocket-Key");
            if (!IsValidKey(key)) return Fail(400, "Invalid Sec-WebSocket-Key");
            if (!HasToken(request.Header("Sec-WebSocket-Protocol"), SubProtocol, caseSensitive: true)) return Fail(400, "Subprotocol mdd-coedit.v1 required");

            var path = request.Path;
            if (!path.StartsWith(PathPrefix, StringComparison.Ordinal)) return Fail(404, "Not found");
            var room = path.Substring(PathPrefix.Length);
            if (room.Length != CoEditRoomCode.Length || !CoEditRoomCode.IsValid(room)
                || !string.Equals(room, CoEditRoomCode.Normalize(expectedRoom), StringComparison.Ordinal))
            {
                return Fail(404, "Not found");
            }

            if (roomFull) return Fail(503, "Room full");
            return new WebSocketHandshakeResult(101, "Switching Protocols", ComputeAcceptKey(key!));
        }

        /// <summary>The <c>101 Switching Protocols</c> response for <paramref name="acceptKey"/>.</summary>
        public static string BuildSwitchingProtocolsResponse(string acceptKey) =>
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: " + acceptKey + "\r\n" +
            "Sec-WebSocket-Protocol: " + SubProtocol + "\r\n\r\n";

        /// <summary>A short error response (<c>Connection: close</c>, plain-text body).</summary>
        public static string BuildErrorResponse(int statusCode)
        {
            var reason = statusCode switch
            {
                400 => "Bad Request",
                403 => "Forbidden",
                404 => "Not Found",
                503 => "Service Unavailable",
                _ => "Error"
            };
            var body = reason + "\n";
            return $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
        }

        /// <summary>
        /// Reads the request head byte by byte (so no WebSocket bytes are consumed) until the blank
        /// line, at most <paramref name="maxBytes"/> bytes within <paramref name="timeout"/>.
        /// </summary>
        public static async Task<(HandshakeReadStatus Status, string? Head)> ReadRequestHeadAsync(
            Stream stream, int maxBytes, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            var buffer = new byte[maxBytes];
            var count = 0;
            try
            {
                while (true)
                {
                    if (count >= maxBytes) return (HandshakeReadStatus.TooLarge, null);
                    var read = await stream.ReadAsync(buffer.AsMemory(count, 1), cts.Token).ConfigureAwait(false);
                    if (read == 0) return (HandshakeReadStatus.Closed, null);
                    count++;
                    if (count >= 4 && buffer[count - 4] == '\r' && buffer[count - 3] == '\n' && buffer[count - 2] == '\r' && buffer[count - 1] == '\n')
                    {
                        return (HandshakeReadStatus.Ok, Encoding.ASCII.GetString(buffer, 0, count - 4));
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (HandshakeReadStatus.Timeout, null);
            }
            catch (IOException)
            {
                return (HandshakeReadStatus.Closed, null);
            }
        }

        /// <summary>Writes an ASCII response and flushes.</summary>
        public static async Task WriteResponseAsync(Stream stream, string response, CancellationToken cancellationToken)
        {
            var bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private static bool IsValidKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            var trimmed = key.Trim();
            if (trimmed.Length != 24) return false;
            var bytes = new byte[18];
            return Convert.TryFromBase64String(trimmed, bytes, out var written) && written == 16;
        }

        private static bool HasToken(string? header, string token, bool caseSensitive = false)
        {
            if (string.IsNullOrEmpty(header)) return false;
            var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            foreach (var part in header.Split(','))
            {
                if (string.Equals(part.Trim(), token, comparison)) return true;
            }
            return false;
        }

        private static WebSocketHandshakeResult Fail(int status, string reason) => new(status, reason, null);
    }
}
