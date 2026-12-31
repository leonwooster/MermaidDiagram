using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Scriptable <see cref="IAiProviderClient"/> for Copilot tests: captures every request and replies
/// with a canned response, a response factory, an exception, or waits until cancelled.
/// </summary>
internal sealed class FakeAiProviderClient : IAiProviderClient
{
    public FakeAiProviderClient(AiProviderKind kind = AiProviderKind.Ollama)
    {
        Kind = kind;
    }

    public AiProviderKind Kind { get; }

    public List<AiCompletionRequest> Requests { get; } = new();

    public int CallCount => Requests.Count;

    public AiCompletionRequest? LastRequest => Requests.Count > 0 ? Requests[^1] : null;

    /// <summary>Response factory; the default returns <see cref="ResponseText"/> as a success.</summary>
    public Func<AiCompletionRequest, AiCompletionResponse>? Responder { get; set; }

    public string ResponseText { get; set; } = string.Empty;

    public string? FinishReason { get; set; } = "stop";

    public string ResponseModel { get; set; } = string.Empty;

    /// <summary>Thrown from <see cref="CompleteAsync"/> when set.</summary>
    public Exception? Throw { get; set; }

    /// <summary>When true, <see cref="CompleteAsync"/> waits until the token is cancelled.</summary>
    public bool WaitForCancellation { get; set; }

    public static FakeAiProviderClient Replying(string text, AiProviderKind kind = AiProviderKind.Ollama, string? finishReason = "stop") =>
        new(kind) { ResponseText = text, FinishReason = finishReason };

    public static FakeAiProviderClient Failing(AiErrorKind errorKind, string? message, int? status = null, AiProviderKind kind = AiProviderKind.Ollama) =>
        new(kind) { Responder = r => new AiCompletionResponse(false, string.Empty, r.Model, errorKind, message, status) };

    public async Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        if (Throw != null) throw Throw;
        if (WaitForCancellation)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        if (Responder != null) return Responder(request);
        return new AiCompletionResponse(true, ResponseText, ResponseModel.Length > 0 ? ResponseModel : request.Model, AiErrorKind.None, null, 200)
        {
            FinishReason = FinishReason,
        };
    }

    public Task<AiConnectionTestResult> TestConnectionAsync(CancellationToken ct) =>
        Task.FromResult(new AiConnectionTestResult(true, "Connected", Array.Empty<string>()));
}
