using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Offline streaming HTTP fake (v2.0): records requests like <see cref="FakeHttpMessageHandler"/> and
/// answers with a body that is read back in the exact byte chunks given (so tests can split lines and
/// UTF-8 sequences anywhere). A chunk index can block until the read is cancelled, to test cancel
/// mid-stream and idle timeouts without sleeping.
/// </summary>
public sealed class FakeStreamingHttpHandler : HttpMessageHandler
{
    private readonly List<byte[]> _chunks;

    public FakeStreamingHttpHandler(IEnumerable<byte[]> chunks, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "text/event-stream")
    {
        _chunks = chunks.ToList();
        Status = status;
        MediaType = mediaType;
    }

    public List<FakeHttpMessageHandler.CapturedRequest> Requests { get; } = new();

    public FakeHttpMessageHandler.CapturedRequest LastRequest => Requests[^1];

    public HttpStatusCode Status { get; }

    public string MediaType { get; }

    /// <summary>When set, reading chunk number N (0-based) waits until the read is cancelled.</summary>
    public int? BlockAtChunk { get; set; }

    /// <summary>Chunks handed out so far.</summary>
    public int ChunksServed { get; private set; }

    /// <summary>Set when the response stream was disposed.</summary>
    public bool StreamDisposed { get; private set; }

    /// <summary>The whole body in <paramref name="chunkSize"/>-byte chunks (UTF-8).</summary>
    public static FakeStreamingHttpHandler SplitEvery(string body, int chunkSize, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "text/event-stream")
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var chunks = new List<byte[]>();
        for (var i = 0; i < bytes.Length; i += chunkSize) chunks.Add(bytes.Skip(i).Take(chunkSize).ToArray());
        return new FakeStreamingHttpHandler(chunks, status, mediaType);
    }

    /// <summary>One chunk per string (UTF-8).</summary>
    public static FakeStreamingHttpHandler FromParts(params string[] parts) =>
        new(parts.Select(p => Encoding.UTF8.GetBytes(p)));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers) headers[header.Key] = string.Join(", ", header.Value);
        string? body = null;
        JsonElement? json = null;
        if (request.Content != null)
        {
            foreach (var header in request.Content.Headers) headers[header.Key] = string.Join(", ", header.Value);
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
        Requests.Add(new FakeHttpMessageHandler.CapturedRequest(request.Method, request.RequestUri, headers, body, json));
        cancellationToken.ThrowIfCancellationRequested();

        var content = new StreamContent(new ChunkedStream(this));
        content.Headers.ContentType = new MediaTypeHeaderValue(MediaType);
        content.Headers.ContentLength = null;
        return new HttpResponseMessage(Status) { Content = content, RequestMessage = request };
    }

    private sealed class ChunkedStream : Stream
    {
        private readonly FakeStreamingHttpHandler _owner;
        private int _index;
        private byte[]? _pending;
        private int _offset;

        public ChunkedStream(FakeStreamingHttpHandler owner) => _owner = owner;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pending == null || _offset >= _pending.Length)
            {
                if (_index >= _owner._chunks.Count) return 0;
                if (_owner.BlockAtChunk == _index)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                _pending = _owner._chunks[_index++];
                _offset = 0;
                _owner.ChunksServed++;
                if (_pending.Length == 0) return await ReadAsync(buffer, cancellationToken);
            }
            var n = System.Math.Min(buffer.Length, _pending.Length - _offset);
            _pending.AsMemory(_offset, n).CopyTo(buffer);
            _offset += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _owner.StreamDisposed = true;
            base.Dispose(disposing);
        }
    }
}
