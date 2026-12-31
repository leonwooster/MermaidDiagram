using System;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services.Logging
{
    /// <summary>
    /// Keeps untrusted text (renderer log lines, unrecognized web messages) safe to write to the
    /// host log: SVG markup is replaced by a size placeholder and long text is truncated, so a
    /// full SVG is never written to app.log.
    /// </summary>
    public static partial class LogSanitizer
    {
        /// <summary>Default maximum length of a sanitized log fragment.</summary>
        public const int DefaultMaxLength = 500;

        /// <summary>
        /// Replaces SVG markup with "[svg: N chars]" and truncates to <paramref name="maxLength"/>
        /// characters (appending "..."). Returns an empty string for null input.
        /// </summary>
        public static string Sanitize(string? text, int maxLength = DefaultMaxLength)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            var result = text;
            if (result.Contains("<svg", StringComparison.OrdinalIgnoreCase))
            {
                result = SvgRegex().Replace(result, match => $"[svg: {match.Length} chars]");
            }

            if (maxLength > 0 && result.Length > maxLength)
            {
                result = result.Substring(0, maxLength) + "...";
            }
            return result;
        }

        /// <summary>
        /// Pattern-based secret redaction for log text (API keys, bearer tokens, credential headers,
        /// query parameters and JSON properties; spec §3.1.6). Delegates to
        /// <see cref="AiSecretRedactor.RedactPatterns"/>. Returns an empty string for null input and
        /// never throws. Unlike <see cref="Sanitize"/> it does not truncate or touch SVG markup.
        /// </summary>
        public static string RedactSecrets(string? text) => AiSecretRedactor.RedactPatterns(text);

        // A complete <svg>...</svg> element, or an unterminated one running to the end of the text.
        [GeneratedRegex(@"<svg\b[\s\S]*?(?:</svg\s*>|$)", RegexOptions.IgnoreCase)]
        private static partial Regex SvgRegex();
    }
}
