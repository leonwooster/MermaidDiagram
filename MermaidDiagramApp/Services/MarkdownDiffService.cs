using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace MermaidDiagramApp.Services
{
    public enum DiffLineKind
    {
        Unchanged,
        Added,
        Removed
    }

    /// <summary>
    /// One line of a diff. Line numbers are 1-based; <paramref name="LeftLineNumber"/> is null for
    /// added lines and <paramref name="RightLineNumber"/> is null for removed lines.
    /// </summary>
    public sealed record DiffLine(DiffLineKind Kind, int? LeftLineNumber, int? RightLineNumber, string Text);

    public sealed record DiffSummary(int AddedLines, int RemovedLines, int UnchangedLines, bool HasChanges);

    public sealed record DiffResult(IReadOnlyList<DiffLine> Lines, DiffSummary Summary, string LeftLabel, string RightLabel);

    /// <summary>A row of the side-by-side view: a removed/unchanged line on the left, an added/unchanged line on the right.</summary>
    public sealed record SideBySideDiffRow(DiffLine? Left, DiffLine? Right);

    /// <summary>
    /// Line-level diff of two documents (e.g. HEAD vs the editor) using the longest common
    /// subsequence, plus unified-diff text and a themed, HTML-escaped page for the diff view.
    /// Pure and dependency-free. Line endings are normalized (CRLF/CR → LF) before comparing, so
    /// a file that only changed line endings has no changes.
    /// </summary>
    public static class MarkdownDiffService
    {
        /// <summary>
        /// Largest LCS table (changed-region lines left × right) computed exactly. Beyond it the
        /// changed region is reported as removed-then-added: still correct, just not minimal.
        /// </summary>
        public const long MaxLcsCells = 10_000_000;

        public const int DefaultContextLines = 3;

        public static DiffResult ComputeDiff(
            string? leftText, string? rightText, string leftLabel = "HEAD", string rightLabel = "Current")
        {
            var left = SplitLines(leftText);
            var right = SplitLines(rightText);
            var lines = new List<DiffLine>(System.Math.Max(left.Length, right.Length));

            // Common prefix and suffix are unchanged; only the middle needs the LCS table
            var prefix = 0;
            while (prefix < left.Length && prefix < right.Length && left[prefix] == right[prefix]) prefix++;

            var suffix = 0;
            while (suffix < left.Length - prefix && suffix < right.Length - prefix
                && left[left.Length - 1 - suffix] == right[right.Length - 1 - suffix])
            {
                suffix++;
            }

            for (var i = 0; i < prefix; i++)
            {
                lines.Add(new DiffLine(DiffLineKind.Unchanged, i + 1, i + 1, left[i]));
            }

            DiffMiddle(left, right, prefix, left.Length - suffix, prefix, right.Length - suffix, lines);

            for (var k = suffix; k > 0; k--)
            {
                var li = left.Length - k;
                var ri = right.Length - k;
                lines.Add(new DiffLine(DiffLineKind.Unchanged, li + 1, ri + 1, left[li]));
            }

            var added = lines.Count(l => l.Kind == DiffLineKind.Added);
            var removed = lines.Count(l => l.Kind == DiffLineKind.Removed);
            var summary = new DiffSummary(added, removed, lines.Count - added - removed, added + removed > 0);
            return new DiffResult(lines, summary, leftLabel ?? "HEAD", rightLabel ?? "Current");
        }

        /// <summary>
        /// Unified diff text (<c>--- left</c>, <c>+++ right</c>, <c>@@ -a,b +c,d @@</c> hunks with
        /// <paramref name="contextLines"/> lines of context). Only the two header lines when there
        /// are no changes. Uses \n line endings.
        /// </summary>
        public static string FormatUnifiedDiff(DiffResult result, int contextLines = DefaultContextLines)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));

            var builder = new StringBuilder();
            builder.Append("--- ").Append(result.LeftLabel).Append('\n');
            builder.Append("+++ ").Append(result.RightLabel).Append('\n');

            foreach (var (start, end) in GetHunkRanges(result.Lines, System.Math.Max(0, contextLines)))
            {
                var hunk = result.Lines.Skip(start).Take(end - start).ToList();
                var leftCount = hunk.Count(l => l.Kind != DiffLineKind.Added);
                var rightCount = hunk.Count(l => l.Kind != DiffLineKind.Removed);
                var leftStart = HunkStart(result.Lines, start, end, leftCount, l => l.LeftLineNumber);
                var rightStart = HunkStart(result.Lines, start, end, rightCount, l => l.RightLineNumber);

                builder.Append("@@ -").Append(FormatRange(leftStart, leftCount))
                    .Append(" +").Append(FormatRange(rightStart, rightCount)).Append(" @@\n");

                foreach (var line in hunk)
                {
                    builder.Append(line.Kind switch
                    {
                        DiffLineKind.Added => '+',
                        DiffLineKind.Removed => '-',
                        _ => ' '
                    }).Append(line.Text).Append('\n');
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// Pairs lines for a side-by-side view: unchanged lines on both sides, and each run of
        /// removed lines next to the following run of added lines (padding the shorter side).
        /// </summary>
        public static IReadOnlyList<SideBySideDiffRow> BuildSideBySideRows(DiffResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));

            var rows = new List<SideBySideDiffRow>();
            var lines = result.Lines;
            var i = 0;
            while (i < lines.Count)
            {
                if (lines[i].Kind == DiffLineKind.Unchanged)
                {
                    rows.Add(new SideBySideDiffRow(lines[i], lines[i]));
                    i++;
                    continue;
                }

                var removed = new List<DiffLine>();
                var added = new List<DiffLine>();
                while (i < lines.Count && lines[i].Kind == DiffLineKind.Removed) removed.Add(lines[i++]);
                while (i < lines.Count && lines[i].Kind == DiffLineKind.Added) added.Add(lines[i++]);

                for (var k = 0; k < System.Math.Max(removed.Count, added.Count); k++)
                {
                    rows.Add(new SideBySideDiffRow(
                        k < removed.Count ? removed[k] : null,
                        k < added.Count ? added[k] : null));
                }
            }

            return rows;
        }

        /// <summary>
        /// Self-contained HTML page (inline CSS, no scripts) showing the diff in the app's light or
        /// dark palette: a summary bar, then a unified (default) or side-by-side table. All file
        /// text and labels are HTML-escaped.
        /// </summary>
        public static string RenderHtmlDiff(DiffResult result, bool isDarkTheme, bool sideBySide = false)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));

            var builder = new StringBuilder();
            builder.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
            builder.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            builder.Append("<title>").Append(Encode(result.LeftLabel)).Append(" ↔ ").Append(Encode(result.RightLabel)).Append("</title>\n");
            builder.Append("<style>\n").Append(isDarkTheme ? DarkThemeCss : LightThemeCss).Append(BaseCss).Append("</style>\n");
            builder.Append("</head>\n<body class=\"").Append(isDarkTheme ? "dark-theme" : "light-theme").Append("\">\n");

            var summary = result.Summary;
            builder.Append("<div class=\"diff-summary\">")
                .Append("<span class=\"diff-labels\">").Append(Encode(result.LeftLabel)).Append(" → ").Append(Encode(result.RightLabel)).Append("</span>")
                .Append("<span class=\"diff-stat-added\">+").Append(summary.AddedLines).Append("</span>")
                .Append("<span class=\"diff-stat-removed\">−").Append(summary.RemovedLines).Append("</span>")
                .Append("</div>\n");

            if (!summary.HasChanges)
            {
                builder.Append("<p class=\"diff-empty\">No changes.</p>\n");
            }
            else if (sideBySide)
            {
                builder.Append("<table class=\"diff-table side-by-side\">\n<tbody>\n");
                foreach (var row in BuildSideBySideRows(result))
                {
                    builder.Append("<tr>");
                    AppendSideCell(builder, row.Left, isLeft: true);
                    AppendSideCell(builder, row.Right, isLeft: false);
                    builder.Append("</tr>\n");
                }
                builder.Append("</tbody>\n</table>\n");
            }
            else
            {
                builder.Append("<table class=\"diff-table unified\">\n<tbody>\n");
                foreach (var line in result.Lines)
                {
                    builder.Append("<tr class=\"").Append(RowClass(line.Kind)).Append("\">")
                        .Append("<td class=\"ln\">").Append(line.LeftLineNumber?.ToString() ?? string.Empty).Append("</td>")
                        .Append("<td class=\"ln\">").Append(line.RightLineNumber?.ToString() ?? string.Empty).Append("</td>")
                        .Append("<td class=\"marker\">").Append(Marker(line.Kind)).Append("</td>")
                        .Append("<td class=\"code\">").Append(Encode(line.Text)).Append("</td>")
                        .Append("</tr>\n");
                }
                builder.Append("</tbody>\n</table>\n");
            }

            builder.Append("</body>\n</html>\n");
            return builder.ToString();
        }

        /// <summary>Lines of <paramref name="text"/> (LF/CRLF/CR); a trailing newline doesn't add an empty line.</summary>
        internal static string[] SplitLines(string? text)
        {
            if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (normalized.EndsWith('\n')) normalized = normalized[..^1];
            return normalized.Split('\n');
        }

        private static void DiffMiddle(
            string[] left, string[] right, int leftStart, int leftEnd, int rightStart, int rightEnd, List<DiffLine> output)
        {
            var n = leftEnd - leftStart;
            var m = rightEnd - rightStart;

            if (n == 0 || m == 0 || (long)n * m > MaxLcsCells)
            {
                for (var i = leftStart; i < leftEnd; i++) output.Add(new DiffLine(DiffLineKind.Removed, i + 1, null, left[i]));
                for (var j = rightStart; j < rightEnd; j++) output.Add(new DiffLine(DiffLineKind.Added, null, j + 1, right[j]));
                return;
            }

            // Compare interned ids instead of strings in the O(n·m) loop
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            var a = new int[n];
            var b = new int[m];
            for (var i = 0; i < n; i++) a[i] = Intern(ids, left[leftStart + i]);
            for (var j = 0; j < m; j++) b[j] = Intern(ids, right[rightStart + j]);

            // table[i, j] = LCS length of a[i..] and b[j..]. Under MaxLcsCells the LCS can't exceed
            // sqrt(MaxLcsCells) < 65536, so ushort cells are enough (half the memory of int).
            var width = m + 1;
            var table = new ushort[(n + 1) * width];
            for (var i = n - 1; i >= 0; i--)
            {
                for (var j = m - 1; j >= 0; j--)
                {
                    table[i * width + j] = a[i] == b[j]
                        ? (ushort)(table[(i + 1) * width + j + 1] + 1)
                        : System.Math.Max(table[(i + 1) * width + j], table[i * width + j + 1]);
                }
            }

            int x = 0, y = 0;
            while (x < n && y < m)
            {
                if (a[x] == b[y])
                {
                    output.Add(new DiffLine(DiffLineKind.Unchanged, leftStart + x + 1, rightStart + y + 1, left[leftStart + x]));
                    x++;
                    y++;
                }
                else if (table[(x + 1) * width + y] >= table[x * width + y + 1])
                {
                    // Removals before additions within a change, like git
                    output.Add(new DiffLine(DiffLineKind.Removed, leftStart + x + 1, null, left[leftStart + x]));
                    x++;
                }
                else
                {
                    output.Add(new DiffLine(DiffLineKind.Added, null, rightStart + y + 1, right[rightStart + y]));
                    y++;
                }
            }

            for (; x < n; x++) output.Add(new DiffLine(DiffLineKind.Removed, leftStart + x + 1, null, left[leftStart + x]));
            for (; y < m; y++) output.Add(new DiffLine(DiffLineKind.Added, null, rightStart + y + 1, right[rightStart + y]));
        }

        private static int Intern(Dictionary<string, int> ids, string line)
        {
            if (!ids.TryGetValue(line, out var id))
            {
                id = ids.Count;
                ids[line] = id;
            }
            return id;
        }

        /// <summary>[start, end) index ranges of hunks: changes plus context, merged when their context touches.</summary>
        private static List<(int Start, int End)> GetHunkRanges(IReadOnlyList<DiffLine> lines, int context)
        {
            var ranges = new List<(int Start, int End)>();
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].Kind == DiffLineKind.Unchanged) continue;

                var start = System.Math.Max(0, i - context);
                var end = System.Math.Min(lines.Count, i + 1 + context);
                if (ranges.Count > 0 && start <= ranges[^1].End)
                {
                    ranges[^1] = (ranges[^1].Start, System.Math.Max(ranges[^1].End, end));
                }
                else
                {
                    ranges.Add((start, end));
                }
            }
            return ranges;
        }

        /// <summary>
        /// First line number of a hunk on one side; for an empty side (count 0) the line before
        /// the hunk, per the unified diff format (0 at the start of the file).
        /// </summary>
        private static int HunkStart(IReadOnlyList<DiffLine> lines, int start, int end, int count, Func<DiffLine, int?> lineNumber)
        {
            if (count > 0)
            {
                for (var i = start; i < end; i++)
                {
                    if (lineNumber(lines[i]) is { } first) return first;
                }
            }

            for (var i = start - 1; i >= 0; i--)
            {
                if (lineNumber(lines[i]) is { } previous) return previous;
            }
            return 0;
        }

        private static string FormatRange(int start, int count) => count == 1 ? start.ToString() : $"{start},{count}";

        private static void AppendSideCell(StringBuilder builder, DiffLine? line, bool isLeft)
        {
            if (line == null)
            {
                builder.Append("<td class=\"ln filler\"></td><td class=\"code filler\"></td>");
                return;
            }

            var number = isLeft ? line.LeftLineNumber : line.RightLineNumber;
            builder.Append("<td class=\"ln ").Append(RowClass(line.Kind)).Append("\">").Append(number?.ToString() ?? string.Empty).Append("</td>")
                .Append("<td class=\"code ").Append(RowClass(line.Kind)).Append("\">").Append(Encode(line.Text)).Append("</td>");
        }

        private static string RowClass(DiffLineKind kind) => kind switch
        {
            DiffLineKind.Added => "added",
            DiffLineKind.Removed => "removed",
            _ => "unchanged"
        };

        private static string Marker(DiffLineKind kind) => kind switch
        {
            DiffLineKind.Added => "+",
            DiffLineKind.Removed => "−",
            _ => string.Empty
        };

        private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

        private const string DarkThemeCss = @":root { --bg: #202020; --fg: #e6e6e6; --muted: #8b8b8b; --border: #3a3a3a;
  --added-bg: rgba(46, 160, 67, 0.18); --added-fg: #7ee787; --removed-bg: rgba(248, 81, 73, 0.18); --removed-fg: #ffa198; --filler: #262626; }
