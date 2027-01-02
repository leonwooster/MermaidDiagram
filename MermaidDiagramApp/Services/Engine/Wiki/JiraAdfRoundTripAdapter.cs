using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 Jira Atlassian Document Format round trip (§5.4): an info <c>panel</c> ("Mermaid diagram · {title}",
    /// optional "Rendered image: mdd-{id}.png") followed by a <c>codeBlock</c> (language <c>mermaid</c>) whose
    /// text is header + source. Extract walks the ADF tree recursively (depth cap 64).
    /// </summary>
    public sealed class JiraAdfRoundTripAdapter : IWikiRoundTripAdapter
    {
        public const int MaxDepth = 64;
        public const string PanelPrefix = "Mermaid diagram · ";
        public const string ImagePrefix = "Rendered image: ";

        public WikiFormat Format => WikiFormat.JiraAdf;

        /// <inheritdoc />
        public string Serialize(WikiDiagramPayload payload, WikiSerializeOptions options) =>
            WikiJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteNumber("version", 1);
                w.WriteString("type", "doc");
                w.WritePropertyName("content");
                w.WriteStartArray();
                WriteNodes(w, payload, options ?? new WikiSerializeOptions());
                w.WriteEndArray();
                w.WriteEndObject();
            });

        private static void WriteNodes(Utf8JsonWriter w, WikiDiagramPayload payload, WikiSerializeOptions options)
        {
            w.WriteStartObject();
            w.WriteString("type", "panel");
            w.WriteStartObject("attrs");
            w.WriteString("panelType", "info");
            w.WriteEndObject();
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "paragraph");
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", PanelPrefix + payload.Title);
            w.WriteStartArray("marks");
            w.WriteStartObject();
            w.WriteString("type", "strong");
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
            var hasImage = payload.Png is { Length: > 0 } || !string.IsNullOrEmpty(payload.Svg) || !string.IsNullOrWhiteSpace(options.ImageFileName);
            if (options.IncludeImageReference && hasImage)
            {
                w.WriteStartObject();
                w.WriteString("type", "paragraph");
                w.WriteStartArray("content");
                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteString("text", ImagePrefix + ConfluenceRoundTripAdapter.ImageFileName(payload, options));
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();

            var body = options.IncludeHeader ? WikiRoundTripHeader.Compose(payload)
                : WikiRoundTripHeader.Strip(payload.MermaidSource ?? string.Empty, out _).Replace("\r\n", "\n").Trim('\n');
            w.WriteStartObject();
            w.WriteString("type", "codeBlock");
            w.WriteStartObject("attrs");
            w.WriteString("language", "mermaid");
            w.WriteEndObject();
            w.WriteStartArray("content");
            if (body.Length > 0)
            {
                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteString("text", body);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }

        /// <inheritdoc />
        public IReadOnlyList<WikiExtractedDiagram> Extract(string remoteDocument)
        {
            var result = new List<WikiExtractedDiagram>();
            var root = WikiJson.Parse(remoteDocument, MaxDepth * 3);
            if (root == null) return result;
            foreach (var (node, _, _) in CodeBlocks(root, 0))
            {
                var text = CodeText(node);
                var language = WikiJson.Str(node["attrs"], "language");
                var item = ConfluenceRoundTripAdapter.ToExtracted(text, node.ToJsonString(), result.Count,
                    string.Equals(language, "mermaid", StringComparison.OrdinalIgnoreCase));
                if (item != null) result.Add(item);
            }
            return result;
        }

        /// <summary>Every codeBlock with its parent content array and index, in document order (depth ≤ 64).</summary>
        private static IEnumerable<(JsonObject Node, JsonArray? Parent, int Index)> CodeBlocks(JsonNode node, int depth)
        {
            if (depth > MaxDepth) yield break;
            if (node is JsonArray array)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonObject child && WikiJson.Str(child, "type") == "codeBlock")
                    {
                        yield return (child, array, i);
                        continue;
                    }
                    if (array[i] != null)
                        foreach (var found in CodeBlocks(array[i]!, depth + 1)) yield return found;
                }
                yield break;
            }
            if (node is not JsonObject obj) yield break;
            if (WikiJson.Str(obj, "type") == "codeBlock")
            {
                yield return (obj, null, -1);
                yield break;
            }
            // Jira API shapes: the doc itself, {"body": doc} (comment), {"fields":{"description": doc}}
            foreach (var key in new[] { "content", "body", "fields", "description" })
            {
                if (obj[key] is JsonNode child)
                    foreach (var found in CodeBlocks(child, depth + 1)) yield return found;
            }
        }

        private static string CodeText(JsonObject codeBlock)
        {
            if (codeBlock["content"] is not JsonArray parts) return string.Empty;
            var builder = new StringBuilder();
            foreach (var part in parts)
            {
                if (part is JsonObject t && WikiJson.Str(t, "type") == "text") builder.Append(WikiJson.Str(t, "text"));
                else if (part is JsonObject br && WikiJson.Str(br, "type") == "hardBreak") builder.Append('\n');
            }
            return builder.ToString();
        }

        /// <inheritdoc />
        public string ReplaceOrAppend(string remoteDocument, WikiDiagramPayload payload, WikiSerializeOptions options)
        {
            JsonNode? root = string.IsNullOrWhiteSpace(remoteDocument) || remoteDocument.Trim() == "null"
                ? null
                : WikiJson.Parse(remoteDocument, MaxDepth * 3);
            if (root == null && !string.IsNullOrWhiteSpace(remoteDocument) && remoteDocument.Trim() != "null")
                throw new WikiRoundTripException("The Jira document isn't valid ADF JSON.");
            root ??= new JsonObject { ["version"] = 1, ["type"] = "doc", ["content"] = new JsonArray() };
            if (root is not JsonObject doc) throw new WikiRoundTripException("The Jira document isn't an ADF object.");
            if (doc["content"] is not JsonArray content)
            {
                content = new JsonArray();
                doc["content"] = content;
            }

            var fresh = (JsonArray)WikiJson.Parse(Serialize(payload, options), MaxDepth * 3)!["content"]!;
            var newNodes = fresh.Select(n => n!.DeepClone()).ToList();

            foreach (var (node, parent, index) in CodeBlocks(doc, 0).ToList())
            {
                if (parent == null) continue;
                WikiRoundTripHeader.Strip(CodeText(node), out var info);
                if (info == null || !string.Equals(info.DiagramId, payload.DiagramId, StringComparison.Ordinal)) continue;
                var first = index;
                if (first > 0 && IsOurPanel(parent[first - 1])) first--;
                for (var i = index; i >= first; i--) parent.RemoveAt(i);
                for (var i = 0; i < newNodes.Count; i++) parent.Insert(first + i, newNodes[i]);
                return WikiJson.ToJson(doc);
            }

            foreach (var n in newNodes) content.Add(n);
            return WikiJson.ToJson(doc);
        }

        private static bool IsOurPanel(JsonNode? node)
        {
            if (node is not JsonObject panel || WikiJson.Str(panel, "type") != "panel") return false;
            var first = panel["content"]?.AsArray().FirstOrDefault()?["content"]?.AsArray().FirstOrDefault();
            return WikiJson.Str(first, "text")?.StartsWith(PanelPrefix, StringComparison.Ordinal) == true;
        }
    }
}
