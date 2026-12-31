using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Launch via .md double-click / command line / forwarding to the running instance: the restored
/// session comes first, requested files are added (or just activated) on top, nothing is lost.
/// </summary>
public class SessionStartupOrderTests
{
    private static SessionRestorePlan Plan(int active, params string[] paths) =>
        new(paths.Select(p => new SessionTab(p)).ToList(), active, Array.Empty<string>());

    [Fact]
    public void NoRequestedFiles_SessionActiveWins()
    {
        var merged = SessionService.MergeWithRequestedFiles(Plan(1, "a.md", "b.md", "c.md"), Array.Empty<string>());

        Assert.Equal(new[] { "a.md", "b.md", "c.md" }, merged.OpenPaths);
        Assert.Equal("b.md", merged.ActivePath);
    }

    [Fact]
    public void RequestedFileAlreadyInSession_IsActivated_NotDuplicated()
    {
        var merged = SessionService.MergeWithRequestedFiles(Plan(0, @"C:\a.md", @"C:\B.md"), new[] { @"c:\b.md" });

        Assert.Equal(new[] { @"C:\a.md", @"C:\B.md" }, merged.OpenPaths);
        Assert.Equal(@"C:\B.md", merged.ActivePath);
    }

    [Fact]
    public void NewRequestedFile_IsAppended_AndActive()
    {
        var merged = SessionService.MergeWithRequestedFiles(Plan(0, "a.md", "b.md"), new[] { "new.md" });

        Assert.Equal(new[] { "a.md", "b.md", "new.md" }, merged.OpenPaths);
        Assert.Equal("new.md", merged.ActivePath);
    }

    [Fact]
    public void SeveralRequestedFiles_LastOneActive_SessionKeptFirst()
    {
        var merged = SessionService.MergeWithRequestedFiles(Plan(0, "a.md"), new[] { "x.md", "a.md", "y.md", "x.md" });

        Assert.Equal(new[] { "a.md", "x.md", "y.md" }, merged.OpenPaths);
        Assert.Equal("x.md", merged.ActivePath);
    }

    [Fact]
    public void EmptySession_RequestedFilesOnly()
    {
        var merged = SessionService.MergeWithRequestedFiles(SessionRestorePlan.Empty, new[] { "only.md" });

        Assert.Equal(new[] { "only.md" }, merged.OpenPaths);
        Assert.Equal("only.md", merged.ActivePath);
    }

    [Fact]
    public void NoSessionNoFiles_NothingToOpen()
    {
        var merged = SessionService.MergeWithRequestedFiles(null, null);

        Assert.Empty(merged.OpenPaths);
        Assert.Null(merged.ActivePath);
    }

    [Fact]
    public void BlankRequestedPaths_Ignored()
    {
        var merged = SessionService.MergeWithRequestedFiles(Plan(0, "a.md"), new[] { "", "  " });

        Assert.Equal(new[] { "a.md" }, merged.OpenPaths);
        Assert.Equal("a.md", merged.ActivePath);
    }

    [Fact]
    public void MissingSessionFiles_ThenRequestedFile_SurvivorsKept()
    {
        var state = new SessionState(1, new[] { new SessionTab("a.md"), new SessionTab("gone.md"), new SessionTab("b.md") }, 1);
        var plan = SessionService.Plan(state, p => p != "gone.md");

        var merged = SessionService.MergeWithRequestedFiles(plan, new[] { "cli.md" });

        Assert.Equal(new[] { "a.md", "b.md", "cli.md" }, merged.OpenPaths);
        Assert.Equal("cli.md", merged.ActivePath);
        Assert.Equal(new[] { "gone.md" }, plan.MissingPaths);
    }

    [Fact]
    public void EverySessionFileIsStillOpen_AfterMerge()
    {
        var plan = Plan(2, "1.md", "2.md", "3.md", "4.md");
        var merged = SessionService.MergeWithRequestedFiles(plan, new[] { "3.md", "5.md", "1.md" });

        Assert.All(plan.Tabs, t => Assert.Contains(t.FilePath, merged.OpenPaths));
        Assert.Equal("1.md", merged.ActivePath);
    }
}
