using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// RecentFilesService: async existence checks and saves, and compatibility of the sync API.
/// </summary>
public sealed class RecentFilesServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _settingsPath;

    public RecentFilesServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "RecentFilesTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _settingsPath = Path.Combine(_root, "recent-files.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task AddRecentFileAsync_ExistingFile_AddsAndPersists()
    {
        var file = CreateFile("diagram.mmd");
        var service = new RecentFilesService(_settingsPath);

        var added = await service.AddRecentFileAsync(file);

        Assert.True(added);
        var entry = Assert.Single(service.RecentFiles);
        Assert.Equal(Path.GetFullPath(file), entry.FilePath);
        Assert.Equal("diagram.mmd", entry.FileName);
        Assert.Equal(new[] { Path.GetFullPath(file) }, ReadSavedPaths());
    }

    [Fact]
    public async Task AddRecentFileAsync_MissingFile_IsIgnored()
    {
        var service = new RecentFilesService(_settingsPath);

        var added = await service.AddRecentFileAsync(Path.Combine(_root, "missing.md"));

        Assert.False(added);
        Assert.Empty(service.RecentFiles);
        Assert.False(File.Exists(_settingsPath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AddRecentFileAsync_BlankPath_IsIgnored(string? path)
    {
        var service = new RecentFilesService(_settingsPath);

        Assert.False(await service.AddRecentFileAsync(path!));
        Assert.Empty(service.RecentFiles);
    }

    [Fact]
    public async Task AddRecentFileAsync_ReAdding_MovesToTopWithoutDuplicates()
    {
        var a = CreateFile("a.md");
        var b = CreateFile("b.md");
        var service = new RecentFilesService(_settingsPath);

        await service.AddRecentFileAsync(a);
        await service.AddRecentFileAsync(b);
        await service.AddRecentFileAsync(a); // same path again

        Assert.Equal(new[] { "a.md", "b.md" }, service.RecentFiles.Select(f => f.FileName));
    }

    [Fact]
    public async Task AddRecentFileAsync_TrimsToOneHundredEntries()
    {
        var service = new RecentFilesService(_settingsPath);
        for (var i = 0; i < 105; i++)
        {
            await service.AddRecentFileAsync(CreateFile($"f{i}.md"));
        }

        Assert.Equal(100, service.RecentFiles.Count);
        Assert.Equal("f104.md", service.RecentFiles[0].FileName);
        Assert.Equal(100, ReadSavedPaths().Length);
    }

    [Fact]
    public async Task CleanupRecentFilesAsync_RemovesDeletedFiles()
    {
        var keep = CreateFile("keep.md");
        var gone = CreateFile("gone.md");
        var service = new RecentFilesService(_settingsPath);
        await service.AddRecentFileAsync(keep);
        await service.AddRecentFileAsync(gone);
        File.Delete(gone);

        var removed = await service.CleanupRecentFilesAsync();

        Assert.Equal(1, removed);
        Assert.Equal(new[] { Path.GetFullPath(keep) }, service.RecentFiles.Select(f => f.FilePath));
        Assert.Equal(new[] { Path.GetFullPath(keep) }, ReadSavedPaths());
    }

    [Fact]
    public async Task CleanupRecentFilesAsync_NothingMissing_DoesNotRewriteFile()
    {
        var keep = CreateFile("keep.md");
        var service = new RecentFilesService(_settingsPath);
        await service.AddRecentFileAsync(keep);
        var writeTime = File.GetLastWriteTimeUtc(_settingsPath);
        File.SetLastWriteTimeUtc(_settingsPath, writeTime.AddMinutes(-5));

        var removed = await service.CleanupRecentFilesAsync();

        Assert.Equal(0, removed);
        Assert.Equal(writeTime.AddMinutes(-5), File.GetLastWriteTimeUtc(_settingsPath));
    }

    [Fact]
    public async Task Load_DoesNotCheckExistence_CleanupRemovesStaleEntries()
    {
        var keep = CreateFile("keep.md");
        var stale = Path.Combine(_root, "stale.md");
        WriteSettings(keep, stale, keep);

        var service = new RecentFilesService(_settingsPath);

        // Loading is cheap: entries are de-duplicated but not checked against the disk
        Assert.Equal(new[] { keep, stale }, service.RecentFiles.Select(f => f.FilePath));

        await service.CleanupRecentFilesAsync();
        Assert.Equal(new[] { keep }, service.RecentFiles.Select(f => f.FilePath));
    }

    [Fact]
    public async Task RemoveAndClearAsync_PersistChanges()
    {
        var a = CreateFile("a.md");
        var b = CreateFile("b.md");
        var service = new RecentFilesService(_settingsPath);
        await service.AddRecentFileAsync(a);
        await service.AddRecentFileAsync(b);

        await service.RemoveRecentFileAsync(Path.GetFullPath(a).ToUpperInvariant());
        Assert.Equal(new[] { Path.GetFullPath(b) }, ReadSavedPaths());

        await service.ClearRecentFilesAsync();
        Assert.Empty(service.RecentFiles);
        Assert.Empty(ReadSavedPaths());
    }

    [Fact]
    public async Task SyncApi_RemainsCompatible_AndSavesInBackground()
    {
        var a = CreateFile("a.md");
        var b = CreateFile("b.md");
        var service = new RecentFilesService(_settingsPath);

        service.AddRecentFile(a);
        service.AddRecentFile(b);
        service.AddRecentFile(Path.Combine(_root, "missing.md"));
        service.RemoveRecentFile(Path.GetFullPath(a));

        // The list is updated immediately; the file catches up once the save completes
        Assert.Equal(new[] { "b.md" }, service.RecentFiles.Select(f => f.FileName));
        await service.FlushAsync();
        Assert.Equal(new[] { Path.GetFullPath(b) }, ReadSavedPaths());

        service.ClearRecentFiles();
        await service.FlushAsync();
        Assert.Empty(ReadSavedPaths());
    }

    [Fact]
    public async Task SyncCleanup_RemovesDeletedFiles()
    {
        var gone = CreateFile("gone.md");
        var service = new RecentFilesService(_settingsPath);
        service.AddRecentFile(gone);
        File.Delete(gone);

        service.CleanupRecentFiles();
        await service.FlushAsync();

        Assert.Empty(service.RecentFiles);
        Assert.Empty(ReadSavedPaths());
    }

    [Fact]
    public async Task RecentFiles_ReturnsSnapshot()
    {
        var a = CreateFile("a.md");
        var service = new RecentFilesService(_settingsPath);
        await service.AddRecentFileAsync(a);

        var snapshot = service.RecentFiles;
        await service.ClearRecentFilesAsync();

        Assert.Single(snapshot);
        Assert.Empty(service.RecentFiles);
    }

    [Fact]
    public async Task ConcurrentAddsFromManyThreads_DoNotCorruptListOrFile()
    {
        var files = Enumerable.Range(0, 40).Select(i => CreateFile($"c{i}.md")).ToArray();
        var service = new RecentFilesService(_settingsPath);

        await Task.WhenAll(files.Select(f => Task.Run(() => service.AddRecentFileAsync(f))));
        await service.FlushAsync();

        Assert.Equal(40, service.RecentFiles.Count);
        Assert.Equal(40, service.RecentFiles.Select(f => f.FilePath).Distinct().Count());
        Assert.Equal(40, ReadSavedPaths().Length);
    }

    [Fact]
    public void Constructor_CorruptSettingsFile_StartsEmpty()
    {
        File.WriteAllText(_settingsPath, "{ not json");

        var service = new RecentFilesService(_settingsPath);

        Assert.Empty(service.RecentFiles);
    }

    [Fact]
    public async Task NewInstance_LoadsWhatWasSaved()
    {
        var a = CreateFile("a.md");
        var first = new RecentFilesService(_settingsPath);
        await first.AddRecentFileAsync(a);

        var second = new RecentFilesService(_settingsPath);

        Assert.Equal(new[] { Path.GetFullPath(a) }, second.RecentFiles.Select(f => f.FilePath));
    }

    [Fact]
    public async Task AsyncMethods_DoNotDeadlock_WhenBlockedOnFromSingleThreadedContext()
    {
        var a = CreateFile("a.md");
        var service = new RecentFilesService(_settingsPath);

        // Simulates a legacy caller blocking on the async API from a UI-like context
        var completed = await Task.Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new SingleThreadBlockingContext());
            return service.AddRecentFileAsync(a).Wait(TimeSpan.FromSeconds(10))
                && service.CleanupRecentFilesAsync().Wait(TimeSpan.FromSeconds(10));
        });

        Assert.True(completed);
    }

    private string CreateFile(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "content");
        return path;
    }

    private string[] ReadSavedPaths()
    {
        if (!File.Exists(_settingsPath)) return Array.Empty<string>();
        var entries = JsonSerializer.Deserialize<List<RecentFileEntry>>(File.ReadAllText(_settingsPath));
        return entries?.Select(e => e.FilePath).ToArray() ?? Array.Empty<string>();
    }

    private void WriteSettings(params string[] paths)
    {
        var entries = paths.Select(p => new RecentFileEntry { FilePath = p, FileName = Path.GetFileName(p), LastOpened = DateTime.Now });
        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(entries));
    }

    /// <summary>
    /// A context that never runs posted continuations (like a UI thread blocked in Wait()).
    /// Any continuation that tries to resume on it would deadlock the test.
    /// </summary>
    private sealed class SingleThreadBlockingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // Intentionally dropped
        }
    }
}
