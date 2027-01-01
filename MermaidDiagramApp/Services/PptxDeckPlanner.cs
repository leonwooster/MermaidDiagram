using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One planned PowerPoint slide: a single diagram to render. <paramref name="Index"/> is the
    /// 0-based position in the deck (excluding the title slide) and the key for rendered PNGs in
    /// <see cref="PptxDeckPlanner.ToDeckContent"/>; <paramref name="SourceSlideIndex"/> is the
    /// <see cref="Slide.Index"/> it came from.
    /// </summary>
    public sealed record PptxPlannedSlide(
        int Index,
        int SourceSlideIndex,
        string Title,
        string MermaidCode,
        string? Notes,
        string AltText);

    /// <summary>The deck to build: its title and one slide per diagram, in document order.</summary>
    public sealed record PptxDeckPlan(string Title, IReadOnlyList<PptxPlannedSlide> Slides)
    {
        public bool IsEmpty => Slides.Count == 0;
    }

    /// <summary>
    /// Pure planning for the .pptx export: the document is split with
    /// <see cref="SlideSplitter.Split"/> in diagrams-only mode, and every diagram becomes its own
    /// slide (a source slide with two diagrams yields "Title (1/2)" and "Title (2/2)"). Speaker
    /// notes are the slide's prose as plain text; a diagram's <c>accDescr</c> is used when there is
    /// no prose.
    /// </summary>
    public static class PptxDeckPlanner
    {
        public const int MaxNotesLength = 2000;
        public const string DefaultDeckTitle = "Presentation";

        private static readonly Regex AtxHeading = new(@"^ {0,3}(?<level>#{1,6})(?:[ \t]+(?<text>.*?))?(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex AccTitle = new(@"^\s*accTitle\s*:\s*(?<value>.+?)\s*$", RegexOptions.Compiled);
        private static readonly Regex AccDescrLine = new(@"^\s*accDescr\s*:\s*(?<value>.+?)\s*$", RegexOptions.Compiled);
        private static readonly Regex AccDescrBlockOpen = new(@"^\s*accDescr\s*\{(?<rest>.*)$", RegexOptions.Compiled);
        private static readonly Regex FrontMatterTitle = new(@"^title\s*:\s*(?<value>.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex Image = new(@"!\[(?<text>[^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
        private static readonly Regex Link = new(@"\[(?<text>[^\]]*)\](?:\([^)]*\)|\[[^\]]*\])", RegexOptions.Compiled);
        private static readonly Regex AutoLink = new(@"<(?<url>(?:https?|mailto):[^>\s]+)>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HtmlTag = new(@"</?[A-Za-z][^>]*>", RegexOptions.Compiled);
        private static readonly Regex InlineCode = new(@"`+(?<code>[^`]+?)`+", RegexOptions.Compiled);
        private static readonly Regex Strong = new(@"(\*\*|__)(?<text>\S(?:.*?\S)?)\1", RegexOptions.Compiled);
        private static readonly Regex Emphasis = new(@"(?<![\w*])([*_])(?<text>\S(?:.*?\S)?)\1(?![\w*])", RegexOptions.Compiled);
        private static readonly Regex Strike = new(@"~~(?<text>.+?)~~", RegexOptions.Compiled);
        private static readonly Regex ListMarker = new(@"^(?<indent>\s*)(?:[-*+]|\d+[.)])\s+(?:\[[ xX]\]\s+)?", RegexOptions.Compiled);
        private static readonly Regex Blockquote = new(@"^\s{0,3}(?:>\s?)+", RegexOptions.Compiled);
        private static readonly Regex ThematicBreak = new(@"^\s{0,3}(?:(?:-\s*){3,}|(?:\*\s*){3,}|(?:_\s*){3,})$", RegexOptions.Compiled);
        private static readonly Regex LinkDefinition = new(@"^\s{0,3}\[[^\]]+\]:\s*\S+", RegexOptions.Compiled);
        private static readonly Regex EscapedChar = new(@"\\([\\`*_{}\[\]()#+\-.!|>~<])", RegexOptions.Compiled);
        private static readonly Regex ProtectedMarker = new("\u0001(\\d+)\u0002", RegexOptions.Compiled);
        private static readonly Regex TableSeparator = new(@"^\s*\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)*\|?\s*$", RegexOptions.Compiled);

        /// <summary>
        /// Plans the deck for <paramref name="text"/>. The deck title is the front-matter title,
        /// else <paramref name="fallbackTitle"/> (the file stem), else "Presentation". A slide's
        /// title is its heading, else the diagram's <c>accTitle</c>, else "Diagram N"; a Mermaid
        /// file uses its <c>accTitle</c> / front-matter title, else the fallback title.
        /// </summary>
        public static PptxDeckPlan Plan(string? text, ContentType type, string fallbackTitle) =>
            Plan(SlideSplitter.Split(text, type, diagramsOnly: true), type == ContentType.Mermaid, fallbackTitle);

        /// <summary>Plans an already split deck (one output slide per diagram of each slide).</summary>
        internal static PptxDeckPlan Plan(SlideDeck deck, bool isMermaidFile, string? fallbackTitle)
        {
            var deckTitle = FirstNonBlank(deck.Title, fallbackTitle, DefaultDeckTitle)!;

            var slides = new List<PptxPlannedSlide>();
            foreach (var slide in deck.Slides)
            {
                var lines = MarkdownFenceScanner.SplitLines(slide.Markdown);
                var diagrams = MarkdownFenceScanner.Scan(lines)
                    .Where(b => b.IsMermaid)
                    .Select(b => b.Content.Trim('\n', '\r'))
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .ToList();
                if (diagrams.Count == 0) continue;

                var heading = isMermaidFile ? null : FindHeading(lines, out _);
                var prose = isMermaidFile ? string.Empty : !string.IsNullOrWhiteSpace(slide.Notes) ? Truncate(slide.Notes!) : ExtractNotes(slide.Markdown);

                for (var i = 0; i < diagrams.Count; i++)
                {
                    var code = diagrams[i];
                    var accTitle = FindAccTitle(code);
                    var accDescr = FindAccDescr(code);
                    var number = slides.Count + 1;

                    var baseTitle = isMermaidFile
                        ? FirstNonBlank(accTitle, deck.Title, fallbackTitle, $"Diagram {number}")!
                        : FirstNonBlank(heading, accTitle, $"Diagram {number}")!;
                    var title = diagrams.Count > 1 ? $"{baseTitle} ({i + 1}/{diagrams.Count})" : baseTitle;

                    var notes = prose.Length > 0 ? prose : Truncate(accDescr ?? string.Empty);
                    var alt = FirstNonBlank(accDescr, accTitle, $"Diagram: {title}")!;
                    slides.Add(new PptxPlannedSlide(slides.Count, slide.Index, title, code,
                        notes.Length == 0 ? null : notes, OneLine(alt)));
                }
            }

            return new PptxDeckPlan(deckTitle, slides);
        }

        /// <summary>
        /// The builder input for <paramref name="plan"/>: <paramref name="pngs"/> maps
        /// <see cref="PptxPlannedSlide.Index"/> to the rendered PNG; a missing / empty entry gives a
        /// slide with the fallback text. Pixel sizes come from the PNG header.
        /// </summary>
        public static PptxDeckContent ToDeckContent(PptxDeckPlan plan, IReadOnlyDictionary<int, byte[]>? pngs, string? subtitle = null, string? author = null)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            var slides = new List<PptxSlideContent>();
            foreach (var planned in plan.Slides)
            {
                byte[]? png = null;
                if (pngs != null && pngs.TryGetValue(planned.Index, out var bytes) && bytes is { Length: > 0 }) png = bytes;
                var width = 0;
                var height = 0;
                if (png != null && !PngInfo.TryReadSize(png, out width, out height))
                {
                    width = 0;
                    height = 0;
                }

                slides.Add(new PptxSlideContent(planned.Title, png, width, height)
                {
                    Notes = planned.Notes,
                    AltText = planned.AltText,
                    FallbackText = png == null ? PptxDeckBuilderService.DefaultFallbackText : null
                });
            }

            return new PptxDeckContent(plan.Title, slides) { Subtitle = subtitle, Author = author };
        }

        #region Notes

        /// <summary>
        /// Plain-text speaker notes for a slide's Markdown: code fences, the title heading, HTML tags,
        /// thematic breaks and link definitions removed; other headings, emphasis, links, images and
        /// inline code reduced to their text; list items as "• item". At most
        /// <see cref="MaxNotesLength"/> characters (cut at a word boundary with "…"). v2.0: when the
        /// Markdown has <c>&lt;!-- notes: … --&gt;</c> comments (<see cref="SlideNotesExtractor"/>), those are used instead.
        /// </summary>
        public static string ExtractNotes(string? markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;

            // v2.0: explicit <!-- notes: … --> comments win over the prose
            var explicitNotes = SlideNotesExtractor.Extract(markdown);
            if (explicitNotes != null) return Truncate(explicitNotes);

            var lines = MarkdownFenceScanner.SplitLines(markdown);
            var inFence = MarkdownFenceScanner.IsInsideFence(lines);
            FindHeading(lines, out var titleLine);

            var output = new List<string>();
            for (var i = 0; i < lines.Length; i++)
            {
                if (inFence[i] || i == titleLine) continue;

                var line = lines[i];
                if (ThematicBreak.IsMatch(line) || LinkDefinition.IsMatch(line) || TableSeparator.IsMatch(line)) continue;

                var heading = AtxHeading.Match(line);
                if (heading.Success)
                {
                    line = heading.Groups["text"].Value;
                }
                else
                {
                    line = Blockquote.Replace(line, string.Empty);
                    line = ListMarker.Replace(line, m => m.Groups["indent"].Value + "• ");
                }

                line = StripInline(line).Trim();
                if (line.Length == 0)
                {
                    if (output.Count > 0 && output[^1].Length > 0) output.Add(string.Empty);
                    continue;
                }
                output.Add(line);
            }

            while (output.Count > 0 && output[^1].Length == 0) output.RemoveAt(output.Count - 1);
            return Truncate(string.Join("\n", output));
        }

        private static string StripInline(string line)
        {
            var protectedText = new List<string>();
            string Protect(string value)
            {
                protectedText.Add(value);
                return "\u0001" + (protectedText.Count - 1) + "\u0002";
            }

            // Code spans and backslash escapes are literal text: keep them away from the emphasis rules
            line = InlineCode.Replace(line, m => Protect(m.Groups["code"].Value.Trim()));
            line = EscapedChar.Replace(line, m => Protect(m.Groups[1].Value));
            line = Image.Replace(line, m => m.Groups["text"].Value);
            line = Link.Replace(line, m => m.Groups["text"].Value);
            line = AutoLink.Replace(line, m => m.Groups["url"].Value);
            line = HtmlTag.Replace(line, string.Empty);
            line = Strong.Replace(line, m => m.Groups["text"].Value);
            line = Emphasis.Replace(line, m => m.Groups["text"].Value);
            line = Strike.Replace(line, m => m.Groups["text"].Value);
            line = line.Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&amp;", "&");
            return ProtectedMarker.Replace(line, m => protectedText[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]);
        }

        private static string Truncate(string text)
        {
            text = text.Trim();
            if (text.Length <= MaxNotesLength) return text;

            var cut = text.Substring(0, MaxNotesLength - 1);
            var space = cut.LastIndexOfAny(new[] { ' ', '\n' });
            if (space > MaxNotesLength / 2) cut = cut.Substring(0, space);
            return cut.TrimEnd() + "…";
        }

        #endregion

        #region Diagram metadata

        /// <summary>The first ATX heading outside fences (and its line index), or null.</summary>
        private static string? FindHeading(string[] lines, out int lineIndex)
        {
            lineIndex = -1;
            var inFence = MarkdownFenceScanner.IsInsideFence(lines);
            for (var i = 0; i < lines.Length; i++)
            {
                if (inFence[i]) continue;
                var match = AtxHeading.Match(lines[i]);
                if (!match.Success) continue;
                var text = StripInline(match.Groups["text"].Value).Trim();
                if (text.Length == 0) continue;
                lineIndex = i;
                return text;
            }
            return null;
        }

        /// <summary>The diagram's <c>accTitle:</c> value, or its Mermaid front-matter <c>title:</c>, or null.</summary>
        internal static string? FindAccTitle(string? code)
        {
            var lines = MarkdownFenceScanner.SplitLines(code);
            foreach (var line in lines)
            {
                var match = AccTitle.Match(line);
                if (match.Success) return OneLine(match.Groups["value"].Value);
            }
            return FindFrontMatterTitle(lines);
        }

        /// <summary>The diagram's <c>accDescr:</c> line or <c>accDescr { … }</c> block text, or null.</summary>
        internal static string? FindAccDescr(string? code)
        {
            var lines = MarkdownFenceScanner.SplitLines(code);
            for (var i = 0; i < lines.Length; i++)
            {
                var single = AccDescrLine.Match(lines[i]);
                if (single.Success) return single.Groups["value"].Value.Trim();

                var block = AccDescrBlockOpen.Match(lines[i]);
                if (!block.Success) continue;

                var builder = new StringBuilder();
                var rest = block.Groups["rest"].Value;
                for (var j = i; j < lines.Length; j++)
                {
                    var part = j == i ? rest : lines[j];
                    var close = part.IndexOf('}');
                    if (close >= 0)
                    {
                        builder.Append(part, 0, close).Append('\n');
                        break;
                    }
                    builder.Append(part).Append('\n');
                }
                var text = string.Join("\n", builder.ToString().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
                return text.Length == 0 ? null : text;
            }
            return null;
        }

        private static string? FindFrontMatterTitle(string[] lines)
        {
            if (lines.Length < 2 || lines[0].Trim() != "---") return null;
            for (var i = 1; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed == "---" || trimmed == "...") return null;
                // Only top-level keys (not nested config such as "  title:" under another key)
                if (lines[i].Length > 0 && char.IsWhiteSpace(lines[i][0])) continue;
                var match = FrontMatterTitle.Match(trimmed);
                if (!match.Success) continue;
                var value = match.Groups["value"].Value.Trim();
                if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                {
                    value = value.Substring(1, value.Length - 2);
                }
                return value.Length == 0 ? null : OneLine(value);
            }
            return null;
        }

        private static string OneLine(string text) => Regex.Replace(text.Replace('\r', ' ').Replace('\n', ' '), @"\s{2,}", " ").Trim();

        private static string? FirstNonBlank(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

        #endregion
    }
}
