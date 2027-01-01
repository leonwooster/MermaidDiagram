using System;
using System.Collections.Generic;
using System.Text;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>Plugin log level (web <c>pluginLog</c>, sidecar <c>host/log</c>, sidecar stderr).</summary>
    public enum PluginLogLevel { Info, Warning, Error }

    /// <summary>
    /// What to write for one plugin log line. <paramref name="Accepted"/> false means "write nothing";
    /// <paramref name="Text"/> is already sanitized and redacted. <paramref name="IsThrottleNotice"/> is set on the
    /// single "… logs throttled" line written when a plugin starts exceeding its rate.
    /// </summary>
    public sealed record PluginLogDecision(bool Accepted, string? Text, bool IsThrottleNotice)
    {
        public static PluginLogDecision Dropped { get; } = new(false, null, false);
    }

    /// <summary>
    /// Makes plugin log lines safe for the host log (spec §1.3, §3.6.3, T16): control characters and line breaks
    /// are flattened (no log forging), SVG markup is replaced (<see cref="LogSanitizer.Sanitize"/>), known plugin
    /// secrets and credential-looking patterns are redacted (<see cref="AiSecretRedactor.Redact"/>) <b>before</b>
    /// the line is cut to 500 characters (so a cut never exposes half a secret), and each plugin is limited to
    /// 20 lines per second. When a plugin goes over the limit one "… logs throttled" line is emitted, then
    /// lines are dropped until the bucket refills. Thread-safe. Never throws.
    /// </summary>
    public sealed class PluginLogFilter
    {
        public const int MaxLineLength = 500;
        public const int MaxLinesPerSecond = 20;

        /// <summary>Longest raw input examined (longer input is cut before redaction; the result is ≤ 500 anyway).</summary>
        public const int MaxInputLength = 64 * 1024;

        public const string ThrottledNotice = "… logs throttled";

        private readonly object _gate = new();
        private readonly Func<DateTimeOffset> _clock;
        private readonly Func<string, IEnumerable<string>?>? _knownSecrets;
        private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

        /// <param name="clock">Injected clock (tests); UTC now by default.</param>
        /// <param name="knownSecrets">Secrets to redact for a plugin id (values entered for that plugin); may be null.</param>
        public PluginLogFilter(Func<DateTimeOffset>? clock = null, Func<string, IEnumerable<string>?>? knownSecrets = null)
        {
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _knownSecrets = knownSecrets;
        }

        /// <summary>
        /// Rate-limits and cleans one line from <paramref name="pluginId"/>. The result text has the form
        /// <c>[plugin &lt;id&gt;] message</c> (the id is cut to 64 characters and cleaned too).
        /// </summary>
        public PluginLogDecision Filter(string? pluginId, PluginLogLevel level, string? message)
        {
            try
            {
                var id = CleanId(pluginId);
                bool notice;
                lock (_gate)
                {
                    if (!_buckets.TryGetValue(id, out var bucket))
                    {
                        bucket = new Bucket(new TokenBucket(MaxLinesPerSecond, MaxLinesPerSecond, _clock));
                        _buckets[id] = bucket;
                    }

                    if (bucket.Limiter.TryTake())
                    {
                        bucket.Throttled = false;
                        notice = false;
                    }
                    else if (!bucket.Throttled)
                    {
                        bucket.Throttled = true;
                        notice = true;
                    }
                    else
                    {
                        return PluginLogDecision.Dropped;
                    }
                }

                if (notice) return new PluginLogDecision(true, $"[plugin {id}] {ThrottledNotice}", true);

                IEnumerable<string>? secrets = null;
                try
                {
                    secrets = _knownSecrets?.Invoke(id);
                }
                catch (Exception)
                {
                    // A failing secret lookup must not leak: fall back to pattern redaction only.
                    secrets = null;
                }

                var levelText = level switch { PluginLogLevel.Warning => "warn", PluginLogLevel.Error => "error", _ => "info" };
                return new PluginLogDecision(true, $"[plugin {id}] {levelText}: {Clean(message, secrets)}", false);
            }
            catch (Exception)
            {
                return PluginLogDecision.Dropped;
            }
        }

        /// <summary>Forgets the rate-limit state of one plugin (unload / reload).</summary>
        public void Reset(string? pluginId)
        {
            lock (_gate) _buckets.Remove(CleanId(pluginId));
        }

        /// <summary>
        /// Flatten control characters → SVG placeholder → redact (known secrets + patterns) → cut to
        /// <paramref name="maxLength"/> (appending "..."). Returns "" for null. Never throws.
        /// </summary>
        public static string Clean(string? text, IEnumerable<string>? knownSecrets = null, int maxLength = MaxLineLength)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            try
            {
                var input = text.Length > MaxInputLength ? text.Substring(0, MaxInputLength) : text;
                var flat = FlattenControlCharacters(input);
                var noSvg = LogSanitizer.Sanitize(flat, 0);
                var redacted = AiSecretRedactor.Redact(noSvg, knownSecrets);
                return LogSanitizer.Sanitize(redacted, maxLength);
            }
            catch (Exception)
            {
                return AiSecretRedactor.Placeholder;
            }
        }

        /// <summary>CR, LF, tab and every other control / bidi-override character becomes a space.</summary>
        public static string FlattenControlCharacters(string text)
        {
            StringBuilder? builder = null;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var bad = char.IsControl(c) || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')
                    || c == '\u2028' || c == '\u2029';
                if (bad)
                {
                    builder ??= new StringBuilder(text, 0, i, text.Length);
                    builder.Append(' ');
                }
                else
                {
                    builder?.Append(c);
                }
            }
            return builder?.ToString() ?? text;
        }

        private static string CleanId(string? pluginId)
        {
            if (string.IsNullOrWhiteSpace(pluginId)) return "unknown";
            var flat = FlattenControlCharacters(pluginId.Trim());
            return flat.Length > 64 ? flat.Substring(0, 64) : flat;
        }

        private sealed class Bucket
        {
            public Bucket(TokenBucket limiter) => Limiter = limiter;
            public TokenBucket Limiter { get; }
            public bool Throttled { get; set; }
        }
    }
}
