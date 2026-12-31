using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for SplitCompareController: default target choice, auto-swap when the compared tab
/// becomes active, empty state when it closes, reference files, view / ratio, session round trip.
/// </summary>
public sealed class SplitCompareControllerTests
{
    private static List<TabState> Tabs(params string[] paths) => paths.Select(p => new TabState { FilePath = p }).ToList();

    [Fact]
    public void Open_WithExplicitTab_ComparesThatTab()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md", @"C:\c.md");
        var controller = new SplitCompareController();

        controller.Open(tabs[2].Id, tabs, tabs[0].Id);

        Assert.True(controller.IsOpen);
        Assert.Equal(CompareDisplay.Tab, controller.Display);
        Assert.Equal(tabs[2].Id, controller.TargetTabId);
        Assert.True(controller.CanSwap);
    }

    [Fact]
    public void Open_ExplicitActiveTab_FallsBackToDefault()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();

        controller.Open(tabs[0].Id, tabs, tabs[0].Id);

        Assert.Equal(tabs[1].Id, controller.TargetTabId);
    }

    [Fact]
    public void Open_WithoutTarget_UsesMostRecentlyActiveOtherTab()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md", @"C:\c.md");
        var controller = new SplitCompareController();

        controller.Open(null, tabs, tabs[0].Id, new[] { tabs[0].Id, tabs[2].Id, tabs[1].Id });

        Assert.Equal(tabs[2].Id, controller.TargetTabId);
    }

    [Fact]
    public void Open_Again_ReusesRememberedTargetWhenStillOpen()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md", @"C:\c.md");
        var controller = new SplitCompareController();
        controller.Open(tabs[2].Id, tabs, tabs[0].Id);
        controller.Close();

        controller.Open(null, tabs, tabs[0].Id, new[] { tabs[1].Id });

        Assert.Equal(tabs[2].Id, controller.TargetTabId);
    }

    [Fact]
    public void Open_WithOnlyOneTab_ShowsEmptyState()
    {
        var tabs = Tabs(@"C:\a.md");
        var controller = new SplitCompareController();

        controller.Open(null, tabs, tabs[0].Id);

        Assert.True(controller.IsOpen);
        Assert.Equal(CompareDisplay.Empty, controller.Display);
        Assert.Null(controller.TargetTabId);
        Assert.False(controller.CanSwap);
    }

    [Fact]
    public void ActiveTabSwitchesToComparedTab_PaneShowsPreviousActiveTab()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();
        controller.Open(tabs[1].Id, tabs, tabs[0].Id);

        Assert.True(controller.OnActiveTabChanged(tabs[1].Id, tabs[0].Id));

        Assert.Equal(tabs[0].Id, controller.TargetTabId);
        Assert.Equal(CompareDisplay.Tab, controller.Display);
    }

    [Fact]
    public void ActiveTabSwitchesElsewhere_TargetUnchanged()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md", @"C:\c.md");
        var controller = new SplitCompareController();
        controller.Open(tabs[1].Id, tabs, tabs[0].Id);

        Assert.False(controller.OnActiveTabChanged(tabs[2].Id, tabs[0].Id));
        Assert.Equal(tabs[1].Id, controller.TargetTabId);
    }

    [Fact]
    public void ActiveTabChange_WhileClosed_IsIgnored()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();
        controller.Open(tabs[1].Id, tabs, tabs[0].Id);
        controller.Close();

        Assert.False(controller.OnActiveTabChanged(tabs[1].Id, tabs[0].Id));
    }

    [Fact]
    public void ComparedTabClosed_ShowsEmptyState_AndStaysOpen()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();
        controller.Open(tabs[1].Id, tabs, tabs[0].Id);

        Assert.True(controller.OnTabClosed(tabs[1].Id));

        Assert.True(controller.IsOpen);
        Assert.Equal(CompareDisplay.Empty, controller.Display);
        Assert.Null(controller.LastTargetTabId);
    }

    [Fact]
    public void OtherTabClosed_TargetUnchanged()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md", @"C:\c.md");
        var controller = new SplitCompareController();
        controller.Open(tabs[1].Id, tabs, tabs[0].Id);

        Assert.False(controller.OnTabClosed(tabs[2].Id));
        Assert.Equal(tabs[1].Id, controller.TargetTabId);
    }

    [Fact]
    public void ReferenceFile_CannotSwap_AndSurvivesTabEvents()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();

        controller.OpenReferenceFile(@"C:\ref\spec.md");

        Assert.Equal(CompareDisplay.File, controller.Display);
        Assert.Equal(@"C:\ref\spec.md", controller.ReferenceFilePath);
        Assert.False(controller.CanSwap);
        Assert.Null(controller.GetSwapTarget());
        Assert.False(controller.OnTabClosed(tabs[1].Id));
        Assert.False(controller.OnActiveTabChanged(tabs[1].Id, tabs[0].Id));
        Assert.True(controller.OnReferenceFileMissing());
        Assert.Equal(CompareDisplay.Empty, controller.Display);
    }

    [Fact]
    public void Open_WhileShowingReferenceFileWithNoOtherTab_KeepsTheFile()
    {
        var tabs = Tabs(@"C:\a.md");
        var controller = new SplitCompareController();
        controller.OpenReferenceFile(@"C:\ref.md");
        controller.Close();

        controller.Open(null, tabs, tabs[0].Id);

        Assert.Equal(CompareDisplay.File, controller.Display);
    }

    [Fact]
    public void GetSwapTarget_ReturnsComparedTab_ThenAutoSwapCompletesIt()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();
        controller.Open(tabs[1].Id, tabs, tabs[0].Id);

        var activate = controller.GetSwapTarget();
        Assert.Equal(tabs[1].Id, activate);

        controller.OnActiveTabChanged(activate, tabs[0].Id);
        Assert.Equal(tabs[0].Id, controller.TargetTabId);
    }

    [Fact]
    public void SetTargetTab_RejectsTheActiveTab()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();
        controller.Open(null, tabs, tabs[0].Id);

        Assert.False(controller.SetTargetTab(tabs[0].Id, tabs[0].Id));
        Assert.True(controller.SetTargetTab(tabs[1].Id, tabs[0].Id));
    }

    [Theory]
    [InlineData(0.1, 0.25)]
    [InlineData(0.6, 0.6)]
    [InlineData(0.99, 0.75)]
    [InlineData(double.NaN, 0.5)]
    public void SetRatio_Clamps(double ratio, double expected)
    {
        var controller = new SplitCompareController();
        controller.SetRatio(0.4);

        controller.SetRatio(ratio);

        Assert.Equal(expected, controller.Ratio, 6);
    }

    [Fact]
    public void StateChanged_RaisedOnlyForRealChanges()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        var controller = new SplitCompareController();
        var raised = 0;
        controller.StateChanged += (_, _) => raised++;

        controller.Open(null, tabs, tabs[0].Id);   // 1
        controller.SetView(CompareViewMode.Source); // 2
        controller.SetView(CompareViewMode.Source); // no change
        controller.SetRatio(0.5);                   // same as default: no change
        controller.SetRatio(0.6);                   // 3
        controller.Close();                         // 4
        controller.Close();                         // already closed

        Assert.Equal(4, raised);
    }

    [Fact]
    public void PickDefaultTarget_Rules()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md", @"C:\c.md");

        Assert.Equal(tabs[1].Id, SplitCompareController.PickDefaultTarget(tabs, tabs[0].Id, null));
        Assert.Equal(tabs[2].Id, SplitCompareController.PickDefaultTarget(tabs, tabs[0].Id, new[] { Guid.NewGuid(), tabs[2].Id }));
        Assert.Equal(tabs[1].Id, SplitCompareController.PickDefaultTarget(tabs, tabs[0].Id, new[] { tabs[2].Id }, tabs[1].Id));
        Assert.Equal(tabs[2].Id, SplitCompareController.PickDefaultTarget(tabs, tabs[0].Id, new[] { tabs[2].Id }, Guid.NewGuid()));
        Assert.Null(SplitCompareController.PickDefaultTarget(Tabs(@"C:\a.md").Take(0).ToList(), null, null));
    }

    [Fact]
    public void BuildTargetCandidates_ListsOtherTabsReferenceFileAndBrowse()
    {
        var tabs = Tabs("/docs/a.md", "/docs/b.md");
        tabs.Add(new TabState());
        var controller = new SplitCompareController();
        controller.OpenReferenceFile("/ref/spec.md");

        var items = controller.BuildTargetCandidates(tabs, tabs[0].Id);

        Assert.Equal(new[] { "b.md", "Untitled", "spec.md", SplitCompareController.BrowseDisplayName }, items.Select(i => i.DisplayName));
        Assert.Equal(new[] { CompareTargetKind.Tab, CompareTargetKind.Tab, CompareTargetKind.File, CompareTargetKind.Browse }, items.Select(i => i.Kind));
        Assert.Equal(tabs[1].Id, items[0].TabId);
        Assert.Null(items[1].FilePath);
    }

    [Fact]
    public void Widths_StarAndDragRatio()
    {
        Assert.Equal(7, SplitCompareController.GetCompareStarWidth(7, 0.5), 6);
        Assert.Equal(7.0 / 3, SplitCompareController.GetCompareStarWidth(7, 0.25), 6);
        Assert.Equal(21, SplitCompareController.GetCompareStarWidth(7, 0.9), 6); // clamped to 0.75
        Assert.Equal(1, SplitCompareController.GetCompareStarWidth(0, 0.5), 6);

        Assert.Equal(0.4, SplitCompareController.GetRatioFromWidths(600, 400), 6);
        Assert.Equal(0.25, SplitCompareController.GetRatioFromWidths(900, 100), 6);
        Assert.Equal(0.5, SplitCompareController.GetRatioFromWidths(0, 0), 6);
    }

    [Fact]
    public void Limits_BuilderModeAndFileSize()
    {
        Assert.True(SplitCompareController.CanOpen(builderModeActive: false));
        Assert.False(SplitCompareController.CanOpen(builderModeActive: true));
        Assert.False(SplitCompareController.IsReferenceFileTooLarge(5 * 1024 * 1024));
        Assert.True(SplitCompareController.IsReferenceFileTooLarge(5 * 1024 * 1024 + 1));
        Assert.Equal("Split Compare is unavailable in Diagram Builder", SplitCompareController.BuilderModeMessage);
        Assert.Equal(240, SplitCompareController.MinPaneWidth);
    }

    [Fact]
    public void ToSession_TabFileEmptyAndUntitled()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        tabs.Add(new TabState());
        string? PathOf(Guid id) => tabs.First(t => t.Id == id).FilePath;
        var controller = new SplitCompareController();

        controller.Open(tabs[1].Id, tabs, tabs[0].Id);
        controller.SetView(CompareViewMode.Source);
        controller.SetRatio(0.3);
        Assert.Equal(new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\b.md", CompareViewMode.Source, 0.3), controller.ToSession(PathOf));

        controller.SetTargetTab(tabs[2].Id, tabs[0].Id);
        Assert.False(controller.ToSession(PathOf).IsOpen); // Untitled can't be restored

        controller.OpenReferenceFile(@"C:\ref.md");
        Assert.Equal(new SplitCompareSession(true, CompareSourceKind.File, @"C:\ref.md", CompareViewMode.Source, 0.3), controller.ToSession(PathOf));

        controller.Close();
        Assert.False(controller.ToSession(PathOf).IsOpen);
        Assert.Equal(0.3, controller.ToSession(PathOf).Ratio, 6);
    }

    [Fact]
    public void Restore_FromPlannedSession()
    {
        var tabs = Tabs(@"C:\a.md", @"C:\b.md");
        Guid? IdOf(string path) => tabs.FirstOrDefault(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase))?.Id;

        var tabController = new SplitCompareController();
        tabController.Restore(new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\b.md", CompareViewMode.Source, 0.7), IdOf);
        Assert.True(tabController.IsOpen);
        Assert.Equal(tabs[1].Id, tabController.TargetTabId);
        Assert.Equal(CompareViewMode.Source, tabController.View);
        Assert.Equal(0.7, tabController.Ratio, 6);

        var fileController = new SplitCompareController();
        fileController.Restore(new SplitCompareSession(true, CompareSourceKind.File, @"C:\ref.md"), IdOf);
        Assert.Equal(CompareDisplay.File, fileController.Display);

        var closed = new SplitCompareController();
        closed.Restore(null, IdOf);
        Assert.False(closed.IsOpen);

        var missingTab = new SplitCompareController();
        missingTab.Restore(new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\gone.md"), IdOf);
        Assert.False(missingTab.IsOpen);
    }
}
