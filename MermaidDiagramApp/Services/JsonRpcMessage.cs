using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>JSON-RPC 2.0 error codes used on the sidecar channel (spec §3.7.2).</summary>
    public static class JsonRpcErrorCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
        public const int PermissionDenied = -32001;
        public const int TooLarge = -32002;
        public const int Stale = -32003;
        public const int NotAllowed = -32004;
        public const int RateLimited = -32005;
        public const int NoWorkspace = -32006;
        public const int UserDenied = -32007;
        public const int Timeout = -32008;

        /// <summary>Stable short name of a code ("permission-denied", "parse-error", …); "error" for unknown codes.</summary>
        public static string Name(int code) => code switch
        {
            ParseError => "parse-error",
            InvalidRequest => "invalid-request",
            MethodNotFound => "method-not-found",
            InvalidParams => "invalid-params",
            InternalError => "internal-error",
            PermissionDenied => "permission-denied",
            TooLarge => "too-large",
            Stale => "stale",
            NotAllowed => "not-allowed",
            RateLimited => "rate-limited",
            NoWorkspace => "no-workspace",
            UserDenied => "user-denied",
            Timeout => "timeout",
            _ => "error"
        };

        /// <summary>True for the standard JSON-RPC codes and the app codes above.</summary>
        public static bool IsKnown(int code) => Name(code) != "error";
    }

    /// <summary>
    /// A JSON-RPC id: an integer or a string (the host always uses increasing integers; sidecar ids
    /// of either kind are echoed back unchanged).
    /// </summary>
    public readonly struct JsonRpcId : IEquatable<JsonRpcId>
    {
        private JsonRpcId(long? number, string? text)
        {
            Number = number;
            Text = text;
        }

        public long? Number { get; }
        public string? Text { get; }
        public bool IsNumber => Number.HasValue;
        public bool IsString => Text != null;

        public static JsonRpcId FromNumber(long value) => new(value, null);
        public static JsonRpcId FromString(string value) => new(null, value ?? throw new ArgumentNullException(nameof(value)));

        public static implicit operator JsonRpcId(long value) => FromNumber(value);
        public static implicit operator JsonRpcId(string value) => FromString(value);

        public void WriteTo(Utf8JsonWriter writer)
        {
            if (Number.HasValue) writer.WriteNumberValue(Number.Value);
            else writer.WriteStringValue(Text ?? string.Empty);
        }

        public bool Equals(JsonRpcId other) => Number == other.Number && string.Equals(Text, other.Text, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is JsonRpcId other && Equals(other);
        public override int GetHashCode() => Number.HasValue ? Number.Value.GetHashCode() : StringComparer.Ordinal.GetHashCode(Text ?? string.Empty);
        public static bool operator ==(JsonRpcId left, JsonRpcId right) => left.Equals(right);
        public static bool operator !=(JsonRpcId left, JsonRpcId right) => !left.Equals(right);
        public override string ToString() => Number.HasValue ? Number.Value.ToString(CultureInfo.InvariantCulture) : "\"" + Text + "\"";
    }

    /// <summary>A JSON-RPC error object. <see cref="Data"/> is a detached (cloned) element.</summary>
    public sealed record JsonRpcError(int Code, string Message, JsonElement? Data = null)
    {
        public string Name => JsonRpcErrorCodes.Name(Code);
    }

    /// <summary>Base of the three JSON-RPC message shapes.</summary>
    public abstract record JsonRpcMessage;

    /// <summary>A request (has an id and a method). <see cref="Params"/> is an object or array, or null when absent.</summary>
    public sealed record JsonRpcRequest(JsonRpcId Id, string Method, JsonElement? Params) : JsonRpcMessage;

    /// <summary>A notification (a method without an id).</summary>
    public sealed record JsonRpcNotification(string Method, JsonElement? Params) : JsonRpcMessage;

    /// <summary>A response: exactly one of <see cref="Result"/> / <see cref="Error"/>. <see cref="Id"/> is null only for error responses to unreadable requests.</summary>
    public sealed record JsonRpcResponse(JsonRpcId? Id, JsonElement? Result, JsonRpcError? Error) : JsonRpcMessage
    {
        public bool IsError => Error != null;
    }

    /// <summary>
    /// Strict parser and single-line serializer for JSON-RPC 2.0 messages (spec §3.7.2): one JSON
    /// object per line, <c>"jsonrpc": "2.0"</c> required, batches (arrays) rejected with
    /// <c>-32600</c>, duplicate property names rejected, integer or string ids only. Parsed elements
    /// are cloned so they outlive the document. Never throws.
    /// </summary>
    public static class JsonRpcSerializer
    {
        public const string Version = "2.0";
        public const int MaxDepth = 64;
        public const int MaxMethodLength = 100;
        public const int MaxErrorMessageLength = 2_000;

        private static readonly JsonDocumentOptions DocumentOptions = new()
        {
            MaxDepth = MaxDepth,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false
        };

        private static readonly JsonWriterOptions WriterOptions = new() { Indented = false, SkipValidation = false };

        #region Parsing

        /// <summary>
        /// Parses one line. On failure <paramref name="error"/> carries <c>-32700</c> (not JSON) or
        /// <c>-32600</c> (valid JSON, not a valid message) and <paramref name="errorId"/> the request
        /// id when one could be read (so the caller can answer it).
        /// </summary>
        public static bool TryParse(string? line, out JsonRpcMessage? message, out JsonRpcError? error, out JsonRpcId? errorId)
        {
            message = null;
            error = null;
            errorId = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                error = new JsonRpcError(JsonRpcErrorCodes.ParseError, "Empty message.");
                return false;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line, DocumentOptions);
            }
            catch (JsonException ex)
            {
                error = new JsonRpcError(JsonRpcErrorCodes.ParseError, "Parse error" + Position(ex) + ".");
                return false;
            }
            catch (ArgumentException)
            {
                error = new JsonRpcError(JsonRpcErrorCodes.ParseError, "Parse error.");
                return false;
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    error = new JsonRpcError(JsonRpcErrorCodes.InvalidRequest, "Batches aren't supported.");
                    return false;
                }
                if (root.ValueKind != JsonValueKind.Object)
                {
                    error = new JsonRpcError(JsonRpcErrorCodes.InvalidRequest, "A message must be a JSON object.");
                    return false;
                }
                return TryReadObject(root, out message, out error, out errorId);
            }
        }

        /// <summary>Convenience overload without the error id.</summary>
        public static bool TryParse(string? line, out JsonRpcMessage? message, out JsonRpcError? error) =>
            TryParse(line, out message, out error, out _);

        private static string Position(JsonException ex) =>
            ex.LineNumber.HasValue && ex.BytePositionInLine.HasValue
                ? $" (line {ex.LineNumber.Value + 1}, position {ex.BytePositionInLine.Value + 1})"
                : string.Empty;

        private static bool TryReadObject(JsonElement root, out JsonRpcMessage? message, out JsonRpcError? error, out JsonRpcId? errorId)
        {
            message = null;
            error = null;
            errorId = null;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            JsonElement? version = null, id = null, method = null, parameters = null, result = null, err = null;
            foreach (var property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    error = Invalid($"'{Short(property.Name)}' appears twice.");
                    return false;
                }
                switch (property.Name)
                {
                    case "jsonrpc": version = property.Value; break;
                    case "id": id = property.Value; break;
                    case "method": method = property.Value; break;
                    case "params": parameters = property.Value; break;
                    case "result": result = property.Value; break;
                    case "error": err = property.Value; break;
                    // Unknown members are ignored (forward compatible)
                }
            }

            // Read the id first so invalid requests can still be answered
            JsonRpcId? parsedId = null;
            var idIsNull = false;
            if (id.HasValue)
            {
                if (id.Value.ValueKind == JsonValueKind.Null) idIsNull = true;
                else if (TryReadId(id.Value, out var readId)) parsedId = readId;
                else
                {
                    error = Invalid("'id' must be an integer or a string.");
                    return false;
                }
            }
            errorId = parsedId;

            if (version is not { ValueKind: JsonValueKind.String } || version.Value.GetString() != Version)
            {
                error = Invalid("'jsonrpc' must be \"2.0\".");
                return false;
            }

            if (method.HasValue)
            {
                if (method.Value.ValueKind != JsonValueKind.String)
                {
                    error = Invalid("'method' must be a string.");
                    return false;
                }
                var name = method.Value.GetString() ?? string.Empty;
                if (name.Length == 0 || name.Length > MaxMethodLength || HasControl(name))
                {
                    error = Invalid("'method' must be a short, non-empty name.");
                    return false;
                }
                if (result.HasValue || err.HasValue)
                {
                    error = Invalid("A request can't carry 'result' or 'error'.");
                    return false;
                }
                JsonElement? p = null;
                if (parameters.HasValue)
                {
                    if (parameters.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                    {
                        error = Invalid("'params' must be an object or an array.");
                        return false;
                    }
                    p = parameters.Value.Clone();
                }
                if (idIsNull)
                {
                    error = Invalid("A request id can't be null.");
                    return false;
                }
                message = parsedId.HasValue
                    ? new JsonRpcRequest(parsedId.Value, name, p)
                    : new JsonRpcNotification(name, p);
                return true;
            }

            // Response
            if (!id.HasValue)
            {
                error = Invalid("A message needs a 'method' or an 'id'.");
                return false;
            }
            if (result.HasValue == err.HasValue)
            {
                error = Invalid("A response needs exactly one of 'result' or 'error'.");
                return false;
            }
            if (parameters.HasValue)
            {
                error = Invalid("A response can't carry 'params'.");
                return false;
            }
            if (result.HasValue)
            {
                if (idIsNull)
                {
                    error = Invalid("A successful response needs an id.");
                    return false;
                }
                message = new JsonRpcResponse(parsedId, result.Value.Clone(), null);
                return true;
            }
            if (!TryReadError(err!.Value, out var rpcError, out var errorText))
            {
                error = Invalid(errorText);
                return false;
            }
            message = new JsonRpcResponse(parsedId, null, rpcError);
            return true;
        }

        private static bool TryReadId(JsonElement element, out JsonRpcId id)
        {
            id = default;
            switch (element.ValueKind)
            {
                case JsonValueKind.Number:
                    if (!element.TryGetInt64(out var number)) return false;
                    id = JsonRpcId.FromNumber(number);
                    return true;
                case JsonValueKind.String:
                    var text = element.GetString() ?? string.Empty;
                    if (text.Length > 200 || HasControl(text)) return false;
                    id = JsonRpcId.FromString(text);
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryReadError(JsonElement element, out JsonRpcError? error, out string problem)
        {
            error = null;
            problem = string.Empty;
            if (element.ValueKind != JsonValueKind.Object)
            {
                problem = "'error' must be an object.";
                return false;
            }
            int? code = null;
            string? text = null;
            JsonElement? data = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    problem = $"'error.{Short(property.Name)}' appears twice.";
                    return false;
                }
                switch (property.Name)
                {
                    case "code":
                        if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var c))
                        {
                            problem = "'error.code' must be an integer.";
                            return false;
                        }
                        code = c;
                        break;
                    case "message":
                        if (property.Value.ValueKind != JsonValueKind.String)
                        {
                            problem = "'error.message' must be a string.";
                            return false;
                        }
                        text = property.Value.GetString();
                        break;
                    case "data":
                        data = property.Value.Clone();
                        break;
                }
            }
            if (code == null || text == null)
            {
                problem = "'error' needs 'code' and 'message'.";
                return false;
            }
            if (text.Length > MaxErrorMessageLength) text = text.Substring(0, MaxErrorMessageLength);
            error = new JsonRpcError(code.Value, text, data);
            return true;
        }

        private static JsonRpcError Invalid(string message) => new(JsonRpcErrorCodes.InvalidRequest, message);

        private static string Short(string text) => text.Length <= 40 ? text : text.Substring(0, 40) + "…";

        private static bool HasControl(string text)
        {
            foreach (var ch in text)
            {
                if (char.IsControl(ch)) return true;
            }
            return false;
        }

        #endregion

        #region Serialization

        /// <summary>A request line (no trailing newline).</summary>
        public static string SerializeRequest(JsonRpcId id, string method, JsonElement? parameters = null) =>
            Write(w =>
            {
                w.WriteString("jsonrpc", Version);
                w.WritePropertyName("id");
                id.WriteTo(w);
                w.WriteString("method", method);
                if (parameters.HasValue)
                {
                    w.WritePropertyName("params");
                    parameters.Value.WriteTo(w);
                }
            });

        /// <summary>A request whose params are serialized from <paramref name="parameters"/> (anonymous objects welcome).</summary>
        public static string SerializeRequest(JsonRpcId id, string method, object? parameters) =>
            SerializeRequest(id, method, ToElement(parameters));

        /// <summary>A notification line.</summary>
        public static string SerializeNotification(string method, JsonElement? parameters = null) =>
            Write(w =>
            {
                w.WriteString("jsonrpc", Version);
                w.WriteString("method", method);
                if (parameters.HasValue)
                {
                    w.WritePropertyName("params");
                    parameters.Value.WriteTo(w);
                }
            });

        public static string SerializeNotification(string method, object? parameters) =>
            SerializeNotification(method, ToElement(parameters));

        /// <summary>A success response; a null <paramref name="result"/> is written as JSON <c>null</c>.</summary>
        public static string SerializeResult(JsonRpcId id, JsonElement? result) =>
            Write(w =>
            {
                w.WriteString("jsonrpc", Version);
                w.WritePropertyName("id");
                id.WriteTo(w);
                w.WritePropertyName("result");
                if (result.HasValue) result.Value.WriteTo(w);
                else w.WriteNullValue();
            });

        public static string SerializeResult(JsonRpcId id, object? result) => SerializeResult(id, ToElement(result));

        /// <summary>An error response; <paramref name="id"/> null writes <c>"id": null</c> (unreadable request).</summary>
        public static string SerializeError(JsonRpcId? id, int code, string message, JsonElement? data = null) =>
            Write(w =>
            {
                w.WriteString("jsonrpc", Version);
                w.WritePropertyName("id");
                if (id.HasValue) id.Value.WriteTo(w);
                else w.WriteNullValue();
                w.WritePropertyName("error");
                w.WriteStartObject();
                w.WriteNumber("code", code);
                w.WriteString("message", message ?? string.Empty);
                if (data.HasValue)
                {
                    w.WritePropertyName("data");
                    data.Value.WriteTo(w);
                }
                w.WriteEndObject();
            });

        public static string SerializeError(JsonRpcId? id, JsonRpcError error) =>
            SerializeError(id, error.Code, error.Message, error.Data);

        /// <summary>Serializes any message back to a line (round trip of <see cref="TryParse(string?, out JsonRpcMessage?, out JsonRpcError?)"/>).</summary>
        public static string Serialize(JsonRpcMessage message) => message switch
        {
            JsonRpcRequest r => SerializeRequest(r.Id, r.Method, r.Params),
            JsonRpcNotification n => SerializeNotification(n.Method, n.Params),
            JsonRpcResponse { Error: not null } e => SerializeError(e.Id, e.Error),
            JsonRpcResponse s => SerializeResult(s.Id ?? JsonRpcId.FromNumber(0), s.Result),
            _ => throw new ArgumentException("Unknown message type.", nameof(message))
        };

        /// <summary>Serializes a CLR value to a detached element (null → null).</summary>
        public static JsonElement? ToElement(object? value)
        {
            if (value == null) return null;
            if (value is JsonElement element) return element.Clone();
            return JsonSerializer.SerializeToElement(value, value.GetType());
        }

        private static string Write(Action<Utf8JsonWriter> body)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                writer.WriteStartObject();
                body(writer);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
        }

        #endregion
    }
}
