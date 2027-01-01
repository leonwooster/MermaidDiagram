using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Global safety net that removes API keys and credential-looking text before it reaches the UI,
    /// logs or exception messages (spec §3.1.6). Pure and never throws: if a pattern times out the
    /// whole text is replaced by <see cref="Placeholder"/> (fail closed).
    /// </summary>
    public static class AiSecretRedactor
    {
        /// <summary>Replacement text for every redacted value.</summary>
        public const string Placeholder = "[REDACTED]";

        /// <summary>Known secrets shorter than this are not replaced (they would destroy unrelated text).</summary>
        public const int MinKnownSecretLength = 8;

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

        private const RegexOptions PatternOptions = RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

        // JSON properties whose string value is a credential: "apiKey": "…" → "apiKey":"[REDACTED]".
        private static readonly Regex JsonSecretProperty = new(
            @"""(api_?key|apiKey|token|secret)""\s*:\s*""[^""]*""", PatternOptions, RegexTimeout);

        // Credential query parameters: ?key=… / &api_key=… (keeps the parameter name).
        private static readonly Regex QuerySecret = new(
            @"([?&](key|api_key|apikey|token)=)[^&\s""]+", PatternOptions, RegexTimeout);

        // Bearer tokens (Authorization header values, exception text, …).
        private static readonly Regex BearerToken = new(
            @"(bearer)\s+[A-Za-z0-9._~+/=\-]{8,}", PatternOptions, RegexTimeout);

        // Anthropic keys (sk-ant-…); listed before the generic OpenAI pattern for clarity.
        private static readonly Regex AnthropicKey = new(
            @"sk-ant-[A-Za-z0-9_\-]{16,}", PatternOptions, RegexTimeout);

        // OpenAI keys, including sk-proj-….
        private static readonly Regex OpenAiKey = new(
            @"sk-[A-Za-z0-9_\-]{16,}", PatternOptions, RegexTimeout);

        // Google API keys.
        private static readonly Regex GoogleKey = new(
            @"AIza[0-9A-Za-z_\-]{30,}", PatternOptions, RegexTimeout);

        // v1.8 (C14): publish tokens. Case-sensitive prefixes with minimum lengths so prose and Mermaid
        // text ("secret_sauce", "ghp_x") are not touched.
        private const RegexOptions TokenOptions = RegexOptions.Compiled | RegexOptions.CultureInvariant;

        // GitHub classic/OAuth/user/server/refresh tokens (ghp_, gho_, ghu_, ghs_, ghr_) and fine-grained PATs.
        private static readonly Regex GitHubToken = new(
            @"(?<![A-Za-z0-9_])(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})", TokenOptions, RegexTimeout);

        // Notion integration tokens (secret_… legacy, ntn_… current) with at least 30 following characters.
        private static readonly Regex NotionToken = new(
            @"(?<![A-Za-z0-9_])(?:secret|ntn)_[A-Za-z0-9]{30,}", TokenOptions, RegexTimeout);

        // Atlassian API tokens (ATATT…).
        private static readonly Regex AtlassianToken = new(
            @"(?<![A-Za-z0-9_])ATATT[A-Za-z0-9_\-=]{20,}", TokenOptions, RegexTimeout);

        // Header-style assignments: x-api-key: …, api_key=…, Authorization: … (an optional "Basic"/"Token"
        // scheme is swallowed with the value, so short schemes can't shield the credential). Values that were already
        // redacted, or that are a "Bearer [REDACTED]" pair, are left alone so the output stays readable.
        private static readonly Regex HeaderAssignment = new(
            @"(x-api-key|x-goog-api-key|api[-_]?key|authorization)\s*[:=]\s*""?(?!\[REDACTED\])(?!bearer\s+\[REDACTED\])(?:(?:basic|token)\s+)?[^\s"",}]{6,}",
            PatternOptions, RegexTimeout);

        /// <summary>
        /// Returns <paramref name="text"/> with every known secret (and its URL-encoded and JSON-escaped
        /// forms) and every credential-looking pattern replaced by <see cref="Placeholder"/>.
        /// Returns "" for null. Never throws.
        /// </summary>
        public static string Redact(string? text, IEnumerable<string>? knownSecrets = null)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            try
            {
                var result = ReplaceKnownSecrets(text, knownSecrets);
                return ApplyPatterns(result);
            }
            catch (Exception)
            {
                // RegexMatchTimeoutException or anything unexpected: fail closed, never leak.
                return Placeholder;
            }
        }

        /// <summary>
        /// Pattern-based redaction only (no known secrets). Used by <c>LogSanitizer.RedactSecrets</c>
        /// for every log line. Returns "" for null. Never throws.
        /// </summary>
        public static string RedactPatterns(string? text) => Redact(text, null);

        private static string ReplaceKnownSecrets(string text, IEnumerable<string>? knownSecrets)
        {
            if (knownSecrets == null) return text;

            var forms = new HashSet<string>(StringComparer.Ordinal);
            foreach (var secret in knownSecrets)
            {
                if (string.IsNullOrEmpty(secret)) continue;
                var trimmed = secret.Trim();
                if (trimmed.Length < MinKnownSecretLength) continue;
                foreach (var form in EncodedForms(trimmed))
                {
                    if (form.Length >= MinKnownSecretLength) forms.Add(form);
                }
            }

            // Longest first, so a longer encoded form is not half-replaced by a shorter one.
            foreach (var form in forms.OrderByDescending(f => f.Length))
            {
                if (text.Contains(form, StringComparison.Ordinal))
                {
                    text = text.Replace(form, Placeholder, StringComparison.Ordinal);
                }
            }
            return text;
        }

        private static IEnumerable<string> EncodedForms(string secret)
        {
            yield return secret;

            // URL-encoded (upper- and lower-case percent escapes, and form encoding).
            var escaped = Uri.EscapeDataString(secret);
            yield return escaped;
            yield return Regex.Replace(escaped, "%[0-9A-F]{2}", m => m.Value.ToLowerInvariant(), RegexOptions.CultureInvariant, RegexTimeout);
            var formEncoded = WebUtility.UrlEncode(secret);
            if (formEncoded != null) yield return formEncoded;

            // JSON-escaped (default and relaxed encoders, and "\/" escaping used by some servers).
            var json = JsonSerializer.Serialize(secret);
            yield return json.Substring(1, json.Length - 2);
            var relaxed = JsonSerializer.Serialize(secret, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            yield return relaxed.Substring(1, relaxed.Length - 2);
            yield return secret.Replace("/", "\\/", StringComparison.Ordinal);
        }

        private static string ApplyPatterns(string text)
        {
            if (!MightContainSecret(text)) return text;

            var result = JsonSecretProperty.Replace(text, m => "\"" + m.Groups[1].Value + "\":\"" + Placeholder + "\"");
            result = QuerySecret.Replace(result, m => m.Groups[1].Value + Placeholder);
            result = BearerToken.Replace(result, m => m.Groups[1].Value + " " + Placeholder);
            result = AnthropicKey.Replace(result, Placeholder);
            result = OpenAiKey.Replace(result, Placeholder);
            result = GoogleKey.Replace(result, Placeholder);
            result = GitHubToken.Replace(result, Placeholder);
            result = NotionToken.Replace(result, Placeholder);
            result = AtlassianToken.Replace(result, Placeholder);
            result = HeaderAssignment.Replace(result, m => m.Groups[1].Value + ": " + Placeholder);
            return result;
        }

        // Cheap pre-check so ordinary log lines skip the regexes entirely. Every pattern above
        // contains at least one of these fragments (case-insensitive).
        private static readonly string[] TriggerFragments = {
            "sk-", "aiza", "bearer", "key", "authorization", "token", "secret",
            "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_", "ntn_", "atatt",
        };

        private static bool MightContainSecret(string text)
        {
            foreach (var fragment in TriggerFragments)
            {
                if (text.Contains(fragment, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
