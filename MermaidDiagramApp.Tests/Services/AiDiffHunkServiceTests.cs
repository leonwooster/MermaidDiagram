using FsCheck.Xunit;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp.Tests.Services;

public class AiDiffHunkServiceTests
{
    private const string Original = "a\nb\nc\nd\ne\nf\ng\nh\ni\nj";
    private const string Proposed = "a\nB\nc\nd\ne\nf\ng\nh\nI\nj\nk";

    private static HashSet<int> Ids(params int[] ids) => new(ids);

    [Fact]
    public void Split_FarApartChanges_AreSeparateHunks()
    {
        var hunks = AiDiffHunkService.Split(Original, Proposed);
        Assert.Equal(2, hunks.Count);

        Assert.Equal(0, hunks[0].Id);
        Assert.Equal(2, hunks[0].OriginalStart);
        Assert.Equal(1, hunks[0].OriginalCount);
        Assert.Equal(new[] { "b" }, hunks[0].Removed);
        Assert.Equal(new[] { "B" }, hunks[0].Added);
        Assert.Equal(2, hunks[0].ProposedStart);

        Assert.Equal(1, hunks[1].Id);
        Assert.Equal(9, hunks[1].OriginalStart);
        Assert.Equal(new[] { "i", "j" }, hunks[1].Removed);
        Assert.Equal(new[] { "I", "j", "k" }, hunks[1].Added);
    }

    [Fact]
    public void Split_Context_IsTwoLinesEachSide()
    {
        var hunks = AiDiffHunkService.Split(Original, Proposed);
        Assert.Equal(new[] { "a" }, hunks[0].ContextBefore);
        Assert.Equal(new[] { "c", "d" }, hunks[0].ContextAfter);
        Assert.Equal(new[] { "g", "h" }, hunks[1].ContextBefore);
    }

    [Theory]
    [InlineData("a\nb\nc\nd\ne\nf\ng", "A\nb\nc\nd\ne\nF\ng", 1)] // gap of 4 → merged
    [InlineData("a\nb\nc\nd\ne\nf\ng\nh", "A\nb\nc\nd\ne\nf\nG\nh", 2)] // gap of 5 → separate
    [InlineData("a\nb", "a\nb", 0)]
    public void Split_MergesWhenContextsWouldOverlap(string original, string proposed, int expected)
    {
        Assert.Equal(expected, AiDiffHunkService.Split(original, proposed).Count);
    }

    [Fact]
    public void Split_MergedHunk_IncludesTheUnchangedLinesBetween()
    {
        var hunk = Assert.Single(AiDiffHunkService.Split("a\nb\nc\nd", "A\nb\nc\nD"));
        Assert.Equal(new[] { "a", "b", "c", "d" }, hunk.Removed);
        Assert.Equal(new[] { "A", "b", "c", "D" }, hunk.Added);
        Assert.Equal(1, hunk.OriginalStart);
        Assert.Equal(4, hunk.OriginalCount);
    }

    [Fact]
    public void Split_PureInsertion_AtEnd_StartsAfterLastLine()
    {
        var hunk = Assert.Single(AiDiffHunkService.Split("a\nb", "a\nb\nc"));
        Assert.Equal(3, hunk.OriginalStart);
        Assert.Equal(0, hunk.OriginalCount);
        Assert.Equal(new[] { "c" }, hunk.Added);
    }

    [Fact]
    public void Split_FromEmptyOriginal_IsOneInsertion()
    {
        var hunk = Assert.Single(AiDiffHunkService.Split("", "flowchart TD\n  A-->B"));
        Assert.Equal(1, hunk.OriginalStart);
        Assert.Equal(0, hunk.OriginalCount);
        Assert.Equal("flowchart TD\n  A-->B", AiDiffHunkService.ApplyAll("", new[] { hunk }));
    }

    [Fact]
    public void Split_IgnoresLineEndingDifferences()
    {
        Assert.Empty(AiDiffHunkService.Split("a\r\nb\r\n", "a\nb"));
    }

