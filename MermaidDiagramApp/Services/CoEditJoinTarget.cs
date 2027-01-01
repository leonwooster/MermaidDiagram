using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models
{
    public sealed partial record CoEditJoinTarget
    {
        /// <summary>The WebSocket URL, e.g. <c>ws://192.168.1.20:47810/coedit/K7MQ2P</c>.</summary>
        public string ToUrl() => $"ws://{Host}:{Port.ToString(CultureInfo.InvariantCulture)}/coedit/{Room}";

        /// <summary>
        /// Parses what a guest types: <c>ws://192.168.1.20:47810/coedit/ABC123</c>,
        /// <c>192.168.1.20:47810/ABC123</c>, <c>192.168.1.20:47810</c> or a bare host, plus an optional
        /// separate room <paramref name="code"/> (dashes/spaces/case ignored). A non-empty
        /// <paramref name="code"/> wins over a room in the address. The port defaults to
        /// <see cref="CoEditLimits.DefaultPort"/>. IPv6, <c>wss://</c>, other schemes, credentials,
        /// queries and fragments are refused. Never throws.
        /// </summary>
        public static bool TryParse(string? address, string? code, out CoEditJoinTarget? target, out string? error)
        {
            target = null;
            error = null;
            var text = (address ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                error = "Enter the host address.";
                return false;
            }
            if (text.Length > 200)
            {
                error = "The address is too long.";
                return false;
            }

            var schemeIndex = text.IndexOf("://", StringComparison.Ordinal);
            if (schemeIndex >= 0)
            {
                var scheme = text.Substring(0, schemeIndex);
                if (!scheme.Equals("ws", StringComparison.OrdinalIgnoreCase))
                {
                    error = scheme.Equals("wss", StringComparison.OrdinalIgnoreCase)
                        ? "Secure WebSockets (wss://) are not supported; use ws://."
                        : "Use a ws:// address or host:port.";
                    return false;
                }
                text = text.Substring(schemeIndex + 3);
            }

            if (text.IndexOfAny(new[] { '?', '#', '@', '[', ']', '\\', ' ' }) >= 0)
            {
                error = "The address contains characters that are not allowed.";
                return false;
            }

            string authority;
            string path;
            var slash = text.IndexOf('/');
            if (slash >= 0)
            {
                authority = text.Substring(0, slash);
                path = text.Substring(slash + 1).TrimEnd('/');
            }
            else
            {
                authority = text;
                path = string.Empty;
            }

            string host;
            var port = CoEditLimits.DefaultPort;
            var colon = authority.IndexOf(':');
            if (colon >= 0)
            {
                if (authority.IndexOf(':', colon + 1) >= 0)
                {
                    error = "IPv6 addresses are not supported.";
                    return false;
                }
                host = authority.Substring(0, colon);
                var portText = authority.Substring(colon + 1);
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                {
                    error = "The port must be a number from 1 to 65535.";
                    return false;
                }
            }
            else
            {
                host = authority;
            }

            host = host.TrimEnd('.').ToLowerInvariant();
            if (!IsValidHost(host))
            {
                error = "The host is not a valid IPv4 address or computer name.";
                return false;
            }

            var room = string.Empty;
            if (path.Length > 0)
            {
                var segments = path.Split('/');
                if (segments.Length == 2 && segments[0].Equals("coedit", StringComparison.OrdinalIgnoreCase))
                {
                    room = segments[1];
                }
                else if (segments.Length == 1)
                {
                    room = segments[0];
                }
                else
                {
                    error = "The address path must be /coedit/ROOM.";
                    return false;
                }
            }

            var explicitCode = CoEditRoomCode.Normalize(code);
            var chosen = explicitCode.Length > 0 ? explicitCode : CoEditRoomCode.Normalize(room);
            if (chosen.Length == 0)
            {
                error = "Enter the 6-character room code.";
                return false;
            }
            if (!CoEditRoomCode.IsValid(chosen))
            {
                error = "The room code must be 6 letters or digits (no I, O, 0 or 1).";
                return false;
            }

            target = new CoEditJoinTarget(host, port, chosen);
            return true;
        }

        private static bool IsValidHost(string host)
        {
            if (host.Length == 0 || host.Length > 253) return false;
            var allDigitsAndDots = true;
            foreach (var c in host)
            {
                if (!(char.IsAsciiDigit(c) || c == '.')) allDigitsAndDots = false;
            }
            if (allDigitsAndDots)
            {
                // Dotted-quad only: 2130706433 or 10.1 style shorthand are refused
                var parts = host.Split('.');
                return parts.Length == 4
                    && IPAddress.TryParse(host, out var ip)
                    && ip.AddressFamily == AddressFamily.InterNetwork
                    && Array.TrueForAll(parts, p => p.Length is >= 1 and <= 3);
            }
            foreach (var label in host.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63) return false;
                if (label[0] == '-' || label[^1] == '-') return false;
                foreach (var c in label)
                {
                    if (!(char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
                }
            }
            return true;
        }
    }
}
