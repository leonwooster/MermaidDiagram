using System.Security.Cryptography;
using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Reversible fake DPAPI: output = SHA-256(entropy) ‖ (plaintext XOR 0x5A). Unprotect with a
/// different entropy (or tampered data) throws <see cref="CryptographicException"/>.
/// </summary>
internal sealed class FakeAiDataProtector : IAiDataProtector
{
    public int ProtectCalls { get; private set; }
    public int UnprotectCalls { get; private set; }
    public bool FailProtect { get; set; }
    public bool FailUnprotect { get; set; }
    public byte[]? LastProtectInput { get; private set; }

    public byte[] Protect(byte[] plaintext, byte[] entropy)
    {
        ProtectCalls++;
        if (FailProtect) throw new CryptographicException("protect failed");
        LastProtectInput = plaintext;
        var hash = SHA256.HashData(entropy);
        return hash.Concat(plaintext.Select(b => (byte)(b ^ 0x5A))).ToArray();
    }

    public byte[] Unprotect(byte[] protectedData, byte[] entropy)
    {
        UnprotectCalls++;
        if (FailUnprotect) throw new CryptographicException("unprotect failed");
        var hash = SHA256.HashData(entropy);
        if (protectedData.Length < hash.Length || !protectedData.AsSpan(0, hash.Length).SequenceEqual(hash))
            throw new CryptographicException("wrong entropy");
        return protectedData.Skip(hash.Length).Select(b => (byte)(b ^ 0x5A)).ToArray();
    }
}

