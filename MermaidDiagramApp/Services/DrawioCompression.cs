using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// draw.io's compressed <c>&lt;diagram&gt;</c> payload (spec §5.3): <c>Graph.compress</c> =
    /// <c>base64(rawDeflate(encodeURIComponent(xml)))</c>; <c>Graph.decompress</c> is the inverse. Raw deflate = no zlib
    /// header (<see cref="DeflateStream"/>). Decompression is capped while streaming (zip-bomb guard) and never throws.
    /// </summary>
    public static class DrawioCompression
    {
        /// <summary>Largest accepted base64 payload (characters).</summary>
        public const int MaxBase64Chars = 20_000_000;

        /// <summary>Largest inflated output (bytes), enforced while inflating.</summary>
        public const int MaxInflatedBytes = 20 * 1024 * 1024;

        public const string DamagedMessage = "This draw.io file is damaged or too large";

        /// <summary><c>base64(rawDeflate(Uri.EscapeDataString(xml)))</c>, <see cref="CompressionLevel.Optimal"/>.</summary>
        public static string Compress(string xml)
        {
            if (xml == null) throw new ArgumentNullException(nameof(xml));
            var escaped = EscapeDataString(xml);
            return Convert.ToBase64String(DeflateRaw(Encoding.UTF8.GetBytes(escaped)));
        }

        /// <summary>
        /// Inverse of <see cref="Compress"/>: base64 → raw inflate (capped) → UTF-8 → <see cref="Uri.UnescapeDataString"/>.
        /// When the inflated text already starts with <c>&lt;</c> (legacy payloads without URI encoding) it is used as is.
        /// False with a user-facing <paramref name="error"/> on bad base64, a truncated/corrupt stream or an oversized payload.
        /// </summary>
        public static bool TryDecompress(string? base64, out string xml, out string? error)
        {
            xml = string.Empty;
            error = null;
            if (string.IsNullOrWhiteSpace(base64))
            {
                error = DamagedMessage;
                return false;
            }
            if (base64.Length > MaxBase64Chars)
            {
                error = DamagedMessage;
                return false;
            }

            byte[] compressed;
            try
            {
                compressed = Convert.FromBase64String(StripWhitespace(base64));
            }
            catch (FormatException)
            {
                error = DamagedMessage;
                return false;
            }

            if (!TryInflateRaw(compressed, MaxInflatedBytes, out var inflated))
            {
                error = DamagedMessage;
                return false;
            }

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(inflated);
            }
            catch (DecoderFallbackException)
            {
                error = DamagedMessage;
                return false;
            }

            var trimmed = text.TrimStart();
            if (trimmed.StartsWith("<", StringComparison.Ordinal))
            {
                xml = text;
                return true;
            }

            try
            {
                xml = Uri.UnescapeDataString(text);
            }
            catch (Exception ex) when (ex is UriFormatException or ArgumentException)
            {
                error = DamagedMessage;
                return false;
            }
            if (xml.Length == 0)
            {
                error = DamagedMessage;
                return false;
            }
            return true;
        }

        /// <summary><see cref="TryDecompress"/> returning null on failure.</summary>
        public static string? Decompress(string? base64) => TryDecompress(base64, out var xml, out _) ? xml : null;

        /// <summary>Raw deflate (no zlib header) at <see cref="CompressionLevel.Optimal"/>.</summary>
        public static byte[] DeflateRaw(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            using var output = new MemoryStream();
            using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(data, 0, data.Length);
            }
            return output.ToArray();
        }

        /// <summary>
        /// Raw inflate with a streaming cap: stops and returns false as soon as more than <paramref name="maxBytes"/>
        /// would be produced, and on a corrupt or truncated stream.
        /// </summary>
        public static bool TryInflateRaw(byte[] data, int maxBytes, out byte[] result)
        {
            result = Array.Empty<byte>();
            if (data == null || data.Length == 0 || maxBytes <= 0) return false;
            try
            {
                using var input = new MemoryStream(data, writable: false);
                using var inflate = new DeflateStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = inflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes) return false;
                    output.Write(buffer, 0, read);
                }
                if (total == 0) return false;
                if (!IsCompleteStream(data)) return false;
                result = output.ToArray();
                return true;
            }
            catch (InvalidDataException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
        }

        /// <summary>
        /// <see cref="Uri.EscapeDataString"/> in chunks (it has a length limit on older runtimes). Matches JavaScript
        /// <c>encodeURIComponent</c> except for <c>!'()*</c>, which both decoders accept.
        /// </summary>
        public static string EscapeDataString(string text)
        {
            const int chunk = 32_000;
            if (text.Length <= chunk) return Uri.EscapeDataString(text);
            var sb = new StringBuilder(text.Length * 2);
            var i = 0;
            while (i < text.Length)
            {
                var length = System.Math.Min(chunk, text.Length - i);
                // Never split a surrogate pair.
                if (i + length < text.Length && char.IsHighSurrogate(text[i + length - 1])) length--;
                sb.Append(Uri.EscapeDataString(text.Substring(i, length)));
                i += length;
            }
            return sb.ToString();
        }

        /// <summary>
        /// .NET's <see cref="DeflateStream"/> silently accepts a stream cut before its final block, so a truncated payload
        /// would inflate to a partial model. The block structure is walked separately to require a complete final block.
        /// </summary>
        private static bool IsCompleteStream(byte[] data) => FinalBlockSeen(data);

        /// <summary>Walks the deflate block headers (RFC 1951) to confirm a block with BFINAL=1 is fully present.</summary>
        private static bool FinalBlockSeen(byte[] data)
        {
            try
            {
                var reader = new BitReader(data);
                while (true)
                {
                    var final = reader.ReadBits(1);
                    var type = reader.ReadBits(2);
                    if (type == 0)
                    {
                        reader.AlignToByte();
                        var len = reader.ReadBits(16);
                        var nlen = reader.ReadBits(16);
                        if ((len ^ 0xFFFF) != nlen) return false;
                        reader.SkipBytes(len);
                    }
                    else if (type == 1)
                    {
                        SkipHuffmanBlock(reader, FixedLiteralLengths(), FixedDistanceLengths());
                    }
                    else if (type == 2)
                    {
                        var hlit = reader.ReadBits(5) + 257;
                        var hdist = reader.ReadBits(5) + 1;
                        var hclen = reader.ReadBits(4) + 4;
                        var order = new[] { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };
                        var codeLengths = new int[19];
                        for (var i = 0; i < hclen; i++) codeLengths[order[i]] = reader.ReadBits(3);
                        var codeLengthTree = new Huffman(codeLengths);
                        var lengths = new int[hlit + hdist];
                        var n = 0;
                        while (n < lengths.Length)
                        {
                            var symbol = codeLengthTree.Decode(reader);
                            if (symbol < 16) lengths[n++] = symbol;
                            else if (symbol == 16)
                            {
                                if (n == 0) return false;
                                var repeat = 3 + reader.ReadBits(2);
                                var previous = lengths[n - 1];
                                for (var r = 0; r < repeat && n < lengths.Length; r++) lengths[n++] = previous;
                            }
                            else
                            {
                                var repeat = symbol == 17 ? 3 + reader.ReadBits(3) : 11 + reader.ReadBits(7);
                                for (var r = 0; r < repeat && n < lengths.Length; r++) lengths[n++] = 0;
                            }
                        }
                        var lit = new int[hlit];
                        var dist = new int[hdist];
                        Array.Copy(lengths, 0, lit, 0, hlit);
                        Array.Copy(lengths, hlit, dist, 0, hdist);
                        SkipHuffmanBlock(reader, lit, dist);
                    }
                    else
                    {
                        return false;
                    }
                    if (final == 1) return true;
                }
            }
            catch (EndOfStreamException)
            {
                return false;
            }
            catch (InvalidDataException)
            {
                return false;
            }
        }

        private static readonly int[] LengthExtraBits = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        private static readonly int[] DistanceExtraBits = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };

        private static void SkipHuffmanBlock(BitReader reader, int[] literalLengths, int[] distanceLengths)
        {
            var literals = new Huffman(literalLengths);
            Huffman? distances = null;
            while (true)
            {
                var symbol = literals.Decode(reader);
                if (symbol == 256) return;
                if (symbol < 256) continue;
                var index = symbol - 257;
                if (index >= LengthExtraBits.Length) throw new InvalidDataException();
                reader.ReadBits(LengthExtraBits[index]);
                distances ??= new Huffman(distanceLengths);
                var d = distances.Decode(reader);
                if (d >= DistanceExtraBits.Length) throw new InvalidDataException();
                reader.ReadBits(DistanceExtraBits[d]);
            }
        }

        private static int[] FixedLiteralLengths()
        {
            var lengths = new int[288];
            for (var i = 0; i < 144; i++) lengths[i] = 8;
            for (var i = 144; i < 256; i++) lengths[i] = 9;
            for (var i = 256; i < 280; i++) lengths[i] = 7;
            for (var i = 280; i < 288; i++) lengths[i] = 8;
            return lengths;
        }

        private static int[] FixedDistanceLengths()
        {
            var lengths = new int[30];
            for (var i = 0; i < 30; i++) lengths[i] = 5;
            return lengths;
        }

        private static string StripWhitespace(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private sealed class BitReader
        {
            private readonly byte[] _data;
            private int _byte;
            private int _bit;

            public BitReader(byte[] data) => _data = data;

            public int ReadBits(int count)
            {
                var value = 0;
                for (var i = 0; i < count; i++)
                {
                    if (_byte >= _data.Length) throw new EndOfStreamException();
                    var bit = (_data[_byte] >> _bit) & 1;
                    value |= bit << i;
                    if (++_bit == 8)
                    {
                        _bit = 0;
                        _byte++;
                    }
                }
                return value;
            }

            public int ReadBit() => ReadBits(1);

            public void AlignToByte()
            {
                if (_bit != 0)
                {
                    _bit = 0;
                    _byte++;
                }
            }

            public void SkipBytes(int count)
            {
                if (_byte + count > _data.Length) throw new EndOfStreamException();
                _byte += count;
            }
        }

        /// <summary>Canonical Huffman decoder (RFC 1951 §3.2.2), bit-by-bit; only used to validate block structure.</summary>
        private sealed class Huffman
        {
            private readonly int[] _counts = new int[16];
            private readonly int[] _symbols;

            public Huffman(int[] lengths)
            {
                foreach (var length in lengths) _counts[length]++;
                _counts[0] = 0;
                var offsets = new int[16];
                for (var i = 1; i < 16; i++) offsets[i] = offsets[i - 1] + _counts[i - 1];
                _symbols = new int[lengths.Length];
                for (var symbol = 0; symbol < lengths.Length; symbol++)
                {
                    if (lengths[symbol] != 0) _symbols[offsets[lengths[symbol]]++] = symbol;
                }
            }

            public int Decode(BitReader reader)
            {
                int code = 0, first = 0, index = 0;
                for (var length = 1; length < 16; length++)
                {
                    code |= reader.ReadBit();
                    var count = _counts[length];
                    if (code - count < first) return _symbols[index + (code - first)];
                    index += count;
                    first += count;
                    first <<= 1;
                    code <<= 1;
                }
                throw new InvalidDataException();
            }
        }
    }
}
