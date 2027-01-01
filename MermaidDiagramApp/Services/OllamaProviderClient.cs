using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Local Ollama: <c>POST {endpoint}/api/chat</c> with <c>stream:false</c>, no auth header;
    /// text = <c>message.content</c>, finish reason = <c>done_reason</c>; test connection is
    /// <c>GET {endpoint}/api/tags</c> → <c>models[].name</c>.
    /// </summary>
    internal sealed class OllamaProviderClient : AiHttpProviderClientBase
    {
        internal OllamaProviderClient(AiProviderConfig config, string? apiKey, HttpMessageHandler handler, TimeSpan? timeoutOverride = null)
            : base(config, apiKey, handler, timeoutOverride)
        {
        }

        public override AiProviderKind Kind => AiProviderKind.Ollama;

        protected override string ModelsPath => "/api/tags";

        // Ollama has no API key; nothing is sent even if one was passed.
        protected override void AddAuthHeaders(HttpRequestMessage message)
        {
        }

        protected override HttpRequestMessage CreateCompletionRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens) =>
            CreateRequest(HttpMethod.Post, "/api/chat", BuildBody(request, model, temperature, maxOutputTokens, stream: false));

        /// <summary><c>/api/chat</c> with <c>stream:true</c> (NDJSON lines, <c>done:true</c> ends).</summary>
        protected override HttpRequestMessage? CreateStreamingRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens) =>
            CreateRequest(HttpMethod.Post, "/api/chat", BuildBody(request, model, temperature, maxOutputTokens, stream: true));

        internal override IAiStreamDecoder CreateStreamDecoder() => new OllamaStreamDecoder();

        private static JsonObject BuildBody(AiCompletionRequest request, string model, double temperature, int maxOutputTokens, bool stream)
        {
            return new JsonObject
            {
                ["model"] = model,
                ["stream"] = stream,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt ?? string.Empty },
                    new JsonObject { ["role"] = "user", ["content"] = request.UserPrompt ?? string.Empty },
                },
                ["options"] = new JsonObject
                {
                    ["temperature"] = temperature,
                    ["num_predict"] = maxOutputTokens,
                },
            };
        }

        protected override AiCompletionResponse ParseCompletion(JsonElement root, string model)
        {
            if (GetString(root, "error") is { Length: > 0 } error)
            {
                return ParsedFailure(AiErrorKind.BadResponse, "Ollama returned an error: " + error, model);
            }
            if (!TryGet(root, "message", JsonValueKind.Object, out var message))
            {
                return ParsedFailure(AiErrorKind.BadResponse, "Ollama returned no message.", model);
            }
            var text = GetString(message, "content") ?? string.Empty;
            return Ok(text, model, GetString(root, "done_reason"));
        }

        protected override IEnumerable<string?> ParseModelList(JsonElement root)
        {
            if (!TryGet(root, "models", JsonValueKind.Array, out var models)) throw new InvalidOperationException("No models array.");
            return models.EnumerateArray().Select(item => GetString(item, "name") ?? GetString(item, "model")).ToList();
        }
    }
}
