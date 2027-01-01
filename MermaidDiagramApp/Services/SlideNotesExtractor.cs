using System;
using System.Collections.Generic;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Speaker notes written as HTML comments in slide Markdown (spec C14): <c>&lt;!-- notes: … --&gt;</c>
    /// (single or multi-line, <c>notes</c> case-insensitive). Comments inside code fences are ignored;
    /// several comments are joined with a blank line; line endings become <c>\n</c>; the result is capped
    /// at <see cref="MaxNotesLength"/> characters. The comments are invisible in today's render, so
    /// existing decks look the same. Pure; never throws.
    /// </summary>
    public static class SlideNotesExtractor
    {
        public const int MaxNotesLength = 2000;
        public const int MaxInputLength = 2_000_000;

        private const string Open = "<!--";
        private const string Close = "-->";
        private const string Keyword = "notes:";

        /// <summary>The slide's explicit notes, or null when it has none.</summary>
        public static string? Extract(string? markdown)
        {
            try
            {
                var parts = new List<string>();
                foreach (var (_, _, body) in FindComments(markdown))
                {
                    var text = NormalizeBody(body);
                    if (text.Length > 0) parts.Add(text);
                }
                if (parts.Count == 0) return null;
                var joined = string.Join("\n\n", parts);
                if (joined.Length > MaxNotesLength)
                {
                    var cut = MaxNotesLength - 1;
                    if (char.IsHighSurrogate(joined[cut - 1])) cut--;
                    joined = joined.Substring(0, cut).TrimEnd() + "…";
                }
                return joined;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>True when the Markdown has at least one non-empty notes comment.</summary>
        public static bool HasNotes(string? markdown) => Extract(markdown) != null;

        /// <summary>The Markdown without its notes comments (other text, including other comments, unchanged).</summary>
        public static string Strip(string? markdown)
        {
            if (string.IsNullOrEmpty(markdown)) return string.Empty;
            try
            {
                var text = Normalize(markdown);
                var sb = new StringBuilder(text.Length);
                var position = 0;
                foreach (var (start, end, _) in FindComments(markdown))
                {
                    sb.Append(text, position, start - position);
                    position = end;
                }
                sb.Append(text, position, text.Length - position);
                return sb.ToString();
            }
            catch (Exception)
            {
                return markdown;
            }
        }

        /// <summary>(start, end exclusive, body) of every notes comment in the normalized (<c>\n</c>) text.</summary>
        private static List<(int Start, int End, string Body)> FindComments(string? markdown)
        {
            var result = new List<(int, int, string)>();
            if (string.IsNullOrEmpty(markdown)) return result;
            var text = Normalize(markdown);
            if (text.Length > MaxInputLength) text = text.Substring(0, MaxInputLength);

            var lines = MarkdownFenceScanner.SplitLines(text);
            var inFence = MarkdownFenceScanner.IsInsideFence(lines);
            var lineStarts = new int[lines.Length];
            var offset = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                lineStarts[i] = offset;
                offset += lines[i].Length + 1;
            }

            var line = 0;
            var position = 0;
            while (position < text.Length)
            {
                var open = text.IndexOf(Open, position, StringComparison.Ordinal);
                if (open < 0) break;
                while (line + 1 < lines.Length && lineStarts[line + 1] <= open) line++;
                var close = text.IndexOf(Close, open + Open.Length, StringComparison.Ordinal);
                if (close < 0) break; // unterminated comment

                var end = close + Close.Length;
                if (!inFence[line] && !IsInsideInlineCode(lines[line], open - lineStarts[line]))
                {
                    var inner = text.Substring(open + Open.Length, close - open - Open.Length);
                    var trimmed = inner.TrimStart();
                    if (trimmed.StartsWith(Keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add((open, end, trimmed.Substring(Keyword.Length)));
                    }
                }
                position = end;
            }
            return result;
        }

        /// <summary>True when an odd number of backticks precede <paramref name="column"/> on the line (inline code).</summary>
        private static bool IsInsideInlineCode(string line, int column)
        {
            var count = 0;
            for (var i = 0; i < column && i < line.Length; i++)
            {
                if (line[i] == '`') count++;
            }
            return count % 2 == 1;
        }

        /// <summary>Trims each line's trailing space and the block's surrounding blank lines; keeps inner blank lines (collapsed to one).</summary>
        private static string NormalizeBody(string body)
        {
            var lines = body.Split('\n');
            var output = new List<string>();
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0)
                {
                    if (output.Count > 0 && output[^1].Length > 0) output.Add(string.Empty);
                    continue;
                }
                output.Add(line);
            }
            while (output.Count > 0 && output[^1].Length == 0) output.RemoveAt(output.Count - 1);
            return string.Join("\n", output);
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
    }
}
