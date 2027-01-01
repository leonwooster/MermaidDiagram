using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioCompressionTests
{
    private sealed record KatEntry(string xml, string compressed);

    private static KatEntry[] Kat() =>
        JsonSerializer.Deserialize<KatEntry[]>(DrawioTestData.Read("compressed-kat.json"))!;

    public static TheoryData<int> KatIndexes()
    {
        var data = new TheoryData<int>();
        for (var i = 0; i < 4; i++) data.Add(i);
        return data;
    }

    [Theory]
    [MemberData(nameof(KatIndexes))]
    public void Kat_NodeCompressedPayload_DecompressesToOriginal(int index)
    {
        var entry = Kat()[index];
        Assert.True(DrawioCompression.TryDecompress(entry.compressed, out var xml, out var error), error);
        Assert.Equal(entry.xml, xml);
    }

    [Theory]
    [MemberData(nameof(KatIndexes))]
    public void Kat_OurCompression_RoundTripsThroughOurDecoder(int index)
    {
        var entry = Kat()[index];
        Assert.Equal(entry.xml, DrawioCompression.Decompress(DrawioCompression.Compress(entry.xml)));
    }

    [Theory]
    [MemberData(nameof(KatIndexes))]
    public void Kat_OurPayload_InflatesToAPercentEncodedStringThatJsDecodeUriComponentAccepts(int index)
    {
        var entry = Kat()[index];
        var raw = Convert.FromBase64String(DrawioCompression.Compress(entry.xml));
        Assert.True(DrawioCompression.TryInflateRaw(raw, DrawioCompression.MaxInflatedBytes, out var inflated));
        var text = Encoding.UTF8.GetString(inflated);
        // Only unreserved characters and %XX escapes (what decodeURIComponent expects).
        Assert.Matches("^(?:[A-Za-z0-9\\-_.~!'()*]|%[0-9A-F]{2})*$", text);
    }

    [Fact]
    public void Kat_FixtureHasTheExpectedEntries()
    {
        var kat = Kat();
        Assert.Equal(4, kat.Length);
        Assert.All(kat, k => Assert.False(string.IsNullOrWhiteSpace(k.compressed)));
    }

    [Fact]
    public void Escaping_DiffersFromEncodeUriComponentOnlyForReservedMarks_AndBothDecode()
    {
        // encodeURIComponent leaves !'()* alone; Uri.EscapeDataString escapes them. Both forms must decode.
        const string xml = "<a b=\"!'()*\"/>";
        var js = "%3Ca%20b%3D%22!'()*%22%2F%3E";
        var jsPayload = Convert.ToBase64String(DrawioCompression.DeflateRaw(Encoding.UTF8.GetBytes(js)));
        Assert.Equal(xml, DrawioCompression.Decompress(jsPayload));
        Assert.Equal(xml, DrawioCompression.Decompress(DrawioCompression.Compress(xml)));
    }

    [Fact]
    public void EscapeDataString_EscapesReservedMarks()
    {
        Assert.Equal("%21%27%28%29%2A", DrawioCompression.EscapeDataString("!'()*"));
    }

    [Fact]
    public void EscapeDataString_LongInput_IsChunkedWithoutSplittingSurrogates()
    {
        var text = string.Concat(Enumerable.Repeat("a🚀", 40_000));
        var escaped = DrawioCompression.EscapeDataString(text);
        Assert.Equal(text, Uri.UnescapeDataString(escaped));
    }

    [Fact]
    public void RoundTrip_Unicode_AndEmoji()
    {
        const string xml = "<mxGraphModel><root><mxCell id=\"0\" value=\"日本語 ✓ 🎉 Ünïcödé\"/></root></mxGraphModel>";
        Assert.Equal(xml, DrawioCompression.Decompress(DrawioCompression.Compress(xml)));
    }

    [Fact]
    public void RoundTrip_LargeModel()
    {
        var xml = "<mxGraphModel><root>" + string.Concat(Enumerable.Range(0, 5000).Select(i => $"<mxCell id=\"c{i}\" value=\"v{i}\"/>")) + "</root></mxGraphModel>";
        Assert.Equal(xml, DrawioCompression.Decompress(DrawioCompression.Compress(xml)));
    }

    [Fact]
    public void Compress_IsDeterministic()
    {
        const string xml = "<mxGraphModel><root/></mxGraphModel>";
        Assert.Equal(DrawioCompression.Compress(xml), DrawioCompression.Compress(xml));
    }

    [Fact]
    public void Compress_ProducesRawDeflate_WithoutZlibHeader()
    {
        var bytes = Convert.FromBase64String(DrawioCompression.Compress("<mxGraphModel/>"));
        // A zlib header would start with 0x78.
        Assert.NotEqual(0x78, bytes[0]);
        using var inflate = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var reader = new StreamReader(inflate);
        Assert.Equal("%3CmxGraphModel%2F%3E", reader.ReadToEnd());
    }

    [Fact]
    public void Compress_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DrawioCompression.Compress(null!));
    }

    [Fact]
    public void Decompress_LegacyPayloadWithoutUriEncoding_IsUsedAsIs()
    {
        const string xml = "<mxGraphModel><root><mxCell id=\"0\" value=\"100%\"/></root></mxGraphModel>";
        var payload = Convert.ToBase64String(DrawioCompression.DeflateRaw(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(xml, DrawioCompression.Decompress(payload));
    }

    [Fact]
    public void Decompress_PayloadWithWhitespaceAndLineBreaks_IsAccepted()
    {
        var payload = DrawioCompression.Compress("<mxGraphModel/>");
        var wrapped = "\n  " + payload.Insert(payload.Length / 2, "\r\n   ") + "\n";
        Assert.Equal("<mxGraphModel/>", DrawioCompression.Decompress(wrapped));
    }

    [Theory]
    [InlineData("not base64 !!!")]
    [InlineData("@@@@")]
    [InlineData("abc")]
    public void BadBase64_ReturnsDamagedError(string payload)
    {
        Assert.False(DrawioCompression.TryDecompress(payload, out var xml, out var error));
        Assert.Equal(DrawioCompression.DamagedMessage, error);
        Assert.Equal(string.Empty, xml);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyPayload_ReturnsError(string? payload)
    {
        Assert.False(DrawioCompression.TryDecompress(payload, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void ValidBase64ButNotDeflate_ReturnsError()
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("this is not deflate data at all, just text"));
        Assert.False(DrawioCompression.TryDecompress(payload, out _, out var error));
        Assert.Equal(DrawioCompression.DamagedMessage, error);
    }

    [Fact]
    public void TruncatedDeflate_ReturnsError()
    {
        var xml = string.Concat(Enumerable.Range(0, 400).Select(i => $"<mxCell id=\"{i}\" value=\"{Guid.NewGuid()}\"/>"));
        var bytes = Convert.FromBase64String(DrawioCompression.Compress(xml));
        var truncated = bytes.Take(bytes.Length / 2).ToArray();
        Assert.False(DrawioCompression.TryDecompress(Convert.ToBase64String(truncated), out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void TruncatedDeflate_LastByteMissing_ReturnsError()
    {
        var bytes = Convert.FromBase64String(DrawioCompression.Compress("<mxGraphModel><root><mxCell id=\"0\"/></root></mxGraphModel>"));
        Assert.False(DrawioCompression.TryInflateRaw(bytes.Take(bytes.Length - 1).ToArray(), 1_000_000, out _));
    }

    [Fact]
    public void Bomb_FixtureStopsAtCap()
    {
        var text = DrawioTestData.Read("hostile-inflate-bomb.drawio");
        var start = text.IndexOf("name=\"Bomb\">", StringComparison.Ordinal) + "name=\"Bomb\">".Length;
        var payload = text.Substring(start, text.IndexOf("</diagram>", StringComparison.Ordinal) - start);
        Assert.False(DrawioCompression.TryDecompress(payload, out _, out var error));
        Assert.Equal(DrawioCompression.DamagedMessage, error);
    }

    [Fact]
    public void Bomb_InflateRawRespectsExplicitCap()
    {
        var data = DrawioCompression.DeflateRaw(new byte[10_000]);
        Assert.False(DrawioCompression.TryInflateRaw(data, 9_999, out _));
        Assert.True(DrawioCompression.TryInflateRaw(data, 10_000, out var result));
        Assert.Equal(10_000, result.Length);
    }

    [Fact]
    public void Bomb_OversizedBase64_IsRejectedBeforeDecoding()
    {
        var payload = new string('A', DrawioCompression.MaxBase64Chars + 4);
        Assert.False(DrawioCompression.TryDecompress(payload, out _, out var error));
        Assert.Equal(DrawioCompression.DamagedMessage, error);
    }

    [Fact]
    public void InflateRaw_EmptyOrInvalidInput_ReturnsFalse()
    {
        Assert.False(DrawioCompression.TryInflateRaw(Array.Empty<byte>(), 100, out _));
        Assert.False(DrawioCompression.TryInflateRaw(new byte[] { 0xFF, 0xFF, 0xFF }, 100, out _));
        Assert.False(DrawioCompression.TryInflateRaw(DrawioCompression.DeflateRaw(new byte[] { 1 }), 0, out _));
    }

    [Fact]
    public void InflateRaw_StoredBlocks_AreAccepted()
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.NoCompression, leaveOpen: true))
        {
            deflate.Write(Encoding.ASCII.GetBytes("stored block payload"));
        }
        Assert.True(DrawioCompression.TryInflateRaw(output.ToArray(), 1000, out var result));
        Assert.Equal("stored block payload", Encoding.ASCII.GetString(result));
    }

    [Fact]
    public void Decompress_InvalidUtf8_ReturnsError()
    {
        var payload = Convert.ToBase64String(DrawioCompression.DeflateRaw(new byte[] { 0xC3, 0x28, 0xA0, 0xA1 }));
        Assert.False(DrawioCompression.TryDecompress(payload, out _, out _));
    }

    [Fact]
    public void Decompress_MalformedPercentEscape_DoesNotThrow()
    {
        var payload = Convert.ToBase64String(DrawioCompression.DeflateRaw(Encoding.UTF8.GetBytes("%E0%A4%A")));
        var ok = DrawioCompression.TryDecompress(payload, out var xml, out var error);
        Assert.True(ok ? xml.Length > 0 : error != null);
    }

    [Fact]
    public void CompressedFixtures_DecodeToGraphModels()
    {
        var text = DrawioTestData.Read("compressed-single.drawio");
        var start = text.IndexOf("name=\"Page-1\">", StringComparison.Ordinal) + "name=\"Page-1\">".Length;
        var payload = text.Substring(start, text.IndexOf("</diagram>", StringComparison.Ordinal) - start);
        var xml = DrawioCompression.Decompress(payload);
        Assert.NotNull(xml);
        Assert.StartsWith("<mxGraphModel", xml);
        Assert.Contains("Start (it's *here*)!", xml);
    }
}
