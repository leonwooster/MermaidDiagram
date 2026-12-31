using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// OpenAI chat completions (and any OpenAI-compatible base such as LM Studio or a proxy):
    /// <c>POST {endpoint}/chat/completions</c> with <c>Authorization: Bearer</c>; test connection is
    /// <c>GET {endpoint}/models</c> → <c>data[].id</c>.
    /// </summary>
    internal sealed class OpenAiCompatibleProviderClient : AiHttpProviderClientBase
    {
        internal OpenAiCompatibleProviderClient(AiProviderConfig config, string? apiKey, HttpMessageHandler handler, TimeSpan? timeoutOverride = null)
            : base(config, apiKey, handler, timeoutOverride)
        {
        }

        public override AiProviderKind Kind => AiProviderKind.OpenAI;

        protected override string ModelsPath => "/models";

        protected override void AddAuthHeaders(HttpRequestMessage message)
        {
            if (ApiKey != null) message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ApiKey);
        }

        protected override HttpRequestMessage CreateCompletionRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens)
        {
            var body = new JsonObject
            {
                ["model"] = model,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt ?? string.Empty },
                    new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt ?? string.Empty },
                },
                ["temperature"] = temperature,
                ["max_tokens"] = maxOutputTokens,
            };
            return CreateRequest(HttpMethod.Post, "/chat/completions", body);
        }

        protected override AiCompletionResponse ParseCompletion(JsonElement root, string model)
        {
            if (TryGet(root, "error", JsonValueKind.Object, out var error))
            {
                return ParsedFailure(AiErrorKind.BadResponse, "OpenAI returned an error: " + (GetString(error, "message") ?? "unknown error"), model);
            }
            if (!TryGet(root, "choices", JsonValueKind.Array, out var choices) || choices.GetArrayLength() == 0)
            {
                return ParsedFailure(AiErrorKind.BadResponse, "OpenAI returned no choices.", model);
            }

            var choice = choices[0];
            var finish = GetString(choice, "finish_reason");
            if (!TryGet(choice, "message", JsonValueKind.Object, out var message))
            {
                return ParsedFailure(AiErrorKind.BadResponse, "OpenAI returned a choice without a message.", model, finish);
            }

            var text = ReadContent(message);
            if (string.Equals(finish, "content_filter", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(text))
            {
                return ParsedFailure(AiErrorKind.ContentFiltered, "The response was blocked by the provider's content filter.", model, finish);
            }
            if (string.IsNullOrEmpty(text) && GetString(message, "refusal") is { Length: > 0 } refusal)
            {
                return ParsedFailure(AiErrorKind.ContentFiltered, "The model refused the request: " + refusal, model, finish);
            }
            return Ok(text, model, finish);
        }

        protected override IEnumerable<string?> ParseModelList(JsonElement root)
        {
            if (!TryGet(root, "data", JsonValueKind.Array, out var data)) throw new InvalidOperationException("No data array.");
            return data.EnumerateArray().Select(item => GetString(item, "id")).ToList();
        }

        // content is a string, or an array of {type:"text", text} parts (joined), or null.
        private static string ReadContent(JsonElement message)
        {
            if (!message.TryGetProperty("content", out var content)) return string.Empty;
            if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? string.Empty;
            if (content.ValueKind != JsonValueKind.Array) return string.Empty;

            var builder = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.String)
                {
                    builder.Append(part.GetString());
                    continue;
                }
                var type = GetString(part, "type");
                if (type == null || string.Equals(type, "text", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "output_text", StringComparison.OrdinalIgnoreCase))
                {
                    builder.Append(GetString(part, "text"));
                }
            }
            return builder.ToString();
        }
    }
}
