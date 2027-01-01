using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginUninstallServiceTests : IDisposable
{
    private const string Id = "acme.sample";
    private const string Secret = "tok-0123456789abcdef";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-v190-uninstall-" + Guid.NewGuid().ToString("N"));
    private readonly string _plugins;
    private readonly string _dataFolder;
    private readonly PluginStateStore _state;
    private readonly PluginStorageService _storage;
    private readonly InMemoryPluginSecretStore _secrets = new();
    private readonly FlakyDirectoryOperations _ops = new();

    public PluginUninstallServiceTests()
    {
        _plugins = Path.Combine(_root, "plugins");
        _dataFolder = Path.Combine(_root, "plugin-data");
        Directory.CreateDirectory(_plugins);
        _state = new PluginStateStore(Path.Combine(_root, "plugins-state.json"));
        _storage = new PluginStorageService(_dataFolder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private PluginUninstallService Service() => new(_plugins, _state, _storage, _secrets, _ops);

    private PluginDescriptor Installed(string id = Id, PluginSource source = PluginSource.User, string? folder = null)
    {
        folder ??= Path.Combine(_plugins, id);
        PluginTestFolders.WritePlugin(folder, PluginTestFolders.Manifest(id: id));
        Assert.True(_state.RecordInstall(id, Array.Empty<string>(), null, true, out _));
        var descriptor = new PluginDiscoveryService().DiscoverFolder(folder, source, _state.Snapshot(), PluginTierPolicy.Standalone, PluginTestFolders.AppVersion);
        Assert.NotNull(descriptor.Manifest);
        return descriptor;
    }

    private void SeedData(string id = Id)
    {
        Assert.True(_storage.Set(id, "k", "1").Ok);
        Assert.True(_secrets.TrySetSecret(id, "api-token", Secret, out _));
    }

    [Fact]
    public async Task Bundled_IsRefused()
    {
        var bundled = Installed(source: PluginSource.Bundled);
        var result = await Service().UninstallAsync(bundled, deleteData: true);
        Assert.False(result.Success);
        Assert.Equal(PluginUninstallService.BundledRefusedMessage, result.Error);
        Assert.True(Directory.Exists(bundled.FolderPath));
    }

    [Fact]
    public async Task User_RemovesFolder_AndStateRecord()
    {
        var descriptor = Installed();
        var result = await Service().UninstallAsync(descriptor, deleteData: false);
        Assert.True(result.Success, result.Error);
        Assert.False(Directory.Exists(descriptor.FolderPath));
        Assert.Null(_state.Get(Id));
        var trash = Path.Combine(_plugins, ".trash");
        Assert.True(!Directory.Exists(trash) || Directory.GetDirectories(trash).Length == 0);
    }

    [Fact]
    public async Task WithoutDeleteData_KeepsDataAndSecrets()
    {
        var descriptor = Installed();
        SeedData();
        var result = await Service().UninstallAsync(descriptor, deleteData: false);
        Assert.True(result.Success);
        Assert.False(result.DataDeleted);
        Assert.Equal(0, result.SecretsRemoved);
        Assert.Equal("1", _storage.Get(Id, "k").ValueJson);
        Assert.True(_secrets.HasSecret(Id, "api-token"));
    }

    [Fact]
    public async Task WithDeleteData_RemovesDataAndSecrets()
    {
        var descriptor = Installed();
        SeedData();
        var result = await Service().UninstallAsync(descriptor, deleteData: true);
        Assert.True(result.Success);
        Assert.True(result.DataDeleted);
        Assert.Equal(1, result.SecretsRemoved);
        Assert.False(Directory.Exists(Path.Combine(_dataFolder, Id)));
        Assert.False(_secrets.HasSecret(Id, "api-token"));
    }

    [Fact]
    public async Task DeleteData_OnlyTouchesThatPlugin()
    {
        var descriptor = Installed();
        SeedData();
        SeedData("acme.other");
        await Service().UninstallAsync(descriptor, deleteData: true);
        Assert.Equal("1", _storage.Get("acme.other", "k").ValueJson);
        Assert.True(_secrets.HasSecret("acme.other", "api-token"));
    }

    [Fact]
    public async Task UnloadCallback_RunsBeforeRemoval()
    {
        var descriptor = Installed();
        var existed = false;
        await Service().UninstallAsync(descriptor, false, id =>
        {
            existed = Directory.Exists(descriptor.FolderPath) && id == Id;
            return Task.CompletedTask;
        });
        Assert.True(existed);
    }

    [Fact]
    public async Task FolderOutsidePluginsFolder_IsRefused()
    {
        var elsewhere = Installed(folder: Path.Combine(_root, "elsewhere", Id));
        var result = await Service().UninstallAsync(elsewhere, deleteData: false);
        Assert.False(result.Success);
        Assert.True(Directory.Exists(elsewhere.FolderPath));
    }

    [Fact]
    public async Task NestedFolder_IsRefused()
    {
        var nested = Installed(folder: Path.Combine(_plugins, "a", Id));
        var result = await Service().UninstallAsync(nested, deleteData: false);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task DotFolder_IsRefused()
    {
        var staged = Installed(folder: Path.Combine(_plugins, ".staging"));
        var result = await Service().UninstallAsync(staged, deleteData: false);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task InvalidPluginWithoutManifest_CanBeUninstalled()
    {
        var folder = Path.Combine(_plugins, "broken");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plugin.json"), "{ nope");
        var descriptor = new PluginDescriptor(folder, PluginSource.User, null, Array.Empty<PluginDiagnostic>(), null, PluginState.Invalid, "bad");
        var result = await Service().UninstallAsync(descriptor, deleteData: true);
        Assert.True(result.Success, result.Error);
        Assert.False(Directory.Exists(folder));
        Assert.Null(result.PluginId);
    }

    [Fact]
    public async Task LockedFolder_MoveFails_ReportsInUse()
    {
        var descriptor = Installed();
        _ops.FailMove = (_, _) => true;
        var result = await Service().UninstallAsync(descriptor, deleteData: true);
        Assert.False(result.Success);
        Assert.Contains("in use", result.Error);
        Assert.True(Directory.Exists(descriptor.FolderPath));
        Assert.NotNull(_state.Get(Id));
    }

    [Fact]
    public async Task TrashDeleteFails_IsWarning_AndLeftForHousekeeping()
    {
        var descriptor = Installed();
        _ops.FailDelete = _ => true;
        var result = await Service().UninstallAsync(descriptor, deleteData: false);
        Assert.True(result.Success);
        Assert.NotEmpty(result.Warnings);
        Assert.Single(Directory.GetDirectories(Path.Combine(_plugins, ".trash")));
    }

    [Fact]
    public async Task ReadOnlyState_IsRefused()
    {
        var descriptor = Installed();
        File.WriteAllText(Path.Combine(_root, "plugins-state.json"), "{\"schemaVersion\":2,\"plugins\":{}}");
        var readOnly = new PluginStateStore(Path.Combine(_root, "plugins-state.json"));
        var service = new PluginUninstallService(_plugins, readOnly, _storage, _secrets, _ops);
        var result = await service.UninstallAsync(descriptor, deleteData: false);
        Assert.False(result.Success);
        Assert.True(Directory.Exists(descriptor.FolderPath));
    }

    [Fact]
    public async Task NullDescriptor_IsRefused()
    {
        Assert.False((await Service().UninstallAsync(null, false)).Success);
    }

    [Fact]
    public void ResetData_DeletesDataAndSecrets_KeepsPlugin()
    {
        var descriptor = Installed();
        SeedData();
        var result = Service().ResetData(Id);
        Assert.True(result.Success);
        Assert.Equal(1, result.SecretsRemoved);
        Assert.Equal("null", _storage.Get(Id, "k").ValueJson);
        Assert.True(Directory.Exists(descriptor.FolderPath));
        Assert.NotNull(_state.Get(Id));
    }

    [Fact]
    public void ResetData_WorksForBundledIds()
    {
        SeedData("com.mermaiddiagram.drawio-interop");
        Assert.True(Service().ResetData("com.mermaiddiagram.drawio-interop").Success);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../etc")]
    [InlineData("NotAnId")]
    public void ResetData_InvalidId_IsRefused(string? id)
    {
        Assert.False(Service().ResetData(id).Success);
        Assert.True(Directory.Exists(_plugins));
    }
}
