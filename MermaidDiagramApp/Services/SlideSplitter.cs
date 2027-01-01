using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>How a document was cut into slides.</summary>
    public enum SlideSplitMode
    {
        /// <summary>At <c>---</c> separator lines (outside front matter and code fences).</summary>
        Separators,

        /// <summary>One slide per Mermaid diagram (with its heading and paragraphs), plus title / closing slides.</summary>
        Diagrams,

        /// <summary>Before each H1 / H2 heading (no separators and no diagrams).</summary>
        Headings,

        /// <summary>The whole document is one slide.</summary>
        Single
    }

    /// <summary>
    /// One slide: its Markdown and where it came from. <paramref name="StartLine"/> and
    /// <paramref name="EndLine"/> are 1-based, inclusive lines of the original document (so the
    /// caret line can be mapped to a slide); <paramref name="Index"/> is 0-based.
    /// </summary>
    public sealed record Slide(int Index, string Markdown, int StartLine, int EndLine, string Title)
    {
        /// <summary>Number of Mermaid fences on the slide.</summary>
        public int DiagramCount { get; init; }

        /// <summary>Speaker notes from <c>&lt;!-- notes: … --&gt;</c> comments (see <see cref="SlideNotesExtractor"/>); null when none.</summary>
        public string? Notes { get; init; }
    }

    /// <summary>The slides of a document, in order, and the deck title from front matter (if any).</summary>
    public sealed record SlideDeck(string? Title, SlideSplitMode Mode, IReadOnlyList<Slide> Slides)
    {
        public int Count => Slides.Count;

        public bool IsEmpty => Slides.Count == 0;
    }

    /// <summary>
    /// Pure slide splitting for Presentation Mode and the HTML slide deck export: YAML front matter
    /// is removed (its <c>title:</c> becomes the deck title), <c>---</c> lines split slides unless
    /// they are inside a code fence or are a setext heading underline, and documents without
    /// separators fall back to one slide per diagram, per H1/H2 heading, or a single slide.
    /// </summary>
    public static class SlideSplitter
    {
        private static readonly Regex Separator = new(@"^ {0,3}-{3,}\s*$", RegexOptions.Compiled);
        private static readonly Regex AtxHeading = new(@"^ {0,3}(?<level>#{1,6})(?:[ \t]+(?<text>.*?))?(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex FrontMatterTitle = new(@"^title\s*:\s*(?<value>.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Splits <paramref name="text"/> into slides. <see cref="ContentType.Mermaid"/> (a .mmd file)
        /// is always one slide with the diagram wrapped in a <c>```mermaid</c> fence.
        /// <paramref name="diagramsOnly"/> forces one slide per diagram (with its heading and
        /// paragraphs) and no title / closing slides; without diagrams the deck is empty.
        /// </summary>
        public static SlideDeck Split(string? text, ContentType contentType, bool diagramsOnly = false)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            var bodyStart = SkipFrontMatter(lines, out var deckTitle);

            if (contentType == ContentType.Mermaid)
            {
                return SplitMermaidFile(text ?? string.Empty, lines, deckTitle);
            }

            var body = lines.Skip(bodyStart).ToArray();
            var inFence = MarkdownFenceScanner.IsInsideFence(body);
            var mermaidBlocks = MarkdownFenceScanner.Scan(body).Where(b => b.IsMermaid).ToList();

            if (!diagramsOnly)
            {
                var separators = FindSeparators(body, inFence);
                if (separators.Count > 0)
                {
                    var ranges = new List<(int Start, int End)>();
                    var start = 0;
                    foreach (var separator in separators)
                    {
                        ranges.Add((start, separator - 1));
                        start = separator + 1;
                    }
                    ranges.Add((start, body.Length - 1));
                    return Build(deckTitle, SlideSplitMode.Separators, body, bodyStart, ranges);
                }
            }

            if (mermaidBlocks.Count > 0 || diagramsOnly)
            {
                return Build(deckTitle, SlideSplitMode.Diagrams, body, bodyStart,
                    DiagramRanges(body, inFence, mermaidBlocks, diagramsOnly));
            }

            var headings = Enumerable.Range(0, body.Length)
                .Where(i => !inFence[i] && IsTopHeading(body[i]))
                .ToList();
            if (headings.Count >= 2)
            {
                var ranges = new List<(int Start, int End)>();
                if (headings[0] > 0) ranges.Add((0, headings[0] - 1));
                for (var i = 0; i < headings.Count; i++)
                {
                    ranges.Add((headings[i], i + 1 < headings.Count ? headings[i + 1] - 1 : body.Length - 1));
                }
                return Build(deckTitle, SlideSplitMode.Headings, body, bodyStart, ranges);
            }

            return Build(deckTitle, SlideSplitMode.Single, body, bodyStart, new List<(int, int)> { (0, body.Length - 1) });
        }

        /// <summary>
        /// The slide containing 1-based <paramref name="line"/> (for "Present from Current Slide").
        /// Lines between slides (separators, blank gaps, front matter) belong to the next slide;
        /// lines after the last slide to the last one. -1 for an empty deck.
        /// </summary>
        public static int FindSlideForLine(SlideDeck deck, int line)
        {
            if (deck == null || deck.Slides.Count == 0) return -1;
            for (var i = 0; i < deck.Slides.Count; i++)
            {
                if (line <= deck.Slides[i].EndLine) return i;
            }
            return deck.Slides.Count - 1;
        }

        #region Steps

        /// <summary>Index of the first body line; front matter needs <c>---</c> on line 1 and a closing <c>---</c> / <c>...</c>.</summary>
        private static int SkipFrontMatter(string[] lines, out string? title)
        {
            title = null;
            if (lines.Length < 2 || lines[0].TrimEnd() != "---") return 0;

            for (var i = 1; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimEnd();
                if (trimmed != "---" && trimmed != "...") continue;

                for (var j = 1; j < i; j++)
                {
                    var match = FrontMatterTitle.Match(lines[j].Trim());
                    if (!match.Success) continue;
                    var value = match.Groups["value"].Value.Trim();
                    if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                    {
                        value = value.Substring(1, value.Length - 2);
                    }
                    title = value.Length == 0 ? null : value;
                    break;
                }
                return i + 1;
            }
            return 0;
        }

        /// <summary>Separator lines (body indexes): dashes only, outside fences, after a blank line or at the body start.</summary>
        private static List<int> FindSeparators(string[] body, bool[] inFence)
        {
            var result = new List<int>();
            for (var i = 0; i < body.Length; i++)
            {
                if (inFence[i] || !Separator.IsMatch(body[i])) continue;
                // A --- directly under a text line is a setext H2 underline, not a separator
                if (i == 0 || string.IsNullOrWhiteSpace(body[i - 1])) result.Add(i);
            }
            return result;
        }

        /// <summary>
        /// One range per diagram: from its context (nearest preceding heading, else the paragraph
        /// right above it, never before the previous diagram's fence) through its closing fence.
        /// Content between a diagram and the next context stays on the earlier slide; content
        /// before the first context / after the last diagram becomes title / closing slides.
        /// </summary>
        private static List<(int Start, int End)> DiagramRanges(string[] body, bool[] inFence, IReadOnlyList<FencedBlock> blocks, bool diagramsOnly)
        {
            var ranges = new List<(int Start, int End)>();
            if (blocks.Count == 0) return ranges;

            var contextStarts = new List<int>();
            var fenceEnds = new List<int>();
            var previousEnd = -1;
            foreach (var block in blocks)
            {
                var open = block.OpenLine - 1;
                var end = System.Math.Min(block.EndLine, body.Length) - 1;
                contextStarts.Add(FindContextStart(body, inFence, open, previousEnd));
                fenceEnds.Add(end);
                previousEnd = end;
            }

            if (!diagramsOnly && contextStarts[0] > 0) ranges.Add((0, contextStarts[0] - 1));
            for (var i = 0; i < blocks.Count; i++)
            {
                var end = diagramsOnly || i == blocks.Count - 1 ? fenceEnds[i] : contextStarts[i + 1] - 1;
                ranges.Add((contextStarts[i], end));
            }
            if (!diagramsOnly && fenceEnds[^1] < body.Length - 1) ranges.Add((fenceEnds[^1] + 1, body.Length - 1));
            return ranges;
        }

        private static int FindContextStart(string[] body, bool[] inFence, int open, int previousEnd)
        {
            for (var i = open - 1; i > previousEnd; i--)
            {
                if (!inFence[i] && AtxHeading.IsMatch(body[i])) return i;
            }

            // No heading: the paragraph directly above the fence (if any)
            var line = open - 1;
            while (line > previousEnd && string.IsNullOrWhiteSpace(body[line])) line--;
            if (line <= previousEnd || inFence[line]) return open;
            while (line - 1 > previousEnd && !inFence[line - 1] && !string.IsNullOrWhiteSpace(body[line - 1])) line--;
            return line;
        }

        private static SlideDeck Build(string? deckTitle, SlideSplitMode mode, string[] body, int bodyStart, List<(int Start, int End)> ranges)
        {
            var slides = new List<Slide>();
            foreach (var (rangeStart, rangeEnd) in ranges)
            {
                var start = rangeStart;
                var end = System.Math.Min(rangeEnd, body.Length - 1);
                while (start <= end && string.IsNullOrWhiteSpace(body[start])) start++;
                while (end >= start && string.IsNullOrWhiteSpace(body[end])) end--;
                if (start > end) continue; // empty or whitespace-only slide

                var slideLines = body.Skip(start).Take(end - start + 1).ToArray();
                var index = slides.Count;
                slides.Add(new Slide(
                    index,
                    string.Join("\n", slideLines),
                    bodyStart + start + 1,
                    bodyStart + end + 1,
                    FindTitle(slideLines) ?? $"Slide {index + 1}")
                {
                    DiagramCount = MarkdownFenceScanner.Scan(slideLines).Count(b => b.IsMermaid),
                    Notes = SlideNotesExtractor.Extract(string.Join("\n", slideLines))
                });
            }
            return new SlideDeck(deckTitle, mode, slides);
        }

        private static SlideDeck SplitMermaidFile(string text, string[] lines, string? deckTitle)
        {
            var code = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            if (string.IsNullOrWhiteSpace(code)) return new SlideDeck(deckTitle, SlideSplitMode.Single, Array.Empty<Slide>());

            // A fence longer than any backtick run at the start of a line can't be closed early
            var longest = code.Split('\n')
                .Select(line => line.TrimStart(' ').TakeWhile(c => c == '`').Count())
                .DefaultIfEmpty(0)
                .Max();
            var fence = new string('`', System.Math.Max(3, longest + 1));
            var slide = new Slide(0, $"{fence}mermaid\n{code}\n{fence}", 1, System.Math.Max(1, lines.Length), deckTitle ?? "Slide 1")
            {
                DiagramCount = 1
            };
            return new SlideDeck(deckTitle, SlideSplitMode.Single, new[] { slide });
        }

        /// <summary>The first ATX heading outside fences (closing #s removed), or null.</summary>
        private static string? FindTitle(string[] slideLines)
        {
            var inFence = MarkdownFenceScanner.IsInsideFence(slideLines);
            for (var i = 0; i < slideLines.Length; i++)
            {
                if (inFence[i]) continue;
                var match = AtxHeading.Match(slideLines[i]);
                if (!match.Success) continue;
                var title = match.Groups["text"].Value.Trim();
                if (title.Length > 0) return title;
            }
            return null;
        }

        private static bool IsTopHeading(string line)
        {
            var match = AtxHeading.Match(line);
            return match.Success && match.Groups["level"].Length <= 2;
        }

        #endregion
    }
}
