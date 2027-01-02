using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MermaidDiagramApp.Services
{
    /// <summary>Shared JSON helpers of the Notion / Jira ADF adapters (deterministic compact output, bounded reads).</summary>
    internal static class WikiJson
    {
        public const int MaxDocumentChars = 16 * 1024 * 1024;

        public static string Write(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, EngineJson.WriterOptions(indented: false)))
            {
                write(writer);
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public static JsonNode? Parse(string? json, int maxDepth)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxDocumentChars) return null;
            try
            {
                return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = maxDepth, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static string ToJson(JsonNode node) => WikiJson.Write(w => node.WriteTo(w));

        public static string? Str(JsonNode? node, string name) =>
            node is JsonObject obj && obj.TryGetPropertyValue(name, out var value) && value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        /// <summary>Splits into ≤ <paramref name="size"/>-character chunks without splitting surrogate pairs.</summary>
        public static List<string> Chunk(string text, int size)
        {
            var chunks = new List<string>();
            var index = 0;
            while (index < text.Length)
            {
                var length = System.Math.Min(size, text.Length - index);
                if (length < text.Length - index && length > 1 && char.IsHighSurrogate(text[index + length - 1])) length--;
                chunks.Add(text.Substring(index, length));
                index += length;
            }
            if (chunks.Count == 0) chunks.Add(string.Empty);
            return chunks;
        }
    }
}
