using System;
using System.Collections.Generic;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models
{
    /// <summary>AI providers the Copilot can talk to (BYOK cloud providers or local Ollama).</summary>
    public enum AiProviderKind { OpenAI, Anthropic, Gemini, Ollama }

    /// <summary>Copilot panel modes.</summary>
    public enum AiCopilotMode { Generate, Explain, Refactor, FixError }

    /// <summary>Normalized failure categories for provider calls and Copilot results.</summary>
    public enum AiErrorKind
    {
        None, InvalidConfig, MissingKey, Unauthorized, Forbidden, NotFound, RateLimited, Timeout, Network,
        ServerError, BadResponse, ContentFiltered, TooLarge, Cancelled, EmptyResult, Unchanged
    }

    /// <summary>Provider endpoint/model configuration. Never holds the API key.</summary>
    public sealed record AiProviderConfig(AiProviderKind Kind, string Endpoint, string Model)
    {
        /// <summary>Per-request timeout; clamped 5..300 on use.</summary>
        public int TimeoutSeconds { get; init; } = 60;

        /// <summary>Clamped 256..16384 on use.</summary>
        public int MaxOutputTokens { get; init; } = 4096;

        /// <summary>Clamped 0..1 on use.</summary>
        public double Temperature { get; init; } = 0.2;

        public static AiProviderConfig Default(AiProviderKind kind) => AiProviderDefaults.For(kind);

        public AiConfigValidation Validate() => AiEndpointValidator.Validate(this);
    }

    public sealed record AiConfigValidation(bool IsValid, string? Error, IReadOnlyList<string> Warnings);

    public sealed record AiCompletionRequest(string SystemPrompt, string UserPrompt, string Model, double Temperature, int MaxOutputTokens);

    /// <summary>Result of one provider call. <paramref name="ErrorMessage"/> is always redacted and sanitized.</summary>
    public sealed record AiCompletionResponse(bool Success, string Text, string Model, AiErrorKind ErrorKind, string? ErrorMessage, int? HttpStatus)
    {
        /// <summary>"stop", "length", "max_tokens", "safety", … as reported by the provider.</summary>
        public string? FinishReason { get; init; }

        public TimeSpan Elapsed { get; init; }
    }

    /// <summary>Connection test outcome. <paramref name="Message"/> is redacted and sanitized.</summary>
    public sealed record AiConnectionTestResult(bool Success, string Message, IReadOnlyList<string> Models);

    public sealed record AiExplanation(string Overview, IReadOnlyList<string> Components, IReadOnlyList<string> Relationships, string? Notes, string RawMarkdown);

    /// <summary>
    /// Outcome of a Copilot request. <paramref name="OriginalSource"/> is "" for Generate,
    /// <paramref name="ProposedSource"/> is "" for Explain, <paramref name="DiffLines"/> is empty for
    /// Explain and failures, and <paramref name="ErrorMessage"/> is sanitized (null on success).
    /// </summary>
    public sealed record AiCopilotResult(
        bool Success,
        AiCopilotMode Mode,
        string OriginalSource,
        string ProposedSource,
        string Explanation,
        IReadOnlyList<DiffLine> DiffLines,
        AiProviderKind Provider,
        string Model,
        string? ErrorMessage)
    {
        public AiErrorKind ErrorKind { get; init; }

        /// <summary>Explain mode only.</summary>
        public AiExplanation? StructuredExplanation { get; init; }

        /// <summary>Extractor and truncation notes.</summary>
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

        /// <summary>Output safety scan findings (spec §3.1.7).</summary>
        public IReadOnlyList<string> SafetyWarnings { get; init; } = Array.Empty<string>();

        public DiffSummary? DiffSummary { get; init; }

        public TimeSpan Elapsed { get; init; }

        public bool WasTruncated { get; init; }
    }
}