";

        private const string LightThemeCss = @":root { --bg: #ffffff; --fg: #24292f; --muted: #6e7781; --border: #d0d7de;
  --added-bg: #e6ffec; --added-fg: #116329; --removed-bg: #ffebe9; --removed-fg: #82071e; --filler: #f6f8fa; }
";

        private const string BaseCss = @"html, body { margin: 0; background: var(--bg); color: var(--fg); }
body { font-family: 'Segoe UI Variable Text', 'Segoe UI', sans-serif; font-size: 13px; }
.diff-summary { position: sticky; top: 0; display: flex; gap: 12px; align-items: center; padding: 8px 12px; background: var(--bg); border-bottom: 1px solid var(--border); }
.diff-labels { flex: 1; color: var(--muted); }
.diff-stat-added { color: var(--added-fg); font-weight: 600; }
.diff-stat-removed { color: var(--removed-fg); font-weight: 600; }
.diff-empty { padding: 16px 12px; color: var(--muted); }
.diff-table { width: 100%; border-collapse: collapse; table-layout: fixed; font-family: 'Cascadia Mono', Consolas, monospace; font-size: 12px; }
.diff-table td { padding: 0 8px; vertical-align: top; white-space: pre-wrap; word-break: break-word; line-height: 1.5; }
.diff-table td.ln { width: 3.5em; text-align: right; color: var(--muted); user-select: none; border-right: 1px solid var(--border); }
.diff-table td.marker { width: 1.2em; text-align: center; user-select: none; }
.diff-table tr.added td, .diff-table td.added { background: var(--added-bg); }
.diff-table tr.removed td, .diff-table td.removed { background: var(--removed-bg); }
.diff-table tr.added td.marker { color: var(--added-fg); }
.diff-table tr.removed td.marker { color: var(--removed-fg); }
.diff-table td.filler { background: var(--filler); }
";
    }
}
