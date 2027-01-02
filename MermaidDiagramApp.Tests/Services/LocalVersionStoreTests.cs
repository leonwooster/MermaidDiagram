using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

internal sealed class ManualTimeProvider : TimeProvider
{
    public ManualTimeProvider(DateTimeOffset now) => Now = now;
    public DateTimeOffset Now { get; set; }
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

public sealed class LocalVersionStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "LocalVersionStoreTests", Guid.NewGuid().ToString("N"));
    private readonly string _doc;
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero));

    public LocalVersionStoreTests()
    {
        Directory.CreateDirectory(_root);
        _doc = Path.Combine(_root, "docs", "flow.md");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private LocalVersionStore Store(LocalVersionRetention? retention = null) => new(Path.Combine(_root, LocalVersionStore.FolderName), _clock, retention);

    [Fact]
    public void Capture_Dedupes_ListsNewestFirst_AndReads()
    {
        var store = Store();
        var v1 = store.Capture(_doc, "graph TD\n A", LocalVersionReason.Save);
        Assert.NotNull(v1);
        Assert.Null(store.Capture(_doc, "graph TD\n A", LocalVersionReason.Save)); // same as newest
        _clock.Advance(TimeSpan.FromSeconds(5));
        var v2 = store.Capture(_doc, "graph TD\n A --> B", LocalVersionReason.BeforeAutoFix, "before fix");
        _clock.Advance(TimeSpan.FromSeconds(5));
        var v3 = store.Capture(_doc, "graph TD\n A", LocalVersionReason.Manual); // equals v1 but not newest

        var list = store.List(_doc);
        Assert.Equal(new[] { v3!.Id, v2!.Id, v1!.Id }, list.Select(e => e.Id));
        Assert.Equal(LocalVersionReason.BeforeAutoFix, list[1].Reason);
        Assert.Equal("before fix", list[1].Label);
        Assert.Equal("graph TD\n A --> B", store.Read(_doc, v2.Id));
        Assert.Matches(@"^20270102T100005000Z-[0-9a-f]{12}$", v2.Id);
        Assert.Equal(64, v2.Sha256.Length);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount("graph TD\n A --> B"), v2.Bytes);
        Assert.Equal(LocalVersionStore.GetFileKey(_doc), v2.FileKey);
    }

    [Fact]
    public void Layout_IndexJsonAndTextFiles_NoTempFilesLeft()
    {
        var store = Store();
        var e = store.Capture(_doc, "x", LocalVersionReason.Save)!;
        var folder = Path.Combine(_root, LocalVersionStore.FolderName, e.FileKey);
        Assert.True(File.Exists(Path.Combine(folder, "index.json")));
        Assert.True(File.Exists(Path.Combine(folder, e.Id + ".txt")));
        Assert.Empty(Directory.EnumerateFiles(folder, "*.tmp"));
        var json = File.ReadAllText(Path.Combine(folder, "index.json"));
        Assert.Contains("\"v\": 1", json);
        Assert.Contains("\"path\": ", json);
        Assert.DoesNotContain("\r", json);
    }

    [Fact]
    public void SameMillisecond_DifferentText_GetsSuffix()
    {
        var store = Store();
        var a = store.Capture(_doc, "a", LocalVersionReason.Save)!;
        var b = store.Capture(_doc, "b", LocalVersionReason.Save)!;
        Assert.NotEqual(a.Id, b.Id);
        Assert.True(LocalVersionStore.IsValidId(b.Id));
        Assert.Equal(2, store.List(_doc).Count);
    }

    [Fact]
    public void Delete_AndInvalidIds()
    {
        var store = Store();
        var e = store.Capture(_doc, "a", LocalVersionReason.Save)!;
        Assert.Null(store.Read(_doc, "../../etc/passwd"));
        Assert.False(store.Delete(_doc, "..\\index"));
        Assert.True(store.Delete(_doc, e.Id));
        Assert.False(store.Delete(_doc, e.Id));
        Assert.Empty(store.List(_doc));
        Assert.Null(store.Read(_doc, e.Id));
    }

    [Fact]
    public void CountLimit_AppliesOnCapture()
    {
        var store = Store(new LocalVersionRetention(MaxPerFile: 3));
        for (var i = 0; i < 5; i++)
        {
            store.Capture(_doc, "v" + i, LocalVersionReason.Save);
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        var list = store.List(_doc);
        Assert.Equal(3, list.Count);
        Assert.Equal("v4", store.Read(_doc, list[0].Id));
        Assert.Equal("v2", store.Read(_doc, list[2].Id));
        var folder = Path.Combine(_root, LocalVersionStore.FolderName, list[0].FileKey);
        Assert.Equal(3, Directory.EnumerateFiles(folder, "*.txt").Count());
    }

    [Fact]
    public void Prune_ByAge_KeepsNewest()
    {
        var store = Store(new LocalVersionRetention(MaxPerFile: 50, MaxAgeDays: 10));
        store.Capture(_doc, "old1", LocalVersionReason.Save);
        _clock.Advance(TimeSpan.FromDays(1));
        store.Capture(_doc, "old2", LocalVersionReason.Save);
        var other = Path.Combine(_root, "other.mmd");
        store.Capture(other, "lonely", LocalVersionReason.Save);
        _clock.Advance(TimeSpan.FromDays(30));
        store.Capture(_doc, "fresh", LocalVersionReason.Save);

        Assert.Equal(2, store.Prune());
        Assert.Equal(new[] { "fresh" }, store.List(_doc).Select(e => store.Read(_doc, e.Id)));
        Assert.Single(store.List(other)); // newest always kept
    }

    [Fact]
    public void Prune_ByTotalBytes_RemovesGloballyOldest()
    {
        var store = Store(new LocalVersionRetention(MaxPerFile: 50, MaxAgeDays: 1000, MaxTotalBytes: 25));
        var other = Path.Combine(_root, "b.mmd");
        store.Capture(_doc, new string('a', 10), LocalVersionReason.Save);
        _clock.Advance(TimeSpan.FromSeconds(1));
        store.Capture(other, new string('b', 10), LocalVersionReason.Save);
        _clock.Advance(TimeSpan.FromSeconds(1));
        store.Capture(_doc, new string('c', 10), LocalVersionReason.Save);
        _clock.Advance(TimeSpan.FromSeconds(1));
        store.Capture(other, new string('d', 10), LocalVersionReason.Save);

        Assert.Equal(2, store.Prune());
        Assert.Equal(new string('c', 10), store.Read(_doc, store.List(_doc).Single().Id));
        Assert.Equal(new string('d', 10), store.Read(other, store.List(other).Single().Id));
    }

    [Fact]
    public void CorruptIndex_IsRenamed_AndRebuiltFromFileNames()
    {
        var store = Store();
        var a = store.Capture(_doc, "alpha", LocalVersionReason.Manual)!;
        _clock.Advance(TimeSpan.FromSeconds(1));
        var b = store.Capture(_doc, "beta", LocalVersionReason.Save)!;
        var folder = Path.Combine(_root, LocalVersionStore.FolderName, a.FileKey);
        File.WriteAllText(Path.Combine(folder, "index.json"), "{ not json");

        var list = Store().List(_doc);
        Assert.Equal(new[] { b.Id, a.Id }, list.Select(e => e.Id));
        Assert.Equal(b.Sha256, list[0].Sha256);
        Assert.Single(Directory.EnumerateFiles(folder, "index.json.bad-*"));
        Assert.Contains("\"entries\"", File.ReadAllText(Path.Combine(folder, "index.json")));
    }

    [Fact]
    public void FileKey_IsStable_AndCaseFoldsOnlyWhenAsked()
    {
        var path = Path.Combine(_root, "Docs", "Flow.md");
        Assert.Equal(LocalVersionStore.GetFileKey(path), LocalVersionStore.GetFileKey(path));
        Assert.Equal(16, LocalVersionStore.GetFileKey(path).Length);
        Assert.Matches("^[0-9a-f]{16}$", LocalVersionStore.GetFileKey(path));
        Assert.Equal(LocalVersionStore.GetFileKey(path, caseInsensitive: true), LocalVersionStore.GetFileKey(path.ToUpperInvariant(), caseInsensitive: true));
        Assert.NotEqual(LocalVersionStore.GetFileKey(path, caseInsensitive: false), LocalVersionStore.GetFileKey(path.ToUpperInvariant(), caseInsensitive: false));
        Assert.Equal(LocalVersionStore.GetFileKey(path), LocalVersionStore.GetFileKey(Path.Combine(_root, "Docs", ".", "Flow.md")));
    }

    [Fact]
    public void Clear_RemovesEverything_AndLabelsAreCleaned()
    {
        var store = Store();
        var e = store.Capture(_doc, "a", LocalVersionReason.Save, "line1\nline2\t" + new string('x', 500))!;
        Assert.DoesNotContain("\n", e.Label);
        Assert.Equal(LocalVersionStore.MaxLabelLength, e.Label!.Length);
        Assert.Equal(1, store.Clear(_doc));
        Assert.Empty(store.List(_doc));
    }
}
