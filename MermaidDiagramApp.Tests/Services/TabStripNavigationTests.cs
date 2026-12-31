using Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Unit tests for TabStripNavigation, which backs the main window's tab strip:
/// Ctrl+Tab cycling, scroll-button state, reveal/page/wheel scroll targets and display text.
/// </summary>
public class TabStripNavigationTests
{
    #region Cycling

    [Theory]
    [InlineData(0, 3, false, 1)]
    [InlineData(1, 3, false, 2)]
    [InlineData(2, 3, false, 0)] // wraps to first
    [InlineData(2, 3, true, 1)]
    [InlineData(0, 3, true, 2)]  // wraps to last
    [InlineData(0, 1, false, 0)]
    [InlineData(0, 1, true, 0)]
    public void GetCycledIndex_MovesAndWrapsAround(int current, int count, bool backwards, int expected)
    {
        Assert.Equal(expected, TabStripNavigation.GetCycledIndex(current, count, backwards));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GetCycledIndex_NoTabs_ReturnsMinusOne(int count)
    {
        Assert.Equal(-1, TabStripNavigation.GetCycledIndex(0, count, backwards: false));
    }

    [Theory]
    [InlineData(-1, false, 0)]
    [InlineData(-1, true, 4)]
    [InlineData(9, false, 0)]
    [InlineData(9, true, 4)]
    public void GetCycledIndex_UnknownCurrent_StartsAtFirstOrLast(int current, bool backwards, int expected)
    {
        Assert.Equal(expected, TabStripNavigation.GetCycledIndex(current, 5, backwards));
    }

    [Fact]
    public void GetCycledIndex_FullCycle_VisitsEveryTabOnce()
    {
        const int count = 17;
        var index = 4;
        var visited = new System.Collections.Generic.HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            index = TabStripNavigation.GetCycledIndex(index, count, backwards: false);
            Assert.True(visited.Add(index));
        }
        Assert.Equal(4, index);
    }

    #endregion

    #region Offsets and scroll buttons

    [Theory]
    [InlineData(-10, 0)]
    [InlineData(50, 50)]
    [InlineData(500, 300)]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    public void ClampOffset_StaysWithinScrollableRange(double offset, double expected)
    {
        Assert.Equal(expected, TabStripNavigation.ClampOffset(offset, extentWidth: 800, viewportWidth: 500));
    }

    [Fact]
    public void GetMaxOffset_ContentNarrowerThanViewport_IsZero()
    {
        Assert.Equal(0, TabStripNavigation.GetMaxOffset(extentWidth: 300, viewportWidth: 500));
    }

    [Fact]
    public void ScrollButtons_NoOverflow_HiddenAndDisabled()
    {
        var state = TabStripNavigation.GetScrollButtonState(0, viewportWidth: 500, extentWidth: 500);

        Assert.Equal(new TabScrollButtonState(false, false, false), state);
    }

    [Fact]
    public void ScrollButtons_SubPixelOverflow_TreatedAsNoOverflow()
    {
        var state = TabStripNavigation.GetScrollButtonState(0, viewportWidth: 500, extentWidth: 500.3);

        Assert.False(state.IsOverflowing);
    }

    [Theory]
    [InlineData(0, false, true)]     // at start: only right
    [InlineData(150, true, true)]    // middle: both
    [InlineData(300, true, false)]   // at end: only left
    [InlineData(299.8, true, false)] // rounding at end
    public void ScrollButtons_Overflow_DisabledAtEnds(double offset, bool canLeft, bool canRight)
    {
        var state = TabStripNavigation.GetScrollButtonState(offset, viewportWidth: 500, extentWidth: 800);

        Assert.True(state.IsOverflowing);
        Assert.Equal(canLeft, state.CanScrollLeft);
        Assert.Equal(canRight, state.CanScrollRight);
    }

    #endregion

    #region Reveal

    [Fact]
    public void Reveal_FullyVisibleTab_KeepsScrollPosition()
    {
        var target = TabStripNavigation.GetOffsetToReveal(
            itemStart: 200, itemWidth: 150, offset: 100, viewportWidth: 500, extentWidth: 2000);

        Assert.Null(target);
    }

