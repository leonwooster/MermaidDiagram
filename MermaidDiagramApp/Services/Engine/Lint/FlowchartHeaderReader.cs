using System;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Reads the direction of a <c>flowchart</c>/<c>graph</c> header line (C14: the pinned
    /// <c>FlowchartStatementParser</c> doesn't parse it). Pure.
    /// </summary>
    public static class FlowchartHeaderReader
    {
        private static readonly Regex Header = new(
            @"^(?<indent>\s*)(?<kw>flowchart-elk|flowchart|graph)(?:\s+(?<dir>TB|TD|BT|RL|LR))?(?<rest>\s*;?\s*(?:%%.*)?)$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        /// <summary>True when <paramref name="line"/> is a flowchart header; <paramref name="direction"/> is null when it has none.</summary>
        public static bool TryReadHeader(string? line, out string keyword, out string? direction)
        {
            keyword = string.Empty;
            direction = null;
            if (line == null) return false;
            Match m;
            try { m = Header.Match(line); }
            catch (RegexMatchTimeoutException) { return false; }
            if (!m.Success) return false;
            keyword = m.Groups["kw"].Value;
            direction = m.Groups["dir"].Success ? m.Groups["dir"].Value : null;
            return true;
        }

        /// <summary>The header's direction (TB/TD/BT/RL/LR); false for a non-header line or a header without one.</summary>
        public static bool TryReadDirection(string? line, out string? direction) =>
            TryReadHeader(line, out _, out direction) && direction != null;

        /// <summary>The header with <paramref name="direction"/> appended (keeps indent, keyword and a trailing comment); null when not a header or it already has one.</summary>
        public static string? WithDirection(string line, string direction)
        {
            if (!TryReadHeader(line, out _, out var existing) || existing != null) return null;
            var m = Header.Match(line);
            return m.Groups["indent"].Value + m.Groups["kw"].Value + " " + direction + m.Groups["rest"].Value;
        }
    }
}
