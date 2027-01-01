using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Builds minimal valid plugin manifests / folders for install and uninstall tests.</summary>
internal static class PluginTestFolders
{
    public static readonly SemVersion AppVersion = SemVersion.Parse("1.9.0");

    public static string Manifest(string id = "acme.sample", string version = "1.0.0", string tier = "web",
        string[]? permissions = null, bool withCommand = false, string minAppVersion = "1.9.0", string? entry = null)
    {
        var manifest = new Dictionary<string, object?>
        {
            ["manifestVersion"] = 1,
            ["id"] = id,
            ["name"] = "Sample Plugin",
            ["version"] = version,
            ["publisher"] = "Acme",
            ["tier"] = tier,
            ["minAppVersion"] = minAppVersion,
            ["permissions"] = permissions ?? Array.Empty<string>(),
            ["contributes"] = withCommand
                ? new Dictionary<string, object?> { ["commands"] = new[] { new Dictionary<string, object?> { ["id"] = "run", ["title"] = "Run" } } }
                : new Dictionary<string, object?>(),
        };
        if (tier == "sidecar")
        {
            manifest["entry"] = entry ?? "bin/tool.exe";
            manifest["sidecar"] = new Dictionary<string, object?> { ["args"] = new[] { "--stdio" } };
        }
        else if (withCommand || entry != null)
        {
            manifest["entry"] = entry ?? "main.js";
        }
        return JsonSerializer.Serialize(manifest);
    }

    public static void WritePlugin(string folder, string manifestJson, params (string Path, string Text)[] files)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plugin.json"), manifestJson);
        File.WriteAllText(Path.Combine(folder, "main.js"), "mermaidApp.registerCommand('run', () => {});");
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(new[] { folder }.Concat(path.Split('/')).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
    }
}

/// <summary>Physical directory operations that can be told to fail specific moves / deletes.</summary>
internal sealed class FlakyDirectoryOperations : IPluginDirectoryOperations
{
    public Func<string, string, bool>? FailMove { get; set; }
    public Func<string, bool>? FailDelete { get; set; }
    public List<(string From, string To)> Moves { get; } = new();

    public bool DirectoryExists(string path) => PhysicalPluginDirectoryOperations.Instance.DirectoryExists(path);

    public void MoveDirectory(string source, string destination)
    {
        if (FailMove?.Invoke(source, destination) == true) throw new IOException("move failed");
        Moves.Add((source, destination));
        PhysicalPluginDirectoryOperations.Instance.MoveDirectory(source, destination);
    }

    public void DeleteDirectory(string path)
    {
        if (FailDelete?.Invoke(path) == true) throw new IOException("delete failed");
        PhysicalPluginDirectoryOperations.Instance.DeleteDirectory(path);
    }

    public IReadOnlyList<string> EnumerateDirectories(string path) => PhysicalPluginDirectoryOperations.Instance.EnumerateDirectories(path);

    public DateTimeOffset GetLastWriteTimeUtc(string path) => PhysicalPluginDirectoryOperations.Instance.GetLastWriteTimeUtc(path);
}

