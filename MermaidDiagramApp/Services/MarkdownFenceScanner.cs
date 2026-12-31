using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A fenced code block found by <see cref="MarkdownFenceScanner"/>. Line numbers are 1-based.
    /// <paramref name="CloseLine"/> is null for an unclosed fence, which runs to the end of the
    /// document as in CommonMark. <paramref name="ContentLines"/> have the opening fence's
    /// indentation (up to 3 spaces) removed.
    /// </summary>
    internal sealed record FencedBlock(
        int OpenLine,
        int? CloseLine,
        char FenceChar,
        int FenceLength,
        int Indent,
        string Info,
        string Language,
        IReadOnlyList<string> ContentLines)
    {
        /// <summary>1-based line of the first content line (the line after the opening fence).</summary>
        public int ContentStartLine => OpenLine + 1;

        /// <summary>1-based line of the last content line; less than <see cref="ContentStartLine"/> for an empty block.</summary>
        public int ContentEndLine => OpenLine + ContentLines.Count;

        /// <summary>1-based last line that belongs to the block (the closing fence, or the last content line).</summary>
        public int EndLine => CloseLine ?? ContentEndLine;

        public bool IsClosed => CloseLine.HasValue;

        public bool IsMermaid => string.Equals(Language, "mermaid", StringComparison.OrdinalIgnoreCase);

        /// <summary>The block content joined with \n.</summary>
        public string Content => string.Join("\n", ContentLines);
    }

    /// <summary>
    /// CommonMark-style fenced code block detection shared by the Diagram Inspector locator, the
    /// Diagram Index and the slide splitter: ``` or ~~~ fences of 3+ characters indented by at most
    /// 3 spaces; the closing fence uses the same character, is at least as long and has no info
    /// string; backtick fences can't carry backticks in their info string.
    /// </summary>
    internal static class MarkdownFenceScanner
    {
        private static readonly Regex FenceOpen = new(@"^(?<indent> {0,3})(?<fence>`{3,}|~{3,})(?<info>.*)$", RegexOptions.Compiled);

        /// <summary>Splits on CRLF, LF or CR (a trailing newline yields a final empty line).</summary>
        public static string[] SplitLines(string? text) =>
            (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        /// <summary>Every top-level fenced block of <paramref name="text"/>, in document order.</summary>
        public static IReadOnlyList<FencedBlock> Scan(string? text) => Scan(SplitLines(text));

        /// <summary>Every top-level fenced block of <paramref name="lines"/>, in document order.</summary>
        public static IReadOnlyList<FencedBlock> Scan(IReadOnlyList<string> lines)
        {
            var blocks = new List<FencedBlock>();
            if (lines == null) return blocks;

            for (var i = 0; i < lines.Count; i++)
            {
                if (!TryMatchOpen(lines[i], out var fenceChar, out var fenceLength, out var indent, out var info)) continue;

                var content = new List<string>();
                int? close = null;
                var end = i + 1;
                for (; end < lines.Count; end++)
                {
                    if (IsClosingFence(lines[end], fenceChar, fenceLength))
                    {
                        close = end + 1;
                        break;
                    }
                    content.Add(RemoveIndent(lines[end], indent));
                }

                var language = info.Split(new[] { ' ', '\t', '{' }, 2)[0];
                blocks.Add(new FencedBlock(i + 1, close, fenceChar, fenceLength, indent, info, language, content));
                i = end;
            }

            return blocks;
        }

        /// <summary>
        /// One flag per line: true when the line is an opening fence, inside a fenced block or its
        /// closing fence. Used to ignore separators, headings and front matter inside code.
        /// </summary>
        public static bool[] IsInsideFence(IReadOnlyList<string> lines)
        {
            var mask = new bool[lines?.Count ?? 0];
            if (lines == null) return mask;

            foreach (var block in Scan(lines))
            {
                for (var line = block.OpenLine; line <= block.EndLine && line <= mask.Length; line++)
                {
                    mask[line - 1] = true;
                }
            }
            return mask;
        }

        /// <summary>True when <paramref name="line"/> opens a fenced code block.</summary>
        public static bool TryMatchOpen(string? line, out char fenceChar, out int fenceLength, out int indent, out string info)
        {
            fenceChar = '\0';
            fenceLength = 0;
            indent = 0;
            info = string.Empty;
            if (string.IsNullOrEmpty(line)) return false;

            var match = FenceOpen.Match(line);
            if (!match.Success) return false;

            var fence = match.Groups["fence"].Value;
            var infoText = match.Groups["info"].Value.Trim();
            if (fence[0] == '`' && infoText.Contains('`')) return false;

            fenceChar = fence[0];
            fenceLength = fence.Length;
            indent = match.Groups["indent"].Length;
            info = infoText;
            return true;
        }

        /// <summary>True when <paramref name="line"/> closes a fence of <paramref name="fenceChar"/> × <paramref name="fenceLength"/>.</summary>
        public static bool IsClosingFence(string? line, char fenceChar, int fenceLength)
        {
            if (line == null) return false;
            var trimmed = line.TrimStart(' ');
            if (line.Length - trimmed.Length > 3) return false;
            trimmed = trimmed.TrimEnd();
            return trimmed.Length >= fenceLength && trimmed.All(c => c == fenceChar);
        }

        private static string RemoveIndent(string line, int indent)
        {
            var remove = 0;
            while (remove < indent && remove < line.Length && line[remove] == ' ') remove++;
            return line.Substring(remove);
        }
    }
}
