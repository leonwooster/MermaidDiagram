using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>plugins-state.json (spec §3.5, §7, T10, T24).</summary>
public class PluginStateStoreTests : IDisposable
{
    private const string Hash1 = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string Hash2 = "2222222222222222222222222222222222222222222222222222222222222222";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v190-pstate-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private DateTimeOffset _now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public PluginStateStoreTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, PluginStateStore.DefaultFileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private PluginStateStore NewStore() => new(_path, () => _now);

    private static readonly string[] Perms = { "document.read", "storage" };

    [Fact]
    public void FileName_IsPluginsStateJson() => Assert.Equal("plugins-state.json", PluginStateStore.DefaultFileName);

    [Fact]
    public void MissingFile_IsEmpty_AndNothingIsWritten()
    {
        var store = NewStore();
        Assert.Empty(store.Records);
        Assert.False(store.IsReadOnly);
        Assert.Null(store.LastLoadWarning);
        Assert.Empty(store.Snapshot().Records);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Approve_PersistsTheSpecShape()
    {
        var store = NewStore();
        Assert.True(store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out var error), error);

        using var doc = JsonDocument.Parse(File.ReadAllText(_path));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        var record = root.GetProperty("plugins").GetProperty("acme.sample");
        Assert.True(record.GetProperty("enabled").GetBoolean());
        Assert.Equal("user", record.GetProperty("source").GetString());
        Assert.Equal(Perms, record.GetProperty("grantedPermissions").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(Hash1, record.GetProperty("grantedHash").GetString());
        Assert.Equal("2027-01-01T12:00:00Z", record.GetProperty("installedUtc").GetString());
        Assert.Equal("2027-01-01T12:00:00Z", record.GetProperty("updatedUtc").GetString());
        Assert.Equal(JsonValueKind.Array, record.GetProperty("faults").ValueKind);
    }

    [Fact]
    public void RoundTrip_ThroughANewInstance()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        store.SetEnabled("com.mermaiddiagram.drawio-interop", PluginSource.Bundled, false, out _);

        var reloaded = NewStore();
        var user = reloaded.Get("acme.sample")!;
        Assert.True(user.Enabled);
        Assert.Equal(PluginSource.User, user.Source);
        Assert.Equal(Hash1, user.GrantedHash);
        var bundled = reloaded.Get("com.mermaiddiagram.drawio-interop")!;
        Assert.False(bundled.Enabled);
        Assert.Equal(PluginSource.Bundled, bundled.Source);
        Assert.Null(bundled.InstalledUtc);
    }

    [Fact]
    public void Save_IsAtomic_NoTmpLeftBehind()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        store.RecordFault("acme.sample", "timeout", out _);
        Assert.False(File.Exists(_path + ".tmp"));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Save_CreatesTheFolder()
    {
        var nested = Path.Combine(_dir, "a", "b", PluginStateStore.DefaultFileName);
        var store = new PluginStateStore(nested, () => _now);
        Assert.True(store.SetEnabled("acme.sample", PluginSource.User, false, out _));
        Assert.True(File.Exists(nested));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("{\"plugins\":{}}")]
    [InlineData("{\"schemaVersion\":\"1\"}")]
    [InlineData("{\"schemaVersion\":0}")]
    public void Malformed_IsSetAside_WithWarning(string content)
    {
        File.WriteAllText(_path, content);
        var store = NewStore();
        Assert.Empty(store.Records);
        Assert.Equal(PluginStateStore.MalformedWarning, store.LastLoadWarning);
        Assert.False(File.Exists(_path));
        Assert.True(File.Exists(_path + ".bad-20270101120000"));
        Assert.False(store.IsReadOnly);
    }

