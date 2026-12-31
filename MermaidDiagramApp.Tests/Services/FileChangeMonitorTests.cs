using System.Collections.Concurrent;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// FileChangeMonitor: per-file debounce, atomic save / rename-replace collapsing to one Changed,
/// delete grace period, ref-counted shared directory watchers, and watcher-error recovery.
/// The first group drives raw events directly (deterministic); the FileSystem group uses a real
/// temp folder and FileSystemWatcher.
/// </summary>
public sealed class FileChangeMonitorTests : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(700);

    private readonly string _folder;
    private readonly ConcurrentQueue<FileChangeEventArgs> _events = new();

    public FileChangeMonitorTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "mdapp-watch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    private string FilePath(string name) => Path.Combine(_folder, name);

    private FileChangeMonitor CreateSimulated(Func<string, bool> exists)
    {
        var monitor = new FileChangeMonitor(Debounce, Grace, exists, useFileSystemWatchers: false);
        monitor.FileChanged += (_, e) => _events.Enqueue(e);
        return monitor;
    }

    private FileChangeMonitor CreateReal()
    {
        var monitor = new FileChangeMonitor(Debounce, Grace);
        monitor.FileChanged += (_, e) => _events.Enqueue(e);
        return monitor;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    private List<FileChangeEventArgs> EventsFor(string path) =>
        _events.Where(e => string.Equals(e.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)).ToList();

    #region Debounce and kinds (simulated events)

    [Fact]
    public async Task BurstOfEvents_CollapsesToSingleChanged()
    {
        var path = FilePath("a.md");
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(path);

        for (var i = 0; i < 10; i++)
        {
            monitor.NotifyRawChange(path);
            await Task.Delay(10);
        }

        Assert.True(await WaitUntilAsync(() => _events.Count >= 1, TimeSpan.FromSeconds(3)));
        await Task.Delay(Settle);
        var single = Assert.Single(EventsFor(path));
        Assert.Equal(FileChangeKind.Changed, single.Kind);
    }

    [Fact]
    public async Task EventsForUnwatchedFiles_AreIgnored()
    {
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(FilePath("watched.md"));

        monitor.NotifyRawChange(FilePath("other.md"));
        monitor.NotifyRawChange(FilePath("~tmp123.md"));

        await Task.Delay(Settle);
        Assert.Empty(_events);
    }

    [Fact]
    public async Task MissingAfterGrace_IsDeleted()
    {
        var path = FilePath("gone.md");
        using var monitor = CreateSimulated(_ => false);
        monitor.Watch(path);

        monitor.NotifyRawChange(path);

        Assert.True(await WaitUntilAsync(() => _events.Count >= 1, TimeSpan.FromSeconds(3)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Deleted, Assert.Single(EventsFor(path)).Kind);
    }

    [Fact]
    public async Task DeletedThenRecreatedWithinGrace_IsChanged()
    {
        var path = FilePath("atomic.md");
        var exists = false;
        using var monitor = CreateSimulated(_ => Volatile.Read(ref exists));
        monitor.Watch(path);

        monitor.NotifyRawChange(path);                    // delete
        await Task.Delay(Debounce + TimeSpan.FromMilliseconds(60)); // now inside the grace period
        Volatile.Write(ref exists, true);                 // rename-back of the atomic save

        Assert.True(await WaitUntilAsync(() => _events.Count >= 1, TimeSpan.FromSeconds(3)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Changed, Assert.Single(EventsFor(path)).Kind);
    }

    [Fact]
    public async Task NewEventDuringGrace_RestartsDebounce_AndReportsChanged()
    {
        var path = FilePath("b.md");
        var exists = false;
        using var monitor = CreateSimulated(_ => Volatile.Read(ref exists));
        monitor.Watch(path);

        monitor.NotifyRawChange(path);
        await Task.Delay(Debounce + TimeSpan.FromMilliseconds(40));
        Volatile.Write(ref exists, true);
        monitor.NotifyRawChange(path);                    // Created / Renamed for the new file

        Assert.True(await WaitUntilAsync(() => _events.Count >= 1, TimeSpan.FromSeconds(3)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Changed, Assert.Single(EventsFor(path)).Kind);
    }

    [Fact]
    public async Task Unwatch_CancelsPendingCheck()
    {
        var path = FilePath("c.md");
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(path);

        monitor.NotifyRawChange(path);
        monitor.Unwatch(path);

        await Task.Delay(Settle);
        Assert.Empty(_events);
    }

    [Fact]
    public async Task SeparateFiles_DebounceIndependently()
    {
        var a = FilePath("a.md");
        var b = FilePath("b.md");
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(a);
        monitor.Watch(b);

        monitor.NotifyRawChange(a);
        monitor.NotifyRawChange(b);
        monitor.NotifyRawChange(a);

        Assert.True(await WaitUntilAsync(() => _events.Count >= 2, TimeSpan.FromSeconds(3)));
        await Task.Delay(Settle);
        Assert.Single(EventsFor(a));
        Assert.Single(EventsFor(b));
    }

    [Fact]
    public async Task RequestCheckAll_ChecksEveryWatchedFile()
    {
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(FilePath("1.md"));
        monitor.Watch(FilePath("2.md"));
        monitor.Watch(Path.Combine(_folder, "sub", "3.md"));

        monitor.RequestCheckAll();

        Assert.True(await WaitUntilAsync(() => _events.Count >= 3, TimeSpan.FromSeconds(3)));
        await Task.Delay(Settle);
        Assert.Equal(3, _events.Count);
        Assert.All(_events, e => Assert.Equal(FileChangeKind.Changed, e.Kind));
    }

    [Fact]
    public async Task HandlerException_DoesNotStopLaterNotifications()
    {
        var path = FilePath("d.md");
        using var monitor = new FileChangeMonitor(Debounce, Grace, _ => true, useFileSystemWatchers: false);
        var calls = 0;
        monitor.FileChanged += (_, _) =>
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("handler bug");
        };
        monitor.Watch(path);

        monitor.NotifyRawChange(path);
        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref calls) == 1, TimeSpan.FromSeconds(3)));
        monitor.NotifyRawChange(path);
        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref calls) == 2, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Dispose_StopsEverything()
    {
        var path = FilePath("e.md");
        var monitor = CreateSimulated(_ => true);
        monitor.Watch(path);
        monitor.NotifyRawChange(path);
        monitor.Dispose();

        await Task.Delay(Settle);
        Assert.Empty(_events);
        Assert.False(monitor.Watch(path));
        Assert.Empty(monitor.WatchedFiles);
    }

    #endregion

    #region Watch bookkeeping

    [Fact]
    public void Watch_IsRefCounted()
    {
        var path = FilePath("ref.md");
        using var monitor = CreateSimulated(_ => true);

        Assert.True(monitor.Watch(path));
        Assert.True(monitor.Watch(path));
        monitor.Unwatch(path);
        Assert.True(monitor.IsWatching(path));

        monitor.Unwatch(path);
        Assert.False(monitor.IsWatching(path));
        Assert.Equal(0, monitor.DirectoryWatcherCount);
    }

    [Fact]
    public void FilesInSameDirectory_ShareOneWatcher()
    {
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(FilePath("one.md"));
        monitor.Watch(FilePath("two.md"));
        monitor.Watch(Path.Combine(_folder, "nested", "three.md"));

        Assert.Equal(2, monitor.DirectoryWatcherCount);

        monitor.Unwatch(FilePath("one.md"));
        Assert.Equal(2, monitor.DirectoryWatcherCount);
        monitor.Unwatch(FilePath("two.md"));
        Assert.Equal(1, monitor.DirectoryWatcherCount);
    }

    [Fact]
    public void SetWatchedFiles_MakesTheSetExact()
    {
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(FilePath("old.md"));
        monitor.Watch(FilePath("keep.md"));
        monitor.Watch(FilePath("keep.md")); // extra reference

        monitor.SetWatchedFiles(new[] { FilePath("keep.md"), FilePath("new.md"), FilePath("NEW.md"), "", null! });

        var watched = monitor.WatchedFiles.Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(new[] { "keep.md", "new.md" }, watched, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Watch_RejectsUnusablePaths()
    {
        using var monitor = CreateSimulated(_ => true);

        Assert.False(monitor.Watch(""));
        Assert.False(monitor.Watch("   "));
        Assert.False(monitor.Watch(null!));
    }

    [Fact]
    public async Task WatcherError_RechecksAllFilesInThatDirectory()
    {
        using var monitor = CreateSimulated(_ => true);
        monitor.Watch(FilePath("x.md"));
        monitor.Watch(FilePath("y.md"));
        var recovered = 0;
        monitor.WatcherRecovered += (_, _) => Interlocked.Increment(ref recovered);

        monitor.SimulateWatcherError(FilePath("x.md"));

        Assert.True(await WaitUntilAsync(() => _events.Count >= 2, TimeSpan.FromSeconds(3)));
        Assert.Equal(1, recovered);
        Assert.Equal(1, monitor.DirectoryWatcherCount);
        Assert.Single(EventsFor(FilePath("x.md")));
        Assert.Single(EventsFor(FilePath("y.md")));
    }

    #endregion

    #region Real file system

    [Fact]
    [Trait("Category", "FileSystem")]
    public async Task RealWrite_RaisesSingleChanged()
    {
        var path = FilePath("real.md");
        File.WriteAllText(path, "one");
        using var monitor = CreateReal();
        monitor.Watch(path);
        await Task.Delay(100);

        File.WriteAllText(path, "two");
        File.AppendAllText(path, " and more");

        Assert.True(await WaitUntilAsync(() => EventsFor(path).Count >= 1, TimeSpan.FromSeconds(5)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Changed, Assert.Single(EventsFor(path)).Kind);
    }

    [Fact]
    [Trait("Category", "FileSystem")]
    public async Task RealAtomicRenameReplace_RaisesSingleChanged_ForTargetOnly()
    {
        var path = FilePath("atomic-real.md");
        File.WriteAllText(path, "before");
        using var monitor = CreateReal();
        monitor.Watch(path);
        await Task.Delay(100);

        // VS Code / Claude Code style: write a temp file next to it, then rename over the original
        var temp = FilePath(".atomic-real.md.tmp-1234");
        File.WriteAllText(temp, "after");
        File.Move(temp, path, overwrite: true);

        Assert.True(await WaitUntilAsync(() => EventsFor(path).Count >= 1, TimeSpan.FromSeconds(5)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Changed, Assert.Single(EventsFor(path)).Kind);
        Assert.Empty(EventsFor(temp));
        Assert.Equal("after", File.ReadAllText(path));
    }

    [Fact]
    [Trait("Category", "FileSystem")]
    public async Task RealDeleteThenRecreate_RaisesChanged()
    {
        var path = FilePath("recreate.md");
        File.WriteAllText(path, "v1");
        using var monitor = CreateReal();
        monitor.Watch(path);
        await Task.Delay(100);

        File.Delete(path);
        await Task.Delay(40);
        File.WriteAllText(path, "v2");

        Assert.True(await WaitUntilAsync(() => EventsFor(path).Count >= 1, TimeSpan.FromSeconds(5)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Changed, Assert.Single(EventsFor(path)).Kind);
    }

    [Fact]
    [Trait("Category", "FileSystem")]
    public async Task RealDelete_RaisesDeleted()
    {
        var path = FilePath("delete-me.md");
        File.WriteAllText(path, "bye");
        using var monitor = CreateReal();
        monitor.Watch(path);
        await Task.Delay(100);

        File.Delete(path);

        Assert.True(await WaitUntilAsync(() => EventsFor(path).Count >= 1, TimeSpan.FromSeconds(5)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Deleted, Assert.Single(EventsFor(path)).Kind);
    }

    [Fact]
    [Trait("Category", "FileSystem")]
    public async Task RealRenameAway_RaisesDeleted()
    {
        var path = FilePath("moved.md");
        File.WriteAllText(path, "x");
        using var monitor = CreateReal();
        monitor.Watch(path);
        await Task.Delay(100);

        File.Move(path, FilePath("moved-elsewhere.md"));

        Assert.True(await WaitUntilAsync(() => EventsFor(path).Count >= 1, TimeSpan.FromSeconds(5)));
        await Task.Delay(Settle);
        Assert.Equal(FileChangeKind.Deleted, Assert.Single(EventsFor(path)).Kind);
    }

    [Fact]
    [Trait("Category", "FileSystem")]
    public async Task RealChangesToOtherFilesInFolder_AreIgnored()
    {
        var path = FilePath("mine.md");
        File.WriteAllText(path, "x");
        using var monitor = CreateReal();
        monitor.Watch(path);
        await Task.Delay(100);

        File.WriteAllText(FilePath("someone-else.md"), "y");

        await Task.Delay(Settle);
        Assert.Empty(_events);
    }

    #endregion
}
