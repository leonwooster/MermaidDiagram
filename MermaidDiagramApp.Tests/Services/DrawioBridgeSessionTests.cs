using System;
using System.IO;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioBridgeSessionTests
{
    private static readonly DateTime T0 = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DrawioBridgeSession Started(string block = "flowchart TD\n    A --> B")
    {
        var session = new DrawioBridgeSession();
        session.Start("tab1", 0, block, Path.GetFullPath("bridge/tab1-arch.drawio"), "arch");
        return session;
    }

    [Fact]
    public void NewSession_IsInactive()
    {
        var session = new DrawioBridgeSession();
        Assert.Equal(DrawioBridgeState.Inactive, session.State);
        Assert.False(session.IsActive);
        Assert.Null(session.StatusMessage);
        Assert.Null(session.Stop());
    }

    [Fact]
    public void Start_BecomesActive_WithEditingMessage()
    {
        var session = Started();
        Assert.Equal(DrawioBridgeState.Active, session.State);
        Assert.Equal("Editing 'arch' in draw.io. Save in draw.io, then Re-import.", session.StatusMessage);
        Assert.Equal("tab1", session.TabId);
        Assert.False(session.HasChanges);
    }

    [Theory]
    [InlineData(null, 0, "x", "p")]
    [InlineData(" ", 0, "x", "p")]
    [InlineData("t", 0, "x", "")]
    public void Start_RejectsMissingArguments(string? tab, int index, string block, string path)
    {
        Assert.ThrowsAny<ArgumentException>(() => new DrawioBridgeSession().Start(tab!, index, block, path, null));
    }

    [Fact]
    public void Start_NegativeIndex_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DrawioBridgeSession().Start("t", -1, "x", "p", null));
    }

    [Fact]
    public void FileChange_IsDebounced_AndNeverAutoApplies()
    {
        var session = Started();
        session.OnFileChanged(T0);
        Assert.False(session.ShouldNotify(T0.AddMilliseconds(500)));
        Assert.Equal(DrawioBridgeState.Active, session.State);
        Assert.True(session.ShouldNotify(T0.AddMilliseconds(800)));
        Assert.Equal(DrawioBridgeState.Changed, session.State);
        Assert.Equal(DrawioBridgeSession.SavedMessage, session.StatusMessage);
        Assert.False(session.ShouldNotify(T0.AddSeconds(5)));
    }

    [Fact]
    public void RepeatedChanges_RestartTheDebounce()
    {
        var session = Started();
        session.OnFileChanged(T0);
        session.OnFileChanged(T0.AddMilliseconds(700));
        Assert.False(session.ShouldNotify(T0.AddMilliseconds(1000)));
        Assert.True(session.ShouldNotify(T0.AddMilliseconds(1500)));
    }

    [Fact]
    public void FileChange_WhenInactive_IsIgnored()
    {
        var session = new DrawioBridgeSession();
        session.OnFileChanged(T0);
        Assert.False(session.ShouldNotify(T0.AddSeconds(2)));
        Assert.Equal(DrawioBridgeState.Inactive, session.State);
    }

    [Fact]
    public void Reimport_SameBlock_ReplacesInPlace()
    {
        var session = Started("flowchart TD\n    A --> B");
        Assert.Equal(DrawioReimportDecision.ReplaceBlock, session.DecideReimport(true, "flowchart TD\r\n    A --> B"));
    }

    [Fact]
    public void Reimport_ChangedBlock_OffersNewTab()
    {
        var session = Started("flowchart TD\n    A --> B");
        Assert.Equal(DrawioReimportDecision.BlockChangedOfferNewTab, session.DecideReimport(true, "flowchart TD\n    A --> C"));
        Assert.Equal(DrawioReimportDecision.BlockChangedOfferNewTab, session.DecideReimport(true, null));
        Assert.StartsWith("The diagram changed in the editor", DrawioBridgeSession.BlockChangedMessage);
    }

    [Fact]
    public void Reimport_TabClosed_ImportsAsNewTab()
    {
        Assert.Equal(DrawioReimportDecision.TabClosedImportAsNewTab, Started().DecideReimport(false, null));
    }

    [Fact]
    public void Reimport_Inactive_IsNotActive()
    {
        Assert.Equal(DrawioReimportDecision.NotActive, new DrawioBridgeSession().DecideReimport(true, "x"));
    }

    [Fact]
    public void OnReimported_RecapturesBlock_AndClearsChanged()
    {
        var session = Started("old");
        session.OnFileChanged(T0);
        session.ShouldNotify(T0.AddSeconds(1));
        session.OnReimported("new");
        Assert.Equal(DrawioBridgeState.Active, session.State);
        Assert.Equal(1, session.ReimportCount);
        Assert.Equal(DrawioReimportDecision.ReplaceBlock, session.DecideReimport(true, "new"));
        Assert.Equal(DrawioReimportDecision.BlockChangedOfferNewTab, session.DecideReimport(true, "old"));
    }

    [Fact]
    public void Stop_ReturnsTempPath_AndResets()
    {
        var session = Started();
        var path = session.Stop();
        Assert.Equal(Path.GetFullPath("bridge/tab1-arch.drawio"), path);
        Assert.False(session.IsActive);
        Assert.Null(session.TabId);
        Assert.Null(session.Stop());
    }

    [Fact]
    public void BelongsTo_MatchesOnlyTheBridgeTab()
    {
        var session = Started();
        Assert.True(session.BelongsTo("tab1"));
        Assert.False(session.BelongsTo("tab2"));
        Assert.False(session.BelongsTo(null));
        session.Stop();
        Assert.False(session.BelongsTo("tab1"));
    }

    [Fact]
    public void Restart_ResetsCounters()
    {
        var session = Started();
        session.OnReimported("x");
        session.Start("tab2", 1, "y", Path.GetFullPath("b/x.drawio"), null);
        Assert.Equal(0, session.ReimportCount);
        Assert.Equal("tab2", session.TabId);
        Assert.Equal(1, session.DiagramIndex);
        Assert.Contains("'diagram'", session.StatusMessage);
    }

    [Fact]
    public void BuildTempPath_IsInsideBridgeFolder()
    {
        var temp = Path.GetFullPath("tmp-root");
        var path = DrawioBridgeSession.BuildTempPath(temp, "tab-7", "architecture");
        Assert.Equal(Path.Combine(temp, "drawio-bridge", "tab-7-architecture.drawio"), path);
    }

    [Theory]
    [InlineData("../../evil")]
    [InlineData("..\\..\\evil")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\x")]
    [InlineData("a:b")]
    public void BuildTempPath_SanitizesHostileStems(string stem)
    {
        var temp = Path.GetFullPath("tmp-root");
        var path = DrawioBridgeSession.BuildTempPath(temp, "../tab", stem);
        var folder = Path.Combine(temp, "drawio-bridge") + Path.DirectorySeparatorChar;
        Assert.StartsWith(folder, path);
        Assert.Equal(folder.Length, path.Length - Path.GetFileName(path).Length);
        Assert.EndsWith(".drawio", path);
        Assert.DoesNotContain("..", Path.GetFileName(path));
    }

    [Theory]
    [InlineData("arch.drawio", "tab1-arch.drawio")]
    [InlineData("arch.drawio.svg", "tab1-arch.drawio")]
    [InlineData("", "tab1-diagram.drawio")]
    [InlineData(null, "tab1-diagram.drawio")]
    public void BuildTempPath_StripsExtensions_AndDefaults(string? stem, string expected)
    {
        var path = DrawioBridgeSession.BuildTempPath(Path.GetFullPath("t"), "tab1", stem);
        Assert.Equal(expected, Path.GetFileName(path));
    }

    [Fact]
    public void BuildTempPath_RelativeFolder_Throws()
    {
        Assert.Throws<ArgumentException>(() => DrawioBridgeSession.BuildTempPath("relative/tmp", "t", "s"));
    }

    [Theory]
    [InlineData("docs/architecture.md", 0, "architecture")]
    [InlineData("docs\\architecture.mmd", 2, "architecture-3")]
    [InlineData(null, 0, "diagram")]
    [InlineData("my file.md", 1, "my_file-2")]
    public void DefaultExportStem_FollowsSpec(string? file, int index, string expected)
    {
        Assert.Equal(expected, DrawioBridgeSession.DefaultExportStem(file, index));
    }
}
