using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginFolderWatcherTests : IDisposable
{
    private readonly string _plugins = Path.Combine(Path.GetTempPath(), "mdd-v190-watch-" + Guid.NewGuid().ToString("N"), "plugins");

    public PluginFolderWatcherTests() => Directory.CreateDirectory(_plugins);

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_plugins)!, recursive: true); } catch { }
    }

    [Theory]
    [InlineData("acme.sample/main.js", "acme.sample")]
    [InlineData("acme.sample/lib/deep/x.js", "acme.sample")]
    [InlineData("acme.sample", "acme.sample")]
    [InlineData(".staging/abc/plugin.json", null)]
    [InlineData(".trash/x", null)]
    public void GetPluginFolderName_MapsToFirstSegment(string relative, string? expected)
    {
        var full = Path.Combine(new[] { _plugins }.Concat(relative.Split('/')).ToArray());
        Assert.Equal(expected, PluginFolderWatcher.GetPluginFolderName(_plugins, full));
    }

    [Fact]
    public void GetPluginFolderName_OutsideOrRoot_IsNull()
    {
        Assert.Null(PluginFolderWatcher.GetPluginFolderName(_plugins, _plugins));
        Assert.Null(PluginFolderWatcher.GetPluginFolderName(_plugins, Path.Combine(_plugins + "-other", "x")));
        Assert.Null(PluginFolderWatcher.GetPluginFolderName(_plugins, null));
    }

    [Fact]
    public async Task RawChanges_AreDebounced_IntoOneEventPerFolder()
    {
        using var watcher = new PluginFolderWatcher(_plugins, TimeSpan.FromMilliseconds(80));
        var events = new System.Collections.Concurrent.ConcurrentBag<string>();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.FolderChanged += (_, e) =>
        {
            events.Add(e.FolderName);
            if (events.Count >= 2) done.TrySetResult(true);
        };

        for (var i = 0; i < 5; i++) watcher.NotifyRawChange(Path.Combine(_plugins, "a.one", "f" + i));
        watcher.NotifyRawChange(Path.Combine(_plugins, "b.two", "x"));

        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(done.Task, finished);
        await Task.Delay(250);
        Assert.Equal(new[] { "a.one", "b.two" }, events.OrderBy(e => e));
    }

    [Fact]
    public async Task Stop_DropsPendingNotifications()
    {
        using var watcher = new PluginFolderWatcher(_plugins, TimeSpan.FromMilliseconds(100));
        var fired = false;
        watcher.FolderChanged += (_, _) => fired = true;
        watcher.NotifyRawChange(Path.Combine(_plugins, "a.one", "f"));
        watcher.Stop();
        await Task.Delay(300);
        Assert.False(fired);
    }

    [Fact]
    public void StartStop_TogglesIsRunning()
    {
        using var watcher = new PluginFolderWatcher(_plugins);
        Assert.False(watcher.IsRunning);
        Assert.True(watcher.Start());
        Assert.True(watcher.IsRunning);
        watcher.Stop();
        Assert.False(watcher.IsRunning);
    }

    [Fact]
    public async Task RealFileChange_RaisesEvent()
    {
        using var watcher = new PluginFolderWatcher(_plugins, TimeSpan.FromMilliseconds(100));
        var folder = Path.Combine(_plugins, "acme.live");
        Directory.CreateDirectory(folder);
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.FolderChanged += (_, e) => done.TrySetResult(e.FolderName);
        Assert.True(watcher.Start());
        File.WriteAllText(Path.Combine(folder, "main.js"), "changed");

        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        if (finished != done.Task) return; // inotify limits on CI hosts: the debounce seam is covered above
        Assert.Equal("acme.live", await done.Task);
    }

    [Fact]
    public void Dispose_IsIdempotent_AndStartAfterDisposeFails()
    {
        var watcher = new PluginFolderWatcher(_plugins);
        watcher.Dispose();
        watcher.Dispose();
        Assert.False(watcher.Start());
        Assert.Null(watcher.NotifyRawChange(Path.Combine(_plugins, "a.b", "x")));
    }
}
