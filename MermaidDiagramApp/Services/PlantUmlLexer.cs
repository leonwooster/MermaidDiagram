using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// PlantUML text splitter and line lexer (spec §7.4, C21): splits <c>@startuml … @enduml</c> blocks into pages,
    /// removes <c>'</c> and <c>/' … '/</c> comments, and <b>refuses</b> the preprocessor (<c>!include</c>, <c>!define</c>,
    /// <c>!procedure</c>, …), styling (<c>skinparam</c>, <c>!theme</c>, <c>&lt;style&gt;</c>) and sprites with warnings.
    /// Pure text processing: it never touches the file system or the network. Never throws on malformed input.
    /// </summary>
    internal static class PlantUmlLexer
    {
        /// <summary>Input cap (characters) — spec §8.2.</summary>
        public const int MaxInputChars = 2 * 1024 * 1024;

        /// <summary>Pages (<c>@startuml</c> blocks) cap; later blocks are ignored with a warning.</summary>
        public const int MaxPages = 16;

        /// <summary>Significant statements per page cap; a larger page is refused.</summary>
        public const int MaxStatements = 5000;

        /// <summary>Warnings kept per conversion (the rest are counted in one summary warning).</summary>
        public const int MaxWarnings = 200;

        public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        public const string TooLargeMessage = "This PlantUML text is too large (limit 2 MB).";
        public const string TooManyStatementsMessage = "This PlantUML diagram has too many statements (limit 5,000).";

        private static readonly Regex StartTag = Create(@"^\s*@start(?<tag>[a-z]+)\b\s*(?<name>.*?)\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex EndTag = Create(@"^\s*@end(?<tag>[a-z]+)\b", RegexOptions.IgnoreCase);

        private static readonly Regex IncludeLine = Create(@"^!(?:include\w*|import)\b", RegexOptions.IgnoreCase);
        private static readonly Regex BlockPreprocessorStart = Create(
            @"^!(?:(?:unquoted\s+)?(?:final\s+)?(?:procedure|function)|definelong)\b", RegexOptions.IgnoreCase);
        private static readonly Regex BlockPreprocessorEnd = Create(@"^!(?:endprocedure|endfunction|enddefinelong)\b", RegexOptions.IgnoreCase);
        private static readonly Regex ThemeLine = Create(@"^!theme\b", RegexOptions.IgnoreCase);
        private static readonly Regex SkinparamLine = Create(@"^skinparam\b", RegexOptions.IgnoreCase);
        private static readonly Regex SpriteLine = Create(@"^sprite\s+\$?\w+", RegexOptions.IgnoreCase);
        private static readonly Regex DroppedDirective = Create(
            @"^(?:hide|show|scale|header|footer|caption|center\s+header|center\s+footer|left\s+header|right\s+header|left\s+footer|right\s+footer|newpage|mainframe|allowmixing|allow_mixing|set\s+namespaceseparator|page\s+\d|skin)\b",
            RegexOptions.IgnoreCase);
        private static readonly Regex LegendStart = Create(@"^(?:(?:top|bottom|left|right|center)\s+)*legend\b", RegexOptions.IgnoreCase);
        private static readonly Regex LegendEnd = Create(@"^end\s*legend\b", RegexOptions.IgnoreCase);
        private static readonly Regex MultilineHeaderStart = Create(@"^(?:(?:center|left|right)\s+)?(?:header|footer)\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex MultilineHeaderEnd = Create(@"^end\s*(?:header|footer)\b", RegexOptions.IgnoreCase);

        /// <summary>A regex with the mandatory 250 ms timeout (spec §1.5), culture-invariant and compiled.</summary>
        public static Regex Create(string pattern, RegexOptions options = RegexOptions.None) =>
            new(pattern, options | RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);

        /// <summary>Splits text into lines (<c>\r\n</c>, <c>\r</c> and <c>\n</c> all end a line).</summary>
        public static string[] SplitLines(string? text) =>
            string.IsNullOrEmpty(text) ? Array.Empty<string>() : text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        /// <summary>
        /// The pages of <paramref name="text"/>: every <c>@start… / @end…</c> block (at most <see cref="MaxPages"/>), or the
        /// whole text as one bare page when it has no start tag. Empty when the text is blank.
        /// </summary>
        public static IReadOnlyList<PlantUmlBlock> SplitBlocks(string? text, List<PlantUmlWarning>? warnings = null)
        {
            var lines = SplitLines(text);
            var blocks = new List<PlantUmlBlock>();
            var ignored = 0;
            try
            {
                for (var i = 0; i < lines.Length; i++)
                {
                    var start = StartTag.Match(lines[i]);
                    if (!start.Success) continue;
                    var tag = start.Groups["tag"].Value.ToLowerInvariant();
                    var name = CleanName(start.Groups["name"].Value);
                    var body = new List<string>();
                    var firstBody = i + 2;
                    var closed = false;
                    var j = i + 1;
                    for (; j < lines.Length; j++)
                    {
                        if (EndTag.IsMatch(lines[j]))
                        {
                            closed = true;
                            break;
                        }
                        if (StartTag.IsMatch(lines[j])) break; // a new block starts: this one is unclosed
                        body.Add(lines[j]);
                    }
                    if (!closed) warnings?.Add(new PlantUmlWarning(PlantUmlWarningCodes.Unrecognized, i + 1, $"Line {i + 1}: @start{tag} has no matching @end{tag}."));
                    if (blocks.Count < MaxPages)
                    {
                        blocks.Add(new PlantUmlBlock(blocks.Count, name.Length > 0 ? name : "Page " + (blocks.Count + 1).ToString(CultureInfo.InvariantCulture),
                            tag, firstBody, body));
                    }
                    else
                    {
                        ignored++;
                    }
                    i = closed ? j : j - 1;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                warnings?.Add(new PlantUmlWarning(PlantUmlWarningCodes.Timeout, 0, "The PlantUML text is too complex to split into pages."));
            }
            if (ignored > 0)
            {
                warnings?.Add(new PlantUmlWarning(PlantUmlWarningCodes.Cap, 0,
                    $"Only the first {MaxPages} diagrams were read; {ignored.ToString(CultureInfo.InvariantCulture)} more were ignored."));
            }
            if (blocks.Count == 0 && lines.Any(l => l.Trim().Length > 0))
            {
                blocks.Add(new PlantUmlBlock(0, "Page 1", string.Empty, 1, lines));
            }
            return blocks;
        }

        /// <summary>
        /// The significant lines of a page: comments removed, blank lines skipped, preprocessor/styling/sprite lines
        /// dropped with warnings (when <paramref name="warnings"/> is given). Lines keep their 1-based input number.
        /// </summary>
        public static IReadOnlyList<PlantUmlLine> Tokenize(PlantUmlBlock block, List<PlantUmlWarning>? warnings = null)
        {
            var result = new List<PlantUmlLine>();
            if (block == null) return result;
            var inBlockComment = false;
            string? skipUntil = null;       // "preprocessor", "skinparam", "sprite", "style", "legend", "header"
            var braceDepth = 0;
            var skipStart = 0;
            var styleWarned = false;

            void Warn(string code, int line, string message)
            {
                if (warnings != null) warnings.Add(new PlantUmlWarning(code, line, $"Line {line.ToString(CultureInfo.InvariantCulture)}: {message}"));
            }

            for (var i = 0; i < block.Lines.Count; i++)
            {
                var number = block.StartLine + i;
                var raw = block.Lines[i] ?? string.Empty;
                var text = StripComments(raw, ref inBlockComment).Trim();
                if (text.Length == 0) continue;

                try
                {
                    if (skipUntil != null)
                    {
                        switch (skipUntil)
                        {
                            case "preprocessor":
                                if (BlockPreprocessorEnd.IsMatch(text)) skipUntil = null;
                                break;
                            case "style":
                                if (text.StartsWith("</style>", StringComparison.OrdinalIgnoreCase)) skipUntil = null;
                                break;
                            case "legend":
                                if (LegendEnd.IsMatch(text)) skipUntil = null;
                                break;
                            case "header":
                                if (MultilineHeaderEnd.IsMatch(text)) skipUntil = null;
                                break;
                            default: // braces: skinparam / sprite
                                braceDepth += text.Count(c => c == '{') - text.Count(c => c == '}');
                                if (braceDepth <= 0) skipUntil = null;
                                break;
                        }
                        continue;
                    }

                    if (text[0] == '!')
                    {
                        if (IncludeLine.IsMatch(text))
                        {
                            Warn(PlantUmlWarningCodes.Include, number, "'" + Shorten(text) + "' was refused: includes are never read.");
                        }
                        else if (BlockPreprocessorStart.IsMatch(text))
                        {
                            Warn(PlantUmlWarningCodes.Preprocessor, number, "'" + Shorten(text) + "' and its body were dropped: the preprocessor isn't supported.");
                            skipUntil = "preprocessor";
                            skipStart = number;
                        }
                        else if (ThemeLine.IsMatch(text))
                        {
                            Warn(PlantUmlWarningCodes.Styling, number, "themes are dropped.");
                        }
                        else
                        {
                            Warn(PlantUmlWarningCodes.Preprocessor, number, "'" + Shorten(text) + "' was dropped: the preprocessor isn't supported.");
                        }
                        continue;
                    }

                    if (SkinparamLine.IsMatch(text))
                    {
                        if (!styleWarned) Warn(PlantUmlWarningCodes.Styling, number, "skinparam styling is dropped.");
                        styleWarned = true;
                        braceDepth = text.Count(c => c == '{') - text.Count(c => c == '}');
                        if (braceDepth > 0) { skipUntil = "braces"; skipStart = number; }
                        continue;
                    }
                    if (text.StartsWith("<style>", StringComparison.OrdinalIgnoreCase))
                    {
                        Warn(PlantUmlWarningCodes.Styling, number, "<style> blocks are dropped.");
                        if (!text.Contains("</style>", StringComparison.OrdinalIgnoreCase)) { skipUntil = "style"; skipStart = number; }
                        continue;
                    }
                    if (SpriteLine.IsMatch(text))
                    {
                        Warn(PlantUmlWarningCodes.Sprite, number, "sprites are dropped.");
                        braceDepth = text.Count(c => c == '{') - text.Count(c => c == '}');
                        if (braceDepth > 0) { skipUntil = "braces"; skipStart = number; }
                        continue;
                    }
                    if (LegendStart.IsMatch(text) && !text.Contains(':'))
                    {
                        Warn(PlantUmlWarningCodes.Dropped, number, "legends are dropped.");
                        skipUntil = "legend";
                        skipStart = number;
                        continue;
                    }
                    if (MultilineHeaderStart.IsMatch(text))
                    {
                        Warn(PlantUmlWarningCodes.Dropped, number, "headers and footers are dropped.");
                        skipUntil = "header";
                        continue;
                    }
                    if (DroppedDirective.IsMatch(text))
                    {
                        Warn(PlantUmlWarningCodes.Dropped, number, "'" + Shorten(text) + "' has no Mermaid equivalent and was dropped.");
                        continue;
                    }
                    if (text.Contains("<$", StringComparison.Ordinal))
                    {
                        Warn(PlantUmlWarningCodes.Sprite, number, "sprite references are dropped.");
                        text = RemoveSpriteRefs(text);
                        if (text.Length == 0) continue;
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    Warn(PlantUmlWarningCodes.Timeout, number, "the line is too complex and was skipped.");
                    continue;
                }

                result.Add(new PlantUmlLine(number, text));
            }

            if (skipUntil == "preprocessor") Warn(PlantUmlWarningCodes.Preprocessor, skipStart, "a preprocessor block is never closed; the rest of the diagram was dropped.");
            return result;
        }

        /// <summary>Removes <c>'</c> line comments and <c>/' … '/</c> block comments (outside double quotes).</summary>
        internal static string StripComments(string line, ref bool inBlockComment)
        {
            var sb = new StringBuilder(line.Length);
            var inQuote = false;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (inBlockComment)
                {
                    if (c == '\'' && i + 1 < line.Length && line[i + 1] == '/')
                    {
                        inBlockComment = false;
                        i++;
                    }
                    continue;
                }
                if (c == '"') inQuote = !inQuote;
                if (!inQuote && c == '/' && i + 1 < line.Length && line[i + 1] == '\'')
                {
                    inBlockComment = true;
                    i++;
                    continue;
                }
                // a ' starts a comment only at the beginning of the (trimmed) line
                if (!inQuote && c == '\'' && sb.ToString().Trim().Length == 0) break;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string RemoveSpriteRefs(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '<' && i + 1 < text.Length && text[i + 1] == '$')
                {
                    var close = text.IndexOf('>', i);
                    if (close > i) { i = close; continue; }
                }
                sb.Append(text[i]);
            }
            return sb.ToString().Trim();
        }

        private static string CleanName(string value)
        {
            var name = value.Trim();
            if (name.StartsWith("(", StringComparison.Ordinal))
            {
                // @startuml(id=foo)
                var m = Regex.Match(name, @"id\s*=\s*(?<id>[^,)]+)", RegexOptions.CultureInvariant, RegexTimeout);
                name = m.Success ? m.Groups["id"].Value.Trim() : string.Empty;
            }
            name = Unquote(name);
            var chars = name.Where(c => !char.IsControl(c)).Take(100).ToArray();
            return new string(chars).Trim();
        }

        #region Shared text helpers (converters)

        internal static string Shorten(string text) => text.Length <= 60 ? text : text.Substring(0, 57) + "...";

        /// <summary>Removes one pair of surrounding double quotes.</summary>
        internal static string Unquote(string? value)
        {
            var v = (value ?? string.Empty).Trim();
            return v.Length >= 2 && v[0] == '"' && v[^1] == '"' ? v.Substring(1, v.Length - 2) : v;
        }

        /// <summary>True for an id Mermaid accepts everywhere (<c>[A-Za-z_][A-Za-z0-9_]*</c>, not a keyword).</summary>
        internal static bool IsSimpleId(string? value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 64) return false;
            if (!(char.IsAsciiLetter(value[0]) || value[0] == '_')) return false;
            foreach (var c in value) if (!(char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
            return !ReservedIds.Contains(value);
        }

        private static readonly HashSet<string> ReservedIds = new(StringComparer.OrdinalIgnoreCase)
        {
            "end", "graph", "flowchart", "subgraph", "class", "classDef", "style", "linkStyle", "click", "direction",
            "default", "participant", "actor", "note", "loop", "alt", "else", "opt", "par", "and", "rect", "critical",
            "break", "box", "state", "namespace", "title", "as", "call", "href", "interface", "enum", "over", "of",
            "left", "right", "activate", "deactivate", "autonumber", "create", "destroy", "link", "links", "option"
        };

        /// <summary>PlantUML <c>\n</c> (literal) → Mermaid <c>&lt;br/&gt;</c>; quotes → <c>#quot;</c>.</summary>
        internal static string ToMermaidText(string? value)
        {
            var text = (value ?? string.Empty).Replace("\\n", "<br/>", StringComparison.Ordinal).Replace("\t", " ");
            return text.Replace("\"", "#quot;", StringComparison.Ordinal).Trim();
        }

        /// <summary>Mermaid label text → PlantUML text (<c>&lt;br/&gt;</c> → <c>\n</c>; entity quotes decoded).</summary>
        internal static string ToPlantUmlText(string? value)
        {
            var text = value ?? string.Empty;
            text = Regex.Replace(text, @"<br\s*/?>", "\\n", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            text = text.Replace("#quot;", "\"", StringComparison.Ordinal).Replace("&quot;", "\"", StringComparison.Ordinal)
                       .Replace("#35;", "#", StringComparison.Ordinal).Replace("#59;", ";", StringComparison.Ordinal);
            return text.Replace('\n', ' ').Trim();
        }

        /// <summary>Strips a trailing PlantUML colour / stereotype-colour token (<c>#red</c>, <c>#AABBCC</c>, <c>##[dashed]blue</c>).</summary>
        internal static string StripColor(string text, out bool hadColor)
        {
            hadColor = false;
            var m = Regex.Match(text, @"\s+#{1,2}(?:\[[^\]]*\])?[A-Za-z0-9]+(?:[/\\-][A-Za-z0-9]+)?(?:;[^\s]*)?\s*$", RegexOptions.CultureInvariant, RegexTimeout);
            if (!m.Success) return text;
            hadColor = true;
            return text.Substring(0, m.Index);
        }

        #endregion
    }
}