    [Fact]
    public void Oversized_IsSetAside()
    {
        File.WriteAllText(_path, "{\"schemaVersion\":1,\"pad\":\"" + new string('x', PluginStateStore.MaxFileBytes) + "\"}");
        var store = NewStore();
        Assert.Equal(PluginStateStore.MalformedWarning, store.LastLoadWarning);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void NewerSchema_IsReadOnly_AndNeverOverwritten()
    {
        const string content = "{\"schemaVersion\":2,\"plugins\":{\"acme.sample\":{\"enabled\":true,\"source\":\"user\",\"grantedPermissions\":[\"storage\"],\"grantedHash\":null,\"updatedUtc\":\"2026-12-01T00:00:00Z\",\"faults\":[]}},\"future\":true}";
        File.WriteAllText(_path, content);
        var store = NewStore();
        Assert.True(store.IsReadOnly);
        Assert.Equal(PluginStateStore.NewerVersionWarning, store.LastLoadWarning);
        Assert.True(store.Get("acme.sample")!.Enabled);
        Assert.True(store.Snapshot().IsReadOnly);

        Assert.False(store.Approve("acme.other", PluginSource.User, Perms, Hash1, out var error));
        Assert.Equal(PluginStateStore.ReadOnlyError, error);
        Assert.False(store.SetEnabled("acme.sample", PluginSource.User, false, out _));
        Assert.False(store.Remove("acme.sample", out _));
        Assert.Equal(0, store.Reconcile(Array.Empty<string>()));
        Assert.Equal(content, File.ReadAllText(_path));
    }

    [Fact]
    public void Load_DropsInvalidIds_UnknownPermissions_AndBadHashes()
    {
        File.WriteAllText(_path, """
        {
          "schemaVersion": 1,
          "plugins": {
            "Not An Id": { "enabled": true },
            "acme.sample": { "enabled": true, "source": "user", "grantedPermissions": ["storage", "network", 5, "storage"], "grantedHash": "nothex", "faults": [{"utc":"bad","code":"x"},{"utc":"2026-12-01T00:00:00Z","code":"timeout"},{"utc":"2026-12-01T00:00:00Z","code":"Bad Code"}] },
            "acme.upper": { "enabled": "yes", "source": "other", "grantedHash": "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789" }
          }
        }
        """);
        var store = NewStore();
        Assert.Equal(new[] { "acme.sample", "acme.upper" }, store.Records.Keys.OrderBy(k => k));
        var sample = store.Get("acme.sample")!;
        Assert.Equal(new[] { "storage" }, sample.GrantedPermissions);
        Assert.Null(sample.GrantedHash);
        Assert.Equal("timeout", Assert.Single(sample.Faults).Code);
        var upper = store.Get("acme.upper")!;
        Assert.False(upper.Enabled);
        Assert.Equal(PluginSource.User, upper.Source);
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", upper.GrantedHash);
    }

    [Fact]
    public void Load_AcceptsBomAndComments()
    {
        File.WriteAllText(_path, "// state\n{\"schemaVersion\":1,\"plugins\":{\"acme.sample\":{\"enabled\":true,},},}", new System.Text.UTF8Encoding(true));
        Assert.True(NewStore().Get("acme.sample")!.Enabled);
    }

    // ---- consent rules ----

    [Fact]
    public void Evaluate_NoRecord_BundledEnabled_UserNeedsReview()
    {
        Assert.Equal(PluginState.Enabled, PluginStateStore.Evaluate(null, PluginSource.Bundled, Perms, null).State);
        var user = PluginStateStore.Evaluate(null, PluginSource.User, Perms, Hash1);
        Assert.Equal(PluginState.NeedsReview, user.State);
        Assert.Equal(Perms, user.AddedPermissions);
    }

    [Fact]
    public void Evaluate_EnabledRecord_SamePermissions_IsEnabled()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        var decision = PluginStateStore.Evaluate(store.Get("acme.sample"), PluginSource.User, Perms, Hash1);
        Assert.Equal(PluginState.Enabled, decision.State);
        Assert.False(decision.HashChanged);
    }

