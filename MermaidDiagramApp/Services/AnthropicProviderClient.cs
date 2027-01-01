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
    /// Anthropic Messages API: <c>POST {endpoint}/v1/messages</c> with <c>x-api-key</c> and
    /// <c>anthropic-version: 2023-06-01</c>; text = the <c>type == "text"</c> content blocks joined;
    /// test connection is <c>GET {endpoint}/v1/models</c> → <c>data[].id</c>.
    /// </summary>
    internal sealed class AnthropicProviderClient : AiHttpProviderClientBase
    {
        /// <summary>Value of the <c>anthropic-version</c> header.</summary>
        public const string ApiVersion = "2023-06-01";

        internal AnthropicProviderClient(AiProviderConfig config, string? apiKey, HttpMessageHandler handler, TimeSpan? timeoutOverride = null)
            : base(config, apiKey, handler, timeoutOverride)
        {
        }

        public override AiProviderKind Kind => AiProviderKind.Anthropic;

        protected override string ModelsPath => "/v1/models";

        protected override void AddAuthHeaders(HttpRequestMessage message)
        {
            if (ApiKey != null) message.Headers.TryAddWithoutValidation("x-api-key", ApiKey);
            message.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
        }

        protected override HttpRequestMessage CreateCompletionRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens) =>
            CreateRequest(HttpMethod.Post, "/v1/messages", BuildBody(request, model, temperature, maxOutputTokens));

        /// <summary>The same body with <c>"stream": true</c> (SSE events, <c>message_stop</c> ends).</summary>
        protected override HttpRequestMessage? CreateStreamingRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens)
        {
            var body = BuildBody(request, model, temperature, maxOutputTokens);
            body["stream"] = true;
            return CreateRequest(HttpMethod.Post, "/v1/messages", body);
        }

        internal override IAiStreamDecoder CreateStreamDecoder() => new AnthropicStreamDecoder();

        private static JsonObject BuildBody(AiCompletionRequest request, string model, double temperature, int maxOutputTokens)
        {
            return new JsonObject
            {
                ["model"] = model,
                ["max_tokens"] = maxOutputTokens,
                ["system"] = request.SystemPrompt ?? string.Empty,
                ["temperature"] = temperature,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt ?? string.Empty },
                },
            };
        }

        protected override AiCompletionResponse ParseCompletion(JsonElement root, string model)
        {
            if (string.Equals(GetString(root, "type"), "error", StringComparison.Ordinal) || TryGet(root, "error", JsonValueKind.Object, out _))
            {
                var message = TryGet(root, "error", JsonValueKind.Object, out var error) ? GetString(error, "message") : null;
                return ParsedFailure(AiErrorKind.BadResponse, "Anthropic returned an error: " + (message ?? "unknown error"), model);
            }
            if (!TryGet(root, "content", JsonValueKind.Array, out var content))
            {
                return ParsedFailure(AiErrorKind.BadResponse, "Anthropic returned no content.", model);
            }

            var stop = GetString(root, "stop_reason");
            var builder = new StringBuilder();
            foreach (var block in content.EnumerateArray())
            {
                if (string.Equals(GetString(block, "type"), "text", StringComparison.Ordinal))
                {
                    builder.Append(GetString(block, "text"));
                }
            }

            var text = builder.ToString();
            if (string.Equals(stop, "refusal", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(text))
            {
                return ParsedFailure(AiErrorKind.ContentFiltered, "The model declined to answer this request.", model, stop);
            }
            return Ok(text, model, stop);
        }

        protected override IEnumerable<string?> ParseModelList(JsonElement root)
        {
            if (!TryGet(root, "data", JsonValueKind.Array, out var data)) throw new InvalidOperationException("No data array.");
            return data.EnumerateArray().Select(item => GetString(item, "id")).ToList();
        }
    }
}
