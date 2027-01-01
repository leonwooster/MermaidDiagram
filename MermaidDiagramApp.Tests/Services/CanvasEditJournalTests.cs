using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 <see cref="CanvasEditJournal"/> (C12): per-tab forward / inverse edits, expected-lines guard (a mismatch
/// clears that tab only), redo cleared by a new record, 100-entry cap, tab removal, pure insert / delete widening.
/// </summary>
public class CanvasEditJournalTests
{
    private const string Text = "graph TD\n  A --> B\n  B --> C";

    private static string[] L(string text) => MarkdownFenceScanner.SplitLines(text);

    private static string ApplyEdit(string text, SourceEdit edit)
    {
        Assert.True(MermaidSourceEditService.TryApply(text, edit, out var result));
        return result;
    }

    /// <summary>A real canvas edit (rename) on <paramref name="text"/>.</summary>
    private static SourceEdit Rename(string text, string id, string label) =>
        MermaidLabelEditService.RenameLabel(text, 0, CanvasLabelTarget.ForNode(id), label).Edit!;

    [Fact]
    public void RecordUndoRedo_RoundTrips()
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        var after = ApplyEdit(Text, edit);
        Assert.True(journal.Record("t1", edit, L(Text)));
        Assert.True(journal.CanUndo("t1"));
        Assert.False(journal.CanRedo("t1"));

        Assert.True(journal.TryUndo("t1", L(after), out var undo));
        var undone = ApplyEdit(after, undo!);
        Assert.Equal(Text, undone);
        Assert.True(journal.CanRedo("t1"));

        Assert.True(journal.TryRedo("t1", L(undone), out var redo));
        Assert.Equal(after, ApplyEdit(undone, redo!));
        Assert.Equal(1, journal.UndoCount("t1"));
        Assert.Equal(0, journal.RedoCount("t1"));
    }

    [Fact]
    public void InverseExpectsTheNewLines()
    {
        var journal = new CanvasEditJournal();
        var edit = new SourceEdit(2, 1, new[] { "  A --> X", "  X --> B" }, new[] { "  A --> B" });
        journal.Record("t", edit, L(Text));
        var after = ApplyEdit(Text, edit);
        Assert.True(journal.TryUndo("t", L(after), out var undo));
        Assert.Equal(new[] { "  A --> X", "  X --> B" }, undo!.ExpectedOldLines);
        Assert.Equal(new[] { "  A --> B" }, undo.NewLines);
        Assert.Equal(2, undo.RemoveLineCount);
    }

    [Fact]
    public void MultipleSteps_UndoInReverseOrder()
    {
        var journal = new CanvasEditJournal();
        var t0 = Text;
        var e1 = Rename(t0, "A", "One");
        var t1 = ApplyEdit(t0, e1);
        journal.Record("tab", e1, L(t0));
        var e2 = MermaidCanvasEditService.AddNode(t1, 0, "New", CanvasNodeShape.Rect).Edit!;
        var t2 = ApplyEdit(t1, e2);
        journal.Record("tab", e2, L(t1));
        var e3 = MermaidCanvasEditService.DeleteEdge(t2, 0, "B", "C").Edit!;
        var t3 = ApplyEdit(t2, e3);
        journal.Record("tab", e3, L(t2));

        var current = t3;
        foreach (var expected in new[] { t2, t1, t0 })
        {
            Assert.True(journal.TryUndo("tab", L(current), out var undo));
            current = ApplyEdit(current, undo!);
            Assert.Equal(expected, current);
        }
        Assert.False(journal.TryUndo("tab", L(current), out var none));
        Assert.Null(none);
        foreach (var expected in new[] { t1, t2, t3 })
        {
            Assert.True(journal.TryRedo("tab", L(current), out var redo));
            current = ApplyEdit(current, redo!);
            Assert.Equal(expected, current);
        }
    }

    [Fact]
    public void Mismatch_ClearsThatTabOnly()
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        journal.Record("t1", edit, L(Text));
        journal.Record("t2", edit, L(Text));
        // the user typed in t1: the edited line no longer matches
        Assert.False(journal.TryUndo("t1", L("graph TD\n  typed\n  B --> C"), out var undo));
        Assert.Null(undo);
        Assert.False(journal.CanUndo("t1"));
        Assert.True(journal.CanUndo("t2"));
        Assert.Equal(1, journal.TabCount);
    }

    [Fact]
    public void RedoMismatch_ClearsTab()
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        var after = ApplyEdit(Text, edit);
        journal.Record("t", edit, L(Text));
        journal.TryUndo("t", L(after), out _);
        Assert.False(journal.TryRedo("t", L("graph TD\n  other\n  B --> C"), out _));
        Assert.False(journal.CanRedo("t"));
        Assert.False(journal.CanUndo("t"));
    }

    [Fact]
    public void NewRecord_ClearsRedo()
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        var after = ApplyEdit(Text, edit);
        journal.Record("t", edit, L(Text));
        journal.TryUndo("t", L(after), out _);
        Assert.True(journal.CanRedo("t"));
        journal.Record("t", Rename(Text, "B", "Bee"), L(Text));
        Assert.False(journal.CanRedo("t"));
    }

    [Fact]
    public void Cap_100PerTab_DropsOldest()
    {
        var journal = new CanvasEditJournal();
        var text = Text;
        for (var i = 0; i < 130; i++)
        {
            var edit = Rename(text, "A", "L" + i);
            Assert.True(journal.Record("t", edit, L(text)));
            text = ApplyEdit(text, edit);
        }
        Assert.Equal(CanvasEditJournal.MaxEntriesPerTab, journal.UndoCount("t"));
        var undone = 0;
        while (journal.TryUndo("t", L(text), out var undo))
        {
            text = ApplyEdit(text, undo!);
            undone++;
        }
        Assert.Equal(100, undone);
        Assert.Contains("A[L29]", text);
    }

    [Fact]
    public void RemoveTab_And_Clear()
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        journal.Record("a", edit, L(Text));
        journal.Record("b", edit, L(Text));
        journal.RemoveTab("a");
        Assert.False(journal.CanUndo("a"));
        journal.Clear("b");
        Assert.Equal(0, journal.TabCount);
        journal.RemoveTab("missing");
        journal.RemoveTab(null!);
    }

    [Fact]
    public void Record_RejectsMismatchAndBadInput()
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        Assert.False(journal.Record("t", edit, L("graph TD\n  Q\n  R")));
        Assert.False(journal.Record("", edit, L(Text)));
        Assert.False(journal.Record(null!, edit, L(Text)));
        Assert.False(journal.Record("t", null!, L(Text)));
        Assert.False(journal.Record("t", edit, null!));
        Assert.Equal(0, journal.TabCount);
    }

    [Fact]
    public void EmptyJournal_FallsBack()
    {
        var journal = new CanvasEditJournal();
        Assert.False(journal.TryUndo("t", L(Text), out var undo));
        Assert.Null(undo);
        Assert.False(journal.TryRedo("t", L(Text), out _));
        Assert.False(journal.TryUndo(null!, L(Text), out _));
        Assert.False(journal.TryUndo("t", null!, out _));
        Assert.False(journal.CanUndo(null!));
        Assert.Equal(0, journal.UndoCount(""));
    }

    [Fact]
    public void PureDeletion_IsWidened_SoBothDirectionsAreGuarded()
    {
        var journal = new CanvasEditJournal();
        var delete = new SourceEdit(3, 1, Array.Empty<string>(), new[] { "  B --> C" });
        var after = ApplyEdit(Text, delete);
        journal.Record("t", delete, L(Text));
        Assert.True(journal.TryUndo("t", L(after), out var undo));
        Assert.True(undo!.ExpectedOldLines.Count >= 1);
        Assert.Equal(Text, ApplyEdit(after, undo));
        Assert.True(journal.TryRedo("t", L(Text), out var redo));
        Assert.True(redo!.ExpectedOldLines.Count >= 1);
        Assert.Equal(after, ApplyEdit(Text, redo));
    }

    [Fact]
    public void PureInsertionAtTop_WidensWithFollowingLine()
    {
        var journal = new CanvasEditJournal();
        var insert = new SourceEdit(1, 0, new[] { "%% top" }, Array.Empty<string>());
        var after = ApplyEdit(Text, insert);
        journal.Record("t", insert, L(Text));
        Assert.True(journal.TryUndo("t", L(after), out var undo));
        Assert.Equal(Text, ApplyEdit(after, undo!));
    }

    [Theory]
    [InlineData(1, 1, "flowchart LR")]              // replace header
    [InlineData(2, 1, "")]                          // delete a middle line
    [InlineData(3, 1, "")]                          // delete the last line
    [InlineData(3, 1, "  B --> C|  C --> D")]       // grow at the end
    [InlineData(2, 2, "  A --> C")]                 // shrink
    [InlineData(1, 3, "graph LR")]                  // whole document → one line
    [InlineData(2, 0, "  Z")]                       // pure insert in the middle
    [InlineData(4, 0, "  Z")]                       // pure insert at the end
    [InlineData(1, 0, "%% c|%% d")]                 // pure insert at the top
    [InlineData(2, 1, "  A --> B|  A --> B")]       // duplicate lines
    public void EditShapes_RoundTrip(int start, int remove, string newLines)
    {
        var before = L(Text);
        var news = newLines.Length == 0 ? Array.Empty<string>() : newLines.Split('|');
        var edit = new SourceEdit(start, remove, news, before.Skip(start - 1).Take(remove).ToArray());
        var after = ApplyEdit(Text, edit);
        var journal = new CanvasEditJournal();
        Assert.True(journal.Record("t", edit, before));
        Assert.True(journal.TryUndo("t", L(after), out var undo));
        Assert.Equal(Text, ApplyEdit(after, undo!));
        Assert.True(journal.TryRedo("t", L(Text), out var redo));
        Assert.Equal(after, ApplyEdit(Text, redo!));
    }

    [Theory]
    [InlineData("graph TD\n  A[Alpha] --> B\n  B --> C\n  extra")]      // appended line: still matches
    [InlineData("%% new first line\ngraph TD\n  A[Alpha] --> B\n  B --> C")] // shifted lines: mismatch
    [InlineData("graph TD\n  A[Alpha2] --> B\n  B --> C")]             // edited line: mismatch
    [InlineData("graph TD")]                                           // truncated: mismatch
    public void Guard_UsesExactLines(string current)
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        journal.Record("t", edit, L(Text));
        var expected = current.EndsWith("extra", StringComparison.Ordinal);
        Assert.Equal(expected, journal.TryUndo("t", L(current), out _));
        Assert.Equal(expected, journal.CanRedo("t"));
    }

    [Fact]
    public void Crlf_RoundTrips()
    {
        var crlf = Text.Replace("\n", "\r\n");
        var journal = new CanvasEditJournal();
        var edit = Rename(crlf, "B", "Bee");
        var after = ApplyEdit(crlf, edit);
        journal.Record("t", edit, L(crlf));
        Assert.True(journal.TryUndo("t", L(after), out var undo));
        Assert.Equal(crlf, ApplyEdit(after, undo!));
    }

    [Fact]
    public void ConcurrentRecords_AreSafe()
    {
        var journal = new CanvasEditJournal();
        var edit = Rename(Text, "A", "Alpha");
        Parallel.For(0, 64, i => journal.Record("t" + (i % 8), edit, L(Text)));
        Assert.Equal(8, journal.TabCount);
        Assert.Equal(64, Enumerable.Range(0, 8).Sum(i => journal.UndoCount("t" + i)));
    }

    [Property(MaxTest = 100)]
    public bool Property_UndoAll_RestoresOriginal_RedoAll_RestoresFinal(int seed)
    {
        var random = new Random(seed);
        var journal = new CanvasEditJournal();
        var original = "graph TD\n  A --> B\n  B --> C\n  C --> D";
        var text = original;
        var steps = random.Next(1, 12);
        for (var i = 0; i < steps; i++)
        {
            var ids = new[] { "A", "B", "C", "D" };
            CanvasEditResult result = random.Next(3) switch
            {
                0 => MermaidLabelEditService.RenameLabel(text, 0, CanvasLabelTarget.ForNode(ids[random.Next(4)]), "L" + i),
                1 => MermaidCanvasEditService.AddNode(text, 0, "N" + i, CanvasNodeShape.Rounded),
                _ => MermaidLabelEditService.RenameLabel(text, 0, CanvasLabelTarget.ForEdge("A", "B"), random.Next(2) == 0 ? "" : "e" + i)
            };
            if (!result.Success || result.Edit == null) continue;
            journal.Record("t", result.Edit, L(text));
            text = result.UpdatedSource;
        }
        var final = text;
        while (journal.TryUndo("t", L(text), out var undo)) text = ApplyEdit(text, undo!);
        if (text != original) return false;
        while (journal.TryRedo("t", L(text), out var redo)) text = ApplyEdit(text, redo!);
        return text == final;
    }

    [Property(MaxTest = 100)]
    public void Property_RandomEdits_NeverThrow(int start, int count, string?[] lines, string? tab)
    {
        var journal = new CanvasEditJournal();
        var safe = (lines ?? Array.Empty<string?>()).Select(l => l ?? string.Empty).ToArray();
        var edit = new SourceEdit(start, count, safe, safe);
        journal.Record(tab!, edit, safe);
        journal.TryUndo(tab!, safe, out _);
        journal.TryRedo(tab!, safe, out _);
        journal.RemoveTab(tab!);
    }
}
