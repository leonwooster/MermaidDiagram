using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Real DPAPI round trips for the publish token file; return early off Windows.</summary>
public class DpapiPublishRoundTripTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v180-dpapi-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void FileStore_OverRealDpapi_RoundTripsAcrossInstances()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, ProtectedFilePublishSecretStore.DefaultFileName);

        var store = PublishSecretStoreFactory.CreateWithFallback(path, new DpapiAiDataProtector());
        Assert.IsType<ProtectedFilePublishSecretStore>(store);
        Assert.True(store.TrySetSecret("p-gith01", GitHubToken, out var error), error);

        var reloaded = new ProtectedFilePublishSecretStore(path, new DpapiAiDataProtector());
        Assert.Equal(GitHubToken, reloaded.GetSecret("p-gith01"));
        Assert.Null(reloaded.LastLoadWarning);
        var bytes = File.ReadAllBytes(path);
        Assert.DoesNotContain(GitHubToken, System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void RealDpapi_RejectsTheAiEntropy()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new DpapiAiDataProtector();
        var plaintext = System.Text.Encoding.UTF8.GetBytes("{\"v\":1,\"secrets\":{}}");
        var blob = protector.Protect(plaintext, ProtectedFilePublishSecretStore.GetEntropy());
        Assert.Equal(plaintext, protector.Unprotect(blob, ProtectedFilePublishSecretStore.GetEntropy()));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => protector.Unprotect(blob, ProtectedFileAiSecretStore.GetEntropy()));
    }
}