    [Fact]
    public void Apply_All_GivesProposed_None_GivesOriginal()
    {
        var hunks = AiDiffHunkService.Split(Original, Proposed);
        Assert.Equal(Proposed, AiDiffHunkService.Apply(Original, hunks, Ids(0, 1)));
        Assert.Equal(Original, AiDiffHunkService.Apply(Original, hunks, Ids()));
        Assert.Equal(Original, AiDiffHunkService.Apply(Original, hunks, null));
    }

    [Fact]
    public void Apply_Subset_AppliesOnlyThoseHunks()
    {
        var hunks = AiDiffHunkService.Split(Original, Proposed);
        Assert.Equal("a\nB\nc\nd\ne\nf\ng\nh\ni\nj", AiDiffHunkService.Apply(Original, hunks, Ids(0)));
        Assert.Equal("a\nb\nc\nd\ne\nf\ng\nh\nI\nj\nk", AiDiffHunkService.Apply(Original, hunks, Ids(1)));
    }

    [Fact]
    public void Apply_KeepsCrLfAndFinalNewlineOfOriginal()
    {
        const string original = "a\r\nb\r\nc\r\n";
        var hunks = AiDiffHunkService.Split(original, "a\nX\nc\nd");
        Assert.Equal("a\r\nX\r\nc\r\nd\r\n", AiDiffHunkService.ApplyAll(original, hunks));
        Assert.Equal(original, AiDiffHunkService.Apply(original, hunks, Ids()));
    }

    [Fact]
    public void Apply_DeletingLastLine_KeepsNoTrailingNewline()
    {
        var hunks = AiDiffHunkService.Split("a\nb\nc", "a\nb");
        Assert.Equal("a\nb", AiDiffHunkService.ApplyAll("a\nb\nc", hunks));
    }

    [Fact]
    public void Apply_UnknownIds_AndForeignHunks_AreIgnored()
    {
        var hunks = AiDiffHunkService.Split(Original, Proposed);
        Assert.Equal(Original, AiDiffHunkService.Apply(Original, hunks, Ids(42)));
        var foreign = AiDiffHunkService.Split("zzz\nyyy", "zzz\nYYY");
        Assert.Equal(Original, AiDiffHunkService.ApplyAll(Original, foreign));
    }

    [Fact]
    public void Apply_OverlappingOrOutOfRangeHunks_AreSkipped()
    {
        var bad = new[]
        {
            new AiDiffHunk(0, 50, 1, new[] { "x" }, new[] { "y" }),
            new AiDiffHunk(1, 1, -1, Array.Empty<string>(), new[] { "y" }),
        };
        Assert.Equal("a\nb", AiDiffHunkService.ApplyAll("a\nb", bad));
    }

    [Fact]
    public void Apply_NullInputs_AreSafe()
    {
        Assert.Equal(string.Empty, AiDiffHunkService.Apply(null, null, null));
        Assert.Empty(AiDiffHunkService.Split(null, null));
    }

    [Fact]
    public void Hunk_LinesMatchDiffKinds()
    {
        var hunk = AiDiffHunkService.Split(Original, Proposed)[0];
        Assert.Equal(new[] { DiffLineKind.Removed, DiffLineKind.Added }, hunk.Lines.Select(l => l.Kind));
    }

    // ---- AiDiffHunkItem ----

    [Fact]
    public void Item_IsAccepted_RaisesPropertyChanged_OnlyOnChange()
    {
        var item = new AiDiffHunkItem(AiDiffHunkService.Split(Original, Proposed)[1]);
        var raised = new List<string?>();
        item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.True(item.IsAccepted);
        item.IsAccepted = true;
        item.IsAccepted = false;
        item.IsAccepted = false;
        Assert.Equal(new[] { nameof(AiDiffHunkItem.IsAccepted) }, raised);
    }

    [Fact]
    public void Item_DisplayTexts_ArePreformatted()
    {
        var item = new AiDiffHunkItem(AiDiffHunkService.Split(Original, Proposed)[1], isAccepted: false);
        Assert.False(item.IsAccepted);
        Assert.Equal("Change 2 · line 9", item.HeaderText);
        Assert.Equal("+2 −1", item.CountsText);
        Assert.Equal("- i", item.RemovedText);
        Assert.Equal("+ I\n+ k", item.AddedText);
        Assert.Equal(item.Hunk.Lines.Count, item.Rows.Count);
        Assert.Contains("2 added, 1 removed", item.AccessibleName);
    }

