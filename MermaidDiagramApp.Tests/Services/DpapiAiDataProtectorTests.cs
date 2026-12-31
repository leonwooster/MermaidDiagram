using System.Security.Cryptography;
using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Real DPAPI round-trips. Windows only: on other hosts each test returns early.</summary>
public class DpapiAiDataProtectorTests
{
    private static readonly byte[] Entropy = ProtectedFileAiSecretStore.GetEntropy();

    [Fact]
    public void RoundTrip_ReturnsOriginalBytes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new DpapiAiDataProtector();
        var plaintext = Encoding.UTF8.GetBytes("{\"v\":1,\"keys\":{\"OpenAI\":\"sk-test-0123456789\"}}");
        var blob = protector.Protect(plaintext, Entropy);
        Assert.NotEqual(plaintext, blob);
        Assert.Equal(plaintext, protector.Unprotect(blob, Entropy));
    }

    [Fact]
    public void WrongEntropy_ThrowsCryptographicException()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new DpapiAiDataProtector();
        var blob = protector.Protect(Encoding.UTF8.GetBytes("secret-bytes"), Entropy);
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(blob, Encoding.UTF8.GetBytes("another-app")));
    }

    [Fact]
    public void TamperedBlob_ThrowsCryptographicException()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new DpapiAiDataProtector();
        var blob = protector.Protect(Encoding.UTF8.GetBytes("secret-bytes"), Entropy);
        blob[blob.Length / 2] ^= 0xFF;
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(blob, Entropy));
    }

    [Fact]
    public void EmptyPlaintext_RoundTrips()
    {
        if (!OperatingSystem.IsWindows()) return;
        var protector = new DpapiAiDataProtector();
        Assert.Empty(protector.Unprotect(protector.Protect(Array.Empty<byte>(), Entropy), Entropy));
    }

    [Fact]
    public void FileStore_OverDpapi_PersistsAcrossInstances()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());
        try
        {
            var path = Path.Combine(dir, "ai-secrets.dat");
            new ProtectedFileAiSecretStore(path, new DpapiAiDataProtector()).TrySetSecret(MermaidDiagramApp.Models.AiProviderKind.OpenAI, "sk-test-0123456789abcdef", out _);
            Assert.Equal("sk-test-0123456789abcdef", new ProtectedFileAiSecretStore(path, new DpapiAiDataProtector()).GetSecret(MermaidDiagramApp.Models.AiProviderKind.OpenAI));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
