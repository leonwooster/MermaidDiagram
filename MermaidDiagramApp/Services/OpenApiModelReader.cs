using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

public enum OpenApiDetection { None, OpenApi3, Swagger2 }

public sealed record OpenApiResponse(string Status, string? Schema);

public sealed record OpenApiOperation(
    string Method,
    string Path,
    string? OperationId,
    string? Summary,
    IReadOnlyList<string> Tags,
    string? RequestSchema,
    IReadOnlyList<OpenApiResponse> Responses);

public sealed record OpenApiModel(
    string Title,
    string Version,
    IReadOnlyList<string> Servers,
    IReadOnlyList<OpenApiOperation> Operations,
    IReadOnlyList<string> Schemas)
{
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>Non-local <c>$ref</c> targets (recorded, never fetched), distinct and ordinal-sorted.</summary>
    public IReadOnlyList<string> RemoteRefs { get; init; } = Array.Empty<string>();
}

/// <summary>
/// OpenAPI 3.x document → <see cref="OpenApiModel"/>. Local <c>#/components/schemas/X</c> refs resolve to
/// <c>X</c>; remote refs are recorded in <see cref="OpenApiModel.RemoteRefs"/> and never fetched.
/// Operations are ordered by path (ordinal) then method (get, post, put, patch, delete, head, options, trace).
/// Pure, deterministic, never throws.
/// </summary>
public static class OpenApiModelReader
{
    public const int DetectionWindow = 4096;
    public const int MaxTextChars = MiniYamlReader.MaxBytes;
    public const int MaxOperations = 5000;
    public const int MaxServers = 20;

