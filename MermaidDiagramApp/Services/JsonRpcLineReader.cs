using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>Outcome kind of <see cref="JsonRpcLineReader.ReadLineAsync"/>.</summary>
    public enum JsonRpcLineStatus
    {
        /// <summary>A complete, non-empty line (without the terminator).</summary>
        Line,
        /// <summary>The stream ended (no more lines).</summary>
        EndOfStream,
        /// <summary>A line exceeded the cap; a protocol error (the host kills the sidecar).</summary>
        LineTooLong,
        /// <summary>A line wasn't valid UTF-8; a protocol error.</summary>
        InvalidUtf8
    }

    /// <summary>One read result; <see cref="ByteCount"/> is the raw size of the line (without terminator).</summary>
    public readonly record struct JsonRpcLineResult(JsonRpcLineStatus Status, string? Line, long ByteCount)
    {
        public bool IsLine => Status == JsonRpcLineStatus.Line;
        public bool IsProtocolError => Status is JsonRpcLineStatus.LineTooLong or JsonRpcLineStatus.InvalidUtf8;
    }

    /// <summary>
    /// Newline-delimited framing for the sidecar channel (spec §3.7.2): splits a byte stream into
    /// UTF-8 lines on <c>\n</c>, tolerates <c>\r\n</c>, skips blank lines, ignores one UTF-8 BOM at the
    /// very start, handles arbitrary partial reads, reports lines longer than
    /// <see cref="MaxLineBytes"/> (default 4 MB) and invalid UTF-8 as protocol errors instead of
    /// throwing. A final line without a terminator is returned at end of stream. After a protocol
    /// error the offending line is discarded and reading can continue (the host normally kills the
    /// process instead). Not thread-safe: one reader loop per stream.
    /// </summary>
    public sealed class JsonRpcLineReader
    {
        public const int DefaultMaxLineBytes = 4 * 1024 * 1024;
        private const int ChunkSize = 16 * 1024;

        private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly Stream _stream;
        private readonly byte[] _chunk = new byte[ChunkSize];
        private int _chunkStart;
        private int _chunkEnd;
        private byte[] _line = new byte[1024];
        private int _lineLength;
        private bool _overflow;
        private long _overflowBytes;
        private bool _atStart = true;
        private bool _ended;

        public JsonRpcLineReader(Stream stream, int maxLineBytes = DefaultMaxLineBytes)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (maxLineBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));
            MaxLineBytes = maxLineBytes;
        }

        public int MaxLineBytes { get; }

        /// <summary>Total bytes consumed from the stream so far.</summary>
        public long TotalBytesRead { get; private set; }

        /// <summary>Reads the next non-blank line, end of stream, or a protocol error.</summary>
        public async ValueTask<JsonRpcLineResult> ReadLineAsync(CancellationToken cancellationToken = default)
        {
            while (true)
            {
                // Scan the buffered chunk for a newline
                var buffered = TryTakeBufferedLine();
                if (buffered.HasValue) return buffered.Value;

                if (_ended)
                {
                    if (_lineLength > 0 || _overflow)
                    {
                        var last = CompleteLine();
                        if (last.HasValue) return last.Value;
                    }
                    return new JsonRpcLineResult(JsonRpcLineStatus.EndOfStream, null, 0);
                }

                var read = await _stream.ReadAsync(_chunk.AsMemory(0, ChunkSize), cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    _ended = true;
                    continue;
                }
                TotalBytesRead += read;
                _chunkStart = 0;
                _chunkEnd = read;
            }
        }

        private JsonRpcLineResult? TryTakeBufferedLine()
        {
            while (_chunkStart < _chunkEnd)
            {
                var span = new ReadOnlySpan<byte>(_chunk, _chunkStart, _chunkEnd - _chunkStart);
                var newline = span.IndexOf((byte)'\n');
                if (newline < 0)
                {
                    Append(span);
                    _chunkStart = _chunkEnd;
                    return null;
                }
                Append(span.Slice(0, newline));
                _chunkStart += newline + 1;
                var result = CompleteLine();
                if (result.HasValue) return result;
            }
            return null;
        }

        private void Append(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length == 0) return;
            if (_overflow)
            {
                _overflowBytes += bytes.Length;
                return;
            }
            if (_lineLength + (long)bytes.Length > MaxLineBytes + 4L)
            {
                // Slack for a trailing '\r' and a leading BOM on a line of exactly MaxLineBytes
                _overflow = true;
                _overflowBytes = _lineLength + (long)bytes.Length;
                _lineLength = 0;
                return;
            }
            EnsureCapacity(_lineLength + bytes.Length);
            bytes.CopyTo(new Span<byte>(_line, _lineLength, bytes.Length));
            _lineLength += bytes.Length;
        }

        private void EnsureCapacity(int size)
        {
            if (size <= _line.Length) return;
            var next = _line.Length;
            while (next < size) next = next >= int.MaxValue / 2 ? int.MaxValue : next * 2;
            Array.Resize(ref _line, next);
        }

        private JsonRpcLineResult? CompleteLine()
        {
            if (_overflow)
            {
                _atStart = false;
                var size = _overflowBytes;
                _overflow = false;
                _overflowBytes = 0;
                _lineLength = 0;
                return new JsonRpcLineResult(JsonRpcLineStatus.LineTooLong, null, size);
            }

            var offset = 0;
            var length = _lineLength;
            if (_atStart)
            {
                // One UTF-8 BOM is tolerated at the very start of the stream
                _atStart = false;
                if (length >= 3 && _line[0] == 0xEF && _line[1] == 0xBB && _line[2] == 0xBF)
                {
                    offset = 3;
                    length -= 3;
                }
            }
            if (length > 0 && _line[offset + length - 1] == (byte)'\r') length--;
            _lineLength = 0;
            if (length > MaxLineBytes)
            {
                return new JsonRpcLineResult(JsonRpcLineStatus.LineTooLong, null, length);
            }

            string text;
            try
            {
                text = StrictUtf8.GetString(_line, offset, length);
            }
            catch (DecoderFallbackException)
            {
                return new JsonRpcLineResult(JsonRpcLineStatus.InvalidUtf8, null, length);
            }
            if (string.IsNullOrWhiteSpace(text)) return null;
            return new JsonRpcLineResult(JsonRpcLineStatus.Line, text, length);
        }
    }
}