    [Fact]
    public void HashChange_WithSubsetPermissions_StaysEnabled_HashChangedFlag()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        var decision = PluginStateStore.Evaluate(store.Get("acme.sample"), PluginSource.User, new[] { "storage" }, Hash2);
        Assert.Equal(PluginState.Enabled, decision.State);
        Assert.True(decision.HashChanged);
    }

    [Fact]
    public void HashChange_WithAddedPermission_NeedsReview_WithDiff()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        var decision = PluginStateStore.Evaluate(store.Get("acme.sample"), PluginSource.User, new[] { "document.read", "storage", "ui.notify" }, Hash2);
        Assert.Equal(PluginState.NeedsReview, decision.State);
        Assert.Equal(new[] { "ui.notify" }, decision.AddedPermissions);
        Assert.Equal("New: ui.notify", decision.Reason);
    }

    [Fact]
    public void DisabledRecord_IsDisabled()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        store.SetEnabled("acme.sample", PluginSource.User, false, out _);
        var record = store.Get("acme.sample")!;
        Assert.Equal(Perms, record.GrantedPermissions); // disabling keeps the grants
        Assert.Equal(PluginState.Disabled, PluginStateStore.Evaluate(record, PluginSource.User, Perms, Hash1).State);
    }

    [Fact]
    public void SetEnabled_NeverGrantsPermissions()
    {
        var store = NewStore();
        store.SetEnabled("acme.sample", PluginSource.User, true, out _);
        var record = store.Get("acme.sample")!;
        Assert.Empty(record.GrantedPermissions);
        Assert.Equal(PluginState.NeedsReview, PluginStateStore.Evaluate(record, PluginSource.User, Perms, Hash1).State);
        Assert.Equal(PluginState.Enabled, PluginStateStore.Evaluate(record, PluginSource.User, Array.Empty<string>(), Hash1).State);
    }

    [Fact]
    public void BundledRecord_FollowsItsFlag_NeverReview()
    {
        var store = NewStore();
        store.SetEnabled("com.mermaiddiagram.drawio-interop", PluginSource.Bundled, false, out _);
        Assert.Equal(PluginState.Disabled, PluginStateStore.Evaluate(store.Get("com.mermaiddiagram.drawio-interop"), PluginSource.Bundled, Perms, null).State);
        store.SetEnabled("com.mermaiddiagram.drawio-interop", PluginSource.Bundled, true, out _);
        Assert.Equal(PluginState.Enabled, PluginStateStore.Evaluate(store.Get("com.mermaiddiagram.drawio-interop"), PluginSource.Bundled, Perms, null).State);
    }

    [Fact]
    public void RecordInstall_EnabledGrantsRequested_DisabledGrantsNothing()
    {
        var store = NewStore();
        store.RecordInstall("acme.on", Perms, Hash1, enable: true, out _);
        store.RecordInstall("acme.off", Perms, Hash1, enable: false, out _);
        Assert.Equal(Perms, store.Get("acme.on")!.GrantedPermissions);
        Assert.Equal(Hash1, store.Get("acme.on")!.GrantedHash);
        Assert.Empty(store.Get("acme.off")!.GrantedPermissions);
        Assert.Null(store.Get("acme.off")!.GrantedHash);
        Assert.Equal(PluginState.NeedsReview, PluginStateStore.Evaluate(store.Get("acme.off"), PluginSource.User, Perms, Hash1).State);
    }

    [Fact]
    public void RecordInstall_Upgrade_KeepsInstalledUtc()
    {
        var store = NewStore();
        store.RecordInstall("acme.sample", Perms, Hash1, enable: true, out _);
        _now = _now.AddDays(3);
        store.RecordInstall("acme.sample", Perms, Hash2, enable: true, out _);
        var record = store.Get("acme.sample")!;
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero), record.InstalledUtc);
        Assert.Equal(_now, record.UpdatedUtc);
        Assert.Equal(Hash2, record.GrantedHash);
    }

    [Fact]
    public void Approve_FiltersUnknownPermissions_AndBadHash()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, new[] { "storage", "nope", "storage" }, "zz", out _);
        var record = store.Get("acme.sample")!;
        Assert.Equal(new[] { "storage" }, record.GrantedPermissions);
        Assert.Null(record.GrantedHash);
    }

    [Fact]
    public void UpdateHash_Silently()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        Assert.True(store.UpdateHash("acme.sample", Hash2.ToUpperInvariant(), out _));
        Assert.Equal(Hash2, NewStore().Get("acme.sample")!.GrantedHash);
        Assert.False(store.UpdateHash("acme.missing", Hash2, out _));
    }

    [Fact]
    public void Faults_KeepTheLastThree_CodesOnly()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        foreach (var code in new[] { "timeout", "crash", "protocol", "timeout" })
        {
            _now = _now.AddMinutes(1);
            store.RecordFault("acme.sample", code, out _);
        }
        store.RecordFault("acme.sample", "Message with spaces: secret=abc", out _);
        var faults = NewStore().Get("acme.sample")!.Faults;
        Assert.Equal(new[] { "protocol", "timeout", "error" }, faults.Select(f => f.Code));
        Assert.DoesNotContain("secret", File.ReadAllText(_path));
        Assert.True(store.ClearFaults("acme.sample", out _));
        Assert.Empty(store.Get("acme.sample")!.Faults);
    }

    [Fact]
    public void Remove_DeletesTheRecord()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        Assert.True(store.Remove("acme.sample", out _));
        Assert.Null(NewStore().Get("acme.sample"));
        Assert.True(store.Remove("acme.sample", out _)); // idempotent
    }

    [Fact]
    public void Reconcile_MarksMissing_ThenPrunesAfter30Days()
    {
        var store = NewStore();
        store.Approve("acme.gone", PluginSource.User, Perms, Hash1, out _);
        store.Approve("acme.here", PluginSource.User, Perms, Hash1, out _);

        Assert.Equal(0, store.Reconcile(new[] { "acme.here" }));
        Assert.Equal(_now, NewStore().Get("acme.gone")!.MissingSinceUtc);
        Assert.Null(store.Get("acme.here")!.MissingSinceUtc);

        _now = _now.AddDays(29);
        Assert.Equal(0, store.Reconcile(new[] { "acme.here" }));
        Assert.NotNull(store.Get("acme.gone"));

        _now = _now.AddDays(2);
        Assert.Equal(1, store.Reconcile(new[] { "acme.here" }));
        Assert.Null(NewStore().Get("acme.gone"));
    }

    [Fact]
    public void Reconcile_ReturningPlugin_ClearsMissingSince()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        store.Reconcile(Array.Empty<string>());
        _now = _now.AddDays(10);
        store.Reconcile(new[] { "acme.sample" });
        Assert.Null(store.Get("acme.sample")!.MissingSinceUtc);
    }

    [Fact]
    public void Reconcile_NothingChanged_DoesNotWrite()
    {
        var store = NewStore();
        store.Reconcile(Array.Empty<string>());
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void InvalidId_IsRefused()
    {
        var store = NewStore();
        Assert.False(store.SetEnabled("Not Valid", PluginSource.User, true, out var error));
        Assert.NotNull(error);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Changed_IsRaisedOnSave()
    {
        var store = NewStore();
        var count = 0;
        store.Changed += (_, _) => count++;
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        store.SetEnabled("acme.sample", PluginSource.User, false, out _);
        Assert.Equal(2, count);
    }

    [Fact]
    public void SaveFailure_RollsBackInMemory()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "file, not a folder");
        var store = new PluginStateStore(Path.Combine(blocker, PluginStateStore.DefaultFileName), () => _now);
        Assert.False(store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out var error));
        Assert.Equal(PluginStateStore.SaveFailedError, error);
        Assert.Null(store.Get("acme.sample"));
    }

    [Fact]
    public void Snapshot_IsACopy()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, Perms, Hash1, out _);
        var snapshot = store.Snapshot();
        store.Remove("acme.sample", out _);
        Assert.NotNull(snapshot.Get("acme.sample"));
        Assert.Null(store.Snapshot().Get("acme.sample"));
    }

    [Fact]
    public void File_NeverContainsSecretLikeKeys()
    {
        var store = NewStore();
        store.Approve("acme.sample", PluginSource.User, new[] { "secrets", "network.mediated" }, Hash1, out _);
        store.RecordFault("acme.sample", "timeout", out _);
        var text = File.ReadAllText(_path);
        Assert.DoesNotMatch("(?i)\"[^\"]*(token|password|authorization)[^\"]*\"\\s*:", text);
    }
}
