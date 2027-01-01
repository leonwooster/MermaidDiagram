using System.Security.Cryptography;
using System.Text;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class ProtectedFilePublishSecretStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v180-pubsec-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public ProtectedFilePublishSecretStoreTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, ProtectedFilePublishSecretStore.DefaultFileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private ProtectedFilePublishSecretStore NewStore(FakeAiDataProtector? protector = null) => new(_path, protector ?? new FakeAiDataProtector());

    [Fact]
    public void Constants_MatchSpec()
    {
        Assert.Equal("MDPUBSEC1", ProtectedFilePublishSecretStore.MagicText);
        Assert.Equal("MermaidDiagramApp.PublishSecrets.v1", ProtectedFilePublishSecretStore.EntropyText);
        Assert.Equal(ProtectedFilePublishSecretStore.DefaultFileName, PublishSecretStoreFactory.FileName);
        Assert.EndsWith(".dat", ProtectedFilePublishSecretStore.DefaultFileName);
    }

    [Fact]
    public void MissingFile_StartsEmpty_NoWarning()
    {
        var store = NewStore();
        Assert.True(store.IsPersistent);
        Assert.False(store.HasSecret("p-gith01"));
        Assert.Null(store.GetSecret("p-gith01"));
        Assert.Null(store.LastLoadWarning);
    }

    [Fact]
    public void SetSecret_RoundTripsThroughFile()
    {
        Assert.True(NewStore().TrySetSecret("p-gith01", GitHubToken, out var error), error);
        var reloaded = NewStore();
        Assert.Equal(GitHubToken, reloaded.GetSecret("p-gith01"));
        Assert.True(reloaded.HasSecret("p-gith01"));
    }

    [Fact]
    public void File_StartsWithMagic_AndHasNoPlaintext()
    {
        NewStore().TrySetSecret("p-gith01", GitHubToken, out _);
        var bytes = File.ReadAllBytes(_path);
        Assert.Equal("MDPUBSEC1", Encoding.ASCII.GetString(bytes, 0, 9));
        Assert.DoesNotContain(GitHubToken, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.DoesNotContain("p-gith01", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Plaintext_IsSecretsJsonV1()
    {
        var protector = new FakeAiDataProtector();
        NewStore(protector).TrySetSecret("p-gith01", GitHubToken, out _);
        var blob = File.ReadAllBytes(_path).AsSpan(9).ToArray();
        var json = Encoding.UTF8.GetString(protector.Unprotect(blob, ProtectedFilePublishSecretStore.GetEntropy()));
        Assert.Equal("{\"v\":1,\"secrets\":{\"p-gith01\":\"" + GitHubToken + "\"}}", json);
    }

    [Fact]
    public void ProtectorPlaintextBuffer_IsZeroedAfterSave()
    {
        var protector = new FakeAiDataProtector();
        NewStore(protector).TrySetSecret("p-gith01", GitHubToken, out _);
        Assert.NotNull(protector.LastProtectInput);
        Assert.All(protector.LastProtectInput!, b => Assert.Equal(0, b));
    }

    [Fact]
    public void MultipleProfiles_AreIndependent()
    {
        var store = NewStore();
        store.TrySetSecret("p-gith01", GitHubToken, out _);
        store.TrySetSecret("p-noti01", NotionToken, out _);
        Assert.True(store.RemoveSecret("p-gith01"));
        var reloaded = NewStore();
        Assert.Null(reloaded.GetSecret("p-gith01"));
        Assert.Equal(NotionToken, reloaded.GetSecret("p-noti01"));
    }

    [Fact]
    public void Remove_Missing_ReturnsFalse_AndRaisesNothing()
    {
        var store = NewStore();
        var raised = 0;
        store.Changed += (_, _) => raised++;
        Assert.False(store.RemoveSecret("p-gith01"));
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Changed_IsRaised_OnSetAndRemove()
    {
        var store = NewStore();
        var raised = 0;
        store.Changed += (_, _) => raised++;
        store.TrySetSecret("p-gith01", GitHubToken, out _);
        store.RemoveSecret("p-gith01");
        Assert.Equal(2, raised);
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("has space inside token")]
    [InlineData("tab\tinside-token")]
    public void InvalidSecrets_AreRejected(string secret)
    {
        var store = NewStore();
        Assert.False(store.TrySetSecret("p-gith01", secret, out var error));
        Assert.NotNull(error);
        Assert.False(File.Exists(_path));
    }

    [Theory]
    [InlineData("gith01")]
    [InlineData("p-UPPER1")]
    [InlineData("p-a")]
    [InlineData("../../p-gith01")]
    public void InvalidProfileIds_AreRejected(string profileId)
    {
        var store = NewStore();
        Assert.False(store.TrySetSecret(profileId, GitHubToken, out var error));
        Assert.Equal(PublishSecretMessages.UnknownProfile, error);
        Assert.Null(store.GetSecret(profileId));
    }

    [Fact]
    public void Secret_IsTrimmed()
    {
        var store = NewStore();
        store.TrySetSecret("p-gith01", "  " + GitHubToken + "\n", out _);
        Assert.Equal(GitHubToken, NewStore().GetSecret("p-gith01"));
    }

    [Fact]
    public void WrongMagic_IsSetAside_WithWarning()
    {
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("MDAISEC1garbage-data-here"));
        var store = NewStore();
        Assert.Null(store.GetSecret("p-gith01"));
        Assert.Equal(ProtectedFilePublishSecretStore.UnreadableWarning, store.LastLoadWarning);
        Assert.True(File.Exists(_path + ".unreadable"));
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void UndecryptableBlob_IsSetAside()
    {
        NewStore().TrySetSecret("p-gith01", GitHubToken, out _);
        var store = NewStore(new FakeAiDataProtector { FailUnprotect = true });
        Assert.Null(store.GetSecret("p-gith01"));
        Assert.NotNull(store.LastLoadWarning);
        Assert.True(File.Exists(_path + ".unreadable"));
    }

    [Fact]
    public void OversizedFile_IsSetAside()
    {
        var bytes = new byte[ProtectedFilePublishSecretStore.MaxFileBytes + 1];
        Encoding.ASCII.GetBytes("MDPUBSEC1").CopyTo(bytes, 0);
        File.WriteAllBytes(_path, bytes);
        var store = NewStore();
        Assert.NotNull(store.LastLoadWarning);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void ProtectFailure_ReturnsError_AndKeepsOldValue()
    {
        var protector = new FakeAiDataProtector();
        var store = NewStore(protector);
        store.TrySetSecret("p-gith01", GitHubToken, out _);
        protector.FailProtect = true;
        Assert.False(store.TrySetSecret("p-gith01", NotionToken, out var error));
        Assert.Equal(ProtectedFilePublishSecretStore.SaveFailedMessage, error);
        Assert.Equal(GitHubToken, store.GetSecret("p-gith01"));
        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public void InvalidEntriesInFile_AreSkipped()
    {
        var protector = new FakeAiDataProtector();
        var json = "{\"v\":1,\"secrets\":{\"p-gith01\":\"" + GitHubToken + "\",\"bad id\":\"" + NotionToken + "\",\"p-noti01\":\"x\",\"p-conf01\":5}}";
        var blob = protector.Protect(Encoding.UTF8.GetBytes(json), ProtectedFilePublishSecretStore.GetEntropy());
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("MDPUBSEC1").Concat(blob).ToArray());
        var store = NewStore(protector);
        Assert.Equal(GitHubToken, store.GetSecret("p-gith01"));
        Assert.Null(store.GetSecret("p-noti01"));
        Assert.Null(store.GetSecret("p-conf01"));
        Assert.Null(store.LastLoadWarning);
    }

    [Fact]
    public void WriteIsAtomic_NoTmpLeft()
    {
        NewStore().TrySetSecret("p-gith01", GitHubToken, out _);
        Assert.False(File.Exists(_path + ".tmp"));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Factory_WithWorkingProtector_IsPersistentFileStore()
    {
        var store = PublishSecretStoreFactory.CreateWithFallback(_path, new FakeAiDataProtector());
        Assert.IsType<ProtectedFilePublishSecretStore>(store);
        Assert.True(store.IsPersistent);
    }

    [Fact]
    public void Factory_WithFailingProtector_FallsBackToMemory()
    {
        var store = PublishSecretStoreFactory.CreateWithFallback(_path, new FakeAiDataProtector { FailProtect = true });
        Assert.IsType<InMemoryPublishSecretStore>(store);
        Assert.False(store.IsPersistent);
    }

    [Fact]
    public void Factory_Default_OffWindows_IsInMemory()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.IsType<InMemoryPublishSecretStore>(PublishSecretStoreFactory.CreateDefault());
    }

    [Fact]
    public void WrongEntropy_CannotRead()
    {
        var protector = new FakeAiDataProtector();
        var blob = protector.Protect(Encoding.UTF8.GetBytes("{\"v\":1,\"secrets\":{}}"), Encoding.UTF8.GetBytes("MermaidDiagramApp.AiSecrets.v1"));
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("MDPUBSEC1").Concat(blob).ToArray());
        var store = NewStore(protector);
        Assert.NotNull(store.LastLoadWarning);
        Assert.Throws<CryptographicException>(() => protector.Unprotect(blob, ProtectedFilePublishSecretStore.GetEntropy()));
    }
}
