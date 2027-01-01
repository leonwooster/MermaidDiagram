using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One change hunk of an AI proposal. <paramref name="Id"/> is 0-based in document order;
    /// <paramref name="OriginalStart"/> is the 1-based line of the original where the hunk starts (for a
    /// pure insertion: the original line the new lines go before, or line count + 1 at the end);
    /// <paramref name="OriginalCount"/> original lines are replaced by <paramref name="Added"/>.
    /// <paramref name="Removed"/> are exactly those original lines. Hunks whose changes are close
    /// together are merged, so <paramref name="Removed"/>/<paramref name="Added"/> may include unchanged
    /// lines between two changes.
    /// </summary>
    public sealed record AiDiffHunk(int Id, int OriginalStart, int OriginalCount, IReadOnlyList<string> Removed, IReadOnlyList<string> Added)
    {
        /// <summary>1-based line in the proposal where <see cref="Added"/> starts.</summary>
        public int ProposedStart { get; init; }

        /// <summary>Up to <see cref="AiDiffHunkService.ContextLines"/> unchanged lines before the hunk (display only).</summary>
        public IReadOnlyList<string> ContextBefore { get; init; } = Array.Empty<string>();

        /// <summary>Up to <see cref="AiDiffHunkService.ContextLines"/> unchanged lines after the hunk (display only).</summary>
        public IReadOnlyList<string> ContextAfter { get; init; } = Array.Empty<string>();

        /// <summary>The hunk's diff lines (unchanged lines inside a merged hunk included), for display.</summary>
        public IReadOnlyList<DiffLine> Lines { get; init; } = Array.Empty<DiffLine>();
    }

    /// <summary>
    /// Per-hunk review of an AI proposal (spec §3.4): <see cref="Split"/> groups the line diff of
    /// <see cref="MarkdownDiffService.ComputeDiff"/> into hunks (changes separated by at most
    /// 2 × <see cref="ContextLines"/> unchanged lines are one hunk, so contexts never overlap), and
    /// <see cref="Apply"/> rebuilds the text with only the accepted hunks.
    /// <para>
    /// Line endings are ignored when comparing. <see cref="Apply"/> keeps the original's lines (and their
    /// endings) outside accepted hunks, writes accepted lines with the original's dominant line ending and
    /// keeps the original's final newline state, so <c>Apply(none) == original</c> exactly and
    /// <c>Apply(all) == proposed</c> whenever both use the same line endings and final newline state.
    /// </para>
    /// Pure; never throws.
    /// </summary>
    public static class AiDiffHunkService
    {
        /// <summary>Unchanged lines of context on each side of a hunk.</summary>
        public const int ContextLines = 2;

        public static IReadOnlyList<AiDiffHunk> Split(string? original, string? proposed)
        {
            var diff = MarkdownDiffService.ComputeDiff(original ?? string.Empty, proposed ?? string.Empty, "Current", "Proposed").Lines;
            var hunks = new List<AiDiffHunk>();
            var i = 0;
            while (i < diff.Count)
            {
                if (diff[i].Kind == DiffLineKind.Unchanged)
                {
                    i++;
                    continue;
                }

                // Extend over changes separated by ≤ 2 × context unchanged lines.
                var start = i;
                var end = i; // inclusive index of the last changed line
                var j = i;
                while (j < diff.Count)
                {
                    if (diff[j].Kind != DiffLineKind.Unchanged)
                    {
                        end = j;
                        j++;
                        continue;
                    }
                    var gapEnd = j;
                    while (gapEnd < diff.Count && diff[gapEnd].Kind == DiffLineKind.Unchanged) gapEnd++;
                    if (gapEnd < diff.Count && gapEnd - j <= 2 * ContextLines)
                    {
                        j = gapEnd;
                        continue;
                    }
                    break;
                }

                hunks.Add(BuildHunk(hunks.Count, diff, start, end));
                i = end + 1;
            }
            return hunks;
        }

        private static AiDiffHunk BuildHunk(int id, IReadOnlyList<DiffLine> diff, int start, int end)
        {
            var removed = new List<string>();
            var added = new List<string>();
            var lines = new List<DiffLine>();
            for (var k = start; k <= end; k++)
            {
                var line = diff[k];
                lines.Add(line);
                if (line.Kind != DiffLineKind.Added) removed.Add(line.Text);
                if (line.Kind != DiffLineKind.Removed) added.Add(line.Text);
            }

            // Original position: the left number of the first line that has one, else the next original line.
            var originalStart = 0;
            var proposedStart = 0;
            for (var k = start; k < diff.Count && (originalStart == 0 || proposedStart == 0); k++)
            {
                if (originalStart == 0 && diff[k].LeftLineNumber is int left) originalStart = left;
                if (proposedStart == 0 && diff[k].RightLineNumber is int right) proposedStart = right;
            }
            if (originalStart == 0) originalStart = diff.Count(l => l.LeftLineNumber != null) + 1;
            if (proposedStart == 0) proposedStart = diff.Count(l => l.RightLineNumber != null) + 1;

            var before = new List<string>();
            for (var k = System.Math.Max(0, start - ContextLines); k < start; k++) before.Add(diff[k].Text);
            var after = new List<string>();
            for (var k = end + 1; k < diff.Count && k <= end + ContextLines; k++) after.Add(diff[k].Text);

            return new AiDiffHunk(id, originalStart, removed.Count, removed, added)
            {
                ProposedStart = proposedStart,
                ContextBefore = before,
                ContextAfter = after,
                Lines = lines,
            };
        }

        /// <summary>
        /// The original with the hunks whose <see cref="AiDiffHunk.Id"/> is in <paramref name="accepted"/>
        /// applied (null/empty → the original unchanged). Hunks must come from <see cref="Split"/> on the
        /// same original; hunks that don't fit it are skipped.
        /// </summary>
        public static string Apply(string? original, IReadOnlyList<AiDiffHunk>? hunks, IReadOnlySet<int>? accepted)
        {
            var source = original ?? string.Empty;
            if (hunks == null || hunks.Count == 0 || accepted == null || accepted.Count == 0) return source;
            if (!hunks.Any(h => h != null && accepted.Contains(h.Id))) return source;

            var raw = SplitRaw(source);
            var newline = DominantNewline(source);
            var finalTerminator = raw.Count > 0 ? raw[^1].Terminator : string.Empty;

            var output = new List<(string Text, string Terminator)>(raw.Count + 8);
            var next = 0; // 0-based index of the next original line to copy
            foreach (var hunk in hunks.Where(h => h != null).OrderBy(h => h.OriginalStart).ThenBy(h => h.Id))
            {
                var hunkStart = hunk.OriginalStart - 1;
                if (hunkStart < next || hunkStart > raw.Count || hunk.OriginalCount < 0 || hunkStart + hunk.OriginalCount > raw.Count) continue;
                if (!accepted.Contains(hunk.Id)) continue;
                if (!Matches(raw, hunkStart, hunk.Removed)) continue;

                for (; next < hunkStart; next++) output.Add(raw[next]);
                foreach (var line in hunk.Added) output.Add((line ?? string.Empty, newline));
                next = hunkStart + hunk.OriginalCount;
            }
            for (; next < raw.Count; next++) output.Add(raw[next]);

            var builder = new StringBuilder(source.Length + 64);
            for (var k = 0; k < output.Count; k++)
            {
                var (text, terminator) = output[k];
                builder.Append(text);
                if (k < output.Count - 1) builder.Append(terminator.Length == 0 ? newline : terminator);
                // An empty last line needs a terminator, or it would vanish when read back.
                else builder.Append(finalTerminator.Length == 0 && text.Length == 0 ? newline : finalTerminator);
            }
            return builder.ToString();
        }

        /// <summary>Convenience: apply every hunk.</summary>
        public static string ApplyAll(string? original, IReadOnlyList<AiDiffHunk>? hunks) =>
            Apply(original, hunks, new HashSet<int>((hunks ?? Array.Empty<AiDiffHunk>()).Where(h => h != null).Select(h => h.Id)));

        private static bool Matches(List<(string Text, string Terminator)> raw, int start, IReadOnlyList<string> removed)
        {
            if (removed == null) return false;
            if (start + removed.Count > raw.Count) return false;
            for (var k = 0; k < removed.Count; k++)
            {
                if (!string.Equals(raw[start + k].Text, removed[k], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        /// <summary>Lines with their own terminators (LF, CRLF or CR; the last may have none). Same line count as <see cref="MarkdownDiffService"/>.</summary>
        internal static List<(string Text, string Terminator)> SplitRaw(string text)
        {
            var result = new List<(string, string)>();
            if (string.IsNullOrEmpty(text)) return result;
            var start = 0;
            var i = 0;
            while (i < text.Length)
            {
                var ch = text[i];
                if (ch == '\r' || ch == '\n')
                {
                    var terminator = ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : ch.ToString();
                    result.Add((text.Substring(start, i - start), terminator));
                    i += terminator.Length;
                    start = i;
                    continue;
                }
                i++;
            }
            if (start < text.Length) result.Add((text.Substring(start), string.Empty));
            return result;
        }

        private static string DominantNewline(string text)
        {
            var crlf = 0;
            var lf = 0;
            var cr = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        crlf++;
                        i++;
                    }
                    else cr++;
                }
                else if (text[i] == '\n') lf++;
            }
            if (crlf >= lf && crlf >= cr && crlf > 0) return "\r\n";
            if (cr > lf) return "\r";
            return "\n";
        }
    }
}
