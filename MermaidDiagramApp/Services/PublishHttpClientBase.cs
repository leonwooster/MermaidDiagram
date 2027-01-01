using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Shared HTTP plumbing for the publish clients (spec §3.4.4; mirrors <see cref="AiHttpProviderClientBase"/>):
    /// one <see cref="HttpClient"/> over an injected handler (never disposed here) with an infinite
    /// client timeout and a linked per-call timeout (default 30 s, clamped 5–120 s) so a timeout is told
    /// apart from a user cancel; a 4 MB response cap read through a bounded stream; HTTP status mapping
    /// (GitHub 403 with <c>x-ratelimit-remaining: 0</c> → RateLimited, <c>Retry-After</c> parsed, 3xx →
    /// UnexpectedResponse); and redaction of every error text with
    /// <c>AiSecretRedactor.Redact(text, knownSecrets)</c>. No automatic retries (the Confluence client
    /// retries a 409 once itself). Tokens are only ever sent in headers, never in URLs, and request or
    /// response bodies and headers are never logged.
    /// </summary>
    internal abstract class PublishHttpClientBase : IPublishProviderClient
    {
        /// <summary>Largest response body read (bigger → <see cref="PublishErrorKind.UnexpectedResponse"/>).</summary>
        public const int MaxResponseBytes = 4 * 1024 * 1024;

        /// <summary>Longest provider error detail passed on to the user.</summary>
        public const int MaxErrorMessageLength = 300;

        /// <summary>Longest message returned to callers (prefix + detail).</summary>
        public const int MaxMessageLength = 500;

        /// <summary>Largest dry-run body preview in UTF-8 bytes.</summary>
        public const int MaxBodyPreviewBytes = 8 * 1024;

        public const int DefaultTimeoutSeconds = 30;
        public const int MinTimeoutSeconds = 5;
        public const int MaxTimeoutSeconds = 120;

        /// <summary>The value shown instead of the Authorization header in dry runs.</summary>
        public const string RedactedHeaderValue = AiSecretRedactor.Placeholder;

        /// <summary>Request JSON options: compact, relaxed escaping (bodies go to JSON APIs, not HTML; previews stay readable).</summary>
        protected static readonly JsonSerializerOptions BodyOptions = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private static readonly Lazy<string> UserAgentValue =
            new(() => AppUpdateService.GetUserAgent(AppUpdateService.GetInstalledVersion()));

        private readonly HttpClient _http;

        protected PublishHttpClientBase(HttpMessageHandler handler, TimeSpan? timeout)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            EffectiveTimeout = ClampTimeout(timeout);
        }

        public abstract PublishProviderKind Kind { get; }

        /// <summary>Provider name used in messages ("Confluence", "GitHub", "Notion").</summary>
        protected abstract string ProviderName { get; }

        /// <summary>The per-call timeout actually used (clamped).</summary>
        internal TimeSpan EffectiveTimeout { get; }

        /// <summary>Test seam: replaces <see cref="EffectiveTimeout"/> without clamping (tests use milliseconds).</summary>
        internal TimeSpan? TimeoutOverride { get; set; }

        /// <summary>The <c>User-Agent</c> header value (<c>MermaidDiagramApp/&lt;version&gt;</c>).</summary>
        protected static string UserAgent => UserAgentValue.Value;

        /// <summary>Clamps a timeout to 5–120 s; null, zero, negative or infinite → 30 s.</summary>
        public static TimeSpan ClampTimeout(TimeSpan? timeout)
        {
            if (timeout is not { } value || value <= TimeSpan.Zero || value == Timeout.InfiniteTimeSpan)
                return TimeSpan.FromSeconds(DefaultTimeoutSeconds);
            var seconds = System.Math.Clamp(value.TotalSeconds, MinTimeoutSeconds, MaxTimeoutSeconds);
            return TimeSpan.FromSeconds(seconds);
        }

        public abstract PublishDryRun BuildDryRun(PublishRequest request, PublishFileState? state);

        public abstract Task<PublishConnectionTestResult> TestConnectionAsync(PublishTargetProfile profile, string token, CancellationToken ct);

        public abstract Task<PublishResult> PublishAsync(PublishRequest request, PublishFileState? state, string token, CancellationToken ct);

        #region Helpers for derived clients

        /// <summary>Redacts (known secrets + patterns) and truncates any text shown to the user.</summary>
        protected static string Clean(string? text, IReadOnlyList<string> knownSecrets) =>
            LogSanitizer.Sanitize(AiSecretRedactor.Redact(text, knownSecrets), MaxMessageLength);

        /// <summary>A failed publish result with a cleaned message.</summary>
        protected static PublishResult Fail(PublishErrorKind kind, string message, IReadOnlyList<string> knownSecrets, TimeSpan? retryAfter = null) =>
            new(false, kind, Clean(message, knownSecrets), null, null, null, false, retryAfter);

        /// <summary>A failed connection test with a cleaned message.</summary>
        protected static PublishConnectionTestResult TestFail(PublishErrorKind kind, string message, IReadOnlyList<string> knownSecrets) =>
            new(false, kind, Clean(message, knownSecrets));

        /// <summary>An invalid dry run.</summary>
        protected static PublishDryRun InvalidDryRun(string error) =>
            new(false, AiSecretRedactor.RedactPatterns(error), Array.Empty<PublishPlannedCall>(), AiSecretRedactor.RedactPatterns(error));

        /// <summary>Known secrets for a bare token (empty when null).</summary>
        protected static string[] Secrets(params string?[] values) =>
            values.Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).ToArray();

        /// <summary>Builds a request with the given headers (Authorization included) and optional content.</summary>
        protected static HttpRequestMessage CreateRequest(HttpMethod method, string url, IEnumerable<KeyValuePair<string, string>> headers, HttpContent? content = null)
        {
            var message = new HttpRequestMessage(method, new Uri(url, UriKind.Absolute)) { Content = content };
            foreach (var header in headers)
            {
                message.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            return message;
        }

        /// <summary>A UTF-8 JSON request body.</summary>
        protected static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

        /// <summary>Headers for a dry run: the Authorization value replaced by <see cref="RedactedHeaderValue"/>.</summary>
        protected static IReadOnlyList<KeyValuePair<string, string>> RedactHeaders(IEnumerable<KeyValuePair<string, string>> headers) =>
            headers.Select(h => string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase)
                ? new KeyValuePair<string, string>(h.Key, RedactedHeaderValue)
                : h).ToList();

        /// <summary>A dry-run body preview: secrets redacted, cut to 8 KB with a "… (N more bytes)" line.</summary>
        protected static string PreviewBody(string? body, IReadOnlyList<string>? knownSecrets = null)
        {
            var text = AiSecretRedactor.Redact(body, knownSecrets);
            var bytes = Encoding.UTF8.GetByteCount(text);
            if (bytes <= MaxBodyPreviewBytes) return text;

            // Cut on a character boundary at or below the byte budget.
            var length = System.Math.Min(text.Length, MaxBodyPreviewBytes);
            while (length > 0 && Encoding.UTF8.GetByteCount(text.AsSpan(0, length)) > MaxBodyPreviewBytes) length--;
            if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
            var kept = text.Substring(0, length);
            var more = bytes - Encoding.UTF8.GetByteCount(kept);
            return kept + "\n… (" + more.ToString(CultureInfo.InvariantCulture) + " more bytes)";
        }

        /// <summary>A human size: "812 B", "18.3 KB", "2.4 MB".</summary>
        protected static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return (bytes / (1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        /// <summary>A planned call with the Authorization header redacted and the body previewed.</summary>
        protected static PublishPlannedCall Planned(string method, string url, IEnumerable<KeyValuePair<string, string>> headers, string? body, string purpose, long? bodyBytes = null) =>
            new(method, url, RedactHeaders(headers), body == null ? null : PreviewBody(body),
                bodyBytes ?? (body == null ? null : Encoding.UTF8.GetByteCount(body)), purpose);

        /// <summary>UTC "yyyy-MM-dd HH:mm" used in published metadata lines.</summary>
        protected static string FormatUtc(DateTimeOffset value) =>
            value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        /// <summary>Reads a string property or null (no exceptions for missing/wrong kinds).</summary>
        protected static string? GetString(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        /// <summary>Reads a property of the given kind or returns false.</summary>
        protected static bool TryGet(JsonElement element, string name, JsonValueKind kind, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value) && value.ValueKind == kind) return true;
            value = default;
            return false;
        }

        /// <summary>Reads an integer property (number or numeric string) or null.</summary>
        protected static long? GetInt64(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
            return null;
        }

        /// <summary>A string or number property as an invariant string, or null.</summary>
        protected static string? GetIdString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
        }

        /// <summary>Exceptions JsonElement accessors throw for unexpected shapes.</summary>
        protected static bool IsShapeException(Exception ex) =>
            ex is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException or ArgumentException;

        /// <summary>Extracts the provider's error message (<c>message</c>, <c>error.message</c>, <c>errorMessages[0]</c>) from an error body.</summary>
        protected virtual string? ExtractProviderMessage(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            var trimmed = body.Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    using var document = JsonDocument.Parse(trimmed);
                    var root = document.RootElement;
                    if (TryGet(root, "error", JsonValueKind.Object, out var error) && GetString(error, "message") is { } nested) return nested;
                    if (GetString(root, "message") is { } message) return message;
                    if (TryGet(root, "errorMessages", JsonValueKind.Array, out var list) && list.GetArrayLength() > 0 && list[0].ValueKind == JsonValueKind.String)
                        return list[0].GetString();
                    return GetString(root, "error");
                }
                catch (JsonException)
                {
                    return null;
                }
            }
            // Plain-text bodies are shown (redacted, truncated); HTML error pages are not.
            return trimmed.StartsWith("<", StringComparison.Ordinal) ? null : trimmed;
        }

        #endregion

        #region Send + status mapping

        /// <summary>
        /// Sends <paramref name="message"/> with the User-Agent added. Never throws for HTTP, network,
        /// timeout or cancel; failures carry a mapped kind and a default (already redacted) message.
        /// </summary>
        protected async Task<PublishHttpResponse> SendAsync(HttpRequestMessage message, IReadOnlyList<string> knownSecrets, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return PublishHttpResponse.Fail(PublishErrorKind.Cancelled, null, "The publish was cancelled.", null, null);
            if (!message.Headers.Contains("User-Agent")) message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

            var timeout = TimeoutOverride ?? EffectiveTimeout;
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            try
            {
                using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var (body, tooLarge) = await ReadCappedAsync(response.Content, linked.Token).ConfigureAwait(false);

                if (status >= 300 && status <= 399)
                {
                    return PublishHttpResponse.Fail(PublishErrorKind.UnexpectedResponse, status,
                        Clean($"The server redirected the request (HTTP {status}); check the base URL.", knownSecrets), null, null);
                }
                if (response.IsSuccessStatusCode)
                {
                    if (tooLarge)
                        return PublishHttpResponse.Fail(PublishErrorKind.UnexpectedResponse, status, Clean($"The {ProviderName} response was larger than 4 MB.", knownSecrets), null, null);
                    return PublishHttpResponse.Ok(body ?? string.Empty, status);
                }

                var rateLimitExhausted = HeaderValue(response, "x-ratelimit-remaining") == "0";
                var kind = MapStatus(status, rateLimitExhausted);
                var retryAfter = ParseRetryAfter(response.Headers.RetryAfter, DateTimeOffset.UtcNow)
                                 ?? (kind == PublishErrorKind.RateLimited ? ParseRateLimitReset(HeaderValue(response, "x-ratelimit-reset"), DateTimeOffset.UtcNow) : null);
                var detail = CleanDetail(tooLarge ? null : ExtractProviderMessage(body), knownSecrets);
                var text = DefaultMessage(kind, status, detail, retryAfter);
                return PublishHttpResponse.Fail(kind, status, Clean(text, knownSecrets), detail, retryAfter);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return PublishHttpResponse.Fail(PublishErrorKind.Cancelled, null, "The publish was cancelled.", null, null);
            }
            catch (OperationCanceledException)
            {
                return PublishHttpResponse.Fail(PublishErrorKind.Timeout, null, Clean($"{ProviderName} didn't answer within {FormatTimeout(timeout)}.", knownSecrets), null, null);
            }
            catch (HttpRequestException ex)
            {
                return PublishHttpResponse.Fail(PublishErrorKind.Network, null, Clean($"Couldn't reach {HostOf(message)}: {ex.Message}", knownSecrets), null, null);
            }
            catch (IOException ex)
            {
                return PublishHttpResponse.Fail(PublishErrorKind.Network, null, Clean($"The connection to {HostOf(message)} failed: {ex.Message}", knownSecrets), null, null);
            }
        }

        /// <summary>
        /// HTTP status → error kind: 400 InvalidConfig, 401 Unauthorized, 403 Forbidden (RateLimited when
        /// the rate limit is exhausted), 404 NotFound, 408 Timeout, 409 Conflict, 413 PayloadTooLarge,
        /// 429 RateLimited, 3xx and other 4xx UnexpectedResponse, 5xx ServerError, 2xx None.
        /// </summary>
        internal static PublishErrorKind MapStatus(int status, bool rateLimitExhausted = false)
        {
            if (status >= 200 && status <= 299) return PublishErrorKind.None;
            return status switch
            {
                400 => PublishErrorKind.InvalidConfig,
                401 => PublishErrorKind.Unauthorized,
                403 => rateLimitExhausted ? PublishErrorKind.RateLimited : PublishErrorKind.Forbidden,
                404 => PublishErrorKind.NotFound,
                408 => PublishErrorKind.Timeout,
                409 => PublishErrorKind.Conflict,
                413 => PublishErrorKind.PayloadTooLarge,
                429 => PublishErrorKind.RateLimited,
                >= 500 and <= 599 => PublishErrorKind.ServerError,
                _ => PublishErrorKind.UnexpectedResponse,
            };
        }

        /// <summary>Parses <c>Retry-After</c> (seconds or an HTTP date relative to <paramref name="now"/>); never negative.</summary>
        internal static TimeSpan? ParseRetryAfter(RetryConditionHeaderValue? retryAfter, DateTimeOffset now)
        {
            if (retryAfter == null) return null;
            TimeSpan? wait = retryAfter.Delta;
            if (wait == null && retryAfter.Date is DateTimeOffset date) wait = date - now;
            if (wait == null) return null;
            return wait.Value < TimeSpan.Zero ? TimeSpan.Zero : wait.Value;
        }

        /// <summary>Parses GitHub's <c>x-ratelimit-reset</c> (Unix seconds) into a wait time.</summary>
        internal static TimeSpan? ParseRateLimitReset(string? value, DateTimeOffset now)
        {
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch) || epoch <= 0) return null;
            try
            {
                var wait = DateTimeOffset.FromUnixTimeSeconds(epoch) - now;
                return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        /// <summary>The generic message for a failed status (clients replace it with more specific text where they can).</summary>
        protected virtual string DefaultMessage(PublishErrorKind kind, int status, string? detail, TimeSpan? retryAfter)
        {
            string WithDetail(string text) => string.IsNullOrWhiteSpace(detail) ? text : text + ": " + detail;
            return kind switch
            {
                PublishErrorKind.InvalidConfig => WithDetail($"{ProviderName} rejected the request (HTTP {status})"),
                PublishErrorKind.Unauthorized => $"{ProviderName} rejected the token ({status}). Check the token and try again.",
                PublishErrorKind.Forbidden => WithDetail($"{ProviderName} denied access ({status})"),
                PublishErrorKind.NotFound => WithDetail($"{ProviderName}: not found ({status})"),
                PublishErrorKind.Conflict => WithDetail($"{ProviderName} reported a conflict ({status})"),
                PublishErrorKind.PayloadTooLarge => $"The diagram is too large for {ProviderName} ({status}).",
                PublishErrorKind.RateLimited => RateLimitText(status, retryAfter),
                PublishErrorKind.Timeout => $"{ProviderName} timed out (HTTP {status}).",
                PublishErrorKind.ServerError => WithDetail($"{ProviderName} had a server error (HTTP {status})"),
                _ => WithDetail($"{ProviderName} returned HTTP {status}"),
            };
        }

        /// <summary>"Rate limit reached (429). Retry after N seconds."</summary>
        protected string RateLimitText(int status, TimeSpan? retryAfter)
        {
            var text = $"{ProviderName} rate limit reached ({status}).";
            if (retryAfter is { } wait)
            {
                var seconds = (long)System.Math.Ceiling(wait.TotalSeconds);
                text += $" Retry after {seconds.ToString(CultureInfo.InvariantCulture)} {(seconds == 1 ? "second" : "seconds")}.";
            }
            return text;
        }

        // Redact the whole detail first (so a token can't be cut in half and survive), then truncate.
        private static string? CleanDetail(string? detail, IReadOnlyList<string> knownSecrets)
        {
            if (string.IsNullOrWhiteSpace(detail)) return null;
            var redacted = AiSecretRedactor.Redact(detail.Trim(), knownSecrets);
            var cut = LogSanitizer.Sanitize(redacted, MaxErrorMessageLength);
            return AiSecretRedactor.Redact(cut, knownSecrets);
        }

        private static string? HeaderValue(HttpResponseMessage response, string name) =>
            response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault()?.Trim() : null;

        private static string FormatTimeout(TimeSpan timeout) =>
            timeout.TotalSeconds >= 1
                ? ((long)System.Math.Round(timeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture) + " seconds"
                : ((long)timeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms";

        private static string HostOf(HttpRequestMessage message) => message.RequestUri?.Host ?? "the server";

        private static async Task<(string? Body, bool TooLarge)> ReadCappedAsync(HttpContent? content, CancellationToken ct)
        {
            if (content == null) return (string.Empty, false);
            if (content.Headers.ContentLength is long length && length > MaxResponseBytes) return (null, true);

            using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) return (null, true);
                buffer.Write(chunk, 0, read);
            }
            var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            return (text.TrimStart('\uFEFF'), false);
        }

        #endregion
    }

    /// <summary>Outcome of one publish HTTP call (body only on success; message already redacted on failure).</summary>
    internal sealed class PublishHttpResponse
    {
        private PublishHttpResponse(bool success, int? status, string body, PublishErrorKind kind, string message, string? detail, TimeSpan? retryAfter)
        {
            Success = success;
            Status = status;
            Body = body;
            Kind = kind;
            Message = message;
            Detail = detail;
            RetryAfter = retryAfter;
        }

        public bool Success { get; }
        public int? Status { get; }
        public string Body { get; }
        public PublishErrorKind Kind { get; }
        public string Message { get; }

        /// <summary>The provider's own error message (redacted, ≤ 300 chars), or null.</summary>
        public string? Detail { get; }

        public TimeSpan? RetryAfter { get; }

        public static PublishHttpResponse Ok(string body, int status) => new(true, status, body, PublishErrorKind.None, string.Empty, null, null);

        public static PublishHttpResponse Fail(PublishErrorKind kind, int? status, string message, string? detail, TimeSpan? retryAfter) =>
            new(false, status, string.Empty, kind, message, detail, retryAfter);

        public override string ToString() => $"PublishHttpResponse {{ Success = {Success}, Status = {Status}, Kind = {Kind} }}";
    }
}
