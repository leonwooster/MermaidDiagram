using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Shared offline HTTP test helper: records every request (method, URI, headers, body text and parsed
/// JSON body) and replays canned responses in sequence (the last one repeats), throws a given
/// exception, or waits (honouring the cancellation token) before answering.
/// </summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
    private Func<HttpRequestMessage, HttpResponseMessage>? _last;

    /// <summary>A captured request (copied before the request object is disposed).</summary>
    public sealed record CapturedRequest(
        HttpMethod Method,
        Uri? Uri,
        IReadOnlyDictionary<string, string> Headers,
        string? Body,
        JsonElement? Json)
    {
        /// <summary>Header value (case-insensitive name), or null.</summary>
        public string? Header(string name) =>
            Headers.TryGetValue(name, out var value) ? value : null;
    }

    public List<CapturedRequest> Requests { get; } = new();

    public CapturedRequest LastRequest => Requests[^1];

    /// <summary>Thrown from SendAsync instead of answering (after capture).</summary>
    public Exception? ThrowOnSend { get; set; }

    /// <summary>Delay before answering; uses <c>Task.Delay(delay, ct)</c> so cancellation is honoured.</summary>
    public TimeSpan? Delay { get; set; }

    /// <summary>When true, Dispose() was called on the handler.</summary>
    public bool Disposed { get; private set; }

    /// <summary>Queues a JSON response.</summary>
    public FakeHttpMessageHandler RespondJson(string json, HttpStatusCode status = HttpStatusCode.OK, Action<HttpResponseMessage>? configure = null)
    {
        return Respond(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            configure?.Invoke(response);
            return response;
        });
    }

    /// <summary>Queues a JSON response built from an object.</summary>
    public FakeHttpMessageHandler RespondObject(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        RespondJson(JsonSerializer.Serialize(body), status);

    /// <summary>Queues a plain-text response.</summary>
    public FakeHttpMessageHandler RespondText(string text, HttpStatusCode status, string mediaType = "text/plain") =>
        Respond(_ => new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, mediaType) });

    /// <summary>Queues a raw response factory.</summary>
    public FakeHttpMessageHandler Respond(Func<HttpRequestMessage, HttpResponseMessage> factory)
    {
        _responses.Enqueue(factory);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        string? body = null;
        JsonElement? json = null;
        if (request.Content != null)
        {
            foreach (var header in request.Content.Headers)
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }
            body = await request.Content.ReadAsStringAsync(cancellationToken);
            try
            {
                using var document = JsonDocument.Parse(body);
                json = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                json = null;
            }
        }

        Requests.Add(new CapturedRequest(request.Method, request.RequestUri, headers, body, json));

        if (Delay is { } delay)
        {
            await Task.Delay(delay, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (ThrowOnSend != null) throw ThrowOnSend;

        if (_responses.Count > 0) _last = _responses.Dequeue();
        if (_last == null) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        var response = _last(request);
        response.RequestMessage = request;
        return response;
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }

    /// <summary>A response whose body streams <paramref name="size"/> bytes without a Content-Length header.</summary>
    public static HttpResponseMessage LargeStreamingResponse(int size)
    {
        var content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(new string('a', size))));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentLength = null;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}
