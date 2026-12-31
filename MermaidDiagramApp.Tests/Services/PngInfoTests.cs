using MermaidDiagramApp.Services;
using SkiaSharp;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.6 PNG IHDR size reader used for PowerPoint image fitting.</summary>
public sealed class PngInfoTests
{
    [Fact]
    public void ReadsHeaderSize()
    {
        Assert.True(PngInfo.TryReadSize(PptxDeckBuilderServiceTests.FakePng(1920, 1080), out var w, out var h));
        Assert.Equal(1920, w);
        Assert.Equal(1080, h);
    }

    [Fact]
    public void ReadsARealEncodedPng()
    {
        using var bitmap = new SKBitmap(37, 21);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        Assert.True(PngInfo.TryReadSize(data.ToArray(), out var w, out var h));
        Assert.Equal((37, 21), (w, h));
    }

    [Fact]
    public void LargeDimensions_UseAllFourBytes()
    {
        Assert.True(PngInfo.TryReadSize(PptxDeckBuilderServiceTests.FakePng(0x01020304, 70000), out var w, out var h));
        Assert.Equal(0x01020304, w);
        Assert.Equal(70000, h);
    }

    [Fact]
    public void NullEmptyOrTruncated_ReturnsFalse()
    {
        Assert.False(PngInfo.TryReadSize(null, out var w, out var h));
        Assert.Equal((0, 0), (w, h));
        Assert.False(PngInfo.TryReadSize(Array.Empty<byte>(), out _, out _));
        Assert.False(PngInfo.TryReadSize(PptxDeckBuilderServiceTests.FakePng(10, 10).Take(23).ToArray(), out _, out _));
    }

    [Fact]
    public void WrongSignature_ReturnsFalse()
    {
        var bytes = PptxDeckBuilderServiceTests.FakePng(10, 10);
        bytes[1] = (byte)'X';
        Assert.False(PngInfo.TryReadSize(bytes, out _, out _));
        Assert.False(PngInfo.TryReadSize(System.Text.Encoding.ASCII.GetBytes("GIF89a......................."), out _, out _));
    }

    [Fact]
    public void FirstChunkNotIhdr_ReturnsFalse()
    {
        var bytes = PptxDeckBuilderServiceTests.FakePng(10, 10);
        bytes[12] = (byte)'X';
        Assert.False(PngInfo.TryReadSize(bytes, out _, out _));
        var badLength = PptxDeckBuilderServiceTests.FakePng(10, 10);
        badLength[11] = 12;
        Assert.False(PngInfo.TryReadSize(badLength, out _, out _));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    public void ZeroSize_ReturnsFalse(int width, int height)
    {
        Assert.False(PngInfo.TryReadSize(PptxDeckBuilderServiceTests.FakePng(width, height), out var w, out var h));
        Assert.Equal((0, 0), (w, h));
    }

    [Fact]
    public void SizeAboveInt32_ReturnsFalse()
    {
        var bytes = PptxDeckBuilderServiceTests.FakePng(10, 10);
        bytes[16] = 0x80;
        Assert.False(PngInfo.TryReadSize(bytes, out _, out _));
    }
}
