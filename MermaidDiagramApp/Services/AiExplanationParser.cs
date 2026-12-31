using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Splits an Explain-mode answer into <see cref="AiExplanation"/> sections (spec §3.1.5):
    /// Markdown headings (case-insensitive) "overview", "key components"/"components",
    /// "flow"/"relationships" and "notes"; bullets are lines starting with <c>-</c>, <c>*</c>,
    /// <c>+</c> or <c>1.</c>. Without recognized headings the whole text is the overview. Pure; never throws.
    /// </summary>
    public static class AiExplanationParser
    {
        public const int MaxItems = 50;
        public const int MaxItemChars = 500;

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
        private static readonly Regex Heading = new(@"^\s{0,3}#{1,6}\s+(?<title>.+?)\s*#*\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex Bullet = new(@"^\s*(?:[-*+]|\d{1,3}[.)])\s+(?<text>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private enum Section { None, Overview, Components, Relationships, Notes, Other }

        public static AiExplanation Parse(string? text)
        {
            var raw = Clean(text);
            try
            {
                return ParseCore(raw);
            }
            catch (RegexMatchTimeoutException)
            {
                return new AiExplanation(raw, Array.Empty<string>(), Array.Empty<string>(), null, raw);
            }
        }

        private static AiExplanation ParseCore(string raw)
        {
            var sections = new Dictionary<Section, List<string>>();
            var current = Section.None;
            var recognized = false;
            foreach (var line in raw.Split('\n'))
            {
                var heading = Heading.Match(line);
                if (heading.Success)
                {
                    current = Classify(heading.Groups["title"].Value);
                    if (current != Section.Other) recognized = true;
                    continue;
                }
                if (!sections.TryGetValue(current, out var list)) sections[current] = list = new List<string>();
                list.Add(line);
            }

            if (!recognized)
            {
                return new AiExplanation(raw, Array.Empty<string>(), Array.Empty<string>(), null, raw);
            }

            var overview = JoinParagraphs(Get(sections, Section.Overview));
            if (overview.Length == 0) overview = JoinParagraphs(Get(sections, Section.None));
            var notes = JoinParagraphs(Get(sections, Section.Notes));
            return new AiExplanation(
                overview,
                ToItems(Get(sections, Section.Components)),
                ToItems(Get(sections, Section.Relationships)),
                notes.Length > 0 ? notes : null,
                raw);
        }

        private static IReadOnlyList<string> Get(Dictionary<Section, List<string>> sections, Section section) =>
            sections.TryGetValue(section, out var list) ? list : (IReadOnlyList<string>)Array.Empty<string>();

        private static Section Classify(string title)
        {
            var t = title.Replace("*", string.Empty).Replace("_", " ").Trim().TrimEnd(':').Trim().ToLowerInvariant();
            if (t.Contains("overview") || t == "summary") return Section.Overview;
            if (t.Contains("component")) return Section.Components;
            if (t.Contains("flow") || t.Contains("relationship")) return Section.Relationships;
            if (t.StartsWith("note")) return Section.Notes;
            return Section.Other;
        }

        /// <summary>Bullets (with indented continuation lines); when there are none, each non-blank line is an item.</summary>
        private static IReadOnlyList<string> ToItems(IReadOnlyList<string> lines)
        {
            var items = new List<string>();
            var sawBullet = false;
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var bullet = Bullet.Match(line);
                if (bullet.Success)
                {
                    sawBullet = true;
                    items.Add(bullet.Groups["text"].Value.Trim());
                }
                else if (sawBullet && items.Count > 0 && char.IsWhiteSpace(line[0]))
                {
                    items[^1] = items[^1] + " " + line.Trim();
                }
                else if (!sawBullet)
                {
                    items.Add(line.Trim());
                }
            }
            return items.Take(MaxItems)
                .Select(i => i.Length > MaxItemChars ? i.Substring(0, MaxItemChars - 1).TrimEnd() + "…" : i)
                .ToList();
        }

        private static string JoinParagraphs(IReadOnlyList<string> lines)
        {
            var builder = new StringBuilder();
            var pendingBreak = false;
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    pendingBreak = builder.Length > 0;
                    continue;
                }
                if (builder.Length > 0) builder.Append(pendingBreak ? "\n\n" : " ");
                builder.Append(trimmed);
                pendingBreak = false;
            }
            return builder.ToString();
        }

        /// <summary>Line endings normalized, reasoning removed, a wrapping ```markdown fence unwrapped, trimmed.</summary>
        private static string Clean(string? text)
        {
            var cleaned = MermaidResponseExtractor.RemoveReasoning(text).Trim();
            var lines = cleaned.Split('\n');
            if (lines.Length >= 2 && MarkdownFenceScanner.TryMatchOpen(lines[0], out var fenceChar, out var length, out _, out var info)
                && (info.Length == 0 || info.StartsWith("markdown", StringComparison.OrdinalIgnoreCase) || info.StartsWith("md", StringComparison.OrdinalIgnoreCase))
                && MarkdownFenceScanner.IsClosingFence(lines[^1], fenceChar, length))
            {
                cleaned = string.Join("\n", lines.Skip(1).Take(lines.Length - 2)).Trim();
            }
            return cleaned;
        }
    }
}
