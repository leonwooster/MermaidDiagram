using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Deterministic "Clean up layout" pre-pass (spec §3.6): 4-space indentation inside blocks, one
    /// flowchart statement per line (split on <c>;</c> outside labels), spacing around flowchart links
    /// (<c>A-->B</c> → <c>A --> B</c>), trailing whitespace removed, runs of blank lines collapsed,
    /// comments (<c>%%</c> lines), front matter and <c>%%{init}%%</c> kept verbatim. Indentation-sensitive
    /// or unknown diagram types (mindmap, kanban, gantt, …) only get the whitespace clean-up. Pure,
    /// idempotent and never throws; input over <see cref="MaxChars"/> is returned unchanged.
    /// </summary>
    public static class MermaidLayoutCleanup
    {
        /// <summary>Largest input that is cleaned (larger input is returned as is).</summary>
        public const int MaxChars = 200_000;

        /// <summary>Spaces per indentation level.</summary>
        public const int IndentSize = 4;

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly HashSet<string> ReindentTypes = new(StringComparer.Ordinal)
        {
            "flowchart", "graph", "flowchart-elk", "sequenceDiagram", "classDiagram", "classDiagram-v2",
            "stateDiagram", "stateDiagram-v2", "erDiagram",
        };

        private static readonly HashSet<string> SequenceOpeners = new(StringComparer.Ordinal)
        {
            "loop", "alt", "opt", "par", "par_over", "critical", "break", "rect", "box",
        };

        private static readonly HashSet<string> SequenceMiddles = new(StringComparer.Ordinal) { "else", "and", "option" };

        private static readonly Regex DirectiveLine = new(@"^(classDef|class|style|linkStyle|click|accTitle|accDescr|title|direction)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        // Text-form links (A-- text -->B, A== text ==>B, A-. text .->B): left alone.
        private static readonly Regex TextLink = new(@"(?:--|==|-\.)\s+[^\s>\-=.]", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly string[] Arrows =
        {
            "<-->", "<==>", "-.->", "-.-", "-->", "---", "==>", "===", "--x", "--o", "~~~",
        };

        /// <summary>The cleaned text (line endings and a trailing newline follow the input).</summary>
        public static string Normalize(string? source)
        {
            if (string.IsNullOrEmpty(source)) return source ?? string.Empty;
            if (source.Length > MaxChars) return source;
            try
            {
                return NormalizeCore(source);
            }
            catch (RegexMatchTimeoutException)
            {
                return source;
            }
        }

        private static string NormalizeCore(string source)
        {
            var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var normalized = source.Replace("\r\n", "\n").Replace('\r', '\n');
            var trailingNewline = normalized.EndsWith('\n');
            var lines = normalized.Split('\n');
            var count = trailingNewline ? lines.Length - 1 : lines.Length;

            var output = new List<string>(count);
            var index = 0;

            // Leading blank lines are dropped; front matter and init directives are kept verbatim.
            while (index < count && lines[index].Trim().Length == 0) index++;
            if (index < count && lines[index].Trim() == "---")
            {
                var close = index + 1;
                while (close < count && lines[close].Trim() != "---") close++;
                if (close < count)
                {
                    for (var i = index; i <= close; i++) output.Add(lines[i].TrimEnd());
                    index = close + 1;
                }
            }

            string? type = null;
            var depth = 0;
            var inInit = false;
            for (; index < count; index++)
            {
                var raw = lines[index];
                var trimmed = raw.Trim();
                if (trimmed.Length == 0)
                {
                    if (output.Count > 0 && output[^1].Length != 0) output.Add(string.Empty);
                    continue;
                }

                if (inInit || trimmed.StartsWith("%%{", StringComparison.Ordinal))
                {
                    output.Add(raw.TrimEnd());
                    inInit = !trimmed.EndsWith("}%%", StringComparison.Ordinal);
                    continue;
                }

                if (trimmed.StartsWith("%%", StringComparison.Ordinal))
                {
                    output.Add(raw.TrimEnd()); // comments verbatim (only trailing whitespace goes)
                    continue;
                }

                if (type == null)
                {
                    type = FirstWord(trimmed);
                    output.Add(trimmed);
                    continue;
                }

                if (!ReindentTypes.Contains(type))
                {
                    output.Add(raw.TrimEnd());
                    continue;
                }

                var isFlowchart = type is "flowchart" or "graph" or "flowchart-elk";
                foreach (var statement in isFlowchart ? SplitStatements(trimmed) : new[] { trimmed })
                {
                    var text = isFlowchart ? NormalizeLinks(statement) : statement;
                    var (before, after, own) = DepthChange(type, text);
                    depth = System.Math.Max(0, depth + before);
                    var level = System.Math.Max(0, depth + own);
                    output.Add(new string(' ', IndentSize * (level + 1)) + text);
                    depth = System.Math.Max(0, depth + after);
                }
            }

            while (output.Count > 0 && output[^1].Length == 0) output.RemoveAt(output.Count - 1);
            var result = string.Join(newline, output);
            return trailingNewline ? result + newline : result;
        }

        /// <summary>(change before the line, change after it, extra offset for the line itself).</summary>
        private static (int Before, int After, int Own) DepthChange(string type, string text)
        {
            var word = FirstWord(text);
            var hasComment = text.Contains("%%", StringComparison.Ordinal);
            var code = hasComment ? text.Substring(0, text.IndexOf("%%", StringComparison.Ordinal)).TrimEnd() : text;

            switch (type)
            {
                case "flowchart":
                case "graph":
                case "flowchart-elk":
                    if (word == "subgraph") return (0, 1, 0);
                    if (word == "end" && (code.Length == 3 || code[3] == ';' || char.IsWhiteSpace(code[3]))) return (-1, 0, 0);
                    break;
                case "sequenceDiagram":
                    if (SequenceOpeners.Contains(word)) return (0, 1, 0);
                    if (SequenceMiddles.Contains(word)) return (0, 0, -1);
                    if (word == "end" && code.Trim() == "end") return (-1, 0, 0);
                    break;
                case "stateDiagram":
                case "stateDiagram-v2":
                    if (code == "end note") return (-1, 0, 0);
                    if (word == "note" && !code.Contains(':', StringComparison.Ordinal)) return (0, 1, 0);
                    break;
            }

            if (code == "}" || code.StartsWith("}", StringComparison.Ordinal) && !code.Contains('{', StringComparison.Ordinal)) return (-1, 0, 0);
            if (code.EndsWith("{", StringComparison.Ordinal)) return (0, 1, 0);
            return (0, 0, 0);
        }

        private static string FirstWord(string text)
        {
            var end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != ';' && text[end] != '{') end++;
            return text.Substring(0, end);
        }

        /// <summary>Splits a flowchart line on <c>;</c> outside quotes, shapes and <c>|link text|</c>.</summary>
        private static IEnumerable<string> SplitStatements(string line)
        {
            if (line.Contains("%%", StringComparison.Ordinal) || DirectiveLine.IsMatch(line) || !line.Contains(';', StringComparison.Ordinal))
            {
                return new[] { line };
            }

            var parts = new List<string>();
            var current = new StringBuilder();
            var depth = 0;
            var inQuote = false;
            var inPipe = false;
            foreach (var ch in line)
            {
                if (ch == '"') inQuote = !inQuote;
                else if (!inQuote)
                {
                    if (ch is '[' or '(' or '{') depth++;
                    else if (ch is ']' or ')' or '}') depth = System.Math.Max(0, depth - 1);
                    else if (ch == '|' && depth == 0) inPipe = !inPipe;
                    else if (ch == ';' && depth == 0 && !inPipe)
                    {
                        var part = current.ToString().Trim();
                        if (part.Length > 0) parts.Add(part);
                        current.Clear();
                        continue;
                    }
                }
                current.Append(ch);
            }
            var last = current.ToString().Trim();
            if (last.Length > 0) parts.Add(last);
            if (inQuote || depth != 0 || inPipe || parts.Count == 0) return new[] { line };
            return parts;
        }

        /// <summary>One space around plain link tokens outside quotes and shapes; a <c>|text|</c> label stays attached.</summary>
        private static string NormalizeLinks(string statement)
        {
            if (statement.Contains("%%", StringComparison.Ordinal) || DirectiveLine.IsMatch(statement) || FirstWord(statement) is "subgraph" or "end") return statement;
            if (TextLink.IsMatch(Skeleton(statement))) return statement;

            var builder = new StringBuilder(statement.Length + 8);
            var depth = 0;
            var inQuote = false;
            var i = 0;
            while (i < statement.Length)
            {
                var ch = statement[i];
                if (ch == '"')
                {
                    inQuote = !inQuote;
                    builder.Append(ch);
                    i++;
                    continue;
                }
                if (!inQuote)
                {
                    if (ch is '[' or '(' or '{') depth++;
                    else if (ch is ']' or ')' or '}') depth = System.Math.Max(0, depth - 1);
                    else if (depth == 0 && TryMatchArrow(statement, i, out var arrowLength))
                    {
                        var end = i + arrowLength;
                        // Longer link runs (----> or ====>) are kept whole.
                        while (end < statement.Length && (statement[end] == '-' || statement[end] == '=' || statement[end] == '>') ) end++;
                        var token = statement.Substring(i, end - i);
                        if (end < statement.Length && statement[end] == '|')
                        {
                            var close = statement.IndexOf('|', end + 1);
                            if (close < 0) return statement;
                            token += statement.Substring(end, close - end + 1);
                            end = close + 1;
                        }
                        while (builder.Length > 0 && builder[^1] == ' ') builder.Length--;
                        if (builder.Length > 0) builder.Append(' ');
                        builder.Append(token);
                        while (end < statement.Length && statement[end] == ' ') end++;
                        if (end < statement.Length) builder.Append(' ');
                        i = end;
                        continue;
                    }
                }
                builder.Append(ch);
                i++;
            }
            return inQuote || depth != 0 ? statement : builder.ToString();
        }

        /// <summary>The statement with quoted and bracketed text blanked out (for link-shape checks).</summary>
        private static string Skeleton(string statement)
        {
            var builder = new StringBuilder(statement.Length);
            var depth = 0;
            var inQuote = false;
            foreach (var ch in statement)
            {
                if (ch == '"') inQuote = !inQuote;
                else if (!inQuote && ch is '[' or '(' or '{') depth++;
                else if (!inQuote && ch is ']' or ')' or '}') depth = System.Math.Max(0, depth - 1);
                builder.Append(inQuote || depth > 0 ? '_' : ch);
            }
            return builder.ToString();
        }

        private static bool TryMatchArrow(string text, int index, out int length)
        {
            foreach (var arrow in Arrows)
            {
                if (string.CompareOrdinal(text, index, arrow, 0, arrow.Length) == 0)
                {
                    // "--o"/"--x" must not swallow the start of an id ("A --oB" is ambiguous): require a non-word char next.
                    if ((arrow == "--o" || arrow == "--x") && index + 3 < text.Length && (char.IsLetterOrDigit(text[index + 3]) || text[index + 3] == '_'))
                    {
                        continue;
                    }
                    length = arrow.Length;
                    return true;
                }
            }
            length = 0;
            return false;
        }

        /// <summary>Invariant count helper for summaries.</summary>
        internal static string CountText(int n) => n.ToString(CultureInfo.InvariantCulture);
    }
}
