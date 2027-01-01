using System.IO;
using System.Text;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class WebSocketHandshakeTests
{
    private const string Room = "K7MQ2P";
    private const string SampleKey = "dGhlIHNhbXBsZSBub25jZQ==";

    private static string Head(string path = "/coedit/K7MQ2P", string method = "GET", string version = "HTTP/1.1", params string[] drop) =>
        Head(path, method, version, drop, Array.Empty<string>());

    private static string Head(string path, string method, string version, string[] drop, string[] extra)
    {
        var headers = new List<(string, string)>
        {
            ("Host", "127.0.0.1:47810"),
            ("Upgrade", "websocket"),
            ("Connection", "Upgrade"),
            ("Sec-WebSocket-Version", "13"),
            ("Sec-WebSocket-Key", SampleKey),
            ("Sec-WebSocket-Protocol", "mdd-coedit.v1"),
        };
        var builder = new StringBuilder($"{method} {path} {version}\r\n");
        foreach (var (name, value) in headers)
        {
            if (!drop.Contains(name)) builder.Append(name).Append(": ").Append(value).Append("\r\n");
        }
        foreach (var line in extra) builder.Append(line).Append("\r\n");
        return builder.ToString().TrimEnd('\r', '\n');
    }

    private static WebSocketHandshakeResult Validate(string head, bool full = false) =>
        WebSocketHandshake.Validate(WebSocketHandshake.ParseRequestHead(head), Room, full);

    private static string With(params string[] extra) => Head("/coedit/K7MQ2P", "GET", "HTTP/1.1", Array.Empty<string>(), extra);

    [Fact]
    public void AcceptKey_Rfc6455Sample()
    {
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", WebSocketHandshake.ComputeAcceptKey(SampleKey));
    }

    [Fact]
    public void ValidRequest_101_WithAcceptKey()
    {
        var result = Validate(Head());
        Assert.True(result.Success);
        Assert.Equal(101, result.StatusCode);
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", result.AcceptKey);
    }

    [Fact]
    public void SwitchingProtocolsResponse_Shape()
    {
        var response = WebSocketHandshake.BuildSwitchingProtocolsResponse("abc=");
        Assert.StartsWith("HTTP/1.1 101 Switching Protocols\r\n", response);
        Assert.Contains("Upgrade: websocket\r\n", response);
        Assert.Contains("Connection: Upgrade\r\n", response);
        Assert.Contains("Sec-WebSocket-Accept: abc=\r\n", response);
        Assert.Contains("Sec-WebSocket-Protocol: mdd-coedit.v1\r\n", response);
        Assert.EndsWith("\r\n\r\n", response);
    }

    [Theory]
    [InlineData("Origin: http://evil.example")]
    [InlineData("Origin: null")]
    [InlineData("origin: http://127.0.0.1")]
    [InlineData("ORIGIN: file://")]
    public void AnyOriginHeader_403(string originLine)
    {
        Assert.Equal(403, Validate(With(originLine)).StatusCode);
    }

    [Fact]
    public void Origin_CheckedBeforePath()
    {
        Assert.Equal(403, Validate(Head("/elsewhere", "GET", "HTTP/1.1", Array.Empty<string>(), new[] { "Origin: http://x" })).StatusCode);
    }

    [Theory]
    [InlineData("Upgrade")]
    [InlineData("Connection")]
    [InlineData("Sec-WebSocket-Version")]
    [InlineData("Sec-WebSocket-Key")]
    [InlineData("Sec-WebSocket-Protocol")]
    public void MissingRequiredHeader_400(string header)
    {
        Assert.Equal(400, Validate(Head(drop: header)).StatusCode);
    }

    [Theory]
    [InlineData("Sec-WebSocket-Protocol: chat, superchat")]
    [InlineData("Sec-WebSocket-Protocol: MDD-COEDIT.V1")]
    public void WrongSubprotocol_400(string line)
    {
        var head = Head("/coedit/K7MQ2P", "GET", "HTTP/1.1", new[] { "Sec-WebSocket-Protocol" }, new[] { line });
        Assert.Equal(400, Validate(head).StatusCode);
    }

    [Fact]
    public void SubprotocolInList_Accepted()
    {
        var head = Head("/coedit/K7MQ2P", "GET", "HTTP/1.1", new[] { "Sec-WebSocket-Protocol" }, new[] { "Sec-WebSocket-Protocol: chat, mdd-coedit.v1" });
        Assert.True(Validate(head).Success);
    }

    [Theory]
    [InlineData("Sec-WebSocket-Key: short")]
    [InlineData("Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ")]
    [InlineData("Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZSEh")]
    [InlineData("Sec-WebSocket-Key: !!!!!!!!!!!!!!!!!!!!!!==")]
    public void BadKey_400(string line)
    {
        var head = Head("/coedit/K7MQ2P", "GET", "HTTP/1.1", new[] { "Sec-WebSocket-Key" }, new[] { line });
        Assert.Equal(400, Validate(head).StatusCode);
    }

    [Fact]
    public void WrongVersion_400()
    {
        var head = Head("/coedit/K7MQ2P", "GET", "HTTP/1.1", new[] { "Sec-WebSocket-Version" }, new[] { "Sec-WebSocket-Version: 8" });
        Assert.Equal(400, Validate(head).StatusCode);
    }

    [Theory]
    [InlineData("POST", "HTTP/1.1")]
    [InlineData("GET", "HTTP/1.0")]
    [InlineData("get", "HTTP/1.1")]
    public void WrongMethodOrVersion_400(string method, string version)
    {
        Assert.Equal(400, Validate(Head("/coedit/K7MQ2P", method, version)).StatusCode);
    }

    [Fact]
    public void PlainHttpGet_400()
    {
        Assert.Equal(400, Validate("GET / HTTP/1.1\r\nHost: 127.0.0.1").StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/coedit/")]
    [InlineData("/coedit/ABC234")]
    [InlineData("/coedit/k7mq2p")]
    [InlineData("/coedit/K7MQ2P/")]
    [InlineData("/coedit/K7MQ2P?x=1")]
    [InlineData("/COEDIT/K7MQ2P")]
    [InlineData("/other/K7MQ2P")]
    public void WrongPathOrRoom_404(string path)
    {
        Assert.Equal(404, Validate(Head(path)).StatusCode);
    }

    [Fact]
    public void RoomFull_503()
    {
        Assert.Equal(503, Validate(Head(), full: true).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("GET /coedit/K7MQ2P")]
    [InlineData("GET  /coedit/K7MQ2P HTTP/1.1")]
    [InlineData("GET /coedit/K7MQ2P HTTP/1.1\r\nNoColonHere")]
    [InlineData("GET /coedit/K7MQ2P HTTP/1.1\r\n folded: x")]
    [InlineData("GET /coedit/K7MQ2P HTTP/1.1\r\n: empty-name")]
    public void MalformedHead_400(string head)
    {
        Assert.Equal(400, Validate(head).StatusCode);
    }

    [Fact]
    public void HeaderNames_CaseInsensitive_ConnectionTokenList()
    {
        var head = "GET /coedit/K7MQ2P HTTP/1.1\r\nupgrade: WebSocket\r\nconnection: keep-alive, Upgrade\r\nsec-websocket-version: 13\r\nsec-websocket-key: " + SampleKey + "\r\nsec-websocket-protocol: mdd-coedit.v1";
        Assert.True(Validate(head).Success);
    }

    [Theory]
    [InlineData(400, "Bad Request")]
    [InlineData(403, "Forbidden")]
    [InlineData(404, "Not Found")]
    [InlineData(503, "Service Unavailable")]
    public void ErrorResponse_Shape(int status, string reason)
    {
        var response = WebSocketHandshake.BuildErrorResponse(status);
        Assert.StartsWith($"HTTP/1.1 {status} {reason}\r\n", response);
        Assert.Contains("Connection: close\r\n", response);
    }

    [Fact]
    public async Task ReadHead_StopsAtBlankLine_WithoutConsumingFrameBytes()
    {
        var bytes = Encoding.ASCII.GetBytes(Head() + "\r\n\r\n" + "FRAME");
        using var stream = new MemoryStream(bytes);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (status, head) = await WebSocketHandshake.ReadRequestHeadAsync(stream, 8192, TimeSpan.FromSeconds(5), cts.Token);
        Assert.Equal(HandshakeReadStatus.Ok, status);
        Assert.Equal(Head(), head);
        Assert.Equal(bytes.Length - 5, stream.Position);
    }

    [Fact]
    public async Task ReadHead_Oversize_TooLarge()
    {
        var bytes = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nX: " + new string('a', 9000) + "\r\n\r\n");
        using var stream = new MemoryStream(bytes);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (status, head) = await WebSocketHandshake.ReadRequestHeadAsync(stream, 8192, TimeSpan.FromSeconds(5), cts.Token);
        Assert.Equal(HandshakeReadStatus.TooLarge, status);
        Assert.Null(head);
    }

    [Fact]
    public async Task ReadHead_EndOfStream_Closed()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\n"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (status, _) = await WebSocketHandshake.ReadRequestHeadAsync(stream, 8192, TimeSpan.FromSeconds(5), cts.Token);
        Assert.Equal(HandshakeReadStatus.Closed, status);
    }

    [Fact]
    public async Task ReadHead_SlowClient_Timeout()
    {
        using var stream = new NeverEndingStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var started = DateTime.UtcNow;
        var (status, _) = await WebSocketHandshake.ReadRequestHeadAsync(stream, 8192, TimeSpan.FromMilliseconds(200), cts.Token);
        Assert.Equal(HandshakeReadStatus.Timeout, status);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void SourceContainsRequiredLiterals()
    {
        Assert.Equal("258EAFA5-E914-47DA-95CA-C5AB0DC85B11", WebSocketHandshake.AcceptGuid);
        Assert.Equal("mdd-coedit.v1", WebSocketHandshake.SubProtocol);
    }

    /// <summary>Sends one byte, then blocks until cancelled (a slowloris client).</summary>
    private sealed class NeverEndingStream : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span[0] = (byte)'G';
                return 1;
            }
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
