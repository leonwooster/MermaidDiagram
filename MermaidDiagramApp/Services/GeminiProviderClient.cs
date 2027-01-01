using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Google Gemini <c>generateContent</c>: <c>POST {endpoint}/models/{model}:generateContent</c> with the
    /// key in the <c>x-goog-api-key</c> header only (a key in a URL ends up in exception text and proxy
    /// logs). The model id is whitelisted and URL-escaped. Test connection is <c>GET {endpoint}/models</c>
    /// → <c>models[].name</c> without the <c>models/</c> prefix.
    /// </summary>
    internal sealed class GeminiProviderClient : AiHttpProviderClientBase
    {
        private const string ModelPrefix = "models/";

        private static readonly Regex ModelWhitelist = new(@"^[A-Za-z0-9._-]{1,128}$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        // finishReason values that mean the provider withheld the answer.
        private static readonly HashSet<string> FilteredReasons = new(StringComparer.OrdinalIgnoreCase)
        {
            "SAFETY", "RECITATION", "BLOCKLIST", "PROHIBITED_CONTENT", "SPII",
        };

        internal GeminiProviderClient(AiProviderConfig config, string? apiKey, HttpMessageHandler handler, TimeSpan? timeoutOverride = null)
            : base(config, apiKey, handler, timeoutOverride)
        {
        }

        public override AiProviderKind Kind => AiProviderKind.Gemini;

        protected override string ModelsPath => "/models";

        protected override void AddAuthHeaders(HttpRequestMessage message)
        {
            if (ApiKey != null) message.Headers.TryAddWithoutValidation("x-goog-api-key", ApiKey);
        }

        protected override string? ValidateProviderModel(string model) =>
            IsValidModelId(StripPrefix(model)) ? null : "The Gemini model name can only contain letters, digits and . _ -";

        /// <summary>True when <paramref name="model"/> matches <c>^[A-Za-z0-9._-]{1,128}$</c>.</summary>
        internal static bool IsValidModelId(string? model)
        {
            if (string.IsNullOrEmpty(model)) return false;
            try
            {
                return ModelWhitelist.IsMatch(model);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        protected override HttpRequestMessage CreateCompletionRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens)
        {
            var path = "/models/" + Uri.EscapeDataString(StripPrefix(model)) + ":generateContent";
            return CreateRequest(HttpMethod.Post, path, BuildBody(request, temperature, maxOutputTokens));
        }

        /// <summary>
        /// <c>POST {endpoint}/models/{model}:streamGenerateContent?alt=sse</c>; the key stays in the
        /// <c>x-goog-api-key</c> header (the only query parameter is <c>alt</c>).
        /// </summary>
        protected override HttpRequestMessage? CreateStreamingRequest(AiCompletionRequest request, string model, double temperature, int maxOutputTokens)
        {
            var path = "/models/" + Uri.EscapeDataString(StripPrefix(model)) + ":streamGenerateContent?alt=sse";
            return CreateRequest(HttpMethod.Post, path, BuildBody(request, temperature, maxOutputTokens));
        }

        internal override IAiStreamDecoder CreateStreamDecoder() => new GeminiStreamDecoder();

        private static JsonObject BuildBody(AiCompletionRequest request, double temperature, int maxOutputTokens)
        {
            return new JsonObject
            {
                ["systemInstruction"] = new JsonObject
                {
                    ["parts"] = new JsonArray { new JsonObject { ["text"] = request.SystemPrompt ?? string.Empty } },
                },
                ["contents"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["parts"] = new JsonArray { new JsonObject { ["text"] = request.UserPrompt ?? string.Empty } },
                    },
                },
                ["generationConfig"] = new JsonObject
                {
                    ["temperature"] = temperature,
                    ["maxOutputTokens"] = maxOutputTokens,
                },
            };
        }

        protected override AiCompletionResponse ParseCompletion(JsonElement root, string model)
        {
            if (TryGet(root, "promptFeedback", JsonValueKind.Object, out var feedback) && GetString(feedback, "blockReason") is { Length: > 0 } blockReason)
            {
                return ParsedFailure(AiErrorKind.ContentFiltered, $"Gemini blocked the request ({blockReason}).", model, blockReason);
            }
            if (TryGet(root, "error", JsonValueKind.Object, out var error))
            {
                return ParsedFailure(AiErrorKind.BadResponse, "Gemini returned an error: " + (GetString(error, "message") ?? "unknown error"), model);
            }
            if (!TryGet(root, "candidates", JsonValueKind.Array, out var candidates) || candidates.GetArrayLength() == 0)
            {
                return ParsedFailure(AiErrorKind.BadResponse, "Gemini returned no candidates.", model);
            }

            var candidate = candidates[0];
            var finish = GetString(candidate, "finishReason");
            if (finish != null && FilteredReasons.Contains(finish))
            {
                return ParsedFailure(AiErrorKind.ContentFiltered, $"Gemini withheld the response ({finish}).", model, finish);
            }

            var builder = new StringBuilder();
            if (TryGet(candidate, "content", JsonValueKind.Object, out var content) && TryGet(content, "parts", JsonValueKind.Array, out var parts))
            {
                foreach (var part in parts.EnumerateArray())
                {
                    // Skip "thought" parts from thinking models.
                    if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
                    builder.Append(GetString(part, "text"));
                }
            }
            return Ok(builder.ToString(), model, finish);
        }

        protected override IEnumerable<string?> ParseModelList(JsonElement root)
        {
            if (!TryGet(root, "models", JsonValueKind.Array, out var models)) throw new InvalidOperationException("No models array.");
            return models.EnumerateArray().Select(item => GetString(item, "name") is { } name ? StripPrefix(name) : null).ToList();
        }

        private static string StripPrefix(string model) =>
            model.StartsWith(ModelPrefix, StringComparison.OrdinalIgnoreCase) ? model.Substring(ModelPrefix.Length) : model;
    }
}
