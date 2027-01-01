using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Pure builder of the GitHub PR comment body (spec §3.4.4, C16): the hidden marker
    /// <c>&lt;!-- mermaid-diagram-sync:{id} --&gt;</c> (outside the fence, so source text can't close it),
    /// a heading, the file name, a <c>```mermaid</c> fence long enough for the source, an optional image
    /// line (only with a public image URL template) and a metadata line. <c>@mentions</c> and
    /// <c>#123</c> references in titles and file names are neutralized with U+200B. Bodies over
    /// 65,536 characters get the source truncated with a note. Never throws.
    /// </summary>
    public static class GitHubCommentBuilder
    {
        /// <summary>GitHub's comment body limit.</summary>
        public const int MaxBodyChars = PublishTargetValidator.MaxGitHubBodyChars;

        public const string MarkerPrefix = "mermaid-diagram-sync:";

        /// <summary>Zero-width space inserted after <c>@</c> / <c>#</c> so nobody is pinged and no issue is linked.</summary>
        public const char ZeroWidthSpace = '\u200B';

        private static readonly Regex BacktickRun = new("`+", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        /// <summary>The hidden marker comment <c>&lt;!-- mermaid-diagram-sync:{id} --&gt;</c>.</summary>
        public static string Marker(string markerId) => "<!-- " + MarkerPrefix + markerId + " -->";

        /// <summary>Fence length: max(3, longest backtick run in <paramref name="source"/> + 1).</summary>
        public static int FenceLength(string? source) => System.Math.Max(3, LongestBacktickRun(source) + 1);

        private static int LongestBacktickRun(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                var longest = 0;
                foreach (Match match in BacktickRun.Matches(text)) longest = System.Math.Max(longest, match.Length);
                return longest;
            }
            catch (RegexMatchTimeoutException)
            {
                return text.Length;
            }
        }

        /// <summary>
        /// Plain text for a heading/line: newlines → space, control characters dropped, <c>&lt; &gt; &amp;</c>
        /// as entities, <c>@name</c> → <c>@</c>+U+200B+<c>name</c>, <c>#123</c> → <c>#</c>+U+200B+<c>123</c>.
        /// </summary>
        public static string NeutralizeText(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var builder = new StringBuilder(text.Length + 8);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var next = i + 1 < text.Length ? text[i + 1] : '\0';
                switch (c)
                {
                    case '@' when char.IsLetterOrDigit(next) || next == '-' || next == '_':
                        builder.Append('@').Append(ZeroWidthSpace);
                        break;
                    case '#' when char.IsAsciiDigit(next):
                        builder.Append('#').Append(ZeroWidthSpace);
                        break;
                    case '&': builder.Append("&amp;"); break;
                    case '<': builder.Append("&lt;"); break;
                    case '>': builder.Append("&gt;"); break;
                    case '\r': break;
                    case '\n': case '\t': builder.Append(' '); break;
                    default:
                        if (!char.IsControl(c)) builder.Append(c);
                        break;
                }
            }
            return builder.ToString();
        }

        /// <summary>An inline code span for <paramref name="text"/> (delimiter longer than any backtick run inside).</summary>
        public static string CodeSpan(string? text)
        {
            var value = (text ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Replace('\n', ' ');
            value = NeutralizeMentionsOnly(value);
            var fence = new string('`', LongestBacktickRun(value) + 1);
            var pad = value.StartsWith('`') || value.EndsWith('`') ? " " : string.Empty;
            return fence + pad + value + pad + fence;
        }

        private static string NeutralizeMentionsOnly(string text)
        {
            var builder = new StringBuilder(text.Length + 4);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                builder.Append(c);
                var next = i + 1 < text.Length ? text[i + 1] : '\0';
                if ((c == '@' && (char.IsLetterOrDigit(next) || next == '-' || next == '_')) || (c == '#' && char.IsAsciiDigit(next)))
                    builder.Append(ZeroWidthSpace);
            }
            return builder.ToString();
        }

        /// <summary>
        /// The image URL for <paramref name="template"/>: <c>{file}</c> replaced by the URL-escaped slug of
        /// the diagram title (<c>system-overview</c>), or <c>mdd-{id}</c> when the title has no letters/digits.
        /// </summary>
        public static string ImageUrl(string template, string title, string markerId) =>
            template.Replace("{file}", Uri.EscapeDataString(Slug(title, markerId)), StringComparison.Ordinal);

        /// <summary>Lower-case a–z0–9 words joined by <c>-</c> (≤ 60 chars); <c>mdd-{id}</c> when empty.</summary>
        public static string Slug(string? title, string markerId)
        {
            var builder = new StringBuilder();
            var dash = false;
            foreach (var c in (title ?? string.Empty).ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    if (dash && builder.Length > 0) builder.Append('-');
                    builder.Append(c);
                    dash = false;
                }
                else
                {
                    dash = true;
                }
                if (builder.Length >= 60) break;
            }
            return builder.Length == 0 ? "mdd-" + markerId : builder.ToString().TrimEnd('-');
        }

        /// <summary>Builds the comment body for <paramref name="request"/> (image line only when the profile has a template).</summary>
        public static string Build(PublishRequest request)
        {
            var profile = request.Profile;
            var image = string.IsNullOrWhiteSpace(profile.ImageUrlTemplate)
                ? null
                : ImageUrl(profile.ImageUrlTemplate.Trim(), request.DiagramTitle, request.MarkerId);
            return Build(request.MarkerId, request.DiagramTitle, request.FileDisplayName, request.MermaidSource, image,
                request.AppVersion, request.NowUtc, request.ContentHash);
        }

        /// <summary>
        /// Builds the comment body. <paramref name="imageUrl"/> null → no image line. When the body
        /// would exceed <see cref="MaxBodyChars"/>, the source is cut (at a line break when possible)
        /// and a truncation note is added.
        /// </summary>
        public static string Build(string markerId, string title, string fileDisplayName, string? source, string? imageUrl,
            string appVersion, DateTimeOffset nowUtc, string contentHash)
        {
            var text = (source ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');
            var fence = new string('`', FenceLength(text));
            var safeTitle = NeutralizeText(string.IsNullOrWhiteSpace(title) ? "Diagram" : title.Trim());

            var head = new StringBuilder();
            head.Append(Marker(markerId)).Append('\n');
            head.Append("### 🧜 ").Append(safeTitle).Append('\n');
            if (!string.IsNullOrWhiteSpace(fileDisplayName)) head.Append("<sub>").Append(CodeSpan(fileDisplayName.Trim())).Append("</sub>\n");
            head.Append('\n').Append(fence).Append("mermaid\n");

            var tail = new StringBuilder();
            tail.Append('\n').Append(fence).Append('\n');
            if (!string.IsNullOrWhiteSpace(imageUrl))
            {
                var alt = safeTitle.Replace("[", "(", StringComparison.Ordinal).Replace("]", ")", StringComparison.Ordinal);
                tail.Append('\n').Append("![").Append(alt).Append("](").Append(imageUrl.Trim().Replace(" ", "%20", StringComparison.Ordinal)).Append(")\n");
            }
            tail.Append('\n').Append("<sub>Synced from MermaidDiagram ").Append(NeutralizeText(appVersion)).Append(" · ")
                .Append(nowUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                .Append(" UTC · sha256:").Append(PublishContentHasher.Short(contentHash)).Append("</sub>\n");

            var budget = MaxBodyChars - head.Length - tail.Length;
            if (text.Length <= budget) return head + text + tail;

            // Truncate: leave room for the note.
            var omittedEstimate = text.Length.ToString(CultureInfo.InvariantCulture);
            var noteTemplate = "\n> ⚠️ Source truncated to fit GitHub's 65,536-character comment limit ({0} more characters not shown).\n";
            var noteLength = string.Format(CultureInfo.InvariantCulture, noteTemplate, omittedEstimate).Length;
            var keep = System.Math.Max(0, budget - noteLength);
            var cut = text.LastIndexOf('\n', System.Math.Max(0, System.Math.Min(keep, text.Length) - 1));
            var kept = cut > keep / 2 ? text.Substring(0, cut) : text.Substring(0, keep);
            if (kept.Length > 0 && char.IsHighSurrogate(kept[^1])) kept = kept.Substring(0, kept.Length - 1);
            var note = string.Format(CultureInfo.InvariantCulture, noteTemplate, (text.Length - kept.Length).ToString(CultureInfo.InvariantCulture));
            return head + kept + tail + note;
        }
    }
}