    [Fact]
    public void Item_AcceptedIds_FeedApply()
    {
        var hunks = AiDiffHunkService.Split(Original, Proposed);
        var items = hunks.Select(h => new AiDiffHunkItem(h)).ToList();
        items[1].IsAccepted = false;
        Assert.Equal("a\nB\nc\nd\ne\nf\ng\nh\ni\nj", AiDiffHunkService.Apply(Original, hunks, AiDiffHunkItem.AcceptedIds(items)));
        Assert.Empty(AiDiffHunkItem.AcceptedIds(null));
    }

    // ---- Properties ----

    private static string RandomText(Random random, string[] pool)
    {
        var count = random.Next(0, 12);
        return string.Join("\n", Enumerable.Range(0, count).Select(_ => pool[random.Next(pool.Length)]));
    }

    [Property(MaxTest = 300)]
    public bool Property_ApplyAll_IsProposed_ApplyNone_IsOriginal(int seed)
    {
        var random = new Random(seed);
        var pool = new[] { "flowchart TD", "A-->B", "B-->C", "", "  end", "subgraph x", "C-->D", "%% c" };
        var original = RandomText(random, pool);
        var proposed = RandomText(random, pool);
        // Same final-newline state is part of the contract (a trailing "" line reads as a final newline).
        if (original.EndsWith('\n') || proposed.EndsWith('\n')) return true;
        var hunks = AiDiffHunkService.Split(original, proposed);
        var all = new HashSet<int>(hunks.Select(h => h.Id));
        var okAll = AiDiffHunkService.Apply(original, hunks, all) == proposed || (original.Length == 0 && proposed.Length == 0);
        var okNone = AiDiffHunkService.Apply(original, hunks, new HashSet<int>()) == original;
        return okAll && okNone;
    }

    [Property(MaxTest = 300)]
    public bool Property_AnySubset_EqualsSequentialLineEdit(int seed)
    {
        var random = new Random(seed);
        var pool = new[] { "a", "b", "c", "d", "" };
        var original = RandomText(random, pool);
        var proposed = RandomText(random, pool);
        if (original.EndsWith('\n') || proposed.EndsWith('\n')) return true;
        var hunks = AiDiffHunkService.Split(original, proposed);
        var subset = new HashSet<int>(hunks.Where(_ => random.Next(2) == 0).Select(h => h.Id));

        // Reference: replace the original line ranges of the accepted hunks (right to left).
        var lines = original.Length == 0 ? new List<string>() : original.Split('\n').ToList();
        foreach (var hunk in hunks.Where(h => subset.Contains(h.Id)).OrderByDescending(h => h.OriginalStart))
        {
            lines.RemoveRange(hunk.OriginalStart - 1, hunk.OriginalCount);
            lines.InsertRange(hunk.OriginalStart - 1, hunk.Added);
        }
        var expected = string.Join("\n", lines);
        return AiDiffHunkService.Apply(original, hunks, subset) == expected || (subset.Count == 0 && expected == original);
    }

    [Property(MaxTest = 200)]
    public bool Property_ApplyNone_IsExact_ForArbitraryStrings(string? original, string? proposed)
    {
        var o = original ?? string.Empty;
        var hunks = AiDiffHunkService.Split(o, proposed);
        return AiDiffHunkService.Apply(o, hunks, new HashSet<int>()) == o;
    }

    [Property(MaxTest = 200)]
    public bool Property_ApplyAll_MatchesProposed_ModuloLineEndings(string? original, string? proposed)
    {
        static string Norm(string? s) => MarkdownDiffService.ComputeDiff(s, s).Lines.Select(l => l.Text).Aggregate(string.Empty, (a, l) => a + l + "\n");
        var hunks = AiDiffHunkService.Split(original, proposed);
        return Norm(AiDiffHunkService.ApplyAll(original, hunks)) == Norm(proposed);
    }
}
