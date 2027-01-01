using System;
using System.Collections.Generic;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models
{
    /// <summary>
    /// AI providers the Copilot can talk to: BYOK cloud providers, local Ollama, local LM Studio
    /// (keyless OpenAI-compatible) and the built-in Offline rules. Append only (ordinals are persisted).
    /// </summary>
    public enum AiProviderKind { OpenAI, Anthropic, Gemini, Ollama, LmStudio = 4, Offline = 5 }

    /// <summary>Refactor presets of the Copilot panel (v2.0). <see cref="Free"/> = the typed instruction only.</summary>
    public enum AiRefactorPreset { Free, CleanLayout, LeftToRight, GroupSubgraphs, ReadableIds }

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

        /// <summary>True when a streamed response was stopped early (e.g. the 2 MB cap); v2.0.</summary>
        public bool WasTruncated { get; init; }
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

    /// <summary>
    /// One Copilot request for <c>AiDiagramCopilotService.RunAsync</c> (v2.0). <paramref name="Source"/> is
    /// the current diagram (ignored for Generate); <paramref name="Prompt"/> is the description (Generate),
    /// the focus (Explain, when <see cref="Focus"/> is null), the instruction (Refactor) or the hint
    /// (FixError, when <see cref="Hint"/> is null).
    /// </summary>
    public sealed record AiCopilotRequest(AiCopilotMode Mode, string? Source, string? Prompt)
    {
        /// <summary>Generate only: a whitelisted type such as "flowchart" or "sequence".</summary>
        public string? PreferredDiagramType { get; init; }

        /// <summary>FixError only: the renderer's error message.</summary>
        public string? Error { get; init; }

        /// <summary>FixError only: 1-based error line (≤ 0 ignored).</summary>
        public int? ErrorLine { get; init; }

        /// <summary>FixError only: optional extra hint (falls back to <see cref="Prompt"/>).</summary>
        public string? Hint { get; init; }

        /// <summary>Explain only: optional focus (falls back to <see cref="Prompt"/>).</summary>
        public string? Focus { get; init; }

        /// <summary>Refactor only: a preset instruction; <see cref="AiRefactorPreset.Free"/> uses <see cref="Prompt"/> alone.</summary>
        public AiRefactorPreset Preset { get; init; }
    }

    /// <summary>Throttled streaming progress: the text so far, its length and the time since the request started.</summary>
    public sealed record AiStreamProgress(string AccumulatedText, int CharCount, TimeSpan Elapsed);
}
