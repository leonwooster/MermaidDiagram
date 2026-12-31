using System.Collections.Concurrent;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// ExternalFileWatchService (v1.6): content-hash filtering, self-write suppression (and its 10 s
/// window), deleted-once, the folder include filter and excluded output directory, and overflow
/// recovery. Most tests drive <c>NotifyRawChange</c> with a fake file system (deterministic); one
/// group uses a real temp folder and the recursive FileSystemWatcher.
/// </summary>
public sealed class ExternalFileWatchServiceTests : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(400);

    private readonly string _folder;
    private readonly ConcurrentDictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<ExternalFileChange> _events = new();
    private DateTimeOffset _now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    public ExternalFileWatchServiceTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "mdapp-extwatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    // Fake paths live under the temp folder so they normalize the same on every OS
    private string P(params string[] parts) => Path.Combine(new[] { _folder, "fake" }.Concat(parts).ToArray());

    private ExternalFileWatchService CreateFake()
    {
        var service = new ExternalFileWatchService(
            Debounce,
            path => Task.FromResult(_files.TryGetValue(path, out var text) ? text : null),
            () => _now,
            useFileSystemWatchers: false,
            fileExists: path => _files.ContainsKey(path),
            deleteGrace: Grace);
        service.Changed += (_, e) => _events.Enqueue(e);
        return service;
    }

    private static bool IsMarkdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    private async Task Touch(ExternalFileWatchService service, string path)
    {
        service.NotifyRawChange(path);
        await Task.Delay(Settle);
    }

    #region Exact files (FileChangeMonitor)

    [Fact]
    public async Task ChangedContent_RaisesOnce_WithHash()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.SetKnownHash(file, ContentHasher.Hash("v1"));

        _files[file] = "v2";
        await Touch(service, file);

        var change = Assert.Single(_events);
        Assert.Equal(file, change.Path);
        Assert.Equal(FileChangeKind.Changed, change.Kind);
        Assert.Equal(ContentHasher.Hash("v2"), change.ContentHash);
    }

    [Fact]
    public async Task SameHashTwice_RaisesOneEvent()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.SetKnownHash(file, ContentHasher.Hash("v1"));

        await Touch(service, file); // touched, same content
        Assert.Empty(_events);

        _files[file] = "v2";
        await Touch(service, file);
        await Touch(service, file); // second event, same content

        Assert.Single(_events);
    }

    [Fact]
    public async Task BurstOfRawEvents_IsDebouncedToOne()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });

        for (var i = 0; i < 5; i++) service.NotifyRawChange(file);
        await Task.Delay(Settle);

        Assert.Single(_events);
    }

    [Fact]
    public async Task UnwatchedFile_IsIgnored()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();

        await Touch(service, file);

        Assert.Empty(_events);
    }

    [Fact]
    public async Task SelfWrite_IsSuppressed_AndBecomesKnownHash()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.SetKnownHash(file, ContentHasher.Hash("v1"));

        service.RegisterSelfWrite(file, ContentHasher.Hash("ours"));
        _files[file] = "ours";
        await Touch(service, file);
        Assert.Empty(_events);

        // Duplicate event for our write: still nothing (it is the known hash now)
        await Touch(service, file);
        Assert.Empty(_events);

        // A real external edit afterwards is reported
        _files[file] = "theirs";
        await Touch(service, file);
        Assert.Equal(ContentHasher.Hash("theirs"), Assert.Single(_events).ContentHash);
    }

    [Fact]
    public async Task SelfWrite_IsConsumed_SoTheSameContentLaterCountsAgain()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.SetKnownHash(file, ContentHasher.Hash("v1"));

        service.RegisterSelfWrite(file, ContentHasher.Hash("ours"));
        _files[file] = "ours";
        await Touch(service, file);
        _files[file] = "theirs";
        await Touch(service, file);
        _files[file] = "ours"; // someone else writes our old content: the entry was consumed
        await Touch(service, file);

        Assert.Equal(new[] { "theirs", "ours" }.Select(ContentHasher.Hash), _events.Select(e => e.ContentHash));
    }

    [Fact]
    public async Task SelfWrite_AfterWindowExpiry_IsReported()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.SetKnownHash(file, ContentHasher.Hash("v1"));

        service.RegisterSelfWrite(file, ContentHasher.Hash("ours"));
        _now += ExternalFileWatchService.SelfWriteWindow + TimeSpan.FromSeconds(1);
        _files[file] = "ours";
        await Touch(service, file);

        Assert.Equal(ContentHasher.Hash("ours"), Assert.Single(_events).ContentHash);
    }

    [Fact]
    public async Task SelfWrite_WithinWindow_DifferentContent_IsReported()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.SetKnownHash(file, ContentHasher.Hash("v1"));

        service.RegisterSelfWrite(file, ContentHasher.Hash("ours"));
        _now += TimeSpan.FromSeconds(9);
        _files[file] = "someone else";
        await Touch(service, file);

        Assert.Single(_events);
    }

    [Fact]
    public async Task Deleted_IsReportedOnce()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.SetKnownHash(file, ContentHasher.Hash("v1"));

        _files.TryRemove(file, out _);
        await Touch(service, file);
        await Touch(service, file);

        var change = Assert.Single(_events);
        Assert.Equal(FileChangeKind.Deleted, change.Kind);
        Assert.Null(change.ContentHash);

        // Recreated: reported as a change again
        _files[file] = "back";
        await Touch(service, file);
        Assert.Equal(2, _events.Count);
        Assert.Equal(FileChangeKind.Changed, _events.Last().Kind);
    }

    [Fact]
    public async Task HandlerException_DoesNotStopLaterEvents()
    {
        var file = P("a.md");
        _files[file] = "v1";
        using var service = CreateFake();
        service.Changed += (_, _) => throw new InvalidOperationException("boom");
        service.WatchFiles(new[] { file });

        await Touch(service, file);
        _files[file] = "v2";
        await Touch(service, file);

        Assert.Equal(2, _events.Count);
    }

    #endregion

    #region Folder mode

    [Fact]
    public async Task Folder_IncludeFilter_And_ExcludedOutputDirectory()
    {
        var root = P("docs");
        var output = P("docs", "exports");
        var doc = P("docs", "sub", "a.md");
        var image = P("docs", "sub", "logo.png");
        var exported = P("docs", "exports", "a.md");
        _files[doc] = "x";
        _files[image] = "png";
        _files[exported] = "copy";

        using var service = CreateFake();
        Assert.True(service.WatchFolder(root, IsMarkdown, output));

        await Touch(service, image);
        await Touch(service, exported);
        await Touch(service, P("elsewhere", "b.md"));
        Assert.Empty(_events);

        await Touch(service, doc);
        Assert.Equal(doc, Assert.Single(_events).Path);
    }

    [Fact]
    public async Task Folder_SelfWriteAndDeleteRules_Apply()
    {
        var root = P("docs");
        var doc = P("docs", "a.md");
        _files[doc] = "v1";
        using var service = CreateFake();
        service.WatchFolder(root, IsMarkdown, excludeDirectory: null);
        service.SetKnownHash(doc, ContentHasher.Hash("v1"));

        service.RegisterSelfWrite(doc, ContentHasher.Hash("ours"));
        _files[doc] = "ours";
        await Touch(service, doc);
        Assert.Empty(_events);

        _files.TryRemove(doc, out _);
        service.NotifyRawChange(doc);
        await Task.Delay(Settle + Grace);
        await Touch(service, doc);

        Assert.Equal(FileChangeKind.Deleted, Assert.Single(_events).Kind);
    }

    [Fact]
    public async Task Folder_IncludeThatThrows_IsTreatedAsExcluded()
    {
        var doc = P("docs", "a.md");
        _files[doc] = "x";
        using var service = CreateFake();
        service.WatchFolder(P("docs"), _ => throw new InvalidOperationException(), null);

        await Touch(service, doc);

        Assert.Empty(_events);
    }

    [Fact]
    public async Task Folder_PrimesBaselines_FromExistingFiles()
    {
        var root = Path.Combine(_folder, "real");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        var doc = Path.Combine(root, "sub", "a.md");
        File.WriteAllText(doc, "same");

        using var service = new ExternalFileWatchService(Debounce, clock: () => _now, useFileSystemWatchers: false);
        service.Changed += (_, e) => _events.Enqueue(e);
        Assert.True(service.WatchFolder(root, IsMarkdown, null));

        await Touch(service, doc); // unchanged since WatchFolder
        Assert.Empty(_events);

        File.WriteAllText(doc, "edited");
        await Touch(service, doc);
        Assert.Equal(ContentHasher.Hash("edited"), Assert.Single(_events).ContentHash);
    }

    [Fact]
    public async Task Folder_OverflowRecovery_RehashesMatchingFiles()
    {
        var root = Path.Combine(_folder, "overflow");
        Directory.CreateDirectory(root);
        var changed = Path.Combine(root, "changed.md");
        var same = Path.Combine(root, "same.md");
        var deleted = Path.Combine(root, "deleted.md");
        File.WriteAllText(changed, "1");
        File.WriteAllText(same, "1");
        File.WriteAllText(deleted, "1");

        using var service = new ExternalFileWatchService(Debounce, clock: () => _now, useFileSystemWatchers: false);
        service.Changed += (_, e) => _events.Enqueue(e);
        service.WatchFolder(root, IsMarkdown, null);

        File.WriteAllText(changed, "2");
        File.Delete(deleted);
        service.OnFolderWatcherError(new InternalBufferOverflowException());
        await Task.Delay(Settle + FileChangeMonitor.DefaultDeleteGrace + Settle);

        Assert.Equal(2, _events.Count);
        Assert.Contains(_events, e => e.Path == changed && e.Kind == FileChangeKind.Changed);
        Assert.Contains(_events, e => e.Path == deleted && e.Kind == FileChangeKind.Deleted);
    }

    [Fact]
    public void WatchFolder_MissingFolder_ReturnsFalse()
    {
        using var service = new ExternalFileWatchService(Debounce);
        Assert.False(service.WatchFolder(Path.Combine(_folder, "nope"), IsMarkdown, null));
        Assert.Null(service.WatchedFolder);
    }

    [Fact]
    public async Task Dispose_StopsEvents()
    {
        var file = P("a.md");
        _files[file] = "v1";
        var service = CreateFake();
        service.WatchFiles(new[] { file });
        service.NotifyRawChange(file);
        service.Dispose();

        await Task.Delay(Settle);

        Assert.Empty(_events);
        service.NotifyRawChange(file); // no throw after dispose
    }

    #endregion

    #region Real file system

    [Fact]
    public async Task RealRecursiveWatcher_ReportsNestedEdit_NotOutputFolder()
    {
        var root = Path.Combine(_folder, "watched");
        var nested = Path.Combine(root, "a", "b");
        var output = Path.Combine(root, "out");
        Directory.CreateDirectory(nested);
        Directory.CreateDirectory(output);
        var doc = Path.Combine(nested, "deep.md");
        File.WriteAllText(doc, "before");

        using var service = new ExternalFileWatchService(TimeSpan.FromMilliseconds(100));
        service.Changed += (_, e) => _events.Enqueue(e);
        Assert.True(service.WatchFolder(root, IsMarkdown, output));

        File.WriteAllText(Path.Combine(output, "deep.md"), "export");
        File.WriteAllText(Path.Combine(nested, "notes.txt"), "ignored");
        File.WriteAllText(doc, "after");

        // Generous: inotify on Linux / CI machines can be slow to deliver
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (_events.IsEmpty && DateTime.UtcNow < deadline) await Task.Delay(50);
        await Task.Delay(500);

        Assert.NotEmpty(_events);
        Assert.All(_events, e => Assert.Equal(Path.GetFullPath(doc), e.Path));
        Assert.Single(_events);
        Assert.Equal(ContentHasher.Hash("after"), _events.Single().ContentHash);
    }

    #endregion
}
