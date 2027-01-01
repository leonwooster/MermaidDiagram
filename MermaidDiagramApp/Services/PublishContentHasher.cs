using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Content hash used for the publish sync state (spec §3.4.5): SHA-256 (lower-case hex) of the
    /// diagram source with <c>\r\n</c>/<c>\r</c> → <c>\n</c>, trailing whitespace trimmed per line and
    /// leading/trailing blank lines removed, so cosmetic whitespace edits don't mark a diagram out of
    /// sync. Pure; never throws.
    /// </summary>
    public static class PublishContentHasher
    {
        /// <summary>Length of the short hash shown in published metadata (<c>sha256:9f2c…</c>).</summary>
        public const int ShortLength = 12;

        /// <summary>The normalized text that is hashed ("" for null).</summary>
        public static string Normalize(string? source)
        {
            if (string.IsNullOrEmpty(source)) return string.Empty;
            var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            var trimmed = new List<string>(lines.Length);
            foreach (var line in lines) trimmed.Add(line.TrimEnd());

            var start = 0;
            while (start < trimmed.Count && trimmed[start].Length == 0) start++;
            var end = trimmed.Count - 1;
            while (end >= start && trimmed[end].Length == 0) end--;
            return start > end ? string.Empty : string.Join("\n", trimmed.GetRange(start, end - start + 1));
        }

        /// <summary>64 lower-case hex characters.</summary>
        public static string Hash(string? source) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(source)))).ToLowerInvariant();

        /// <summary>The first 12 characters of <paramref name="hash"/> (or the whole text when shorter).</summary>
        public static string Short(string? hash)
        {
            if (string.IsNullOrEmpty(hash)) return string.Empty;
            return hash.Length <= ShortLength ? hash : hash.Substring(0, ShortLength);
        }
    }
}
