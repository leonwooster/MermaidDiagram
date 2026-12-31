using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Live reload policy: clean tabs reload, dirty tabs are never overwritten (conflict), our own
/// saves and already-acknowledged versions are ignored.
/// </summary>
public class ReloadDecisionTests
{
    private static readonly string Original = ContentHasher.Hash("original");
    private static readonly string Edited = ContentHasher.Hash("edited locally");
    private static readonly string External = ContentHasher.Hash("changed by another app");

    [Fact]
    public void Clean_DiskChanged_AutoReloads()
    {
        Assert.Equal(ReloadAction.AutoReload, ReloadDecision.Decide(false, External, Original, Original));
    }

    [Fact]
    public void Dirty_DiskChanged_IsConflict_NeverOverwrite()
    {
        Assert.Equal(ReloadAction.Conflict, ReloadDecision.Decide(true, External, Original, Edited));
    }

    [Fact]
    public void Clean_DiskEqualsEditor_Ignored()
    {
        Assert.Equal(ReloadAction.Ignore, ReloadDecision.Decide(false, Original, Original, Original));
    }

    [Fact]
    public void Dirty_DiskEqualsEditor_MarkedClean()
    {
        // e.g. our own save, or another tool wrote exactly the edits
        Assert.Equal(ReloadAction.MarkClean, ReloadDecision.Decide(true, Edited, Original, Edited));
    }

    [Fact]
    public void OwnSave_ThenTypingDuringWrite_IsIgnored()
    {
        // We saved "edited locally" (LastKnown = that), user kept typing: editor differs, disk is ours
        var typedMore = ContentHasher.Hash("edited locally + more");
        Assert.Equal(ReloadAction.Ignore, ReloadDecision.Decide(true, Edited, Edited, typedMore));
    }

    [Fact]
    public void KeepMyChanges_SameDiskVersion_DoesNotPromptAgain()
    {
        // After "Keep my changes" LastKnownDiskHash = the external version
        Assert.Equal(ReloadAction.Ignore, ReloadDecision.Decide(true, External, External, Edited));
    }

    [Fact]
    public void KeepMyChanges_NewerExternalChange_RaisesConflictAgain()
    {
        var newer = ContentHasher.Hash("changed again");
        Assert.Equal(ReloadAction.Conflict, ReloadDecision.Decide(true, newer, External, Edited));
    }

    [Fact]
    public void UnknownLastKnownHash_StillDecides()
    {
        Assert.Equal(ReloadAction.AutoReload, ReloadDecision.Decide(false, External, null, Original));
        Assert.Equal(ReloadAction.Conflict, ReloadDecision.Decide(true, External, null, Edited));
    }

    [Theory]
    [InlineData(false, "disk", "last", "editor", ReloadAction.AutoReload)]
    [InlineData(true, "disk", "last", "editor", ReloadAction.Conflict)]
    [InlineData(false, "same", "last", "same", ReloadAction.Ignore)]
    [InlineData(true, "same", "last", "same", ReloadAction.MarkClean)]
    [InlineData(false, "last", "last", "editor", ReloadAction.Ignore)]
    [InlineData(true, "last", "last", "editor", ReloadAction.Ignore)]
    public void AllCombinations(bool dirty, string disk, string last, string editor, ReloadAction expected)
    {
        Assert.Equal(expected, ReloadDecision.Decide(dirty, disk, last, editor));
    }

    [Fact]
    public void NullHashes_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => ReloadDecision.Decide(false, null!, null, "x"));
        Assert.Throws<ArgumentNullException>(() => ReloadDecision.Decide(false, "x", null, null!));
    }

    [Fact]
    public void ContentHasher_IsStable_AndContentSensitive()
    {
        Assert.Equal(ContentHasher.Hash("abc"), ContentHasher.Hash("abc"));
        Assert.NotEqual(ContentHasher.Hash("abc"), ContentHasher.Hash("abd"));
        Assert.NotEqual(ContentHasher.Hash("a\r\nb"), ContentHasher.Hash("a\nb"));
        Assert.Equal(ContentHasher.Hash(null), ContentHasher.Hash(string.Empty));
        Assert.Equal(64, ContentHasher.Hash("x").Length);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("one", 1)]
    [InlineData("a\nb", 2)]
    [InlineData("a\r\nb\r\n", 3)]
    [InlineData("a\rb\nc", 3)]
    public void CountLines_MatchesEditorLineCount(string? text, int expected)
    {
        Assert.Equal(expected, ReloadViewState.CountLines(text));
    }

    [Theory]
    [InlineData(5, 10, 5)]
    [InlineData(15, 10, 9)]
    [InlineData(-3, 10, 0)]
    [InlineData(4, 0, 0)]
    public void ClampLine_KeepsCaretInsideReloadedDocument(int line, int count, int expected)
    {
        Assert.Equal(expected, ReloadViewState.ClampLine(line, count));
    }
}
