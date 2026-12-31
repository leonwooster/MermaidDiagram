using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The AI Copilot pipeline (spec §3.1.5): validate inputs and config → build prompts → call the
    /// provider → extract/parse → diff, safety scan and truncation checks. Never throws; every error
    /// message is redacted again at this boundary. Logs only mode, provider, model, elapsed time,
    /// character counts and the error kind (never prompts, sources, responses or keys).
    /// </summary>
    public sealed class AiDiagramCopilotService
    {
        public const int MaxSourceChars = 32_000, MaxPromptChars = 4_000, MaxErrorChars = 2_000;
        public const int MaxExplanationChars = 1_500;
        public const int MaxExplainMarkdownChars = 20_000;

        public const string TooLargeMessage = "Diagram is too large for AI (max 32,000 characters)";
        public const string PromptTooLongMessage = "The prompt is too long (max 4,000 characters)";
        public const string EmptyPromptMessage = "Describe the diagram you want.";
        public const string EmptyInstructionMessage = "Describe the change you want.";
        public const string EmptyErrorMessage = "There is no error message to fix.";
        public const string EmptyResultMessage = "The AI response contained no Mermaid diagram";
        public const string EmptyExplanationMessage = "The AI returned an empty explanation.";
        public const string UnchangedMessage = "The AI returned the diagram unchanged.";
        public const string TruncatedWarning = "The response was cut off; review carefully.";
        public const string CancelledMessage = "The AI request was cancelled.";
        public const string TimeoutMessage = "The AI provider didn't answer in time.";
        public const string NetworkMessage = "Couldn't reach the AI provider.";
        public const string UnexpectedMessage = "The AI request failed unexpectedly.";

        private static readonly string[] LengthFinishReasons = { "length", "max_tokens", "max_output_tokens" };

        private readonly IAiProviderClient _client;
        private readonly AiProviderConfig _config;
        private readonly TimeProvider _clock;
        private readonly bool _hasApiKey;
        private readonly IReadOnlyList<string> _knownSecrets;

        /// <summary>
        /// Creates the service for one request configuration.
        /// </summary>
        /// <param name="client">The provider client (created per request by the host).</param>
        /// <param name="config">Endpoint/model/limits; validated before every call.</param>
        /// <param name="clock">Elapsed-time source (tests pass a fake); defaults to <see cref="TimeProvider.System"/>.</param>
        /// <param name="hasApiKey">
        /// Whether <see cref="IAiSecretStore"/> holds a key for <paramref name="config"/>'s provider.
        /// False for a keyed provider (OpenAI, Anthropic, Gemini) gives <see cref="AiErrorKind.MissingKey"/>
        /// without calling the client. Ignored for Ollama, which never needs a key.
        /// </param>
        /// <param name="knownSecrets">Extra values (the provider key) redacted from every message, on top of the pattern-based redaction.</param>
        public AiDiagramCopilotService(IAiProviderClient client, AiProviderConfig config, TimeProvider? clock = null,
            bool hasApiKey = true, IEnumerable<string>? knownSecrets = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _clock = clock ?? TimeProvider.System;
            _hasApiKey = hasApiKey;
            _knownSecrets = (knownSecrets ?? Enumerable.Empty<string>()).Where(s => !string.IsNullOrEmpty(s)).ToList();
        }

        public Task<AiCopilotResult> GenerateDiagramAsync(string prompt, string? preferredDiagramType, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return Task.FromResult(Fail(AiCopilotMode.Generate, string.Empty, AiErrorKind.InvalidConfig, EmptyPromptMessage));
            if (prompt.Length > MaxPromptChars) return Task.FromResult(Fail(AiCopilotMode.Generate, string.Empty, AiErrorKind.TooLarge, PromptTooLongMessage));

            return RunAsync(AiCopilotMode.Generate, string.Empty,
                AiPromptBuilder.BuildGenerateUserPrompt(prompt, preferredDiagramType), prompt.Length, cancellationToken);
        }

        public Task<AiCopilotResult> ExplainDiagramAsync(string mermaidSource, CancellationToken cancellationToken) =>
            ExplainDiagramAsync(mermaidSource, null, cancellationToken);

        /// <summary>Explain with an optional "Focus on…" prompt (≤ 4,000 characters).</summary>
        public Task<AiCopilotResult> ExplainDiagramAsync(string mermaidSource, string? focus, CancellationToken cancellationToken)
        {
            var source = mermaidSource ?? string.Empty;
            var error = ValidateSource(AiCopilotMode.Explain, source);
            if (error != null) return Task.FromResult(error);
            if (focus != null && focus.Length > MaxPromptChars) return Task.FromResult(Fail(AiCopilotMode.Explain, source, AiErrorKind.TooLarge, PromptTooLongMessage));

            return RunAsync(AiCopilotMode.Explain, source,
                AiPromptBuilder.BuildExplainUserPrompt(source, focus), source.Length + (focus?.Length ?? 0), cancellationToken);
        }

        public Task<AiCopilotResult> RefactorDiagramAsync(string mermaidSource, string instruction, CancellationToken cancellationToken)
        {
            var source = mermaidSource ?? string.Empty;
            var error = ValidateSource(AiCopilotMode.Refactor, source);
            if (error != null) return Task.FromResult(error);
            if (string.IsNullOrWhiteSpace(instruction)) return Task.FromResult(Fail(AiCopilotMode.Refactor, source, AiErrorKind.InvalidConfig, EmptyInstructionMessage));
            if (instruction.Length > MaxPromptChars) return Task.FromResult(Fail(AiCopilotMode.Refactor, source, AiErrorKind.TooLarge, PromptTooLongMessage));

            return RunAsync(AiCopilotMode.Refactor, source,
                AiPromptBuilder.BuildRefactorUserPrompt(source, instruction), source.Length + instruction.Length, cancellationToken);
        }

        public Task<AiCopilotResult> FixSyntaxErrorAsync(string mermaidSource, string errorMessage, int? lineNumber, CancellationToken cancellationToken) =>
            FixSyntaxErrorAsync(mermaidSource, errorMessage, lineNumber, null, cancellationToken);

        /// <summary>
        /// Fix with an optional "Extra hint" (≤ 4,000 characters). Error text longer than
        /// <see cref="MaxErrorChars"/> is shortened (not rejected); a line ≤ 0 is ignored.
        /// </summary>
        public Task<AiCopilotResult> FixSyntaxErrorAsync(string mermaidSource, string errorMessage, int? lineNumber, string? hint, CancellationToken cancellationToken)
        {
            var source = mermaidSource ?? string.Empty;
            var error = ValidateSource(AiCopilotMode.FixError, source);
            if (error != null) return Task.FromResult(error);
            if (string.IsNullOrWhiteSpace(errorMessage)) return Task.FromResult(Fail(AiCopilotMode.FixError, source, AiErrorKind.InvalidConfig, EmptyErrorMessage));
            if (hint != null && hint.Length > MaxPromptChars) return Task.FromResult(Fail(AiCopilotMode.FixError, source, AiErrorKind.TooLarge, PromptTooLongMessage));

            var trimmedError = errorMessage.Trim();
            if (trimmedError.Length > MaxErrorChars) trimmedError = trimmedError.Substring(0, MaxErrorChars);
            var line = lineNumber is int n && n > 0 ? n : (int?)null;

            return RunAsync(AiCopilotMode.FixError, source,
                AiPromptBuilder.BuildFixUserPrompt(source, trimmedError, line, hint), source.Length + trimmedError.Length, cancellationToken);
        }

        /// <summary>Line endings normalized, trailing whitespace per line and surrounding blank lines removed.</summary>
        public static string NormalizeForCompare(string? source)
        {
            var lines = (source ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd());
            return string.Join("\n", lines).Trim('\n');
        }

        private AiCopilotResult? ValidateSource(AiCopilotMode mode, string source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                var message = mode switch
                {
                    AiCopilotMode.Explain => "There is no diagram to explain.",
                    AiCopilotMode.Refactor => "There is no diagram to refactor.",
                    _ => "There is no diagram to fix.",
                };
                return Fail(mode, source, AiErrorKind.InvalidConfig, message);
            }
            return source.Length > MaxSourceChars ? Fail(mode, source, AiErrorKind.TooLarge, TooLargeMessage) : null;
        }

        private async Task<AiCopilotResult> RunAsync(AiCopilotMode mode, string original, string userPrompt, int inputChars, CancellationToken cancellationToken)
        {
            var started = _clock.GetTimestamp();
            AiCopilotResult result;
            var outputChars = 0;
            try
            {
                var validation = _config.Validate();
                if (!validation.IsValid)
                {
                    result = Fail(mode, original, AiErrorKind.InvalidConfig, validation.Error ?? "The AI provider settings are invalid.");
                }
                else if (AiProviderDefaults.RequiresApiKey(_config.Kind) && !_hasApiKey)
                {
                    result = Fail(mode, original, AiErrorKind.MissingKey,
                        $"Add your {AiProviderDefaults.GetDisplayName(_config.Kind)} API key in AI Copilot Settings");
                }
                else if (cancellationToken.IsCancellationRequested)
                {
                    result = Fail(mode, original, AiErrorKind.Cancelled, CancelledMessage);
                }
                else
                {
                    var request = AiPromptBuilder.BuildRequest(AiPromptBuilder.BuildSystemPrompt(mode), userPrompt, _config);
                    var response = await _client.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
                    outputChars = response?.Text?.Length ?? 0;
                    result = response == null
                        ? Fail(mode, original, AiErrorKind.BadResponse, "The AI provider returned no response.")
                        : Process(mode, original, response, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                result = cancellationToken.IsCancellationRequested
                    ? Fail(mode, original, AiErrorKind.Cancelled, CancelledMessage)
                    : Fail(mode, original, AiErrorKind.Timeout, TimeoutMessage);
            }
            catch (HttpRequestException)
            {
                result = Fail(mode, original, AiErrorKind.Network, NetworkMessage);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AI Copilot {mode} failed ({ex.GetType().Name}).");
                result = Fail(mode, original, AiErrorKind.BadResponse, UnexpectedMessage);
            }

            var elapsed = _clock.GetElapsedTime(started);
            result = result with { Elapsed = elapsed };
            System.Diagnostics.Debug.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "AI Copilot {0} via {1}/{2}: {3} in {4:0} ms (in {5} chars, out {6} chars)",
                mode, _config.Kind, _config.Model, result.ErrorKind, elapsed.TotalMilliseconds, inputChars, outputChars));
            return result;
        }

        private AiCopilotResult Process(AiCopilotMode mode, string original, AiCompletionResponse response, CancellationToken cancellationToken)
        {
            var model = string.IsNullOrWhiteSpace(response.Model) ? _config.Model : response.Model;

            if (!response.Success)
            {
                var kind = response.ErrorKind == AiErrorKind.None ? AiErrorKind.BadResponse : response.ErrorKind;
                if (kind == AiErrorKind.Cancelled && !cancellationToken.IsCancellationRequested) kind = AiErrorKind.Timeout;
                var message = string.IsNullOrWhiteSpace(response.ErrorMessage) ? DefaultMessage(kind) : response.ErrorMessage;
                return Fail(mode, original, kind, message, model);
            }

            var lengthStop = response.FinishReason != null
                && LengthFinishReasons.Contains(response.FinishReason.Trim(), StringComparer.OrdinalIgnoreCase);

            if (mode == AiCopilotMode.Explain)
            {
                if (string.IsNullOrWhiteSpace(response.Text)) return Fail(mode, original, AiErrorKind.EmptyResult, EmptyExplanationMessage, model);
                var explanation = AiExplanationParser.Parse(response.Text);
                if (explanation.RawMarkdown.Length == 0) return Fail(mode, original, AiErrorKind.EmptyResult, EmptyExplanationMessage, model);
                var markdown = Redact(Cap(explanation.RawMarkdown, MaxExplainMarkdownChars));
                return new AiCopilotResult(true, mode, original, string.Empty, markdown, Array.Empty<DiffLine>(), _config.Kind, model, null)
                {
                    ErrorKind = AiErrorKind.None,
                    StructuredExplanation = explanation,
                    WasTruncated = lengthStop,
                    Warnings = lengthStop ? new[] { TruncatedWarning } : Array.Empty<string>(),
                };
            }

            var extraction = MermaidResponseExtractor.Extract(response.Text);
            if (!extraction.Success || string.IsNullOrWhiteSpace(extraction.Code))
            {
                return Fail(mode, original, AiErrorKind.EmptyResult, EmptyResultMessage, model);
            }

            var proposed = extraction.Code;
            if (mode != AiCopilotMode.Generate && NormalizeForCompare(proposed) == NormalizeForCompare(original))
            {
                return Fail(mode, original, AiErrorKind.Unchanged, UnchangedMessage, model);
            }

            var diff = MarkdownDiffService.ComputeDiff(original, proposed, "Current", "Proposed");
            var truncated = lengthStop || extraction.Truncated;
            var warnings = extraction.Warnings.ToList();
            if (truncated) warnings.Add(TruncatedWarning);

            return new AiCopilotResult(true, mode, original, proposed, Redact(Cap(extraction.Prose, MaxExplanationChars)),
                diff.Lines, _config.Kind, model, null)
            {
                ErrorKind = AiErrorKind.None,
                DiffSummary = diff.Summary,
                Warnings = warnings,
                SafetyWarnings = AiOutputSafetyScanner.Scan(proposed),
                WasTruncated = truncated,
            };
        }

        private static string DefaultMessage(AiErrorKind kind) => kind switch
        {
            AiErrorKind.Cancelled => CancelledMessage,
            AiErrorKind.Timeout => TimeoutMessage,
            AiErrorKind.Network => NetworkMessage,
            AiErrorKind.Unauthorized => "The API key was rejected",
            AiErrorKind.Forbidden => "The AI provider refused the request.",
            AiErrorKind.RateLimited => "The AI provider is rate limiting requests. Try again later.",
            AiErrorKind.ContentFiltered => "The AI provider blocked the response.",
            AiErrorKind.TooLarge => "The request or response was too large.",
            AiErrorKind.ServerError => "The AI provider reported a server error.",
            AiErrorKind.NotFound => "Model or endpoint not found.",
            _ => "The AI provider returned an unexpected response.",
        };

        private AiCopilotResult Fail(AiCopilotMode mode, string original, AiErrorKind kind, string message, string? model = null) =>
            new(false, mode, mode == AiCopilotMode.Generate ? string.Empty : original ?? string.Empty, string.Empty, string.Empty,
                Array.Empty<DiffLine>(), _config.Kind, model ?? _config.Model ?? string.Empty, Redact(message))
            {
                ErrorKind = kind,
            };

        private string Redact(string text) => AiSecretRedactor.Redact(text, _knownSecrets);

        private static string Cap(string text, int max) =>
            text.Length > max ? text.Substring(0, max - 1).TrimEnd() + "…" : text;
    }
}
