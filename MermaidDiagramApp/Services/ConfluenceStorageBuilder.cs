using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>Result of <see cref="ConfluenceStorageBuilder.ReplaceOrAppendSection"/>.</summary>
    public sealed record ConfluenceSectionResult(bool Success, string? Storage, bool Replaced, string? Error)
    {
        public override string ToString() => $"ConfluenceSectionResult {{ Success = {Success}, Replaced = {Replaced}, Error = {Error} }}";
    }

    /// <summary>
    /// Pure builder for the Confluence storage-format sync section (spec §3.4.4, C15). The section is
    /// bracketed by two anchor macros (<c>mermaid-diagram-sync-{id}-start</c> / <c>-end</c>) because
    /// Confluence doesn't reliably keep HTML comments; it holds the attachment image, an optional
    /// <c>expand</c> with the Mermaid source in a <c>code</c> macro (CDATA, with <c>]]&gt;</c> split) and
    /// a metadata line. All text is XML-escaped. Never throws.
    /// </summary>
    public static class ConfluenceStorageBuilder
    {
        public const string AnchorPrefix = "mermaid-diagram-sync-";
        public const string DamagedSectionMessage = "The sync section on the page is damaged; remove it and publish again.";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);

        // An anchor macro whose parameter is a sync marker; tolerant of attribute order, extra attributes
        // (ac:schema-version, ac:macro-id), either quote style and whitespace between the tags.
        private static readonly Regex AnchorMacro = new(
            @"<ac:structured-macro\b(?=[^>]*\bac:name\s*=\s*([""'])anchor\1)[^>]*>\s*" +
            @"<ac:parameter\b[^>]*>\s*mermaid-diagram-sync-(?<id>[a-z0-9]{12})-(?<edge>start|end)\s*</ac:parameter>\s*" +
            @"</ac:structured-macro>",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>The attachment file name <c>mdd-{id}.svg</c> / <c>.png</c>.</summary>
        public static string AttachmentFileName(string markerId, bool png) => "mdd-" + markerId + (png ? ".png" : ".svg");

        /// <summary>The anchor macro <c>mermaid-diagram-sync-{id}-start</c> or <c>-end</c>.</summary>
        public static string Anchor(string markerId, bool start) =>
            "<ac:structured-macro ac:name=\"anchor\"><ac:parameter ac:name=\"\">" + AnchorPrefix + EscapeXml(markerId) +
            (start ? "-start" : "-end") + "</ac:parameter></ac:structured-macro>";

        /// <summary>
        /// Builds the whole section (start anchor … end anchor). <paramref name="source"/> is included in an
        /// expand/code macro when <paramref name="includeSource"/>.
        /// </summary>
        public static string BuildSection(string markerId, string title, string attachmentFileName, string? source, bool includeSource,
            string appVersion, DateTimeOffset nowUtc, string contentHash)
        {
            var builder = new StringBuilder();
            builder.Append(Anchor(markerId, start: true));
            builder.Append("<p><ac:image ac:alt=\"").Append(EscapeXml(title)).Append("\"><ri:attachment ri:filename=\"")
                .Append(EscapeXml(attachmentFileName)).Append("\" /></ac:image></p>");
            if (includeSource)
            {
                builder.Append("<ac:structured-macro ac:name=\"expand\"><ac:parameter ac:name=\"title\">Mermaid source</ac:parameter><ac:rich-text-body>");
                builder.Append("<ac:structured-macro ac:name=\"code\"><ac:parameter ac:name=\"language\">text</ac:parameter><ac:plain-text-body>");
                builder.Append(Cdata(source ?? string.Empty));
                builder.Append("</ac:plain-text-body></ac:structured-macro></ac:rich-text-body></ac:structured-macro>");
            }
            builder.Append("<p><sub>Synced from MermaidDiagram ").Append(EscapeXml(appVersion)).Append(" · ")
                .Append(nowUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(" UTC · sha256:")
                .Append(EscapeXml(PublishContentHasher.Short(contentHash))).Append("</sub></p>");
            builder.Append(Anchor(markerId, start: false));
            return builder.ToString();
        }

        /// <summary>
        /// A CDATA block for <paramref name="text"/>; every <c>]]&gt;</c> is split as
        /// <c>]]]]&gt;&lt;![CDATA[&gt;</c>. Characters that are invalid in XML 1.0 are removed.
        /// </summary>
        public static string Cdata(string? text)
        {
            var clean = RemoveInvalidXmlChars(text ?? string.Empty);
            return "<![CDATA[" + clean.Replace("]]>", "]]]]><![CDATA[>", StringComparison.Ordinal) + "]]>";
        }

        /// <summary>XML-escapes text for element content and attribute values (<c>&amp; &lt; &gt; " '</c>); drops invalid XML characters.</summary>
        public static string EscapeXml(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var clean = RemoveInvalidXmlChars(text);
            var builder = new StringBuilder(clean.Length + 16);
            foreach (var c in clean)
            {
                switch (c)
                {
                    case '&': builder.Append("&amp;"); break;
                    case '<': builder.Append("&lt;"); break;
                    case '>': builder.Append("&gt;"); break;
                    case '"': builder.Append("&quot;"); break;
                    case '\'': builder.Append("&#39;"); break;
                    default: builder.Append(c); break;
                }
            }
            return builder.ToString();
        }

        private static string RemoveInvalidXmlChars(string text)
        {
            if (text.All(IsXmlCharFast)) return text;
            var builder = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        builder.Append(c).Append(text[i + 1]);
                        i++;
                    }
                    continue;
                }
                if (char.IsLowSurrogate(c)) continue;
                if (IsXmlCharFast(c)) builder.Append(c);
            }
            return builder.ToString();
        }

        private static bool IsXmlCharFast(char c) =>
            c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD);

        /// <summary>
        /// Finds the section for <paramref name="markerId"/>: <c>(start, endExclusive)</c> of the anchor
        /// pair, <c>(-1, -1)</c> when absent, or an error when the section is damaged (a start without an
        /// end, an end without a start, or an end before the start).
        /// </summary>
        public static (int Start, int End, string? Error) FindSection(string? storage, string markerId)
        {
            if (string.IsNullOrEmpty(storage)) return (-1, -1, null);
            try
            {
                Match? start = null;
                Match? end = null;
                foreach (Match match in AnchorMacro.Matches(storage))
                {
                    if (!string.Equals(match.Groups["id"].Value, markerId, StringComparison.Ordinal)) continue;
                    if (match.Groups["edge"].Value == "start")
                    {
                        start ??= match;
                    }
                    else if (start != null && end == null)
                    {
                        end = match;
                    }
                    else if (start == null)
                    {
                        return (-1, -1, DamagedSectionMessage);
                    }
                }
                if (start == null && end == null) return (-1, -1, null);
                if (start == null || end == null) return (-1, -1, DamagedSectionMessage);
                return (start.Index, end.Index + end.Length, null);
            }
            catch (RegexMatchTimeoutException)
            {
                return (-1, -1, "The page is too complex to update safely.");
            }
        }

        /// <summary>
        /// Replaces the existing section (anchors inclusive) with <paramref name="section"/>, or appends it
        /// at the end of <paramref name="storage"/>. A damaged section is an error (nothing is changed).
        /// </summary>
        public static ConfluenceSectionResult ReplaceOrAppendSection(string? storage, string markerId, string section)
        {
            var current = storage ?? string.Empty;
            var (start, end, error) = FindSection(current, markerId);
            if (error != null) return new ConfluenceSectionResult(false, null, false, error);
            if (start < 0) return new ConfluenceSectionResult(true, current + section, false, null);
            return new ConfluenceSectionResult(true, current.Substring(0, start) + section + current.Substring(end), true, null);
        }
    }
}
