using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Shared HTTP plumbing for the AI provider clients (spec §3.1.3): one <see cref="HttpClient"/> over
    /// an injected handler (never disposed here), a linked per-request timeout so a timeout is told apart
    /// from a user cancel, a 2 MB response cap, HTTP status and exception mapping, and redaction of every
    /// error message. Never throws from <see cref="CompleteAsync"/> or <see cref="TestConnectionAsync"/>.
    /// </summary>
    /// <remarks>
    /// A successful response with empty text is returned as <c>Success = true</c> with <c>Text = ""</c>;
    /// the Copilot service turns that into <see cref="AiErrorKind.EmptyResult"/>.
    /// The key is only ever sent in a request header, never in the URL, and request/response bodies and
    /// headers are never logged.
    /// </remarks>
    internal abstract class AiHttpProviderClientBase : IAiStreamingProviderClient
    {
        /// <summary>Largest response body read (bigger → <see cref="AiErrorKind.TooLarge"/>).</summary>
        public const int MaxResponseBytes = 2 * 1024 * 1024;

        /// <summary>Longest error message returned to callers.</summary>
        public const int MaxErrorMessageLength = 300;

        /// <summary>Most model ids returned by a connection test.</summary>
        public const int MaxListedModels = 500;

        private static readonly Lazy<string> UserAgentValue =
            new(() => AppUpdateService.GetUserAgent(AppUpdateService.GetInstalledVersion()));

        private static readonly JsonSerializerOptions BodyOptions = new() { WriteIndented = false };

        private readonly HttpClient _http;
        private readonly string? _apiKey;

        protected AiHttpProviderClientBase(AiProviderConfig config, string? apiKey, HttpMessageHandler handler, TimeSpan? timeoutOverride)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
            _http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            TimeoutOverride = timeoutOverride;
        }

        public abstract AiProviderKind Kind { get; }

        /// <summary>The configuration this client was created with.</summary>
        public AiProviderConfig Config { get; }

        /// <summary>Test seam: replaces the clamped <see cref="AiProviderConfig.TimeoutSeconds"/>.</summary>
        internal TimeSpan? TimeoutOverride { get; set; }

        /// <summary>The per-request timeout actually used.</summary>
        internal TimeSpan EffectiveTimeout =>
            TimeoutOverride ?? TimeSpan.FromSeconds(AiProviderDefaults.ClampTimeout(Config.TimeoutSeconds));

        /// <summary>The trimmed API key, or null.</summary>
        protected string? ApiKey => _apiKey;

        /// <summary>The endpoint without trailing slashes.</summary>
        protected string BaseEndpoint => (Config.Endpoint ?? string.Empty).Trim().TrimEnd('/');

        protected string DisplayName => AiProviderDefaults.GetDisplayName(Kind);

        /// <summary>Path (relative to <see cref="BaseEndpoint"/>) of the model-list endpoint.</summary>
        protected abstract string ModelsPath { get; }

        /// <summary>Builds the completion request (URL, body). Auth headers are added by the base.</summary>
        protected abstract HttpRequestMessage CreateCompletionRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens);

        /// <summary>Parses a 2xx completion body. May throw on unexpected shapes (mapped to BadResponse).</summary>
        protected abstract AiCompletionResponse ParseCompletion(JsonElement root, string model);

        /// <summary>Parses a 2xx model-list body.</summary>
        protected abstract IEnumerable<string?> ParseModelList(JsonElement root);

        /// <summary>Adds the provider's auth headers (the key is never put in the URL).</summary>
        protected abstract void AddAuthHeaders(HttpRequestMessage message);

        /// <summary>Extra provider-specific model check (null = fine).</summary>
        protected virtual string? ValidateProviderModel(string model) => null;

        /// <summary>
        /// Builds the streaming completion request (v2.0); null = this provider doesn't stream and
        /// <see cref="StreamAsync"/> falls back to <see cref="CompleteAsync"/> (one final chunk).
        /// Auth headers are added by the base.
        /// </summary>
        protected virtual HttpRequestMessage? CreateStreamingRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens) => null;

        /// <summary>A fresh decoder for this provider's streaming format (one per request).</summary>
        internal virtual IAiStreamDecoder CreateStreamDecoder() => new OpenAiStreamDecoder(DisplayName);

        /// <inheritdoc />
        public async Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct)
        {
            var stopwatch = Stopwatch.StartNew();
            var model = (request == null || string.IsNullOrWhiteSpace(request.Model) ? Config.Model : request.Model)?.Trim() ?? string.Empty;
            try
            {
                if (request == null) return Failure(AiErrorKind.InvalidConfig, "No AI request was given.", null, model, stopwatch);

                var precheck = Precheck(model, checkModel: true);
                if (precheck != null) return Failure(precheck.Value.Kind, precheck.Value.Message, null, model, stopwatch);

                var temperature = AiProviderDefaults.ClampTemperature(request.Temperature);
                var maxTokens = AiProviderDefaults.ClampMaxOutputTokens(request.MaxOutputTokens);
                using var message = CreateCompletionRequest(request, model, temperature, maxTokens);
                PrepareHeaders(message);

                var outcome = await SendAsync(message, model, ct).ConfigureAwait(false);
                if (!outcome.Success) return Failure(outcome.Kind, outcome.Message, outcome.Status, model, stopwatch);

                AiCompletionResponse parsed;
                try
                {
                    using var document = JsonDocument.Parse(outcome.Body);
                    parsed = ParseCompletion(document.RootElement, model);
                }
                catch (JsonException)
                {
                    return Failure(AiErrorKind.BadResponse, $"{DisplayName} returned a response that isn't valid JSON.", outcome.Status, model, stopwatch);
                }
                catch (Exception ex) when (IsShapeException(ex))
                {
                    return Failure(AiErrorKind.BadResponse, $"{DisplayName} returned an unexpected response.", outcome.Status, model, stopwatch);
                }

                return parsed with
                {
                    ErrorMessage = parsed.ErrorMessage == null ? null : Clean(parsed.ErrorMessage),
                    HttpStatus = parsed.HttpStatus ?? outcome.Status,
                    Elapsed = stopwatch.Elapsed,
                };
            }
            catch (Exception ex)
            {
                return Failure(AiErrorKind.Network, $"The AI request failed: {ex.Message}", null, model, stopwatch);
            }
        }

        /// <inheritdoc />
        public async Task<AiConnectionTestResult> TestConnectionAsync(CancellationToken ct)
        {
            try
            {
                var precheck = Precheck(Config.Model?.Trim() ?? string.Empty, checkModel: false);
                if (precheck != null) return new AiConnectionTestResult(false, Clean(precheck.Value.Message), Array.Empty<string>());

                using var message = CreateRequest(HttpMethod.Get, ModelsPath, null);
                PrepareHeaders(message);
                var outcome = await SendAsync(message, Config.Model ?? string.Empty, ct).ConfigureAwait(false);
                if (!outcome.Success) return new AiConnectionTestResult(false, outcome.Message, Array.Empty<string>());

                List<string> models;
                try
                {
                    using var document = JsonDocument.Parse(outcome.Body);
                    models = ParseModelList(document.RootElement)
                        .Where(m => !string.IsNullOrWhiteSpace(m))
                        .Select(m => LogSanitizer.Sanitize(m!.Trim(), AiEndpointValidator.MaxModelLength))
                        .Distinct(StringComparer.Ordinal)
                        .Take(MaxListedModels)
                        .ToList();
                }
                catch (JsonException)
                {
                    return new AiConnectionTestResult(false, Clean($"{DisplayName} returned a model list that isn't valid JSON."), Array.Empty<string>());
                }
                catch (Exception ex) when (IsShapeException(ex))
                {
                    return new AiConnectionTestResult(false, Clean($"{DisplayName} returned an unexpected model list."), Array.Empty<string>());
                }

                var noun = models.Count == 1 ? "model" : "models";
                return new AiConnectionTestResult(true, Clean($"Connected to {DisplayName}. {models.Count} {noun} available."), models);
            }
            catch (Exception ex)
            {
                return new AiConnectionTestResult(false, Clean($"The connection test failed: {ex.Message}"), Array.Empty<string>());
            }
        }

        /// <inheritdoc />
        public IAsyncEnumerable<AiStreamChunk> StreamAsync(AiCompletionRequest request, AiStreamOutcome outcome, CancellationToken ct) =>
            StreamCoreAsync(request, outcome ?? new AiStreamOutcome(), ct);

        /// <summary>
        /// Shared streaming loop (spec §3.2): same prechecks, status mapping and redaction as
        /// <see cref="CompleteAsync"/>; the timeout is an idle timeout (reset before every read); a user
        /// cancel ends with <see cref="AiErrorKind.Cancelled"/>; more than <see cref="MaxResponseBytes"/>
        /// streamed bytes ends with <see cref="AiErrorKind.TooLarge"/> and <c>WasTruncated</c>.
        /// </summary>
        private async IAsyncEnumerable<AiStreamChunk> StreamCoreAsync(AiCompletionRequest request, AiStreamOutcome outcome,
            [EnumeratorCancellation] CancellationToken ct)
        {
            var stopwatch = Stopwatch.StartNew();
            var model = (request == null || string.IsNullOrWhiteSpace(request.Model) ? Config.Model : request.Model)?.Trim() ?? string.Empty;
            if (request == null)
            {
                outcome.Response = Failure(AiErrorKind.InvalidConfig, "No AI request was given.", null, model, stopwatch);
                yield break;
            }

            var precheck = Precheck(model, checkModel: true);
            if (precheck != null)
            {
                outcome.Response = Failure(precheck.Value.Kind, precheck.Value.Message, null, model, stopwatch);
                yield break;
            }
            if (ct.IsCancellationRequested)
            {
                outcome.Response = Failure(AiErrorKind.Cancelled, "The request was cancelled.", null, model, stopwatch);
                yield break;
            }

            var temperature = AiProviderDefaults.ClampTemperature(request.Temperature);
            var maxTokens = AiProviderDefaults.ClampMaxOutputTokens(request.MaxOutputTokens);
            HttpRequestMessage? message;
            try
            {
                message = CreateStreamingRequest(request, model, temperature, maxTokens);
            }
            catch (Exception ex)
            {
                outcome.Response = Failure(AiErrorKind.InvalidConfig, $"The AI request couldn't be built: {ex.Message}", null, model, stopwatch);
                yield break;
            }

            if (message == null)
            {
                var buffered = await CompleteAsync(request, ct).ConfigureAwait(false);
                outcome.Response = buffered;
                if (buffered.Success) yield return new AiStreamChunk(buffered.Text ?? string.Empty, true, buffered.FinishReason);
                yield break;
            }

            using (message)
            {
                PrepareHeaders(message, streaming: true);
                var timeout = EffectiveTimeout;
                using var timeoutCts = new CancellationTokenSource(timeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

                var open = await OpenStreamAsync(message, model, timeout, linked.Token, ct).ConfigureAwait(false);
                if (open.Failure != null)
                {
                    outcome.Response = Failure(open.Failure.Kind, open.Failure.Message, open.Failure.Status, model, stopwatch);
                    yield break;
                }

                using var response = open.Response!;
                using var stream = open.Stream!;
                var status = (int)response.StatusCode;
                var decoder = CreateStreamDecoder();
                var reader = new AiSseLineReader(skipComments: !decoder.IsLineDelimitedJson);
                var text = new StringBuilder();
                string? finish = null;
                var buffer = new byte[16 * 1024];
                long total = 0;
                var done = false;

                while (!done)
                {
                    if (ct.IsCancellationRequested)
                    {
                        outcome.Response = Failure(AiErrorKind.Cancelled, "The request was cancelled.", null, model, stopwatch);
                        yield break;
                    }

                    timeoutCts.CancelAfter(timeout);
                    var read = await ReadChunkAsync(stream, buffer, timeout, message, linked.Token, ct).ConfigureAwait(false);
                    if (read.Failure != null)
                    {
                        outcome.Response = Failure(read.Failure.Kind, read.Failure.Message, read.Failure.Status ?? status, model, stopwatch);
                        yield break;
                    }

                    var endOfStream = read.Count == 0;
                    IReadOnlyList<string> lines;
                    if (endOfStream)
                    {
                        lines = reader.Complete();
                    }
                    else
                    {
                        total += read.Count;
                        if (total > MaxResponseBytes)
                        {
                            outcome.Response = Failure(AiErrorKind.TooLarge, $"The {DisplayName} response was larger than 2 MB.", status, model, stopwatch)
                                with { WasTruncated = true };
                            yield break;
                        }
                        lines = reader.Feed(buffer.AsSpan(0, read.Count));
                    }

                    var results = new List<AiStreamDecodeResult>(lines.Count + 1);
                    foreach (var line in lines)
                    {
                        var decoded = decoder.Decode(line);
                        results.Add(decoded);
                        if (decoded.IsDone || decoded.IsError) break;
                    }
                    if (endOfStream && !results.Exists(r => r.IsDone || r.IsError)) results.Add(decoder.Complete());

                    foreach (var decoded in results)
                    {
                        if (decoded.IsError)
                        {
                            outcome.Response = Failure(decoded.ErrorKind, decoded.Error ?? $"{DisplayName} reported an error.", status, model, stopwatch);
                            yield break;
                        }
                        if (decoded.FinishReason != null) finish = decoded.FinishReason;
                        if (!string.IsNullOrEmpty(decoded.TextDelta))
                        {
                            text.Append(decoded.TextDelta);
                            yield return new AiStreamChunk(decoded.TextDelta, false, null);
                            if (ct.IsCancellationRequested)
                            {
                                outcome.Response = Failure(AiErrorKind.Cancelled, "The request was cancelled.", null, model, stopwatch);
                                yield break;
                            }
                        }
                        if (decoded.IsDone)
                        {
                            done = true;
                            break;
                        }
                    }
                    if (endOfStream) done = true;
                }

                outcome.Response = Ok(text.ToString(), model, finish) with { HttpStatus = status, Elapsed = stopwatch.Elapsed };
                yield return new AiStreamChunk(string.Empty, true, finish);
            }
        }

        private async Task<StreamOpen> OpenStreamAsync(HttpRequestMessage message, string model, TimeSpan timeout, CancellationToken linked, CancellationToken ct)
        {
            HttpResponseMessage? response = null;
            try
            {
                response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                {
                    var (body, tooLarge) = await ReadCappedAsync(response.Content, linked).ConfigureAwait(false);
                    var mapped = MapStatus(status, tooLarge ? null : body, response.Headers.RetryAfter, model);
                    response.Dispose();
                    return StreamOpen.Fail(mapped.Kind, mapped.Message, status);
                }
                if (response.Content.Headers.ContentLength is long length && length > MaxResponseBytes)
                {
                    response.Dispose();
                    return StreamOpen.Fail(AiErrorKind.TooLarge, Clean($"The {DisplayName} response was larger than 2 MB."), status);
                }
                var stream = await response.Content.ReadAsStreamAsync(linked).ConfigureAwait(false);
                return new StreamOpen(response, stream, null);
            }
            catch (Exception ex)
            {
                response?.Dispose();
                var failure = MapTransportException(ex, timeout, message, ct);
                return StreamOpen.Fail(failure.Kind, failure.Message, null);
            }
        }

        private async Task<ChunkRead> ReadChunkAsync(Stream stream, byte[] buffer, TimeSpan timeout, HttpRequestMessage message, CancellationToken linked, CancellationToken ct)
        {
            try
            {
                var count = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), linked).ConfigureAwait(false);
                return new ChunkRead(count, null);
            }
            catch (Exception ex)
            {
                var failure = MapTransportException(ex, timeout, message, ct);
                return new ChunkRead(0, new StreamFailure(failure.Kind, failure.Message, null));
            }
        }

        private (AiErrorKind Kind, string Message) MapTransportException(Exception ex, TimeSpan timeout, HttpRequestMessage message, CancellationToken ct) => ex switch
        {
            OperationCanceledException when ct.IsCancellationRequested => (AiErrorKind.Cancelled, Clean("The request was cancelled.")),
            OperationCanceledException => (AiErrorKind.Timeout, Clean($"{DisplayName} didn't answer within {FormatTimeout(timeout)}.")),
            HttpRequestException => (AiErrorKind.Network, Clean($"Couldn't reach {HostOf(message)}: {ex.Message}")),
            IOException => (AiErrorKind.Network, Clean($"The connection to {HostOf(message)} failed: {ex.Message}")),
            _ => (AiErrorKind.Network, Clean($"The AI request failed: {ex.Message}")),
        };

        private sealed record StreamFailure(AiErrorKind Kind, string Message, int? Status);

        private sealed record StreamOpen(HttpResponseMessage? Response, Stream? Stream, StreamFailure? Failure)
        {
            public static StreamOpen Fail(AiErrorKind kind, string message, int? status) => new(null, null, new StreamFailure(kind, message, status));
        }

        private sealed record ChunkRead(int Count, StreamFailure? Failure);

        // Exceptions JsonElement accessors throw for unexpected shapes.
        private static bool IsShapeException(Exception ex) =>
            ex is InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException;

        /// <summary>Redacts (known key + patterns) and sanitizes (300 chars) any text shown to the user.</summary>
        protected string Clean(string? text)
        {
            var known = _apiKey == null ? Array.Empty<string>() : new[] { _apiKey };
            return LogSanitizer.Sanitize(AiSecretRedactor.Redact(text, known), MaxErrorMessageLength);
        }

        /// <summary>A new request for <c>{BaseEndpoint}{path}</c> with an optional JSON body.</summary>
        protected HttpRequestMessage CreateRequest(HttpMethod method, string path, JsonNode? body)
        {
            var message = new HttpRequestMessage(method, new Uri(BaseEndpoint + path, UriKind.Absolute));
            if (body != null)
            {
                message.Content = new StringContent(body.ToJsonString(BodyOptions), Encoding.UTF8, "application/json");
            }
            return message;
        }

        /// <summary>A successful completion response.</summary>
        protected static AiCompletionResponse Ok(string text, string model, string? finishReason) =>
            new(true, text, model, AiErrorKind.None, null, null) { FinishReason = finishReason };

        /// <summary>A failed completion response parsed from a 2xx body (message is cleaned by the base).</summary>
        protected static AiCompletionResponse ParsedFailure(AiErrorKind kind, string message, string model, string? finishReason = null) =>
            new(false, string.Empty, model, kind, message, null) { FinishReason = finishReason };

        /// <summary>Reads a string property or returns null (no exceptions for missing/wrong kinds).</summary>
        protected static string? GetString(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        /// <summary>Reads an object/array property or returns false.</summary>
        protected static bool TryGet(JsonElement element, string name, JsonValueKind kind, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value) && value.ValueKind == kind) return true;
            value = default;
            return false;
        }

        /// <summary>Extracts a provider error message from a JSON error body (several common shapes).</summary>
        protected virtual string? ExtractProviderError(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            var trimmed = body.Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    using var document = JsonDocument.Parse(trimmed);
                    var root = document.RootElement;
                    if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
                    if (TryGet(root, "error", JsonValueKind.Object, out var error))
                    {
                        return GetString(error, "message") ?? GetString(error, "type");
                    }
                    return GetString(root, "error") ?? GetString(root, "message") ?? GetString(root, "detail");
                }
                catch (JsonException)
                {
                    // fall through to the raw text
                }
            }
            // Plain-text bodies are shown (redacted and truncated); HTML error pages are not.
            return trimmed.StartsWith("<", StringComparison.Ordinal) ? null : trimmed;
        }

        private void PrepareHeaders(HttpRequestMessage message, bool streaming = false)
        {
            message.Headers.TryAddWithoutValidation("User-Agent", UserAgentValue.Value);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (streaming)
            {
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));
            }
            AddAuthHeaders(message);
        }

        private (AiErrorKind Kind, string Message)? Precheck(string model, bool checkModel)
        {
            var warnings = new List<string>();
            var endpointError = AiEndpointValidator.ValidateEndpoint(Kind, Config.Endpoint, warnings);
            if (endpointError != null) return (AiErrorKind.InvalidConfig, endpointError);

            if (checkModel)
            {
                var modelError = AiEndpointValidator.ValidateModel(model) ?? ValidateProviderModel(model);
                if (modelError != null) return (AiErrorKind.InvalidConfig, modelError);
            }

            if (AiProviderDefaults.RequiresApiKey(Kind) && _apiKey == null)
            {
                return (AiErrorKind.MissingKey, $"Add your {DisplayName} API key in AI Copilot Settings");
            }
            return null;
        }

        private AiCompletionResponse Failure(AiErrorKind kind, string message, int? status, string model, Stopwatch stopwatch) =>
            new(false, string.Empty, model, kind, Clean(message), status) { Elapsed = stopwatch.Elapsed };

        private async Task<HttpOutcome> SendAsync(HttpRequestMessage message, string model, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return HttpOutcome.Fail(AiErrorKind.Cancelled, Clean("The request was cancelled."), null);

            var timeout = EffectiveTimeout;
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            try
            {
                using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var (body, tooLarge) = await ReadCappedAsync(response.Content, linked.Token).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    if (tooLarge) return HttpOutcome.Fail(AiErrorKind.TooLarge, Clean($"The {DisplayName} response was larger than 2 MB."), status);
                    if (string.IsNullOrWhiteSpace(body)) return HttpOutcome.Fail(AiErrorKind.BadResponse, Clean($"{DisplayName} returned an empty response."), status);
                    return HttpOutcome.Ok(body, status);
                }
                return MapStatus(status, tooLarge ? null : body, response.Headers.RetryAfter, model);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return HttpOutcome.Fail(AiErrorKind.Cancelled, Clean("The request was cancelled."), null);
            }
            catch (OperationCanceledException)
            {
                return HttpOutcome.Fail(AiErrorKind.Timeout, Clean($"{DisplayName} didn't answer within {FormatTimeout(timeout)}."), null);
            }
            catch (HttpRequestException ex)
            {
                return HttpOutcome.Fail(AiErrorKind.Network, Clean($"Couldn't reach {HostOf(message)}: {ex.Message}"), null);
            }
            catch (IOException ex)
            {
                return HttpOutcome.Fail(AiErrorKind.Network, Clean($"The connection to {HostOf(message)} failed: {ex.Message}"), null);
            }
        }

        private HttpOutcome MapStatus(int status, string? body, RetryConditionHeaderValue? retryAfter, string model)
        {
            var detail = ExtractProviderError(body);
            string WithDetail(string text) => string.IsNullOrWhiteSpace(detail) ? text : text + ": " + detail;

            switch (status)
            {
                case 400:
                    return HttpOutcome.Fail(AiErrorKind.BadResponse, Clean(WithDetail($"{DisplayName} rejected the request (HTTP 400)")), status);
                case 401:
                    return HttpOutcome.Fail(AiErrorKind.Unauthorized, Clean("The API key was rejected"), status);
                case 403:
                    return HttpOutcome.Fail(AiErrorKind.Forbidden, Clean(WithDetail($"Access denied by {DisplayName} (HTTP 403)")), status);
                case 404:
                    return HttpOutcome.Fail(AiErrorKind.NotFound, Clean($"Model or endpoint not found: {model}"), status);
                case 408:
                case 504:
                    return HttpOutcome.Fail(AiErrorKind.Timeout, Clean($"{DisplayName} timed out (HTTP {status})"), status);
                case 413:
                    return HttpOutcome.Fail(AiErrorKind.TooLarge, Clean($"The request is too large for {DisplayName} (HTTP 413)"), status);
                case 429:
                    var retry = FormatRetryAfter(retryAfter);
                    var text = retry == null ? "Rate limit reached (HTTP 429)" : $"Rate limit reached (HTTP 429). Retry after {retry}";
                    return HttpOutcome.Fail(AiErrorKind.RateLimited, Clean(WithDetail(text)), status);
            }

            if (status >= 500 && status <= 599)
            {
                return HttpOutcome.Fail(AiErrorKind.ServerError, Clean(WithDetail($"{DisplayName} had a server error (HTTP {status})")), status);
            }
            return HttpOutcome.Fail(AiErrorKind.BadResponse, Clean(WithDetail($"{DisplayName} returned HTTP {status}")), status);
        }

        private static string? FormatRetryAfter(RetryConditionHeaderValue? retryAfter)
        {
            if (retryAfter == null) return null;
            TimeSpan? wait = retryAfter.Delta;
            if (wait == null && retryAfter.Date is DateTimeOffset date) wait = date - DateTimeOffset.UtcNow;
            if (wait == null) return null;
            var seconds = (long)System.Math.Ceiling(System.Math.Max(0, wait.Value.TotalSeconds));
            return seconds.ToString(CultureInfo.InvariantCulture) + (seconds == 1 ? " second" : " seconds");
        }

        private static string FormatTimeout(TimeSpan timeout) =>
            timeout.TotalSeconds >= 1
                ? ((long)System.Math.Round(timeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture) + " seconds"
                : ((long)timeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms";

        private static string HostOf(HttpRequestMessage message) => message.RequestUri?.Host ?? "the provider";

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
            return (text.TrimStart('﻿'), false);
        }

        private sealed class HttpOutcome
        {
            private HttpOutcome(bool success, string body, AiErrorKind kind, string message, int? status)
            {
                Success = success;
                Body = body;
                Kind = kind;
                Message = message;
                Status = status;
            }

            public bool Success { get; }
            public string Body { get; }
            public AiErrorKind Kind { get; }
            public string Message { get; }
            public int? Status { get; }

            public static HttpOutcome Ok(string body, int status) => new(true, body, AiErrorKind.None, string.Empty, status);

            public static HttpOutcome Fail(AiErrorKind kind, string message, int? status) => new(false, string.Empty, kind, message, status);
        }
    }
}
