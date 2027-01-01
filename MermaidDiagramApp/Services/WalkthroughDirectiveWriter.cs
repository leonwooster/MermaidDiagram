using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Writes a <see cref="WalkthroughDocument"/> back as <c>%% @step</c> / <c>%% @note</c> lines (spec §5.3) so that
    /// <c>WalkthroughDirectiveParser.Parse(source + Write(doc))</c> gives the same steps (titles, notes,
    /// cumulative visibility, focus and zoom), and builds the single <see cref="SourceEdit"/> that puts them
    /// into a document. Deterministic; never throws on well-formed documents.
    /// </summary>
    public static class WalkthroughDirectiveWriter
    {
        /// <summary>Indent of written directive lines.</summary>
        public const string Indent = "    ";

        /// <summary>The directive lines for <paramref name="document"/> (indented with <see cref="Indent"/>).</summary>
        public static IReadOnlyList<string> Write(WalkthroughDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var lines = new List<string>();
            AppendNotes(lines, document.IntroNotes);

            IReadOnlyList<WalkthroughTarget> previous = Array.Empty<WalkthroughTarget>();
            foreach (var step in document.Steps)
            {
                var line = new StringBuilder(Indent + "%% @step");
                var title = OneLine(step.Title);
                if (title.Length > 0) line.Append(" title=").Append(Quote(title));

                var (hide, show) = Diff(previous, step.Visible);
                if (hide.Count > 0) line.Append(" hide=").Append(TargetList(hide));
                if (show.Count > 0) line.Append(" show=").Append(TargetList(show));

                if (!step.Focus.SequenceEqual(show))
                {
                    if (step.Focus.Count == 0) line.Append(" focus=none");
                    else line.Append(" focus=").Append(TargetList(step.Focus));
                }

                if (!string.IsNullOrEmpty(step.Zoom) && !string.Equals(step.Zoom, WalkthroughDirectiveParser.ZoomAuto, StringComparison.OrdinalIgnoreCase))
                {
                    line.Append(" zoom=").Append(step.Zoom);
                }

                lines.Add(line.ToString());
                AppendNotes(lines, step.Notes);
                previous = step.Visible;
            }
            return lines;
        }

        /// <summary>
        /// The one edit that puts <paramref name="directiveLines"/> into diagram <paramref name="diagramIndex"/> of
        /// <paramref name="documentText"/>: existing <c>%% @step</c>/<c>%% @note</c> lines are replaced in place when
        /// they are contiguous; otherwise they are removed and the new lines go after the diagram's last
        /// non-blank line (as when there are none). Null when there is no such diagram or it is empty.
        /// </summary>
        public static SourceEdit? BuildSourceEdit(string? documentText, bool isMarkdown, int diagramIndex, IReadOnlyList<string> directiveLines)
        {
            if (directiveLines == null) throw new ArgumentNullException(nameof(directiveLines));
            try
            {
                var blocks = MermaidElementLocator.EnumerateBlocks(documentText, isMarkdown);
                if (diagramIndex < 0 || diagramIndex >= blocks.Count) return null;
                var block = blocks[diagramIndex];
                var lines = MarkdownFenceScanner.SplitLines(documentText);
                var start = System.Math.Max(1, block.ContentStartLine);
                var end = System.Math.Min(block.ContentEndLine, lines.Length);
                while (end >= start && string.IsNullOrWhiteSpace(lines[end - 1])) end--;
                if (end < start) return null;

                var existing = Enumerable.Range(start, end - start + 1).Where(n => WalkthroughDirectiveParser.IsDirectiveLine(lines[n - 1])).ToList();
                var newLines = directiveLines.ToList();

                if (existing.Count == 0)
                {
                    var last = lines[end - 1];
                    return new SourceEdit(end, 1, new[] { last }.Concat(newLines).ToList(), new[] { last });
                }

                var first = existing[0];
                var contiguous = existing[^1] - first + 1 == existing.Count;
                if (contiguous)
                {
                    var old = lines.Skip(first - 1).Take(existing.Count).ToList();
                    return new SourceEdit(first, existing.Count, newLines, old);
                }

                var span = lines.Skip(first - 1).Take(end - first + 1).ToList();
                var kept = span.Where(l => !WalkthroughDirectiveParser.IsDirectiveLine(l)).ToList();
                return new SourceEdit(first, span.Count, kept.Concat(newLines).ToList(), span);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// hide/show lists that turn <paramref name="previous"/> into <paramref name="current"/> when applied
        /// hide-then-show; falls back to <c>hide=*</c> + everything when the order wouldn't match.
        /// </summary>
        private static (List<WalkthroughTarget> Hide, List<WalkthroughTarget> Show) Diff(IReadOnlyList<WalkthroughTarget> previous, IReadOnlyList<WalkthroughTarget> current)
        {
            var currentAll = current.Any(t => t.Kind == WalkthroughTargetKinds.All);
            var previousAll = previous.Any(t => t.Kind == WalkthroughTargetKinds.All);
            if (currentAll)
            {
                return previousAll && previous.Count == 1 && current.Count == 1
                    ? (new List<WalkthroughTarget>(), new List<WalkthroughTarget>())
                    : (new List<WalkthroughTarget>(), new List<WalkthroughTarget> { WalkthroughTarget.Everything });
            }

            var currentSet = new HashSet<WalkthroughTarget>(current);
            var previousSet = new HashSet<WalkthroughTarget>(previous);
            var hide = previous.Where(t => !currentSet.Contains(t)).Distinct().ToList();
            var show = current.Where(t => !previousSet.Contains(t)).Distinct().ToList();

            var replay = previous.Where(t => !hide.Contains(t)).Concat(show).ToList();
            if (previousAll || !replay.SequenceEqual(current))
            {
                var all = current.Distinct().ToList();
                return (previous.Count == 0 ? new List<WalkthroughTarget>() : new List<WalkthroughTarget> { WalkthroughTarget.Everything }, all);
            }
            return (hide, show);
        }

        private static void AppendNotes(List<string> lines, string? notes)
        {
            if (string.IsNullOrWhiteSpace(notes)) return;
            foreach (var raw in notes.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var text = raw.Trim();
                lines.Add(text.Length == 0 ? Indent + "%% @note" : Indent + "%% @note " + text);
            }
        }

        private static string TargetList(IEnumerable<WalkthroughTarget> targets)
        {
            var value = string.Join(",", targets.Select(t => t.ToToken()));
            return NeedsQuotes(value) ? Quote(value) : value;
        }

        private static bool NeedsQuotes(string value) => value.Length == 0 || value.Any(c => char.IsWhiteSpace(c) || c == '"' || c == '\\');

        private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static string OneLine(string? text) =>
            string.IsNullOrWhiteSpace(text) ? string.Empty : string.Join(" ", text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }
}
