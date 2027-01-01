using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>Newline framing of the sidecar channel (spec §3.7.2, T13).</summary>
    public class JsonRpcFramingTests
    {
        /// <summary>A stream that hands out its content in fixed-size pieces (partial reads).</summary>
        private sealed class ChunkedStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _chunk;
            private int _position;

            public ChunkedStream(byte[] data, int chunk)
            {
                _data = data;
                _chunk = chunk;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _data.Length;
            public override long Position { get => _position; set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var n = System.Math.Min(System.Math.Min(count, _chunk), _data.Length - _position);
                Array.Copy(_data, _position, buffer, offset, n);
                _position += n;
                return n;
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static async Task<List<JsonRpcLineResult>> ReadAll(byte[] data, int chunk = 4096, int maxLine = JsonRpcLineReader.DefaultMaxLineBytes)
        {
            var reader = new JsonRpcLineReader(new ChunkedStream(data, chunk), maxLine);
            var results = new List<JsonRpcLineResult>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            for (var i = 0; i < 10_000; i++)
            {
                var result = await reader.ReadLineAsync(cts.Token);
                if (result.Status == JsonRpcLineStatus.EndOfStream) break;
                results.Add(result);
            }
            return results;
        }

        private static Task<List<JsonRpcLineResult>> ReadAll(string text, int chunk = 4096, int maxLine = JsonRpcLineReader.DefaultMaxLineBytes) =>
            ReadAll(Encoding.UTF8.GetBytes(text), chunk, maxLine);

        private static List<string?> Lines(IEnumerable<JsonRpcLineResult> results) => results.Select(r => r.Line).ToList();

        [Fact]
        public async Task SingleLine_IsReturned()
        {
            var lines = await ReadAll("{\"a\":1}\n");
            Assert.Equal(new[] { "{\"a\":1}" }, Lines(lines));
        }

        [Fact]
        public async Task MultipleLines_InOneRead_AreSplit()
        {
            var lines = await ReadAll("{\"a\":1}\n{\"b\":2}\n{\"c\":3}\n");
            Assert.Equal(new[] { "{\"a\":1}", "{\"b\":2}", "{\"c\":3}" }, Lines(lines));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(7)]
        [InlineData(64)]
        public async Task PartialReads_ReassembleLines(int chunk)
        {
            var lines = await ReadAll("{\"method\":\"one\"}\n{\"method\":\"two\"}\n", chunk);
            Assert.Equal(new[] { "{\"method\":\"one\"}", "{\"method\":\"two\"}" }, Lines(lines));
        }

        [Fact]
        public async Task CrLf_IsTolerated()
        {
            var lines = await ReadAll("{\"a\":1}\r\n{\"b\":2}\r\n");
            Assert.Equal(new[] { "{\"a\":1}", "{\"b\":2}" }, Lines(lines));
        }

        [Fact]
        public async Task CrLf_SplitAcrossReads_IsTolerated()
        {
            var lines = await ReadAll("{\"a\":1}\r\n", chunk: 8);
            Assert.Equal(new[] { "{\"a\":1}" }, Lines(lines));
        }

        [Fact]
        public async Task EmptyLines_AreIgnored()
        {
            var lines = await ReadAll("\n\n{\"a\":1}\n\n\r\n{\"b\":2}\n");
            Assert.Equal(new[] { "{\"a\":1}", "{\"b\":2}" }, Lines(lines));
        }

        [Fact]
        public async Task WhitespaceOnlyLines_AreIgnored()
        {
            var lines = await ReadAll("   \n\t\n{\"a\":1}\n");
            Assert.Single(lines);
        }

        [Fact]
        public async Task Bom_AtStart_IsIgnored()
        {
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("{\"a\":1}\n")).ToArray();
            var lines = await ReadAll(bytes);
            Assert.Equal(new[] { "{\"a\":1}" }, Lines(lines));
        }

        [Fact]
        public async Task Bom_SplitAcrossReads_IsIgnored()
        {
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("{\"a\":1}\n")).ToArray();
            var lines = await ReadAll(bytes, chunk: 1);
            Assert.Equal(new[] { "{\"a\":1}" }, Lines(lines));
        }

        [Fact]
        public async Task Bom_IsOnlyIgnoredOnce()
        {
            var bom = new byte[] { 0xEF, 0xBB, 0xBF };
            var bytes = bom.Concat(Encoding.UTF8.GetBytes("{\"a\":1}\n")).Concat(bom).Concat(Encoding.UTF8.GetBytes("{\"b\":2}\n")).ToArray();
            var lines = await ReadAll(bytes);
            Assert.Equal("{\"a\":1}", lines[0].Line);
            Assert.Equal("﻿{\"b\":2}", lines[1].Line);
        }

        [Fact]
        public async Task Bom_OnItsOwnLine_IsSkippedAsBlank()
        {
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'\n' }.Concat(Encoding.UTF8.GetBytes("{\"a\":1}\n")).ToArray();
            var lines = await ReadAll(bytes);
            Assert.Equal(new[] { "{\"a\":1}" }, Lines(lines));
        }

        [Fact]
        public async Task FinalLine_WithoutNewline_IsReturnedAtEnd()
        {
            var lines = await ReadAll("{\"a\":1}\n{\"b\":2}");
            Assert.Equal(new[] { "{\"a\":1}", "{\"b\":2}" }, Lines(lines));
        }

        [Fact]
        public async Task EmptyStream_IsEndOfStream()
        {
            var reader = new JsonRpcLineReader(new MemoryStream());
            var result = await reader.ReadLineAsync();
            Assert.Equal(JsonRpcLineStatus.EndOfStream, result.Status);
            Assert.Null(result.Line);
        }

        [Fact]
        public async Task EndOfStream_IsRepeatable()
        {
            var reader = new JsonRpcLineReader(new MemoryStream(Encoding.UTF8.GetBytes("{}\n")));
            Assert.True((await reader.ReadLineAsync()).IsLine);
            Assert.Equal(JsonRpcLineStatus.EndOfStream, (await reader.ReadLineAsync()).Status);
            Assert.Equal(JsonRpcLineStatus.EndOfStream, (await reader.ReadLineAsync()).Status);
        }

        [Fact]
        public async Task Utf8_MultiByteCharacters_SplitAcrossReads_AreDecoded()
        {
            var lines = await ReadAll("{\"t\":\"héllo → 世界 🧜\"}\n", chunk: 1);
            Assert.Equal("{\"t\":\"héllo → 世界 🧜\"}", lines.Single().Line);
        }

        [Fact]
        public async Task InvalidUtf8_IsProtocolError()
        {
            var bytes = Encoding.UTF8.GetBytes("{\"a\":\"").Concat(new byte[] { 0xC3, 0x28 }).Concat(Encoding.UTF8.GetBytes("\"}\n")).ToArray();
            var lines = await ReadAll(bytes);
            Assert.Equal(JsonRpcLineStatus.InvalidUtf8, lines.Single().Status);
            Assert.True(lines.Single().IsProtocolError);
        }

        [Fact]
        public async Task LoneContinuationByte_IsProtocolError()
        {
            var bytes = new byte[] { (byte)'{', 0x80, (byte)'}', (byte)'\n' };
            var lines = await ReadAll(bytes);
            Assert.Equal(JsonRpcLineStatus.InvalidUtf8, lines.Single().Status);
        }

        [Fact]
        public async Task InvalidUtf8_Line_DoesNotPoisonTheNextLine()
        {
            var bytes = new byte[] { 0xFF, (byte)'\n' }.Concat(Encoding.UTF8.GetBytes("{\"ok\":true}\n")).ToArray();
            var lines = await ReadAll(bytes);
            Assert.Equal(JsonRpcLineStatus.InvalidUtf8, lines[0].Status);
            Assert.Equal("{\"ok\":true}", lines[1].Line);
        }

        [Fact]
        public async Task LineLongerThanCap_IsProtocolError()
        {
            var lines = await ReadAll(new string('x', 200) + "\n", maxLine: 100);
            Assert.Equal(JsonRpcLineStatus.LineTooLong, lines.Single().Status);
            Assert.True(lines.Single().ByteCount >= 200);
        }

        [Fact]
        public async Task LineExactlyAtCap_IsAccepted()
        {
            var lines = await ReadAll(new string('x', 100) + "\n", maxLine: 100);
            Assert.Equal(JsonRpcLineStatus.Line, lines.Single().Status);
            Assert.Equal(100, lines.Single().ByteCount);
        }

        [Fact]
        public async Task LineExactlyAtCap_WithCrLf_IsAccepted()
        {
            var lines = await ReadAll(new string('x', 100) + "\r\n", maxLine: 100);
            Assert.Equal(JsonRpcLineStatus.Line, lines.Single().Status);
        }

        [Fact]
        public async Task LineOneOverCap_IsRejected()
        {
            var lines = await ReadAll(new string('x', 101) + "\n", maxLine: 100);
            Assert.Equal(JsonRpcLineStatus.LineTooLong, lines.Single().Status);
        }

        [Fact]
        public async Task OverlongLine_AcrossManyReads_IsRejected_AndReadingResumes()
        {
            var lines = await ReadAll(new string('y', 5000) + "\n{\"next\":1}\n", chunk: 13, maxLine: 1000);
            Assert.Equal(JsonRpcLineStatus.LineTooLong, lines[0].Status);
            Assert.Equal("{\"next\":1}", lines[1].Line);
        }

        [Fact]
        public async Task OverlongFinalLine_WithoutNewline_IsRejected()
        {
            var lines = await ReadAll(new string('z', 300), maxLine: 100);
            Assert.Equal(JsonRpcLineStatus.LineTooLong, lines.Single().Status);
        }

        [Fact]
        public async Task DefaultCap_IsFourMegabytes_AndA5MbLineIsRejected()
        {
            Assert.Equal(4 * 1024 * 1024, JsonRpcLineReader.DefaultMaxLineBytes);
            var big = new byte[5 * 1024 * 1024 + 1];
            Array.Fill(big, (byte)'a');
            big[^1] = (byte)'\n';
            var lines = await ReadAll(big, chunk: 65536);
            Assert.Equal(JsonRpcLineStatus.LineTooLong, lines.Single().Status);
        }

        [Fact]
        public async Task ByteCount_ExcludesTerminator()
        {
            var lines = await ReadAll("abc\r\n");
            Assert.Equal(3, lines.Single().ByteCount);
        }

        [Fact]
        public async Task TotalBytesRead_CountsEverything()
        {
            var data = Encoding.UTF8.GetBytes("{}\n\n{}\r\n");
            var reader = new JsonRpcLineReader(new MemoryStream(data));
            while ((await reader.ReadLineAsync()).Status != JsonRpcLineStatus.EndOfStream) { }
            Assert.Equal(data.Length, reader.TotalBytesRead);
        }

        [Fact]
        public async Task Cancellation_IsHonouredWhileWaiting()
        {
            var pipe = new FakePipeStream();
            var reader = new JsonRpcLineReader(pipe);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.ReadLineAsync(cts.Token));
        }

        [Fact]
        public async Task LineArrivingLater_IsReturned()
        {
            var pipe = new FakePipeStream();
            var reader = new JsonRpcLineReader(pipe);
            var pending = reader.ReadLineAsync().AsTask();
            pipe.Enqueue(Encoding.UTF8.GetBytes("{\"par"));
            await Task.Delay(20);
            Assert.False(pending.IsCompleted);
            pipe.Enqueue(Encoding.UTF8.GetBytes("tial\":1}\n"));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("{\"partial\":1}", result.Line);
        }

        [Fact]
        public void Constructor_RejectsBadArguments()
        {
            Assert.Throws<ArgumentNullException>(() => new JsonRpcLineReader(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new JsonRpcLineReader(new MemoryStream(), 0));
        }

        [Fact]
        public async Task LineThenBatchArray_ParsesAsInvalidRequest()
        {
            var lines = await ReadAll("[{\"jsonrpc\":\"2.0\",\"method\":\"a\"}]\n");
            Assert.False(JsonRpcSerializer.TryParse(lines.Single().Line, out _, out var error));
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, error!.Code);
        }

        [Fact]
        public async Task SerializedMessages_NeverContainRawNewlines_SoFramingRoundTrips()
        {
            var line = JsonRpcSerializer.SerializeRequest(1, "importer/import", new { text = "line1\nline2\r\nline3" });
            Assert.DoesNotContain('\n', line);
            var lines = await ReadAll(line + "\n");
            Assert.True(JsonRpcSerializer.TryParse(lines.Single().Line, out var message, out _));
            var request = Assert.IsType<JsonRpcRequest>(message);
            Assert.Equal("line1\nline2\r\nline3", request.Params!.Value.GetProperty("text").GetString());
        }

        [Fact]
        public async Task ManySmallMessages_AreAllDelivered()
        {
            var text = string.Concat(Enumerable.Range(0, 500).Select(i => $"{{\"i\":{i}}}\n"));
            var lines = await ReadAll(text, chunk: 37);
            Assert.Equal(500, lines.Count);
            Assert.Equal("{\"i\":499}", lines[^1].Line);
        }
    }
}
