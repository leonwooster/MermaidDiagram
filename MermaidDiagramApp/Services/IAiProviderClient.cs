using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>One AI provider (OpenAI-compatible, Anthropic, Gemini, Ollama, LM Studio or Offline). Implementations never throw.</summary>
    public interface IAiProviderClient
    {
        AiProviderKind Kind { get; }

        Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct);

        Task<AiConnectionTestResult> TestConnectionAsync(CancellationToken ct);
    }

    /// <summary>Creates the provider client for an <see cref="AiProviderConfig"/> (spec §3.1.3).</summary>
    public static class AiProviderClientFactory
    {
        // One process-wide handler: cheap per-request clients, pooled connections, DNS refresh every 2 min.
        private static readonly Lazy<HttpMessageHandler> SharedHandler = new(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        });

        /// <summary>
        /// Creates the client for <paramref name="config"/>.<see cref="AiProviderConfig.Kind"/>.
        /// <paramref name="handler"/> == null → a shared <see cref="SocketsHttpHandler"/>
        /// (PooledConnectionLifetime 2 min). An injected handler is never disposed by the client.
        /// Tests always pass a fake handler.
        /// </summary>
        public static IAiProviderClient Create(AiProviderConfig config, string? apiKey, HttpMessageHandler? handler = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            var effective = handler ?? SharedHandler.Value;
            return config.Kind switch
            {
                AiProviderKind.OpenAI => new OpenAiCompatibleProviderClient(config, apiKey, effective),
                AiProviderKind.Anthropic => new AnthropicProviderClient(config, apiKey, effective),
                AiProviderKind.Gemini => new GeminiProviderClient(config, apiKey, effective),
                AiProviderKind.Ollama => new OllamaProviderClient(config, apiKey, effective),
                // LM Studio is keyless: an Authorization header is never sent, even if a key was passed.
                AiProviderKind.LmStudio => new OpenAiCompatibleProviderClient(config, apiKey: null, effective, null) { SendAuthorization = false },
                AiProviderKind.Offline => new OfflineAiProviderClient(config),
                _ => throw new ArgumentOutOfRangeException(nameof(config), config.Kind, "Unknown AI provider."),
            };
        }
    }
}