public sealed class ProtectedFileAiSecretStoreTests : IDisposable
{
    private const string OpenAiKey = "sk-test-0123456789abcdefABCDEF";
    private const string AnthropicKey = "sk-ant-api03-abcdefghijklmnop";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());
    private readonly string _path;

    public ProtectedFileAiSecretStoreTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "ai-secrets.dat");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private ProtectedFileAiSecretStore NewStore(FakeAiDataProtector? protector = null) => new(_path, protector ?? new FakeAiDataProtector());

    private byte[] Decrypt()
    {
        var bytes = File.ReadAllBytes(_path);
        return new FakeAiDataProtector().Unprotect(bytes.Skip(8).ToArray(), ProtectedFileAiSecretStore.GetEntropy());
    }

    private void WriteFile(string json)
    {
        var blob = new FakeAiDataProtector().Protect(Encoding.UTF8.GetBytes(json), ProtectedFileAiSecretStore.GetEntropy());
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("MDAISEC1").Concat(blob).ToArray());
    }

    [Fact]
    public void Missing_File_IsEmpty_Persistent_NoWarning()
    {
        var store = NewStore();
        Assert.True(store.IsPersistent);
        Assert.False(store.HasSecret(AiProviderKind.OpenAI));
        Assert.Null(store.GetSecret(AiProviderKind.OpenAI));
        Assert.Null(store.LastLoadWarning);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void SetSecret_RoundTrips_InSameInstance()
    {
        var store = NewStore();
        Assert.True(store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out var error));
        Assert.Null(error);
        Assert.True(store.HasSecret(AiProviderKind.OpenAI));
        Assert.Equal(OpenAiKey, store.GetSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void SetSecret_PersistsAcrossInstances()
    {
        NewStore().TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        NewStore().TrySetSecret(AiProviderKind.Anthropic, AnthropicKey, out _);

        var reloaded = NewStore();
        Assert.Equal(OpenAiKey, reloaded.GetSecret(AiProviderKind.OpenAI));
        Assert.Equal(AnthropicKey, reloaded.GetSecret(AiProviderKind.Anthropic));
        Assert.False(reloaded.HasSecret(AiProviderKind.Gemini));
    }

    [Fact]
    public void File_StartsWithMagic_AndDoesNotContainPlaintextKey()
    {
        NewStore().TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        var bytes = File.ReadAllBytes(_path);
        Assert.Equal("MDAISEC1", Encoding.ASCII.GetString(bytes, 0, 8));
        var text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain(OpenAiKey, text);
        Assert.DoesNotContain("keys", text);
    }

    [Fact]
    public void Plaintext_IsVersionedJson_WithKindNames()
    {
        var store = NewStore();
        store.TrySetSecret(AiProviderKind.Anthropic, AnthropicKey, out _);
        store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        var json = Encoding.UTF8.GetString(Decrypt());
        Assert.Equal("{\"v\":1,\"keys\":{\"OpenAI\":\"" + OpenAiKey + "\",\"Anthropic\":\"" + AnthropicKey + "\"}}", json);
    }

    [Fact]
    public void Protect_UsesConstantAppEntropy()
    {
        Assert.Equal("MermaidDiagramApp.AiSecrets.v1", ProtectedFileAiSecretStore.EntropyText);
        Assert.Equal(Encoding.UTF8.GetBytes("MermaidDiagramApp.AiSecrets.v1"), ProtectedFileAiSecretStore.GetEntropy());
        NewStore().TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        // the fake protector embeds SHA-256(entropy): decrypting with the app entropy succeeds
        Assert.NotEmpty(Decrypt());
    }

    [Fact]
    public void Protect_InputBuffer_IsZeroedAfterUse()
    {
        var protector = new FakeAiDataProtector();
        NewStore(protector).TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        Assert.NotNull(protector.LastProtectInput);
        Assert.All(protector.LastProtectInput!, b => Assert.Equal(0, b));
    }

    [Fact]
    public void AtomicWrite_LeavesNoTmpFile()
    {
        var store = NewStore();
        store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey + "X", out _);
        store.RemoveSecret(AiProviderKind.OpenAI);
        Assert.False(File.Exists(_path + ".tmp"));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Overwrite_ReplacesExistingKey()
    {
        var store = NewStore();
        store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        store.TrySetSecret(AiProviderKind.OpenAI, "sk-test-replacement-000000", out _);
        Assert.Equal("sk-test-replacement-000000", NewStore().GetSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void SetSecret_TrimsWhitespace()
    {
        var store = NewStore();
        Assert.True(store.TrySetSecret(AiProviderKind.Gemini, "  AIzaSyTestKey1234567890\r\n", out _));
        Assert.Equal("AIzaSyTestKey1234567890", store.GetSecret(AiProviderKind.Gemini));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("short")]
    [InlineData("has space inside key")]
    [InlineData("tab\tinside-key")]
    [InlineData("ünïcödé-key-12345")]
    [InlineData("line\nbreak-key-123")]
    public void SetSecret_Invalid_IsRejected_AndNotEchoed(string secret)
    {
        var store = NewStore();
        Assert.False(store.TrySetSecret(AiProviderKind.OpenAI, secret, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        if (secret.Trim().Length >= 3) Assert.DoesNotContain(secret.Trim(), error);
        Assert.False(store.HasSecret(AiProviderKind.OpenAI));
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void SetSecret_TooLong_IsRejected_WithLengthMessage()
    {
        var key = "sk-" + new string('a', 600);
        Assert.False(NewStore().TrySetSecret(AiProviderKind.OpenAI, key, out var error));
        Assert.Equal(AiSecretValidation.LengthMessage, error);
        Assert.DoesNotContain("aaaaaa", error);
    }

    [Fact]
    public void SetSecret_UnexpectedCharacters_UsesSpecMessage()
    {
        Assert.False(NewStore().TrySetSecret(AiProviderKind.OpenAI, "sk-abc def-ghijkl", out var error));
        Assert.Equal("That doesn't look like an API key (unexpected characters).", error);
    }

    [Fact]
    public void SetSecret_UndefinedKind_IsRejected()
    {
        Assert.False(NewStore().TrySetSecret((AiProviderKind)99, OpenAiKey, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void RemoveSecret_RemovesAndPersists()
    {
        var store = NewStore();
        store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        store.TrySetSecret(AiProviderKind.Anthropic, AnthropicKey, out _);
        Assert.True(store.RemoveSecret(AiProviderKind.OpenAI));
        Assert.False(store.RemoveSecret(AiProviderKind.OpenAI));

        var reloaded = NewStore();
        Assert.False(reloaded.HasSecret(AiProviderKind.OpenAI));
        Assert.True(reloaded.HasSecret(AiProviderKind.Anthropic));
    }

    [Fact]
    public void Changed_IsRaised_OnSetAndRemove_NotOnFailures()
    {
        var store = NewStore();
        var count = 0;
        store.Changed += (_, _) => count++;
        store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        store.TrySetSecret(AiProviderKind.OpenAI, "bad key", out _);
        store.RemoveSecret(AiProviderKind.Gemini);
        store.RemoveSecret(AiProviderKind.OpenAI);
        Assert.Equal(2, count);
    }

    [Fact]
    public void ThrowingChangedHandler_DoesNotBreakStore()
    {
        var store = NewStore();
        store.Changed += (_, _) => throw new InvalidOperationException("handler");
        Assert.True(store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _));
        Assert.True(store.HasSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void WrongMagic_IsRenamedToUnreadable_AndWarns()
    {
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("NOTMAGIC-garbage-data"));
        var store = NewStore();
        Assert.False(store.HasSecret(AiProviderKind.OpenAI));
        Assert.Equal("Saved AI keys couldn't be read on this Windows account. Enter them again.", store.LastLoadWarning);
        Assert.False(File.Exists(_path));
        Assert.True(File.Exists(_path + ".unreadable"));
    }

    [Fact]
    public void CryptographicException_IsRenamedToUnreadable()
    {
        NewStore().TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        var store = NewStore(new FakeAiDataProtector { FailUnprotect = true });
        Assert.False(store.HasSecret(AiProviderKind.OpenAI));
        Assert.Equal(ProtectedFileAiSecretStore.UnreadableWarning, store.LastLoadWarning);
        Assert.True(File.Exists(_path + ".unreadable"));
    }

    [Fact]
    public void WrongEntropyBlob_IsUnreadable()
    {
        var blob = new FakeAiDataProtector().Protect(Encoding.UTF8.GetBytes("{\"v\":1,\"keys\":{}}"), Encoding.UTF8.GetBytes("other-app"));
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("MDAISEC1").Concat(blob).ToArray());
        var store = NewStore();
        Assert.NotNull(store.LastLoadWarning);
        Assert.True(File.Exists(_path + ".unreadable"));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"v\":1}")]
    [InlineData("{\"keys\":{}}")]
    public void BadJson_IsUnreadable(string json)
    {
        WriteFile(json);
        var store = NewStore();
        Assert.Equal(ProtectedFileAiSecretStore.UnreadableWarning, store.LastLoadWarning);
        Assert.True(File.Exists(_path + ".unreadable"));
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Unreadable_ReplacesPreviousUnreadableFile()
    {
        File.WriteAllText(_path + ".unreadable", "old");
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("garbage!garbage!"));
        NewStore();
        Assert.Equal("garbage!garbage!", File.ReadAllText(_path + ".unreadable"));
    }

    [Fact]
    public void AfterUnreadable_NewKeyCanBeSaved_AndWarningClears()
    {
        File.WriteAllBytes(_path, Encoding.ASCII.GetBytes("garbage!garbage!"));
        var store = NewStore();
        Assert.NotNull(store.LastLoadWarning);
        Assert.True(store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _));
        Assert.Null(store.LastLoadWarning);
        Assert.Equal(OpenAiKey, NewStore().GetSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void OversizeFile_IsRejectedAsUnreadable()
    {
        var bytes = Encoding.ASCII.GetBytes("MDAISEC1").Concat(new byte[ProtectedFileAiSecretStore.MaxFileBytes + 1]).ToArray();
        File.WriteAllBytes(_path, bytes);
        var store = NewStore();
        Assert.NotNull(store.LastLoadWarning);
        Assert.True(File.Exists(_path + ".unreadable"));
    }

    [Fact]
    public void Load_IgnoresUnknownKindsAndInvalidValues()
    {
        WriteFile("{\"v\":1,\"keys\":{\"OpenAI\":\"" + OpenAiKey + "\",\"Mistral\":\"sk-whatever-123456\",\"Gemini\":\"bad key\",\"2\":\"sk-numeric-kind-123\",\"anthropic\":\"" + AnthropicKey + "\"}}");
        var store = NewStore();
        Assert.Null(store.LastLoadWarning);
        Assert.Equal(OpenAiKey, store.GetSecret(AiProviderKind.OpenAI));
        Assert.Equal(AnthropicKey, store.GetSecret(AiProviderKind.Anthropic));
        Assert.False(store.HasSecret(AiProviderKind.Gemini));
    }

    [Fact]
    public void ProtectFailure_ReturnsError_KeepsPreviousState()
    {
        var protector = new FakeAiDataProtector();
        var store = NewStore(protector);
        store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _);
        protector.FailProtect = true;
        Assert.False(store.TrySetSecret(AiProviderKind.OpenAI, "sk-test-other-key-0000000", out var error));
        Assert.Equal(ProtectedFileAiSecretStore.SaveFailedMessage, error);
        Assert.Equal(OpenAiKey, store.GetSecret(AiProviderKind.OpenAI));
        Assert.False(File.Exists(_path + ".tmp"));
        Assert.False(store.RemoveSecret(AiProviderKind.OpenAI));
        Assert.True(store.HasSecret(AiProviderKind.OpenAI));
    }

    [Fact]
    public void UnwritableFolder_ReturnsError_NeverThrows()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");
        var store = new ProtectedFileAiSecretStore(Path.Combine(blocker, "ai-secrets.dat"), new FakeAiDataProtector());
        Assert.False(store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out var error));
        Assert.Equal(ProtectedFileAiSecretStore.SaveFailedMessage, error);
        Assert.DoesNotContain(OpenAiKey, error);
    }

    [Fact]
    public void CreatesMissingDirectory()
    {
        var nested = Path.Combine(_dir, "a", "b", "ai-secrets.dat");
        var store = new ProtectedFileAiSecretStore(nested, new FakeAiDataProtector());
        Assert.True(store.TrySetSecret(AiProviderKind.OpenAI, OpenAiKey, out _));
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Factory_FallsBackToInMemory_WhenProtectorFails()
    {
        var store = AiSecretStoreFactory.CreateWithFallback(_path, new FakeAiDataProtector { FailProtect = true });
        Assert.IsType<InMemoryAiSecretStore>(store);
        Assert.False(store.IsPersistent);
    }

    [Fact]
    public void Factory_UsesFileStore_WhenProtectorWorks()
    {
        var store = AiSecretStoreFactory.CreateWithFallback(_path, new FakeAiDataProtector());
        Assert.IsType<ProtectedFileAiSecretStore>(store);
        Assert.True(store.IsPersistent);
    }

    [Fact]
    public void Factory_CreateDefault_OnNonWindows_IsInMemory()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.IsType<InMemoryAiSecretStore>(AiSecretStoreFactory.CreateDefault());
    }

    [Fact]
    public void SourceFile_NeverUsesLocalMachineScope_AndIsOnlyWriterOfSecretsFile()
    {
        var root = FindRepoRoot();
        var services = Path.Combine(root, "MermaidDiagramApp", "Services");
        var dpapi = File.ReadAllText(Path.Combine(services, "DpapiAiDataProtector.cs"));
        Assert.DoesNotContain("LOCAL_MACHINE", dpapi);
        Assert.Contains("CRYPTPROTECT_UI_FORBIDDEN = 0x1", dpapi);
        Assert.Contains("[SupportedOSPlatform(\"windows\")]", dpapi);

        var writers = Directory.GetFiles(Path.Combine(root, "MermaidDiagramApp"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .Where(f =>
            {
                var text = File.ReadAllText(f);
                return text.Contains("ai-secrets", StringComparison.Ordinal)
                    && (text.Contains("File.Write", StringComparison.Ordinal) || text.Contains("FileStream", StringComparison.Ordinal) || text.Contains("File.Move", StringComparison.Ordinal));
            })
            .Select(Path.GetFileName)
            .ToArray();
        Assert.Equal(new[] { "ProtectedFileAiSecretStore.cs" }, writers);
    }

    private static string FindRepoRoot()
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir, "MermaidDiagramApp", "Services", "DpapiAiDataProtector.cs"))) return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Repository root not found");
    }
}