    public static readonly IReadOnlyList<string> MethodOrder = new[] { "get", "post", "put", "patch", "delete", "head", "options", "trace" };

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    // Spec regex (line start) plus "after { or ," so that minified JSON is detected too.
    private static readonly Regex OpenApi3Regex = new(
        @"(?:^|[{,])\s*[""']?openapi[""']?\s*:\s*[""']?3\.\d",
        RegexOptions.Multiline | RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex Swagger2Regex = new(
        @"(?:^|[{,])\s*[""']?swagger[""']?\s*:\s*[""']?2\.0",
        RegexOptions.Multiline | RegexOptions.CultureInvariant, RegexTimeout);

    public const string Swagger2Warning = "Swagger 2.0 is not supported; convert to OpenAPI 3";

    /// <summary>Looks at the first 4 KB only.</summary>
    public static OpenApiDetection Detect(string text)
    {
        if (string.IsNullOrEmpty(text)) return OpenApiDetection.None;
        var head = text.Length > DetectionWindow ? text.Substring(0, DetectionWindow) : text;
        try
        {
            if (OpenApi3Regex.IsMatch(head)) return OpenApiDetection.OpenApi3;
            if (Swagger2Regex.IsMatch(head)) return OpenApiDetection.Swagger2;
        }
        catch (RegexMatchTimeoutException)
        {
            return OpenApiDetection.None;
        }

        return OpenApiDetection.None;
    }

    /// <summary>
    /// Parses JSON (System.Text.Json) or YAML (<see cref="MiniYamlReader"/>) by content. Returns null when the
    /// text is not OpenAPI 3 (Swagger 2 adds <see cref="Swagger2Warning"/>) or cannot be parsed. Never throws.
    /// </summary>
    public static OpenApiModel? TryReadText(string text, out IReadOnlyList<string> warnings)
    {
        var list = new List<string>();
        warnings = list;
        try
        {
            if (string.IsNullOrEmpty(text)) return null;
            var detection = Detect(text);
            if (detection == OpenApiDetection.Swagger2)
            {
                list.Add(Swagger2Warning);
                return null;
            }

            if (detection != OpenApiDetection.OpenApi3) return null;
            if (text.Length > MaxTextChars)
            {
                list.Add("OpenAPI document exceeds the 2 MB cap; not parsed");
                return null;
            }

            JsonNode? root = null;
            var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (trimmed.StartsWith('{'))
            {
                try
                {
                    root = JsonNode.Parse(trimmed, documentOptions: new JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = JsonCommentHandling.Skip,
                        MaxDepth = MiniYamlReader.MaxDepth,
                    });
                }
                catch (JsonException)
                {
                    root = null;
                }
            }

            if (root == null)
            {
                root = MiniYamlReader.Read(text, out var yamlWarnings);
                list.AddRange(yamlWarnings);
            }

            if (root is not JsonObject obj)
            {
                list.Add("OpenAPI document could not be parsed");
                return null;
            }

            var version = Str(obj["openapi"]);
            if (version == null || !version.StartsWith("3.", StringComparison.Ordinal))
            {
                if (Str(obj["swagger"]) is { } sw && sw.StartsWith("2", StringComparison.Ordinal)) list.Add(Swagger2Warning);
                else list.Add("Not an OpenAPI 3 document");
                return null;
            }

            var model = Read(obj);
            list.AddRange(model.Warnings);
            return model with { Warnings = list.ToArray() };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            list.Add("OpenAPI document could not be read: " + ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Reads an already-parsed OpenAPI 3 document. Never throws.</summary>
    public static OpenApiModel Read(JsonNode root)
    {
        var ctx = new Context(root as JsonObject);
        try
        {
            return ctx.Build();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ctx.Warnings.Add("OpenAPI document could not be fully read: " + ex.GetType().Name);
            return new OpenApiModel("API", string.Empty, Array.Empty<string>(), Array.Empty<OpenApiOperation>(), Array.Empty<string>())
            {
                Warnings = ctx.Warnings.ToArray(),
                RemoteRefs = ctx.RemoteRefs.OrderBy(r => r, StringComparer.Ordinal).ToArray(),
            };
        }
    }

    /// <summary>String value of a scalar node (numbers/bools use their JSON text); null for objects/arrays/null.</summary>
    internal static string? Str(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        try
        {
            if (value.TryGetValue<string>(out var s)) return s;
            if (value.TryGetValue<JsonElement>(out var e) && e.ValueKind == JsonValueKind.String) return e.GetString();
            return value.ToJsonString();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static string? NonEmpty(string? s)
    {
        if (s == null) return null;
        var t = Regex.Replace(s, @"\s+", " ", RegexOptions.CultureInvariant, RegexTimeout).Trim();
        return t.Length == 0 ? null : t;
    }

    private static string? SafeNonEmpty(string? s)
    {
        try
        {
            return NonEmpty(s);
        }
        catch (RegexMatchTimeoutException)
        {
            return s?.Trim();
        }
    }

    private sealed class Context
    {
        private const string SchemaPrefix = "#/components/schemas/";
        private readonly JsonObject? _root;
        public readonly List<string> Warnings = new();
        public readonly HashSet<string> RemoteRefs = new(StringComparer.Ordinal);

        public Context(JsonObject? root) => _root = root;

        public OpenApiModel Build()
        {
            if (_root == null)
            {
                Warnings.Add("OpenAPI root is not an object");
                return new OpenApiModel("API", string.Empty, Array.Empty<string>(), Array.Empty<OpenApiOperation>(), Array.Empty<string>())
                {
                    Warnings = Warnings.ToArray(),
                };
            }

            var info = _root["info"] as JsonObject;
            var title = SafeNonEmpty(Str(info?["title"])) ?? "API";
            var version = SafeNonEmpty(Str(info?["version"])) ?? string.Empty;

            var servers = new List<string>();
            if (_root["servers"] is JsonArray serverArray)
            {
                foreach (var s in serverArray)
                {
                    var url = SafeNonEmpty(Str((s as JsonObject)?["url"]));
                    if (url == null || servers.Contains(url, StringComparer.Ordinal)) continue;
                    if (servers.Count >= MaxServers)
                    {
                        Warnings.Add("Only the first " + MaxServers.ToString(CultureInfo.InvariantCulture) + " servers are listed");
                        break;
                    }

                    servers.Add(url);
                }
            }

            var schemas = new List<string>();
            if ((_root["components"] as JsonObject)?["schemas"] is JsonObject schemaObj)
            {
                schemas.AddRange(schemaObj.Select(p => p.Key).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal));
            }

            var operations = new List<OpenApiOperation>();
            var total = 0;
            if (_root["paths"] is JsonObject paths)
            {
                foreach (var pathKey in paths.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal))
                {
                    if (paths[pathKey] is not JsonObject item) continue;
                    if (Str(item["$ref"]) is { } itemRef)
                    {
                        NoteRef(itemRef);
                        Warnings.Add("Path item $ref for '" + pathKey + "' is not resolved");
                    }

                    foreach (var method in MethodOrder)
                    {
                        if (item[method] is not JsonObject op) continue;
                        total++;
                        if (operations.Count >= MaxOperations) continue;
                        operations.Add(ReadOperation(method, pathKey, op));
                    }
                }
            }
            else
            {
                Warnings.Add("OpenAPI document has no paths");
            }

            if (total > operations.Count)
            {
                Warnings.Add("Read " + operations.Count.ToString(CultureInfo.InvariantCulture) + " of " + total.ToString(CultureInfo.InvariantCulture) + " operations");
            }

            if (RemoteRefs.Count > 0)
            {
                Warnings.Add(RemoteRefs.Count.ToString(CultureInfo.InvariantCulture) + " remote $ref(s) were not fetched");
            }

            return new OpenApiModel(title, version, servers, operations, schemas)
            {
                Warnings = Warnings.ToArray(),
                RemoteRefs = RemoteRefs.OrderBy(r => r, StringComparer.Ordinal).ToArray(),
            };
        }

        private OpenApiOperation ReadOperation(string method, string path, JsonObject op)
        {
            var tags = new List<string>();
            if (op["tags"] is JsonArray tagArray)
            {
                foreach (var t in tagArray)
                {
                    var tag = SafeNonEmpty(Str(t));
                    if (tag != null && !tags.Contains(tag, StringComparer.Ordinal)) tags.Add(tag);
                }
            }

            string? request = null;
            var body = Resolve(op["requestBody"], "#/components/requestBodies/");
            if (body is JsonObject bodyObj) request = ContentSchema(bodyObj["content"]);

            var responses = new List<OpenApiResponse>();
            if (op["responses"] is JsonObject respObj)
            {
                foreach (var status in respObj.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal))
                {
                    var resp = Resolve(respObj[status], "#/components/responses/");
                    var schema = resp is JsonObject r ? ContentSchema(r["content"]) : null;
                    responses.Add(new OpenApiResponse(status, schema));
                }
            }

            return new OpenApiOperation(
                method,
                path,
                SafeNonEmpty(Str(op["operationId"])),
                SafeNonEmpty(Str(op["summary"])),
                tags,
                request,
                responses);
        }

        /// <summary>Follows local refs under <paramref name="prefix"/> (at most 8 hops); records remote refs.</summary>
        private JsonNode? Resolve(JsonNode? node, string prefix)
        {
            for (var hop = 0; hop < 8; hop++)
            {
                if (node is not JsonObject obj) return node;
                var reference = Str(obj["$ref"]);
                if (reference == null) return node;
                if (!reference.StartsWith('#'))
                {
                    NoteRef(reference);
                    return null;
                }

                if (!reference.StartsWith(prefix, StringComparison.Ordinal)) return null;
                var name = Unescape(reference.Substring(prefix.Length));
                var section = prefix.Substring("#/components/".Length).TrimEnd('/');
                node = ((_root?["components"] as JsonObject)?[section] as JsonObject)?[name];
            }

            Warnings.Add("$ref chain too long; not resolved");
            return null;
        }

        private string? ContentSchema(JsonNode? content)
        {
            if (content is not JsonObject media || media.Count == 0) return null;
            var keys = media.Select(p => p.Key).ToList();
            var key = keys.FirstOrDefault(k => string.Equals(k, "application/json", StringComparison.OrdinalIgnoreCase))
                ?? keys.Where(k => k.EndsWith("+json", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault()
                ?? keys.OrderBy(k => k, StringComparer.Ordinal).First();
            return SchemaName((media[key] as JsonObject)?["schema"], 0);
        }

        /// <summary>Name of a schema: local ref → X, array of ref → X[], single-ref allOf/oneOf/anyOf → X; inline → null.</summary>
        private string? SchemaName(JsonNode? schema, int depth)
        {
            if (schema is not JsonObject obj || depth > 8) return null;
            var reference = Str(obj["$ref"]);
            if (reference != null)
            {
                if (reference.StartsWith(SchemaPrefix, StringComparison.Ordinal))
                {
                    var name = Unescape(reference.Substring(SchemaPrefix.Length));
                    return name.Length == 0 ? null : name;
                }

                if (!reference.StartsWith('#'))
                {
                    NoteRef(reference);
                    var hash = reference.LastIndexOf('/');
                    var tail = hash >= 0 ? reference.Substring(hash + 1) : reference;
                    var dot = tail.IndexOf('#');
                    if (dot >= 0) tail = tail.Substring(0, dot);
                    tail = Unescape(tail);
                    return tail.Length == 0 ? null : tail;
                }

                return null;
            }

            if (Str(obj["type"]) == "array" && obj["items"] is JsonNode items)
            {
                var inner = SchemaName(items, depth + 1);
                return inner == null ? null : inner + "[]";
            }

            foreach (var combo in new[] { "allOf", "oneOf", "anyOf" })
            {
                if (obj[combo] is JsonArray arr)
                {
                    foreach (var part in arr)
                    {
                        var name = SchemaName(part, depth + 1);
                        if (name != null) return name;
                    }
                }
            }

            return null;
        }

        private void NoteRef(string reference)
        {
            if (!reference.StartsWith('#') && RemoteRefs.Count < 1000) RemoteRefs.Add(reference);
        }

        private static string Unescape(string pointer) =>
            pointer.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
    }
}
