using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>Parsed <c>%% mdd-wiki</c> header. <see cref="UnknownKeys"/> keeps forward-compatible extras.</summary>
    public sealed record WikiHeaderInfo(int Version, string DiagramId, int DiagramIndex, string Sha256, string AppVersion,
        DateTimeOffset Timestamp, string? FileRelativePath)
    {
        public IReadOnlyDictionary<string, string> UnknownKeys { get; init; } = new Dictionary<string, string>();
    }

    public enum WikiHeaderParseStatus { Ok, NotAHeader, Malformed, Unsupported }

    /// <summary>
    /// v2.1 wiki round-trip header (§5.3): one Mermaid comment line, the first line of the code body,
    /// <c>%% mdd-wiki v=1 id=… idx=… sha256=… app=… ts=…Z file=…</c>. Tokens are space-separated in a
    /// fixed order; values are percent-encoded (RFC 3986 unreserved characters kept). <c>sha256</c> is the
    /// <see cref="PublishContentHasher"/> hash of the source without the header.
    /// </summary>
    public static class WikiRoundTripHeader
    {
        public const string Prefix = "%% mdd-wiki ";
        public const int CurrentVersion = 1;
        public const int MaxHeaderLength = 4096;

        private static readonly string[] KeyOrder = { "v", "id", "idx", "sha256", "app", "ts", "file" };
        private static readonly Regex DiagramIdPattern = new(@"^[A-Za-z][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly Regex Sha256Pattern = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly Regex IdDirective = new(@"^\s*%%\s*@id\s+(?<id>\S+)\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly Regex FrontMatterId = new(@"^\s*id\s*:\s*[""']?(?<id>[^""'\s]+)[""']?\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        /// <summary><c>^[A-Za-z][A-Za-z0-9._-]{0,63}$</c> (same rule as <c>%% @id</c>).</summary>
        public static bool IsValidDiagramId(string? id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            try { return DiagramIdPattern.IsMatch(id); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        /// <summary>
        /// The diagram id: <c>%% @id</c> or front matter <c>id:</c> when valid, else <c>d-</c> + the first 12 hex
        /// of SHA-256(<c>path#idx</c>) with <c>/</c> separators (stable across machines for the same repo layout).
        /// </summary>
        public static string ComputeDiagramId(string? source, string? relativePath, int diagramIndex)
        {
            var explicitId = FindExplicitId(source);
            if (explicitId != null) return explicitId;
            var key = (relativePath ?? string.Empty).Replace('\\', '/') + "#" + diagramIndex.ToString(CultureInfo.InvariantCulture);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
            return "d-" + hash.Substring(0, 12);
        }

        /// <summary>The <c>%% @id</c> (or front matter <c>id:</c>) of <paramref name="source"/>, when valid.</summary>
        public static string? FindExplicitId(string? source)
        {
            if (string.IsNullOrEmpty(source)) return null;
            var lines = source.Replace("\r\n", "\n").Split('\n');
            var inFrontMatter = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (i == 0 && line.Trim() == "---") { inFrontMatter = true; continue; }
                if (inFrontMatter)
                {
                    if (line.Trim() == "---") { inFrontMatter = false; continue; }
                    var fm = FrontMatterId.Match(line);
                    if (fm.Success && IsValidDiagramId(fm.Groups["id"].Value)) return fm.Groups["id"].Value;
                    continue;
                }
                var match = IdDirective.Match(line);
                if (match.Success && IsValidDiagramId(match.Groups["id"].Value)) return match.Groups["id"].Value;
            }
            return null;
        }

        /// <summary>The hash stored in the header: full SHA-256 of the normalized source without a header.</summary>
        public static string HashSource(string? source) => PublishContentHasher.Hash(Strip(source ?? string.Empty, out _));

        /// <summary>The header line for <paramref name="payload"/> (no newline).</summary>
        public static string Build(WikiDiagramPayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            var values = new List<(string Key, string Value)>
            {
                ("v", CurrentVersion.ToString(CultureInfo.InvariantCulture)),
                ("id", payload.DiagramId ?? string.Empty),
                ("idx", System.Math.Max(0, payload.DiagramIndex).ToString(CultureInfo.InvariantCulture)),
                ("sha256", HashSource(payload.MermaidSource)),
                ("app", payload.AppVersion ?? string.Empty),
                ("ts", FormatTimestamp(payload.Timestamp))
            };
            if (!string.IsNullOrEmpty(payload.FileRelativePath)) values.Add(("file", payload.FileRelativePath.Replace('\\', '/')));
            return "%% mdd-wiki " + string.Join(" ", values.Select(v => v.Key + "=" + PercentEncode(v.Value)));
        }

        /// <summary>Header line + LF + the normalized source (CRLF → LF; any existing header removed).</summary>
        public static string Compose(WikiDiagramPayload payload)
        {
            var source = Strip(payload.MermaidSource ?? string.Empty, out _).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            return Build(payload) + "\n" + source;
        }

        /// <summary>UTC, second precision, with <c>Z</c>.</summary>
        public static string FormatTimestamp(DateTimeOffset value) =>
            value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        /// <summary>True when the line (after leading whitespace) starts with <c>%% mdd-wiki </c>.</summary>
        public static bool LooksLikeHeader(string? line) =>
            line != null && line.TrimStart().StartsWith(Prefix, StringComparison.Ordinal);

        public static bool TryParse(string? firstLine, out WikiHeaderInfo? info, out string? error)
        {
            var status = Parse(firstLine, out info, out error);
            return status == WikiHeaderParseStatus.Ok;
        }

        /// <summary>
        /// Parses a header line. Unknown keys are kept; missing required keys, bad values or duplicates are
        /// <see cref="WikiHeaderParseStatus.Malformed"/>; <c>v</c> &gt; 1 is <see cref="WikiHeaderParseStatus.Unsupported"/>.
        /// </summary>
        public static WikiHeaderParseStatus Parse(string? firstLine, out WikiHeaderInfo? info, out string? error)
        {
            info = null;
            error = null;
            if (!LooksLikeHeader(firstLine))
            {
                error = "Not a MermaidDiagram wiki header.";
                return WikiHeaderParseStatus.NotAHeader;
            }
            var line = firstLine!.Trim();
            if (line.Length > MaxHeaderLength)
            {
                error = "The header is too long.";
                return WikiHeaderParseStatus.Malformed;
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var unknown = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var token in line.Substring(Prefix.Length).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = token.IndexOf('=');
                if (eq <= 0)
                {
                    error = $"Invalid header token '{token}'.";
                    return WikiHeaderParseStatus.Malformed;
                }
                var key = token.Substring(0, eq);
                if (!TryPercentDecode(token.Substring(eq + 1), out var value))
                {
                    error = $"Invalid encoding in '{key}'.";
                    return WikiHeaderParseStatus.Malformed;
                }
                var target = KeyOrder.Contains(key) ? values : (IDictionary<string, string>)unknown;
                if (target.ContainsKey(key))
                {
                    error = $"Duplicate header key '{key}'.";
                    return WikiHeaderParseStatus.Malformed;
                }
                target[key] = value;
            }

            if (!values.TryGetValue("v", out var versionText) || !int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
            {
                error = "The header has no valid version.";
                return WikiHeaderParseStatus.Malformed;
            }
            if (version > CurrentVersion)
            {
                error = $"The header was written by a newer MermaidDiagram (format v{version}).";
                return WikiHeaderParseStatus.Unsupported;
            }
            if (!values.TryGetValue("id", out var id) || !IsValidDiagramId(id))
            {
                error = "The header has no valid diagram id.";
                return WikiHeaderParseStatus.Malformed;
            }
            if (!values.TryGetValue("idx", out var idxText) || !int.TryParse(idxText, NumberStyles.None, CultureInfo.InvariantCulture, out var idx))
            {
                error = "The header has no valid diagram index.";
                return WikiHeaderParseStatus.Malformed;
            }
            if (!values.TryGetValue("sha256", out var sha) || !Sha256Pattern.IsMatch(sha))
            {
                error = "The header has no valid sha256.";
                return WikiHeaderParseStatus.Malformed;
            }
            if (!values.TryGetValue("ts", out var tsText)
                || !DateTimeOffset.TryParseExact(tsText, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var ts))
            {
                error = "The header has no valid timestamp.";
                return WikiHeaderParseStatus.Malformed;
            }
            values.TryGetValue("app", out var app);
            values.TryGetValue("file", out var file);
            info = new WikiHeaderInfo(version, id, idx, sha, app ?? string.Empty, ts, string.IsNullOrEmpty(file) ? null : file)
            {
                UnknownKeys = new Dictionary<string, string>(unknown, StringComparer.Ordinal)
            };
            return WikiHeaderParseStatus.Ok;
        }

        /// <summary>
        /// <paramref name="body"/> without its header line (the first non-blank line when it starts with
        /// <c>%% mdd-wiki </c>, parsable or not). <paramref name="info"/> is the parsed header (null when
        /// absent or unparsable).
        /// </summary>
        public static string Strip(string body, out WikiHeaderInfo? info) => Strip(body, out info, out _);

        /// <summary>Like <see cref="Strip(string, out WikiHeaderInfo?)"/>; <paramref name="status"/> tells whether a header line was present and parsed.</summary>
        public static string Strip(string body, out WikiHeaderInfo? info, out WikiHeaderParseStatus status)
        {
            info = null;
            status = WikiHeaderParseStatus.NotAHeader;
            if (string.IsNullOrEmpty(body)) return string.Empty;
            var text = body.Replace("\r\n", "\n").Replace('\r', '\n');
            var start = 0;
            while (start < text.Length)
            {
                var end = text.IndexOf('\n', start);
                var line = end < 0 ? text.Substring(start) : text.Substring(start, end - start);
                if (line.Trim().Length == 0)
                {
                    if (end < 0) return text;
                    start = end + 1;
                    continue;
                }
                if (!LooksLikeHeader(line)) return text;
                status = Parse(line, out info, out _);
                return end < 0 ? string.Empty : text.Substring(end + 1);
            }
            return text;
        }

        /// <summary>
        /// RFC 3986 percent-encoding of UTF-8; unreserved <c>A–Z a–z 0–9 - . _ ~</c> are kept, and so is <c>:</c>
        /// (it can't break the space/<c>=</c> token grammar and keeps <c>ts=2027-01-02T10:00:00Z</c> readable).
        /// </summary>
        public static string PercentEncode(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var builder = new StringBuilder(value.Length);
            foreach (var b in Encoding.UTF8.GetBytes(value))
            {
                var c = (char)b;
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '.' || c == '_' || c == '~' || c == ':')
                    builder.Append(c);
                else
                    builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }

        public static bool TryPercentDecode(string value, out string decoded)
        {
            decoded = string.Empty;
            var bytes = new List<byte>(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (c == '%')
                {
                    if (i + 2 >= value.Length || !byte.TryParse(value.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return false;
                    bytes.Add(b);
                    i += 2;
                }
                else if (c > 0x7F || char.IsWhiteSpace(c))
                {
                    return false;
                }
                else
                {
                    bytes.Add((byte)c);
                }
            }
            try
            {
                decoded = new UTF8Encoding(false, true).GetString(bytes.ToArray());
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