    [Fact]
    public void Reveal_TabPastRightEdge_ScrollsSoItEndsInsideWithMargin()
    {
        var target = TabStripNavigation.GetOffsetToReveal(
            itemStart: 900, itemWidth: 150, offset: 0, viewportWidth: 500, extentWidth: 2000, margin: 20);

        Assert.Equal(900 + 150 + 20 - 500, target);
    }

    [Fact]
    public void Reveal_TabPastLeftEdge_ScrollsSoItStartsInsideWithMargin()
    {
        var target = TabStripNavigation.GetOffsetToReveal(
            itemStart: 300, itemWidth: 150, offset: 600, viewportWidth: 500, extentWidth: 2000, margin: 20);

        Assert.Equal(280, target);
    }

    [Fact]
    public void Reveal_PartiallyVisibleTab_IsScrolledIn()
    {
        var target = TabStripNavigation.GetOffsetToReveal(
            itemStart: 450, itemWidth: 150, offset: 0, viewportWidth: 500, extentWidth: 2000, margin: 0);

        Assert.Equal(100, target);
    }

    [Fact]
    public void Reveal_FirstAndLastTabs_ClampToExtent()
    {
        Assert.Equal(0, TabStripNavigation.GetOffsetToReveal(0, 150, 400, 500, 2000, margin: 24));
        Assert.Equal(1500, TabStripNavigation.GetOffsetToReveal(1850, 150, 0, 500, 2000, margin: 24));
    }

    [Fact]
    public void Reveal_TabWiderThanViewport_AlignsItsStart()
    {
        var target = TabStripNavigation.GetOffsetToReveal(
            itemStart: 600, itemWidth: 220, offset: 0, viewportWidth: 200, extentWidth: 2000, margin: 24);

        Assert.Equal(600, target);
    }

    [Fact]
    public void Reveal_MarginNeverPushesBarelyFittingTabOutOfView()
    {
        var target = TabStripNavigation.GetOffsetToReveal(
            itemStart: 1000, itemWidth: 190, offset: 0, viewportWidth: 200, extentWidth: 2000, margin: 24);

        Assert.NotNull(target);
        Assert.True(target <= 1000);
        Assert.True(target + 200 >= 1190);
    }

    [Theory]
    [InlineData(0, 150, 0, 0)]                   // viewport not measured
    [InlineData(100, 0, 0, 500)]                 // tab not measured
    [InlineData(double.NaN, 150, 0, 500)]
    public void Reveal_UnmeasuredLayout_ReturnsNull(double start, double width, double offset, double viewport)
    {
        Assert.Null(TabStripNavigation.GetOffsetToReveal(start, width, offset, viewport, 2000));
    }

    #endregion

    #region Paging and wheel

    [Fact]
    public void PageScroll_MovesMostOfAViewport()
    {
        Assert.Equal(400, TabStripNavigation.GetPageScrollOffset(0, viewportWidth: 500, extentWidth: 2000, towardsEnd: true));
        Assert.Equal(600, TabStripNavigation.GetPageScrollOffset(1000, viewportWidth: 500, extentWidth: 2000, towardsEnd: false));
    }

    [Fact]
    public void PageScroll_NarrowViewport_MovesAtLeastOneTab()
    {
        Assert.Equal(TabStripNavigation.MinTabWidth,
            TabStripNavigation.GetPageScrollOffset(0, viewportWidth: 100, extentWidth: 2000, towardsEnd: true));
    }

    [Fact]
    public void PageScroll_ClampsAtEnds()
    {
        Assert.Equal(0, TabStripNavigation.GetPageScrollOffset(100, 500, 2000, towardsEnd: false));
        Assert.Equal(1500, TabStripNavigation.GetPageScrollOffset(1400, 500, 2000, towardsEnd: true));
    }

