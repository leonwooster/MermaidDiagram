using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Splits a byte stream into text lines for the streaming decoders (spec §3.2). UTF-8 safe across
    /// chunk boundaries (a line is decoded only once it is complete), accepts LF, CRLF and CR endings
    /// (a CR at the end of one chunk followed by LF in the next is one ending), drops a leading BOM,
    /// skips SSE comment lines (<c>:</c> …) when asked, and discards lines longer than
    /// <see cref="MaxLineBytes"/>. Empty lines are returned (they dispatch SSE events). Never throws.
    /// </summary>
    public sealed class AiSseLineReader
    {
        /// <summary>Longest accepted line in bytes (64 KB); longer lines are dropped whole.</summary>
        public const int MaxLineBytes = 64 * 1024;

        private readonly bool _skipComments;
        private readonly List<byte> _buffer = new();
        private bool _discarding;
        private bool _pendingCr;
        private bool _atStart = true;

        /// <param name="skipComments">True (SSE) drops lines starting with <c>:</c>; false (NDJSON) keeps them.</param>
        public AiSseLineReader(bool skipComments = true)
        {
            _skipComments = skipComments;
        }

        /// <summary>Lines dropped because they exceeded <see cref="MaxLineBytes"/>.</summary>
        public int OverlongLines { get; private set; }

        /// <summary>Total bytes fed so far.</summary>
        public long TotalBytes { get; private set; }

        /// <summary>Feeds the next chunk and returns the lines it completed (without terminators).</summary>
        public IReadOnlyList<string> Feed(ReadOnlySpan<byte> data)
        {
            var lines = new List<string>();
            TotalBytes += data.Length;
            foreach (var b in data)
            {
                if (_pendingCr)
                {
                    _pendingCr = false;
                    if (b == (byte)'\n') continue; // CRLF split across (or within) chunks
                }

                if (b == (byte)'\n' || b == (byte)'\r')
                {
                    if (b == (byte)'\r') _pendingCr = true;
                    EndLine(lines);
                    continue;
                }

                if (_discarding) continue;
                if (_buffer.Count >= MaxLineBytes)
                {
                    _discarding = true;
                    _buffer.Clear();
                    continue;
                }
                _buffer.Add(b);
            }
            return lines;
        }

        /// <summary>Feeds a whole string (UTF-8); test and fallback helper.</summary>
        public IReadOnlyList<string> Feed(string? text) => Feed(Encoding.UTF8.GetBytes(text ?? string.Empty));

        /// <summary>Ends the stream: returns the last unterminated line, if any.</summary>
        public IReadOnlyList<string> Complete()
        {
            var lines = new List<string>();
            _pendingCr = false;
            if (_buffer.Count > 0 || _discarding) EndLine(lines);
            return lines;
        }

        private void EndLine(List<string> lines)
        {
            if (_discarding)
            {
                _discarding = false;
                _buffer.Clear();
                OverlongLines++;
                _atStart = false;
                return;
            }

            var text = _buffer.Count == 0 ? string.Empty : Encoding.UTF8.GetString(_buffer.ToArray());
            _buffer.Clear();
            if (_atStart)
            {
                _atStart = false;
                if (text.Length > 0 && text[0] == '﻿') text = text.Substring(1);
            }
            if (_skipComments && text.Length > 0 && text[0] == ':') return;
            lines.Add(text);
        }
    }

    /// <summary>
    /// What one decoded line produced: new text, the end of the reply, a finish reason, or a provider
    /// error (<see cref="ErrorKind"/> != None; <see cref="Error"/> is unredacted — the client cleans it).
    /// </summary>
    internal readonly record struct AiStreamDecodeResult(string? TextDelta, bool IsDone, string? FinishReason, AiErrorKind ErrorKind, string? Error)
    {
        public static AiStreamDecodeResult None => default;

        public bool IsError => ErrorKind != AiErrorKind.None;

        public static AiStreamDecodeResult Text(string? delta, string? finish = null) => new(delta, false, finish, AiErrorKind.None, null);

        public static AiStreamDecodeResult Done(string? finish = null) => new(null, true, finish, AiErrorKind.None, null);

        public static AiStreamDecodeResult Fail(AiErrorKind kind, string message) => new(null, true, null, kind, message);
    }

    /// <summary>A pure, line-fed decoder for one provider's streaming format. Never throws.</summary>
    internal interface IAiStreamDecoder
    {
        /// <summary>True for NDJSON decoders (the line reader then keeps lines starting with <c>:</c>).</summary>
        bool IsLineDelimitedJson { get; }

        /// <summary>Lines that were not valid JSON or had an unexpected shape (ignored).</summary>
        int IgnoredLines { get; }

        /// <summary>Decodes one line (no terminator).</summary>
        AiStreamDecodeResult Decode(string line);

        /// <summary>End of stream: flushes a pending event; a stream that just stops counts as done.</summary>
        AiStreamDecodeResult Complete();
    }

    /// <summary>Assembles SSE events (<c>event:</c> + one or more <c>data:</c> lines, dispatched on a blank line).</summary>
    internal sealed class SseEventAssembler
    {
        private readonly StringBuilder _data = new();
        private string? _event;
        private bool _hasData;

        /// <summary>Feeds one line; returns the event when a blank line dispatches one.</summary>
        public (string? Event, string Data)? Feed(string? line)
        {
            if (string.IsNullOrEmpty(line)) return Dispatch();
            if (line[0] == ':') return null;

            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line.Substring(0, colon);
            var value = colon < 0 ? string.Empty : line.Substring(colon + 1);
            if (value.Length > 0 && value[0] == ' ') value = value.Substring(1);

            switch (field)
            {
                case "event":
                    _event = value;
                    break;
                case "data":
                    if (_hasData) _data.Append('\n');
                    _data.Append(value);
                    _hasData = true;
                    break;
            }
            return null;
        }

        /// <summary>Dispatches the pending event (if it has data) and resets.</summary>
        public (string? Event, string Data)? Dispatch()
        {
            if (!_hasData)
            {
                _event = null;
                return null;
            }
            var result = (_event, _data.ToString());
            _event = null;
            _data.Clear();
            _hasData = false;
            return result;
        }
    }

    /// <summary>Shared SSE plumbing + JSON helpers for the SSE decoders.</summary>
    internal abstract class SseStreamDecoderBase : IAiStreamDecoder
    {
        private readonly SseEventAssembler _assembler = new();
        private bool _done;

        protected SseStreamDecoderBase(string displayName)
        {
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? "The AI provider" : displayName;
        }

        protected string DisplayName { get; }

        /// <summary>True once any non-empty text was produced.</summary>
        protected bool EmittedText { get; private set; }

        public bool IsLineDelimitedJson => false;

        public int IgnoredLines { get; protected set; }

        public AiStreamDecodeResult Decode(string line)
        {
            if (_done) return AiStreamDecodeResult.None;
            var ev = _assembler.Feed(line);
            return ev == null ? AiStreamDecodeResult.None : Handle(ev.Value.Event, ev.Value.Data);
        }

        public AiStreamDecodeResult Complete()
        {
            if (_done) return AiStreamDecodeResult.None;
            var ev = _assembler.Dispatch();
            if (ev != null)
            {
                var last = Handle(ev.Value.Event, ev.Value.Data);
                if (last.IsDone || last.IsError) return last;
                if (!string.IsNullOrEmpty(last.TextDelta))
                {
                    _done = true;
                    return new AiStreamDecodeResult(last.TextDelta, true, last.FinishReason ?? EndOfStreamFinish(), AiErrorKind.None, null);
                }
            }
            _done = true;
            return EndOfStream();
        }

        /// <summary>What a stream that ends without an explicit end marker means (default: done).</summary>
        protected virtual AiStreamDecodeResult EndOfStream() => AiStreamDecodeResult.Done(EndOfStreamFinish());

        protected virtual string? EndOfStreamFinish() => null;

        private AiStreamDecodeResult Handle(string? eventName, string data)
        {
            AiStreamDecodeResult result;
            try
            {
                result = HandleEvent(eventName, data);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException or ArgumentException)
            {
                IgnoredLines++;
                result = AiStreamDecodeResult.None;
            }
            if (!string.IsNullOrEmpty(result.TextDelta)) EmittedText = true;
            if (result.IsDone || result.IsError) _done = true;
            return result;
        }

        /// <summary>Handles one dispatched event (may throw on bad JSON; the event is then ignored).</summary>
        protected abstract AiStreamDecodeResult HandleEvent(string? eventName, string data);

        protected static string? GetString(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        protected static bool TryGet(JsonElement element, string name, JsonValueKind kind, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value) && value.ValueKind == kind) return true;
            value = default;
            return false;
        }

        /// <summary>Maps an error <c>type</c>/<c>code</c>/<c>status</c> string to an error kind.</summary>
        protected static AiErrorKind MapErrorType(string? type)
        {
            var t = type?.ToLowerInvariant() ?? string.Empty;
            if (t.Contains("overloaded") || t.Contains("server") || t.Contains("unavailable") || t.Contains("internal")) return AiErrorKind.ServerError;
            if (t.Contains("rate") || t.Contains("resource_exhausted") || t.Contains("quota")) return AiErrorKind.RateLimited;
            if (t.Contains("authentication") || t.Contains("unauthenticated") || t.Contains("invalid_api_key")) return AiErrorKind.Unauthorized;
            if (t.Contains("permission")) return AiErrorKind.Forbidden;
            if (t.Contains("not_found")) return AiErrorKind.NotFound;
            return AiErrorKind.BadResponse;
        }
    }

    /// <summary>
    /// OpenAI / LM Studio chat completions stream: SSE <c>data: {json}</c> → <c>choices[0].delta.content</c>;
    /// <c>data: [DONE]</c> ends; an <c>error</c> object fails the stream.
    /// </summary>
    internal sealed class OpenAiStreamDecoder : SseStreamDecoderBase
    {
        private string? _finish;

        public OpenAiStreamDecoder(string displayName = "OpenAI") : base(displayName)
        {
        }

        protected override AiStreamDecodeResult HandleEvent(string? eventName, string data)
        {
            var trimmed = data.Trim();
            if (trimmed == "[DONE]") return Finish();
            if (trimmed.Length == 0) return AiStreamDecodeResult.None;

            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;
            if (TryGet(root, "error", JsonValueKind.Object, out var error))
            {
                var kind = MapErrorType(GetString(error, "type") ?? GetString(error, "code"));
                return AiStreamDecodeResult.Fail(kind, $"{DisplayName} returned an error: " + (GetString(error, "message") ?? "unknown error"));
            }
            if (GetString(root, "error") is { Length: > 0 } errorText)
            {
                return AiStreamDecodeResult.Fail(AiErrorKind.BadResponse, $"{DisplayName} returned an error: " + errorText);
            }
            if (!TryGet(root, "choices", JsonValueKind.Array, out var choices))
            {
                IgnoredLines++;
                return AiStreamDecodeResult.None;
            }
            if (choices.GetArrayLength() == 0) return AiStreamDecodeResult.None; // e.g. a usage-only chunk

            var choice = choices[0];
            var finish = GetString(choice, "finish_reason");
            if (finish != null) _finish = finish;
            string? text = null;
            if (TryGet(choice, "delta", JsonValueKind.Object, out var delta))
            {
                text = GetString(delta, "content");
            }
            return AiStreamDecodeResult.Text(text, finish);
        }

        protected override AiStreamDecodeResult EndOfStream() => Finish();

        private AiStreamDecodeResult Finish()
        {
            if (!EmittedText && string.Equals(_finish, "content_filter", StringComparison.OrdinalIgnoreCase))
            {
                return AiStreamDecodeResult.Fail(AiErrorKind.ContentFiltered, "The response was blocked by the provider's content filter.");
            }
            return AiStreamDecodeResult.Done(_finish);
        }
    }

    /// <summary>
    /// Anthropic Messages stream: <c>content_block_delta</c> → <c>delta.text</c> (text deltas only),
    /// <c>message_delta</c> → stop reason, <c>message_stop</c> ends, <c>error</c> fails the stream.
    /// </summary>
    internal sealed class AnthropicStreamDecoder : SseStreamDecoderBase
    {
        private string? _finish;

        public AnthropicStreamDecoder() : base("Anthropic")
        {
        }

        protected override AiStreamDecodeResult HandleEvent(string? eventName, string data)
        {
            var trimmed = data.Trim();
            if (trimmed.Length == 0) return AiStreamDecodeResult.None;
            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;
            var type = GetString(root, "type") ?? eventName;

            switch (type)
            {
                case "error":
                {
                    var error = TryGet(root, "error", JsonValueKind.Object, out var e) ? e : default;
                    var kind = MapErrorType(error.ValueKind == JsonValueKind.Object ? GetString(error, "type") : null);
                    var message = error.ValueKind == JsonValueKind.Object ? GetString(error, "message") : null;
                    return AiStreamDecodeResult.Fail(kind, "Anthropic returned an error: " + (message ?? "unknown error"));
                }
                case "content_block_delta":
                {
                    if (!TryGet(root, "delta", JsonValueKind.Object, out var delta)) return AiStreamDecodeResult.None;
                    var deltaType = GetString(delta, "type");
                    if (deltaType != null && deltaType != "text_delta") return AiStreamDecodeResult.None; // thinking, json, signature
                    return AiStreamDecodeResult.Text(GetString(delta, "text"));
                }
                case "message_delta":
                {
                    if (TryGet(root, "delta", JsonValueKind.Object, out var delta) && GetString(delta, "stop_reason") is { } stop)
                    {
                        _finish = stop;
                        return AiStreamDecodeResult.Text(null, stop);
                    }
                    return AiStreamDecodeResult.None;
                }
                case "message_stop":
                    return Finish();
                default:
                    return AiStreamDecodeResult.None; // message_start, content_block_start/stop, ping
            }
        }

        protected override AiStreamDecodeResult EndOfStream() => Finish();

        private AiStreamDecodeResult Finish()
        {
            if (!EmittedText && string.Equals(_finish, "refusal", StringComparison.Ordinal))
            {
                return AiStreamDecodeResult.Fail(AiErrorKind.ContentFiltered, "The model declined to answer this request.");
            }
            return AiStreamDecodeResult.Done(_finish);
        }
    }

    /// <summary>
    /// Gemini <c>streamGenerateContent?alt=sse</c>: each <c>data:</c> event is a GenerateContentResponse;
    /// text = <c>candidates[0].content.parts[*].text</c> without "thought" parts; ends at end of stream.
    /// </summary>
    internal sealed class GeminiStreamDecoder : SseStreamDecoderBase
    {
        private static readonly HashSet<string> FilteredReasons = new(StringComparer.OrdinalIgnoreCase)
        {
            "SAFETY", "RECITATION", "BLOCKLIST", "PROHIBITED_CONTENT", "SPII",
        };

        private string? _finish;

        public GeminiStreamDecoder() : base("Gemini")
        {
        }

        protected override AiStreamDecodeResult HandleEvent(string? eventName, string data)
        {
            var trimmed = data.Trim();
            if (trimmed.Length == 0) return AiStreamDecodeResult.None;
            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];

            if (TryGet(root, "error", JsonValueKind.Object, out var error))
            {
                var kind = MapErrorType(GetString(error, "status"));
                return AiStreamDecodeResult.Fail(kind, "Gemini returned an error: " + (GetString(error, "message") ?? "unknown error"));
            }
            if (TryGet(root, "promptFeedback", JsonValueKind.Object, out var feedback) && GetString(feedback, "blockReason") is { Length: > 0 } blockReason)
            {
                return AiStreamDecodeResult.Fail(AiErrorKind.ContentFiltered, $"Gemini blocked the request ({blockReason}).");
            }
            if (!TryGet(root, "candidates", JsonValueKind.Array, out var candidates) || candidates.GetArrayLength() == 0)
            {
                return AiStreamDecodeResult.None; // usage-only chunk
            }

            var candidate = candidates[0];
            var finish = GetString(candidate, "finishReason");
            if (finish != null)
            {
                _finish = finish;
                if (FilteredReasons.Contains(finish))
                {
                    return AiStreamDecodeResult.Fail(AiErrorKind.ContentFiltered, $"Gemini withheld the response ({finish}).");
                }
            }

            var builder = new StringBuilder();
            if (TryGet(candidate, "content", JsonValueKind.Object, out var content) && TryGet(content, "parts", JsonValueKind.Array, out var parts))
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
                    builder.Append(GetString(part, "text"));
                }
            }
            return AiStreamDecodeResult.Text(builder.ToString(), finish);
        }

        protected override string? EndOfStreamFinish() => _finish;
    }

    /// <summary>
    /// Ollama <c>/api/chat</c> with <c>stream:true</c>: NDJSON, one object per line →
    /// <c>message.content</c>; <c>done:true</c> ends (finish = <c>done_reason</c>); <c>error</c> fails.
    /// </summary>
    internal sealed class OllamaStreamDecoder : IAiStreamDecoder
    {
        private bool _done;

        public bool IsLineDelimitedJson => true;

        public int IgnoredLines { get; private set; }

        public AiStreamDecodeResult Decode(string line)
        {
            if (_done || string.IsNullOrWhiteSpace(line)) return AiStreamDecodeResult.None;
            try
            {
                using var document = JsonDocument.Parse(line.Trim());
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    IgnoredLines++;
                    return AiStreamDecodeResult.None;
                }
                if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String && error.GetString() is { Length: > 0 } message)
                {
                    _done = true;
                    return AiStreamDecodeResult.Fail(AiErrorKind.BadResponse, "Ollama returned an error: " + message);
                }

                string? text = null;
                if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object
                    && msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    text = content.GetString();
                }
                var done = root.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True;
                if (!done) return AiStreamDecodeResult.Text(text);

                _done = true;
                var reason = root.TryGetProperty("done_reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                return new AiStreamDecodeResult(text, true, reason, AiErrorKind.None, null);
            }
            catch (JsonException)
            {
                IgnoredLines++;
                return AiStreamDecodeResult.None;
            }
        }

        public AiStreamDecodeResult Complete()
        {
            if (_done) return AiStreamDecodeResult.None;
            _done = true;
            return AiStreamDecodeResult.Done();
        }
    }
}
