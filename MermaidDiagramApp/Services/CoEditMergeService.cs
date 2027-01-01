using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Result of a three-way merge: the merged text, whether overlapping hunks were resolved with "theirs", and the applied hunk count.</summary>
    public sealed record CoEditMergeResult(string Text, bool Conflict, int Hunks);

    /// <summary>
    /// Line-based diff3 for co-editing: diffs base→ours and base→theirs with the existing LCS line diff
    /// (<see cref="MarkdownDiffService.ComputeDiff"/>), applies non-overlapping hunks from both sides,
    /// deduplicates identical changes, and resolves overlapping hunks with <c>theirs</c>
    /// (last writer wins at hunk granularity). Line endings are normalized to <c>\n</c> internally
    /// and the result uses the dominant ending of <c>ours</c>. Pure; never throws.
    /// </summary>
    public static class CoEditMergeService
    {
        private sealed record Hunk(int Start, int End, IReadOnlyList<string> Lines, bool Theirs)
        {
            public bool IsInsertion => Start == End;
        }

        /// <summary>
        /// Merges <paramref name="theirs"/> (the incoming text) into <paramref name="ours"/> (the current text),
        /// both derived from <paramref name="base"/>. Null inputs count as empty text.
        /// </summary>
        public static CoEditMergeResult ThreeWayMerge(string? @base, string? ours, string? theirs)
        {
            var baseText = @base ?? string.Empty;
            var oursText = ours ?? string.Empty;
            var theirsText = theirs ?? string.Empty;
            var eol = DominantLineEnding(oursText) ?? DominantLineEnding(theirsText) ?? DominantLineEnding(baseText) ?? "\n";

            var baseLines = SplitKeepingLast(Normalize(baseText));
            var oursLines = SplitKeepingLast(Normalize(oursText));
            var theirsLines = SplitKeepingLast(Normalize(theirsText));

            var oursHunks = ComputeHunks(baseLines, oursLines, theirs: false);
            var theirsHunks = ComputeHunks(baseLines, theirsLines, theirs: true);

            var all = oursHunks.Concat(theirsHunks)
                .OrderBy(h => h.Start)
                .ThenBy(h => h.IsInsertion ? 0 : 1)
                .ToList();

            var output = new List<string>(baseLines.Length + 16);
            var conflict = false;
            var applied = 0;
            var position = 0;
            var index = 0;
            while (index < all.Count)
            {
                // Build a cluster of transitively overlapping hunks
                var cluster = new List<Hunk> { all[index] };
                var clusterStart = all[index].Start;
                var clusterEnd = all[index].End;
                index++;
                while (index < all.Count && cluster.Any(h => Overlaps(h, all[index])))
                {
                    cluster.Add(all[index]);
                    clusterEnd = System.Math.Max(clusterEnd, all[index].End);
                    index++;
                }

                for (var i = position; i < clusterStart; i++) output.Add(baseLines[i]);

                var hasOurs = cluster.Any(h => !h.Theirs);
                var hasTheirs = cluster.Any(h => h.Theirs);
                IEnumerable<Hunk> chosen;
                if (hasOurs && hasTheirs)
                {
                    var o = cluster.Where(h => !h.Theirs).ToList();
                    var t = cluster.Where(h => h.Theirs).ToList();
                    if (o.Count == t.Count && o.Zip(t).All(p => SameChange(p.First, p.Second)))
                    {
                        chosen = t;
                    }
                    else
                    {
                        conflict = true;
                        chosen = t;
                    }
                }
                else
                {
                    chosen = cluster;
                }

                var cursor = clusterStart;
                foreach (var hunk in chosen.OrderBy(h => h.Start).ThenBy(h => h.IsInsertion ? 0 : 1))
                {
                    for (var i = cursor; i < hunk.Start; i++) output.Add(baseLines[i]);
                    output.AddRange(hunk.Lines);
                    cursor = System.Math.Max(cursor, hunk.End);
                    applied++;
                }
                for (var i = cursor; i < clusterEnd; i++) output.Add(baseLines[i]);
                position = clusterEnd;
            }
            for (var i = position; i < baseLines.Length; i++) output.Add(baseLines[i]);

            var merged = string.Join("\n", output);
            if (eol != "\n") merged = merged.Replace("\n", eol);
            return new CoEditMergeResult(merged, conflict, applied);
        }

        /// <summary>
        /// The most frequent line ending of <paramref name="text"/> (<c>\r\n</c>, <c>\n</c> or <c>\r</c>);
        /// null when the text has none. Ties prefer <c>\n</c>, then <c>\r\n</c>.
        /// </summary>
        internal static string? DominantLineEnding(string text)
        {
            int crlf = 0, lf = 0, cr = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        crlf++;
                        i++;
                    }
                    else
                    {
                        cr++;
                    }
                }
                else if (text[i] == '\n')
                {
                    lf++;
                }
            }
            if (crlf == 0 && lf == 0 && cr == 0) return null;
            if (lf >= crlf && lf >= cr) return "\n";
            return crlf >= cr ? "\r\n" : "\r";
        }

        private static bool Overlaps(Hunk a, Hunk b)
        {
            if (a.Start < b.End && b.Start < a.End) return true;
            // Two edits anchored at the same base line (at least one a pure insertion) are ambiguous
            return a.Start == b.Start && (a.IsInsertion || b.IsInsertion);
        }

        private static bool SameChange(Hunk a, Hunk b) =>
            a.Start == b.Start && a.End == b.End && a.Lines.SequenceEqual(b.Lines, StringComparer.Ordinal);

        private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

        // "a\n" → ["a", ""]: the trailing empty element keeps the final newline through the merge
        private static string[] SplitKeepingLast(string normalized) => normalized.Split('\n');

        private static List<Hunk> ComputeHunks(string[] baseLines, string[] otherLines, bool theirs)
        {
            // ComputeDiff strips one trailing newline, so join + "\n" reproduces the arrays exactly
            var diff = MarkdownDiffService.ComputeDiff(
                string.Join("\n", baseLines) + "\n",
                string.Join("\n", otherLines) + "\n");

            var hunks = new List<Hunk>();
            var basePos = 0;
            var i = 0;
            var lines = diff.Lines;
            while (i < lines.Count)
            {
                if (lines[i].Kind == DiffLineKind.Unchanged)
                {
                    basePos++;
                    i++;
                    continue;
                }

                var start = basePos;
                var added = new List<string>();
                while (i < lines.Count && lines[i].Kind != DiffLineKind.Unchanged)
                {
                    if (lines[i].Kind == DiffLineKind.Removed) basePos++;
                    else added.Add(lines[i].Text);
                    i++;
                }
                hunks.Add(new Hunk(start, basePos, added, theirs));
            }
            return hunks;
        }
    }
}
