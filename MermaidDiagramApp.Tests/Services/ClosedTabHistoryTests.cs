using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for ClosedTabHistory (Reopen Closed Tab, Ctrl+Shift+T): file tabs only, newest first,
/// path de-duplication, capacity, skipping missing files, session snapshot / load.
/// </summary>
public sealed class ClosedTabHistoryTests
{
    private static TabState Tab(string path, int firstLine = 0, double editorScroll = 0, double scrollX = 0, double scrollY = 0) => new()
    {
        FilePath = path,
        EditorFirstLine = firstLine,
        EditorVerticalScroll = editorScroll,
        ScrollLeft = scrollX,
        ScrollTop = scrollY
    };

    [Fact]
    public void Push_UntitledTab_IsNotRecorded()
    {
        var history = new ClosedTabHistory();

        Assert.False(history.Push(new TabState(), 0));
        Assert.True(history.IsEmpty);
        Assert.Null(history.Peek());
    }

    [Fact]
    public void Push_FileTab_RecordsIndexAndScrollPositions()
    {
        var history = new ClosedTabHistory();

        Assert.True(history.Push(Tab(@"C:\docs\a.md", 12, 48.5, 3, 120), 2));

        var entry = Assert.Single(history.Snapshot());
        Assert.Equal(@"C:\docs\a.md", entry.FilePath);
        Assert.Equal(2, entry.Index);
        Assert.Equal(12, entry.EditorFirstLine);
        Assert.Equal(48.5, entry.EditorVerticalScroll);
        Assert.Equal(3, entry.PreviewScrollX);
        Assert.Equal(120, entry.PreviewScrollY);
    }

    [Fact]
    public void Push_SamePathTwice_KeepsOnlyTheNewestEntry()
    {
        var history = new ClosedTabHistory();
        history.Push(Tab(@"C:\a.md"), 0);
        history.Push(Tab(@"C:\b.md"), 1);
        history.Push(Tab(@"c:\A.MD", 5), 3);

        Assert.Equal(2, history.Count);
        Assert.Equal(@"c:\A.MD", history.Peek()!.FilePath);
        Assert.Equal(new[] { @"c:\A.MD", @"C:\b.md" }, history.Snapshot().Select(e => e.FilePath));
    }

    [Fact]
    public void Push_BeyondCapacity_DropsTheOldest()
    {
        var history = new ClosedTabHistory();
        for (var i = 0; i < 25; i++) history.Push(Tab($@"C:\f{i}.md"), i);

        Assert.Equal(ClosedTabHistory.DefaultCapacity, history.Count);
        var all = history.Snapshot(100);
        Assert.Equal(@"C:\f24.md", all[0].FilePath);
        Assert.Equal(@"C:\f5.md", all[^1].FilePath);
    }

    [Fact]
    public void Push_SanitisesNegativeAndNonFiniteValues()
    {
        var history = new ClosedTabHistory();
        history.Push(new ClosedTabEntry(@"C:\a.md", -3, -1, double.NaN, double.PositiveInfinity, -5));

        var entry = history.Peek()!;
        Assert.Equal(0, entry.Index);
        Assert.Equal(0, entry.EditorFirstLine);
        Assert.Equal(0, entry.EditorVerticalScroll);
        Assert.Equal(0, entry.PreviewScrollX);
        Assert.Equal(0, entry.PreviewScrollY);
    }

    [Fact]
    public void TryPopReopenable_ReturnsNewestReadableEntry()
    {
        var history = new ClosedTabHistory();
        history.Push(Tab(@"C:\a.md"), 0);
        history.Push(Tab(@"C:\b.md"), 1);

        Assert.True(history.TryPopReopenable(_ => true, out var entry, out var dropped));
        Assert.Equal(@"C:\b.md", entry.FilePath);
        Assert.Empty(dropped);
        Assert.Equal(1, history.Count);
    }

    [Fact]
    public void TryPopReopenable_DropsMissingFilesOnTheWay()
    {
        var history = new ClosedTabHistory();
        history.Push(Tab(@"C:\keep.md"), 0);
        history.Push(Tab(@"C:\gone1.md"), 1);
        history.Push(Tab(@"C:\gone2.md"), 2);

        Assert.True(history.TryPopReopenable(path => path.Contains("keep"), out var entry, out var dropped));

        Assert.Equal(@"C:\keep.md", entry.FilePath);
        Assert.Equal(new[] { @"C:\gone2.md", @"C:\gone1.md" }, dropped);
        Assert.True(history.IsEmpty);
    }

