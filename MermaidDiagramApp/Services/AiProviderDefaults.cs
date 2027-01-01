using System;
using System.Collections.Generic;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Default endpoints, model ids and model suggestions per provider (spec §3.1.3). Model ids are
    /// editable in the UI; Pass 2 re-checks them against the vendor model lists before release.
    /// </summary>
    public static class AiProviderDefaults
    {
        public const string OpenAiEndpoint = "https://api.openai.com/v1";
        public const string AnthropicEndpoint = "https://api.anthropic.com";
        public const string GeminiEndpoint = "https://generativelanguage.googleapis.com/v1beta";
        public const string OllamaEndpoint = "http://localhost:11434";
        public const string LmStudioEndpoint = "http://localhost:1234/v1";
        public const string OfflineEndpoint = "builtin://offline";

        public const string OpenAiModel = "gpt-4.1-mini";
        public const string AnthropicModel = "claude-sonnet-5-5";
        public const string GeminiModel = "gemini-2.5-flash";
        public const string OllamaModel = "llama3.1";
        public const string LmStudioModel = "local-model";
        public const string OfflineModel = "rules-v1";

        /// <summary>Default timeout for cloud providers (seconds).</summary>
        public const int DefaultTimeoutSeconds = 60;

        /// <summary>Default timeout for local Ollama and LM Studio (seconds); local models are slower to start.</summary>
        public const int OllamaTimeoutSeconds = 120;

        private static readonly IReadOnlyList<string> OpenAiSuggestions = new[] { "gpt-4.1", "gpt-4.1-mini", "gpt-4o-mini" };
        private static readonly IReadOnlyList<string> AnthropicSuggestions = new[] { "claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5" };
        private static readonly IReadOnlyList<string> GeminiSuggestions = new[] { "gemini-2.5-pro", "gemini-2.5-flash" };
        private static readonly IReadOnlyList<string> OllamaSuggestions = new[] { "llama3.1" };
        private static readonly IReadOnlyList<string> LmStudioSuggestions = new[] { "local-model" };
        private static readonly IReadOnlyList<string> OfflineSuggestions = new[] { "rules-v1" };

        /// <summary>The default configuration for <paramref name="kind"/>.</summary>
        public static AiProviderConfig For(AiProviderKind kind) => new(kind, GetEndpoint(kind), GetModel(kind))
        {
            TimeoutSeconds = GetDefaultTimeoutSeconds(kind),
        };

        public static string GetEndpoint(AiProviderKind kind) => kind switch
        {
            AiProviderKind.OpenAI => OpenAiEndpoint,
            AiProviderKind.Anthropic => AnthropicEndpoint,
            AiProviderKind.Gemini => GeminiEndpoint,
            AiProviderKind.LmStudio => LmStudioEndpoint,
            AiProviderKind.Offline => OfflineEndpoint,
            _ => OllamaEndpoint,
        };

        public static string GetModel(AiProviderKind kind) => kind switch
        {
            AiProviderKind.OpenAI => OpenAiModel,
            AiProviderKind.Anthropic => AnthropicModel,
            AiProviderKind.Gemini => GeminiModel,
            AiProviderKind.LmStudio => LmStudioModel,
            AiProviderKind.Offline => OfflineModel,
            _ => OllamaModel,
        };

        /// <summary>Model suggestions for the editable model box (Ollama: refreshed from /api/tags).</summary>
        public static IReadOnlyList<string> GetSuggestedModels(AiProviderKind kind) => kind switch
        {
            AiProviderKind.OpenAI => OpenAiSuggestions,
            AiProviderKind.Anthropic => AnthropicSuggestions,
            AiProviderKind.Gemini => GeminiSuggestions,
            AiProviderKind.LmStudio => LmStudioSuggestions,
            AiProviderKind.Offline => OfflineSuggestions,
            _ => OllamaSuggestions,
        };

        /// <summary>True for providers that need an API key (OpenAI, Anthropic, Gemini).</summary>
        public static bool RequiresApiKey(AiProviderKind kind) =>
            kind is AiProviderKind.OpenAI or AiProviderKind.Anthropic or AiProviderKind.Gemini;

        /// <summary>True for providers that run on this PC or LAN (Ollama, LM Studio, Offline).</summary>
        public static bool IsLocal(AiProviderKind kind) =>
            kind is AiProviderKind.Ollama or AiProviderKind.LmStudio or AiProviderKind.Offline;

        /// <summary>Default request timeout: 120 s for Ollama and LM Studio, 60 s otherwise.</summary>
        public static int GetDefaultTimeoutSeconds(AiProviderKind kind) =>
            kind is AiProviderKind.Ollama or AiProviderKind.LmStudio ? OllamaTimeoutSeconds : DefaultTimeoutSeconds;

        /// <summary>The vendor's default host (lower case), e.g. "api.openai.com" ("offline" for the built-in rules).</summary>
        public static string GetDefaultHost(AiProviderKind kind) => new Uri(GetEndpoint(kind)).Host.ToLowerInvariant();

        /// <summary>Display name used in UI text ("OpenAI", "Anthropic", "Gemini", "Ollama (local)").</summary>
        public static string GetDisplayName(AiProviderKind kind) => kind switch
        {
            AiProviderKind.OpenAI => "OpenAI",
            AiProviderKind.Anthropic => "Anthropic",
            AiProviderKind.Gemini => "Gemini",
            AiProviderKind.LmStudio => "LM Studio (local)",
            AiProviderKind.Offline => "Offline (built-in rules)",
            _ => "Ollama (local)",
        };

        public static int ClampTimeout(int seconds) => System.Math.Clamp(seconds, 5, 300);

        public static int ClampMaxOutputTokens(int tokens) => System.Math.Clamp(tokens, 256, 16384);

        public static double ClampTemperature(double value) =>
            double.IsNaN(value) ? 0.2 : System.Math.Clamp(value, 0.0, 1.0);
    }
}