    [Fact]
    public void Wheel_VerticalDown_ScrollsTowardsEnd()
    {
        var target = TabStripNavigation.GetWheelScrollOffset(100, wheelDelta: -120, isHorizontalWheel: false, 500, 2000);

        Assert.Equal(100 + TabStripNavigation.WheelPixelsPerNotch, target);
    }

    [Fact]
    public void Wheel_VerticalUp_ScrollsTowardsStart()
    {
        var target = TabStripNavigation.GetWheelScrollOffset(100, wheelDelta: 120, isHorizontalWheel: false, 500, 2000);

        Assert.Equal(System.Math.Max(0, 100 - TabStripNavigation.WheelPixelsPerNotch), target);
    }

    [Fact]
    public void Wheel_HorizontalTiltRight_ScrollsTowardsEnd()
    {
        var target = TabStripNavigation.GetWheelScrollOffset(100, wheelDelta: 120, isHorizontalWheel: true, 500, 2000);

        Assert.Equal(100 + TabStripNavigation.WheelPixelsPerNotch, target);
    }

    [Fact]
    public void Wheel_PrecisionTouchpadDelta_ScrollsProportionally()
    {
        var target = TabStripNavigation.GetWheelScrollOffset(100, wheelDelta: -30, isHorizontalWheel: false, 500, 2000);

        Assert.Equal(100 + TabStripNavigation.WheelPixelsPerNotch / 4, target);
    }

    [Fact]
    public void Wheel_ClampsAtEnds()
    {
        Assert.Equal(0, TabStripNavigation.GetWheelScrollOffset(10, 360, false, 500, 2000));
        Assert.Equal(1500, TabStripNavigation.GetWheelScrollOffset(1490, -360, false, 500, 2000));
        Assert.Equal(0, TabStripNavigation.GetWheelScrollOffset(0, -120, false, 500, 400)); // no overflow
    }

    #endregion

    #region Text

    [Fact]
    public void MenuItemText_MarksDirtyTabs()
    {
        Assert.Equal("notes.md", TabStripNavigation.FormatMenuItemText("notes.md", isDirty: false));
        Assert.Equal("notes.md *", TabStripNavigation.FormatMenuItemText("notes.md", isDirty: true));
    }

    [Fact]
    public void ToolTip_ShowsFullNameAndPath()
    {
        var text = TabStripNavigation.FormatToolTip("a-very-long-file-name.md", @"C:\docs\a-very-long-file-name.md", isDirty: false);

        Assert.Equal("a-very-long-file-name.md\nC:\\docs\\a-very-long-file-name.md", text);
    }

    [Fact]
    public void ToolTip_UntitledAndDirty_ExplainsState()
    {
        var text = TabStripNavigation.FormatToolTip("Untitled", string.Empty, isDirty: true);

        Assert.Equal("Untitled\nNot saved to a file yet\nUnsaved changes", text);
    }

    [Theory]
    [InlineData(false, false, "a.md")]
    [InlineData(true, false, "a.md, unsaved changes")]
    [InlineData(false, true, "a.md, active tab")]
    [InlineData(true, true, "a.md, unsaved changes, active tab")]
    public void AccessibleName_DescribesDirtyAndActiveState(bool isDirty, bool isActive, string expected)
    {
        Assert.Equal(expected, TabStripNavigation.FormatAccessibleName("a.md", isDirty, isActive));
    }

    [Fact]
    public void TabCount_FormatsCountAndToolTip()
    {
        Assert.Equal("15", TabStripNavigation.FormatTabCount(15));
        Assert.Equal("0", TabStripNavigation.FormatTabCount(-1));
        Assert.Equal("All open tabs (1 tab)", TabStripNavigation.FormatAllTabsToolTip(1));
        Assert.Equal("All open tabs (15 tabs)", TabStripNavigation.FormatAllTabsToolTip(15));
    }

    [Fact]
    public void TabWidthLimits_AreSensible()
    {
        Assert.InRange(TabStripNavigation.MinTabWidth, 110, 120);
        Assert.InRange(TabStripNavigation.MaxTabWidth, 200, 220);
    }

    #endregion
}