public sealed class PluginInstallServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-v190-install-" + Guid.NewGuid().ToString("N"));
    private readonly string _plugins;
    private readonly string _bundled;
    private readonly string _source;
    private readonly PluginStateStore _state;
    private readonly FlakyDirectoryOperations _ops = new();
    private DateTimeOffset _now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public PluginInstallServiceTests()
    {
        _plugins = Path.Combine(_root, "data", "plugins");
        _bundled = Path.Combine(_root, "app", "bundled-plugins");
        _source = Path.Combine(_root, "src", "sample");
        Directory.CreateDirectory(_plugins);
        Directory.CreateDirectory(_bundled);
        _state = new PluginStateStore(Path.Combine(_root, "data", "plugins-state.json"), () => _now);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private PluginInstallService Service(PluginTierPolicy? policy = null) =>
        new(_plugins, _bundled, _state, policy ?? PluginTierPolicy.Standalone, PluginTestFolders.AppVersion,
            directories: _ops, clock: () => _now);

    private Task<PluginInstallPreparation> PrepareSource(string manifest, PluginTierPolicy? policy = null, params (string, string)[] files)
    {
        if (Directory.Exists(_source)) Directory.Delete(_source, true);
        PluginTestFolders.WritePlugin(_source, manifest, files);
        return Service(policy).PrepareFromFolderAsync(_source);
    }

    private string ZipOf(string manifest, string? topFolder = null)
    {
        var prefix = topFolder == null ? "" : topFolder + "/";
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(path, PluginZipBuilder.Build(PluginZipBuilder.File(prefix + "plugin.json", manifest), PluginZipBuilder.File(prefix + "main.js", "x")));
        return path;
    }

    private string[] StagingEntries() =>
        Directory.Exists(Path.Combine(_plugins, ".staging")) ? Directory.GetDirectories(Path.Combine(_plugins, ".staging")) : Array.Empty<string>();

    // ---- prepare ----

    [Fact]
    public async Task PrepareFromFolder_Valid_StagesUnderStagingFolder()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        Assert.True(prep.Success, prep.Error);
        Assert.NotNull(prep.StagingFolder);
        Assert.True(PluginPathSafety.IsStrictlyInside(Path.Combine(_plugins, ".staging"), prep.StagingFolder!));
        Assert.True(File.Exists(Path.Combine(prep.StagingFolder!, "plugin.json")));
        Assert.Equal("acme.sample", prep.PluginId);
        Assert.Equal("sample", prep.SourceName);
        Assert.Null(prep.Existing);
        Assert.False(prep.IsUpgrade);
    }

    [Fact]
    public async Task Prepare_ComputesContentHash()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        Assert.True(PluginContentHasher.IsValidHash(prep.Candidate!.ContentHash));
    }

    [Fact]
    public async Task Prepare_NewInstall_AddedPermissionsAreAllRequested()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(permissions: new[] { "ui.notify", "storage" }));
        Assert.True(prep.Success, prep.Error);
        Assert.Equal(new[] { "storage", "ui.notify" }.OrderBy(p => p), prep.AddedPermissions.OrderBy(p => p));
    }

    [Fact]
    public async Task Prepare_DoesNotCarryFolderNameWarning()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        Assert.DoesNotContain(prep.Diagnostics, d => d.Code == PluginDiscoveryService.FolderNameWarningCode);
    }

    [Fact]
    public async Task PrepareFromZip_Valid()
    {
        var prep = await Service().PrepareFromZipAsync(ZipOf(PluginTestFolders.Manifest()));
        Assert.True(prep.Success, prep.Error);
        Assert.EndsWith(".zip", prep.SourceName);
    }

    [Fact]
    public async Task PrepareFromZip_GitHubLayout()
    {
        var prep = await Service().PrepareFromZipAsync(ZipOf(PluginTestFolders.Manifest(), "sample-main"));
        Assert.True(prep.Success, prep.Error);
        Assert.True(File.Exists(Path.Combine(prep.StagingFolder!, "plugin.json")));
    }

    [Fact]
    public async Task PrepareFromZip_ZipSlip_FailsAndLeavesNoStaging()
    {
        var path = Path.Combine(_root, "evil.zip");
        File.WriteAllBytes(path, PluginZipBuilder.Build(PluginZipBuilder.File("plugin.json", PluginTestFolders.Manifest()), PluginZipBuilder.File("../evil.js")));
        var prep = await Service().PrepareFromZipAsync(path);
        Assert.False(prep.Success);
        Assert.Equal(PluginInstallCodes.ZipEntryName, prep.Diagnostics.First(d => d.IsError).Code);
        Assert.Empty(StagingEntries());
    }

    [Fact]
    public async Task PrepareFromZip_MissingFile_Fails()
    {
        var prep = await Service().PrepareFromZipAsync(Path.Combine(_root, "none.zip"));
        Assert.False(prep.Success);
        Assert.NotNull(prep.Error);
    }

    [Fact]
    public async Task Prepare_InvalidManifest_FailsWithDiagnostics_AndCleansStaging()
    {
        var prep = await PrepareSource("{\"manifestVersion\":1,\"id\":\"Bad Id\"}");
        Assert.False(prep.Success);
        Assert.Contains(prep.Diagnostics, d => d.IsError);
        Assert.NotNull(prep.Error);
        Assert.Empty(StagingEntries());
    }

    [Fact]
    public async Task Prepare_BrokenJson_Fails()
    {
        var prep = await PrepareSource("{ not json");
        Assert.False(prep.Success);
        Assert.Contains(prep.Diagnostics, d => d.Code == "E-JSON");
    }

    [Fact]
    public async Task Prepare_ReservedId_IsRefused()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(id: "com.mermaiddiagram.fake"));
        Assert.False(prep.Success);
        Assert.Contains(prep.Diagnostics, d => d.Code == "E-ID-RESERVED");
    }

    [Fact]
    public async Task Prepare_Incompatible_IsRefused()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(minAppVersion: "9.0.0"));
        Assert.False(prep.Success);
        Assert.Contains(prep.Diagnostics, d => d.Code == PluginInstallService.IncompatibleCode);
        Assert.Empty(StagingEntries());
    }

    [Fact]
    public async Task Packaged_RefusesSidecar()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(tier: "sidecar"), PluginTierPolicy.MicrosoftStore, ("bin/tool.exe", "MZ"));
        Assert.False(prep.Success);
        var error = prep.Diagnostics.First(d => d.IsError);
        Assert.Equal(PluginInstallCodes.StorePolicy, error.Code);
        Assert.Equal(PluginTierPolicy.SidecarInstallRefused, error.Message);
        Assert.Empty(StagingEntries());
        Assert.False(Directory.Exists(Path.Combine(_plugins, "acme.sample")));
    }

    [Fact]
    public async Task Standalone_AcceptsSidecar()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(tier: "sidecar"), PluginTierPolicy.Standalone, ("bin/tool.exe", "MZ"));
        Assert.True(prep.Success, prep.Error);
    }

    [Fact]
    public async Task Packaged_AcceptsWebPlugin()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(), PluginTierPolicy.MicrosoftStore);
        Assert.True(prep.Success, prep.Error);
    }

    [Fact]
    public async Task Upgrade_ReportsExisting_AndAddedPermissions()
    {
        var first = await PrepareSource(PluginTestFolders.Manifest(version: "0.3.0", permissions: new[] { "ui.notify" }));
        Assert.True((await Service().CommitAsync(first, enable: true)).Success);

        var second = await PrepareSource(PluginTestFolders.Manifest(version: "0.4.0", permissions: new[] { "ui.notify", "storage" }));
        Assert.True(second.Success, second.Error);
        Assert.True(second.IsUpgrade);
        Assert.Equal("0.3.0", second.Existing!.Manifest!.Version.ToString());
        Assert.Equal(new[] { "storage" }, second.AddedPermissions);
        Assert.False(second.IsDowngrade);
    }

    [Fact]
    public async Task Downgrade_IsAllowed_WithWarning()
    {
        var first = await PrepareSource(PluginTestFolders.Manifest(version: "2.0.0"));
        Assert.True((await Service().CommitAsync(first, enable: true)).Success);

        var second = await PrepareSource(PluginTestFolders.Manifest(version: "1.0.0"));
        Assert.True(second.Success);
        Assert.True(second.IsDowngrade);
        Assert.Contains(second.Diagnostics, d => d.Code == PluginInstallCodes.DowngradeWarning && !d.IsError);
    }

    [Fact]
    public async Task Prepare_BundledIdInBundledFolder_IsRefused()
    {
        // A bundled plugin whose id isn't in the reserved namespace still can't be shadowed.
        PluginTestFolders.WritePlugin(Path.Combine(_bundled, "shipped"), PluginTestFolders.Manifest(id: "acme.shipped"));
        var prep = await PrepareSource(PluginTestFolders.Manifest(id: "acme.shipped"));
        Assert.False(prep.Success);
        Assert.Contains(prep.Diagnostics, d => d.Code == PluginInstallCodes.Bundled);
    }

    [Fact]
    public async Task Prepare_Cancelled()
    {
        PluginTestFolders.WritePlugin(_source, PluginTestFolders.Manifest());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var prep = await Service().PrepareFromFolderAsync(_source, cts.Token);
        Assert.False(prep.Success);
        Assert.Empty(StagingEntries());
    }

    // ---- commit ----

    [Fact]
    public async Task Commit_Enabled_MovesToIdFolder_AndGrants()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(permissions: new[] { "ui.notify" }));
        var result = await Service().CommitAsync(prep, enable: true);
        Assert.True(result.Success, result.Error);
        Assert.True(result.Enabled);
        Assert.Equal(Path.Combine(_plugins, "acme.sample"), result.InstalledFolder);
        Assert.True(File.Exists(Path.Combine(_plugins, "acme.sample", "plugin.json")));
        Assert.False(Directory.Exists(prep.StagingFolder));

        var record = _state.Get("acme.sample")!;
        Assert.True(record.Enabled);
        Assert.Equal(new[] { "ui.notify" }, record.GrantedPermissions);
        Assert.Equal(prep.Candidate!.ContentHash, record.GrantedHash);
        Assert.Equal(PluginSource.User, record.Source);
    }

    [Fact]
    public async Task Commit_Disabled_GrantsNothing_SoLaterEnableNeedsReview()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(permissions: new[] { "ui.notify" }));
        var result = await Service().CommitAsync(prep, enable: false);
        Assert.True(result.Success);
        Assert.False(result.Enabled);
        var record = _state.Get("acme.sample")!;
        Assert.False(record.Enabled);
        Assert.Empty(record.GrantedPermissions);
        Assert.Equal(PluginState.NeedsReview, PluginStateStore.Evaluate(record, PluginSource.User, new[] { "ui.notify" }, prep.Candidate!.ContentHash).State);
    }

    [Fact]
    public async Task Commit_CallsUnloadBeforeReplacing()
    {
        var first = await PrepareSource(PluginTestFolders.Manifest(version: "1.0.0"));
        await Service().CommitAsync(first, enable: true);
        var second = await PrepareSource(PluginTestFolders.Manifest(version: "1.1.0"));

        string? unloaded = null;
        var existedDuringUnload = false;
        var result = await Service().CommitAsync(second, enable: true, id =>
        {
            unloaded = id;
            existedDuringUnload = File.Exists(Path.Combine(_plugins, "acme.sample", "plugin.json"));
            return Task.CompletedTask;
        });
        Assert.True(result.Success);
        Assert.Equal("acme.sample", unloaded);
        Assert.True(existedDuringUnload);
    }

    [Fact]
    public async Task Commit_Upgrade_ReplacesFiles_AndEmptiesTrash()
    {
        var first = await PrepareSource(PluginTestFolders.Manifest(version: "1.0.0"), null, ("old.js", "old"));
        await Service().CommitAsync(first, enable: true);
        var second = await PrepareSource(PluginTestFolders.Manifest(version: "1.1.0"), null, ("new.js", "new"));
        var result = await Service().CommitAsync(second, enable: true);

        Assert.True(result.Success, result.Error);
        Assert.False(File.Exists(Path.Combine(_plugins, "acme.sample", "old.js")));
        Assert.True(File.Exists(Path.Combine(_plugins, "acme.sample", "new.js")));
        var trash = Path.Combine(_plugins, ".trash");
        Assert.True(!Directory.Exists(trash) || Directory.GetDirectories(trash).Length == 0);
    }

    [Fact]
    public async Task Commit_MoveFailure_RollsBackOldVersion()
    {
        var first = await PrepareSource(PluginTestFolders.Manifest(version: "1.0.0"), null, ("old.js", "old"));
        await Service().CommitAsync(first, enable: true);
        var second = await PrepareSource(PluginTestFolders.Manifest(version: "1.1.0"), null, ("new.js", "new"));

        _ops.FailMove = (from, to) => from == second.StagingFolder;
        var result = await Service().CommitAsync(second, enable: true);

        Assert.False(result.Success);
        Assert.Contains("restored", result.Error);
        Assert.True(File.Exists(Path.Combine(_plugins, "acme.sample", "old.js")));
        Assert.False(Directory.Exists(second.StagingFolder));
        Assert.Equal("1.0.0", JsonDocument.Parse(File.ReadAllText(Path.Combine(_plugins, "acme.sample", "plugin.json"))).RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task Commit_OldVersionLocked_FailsWithoutTouchingIt()
    {
        var first = await PrepareSource(PluginTestFolders.Manifest(version: "1.0.0"));
        await Service().CommitAsync(first, enable: true);
        var second = await PrepareSource(PluginTestFolders.Manifest(version: "1.1.0"));

        _ops.FailMove = (from, to) => to.Contains(".trash");
        var result = await Service().CommitAsync(second, enable: true);
        Assert.False(result.Success);
        Assert.Contains("in use", result.Error);
        Assert.True(Directory.Exists(Path.Combine(_plugins, "acme.sample")));
        Assert.False(Directory.Exists(second.StagingFolder));
    }

    [Fact]
    public async Task Commit_NewInstallMoveFailure_LeavesNothing()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        _ops.FailMove = (_, _) => true;
        var result = await Service().CommitAsync(prep, enable: true);
        Assert.False(result.Success);
        Assert.False(Directory.Exists(Path.Combine(_plugins, "acme.sample")));
        Assert.Null(_state.Get("acme.sample"));
    }

    [Fact]
    public async Task Commit_TrashDeleteFailure_IsAWarning()
    {
        var first = await PrepareSource(PluginTestFolders.Manifest(version: "1.0.0"));
        await Service().CommitAsync(first, enable: true);
        var second = await PrepareSource(PluginTestFolders.Manifest(version: "1.1.0"));
        _ops.FailDelete = path => path.Contains(".trash");
        var result = await Service().CommitAsync(second, enable: true);
        Assert.True(result.Success);
        Assert.Contains(result.Warnings, w => w.Contains("next start"));
    }

    [Fact]
    public async Task Commit_UnloadThrows_IsAWarning()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        var result = await Service().CommitAsync(prep, enable: true, _ => throw new InvalidOperationException("boom"));
        Assert.True(result.Success);
        Assert.Contains(result.Warnings, w => w.Contains("stopped"));
    }

    [Fact]
    public async Task Commit_FailedPreparation_IsRefused()
    {
        var prep = await PrepareSource("{}");
        var result = await Service().CommitAsync(prep, enable: true);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Commit_StagingOutsideStagingRoot_IsRefused()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        var forged = prep with { StagingFolder = _source };
        var result = await Service().CommitAsync(forged, enable: true);
        Assert.False(result.Success);
        Assert.True(Directory.Exists(_source));
    }

    [Fact]
    public async Task Commit_PolicyChangedToPackaged_RefusesSidecar()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest(tier: "sidecar"), PluginTierPolicy.Standalone, ("bin/tool.exe", "MZ"));
        Assert.True(prep.Success, prep.Error);
        var result = await Service(PluginTierPolicy.MicrosoftStore).CommitAsync(prep, enable: true);
        Assert.False(result.Success);
        Assert.False(Directory.Exists(Path.Combine(_plugins, "acme.sample")));
    }

    [Fact]
    public async Task Commit_ReadOnlyState_IsRefused()
    {
        File.WriteAllText(Path.Combine(_root, "data", "plugins-state.json"), "{\"schemaVersion\":2,\"plugins\":{}}");
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        var result = await Service().CommitAsync(prep, enable: true);
        Assert.False(result.Success);
        Assert.Equal(PluginStateStore.ReadOnlyError, result.Error);
        Assert.False(Directory.Exists(Path.Combine(_plugins, "acme.sample")));
    }

    [Fact]
    public async Task Discard_DeletesStaging()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        Service().Discard(prep);
        Assert.False(Directory.Exists(prep.StagingFolder));
    }

    [Fact]
    public async Task Discard_NeverDeletesOutsideStaging()
    {
        var prep = await PrepareSource(PluginTestFolders.Manifest());
        Service().Discard(prep with { StagingFolder = _source });
        Assert.True(Directory.Exists(_source));
        Service().Discard(null);
    }

    // ---- housekeeping ----

    [Fact]
    public void Housekeeping_DeletesOldStaging_AndAllTrash()
    {
        var oldStaging = Path.Combine(_plugins, ".staging", "old");
        var freshStaging = Path.Combine(_plugins, ".staging", "fresh");
        var trash = Path.Combine(_plugins, ".trash", "acme.sample-1");
        foreach (var dir in new[] { oldStaging, freshStaging, trash })
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "f"), "x");
        }
        Directory.SetLastWriteTimeUtc(oldStaging, _now.UtcDateTime.AddHours(-2));
        Directory.SetLastWriteTimeUtc(freshStaging, _now.UtcDateTime.AddMinutes(-10));

        var result = Service().Housekeeping();
        Assert.Equal(1, result.StagingRemoved);
        Assert.Equal(1, result.TrashRemoved);
        Assert.False(Directory.Exists(oldStaging));
        Assert.True(Directory.Exists(freshStaging));
        Assert.False(Directory.Exists(trash));
    }

    [Fact]
    public void Housekeeping_LockedTrash_IsCountedAsFailed()
    {
        Directory.CreateDirectory(Path.Combine(_plugins, ".trash", "locked"));
        _ops.FailDelete = _ => true;
        var result = Service().Housekeeping();
        Assert.Equal(1, result.Failed);
    }

    [Fact]
    public void Housekeeping_NoFolders_IsNoOp()
    {
        var result = Service().Housekeeping();
        Assert.Equal(new PluginHousekeepingResult(0, 0, 0), result);
    }

    [Fact]
    public void SourceFile_CallsTierPolicy()
    {
        var source = File.ReadAllText(PluginZipInstallerTests.FindRepoFile("MermaidDiagramApp/Services/PluginInstallService.cs"));
        Assert.Contains("PluginTierPolicy", source);
        Assert.Contains("EvaluateInstall(", source);
    }
}
