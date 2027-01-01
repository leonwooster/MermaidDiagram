using System.Collections.Generic;
using System.Threading;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One streamed piece of a reply. <paramref name="TextDelta"/> is the new text (may be empty on the
    /// final chunk); <paramref name="IsFinal"/> marks the last chunk of a successful stream.
    /// </summary>
    public sealed record AiStreamChunk(string TextDelta, bool IsFinal, string? FinishReason = null);

    /// <summary>
    /// Filled when a <see cref="IAiStreamingProviderClient.StreamAsync"/> enumeration ends: the same
    /// response <see cref="IAiProviderClient.CompleteAsync"/> would have returned (success with the whole
    /// text, or a redacted failure; a cap hit is <see cref="AiErrorKind.TooLarge"/> + <c>WasTruncated</c>).
    /// </summary>
    public sealed class AiStreamOutcome
    {
        public AiCompletionResponse? Response { get; set; }
    }

    /// <summary>A provider client that can stream its reply (v2.0, spec §3.2).</summary>
    public interface IAiStreamingProviderClient : IAiProviderClient
    {
        /// <summary>
        /// Streams the reply. Never throws for HTTP/parse errors or cancellation: the enumeration just ends
        /// and <paramref name="outcome"/>.<see cref="AiStreamOutcome.Response"/> reports what happened.
        /// </summary>
        IAsyncEnumerable<AiStreamChunk> StreamAsync(AiCompletionRequest request, AiStreamOutcome outcome, CancellationToken ct);
    }
}
