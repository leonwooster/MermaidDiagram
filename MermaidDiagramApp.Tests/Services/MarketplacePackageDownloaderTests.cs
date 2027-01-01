using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.MarketplaceTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Package download (spec §7.2, §8.1): redirect re-checks, size cap, SHA-256, cleanup on failure/cancel. Zero network.</summary>
public sealed class MarketplacePackageDownloaderTests : IDisposable
{
    private readonly string _temp = NewTempDir("mdd-mkt-dl-");

    public void Dispose() => DeleteDir(_temp);

    private static byte[] Payload(int size, int seed = 7)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static HttpResponseMessage Bytes(byte[] bytes, bool contentLength = true)
    {
        var content = new StreamContent(new MemoryStream(bytes));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Headers.ContentLength = contentLength ? bytes.Length : null;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private MarketplacePackageDownloader Downloader(HttpMessageHandler handler) => new(handler, _temp, "2.0.0");

    private string[] LeftoverFiles() =>
        Directory.Exists(Path.Combine(_temp, "marketplace")) ? Directory.GetFiles(Path.Combine(_temp, "marketplace")) : Array.Empty<string>();

    [Fact]
    public async Task GoodHash_KeepsFile_UnderTempMarketplace()
    {
        var bytes = Payload(200_000);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: bytes.Length, sha: HashOf(bytes)), null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.FilePath);
        Assert.Equal(Path.GetFullPath(Path.Combine(_temp, "marketplace")), Path.GetFullPath(Path.GetDirectoryName(result.FilePath)!));
        Assert.Matches("^[0-9a-f]{32}\\.zip$", Path.GetFileName(result.FilePath));
        Assert.Equal(bytes, File.ReadAllBytes(result.FilePath!));
        Assert.Equal(bytes.Length, result.BytesWritten);
        Assert.Equal(HashOf(bytes), result.Sha256);
        Assert.Equal(Download, result.FinalUrl);
    }

    [Fact]
    public async Task HashMismatch_DeletesFile_WithSpecError()
    {
        var bytes = Payload(50_000);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: bytes.Length, sha: Sha), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("Download doesn't match the catalog checksum", result.Error);
        Assert.Equal(MarketplacePackageDownloader.ChecksumMismatchError, result.Error);
        Assert.Null(result.FilePath);
        Assert.Equal(HashOf(bytes), result.Sha256);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task OneFlippedByte_IsAMismatch()
    {
        var bytes = Payload(4096);
        var expected = HashOf(bytes);
        var tampered = (byte[])bytes.Clone();
        tampered[1234] ^= 0x01;
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(tampered));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: bytes.Length, sha: expected), null, CancellationToken.None);

        Assert.Equal(MarketplacePackageDownloader.ChecksumMismatchError, result.Error);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task SendsUserAgent_AndGet()
    {
        var bytes = Payload(10);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);

        await downloader.DownloadAsync(Entry(size: 10, sha: HashOf(bytes)), null, CancellationToken.None);

        Assert.Equal(HttpMethod.Get, handler.LastRequest.Method);
        Assert.Equal("MermaidDiagramApp/2.0.0", handler.LastRequest.Header("User-Agent"));
    }

    [Fact]
    public async Task AllowedRedirectChain_UpToThree_IsFollowed()
    {
        var bytes = Payload(1000);
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => Redirect("https://objects.githubusercontent.com/a"))
            .Respond(_ => Redirect("https://release-assets.githubusercontent.com/b"))
            .Respond(_ => Redirect("/c.zip"))
            .Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: bytes.Length, sha: HashOf(bytes)), null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal("https://release-assets.githubusercontent.com/c.zip", handler.Requests[3].Uri!.ToString());
        Assert.Equal("https://release-assets.githubusercontent.com/c.zip", result.FinalUrl);
    }

    [Fact]
    public async Task MoreThanThreeRedirects_AreRefused()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Redirect("https://github.com/again"));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(4, handler.Requests.Count);
        Assert.Contains("redirect", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(LeftoverFiles());
    }

    [Theory]
    [InlineData("http://objects.githubusercontent.com/x.zip")]
    [InlineData("https://evil.example.com/x.zip")]
    [InlineData("https://objects.githubusercontent.com.evil.net/x.zip")]
    [InlineData("https://a:b@github.com/x.zip")]
    [InlineData("https://github.com:8080/x.zip")]
    [InlineData("file:///tmp/x.zip")]
    public async Task Redirect_ToDisallowedTarget_IsRefused_BeforeConnecting(string location)
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Redirect(location)).Respond(_ => Bytes(Payload(10)));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Single(handler.Requests);
        Assert.Contains("Refused", result.Error);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task SecondHopDowngrade_IsRefused()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => Redirect("https://objects.githubusercontent.com/a"))
            .Respond(_ => Redirect("http://objects.githubusercontent.com/a"));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task RedirectWithoutLocation_Fails()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => new HttpResponseMessage(HttpStatusCode.MovedPermanently));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(), null, CancellationToken.None);

        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("http://github.com/x.zip")]
    [InlineData("https://example.com/x.zip")]
    [InlineData(null)]
    public async Task DisallowedEntryUrl_IsNeverRequested(string? url)
    {
        var handler = new FakeHttpMessageHandler();
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(download: url), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ABC")]
    [InlineData("3F2A9C1D4B5E6F708192A3B4C5D6E7F8091A2B3C4D5E6F708192A3B4C5D6E7F8")]
    public async Task InvalidEntryChecksum_IsNeverRequested(string? sha)
    {
        var handler = new FakeHttpMessageHandler();
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(sha: sha), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task BundledOrNullEntry_IsRefused()
    {
        var handler = new FakeHttpMessageHandler();
        using var downloader = Downloader(handler);

        Assert.False((await downloader.DownloadAsync(Entry("com.mermaiddiagram.cloud-icons", bundled: true), null, CancellationToken.None)).Success);
        Assert.False((await downloader.DownloadAsync(null!, null, CancellationToken.None)).Success);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DeclaredLengthAboveCap_IsRefused_BeforeWriting()
    {
        var bytes = Payload(2000);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: 1000, sha: HashOf(bytes)), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("larger", result.Error);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task StreamedBodyAboveCap_WithoutContentLength_IsAbortedAndDeleted()
    {
        var bytes = Payload(300_000);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes, contentLength: false));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: 100_000, sha: HashOf(bytes)), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("larger", result.Error);
        Assert.Empty(LeftoverFiles());
        Assert.True(result.BytesWritten <= 110_000 + 81_920);
    }

    [Fact]
    public async Task BodyWithinTenPercentSlack_IsAccepted()
    {
        var bytes = Payload(1100);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes, contentLength: false));
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: 1000, sha: HashOf(bytes)), null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
    }

    [Theory]
    [InlineData(1000L, 1100L)]
    [InlineData(1L, 2L)]
    [InlineData(0L, 52_428_800L)]
    [InlineData(-5L, 52_428_800L)]
    [InlineData(50_000_000L, 52_428_800L)]
    [InlineData(52_428_800L, 52_428_800L)]
    public void MaxBytesFor_IsMinOfSizeTimes1_1And50MB(long size, long expected)
    {
        Assert.Equal(expected, MarketplacePackageDownloader.MaxBytesFor(size));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ErrorStatus_Fails_WithoutFile(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler().RespondText("no", status);
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), result.Error);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task NetworkException_Fails_NeverThrows()
    {
        var handler = new FakeHttpMessageHandler { ThrowOnSend = new HttpRequestException("reset") };
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(), null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.WasCanceled);
    }

    [Fact]
    public async Task CancelBeforeStart_ReportsCanceled()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(Payload(10)));
        using var downloader = Downloader(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await downloader.DownloadAsync(Entry(), null, cts.Token);

        Assert.False(result.Success);
        Assert.True(result.WasCanceled);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task CancelMidStream_DeletesPartialFile()
    {
        var bytes = Payload(400_000);
        using var cts = new CancellationTokenSource();
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var content = new StreamContent(new CancelAfterStream(bytes, 100_000, cts));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using var downloader = Downloader(handler);

        var result = await downloader.DownloadAsync(Entry(size: bytes.Length, sha: HashOf(bytes)), null, cts.Token).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Success);
        Assert.True(result.WasCanceled);
        Assert.Null(result.FilePath);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task Timeout_IsNotReportedAsCancel_AndLeavesNoFile()
    {
        var handler = new FakeHttpMessageHandler { Delay = TimeSpan.FromSeconds(30) }.Respond(_ => Bytes(Payload(10)));
        using var downloader = new MarketplacePackageDownloader(handler, _temp) { Timeout = TimeSpan.FromMilliseconds(40) };

        var result = await downloader.DownloadAsync(Entry(), null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Success);
        Assert.False(result.WasCanceled);
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public async Task Progress_IsMonotonic_AndEndsAtOne()
    {
        var bytes = Payload(500_000);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);
        var reports = new List<double>();
        var progress = new SyncProgress(reports.Add);

        var result = await downloader.DownloadAsync(Entry(size: bytes.Length, sha: HashOf(bytes)), progress, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotEmpty(reports);
        Assert.Equal(1d, reports[^1]);
        Assert.All(reports, r => Assert.InRange(r, 0d, 1d));
        for (var i = 1; i < reports.Count; i++) Assert.True(reports[i] >= reports[i - 1]);
    }

    [Fact]
    public async Task TwoDownloads_UseDistinctFiles()
    {
        var bytes = Payload(100);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);
        var entry = Entry(size: 100, sha: HashOf(bytes));

        var a = await downloader.DownloadAsync(entry, null, CancellationToken.None);
        var b = await downloader.DownloadAsync(entry, null, CancellationToken.None);

        Assert.NotEqual(a.FilePath, b.FilePath);
        Assert.Equal(2, LeftoverFiles().Length);
    }

    [Fact]
    public async Task TryDelete_RemovesTheDownload_AndIsIdempotent()
    {
        var bytes = Payload(100);
        var handler = new FakeHttpMessageHandler().Respond(_ => Bytes(bytes));
        using var downloader = Downloader(handler);
        var result = await downloader.DownloadAsync(Entry(size: 100, sha: HashOf(bytes)), null, CancellationToken.None);

        Assert.True(MarketplacePackageDownloader.TryDelete(result.FilePath));
        Assert.False(MarketplacePackageDownloader.TryDelete(result.FilePath));
        Assert.False(MarketplacePackageDownloader.TryDelete(null));
        Assert.Empty(LeftoverFiles());
    }

    [Fact]
    public void Ctor_Validates_AndDisablesAutoRedirect()
    {
        Assert.Throws<ArgumentNullException>(() => new MarketplacePackageDownloader(null!, _temp));
        Assert.Throws<ArgumentException>(() => new MarketplacePackageDownloader(new FakeHttpMessageHandler(), " "));
        using var handler = new HttpClientHandler();
        using var downloader = new MarketplacePackageDownloader(handler, _temp);
        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(Path.Combine(_temp, "marketplace"), downloader.DownloadFolder);
    }

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _report;
        public SyncProgress(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }

    /// <summary>Serves bytes and cancels the token once <c>cancelAt</c> bytes have been read.</summary>
    private sealed class CancelAfterStream : MemoryStream
    {
        private readonly int _cancelAt;
        private readonly CancellationTokenSource _cts;

        public CancelAfterStream(byte[] bytes, int cancelAt, CancellationTokenSource cts) : base(bytes)
        {
            _cancelAt = cancelAt;
            _cts = cts;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position >= _cancelAt) _cts.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return base.ReadAsync(buffer, cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= _cancelAt) _cts.Cancel();
            return base.Read(buffer, offset, count);
        }
    }
}
