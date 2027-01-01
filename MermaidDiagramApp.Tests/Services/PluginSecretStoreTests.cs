using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginSecretStoreTests : IDisposable
{
    private const string Id = "acme.plantuml";
    private const string Token = "plantuml-token-0123456789";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v190-secrets-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public PluginSecretStoreTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, ProtectedFilePluginSecretStore.DefaultFileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private ProtectedFilePluginSecretStore NewStore(FakeAiDataProtector? protector = null) => new(_path, protector ?? new FakeAiDataProtector());

    public static IEnumerable<object[]> Stores() => new[] { new object[] { "memory" }, new object[] { "file" } };

    private IPluginSecretStore Create(string kind) => kind == "memory" ? new InMemoryPluginSecretStore() : NewStore();

    [Theory]
    [MemberData(nameof(Stores))]
    public void SetGetRemove_RoundTrip(string kind)
    {
        var store = Create(kind);
        Assert.True(store.TrySetSecret(Id, "api-token", Token, out var error), error);
        Assert.True(store.HasSecret(Id, "api-token"));
        Assert.Equal(Token, store.GetSecret(Id, "api-token"));
        Assert.True(store.RemoveSecret(Id, "api-token"));
        Assert.False(store.HasSecret(Id, "api-token"));
        Assert.False(store.RemoveSecret(Id, "api-token"));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void Keys_AreScopedPerPlugin(string kind)
    {
        var store = Create(kind);
        store.TrySetSecret(Id, "api-token", Token, out _);
        Assert.Null(store.GetSecret("acme.other", "api-token"));
        Assert.Null(store.GetSecret(Id, "other-name"));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void RemoveAllForPlugin_RemovesOnlyThatPlugin(string kind)
    {
        var store = Create(kind);
        store.TrySetSecret(Id, "a", Token, out _);
        store.TrySetSecret(Id, "b", Token + "b", out _);
        store.TrySetSecret("acme.plantuml2", "a", Token, out _);
        Assert.Equal(2, store.RemoveAllForPlugin(Id));
        Assert.Empty(store.GetSecretNames(Id));
        Assert.True(store.HasSecret("acme.plantuml2", "a"));
        Assert.Equal(0, store.RemoveAllForPlugin(Id));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void NamesAndRedactionValues(string kind)
    {
        var store = Create(kind);
        store.TrySetSecret(Id, "zeta", Token, out _);
        store.TrySetSecret(Id, "alpha", Token + "2", out _);
        Assert.Equal(new[] { "alpha", "zeta" }, store.GetSecretNames(Id));
        Assert.Equal(new[] { Token, Token + "2" }.OrderBy(v => v), store.GetSecretValuesForRedaction(Id).OrderBy(v => v));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void InvalidKeys_AreRejected(string kind)
    {
        var store = Create(kind);
        Assert.False(store.TrySetSecret("NotAnId", "api-token", Token, out var error));
        Assert.Equal(PluginSecretKeys.InvalidKeyMessage, error);
        Assert.False(store.TrySetSecret(Id, "Bad Name", Token, out _));
        Assert.False(store.TrySetSecret(Id, "a/b", Token, out _));
        Assert.False(store.TrySetSecret("../x", "api-token", Token, out _));
        Assert.Null(store.GetSecret(Id, "../x"));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void InvalidValues_AreRejected_WithoutEchoingThem(string kind)
    {
        var store = Create(kind);
        Assert.False(store.TrySetSecret(Id, "api-token", "short", out var error));
        Assert.DoesNotContain("short", error);
        Assert.False(store.TrySetSecret(Id, "api-token", "has a space inside it", out _));
        Assert.True(store.TrySetSecret(Id, "api-token", "  " + Token + "  ", out _));
        Assert.Equal(Token, store.GetSecret(Id, "api-token"));
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void ChangedEvent_Fires(string kind)
    {
        var store = Create(kind);
        var count = 0;
        store.Changed += (_, _) => count++;
        store.TrySetSecret(Id, "a", Token, out _);
        store.RemoveSecret(Id, "a");
        store.RemoveSecret(Id, "a");
        Assert.Equal(2, count);
    }

    [Fact]
    public void File_PersistsAcrossInstances_WithMagicAndNoPlaintext()
    {
        NewStore().TrySetSecret(Id, "api-token", Token, out _);
        var bytes = File.ReadAllBytes(_path);
        Assert.True(bytes.AsSpan().StartsWith(Encoding.ASCII.GetBytes("MDPLGSEC1")));
        Assert.DoesNotContain(Token, Encoding.UTF8.GetString(bytes));
        Assert.Equal(Token, NewStore().GetSecret(Id, "api-token"));
        Assert.False(File.Exists(_path + ".tmp"));
    }

    [Fact]
    public void File_UsesPluginEntropy()
    {
        var protector = new FakeAiDataProtector();
        NewStore(protector).TrySetSecret(Id, "api-token", Token, out _);
        var blob = File.ReadAllBytes(_path).Skip(9).ToArray();
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => protector.Unprotect(blob, Encoding.UTF8.GetBytes("MermaidDiagramApp.PublishSecrets.v1")));
        Assert.NotNull(protector.Unprotect(blob, ProtectedFilePluginSecretStore.GetEntropy()));
    }

    [Fact]
    public void File_Unreadable_IsSetAside()
    {
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("garbage-not-a-secret-file"));
        var store = NewStore();
        Assert.Equal(ProtectedFilePluginSecretStore.UnreadableWarning, store.LastLoadWarning);
        Assert.True(File.Exists(_path + ProtectedFilePluginSecretStore.UnreadableSuffix));
        Assert.Empty(store.GetSecretNames(Id));
    }

    [Fact]
    public void File_WrongAccount_IsSetAside()
    {
        NewStore().TrySetSecret(Id, "api-token", Token, out _);
        var store = NewStore(new FakeAiDataProtector { FailUnprotect = true });
        Assert.NotNull(store.LastLoadWarning);
        Assert.Null(store.GetSecret(Id, "api-token"));
    }

    [Fact]
    public void File_ProtectFailure_ReturnsError_AndKeepsOldValue()
    {
        var protector = new FakeAiDataProtector();
        var store = NewStore(protector);
        store.TrySetSecret(Id, "api-token", Token, out _);
        protector.FailProtect = true;
        Assert.False(store.TrySetSecret(Id, "api-token", Token + "x", out var error));
        Assert.Equal(ProtectedFilePluginSecretStore.SaveFailedMessage, error);
        Assert.Equal(Token, store.GetSecret(Id, "api-token"));
    }

    [Fact]
    public void File_InvalidKeysInsideBlob_AreIgnored()
    {
        var protector = new FakeAiDataProtector();
        var json = "{\"v\":1,\"secrets\":{\"acme.plantuml/api-token\":\"" + Token + "\",\"../x/y\":\"" + Token + "\",\"noslash\":\"" + Token + "\"}}";
        var blob = protector.Protect(Encoding.UTF8.GetBytes(json), ProtectedFilePluginSecretStore.GetEntropy());
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("MDPLGSEC1").Concat(blob).ToArray());
        var store = NewStore(protector);
        Assert.Equal(Token, store.GetSecret(Id, "api-token"));
        Assert.Single(store.GetSecretNames(Id));
        Assert.Null(store.LastLoadWarning);
    }

    [Fact]
    public void Factory_FallsBackToMemory_WhenProtectorFails()
    {
        var store = PluginSecretStoreFactory.CreateWithFallback(_path, new FakeAiDataProtector { FailProtect = true });
        Assert.IsType<InMemoryPluginSecretStore>(store);
        Assert.False(store.IsPersistent);
    }

    [Fact]
    public void Factory_UsesFileStore_WhenProtectorWorks()
    {
        var store = PluginSecretStoreFactory.CreateWithFallback(_path, new FakeAiDataProtector());
        Assert.IsType<ProtectedFilePluginSecretStore>(store);
        Assert.True(store.IsPersistent);
    }

    [Fact]
    public void Factory_CreateDefault_OffWindows_IsInMemory()
    {
        var store = PluginSecretStoreFactory.CreateDefault(_path);
        if (!OperatingSystem.IsWindows()) Assert.IsType<InMemoryPluginSecretStore>(store);
        Assert.Equal(ProtectedFilePluginSecretStore.DefaultFileName, PluginSecretStoreFactory.FileName);
    }

    [Fact]
    public void Dpapi_RoundTrip_OnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = PluginSecretStoreFactory.CreateWithFallback(_path, new DpapiAiDataProtector());
        Assert.True(store.TrySetSecret(Id, "api-token", Token, out _));
        var reopened = new ProtectedFilePluginSecretStore(_path, new DpapiAiDataProtector());
        Assert.Equal(Token, reopened.GetSecret(Id, "api-token"));
    }

    [Theory]
    [InlineData("acme.plantuml/api-token", true)]
    [InlineData("acme.plantuml/a/b", false)]
    [InlineData("/api-token", false)]
    [InlineData("acme.plantuml/", false)]
    [InlineData("ACME.x/api", false)]
    public void Keys_TrySplit(string key, bool expected) =>
        Assert.Equal(expected, PluginSecretKeys.TrySplit(key, out _, out _));

    [Fact]
    public void SourceFile_IsOnlyNamerOfSecretsFile()
    {
        var services = Path.GetDirectoryName(PluginZipInstallerTests.FindRepoFile("MermaidDiagramApp/Services/ProtectedFilePluginSecretStore.cs"))!;
        var naming = Directory.GetFiles(services, "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("plugin-secrets.dat"))
            .Select(Path.GetFileName).ToList();
        Assert.Equal(new[] { "ProtectedFilePluginSecretStore.cs" }, naming);
        var source = File.ReadAllText(Path.Combine(services, "ProtectedFilePluginSecretStore.cs"));
        Assert.Contains("MDPLGSEC1", source);
        Assert.Contains("IAiDataProtector", source);
    }
}
