using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>A Mermaid label converted for draw.io: HTML <see cref="Html"/> (for <c>html=1</c>), plain text and flags.</summary>
    internal sealed record DrawioExportLabel(string Html, string PlainText, bool Bold, bool WasMarkdown, bool HasFontAwesome);

    /// <summary>
    /// Label and id text rules shared by the draw.io converters (spec §5.4, §5.5, T18):
    /// Mermaid → draw.io (entity codes decoded, <c>&lt;br&gt;</c> kept as line breaks, Markdown strings
    /// flattened, HTML-escaped) and draw.io → Mermaid (escaped so a label can never break out of its
    /// shape, start a directive or a <c>click</c>, ids restricted to <c>[A-Za-z_][\w-]*</c>).
    /// </summary>
    internal static class DrawioMermaidText
    {
        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

        private static readonly Regex MermaidEntity = new(@"#(?<code>[0-9]{1,7}|[A-Za-z][A-Za-z0-9]{1,31});", Options);

        private static readonly Regex BreakTag = new(@"<br\s*/?>", Options | RegexOptions.IgnoreCase);

        private static readonly Regex FontAwesome = new(@"\bfa[bslr]?:fa-[a-z0-9-]+", Options);

        private static readonly Regex MarkdownBold = new(@"^\*\*(?<t>[^*]+)\*\*$|^__(?<t>[^_]+)__$", Options);

        private static readonly Regex MarkdownMarkers = new(@"\*\*|__|(?<!\w)[*_](?=\S)|(?<=\S)[*_](?!\w)", Options);

        private static readonly Regex ValidId = new(@"^[A-Za-z_][\w-]{0,63}$", Options);

        private static readonly Regex MermaidEntityLike = new(@"#(?=[0-9A-Za-z]+;)", Options);

        /// <summary>Words that can't be flowchart ids (spec §5.5); case-sensitive like Mermaid (<c>End</c> is a valid id, <c>end</c> is not).</summary>
        public static readonly IReadOnlySet<string> ReservedIds = new HashSet<string>(StringComparer.Ordinal)
        {
            "end", "graph", "subgraph", "style", "class", "classDef", "click", "linkStyle", "direction", "flowchart",
            "default", "call", "href", "interpolate", "state", "note"
        };

        #region Mermaid → draw.io

        /// <summary>Decodes Mermaid entity codes (<c>#quot;</c>, <c>#35;</c>, <c>#9829;</c>, <c>#amp;</c>).</summary>
        public static string DecodeMermaidEntities(string? text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('#') < 0) return text ?? string.Empty;
            return MermaidEntity.Replace(text, match =>
            {
                var code = match.Groups["code"].Value;
                if (char.IsDigit(code[0]))
                {
                    return int.TryParse(code, out var number) && number > 0 && number <= 0x10FFFF && (number < 0xD800 || number > 0xDFFF)
                        ? char.ConvertFromUtf32(number) : match.Value;
                }
                var entity = "&" + code + ";";
                var decoded = WebUtility.HtmlDecode(entity);
                return decoded == entity ? match.Value : decoded;
            });
        }

        /// <summary>
        /// Converts a Mermaid label (already unquoted) for draw.io. Markdown strings (<c>`…`</c>) keep their
        /// text (fully bold → <see cref="DrawioExportLabel.Bold"/>); <c>&lt;br&gt;</c> variants and Markdown
        /// newlines become <c>&lt;br&gt;</c>; everything else is HTML-escaped (no markup reaches draw.io).
        /// </summary>
        public static DrawioExportLabel ToDrawioLabel(string? mermaidLabel)
        {
            var text = mermaidLabel ?? string.Empty;
            var markdown = false;
            var bold = false;
            if (text.Length >= 2 && text[0] == '`' && text[^1] == '`')
            {
                markdown = true;
                text = text.Substring(1, text.Length - 2).Trim();
                var whole = MarkdownBold.Match(text);
                if (whole.Success)
                {
                    bold = true;
                    text = whole.Groups["t"].Value;
                }
                else
                {
                    text = MarkdownMarkers.Replace(text, string.Empty);
                }
                text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            }

            text = DecodeMermaidEntities(text);
            var lines = BreakTag.Split(text.Replace("\\n", "\n", StringComparison.Ordinal));
            var plainLines = new List<string>();
            foreach (var part in lines)
            {
                foreach (var line in part.Split('\n')) plainLines.Add(line.Trim());
            }
            var plain = string.Join("\n", plainLines);
            var html = string.Join("<br>", plainLines.ConvertAll(l => WebUtility.HtmlEncode(l)));
            return new DrawioExportLabel(html, plain, bold, markdown && !bold, FontAwesome.IsMatch(plain));
        }

        /// <summary>Longest line length and line count of a plain label (for fallback sizes).</summary>
        public static (int LongestLine, int Lines) Measure(string? plain)
        {
            var lines = (plain ?? string.Empty).Split('\n');
            var longest = 0;
            foreach (var line in lines) longest = System.Math.Max(longest, line.Length);
            return (longest, System.Math.Max(1, lines.Length));
        }

        /// <summary>Spec §5.4 size rule: <c>max(80, 8 × chars + 24) × max(40, 20 × lines + 20)</c>.</summary>
        public static (double Width, double Height) FallbackSize(string? plain)
        {
            var (longest, lines) = Measure(plain);
            return (System.Math.Max(80, 8 * longest + 24), System.Math.Max(40, 20 * lines + 20));
        }

        /// <summary>Sanitizes an id for a draw.io cell id: <c>[A-Za-z0-9_-]</c>, others → <c>_</c>, ≤ 80 chars.</summary>
        public static string CellIdPart(string? id)
        {
            var builder = new StringBuilder();
            foreach (var c in id ?? string.Empty)
            {
                if (builder.Length >= 80) break;
                builder.Append(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
            }
            return builder.Length == 0 ? "_" : builder.ToString();
        }

        #endregion

        #region draw.io → Mermaid

        /// <summary>True for a usable Mermaid id (<c>^[A-Za-z_][\w-]{0,63}$</c>, ASCII, not reserved).</summary>
        public static bool IsValidMermaidId(string? id)
        {
            if (string.IsNullOrEmpty(id) || !ValidId.IsMatch(id)) return false;
            foreach (var c in id) if (c > 127) return false;
            return !ReservedIds.Contains(id) && !id.EndsWith('-');
        }

        /// <summary>Slug of a label for an id: <c>^[A-Za-z][A-Za-z0-9_]*</c>, ≤ 24 chars; null when nothing usable remains.</summary>
        public static string? SlugFromLabel(string? label)
        {
            if (string.IsNullOrWhiteSpace(label)) return null;
            var builder = new StringBuilder();
            var pendingUnderscore = false;
            foreach (var c in label)
            {
                if (char.IsAsciiLetterOrDigit(c))
                {
                    if (builder.Length == 0 && !char.IsAsciiLetter(c)) continue;
                    if (pendingUnderscore && builder.Length > 0) builder.Append('_');
                    pendingUnderscore = false;
                    builder.Append(c);
                }
                else
                {
                    pendingUnderscore = true;
                }
                if (builder.Length >= 24) break;
            }
            var slug = builder.ToString().TrimEnd('_');
            if (slug.Length > 24) slug = slug.Substring(0, 24).TrimEnd('_');
            if (slug.Length == 0 || ReservedIds.Contains(slug)) return null;
            return slug;
        }

        /// <summary>
        /// Escapes plain label text for a Mermaid shape: <c>"</c> → <c>#quot;</c>, line breaks → <c>&lt;br&gt;</c>,
        /// <c>%%</c> and entity look-alikes neutralised; wrapped in quotes when it contains
        /// <c>()[]{}&lt;&gt;|;</c> (and more) or leading/trailing spaces. Result is safe between shape delimiters.
        /// </summary>
        public static string EscapeLabel(string? text)
        {
            var value = NeutralizeLabel(text);
            return NeedsQuotes(value) ? "\"" + value + "\"" : value;
        }

        /// <summary>The escaped body of a label without quoting decisions (always safe inside <c>"…"</c>).</summary>
        public static string NeutralizeLabel(string? text)
        {
            var value = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            value = MermaidEntityLike.Replace(value, "#35;");
            value = value.Replace("\"", "#quot;", StringComparison.Ordinal);
            value = value.Replace("%%", "#37;#37;", StringComparison.Ordinal);
            value = value.Replace("`", "#96;", StringComparison.Ordinal);
            var lines = value.Split('\n');
            for (var i = 0; i < lines.Length; i++) lines[i] = lines[i].Replace('\t', ' ');
            return string.Join("<br>", lines);
        }

        /// <summary>True when the label must be written as <c>"…"</c>.</summary>
        public static bool NeedsQuotes(string value)
        {
            if (value.Length == 0) return false;
            if (value[0] == ' ' || value[^1] == ' ') return true;
            foreach (var c in value)
            {
                if (c is '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>' or '|' or ';' or ':' or ',' or '&' or '#' or '=' or '@' or '/' or '\\' or '~' or '-' or '.' or '\'') return true;
            }
            return false;
        }

        /// <summary>Text for a Mermaid edge label between pipes: <c>|…|</c> characters escaped, always quoted when needed.</summary>
        public static string EscapeEdgeLabel(string? text)
        {
            var value = NeutralizeLabel(text).Replace("|", "#124;", StringComparison.Ordinal);
            return NeedsQuotes(value) ? "\"" + value + "\"" : value;
        }

        /// <summary>Single-line free text for typed writers (after <c>:</c>): line breaks → <c>&lt;br&gt;</c>, <c>;</c>/<c>%%</c>/<c>#</c> entities neutralised.</summary>
        public static string EscapeFreeText(string? text)
        {
            var value = NeutralizeLabel(text).Replace("#quot;", "\"", StringComparison.Ordinal);
            value = value.Replace(";", "#59;", StringComparison.Ordinal);
            return value.Trim();
        }

        /// <summary>Cuts <paramref name="text"/> to <paramref name="max"/> characters (never inside a surrogate pair).</summary>
        public static string Truncate(string text, int max, out bool truncated)
        {
            truncated = text.Length > max;
            if (!truncated) return text;
            var cut = max;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut);
        }

        #endregion
    }
}
