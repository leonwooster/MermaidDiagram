using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// draw.io label text (spec §5.5 step 1). Labels with <c>html=1</c> are HTML fragments; they are converted to plain
    /// text by a small tokenizer (never executed or rendered): <c>&lt;br&gt;</c>, block tags (<c>div</c>, <c>p</c>,
    /// <c>li</c>, <c>tr</c>, <c>h1-6</c>) → line breaks, other tags removed, <c>script</c>/<c>style</c> content dropped,
    /// entities decoded, whitespace collapsed per line. Also the export direction (<see cref="ToHtml"/>) and Mermaid
    /// entity codes (<c>#quot;</c>, <c>#35;</c>, <c>#9829;</c>).
    /// </summary>
    public static class DrawioLabelText
    {
        /// <summary>Labels longer than this are cut before conversion.</summary>
        public const int MaxInputChars = 1_000_000;

        private static readonly HashSet<string> BreakTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "br", "div", "p", "li", "tr", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "table", "blockquote", "pre", "hr"
        };

        private static readonly HashSet<string> DropContentTags = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "template" };

        /// <summary>True when the cell style marks the label as HTML (<c>html=1</c>).</summary>
        public static bool IsHtml(DrawioStyle? style) => style != null && style.IsTrue("html");

        /// <summary>Plain text of a label: HTML conversion when <paramref name="isHtml"/>, whitespace normalization always.</summary>
        public static string ToPlainText(string? label, bool isHtml = true)
        {
            if (string.IsNullOrEmpty(label)) return string.Empty;
            if (label.Length > MaxInputChars) label = label.Substring(0, MaxInputChars);
            var text = isHtml ? StripHtml(label) : label;
            return NormalizeWhitespace(text);
        }

        /// <summary>Plain text of a cell's label according to its style.</summary>
        public static string ToPlainText(string? label, DrawioStyle? style) => ToPlainText(label, IsHtml(style));

        /// <summary>
        /// Collapses runs of spaces/tabs (and NBSP) to one space, trims every line, drops blank lines at both ends and
        /// collapses consecutive blank lines; line breaks become <c>\n</c>.
        /// </summary>
        public static string NormalizeWhitespace(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var result = new List<string>(lines.Length);
            foreach (var raw in lines)
            {
                var sb = new StringBuilder(raw.Length);
                var space = false;
                foreach (var c in raw)
                {
                    if (c == ' ' || c == '\t' || c == ' ' || c == '\f' || c == '\v' || c == '​')
                    {
                        if (c == '​') continue;
                        space = true;
                        continue;
                    }
                    if (char.IsControl(c)) continue;
                    if (space && sb.Length > 0) sb.Append(' ');
                    space = false;
                    sb.Append(c);
                }
                var line = sb.ToString();
                if (line.Length == 0 && (result.Count == 0 || result[^1].Length == 0)) continue;
                result.Add(line);
            }
            while (result.Count > 0 && result[^1].Length == 0) result.RemoveAt(result.Count - 1);
            return string.Join("\n", result);
        }

        /// <summary>
        /// Plain text → draw.io HTML label (<c>html=1</c>): <c>&amp; &lt; &gt; "</c> escaped, line breaks → <c>&lt;br&gt;</c>.
        /// </summary>
        public static string ToHtml(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length + 16);
            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            foreach (var c in normalized)
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\n': sb.Append("<br>"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// Mermaid label text → plain text: <c>&lt;br&gt;</c>/<c>&lt;br/&gt;</c> (any case) → <c>\n</c>, Mermaid entity
        /// codes (<c>#quot;</c>, <c>#35;</c>, <c>#x2665;</c>, named <c>#amp;</c>) decoded.
        /// </summary>
        public static string FromMermaidLabel(string? label)
        {
            if (string.IsNullOrEmpty(label)) return string.Empty;
            return DecodeMermaidEntities(ReplaceBrTags(label));
        }

        /// <summary>Decodes Mermaid <c>#name;</c> / <c>#123;</c> / <c>#x1F600;</c> entity codes; unknown codes are kept.</summary>
        public static string DecodeMermaidEntities(string? text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('#') < 0) return text ?? string.Empty;
            var sb = new StringBuilder(text.Length);
            var i = 0;
            while (i < text.Length)
            {
                if (text[i] == '#')
                {
                    var semi = text.IndexOf(';', i + 1);
                    if (semi > i + 1 && semi - i <= 12)
                    {
                        var body = text.Substring(i + 1, semi - i - 1);
                        var decoded = DecodeEntityBody(body);
                        if (decoded != null)
                        {
                            sb.Append(decoded);
                            i = semi + 1;
                            continue;
                        }
                    }
                }
                sb.Append(text[i]);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>HTML → text with line breaks (no whitespace normalization).</summary>
        private static string StripHtml(string html)
        {
            var sb = new StringBuilder(html.Length);
            var i = 0;
            string? dropUntil = null;
            while (i < html.Length)
            {
                var c = html[i];
                if (c == '<')
                {
                    // Comment
                    if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
                    {
                        var close = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                        i = close < 0 ? html.Length : close + 3;
                        continue;
                    }
                    var end = FindTagEnd(html, i + 1);
                    if (end < 0)
                    {
                        // A lone '<' is text (draw.io writes &lt; but be lenient).
                        if (dropUntil == null) sb.Append(c);
                        i++;
                        continue;
                    }
                    var inner = html.Substring(i + 1, end - i - 1);
                    var closing = inner.StartsWith("/", StringComparison.Ordinal);
                    var name = TagName(closing ? inner.Substring(1) : inner);
                    if (name.Length == 0)
                    {
                        if (dropUntil == null) sb.Append(html, i, end - i + 1);
                        i = end + 1;
                        continue;
                    }
                    if (dropUntil != null)
                    {
                        if (closing && string.Equals(name, dropUntil, StringComparison.OrdinalIgnoreCase)) dropUntil = null;
                        i = end + 1;
                        continue;
                    }
                    if (!closing && DropContentTags.Contains(name) && !inner.EndsWith("/", StringComparison.Ordinal))
                    {
                        dropUntil = name;
                        i = end + 1;
                        continue;
                    }
                    if (BreakTags.Contains(name))
                    {
                        if (string.Equals(name, "br", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "hr", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.Append('\n');
                        }
                        else if (sb.Length > 0 && sb[^1] != '\n')
                        {
                            sb.Append('\n');
                        }
                    }
                    i = end + 1;
                    continue;
                }
                if (dropUntil != null)
                {
                    i++;
                    continue;
                }
                if (c == '&')
                {
                    var semi = html.IndexOf(';', i + 1);
                    if (semi > i + 1 && semi - i <= 12)
                    {
                        var entity = html.Substring(i, semi - i + 1);
                        var decoded = WebUtility.HtmlDecode(entity);
                        if (!string.Equals(decoded, entity, StringComparison.Ordinal))
                        {
                            sb.Append(decoded);
                            i = semi + 1;
                            continue;
                        }
                    }
                }
                if (c == '\r' || c == '\n')
                {
                    // Source line breaks inside HTML are whitespace.
                    sb.Append(' ');
                    i++;
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private static int FindTagEnd(string html, int start)
        {
            if (start >= html.Length) return -1;
            var first = html[start];
            if (!(char.IsLetter(first) || first == '/' || first == '!')) return -1;
            char? quote = null;
            for (var j = start; j < html.Length; j++)
            {
                var c = html[j];
                if (quote != null)
                {
                    if (c == quote) quote = null;
                    continue;
                }
                if (c == '"' || c == '\'') quote = c;
                else if (c == '>') return j;
                else if (c == '<') return -1;
            }
            return -1;
        }

        private static string TagName(string inner)
        {
            var k = 0;
            while (k < inner.Length && (char.IsLetterOrDigit(inner[k]) || inner[k] == '-' || inner[k] == ':')) k++;
            return inner.Substring(0, k);
        }

        private static string ReplaceBrTags(string text)
        {
            if (text.IndexOf('<') < 0) return text;
            var sb = new StringBuilder(text.Length);
            var i = 0;
            while (i < text.Length)
            {
                if (text[i] == '<' && i + 3 < text.Length &&
                    (text[i + 1] == 'b' || text[i + 1] == 'B') && (text[i + 2] == 'r' || text[i + 2] == 'R'))
                {
                    var j = i + 3;
                    while (j < text.Length && text[j] == ' ') j++;
                    if (j < text.Length && text[j] == '/') j++;
                    if (j < text.Length && text[j] == '>')
                    {
                        sb.Append('\n');
                        i = j + 1;
                        continue;
                    }
                }
                sb.Append(text[i]);
                i++;
            }
            return sb.ToString();
        }

        private static string? DecodeEntityBody(string body)
        {
            if (body.Length == 0) return null;
            int code;
            if (body[0] == 'x' || body[0] == 'X')
            {
                if (body.Length > 1 && int.TryParse(body.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) return FromCodePoint(code);
                if (body.Length == 1) return null;
            }
            if (char.IsDigit(body[0]))
            {
                return int.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out code) ? FromCodePoint(code) : null;
            }
            foreach (var c in body)
            {
                if (!char.IsLetterOrDigit(c)) return null;
            }
            var decoded = WebUtility.HtmlDecode("&" + body + ";");
            return decoded == "&" + body + ";" ? null : decoded;
        }

        private static string? FromCodePoint(int code)
        {
            if (code <= 0 || code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF)) return null;
            return char.ConvertFromUtf32(code);
        }
    }
}