    [Fact]
    public void TryPopReopenable_AllMissing_ReturnsFalseAndEmptiesHistory()
    {
        var history = new ClosedTabHistory();
        history.Push(Tab(@"C:\a.md"), 0);
        history.Push(Tab(@"C:\b.md"), 0);

        Assert.False(history.TryPopReopenable(_ => false, out _, out var dropped));
        Assert.Equal(2, dropped.Count);
        Assert.True(history.IsEmpty);
    }

    [Fact]
    public void TryPopReopenable_ThrowingCheck_CountsAsMissing()
    {
        var history = new ClosedTabHistory();
        history.Push(Tab(@"C:\a.md"), 0);

        Assert.False(history.TryPopReopenable(_ => throw new IOException("boom"), out _, out var dropped));
        Assert.Single(dropped);
    }

    [Fact]
    public void TryPopReopenable_EmptyHistory_ReturnsFalse()
    {
        var history = new ClosedTabHistory();
        var raised = 0;
        history.Changed += (_, _) => raised++;

        Assert.False(history.TryPopReopenable(_ => true, out _, out var dropped));
        Assert.Empty(dropped);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Snapshot_DefaultsToTenNewestEntries()
    {
        var history = new ClosedTabHistory();
        for (var i = 0; i < 15; i++) history.Push(Tab($@"C:\f{i}.md"), i);

        var snapshot = history.Snapshot();
        Assert.Equal(10, snapshot.Count);
        Assert.Equal(@"C:\f14.md", snapshot[0].FilePath);
        Assert.Empty(history.Snapshot(0));
        Assert.Empty(history.Snapshot(-1));
    }

    [Fact]
    public void Load_SkipsInvalidAndDuplicateEntries_KeepsOrder()
    {
        var history = new ClosedTabHistory(capacity: 3);
        history.Push(Tab(@"C:\old.md"), 0);

        history.Load(new[]
        {
            new ClosedTabEntry(@"C:\a.md", 1),
            new ClosedTabEntry("", 2),
            null!,
            new ClosedTabEntry(@"C:\A.md", 3),
            new ClosedTabEntry(@"C:\b.md", 4),
            new ClosedTabEntry(@"C:\c.md", 5),
            new ClosedTabEntry(@"C:\d.md", 6)
        });

        Assert.Equal(new[] { @"C:\a.md", @"C:\b.md", @"C:\c.md" }, history.Snapshot().Select(e => e.FilePath));
        Assert.Equal(1, history.Peek()!.Index);
    }

    [Fact]
    public void Load_Null_ClearsHistory()
    {
        var history = new ClosedTabHistory();
        history.Push(Tab(@"C:\a.md"), 0);

        history.Load(null);

        Assert.True(history.IsEmpty);
    }

    [Fact]
    public void Changed_IsRaisedForPushPopRemoveClear()
    {
        var history = new ClosedTabHistory();
        var raised = 0;
        history.Changed += (_, _) => raised++;

        history.Push(Tab(@"C:\a.md"), 0);
        history.Push(Tab(@"C:\b.md"), 0);
        history.TryPopReopenable(_ => true, out _, out _);
        history.Remove(@"C:\a.md");
        history.Push(Tab(@"C:\c.md"), 0);
        history.Clear();
        history.Clear(); // already empty: no event

        Assert.Equal(6, raised);
    }

    [Fact]
    public void Remove_UnknownPath_ReturnsFalse()
    {
        var history = new ClosedTabHistory();
        history.Push(Tab(@"C:\a.md"), 0);

        Assert.False(history.Remove(@"C:\x.md"));
        Assert.False(history.Remove(""));
        Assert.True(history.Remove(@"c:\a.md"));
    }

    [Theory]
    [InlineData(2, 5, 2)]
    [InlineData(7, 3, 3)]
    [InlineData(0, 0, 0)]
    [InlineData(4, 0, 0)]
    public void GetReinsertIndex_ClampsToTabCount(int savedIndex, int tabCount, int expected)
    {
        Assert.Equal(expected, ClosedTabHistory.GetReinsertIndex(new ClosedTabEntry(@"C:\a.md", savedIndex), tabCount));
    }

    [Fact]
    public void DescribeDropped_SingleAndMultiple()
    {
        Assert.Null(ClosedTabHistory.DescribeDropped(Array.Empty<string>()));
        Assert.Contains("old.md", ClosedTabHistory.DescribeDropped(new[] { @"C:\docs\old.md" }));
        Assert.Contains("no longer exists", ClosedTabHistory.DescribeDropped(new[] { @"C:\docs\old.md" }));
        Assert.StartsWith("2 ", ClosedTabHistory.DescribeDropped(new[] { @"C:\a.md", @"C:\b.md" }));
        Assert.Equal("No closed tabs to reopen", ClosedTabHistory.NothingToReopenMessage);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ClosedTabHistory(0));
    }
}
