using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 Notion block JSON round trip (§5.4): <c>{"children":[callout, image?, code]}</c>. The code block
    /// (language <c>mermaid</c>) carries header + source in ≤ 2,000-character rich-text chunks. Extract walks
    /// <c>results</c>/<c>children</c> arrays and concatenates <c>plain_text</c> (or <c>text.content</c>).
    /// </summary>
    public sealed class NotionRoundTripAdapter : IWikiRoundTripAdapter
    {
        public const int MaxChunkChars = 2000;
        public const int MaxDepth = 64;
        public const string Emoji = "🧜";
        public const string CalloutPrefix = "Mermaid diagram · ";

        public WikiFormat Format => WikiFormat.NotionBlocks;

        /// <inheritdoc />
        public string Serialize(WikiDiagramPayload payload, WikiSerializeOptions options) =>
            WikiJson.Write(w =>
            {
                w.WriteStartObject();
                w.WritePropertyName("children");
                WriteBlocks(w, payload, options ?? new WikiSerializeOptions());
                w.WriteEndObject();
            });

        private static void WriteBlocks(Utf8JsonWriter w, WikiDiagramPayload payload, WikiSerializeOptions options)
        {
            w.WriteStartArray();

            w.WriteStartObject();
            w.WriteString("object", "block");
            w.WriteString("type", "callout");
            w.WriteStartObject("callout");
            WriteRichText(w, new[] { CalloutPrefix + payload.Title });
            w.WriteStartObject("icon");
            w.WriteString("type", "emoji");
            w.WriteString("emoji", Emoji);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();

            if (options.IncludeImageReference && IsHttpsUrl(options.ImageUrl))
            {
                w.WriteStartObject();
                w.WriteString("object", "block");
                w.WriteString("type", "image");
                w.WriteStartObject("image");
                w.WriteString("type", "external");
                w.WriteStartObject("external");
                w.WriteString("url", options.ImageUrl!.Trim());
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }

            var body = options.IncludeHeader ? WikiRoundTripHeader.Compose(payload)
                : WikiRoundTripHeader.Strip(payload.MermaidSource ?? string.Empty, out _).Replace("\r\n", "\n").Trim('\n');
            w.WriteStartObject();
            w.WriteString("object", "block");
            w.WriteString("type", "code");
            w.WriteStartObject("code");
            w.WriteString("language", "mermaid");
            WriteRichText(w, WikiJson.Chunk(body, MaxChunkChars));
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteEndArray();
        }

        private static void WriteRichText(Utf8JsonWriter w, IEnumerable<string> chunks)
        {
            w.WriteStartArray("rich_text");
            foreach (var chunk in chunks)
            {
                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteStartObject("text");
                w.WriteString("content", chunk);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        private static bool IsHttpsUrl(string? url) =>
            !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

        /// <inheritdoc />
        public IReadOnlyList<WikiExtractedDiagram> Extract(string remoteDocument)
        {
            var result = new List<WikiExtractedDiagram>();
            var root = WikiJson.Parse(remoteDocument, MaxDepth * 4);
            if (root == null) return result;
            foreach (var block in Blocks(root, 0))
            {
                if (WikiJson.Str(block, "type") != "code" || block["code"] is not JsonObject code) continue;
                var text = PlainText(code);
                var language = WikiJson.Str(code, "language");
                var item = ConfluenceRoundTripAdapter.ToExtracted(text, block.ToJsonString(), result.Count,
                    string.Equals(language, "mermaid", StringComparison.OrdinalIgnoreCase));
                if (item != null) result.Add(item);
            }
            return result;
        }

        /// <summary>Every block object in document order (results/children arrays, nested children included).</summary>
        private static IEnumerable<JsonObject> Blocks(JsonNode node, int depth)
        {
            if (depth > MaxDepth) yield break;
            if (node is JsonArray array)
            {
                foreach (var item in array)
                {
                    if (item == null) continue;
                    foreach (var b in Blocks(item, depth + 1)) yield return b;
                }
                yield break;
            }
            if (node is not JsonObject obj) yield break;
            if (WikiJson.Str(obj, "type") is { } type && obj[type] is JsonObject)
            {
                yield return obj;
                if (obj[type] is JsonObject inner && inner["children"] is JsonArray innerChildren)
                    foreach (var b in Blocks(innerChildren, depth + 1)) yield return b;
            }
            foreach (var key in new[] { "results", "children" })
            {
                if (obj[key] is JsonArray children)
                    foreach (var b in Blocks(children, depth + 1)) yield return b;
            }
        }

        private static string PlainText(JsonObject content)
        {
            if (content["rich_text"] is not JsonArray parts) return string.Empty;
            var builder = new StringBuilder();
            foreach (var part in parts)
            {
                var text = WikiJson.Str(part, "plain_text") ?? WikiJson.Str(part?["text"], "content");
                builder.Append(text);
            }
            return builder.ToString();
        }

        /// <inheritdoc />
        public string ReplaceOrAppend(string remoteDocument, WikiDiagramPayload payload, WikiSerializeOptions options)
        {
            var root = string.IsNullOrWhiteSpace(remoteDocument) ? new JsonObject { ["children"] = new JsonArray() } : WikiJson.Parse(remoteDocument, MaxDepth * 4);
            if (root == null) throw new WikiRoundTripException("The Notion document isn't valid JSON.");
            var list = root as JsonArray ?? root["results"] as JsonArray ?? root["children"] as JsonArray;
            if (list == null)
            {
                if (root is not JsonObject obj) throw new WikiRoundTripException("The Notion document has no block list.");
                list = new JsonArray();
                obj["children"] = list;
            }

            var fresh = (JsonArray)WikiJson.Parse(Serialize(payload, options), MaxDepth * 4)!["children"]!;
            var newBlocks = fresh.Select(n => n!.DeepClone()).ToList();

            var index = -1;
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is not JsonObject block || WikiJson.Str(block, "type") != "code" || block["code"] is not JsonObject code) continue;
                WikiRoundTripHeader.Strip(PlainText(code), out var info);
                if (info != null && string.Equals(info.DiagramId, payload.DiagramId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                foreach (var block in newBlocks) list.Add(block);
            }
            else
            {
                var first = index;
                if (first > 0 && WikiJson.Str(list[first - 1], "type") == "image") first--;
                if (first > 0 && IsOurCallout(list[first - 1])) first--;
                for (var i = index; i >= first; i--) list.RemoveAt(i);
                for (var i = 0; i < newBlocks.Count; i++) list.Insert(first + i, newBlocks[i]);
            }
            return WikiJson.ToJson(root);
        }

        private static bool IsOurCallout(JsonNode? node) =>
            node is JsonObject block && WikiJson.Str(block, "type") == "callout" && block["callout"] is JsonObject callout
            && PlainText(callout).StartsWith(CalloutPrefix, StringComparison.Ordinal);
    }
}
