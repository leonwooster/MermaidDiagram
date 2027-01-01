using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Downloads a marketplace package (spec §7.2). One of the three code paths allowed to touch the network; the
/// <see cref="HttpMessageHandler"/> is injected. Manual redirects (≤ 3, each re-checked against https +
/// <see cref="MarketplaceRegistryClient.AllowedHosts"/>); streams to <c>&lt;tempFolder&gt;/marketplace/&lt;guid&gt;.zip</c> with a
/// hard cap of min(size × 1.1, 50 MB); incremental SHA-256 compared with <see cref="CryptographicOperations.FixedTimeEquals"/>.
/// Any failure or cancellation deletes the partial file. Never throws. Never installs anything: the caller passes the
/// file to <c>PluginInstallService.PrepareFromZipAsync</c> and <see cref="MarketplaceInstallVerifier.TryVerify"/>.
/// </summary>
public sealed class MarketplacePackageDownloader : IDisposable
{
    public const string ChecksumMismatchError = "Download doesn't match the catalog checksum";
    public const string SubfolderName = "marketplace";
    public const long HardCapBytes = MarketplaceRegistryParser.MaxPackageSize;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;

    public MarketplacePackageDownloader(HttpMessageHandler handler, string tempFolder, string? appVersion = null)
    {
        if (handler == null) throw new ArgumentNullException(nameof(handler));
        if (string.IsNullOrWhiteSpace(tempFolder)) throw new ArgumentException("A temp folder is required.", nameof(tempFolder));
        MarketplaceHttp.TryDisableAutoRedirect(handler);
        _http = new HttpClient(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        TempFolder = tempFolder;
        UserAgent = MarketplaceHttp.BuildUserAgent(appVersion);
    }

    public string TempFolder { get; }

    /// <summary><c>&lt;tempFolder&gt;/marketplace</c>.</summary>
    public string DownloadFolder => Path.Combine(TempFolder, SubfolderName);

    public string UserAgent { get; }

    /// <summary>Whole-download timeout (default 5 min).</summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>min(size × 1.1 rounded up, 50 MB); 50 MB when the size is unknown.</summary>
    public static long MaxBytesFor(long announcedSize)
    {
        if (announcedSize <= 0) return HardCapBytes;
        var withSlack = (long)System.Math.Ceiling(announcedSize * 1.1d);
        return System.Math.Min(withSlack, HardCapBytes);
    }

    public async Task<MarketplaceDownloadResult> DownloadAsync(MarketplaceEntry entry, IProgress<double>? progress, CancellationToken ct)
    {
        if (entry == null) return MarketplaceDownloadResult.Fail("No plugin was selected.");
        if (entry.Bundled) return MarketplaceDownloadResult.Fail("This plugin ships with MermaidDiagram and isn't downloaded.");
        var url = entry.Latest.Download;
        var sha = entry.Latest.Sha256;
        if (url == null || !MarketplaceRegistryClient.IsAllowedUrl(url))
        {
            return MarketplaceDownloadResult.Fail("The download address isn't an allowed https address.");
        }
        if (!MarketplaceRegistryParser.IsValidSha256(sha))
        {
            return MarketplaceDownloadResult.Fail("The catalog entry has no valid checksum.");
        }

        var expected = Convert.FromHexString(sha!);
        var cap = MaxBytesFor(entry.Latest.Size);
        string? filePath = null;
        long written = 0;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Timeout);
        var token = timeoutCts.Token;

        try
        {
            var send = await MarketplaceHttp.SendWithRedirectsAsync(_http, new Uri(url), UserAgent, null, "application/zip, application/octet-stream", token).ConfigureAwait(false);
            if (send.Error != null) return MarketplaceDownloadResult.Fail(send.Error);

            using var response = send.Response!;
            if (!response.IsSuccessStatusCode)
            {
                return MarketplaceDownloadResult.Fail($"Download failed (HTTP {(int)response.StatusCode}).");
            }
            var declared = response.Content.Headers.ContentLength;
            if (declared is long length && length > cap)
            {
                return MarketplaceDownloadResult.Fail("The download is larger than the catalog says.");
            }

            Directory.CreateDirectory(DownloadFolder);
            filePath = Path.Combine(DownloadFolder, Guid.NewGuid().ToString("N") + ".zip");
            var total = entry.Latest.Size > 0 ? entry.Latest.Size : declared ?? 0;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var target = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                double lastReported = -1;
                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                    if (read <= 0) break;
                    if (written + read > cap)
                    {
                        written += read;
                        target.Close();
                        TryDelete(filePath);
                        return MarketplaceDownloadResult.Fail("The download is larger than the catalog says.", written);
                    }
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    written += read;
                    if (progress != null && total > 0)
                    {
                        var fraction = System.Math.Clamp((double)written / total, 0d, 1d);
                        if (fraction - lastReported >= 0.01 || fraction >= 1d)
                        {
                            lastReported = fraction;
                            progress.Report(fraction);
                        }
                    }
                }
                await target.FlushAsync(token).ConfigureAwait(false);
            }

            var actual = hash.GetHashAndReset();
            var actualHex = Convert.ToHexString(actual).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(actual, expected))
            {
                TryDelete(filePath);
                return new MarketplaceDownloadResult(false, null, ChecksumMismatchError, written) { Sha256 = actualHex, FinalUrl = send.FinalUri?.ToString() };
            }

            progress?.Report(1d);
            return new MarketplaceDownloadResult(true, filePath, null, written) { Sha256 = actualHex, FinalUrl = send.FinalUri?.ToString() };
        }
        catch (OperationCanceledException)
        {
            TryDelete(filePath);
            var canceled = ct.IsCancellationRequested;
            return new MarketplaceDownloadResult(false, null, canceled ? "Download canceled." : "The download took too long.", written) { WasCanceled = canceled };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            TryDelete(filePath);
            return MarketplaceDownloadResult.Fail("Download failed. Check your internet connection and try again.", written);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDelete(filePath);
            return MarketplaceDownloadResult.Fail("Download failed.", written);
        }
    }

    /// <summary>Deletes a downloaded package (call after <c>CommitAsync</c> or when the review is cancelled). Never throws.</summary>
    public static bool TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose() => _http.Dispose();
}
