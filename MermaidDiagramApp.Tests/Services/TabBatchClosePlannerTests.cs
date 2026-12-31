using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for TabBatchClosePlanner: Close / Close Others / Close Tabs to the Right plans (right to
/// left, never the anchor) and context-menu availability.
/// </summary>
public sealed class TabBatchClosePlannerTests
{
    private static List<TabState> Tabs(int count) =>
        Enumerable.Range(0, count).Select(i => new TabState { FilePath = $@"C:\t{i}.md" }).ToList();

    [Fact]
    public void Single_ReturnsOnlyTheAnchor()
    {
        var tabs = Tabs(3);
        Assert.Equal(new[] { tabs[1].Id }, TabBatchClosePlanner.Plan(tabs, tabs[1].Id, TabCloseScope.Single));
    }

    [Fact]
    public void Others_ReturnsEveryOtherTab_RightToLeft()
    {
        var tabs = Tabs(5);

        var plan = TabBatchClosePlanner.Plan(tabs, tabs[2].Id, TabCloseScope.Others);

        Assert.Equal(new[] { tabs[4].Id, tabs[3].Id, tabs[1].Id, tabs[0].Id }, plan);
        Assert.DoesNotContain(tabs[2].Id, plan);
    }

    [Fact]
    public void ToRight_ReturnsTabsAfterTheAnchor_RightToLeft()
    {
        var tabs = Tabs(5);

        Assert.Equal(new[] { tabs[4].Id, tabs[3].Id }, TabBatchClosePlanner.Plan(tabs, tabs[2].Id, TabCloseScope.ToRight));
    }

    [Fact]
    public void ToRight_OnLastTab_IsEmpty()
    {
        var tabs = Tabs(3);
        Assert.Empty(TabBatchClosePlanner.Plan(tabs, tabs[2].Id, TabCloseScope.ToRight));
    }

    [Fact]
    public void Others_WithOneTab_IsEmpty()
    {
        var tabs = Tabs(1);
        Assert.Empty(TabBatchClosePlanner.Plan(tabs, tabs[0].Id, TabCloseScope.Others));
    }

    [Fact]
    public void UnknownAnchor_GivesEmptyPlan()
    {
        var tabs = Tabs(3);
        foreach (var scope in Enum.GetValues<TabCloseScope>())
        {
            Assert.Empty(TabBatchClosePlanner.Plan(tabs, Guid.NewGuid(), scope));
        }
    }

    [Fact]
    public void Plan_IncludesUntitledAndDirtyTabs()
    {
        var tabs = Tabs(2);
        tabs.Add(new TabState { IsDirty = true });

        Assert.Equal(new[] { tabs[2].Id, tabs[1].Id }, TabBatchClosePlanner.Plan(tabs, tabs[0].Id, TabCloseScope.Others));
    }

    [Fact]
    public void CancelOnSecondPrompt_LeavesSecondAndThirdOpen()
    {
        // Spec edge case: Close Others with three dirty tabs and Cancel on the second prompt
        var tabs = Tabs(4);
        var plan = TabBatchClosePlanner.Plan(tabs, tabs[0].Id, TabCloseScope.Others);
        var open = tabs.Select(t => t.Id).ToList();
        var prompts = 0;
        foreach (var id in plan)
        {
            prompts++;
            if (prompts == 2) break; // user clicked Cancel: the rest of the batch stops
            open.Remove(id);
        }

        Assert.Equal(new[] { tabs[0].Id, tabs[1].Id, tabs[2].Id }, open);
    }

    [Theory]
    [InlineData(1, 0, false, false)]
    [InlineData(3, 0, true, true)]
    [InlineData(3, 1, true, true)]
    [InlineData(3, 2, true, false)]
    public void GetAvailability_MatchesMenuRules(int count, int anchor, bool canCloseOthers, bool canCloseToRight)
    {
        var tabs = Tabs(count);
        Assert.Equal((canCloseOthers, canCloseToRight), TabBatchClosePlanner.GetAvailability(tabs, tabs[anchor].Id));
    }

    [Fact]
    public void GetAvailability_UnknownAnchor_DisablesBoth()
    {
        Assert.Equal((false, false), TabBatchClosePlanner.GetAvailability(Tabs(3), Guid.NewGuid()));
    }

    [Fact]
    public void Plan_NullTabs_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => TabBatchClosePlanner.Plan(null!, Guid.NewGuid(), TabCloseScope.Single));
        Assert.Throws<ArgumentNullException>(() => TabBatchClosePlanner.GetAvailability(null!, Guid.NewGuid()));
    }
}
