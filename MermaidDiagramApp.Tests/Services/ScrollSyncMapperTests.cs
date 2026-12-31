using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for the synchronized scrolling math (ScrollSyncMapper) and the feedback-loop
/// suppression (ScrollSyncController). The controller uses a fake clock, so timing is exact.
/// </summary>
public sealed class ScrollSyncMapperTests
{
    private const double Tolerance = 1e-9;

    #region Proportional mapping

    [Theory]
    [InlineData(0, 101, 0.0)]
    [InlineData(50, 101, 0.5)]
    [InlineData(100, 101, 1.0)]
    [InlineData(25, 101, 0.25)]
    public void LineToFraction_IsProportional(int topLine, int totalLines, double expected)
    {
        Assert.Equal(expected, ScrollSyncMapper.LineToFraction(topLine, totalLines), Tolerance);
    }

    [Fact]
    public void LineToFraction_UsesVisibleLines_LastScrollableLineIsBottom()
    {
        // 100 lines, 20 visible: the editor can scroll until line 80 is on top
        Assert.Equal(1.0, ScrollSyncMapper.LineToFraction(80, 100, visibleLines: 20), Tolerance);
        Assert.Equal(0.5, ScrollSyncMapper.LineToFraction(40, 100, visibleLines: 20), Tolerance);
    }

    [Theory]
    [InlineData(-5, 100)]
    [InlineData(int.MinValue, 100)]
    public void LineToFraction_NegativeLine_ClampsToTop(int topLine, int totalLines)
    {
        Assert.Equal(0.0, ScrollSyncMapper.LineToFraction(topLine, totalLines));
    }

    [Theory]
    [InlineData(500, 100)]
    [InlineData(int.MaxValue, 100)]
    public void LineToFraction_PastEnd_ClampsToBottom(int topLine, int totalLines)
    {
        Assert.Equal(1.0, ScrollSyncMapper.LineToFraction(topLine, totalLines));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-3)]
    public void LineToFraction_NothingToScroll_IsZero(int totalLines)
    {
        Assert.Equal(0.0, ScrollSyncMapper.LineToFraction(0, totalLines));
        Assert.Equal(0.0, ScrollSyncMapper.LineToFraction(5, totalLines));
    }

    [Fact]
    public void LineToFraction_DocumentShorterThanViewport_IsZero()
    {
        Assert.Equal(0.0, ScrollSyncMapper.LineToFraction(3, 10, visibleLines: 40));
    }

    [Theory]
    [InlineData(0.0, 101, 0)]
    [InlineData(0.5, 101, 50)]
    [InlineData(1.0, 101, 100)]
    [InlineData(0.333, 4, 1)]
    public void FractionToLine_IsProportional(double fraction, int totalLines, int expected)
    {
        Assert.Equal(expected, ScrollSyncMapper.FractionToLine(fraction, totalLines));
    }

    [Theory]
    [InlineData(-0.5, 0)]
    [InlineData(double.NegativeInfinity, 0)]
    [InlineData(double.NaN, 0)]
    [InlineData(1.5, 99)]
    [InlineData(double.PositiveInfinity, 99)]
    public void FractionToLine_OutOfRange_IsClamped(double fraction, int expected)
    {
        Assert.Equal(expected, ScrollSyncMapper.FractionToLine(fraction, 100));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-10)]
    public void FractionToLine_EmptyOrSingleLine_IsZero(int totalLines)
    {
        Assert.Equal(0, ScrollSyncMapper.FractionToLine(0.7, totalLines));
    }

    [Fact]
    public void FractionToLine_WithVisibleLines_StaysWithinDocument()
    {
        Assert.Equal(80, ScrollSyncMapper.FractionToLine(1.0, 100, visibleLines: 20));
        Assert.Equal(0, ScrollSyncMapper.FractionToLine(1.0, 10, visibleLines: 50));
    }

    [Fact]
    public void LinearMapping_RoundTripsEveryLine()
    {
        const int total = 237;
        for (var line = 0; line < total; line++)
        {
            var fraction = ScrollSyncMapper.LineToFraction(line, total);
            Assert.InRange(fraction, 0.0, 1.0);
            Assert.Equal(line, ScrollSyncMapper.FractionToLine(fraction, total));
        }
    }

    #endregion

    #region Anchor (heading) mapping

    // 100-line document. A tall diagram between lines 10 and 20 takes half the preview height.
    private static readonly ScrollSyncAnchor[] TallDiagramAnchors =
    {
        new(10, 0.1),
        new(20, 0.6),
        new(60, 0.8)
    };

    [Theory]
    [InlineData(10, 0.1)]
    [InlineData(20, 0.6)]
    [InlineData(60, 0.8)]
    public void LineToFraction_WithAnchors_HeadingsLandOnTheirPreviewOffset(int line, double expected)
    {
        Assert.Equal(expected, ScrollSyncMapper.MapLineToFractionWithAnchors(line, 100, TallDiagramAnchors), Tolerance);
    }

    [Theory]
    [InlineData(5, 0.05)]    // 0..10 → 0..0.1
    [InlineData(15, 0.35)]   // halfway through the tall diagram section
    [InlineData(40, 0.7)]    // 20..60 → 0.6..0.8
    [InlineData(79, 0.9)]    // 60..99 (end) → 0.8..1.0, halfway is 79.5; 79 is just under
    public void LineToFraction_WithAnchors_InterpolatesBetweenAnchors(int line, double expected)
    {
        Assert.Equal(expected, ScrollSyncMapper.MapLineToFractionWithAnchors(line, 100, TallDiagramAnchors), 0.01);
    }

    [Fact]
    public void LineToFraction_WithAnchors_DocumentEndsMapToZeroAndOne()
    {
        Assert.Equal(0.0, ScrollSyncMapper.MapLineToFractionWithAnchors(0, 100, TallDiagramAnchors));
        Assert.Equal(1.0, ScrollSyncMapper.MapLineToFractionWithAnchors(99, 100, TallDiagramAnchors));
        Assert.Equal(0.0, ScrollSyncMapper.MapLineToFractionWithAnchors(-20, 100, TallDiagramAnchors));
        Assert.Equal(1.0, ScrollSyncMapper.MapLineToFractionWithAnchors(5000, 100, TallDiagramAnchors));
    }

    [Theory]
    [InlineData(0.1, 10)]
    [InlineData(0.6, 20)]
    [InlineData(0.8, 60)]
    [InlineData(0.35, 15)]
    [InlineData(0.7, 40)]
    [InlineData(0.0, 0)]
    [InlineData(1.0, 99)]
    public void FractionToLine_WithAnchors_InvertsTheMapping(double fraction, int expected)
    {
        Assert.Equal(expected, ScrollSyncMapper.MapFractionToLineWithAnchors(fraction, 100, TallDiagramAnchors));
    }

    [Fact]
    public void AnchorMapping_RoundTripsLines()
    {
        for (var line = 0; line < 100; line++)
        {
            var fraction = ScrollSyncMapper.MapLineToFractionWithAnchors(line, 100, TallDiagramAnchors);
            Assert.Equal(line, ScrollSyncMapper.MapFractionToLineWithAnchors(fraction, 100, TallDiagramAnchors));
        }
    }

    [Fact]
    public void AnchorMapping_IsMonotonic()
    {
        var previous = -1.0;
        for (var line = 0; line < 100; line++)
        {
            var fraction = ScrollSyncMapper.MapLineToFractionWithAnchors(line, 100, TallDiagramAnchors);
            Assert.True(fraction >= previous, $"line {line}: {fraction} < {previous}");
            previous = fraction;
        }
    }

    [Fact]
    public void AnchorMapping_UnsortedAnchors_AreSorted()
    {
        var shuffled = new[] { TallDiagramAnchors[2], TallDiagramAnchors[0], TallDiagramAnchors[1] };

        Assert.Equal(
            ScrollSyncMapper.MapLineToFractionWithAnchors(15, 100, TallDiagramAnchors),
            ScrollSyncMapper.MapLineToFractionWithAnchors(15, 100, shuffled));
    }

    [Fact]
    public void AnchorMapping_NullOrEmptyAnchors_FallsBackToLinear()
    {
        Assert.Equal(ScrollSyncMapper.LineToFraction(30, 101), ScrollSyncMapper.MapLineToFractionWithAnchors(30, 101, null));
        Assert.Equal(ScrollSyncMapper.LineToFraction(30, 101), ScrollSyncMapper.MapLineToFractionWithAnchors(30, 101, Array.Empty<ScrollSyncAnchor>()));
        Assert.Equal(ScrollSyncMapper.FractionToLine(0.3, 101), ScrollSyncMapper.MapFractionToLineWithAnchors(0.3, 101, null));
    }

    [Fact]
    public void AnchorMapping_InvalidAnchorsAreIgnored()
    {
        var anchors = new[]
        {
            new ScrollSyncAnchor(-4, 0.2),            // before the document
            new ScrollSyncAnchor(500, 0.9),           // after the document
            new ScrollSyncAnchor(30, double.NaN),     // not finite
            new ScrollSyncAnchor(40, double.PositiveInfinity)
        };

        Assert.Equal(ScrollSyncMapper.LineToFraction(50, 101), ScrollSyncMapper.MapLineToFractionWithAnchors(50, 101, anchors));
    }

    [Fact]
    public void AnchorMapping_BackwardsAnchorIsDropped_MappingStaysMonotonic()
    {
        // The heading at line 50 reports a smaller offset than the one at line 20 (stale layout)
        var anchors = new[] { new ScrollSyncAnchor(20, 0.5), new ScrollSyncAnchor(50, 0.3) };

        var at20 = ScrollSyncMapper.MapLineToFractionWithAnchors(20, 100, anchors);
        var at50 = ScrollSyncMapper.MapLineToFractionWithAnchors(50, 100, anchors);

        Assert.Equal(0.5, at20, Tolerance);
        Assert.True(at50 > at20);
    }

    [Fact]
    public void AnchorMapping_DuplicateLines_FirstWins()
    {
        var anchors = new[] { new ScrollSyncAnchor(30, 0.2), new ScrollSyncAnchor(30, 0.7) };

        Assert.Equal(0.2, ScrollSyncMapper.MapLineToFractionWithAnchors(30, 100, anchors), Tolerance);
    }

    [Fact]
    public void AnchorMapping_FlatSection_FractionMapsToFirstLine()
    {
        // Lines 10..20 render at the same offset (e.g. a collapsed front matter block)
        var anchors = new[] { new ScrollSyncAnchor(10, 0.2), new ScrollSyncAnchor(20, 0.2) };

        Assert.Equal(10, ScrollSyncMapper.MapFractionToLineWithAnchors(0.2, 100, anchors));
    }

    [Fact]
    public void AnchorMapping_FractionsOutsideUnitRange_AreClamped()
    {
        var anchors = new[] { new ScrollSyncAnchor(10, -0.5), new ScrollSyncAnchor(20, 1.7) };

        for (var line = 0; line < 100; line++)
        {
            Assert.InRange(ScrollSyncMapper.MapLineToFractionWithAnchors(line, 100, anchors), 0.0, 1.0);
        }
    }

    [Fact]
    public void AnchorMapping_RespectsVisibleLines()
    {
        var anchors = new[] { new ScrollSyncAnchor(40, 0.25) };

        Assert.Equal(1.0, ScrollSyncMapper.MapLineToFractionWithAnchors(80, 100, anchors, visibleLines: 20), Tolerance);
        Assert.Equal(80, ScrollSyncMapper.MapFractionToLineWithAnchors(1.0, 100, anchors, visibleLines: 20));
        Assert.Equal(0.25, ScrollSyncMapper.MapLineToFractionWithAnchors(40, 100, anchors, visibleLines: 20), Tolerance);
    }

    #endregion

    #region ScrollSyncController

    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

        public void Advance(int milliseconds) => Now = Now.AddMilliseconds(milliseconds);
    }

    private static (ScrollSyncController Controller, FakeClock Clock) CreateController(bool enabled = true, int cooldownMs = 150)
    {
        var clock = new FakeClock();
        return (new ScrollSyncController(enabled, TimeSpan.FromMilliseconds(cooldownMs), () => clock.Now), clock);
    }

    [Fact]
    public void Controller_Defaults()
    {
        var controller = new ScrollSyncController();

        Assert.True(controller.IsEnabled);
        Assert.Equal(TimeSpan.FromMilliseconds(150), controller.Cooldown);
        Assert.Equal(ScrollSyncSource.None, controller.LastSource);
    }

    [Fact]
    public void Controller_NegativeCooldown_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollSyncController(cooldown: TimeSpan.FromMilliseconds(-1)));
    }

    [Fact]
    public void TryBeginSync_FirstScroll_IsAllowed()
    {
        var (controller, _) = CreateController();

        Assert.True(controller.TryBeginSync(ScrollSyncSource.Editor));
        Assert.Equal(ScrollSyncSource.Editor, controller.LastSource);
    }

    [Fact]
    public void TryBeginSync_EchoFromOtherPaneWithinCooldown_IsSuppressed()
    {
        var (controller, clock) = CreateController();
        Assert.True(controller.TryBeginSync(ScrollSyncSource.Editor));

        // The preview reports the scroll the editor just caused
        clock.Advance(40);
        Assert.True(controller.IsSuppressed(ScrollSyncSource.Preview));
        Assert.False(controller.TryBeginSync(ScrollSyncSource.Preview));

        clock.Advance(100); // 140ms: still inside 150ms
        Assert.False(controller.TryBeginSync(ScrollSyncSource.Preview));
    }

    [Fact]
    public void TryBeginSync_OtherPaneAfterCooldown_IsAllowed()
    {
        var (controller, clock) = CreateController();
        controller.TryBeginSync(ScrollSyncSource.Editor);

        clock.Advance(150);

        Assert.False(controller.IsSuppressed(ScrollSyncSource.Preview));
        Assert.True(controller.TryBeginSync(ScrollSyncSource.Preview));
        Assert.Equal(ScrollSyncSource.Preview, controller.LastSource);
    }

    [Fact]
    public void TryBeginSync_SamePaneKeepsScrolling_IsAlwaysAllowed()
    {
        var (controller, clock) = CreateController();

        for (var i = 0; i < 20; i++)
        {
            Assert.True(controller.TryBeginSync(ScrollSyncSource.Editor));
            clock.Advance(10);
        }
    }

    [Fact]
    public void TryBeginSync_ContinuousScrollingExtendsSuppressionOfTheEcho()
    {
        var (controller, clock) = CreateController();

        // Editor scrolls every 100ms for 1s; each echo from the preview lands 50ms later
        for (var i = 0; i < 10; i++)
        {
            Assert.True(controller.TryBeginSync(ScrollSyncSource.Editor));
            clock.Advance(50);
            Assert.False(controller.TryBeginSync(ScrollSyncSource.Preview));
            clock.Advance(50);
        }
    }

    [Fact]
    public void TryBeginSync_SuppressedEchoDoesNotRestartTheWindow()
    {
        var (controller, clock) = CreateController();
        controller.TryBeginSync(ScrollSyncSource.Editor);

        clock.Advance(100);
        Assert.False(controller.TryBeginSync(ScrollSyncSource.Preview));

        // 160ms after the editor's sync (only 60ms after the echo): the preview may drive again
        clock.Advance(60);
        Assert.True(controller.TryBeginSync(ScrollSyncSource.Preview));
    }

    [Fact]
    public void TryBeginSync_None_IsNeverAllowed()
    {
        var (controller, _) = CreateController();

        Assert.False(controller.TryBeginSync(ScrollSyncSource.None));
        Assert.Equal(ScrollSyncSource.None, controller.LastSource);
    }

    [Fact]
    public void TryBeginSync_Disabled_IsNeverAllowed()
    {
        var (controller, clock) = CreateController(enabled: false);

        Assert.False(controller.TryBeginSync(ScrollSyncSource.Editor));
        clock.Advance(1000);
        Assert.False(controller.TryBeginSync(ScrollSyncSource.Preview));
        Assert.True(controller.IsSuppressed(ScrollSyncSource.Editor));
    }

    [Fact]
    public void SetEnabled_TogglesAndClearsSuppression()
    {
        var (controller, _) = CreateController();
        controller.TryBeginSync(ScrollSyncSource.Editor);

        controller.SetEnabled(false);
        Assert.False(controller.IsEnabled);
        Assert.False(controller.TryBeginSync(ScrollSyncSource.Editor));

        controller.SetEnabled(true);
        Assert.Equal(ScrollSyncSource.None, controller.LastSource);
        // No leftover cooldown from before the toggle
        Assert.True(controller.TryBeginSync(ScrollSyncSource.Preview));
    }

    [Fact]
    public void Reset_ClearsPendingSuppression()
    {
        var (controller, _) = CreateController();
        controller.TryBeginSync(ScrollSyncSource.Editor);

        controller.Reset();

        Assert.True(controller.TryBeginSync(ScrollSyncSource.Preview));
    }

    [Fact]
    public void ZeroCooldown_NeverSuppresses()
    {
        var (controller, _) = CreateController(cooldownMs: 0);

        Assert.True(controller.TryBeginSync(ScrollSyncSource.Editor));
        Assert.True(controller.TryBeginSync(ScrollSyncSource.Preview));
        Assert.True(controller.TryBeginSync(ScrollSyncSource.Editor));
    }

    [Fact]
    public void ClockGoingBackwards_DoesNotThrow()
    {
        var (controller, clock) = CreateController();
        controller.TryBeginSync(ScrollSyncSource.Editor);

        clock.Advance(-10_000);

        var ex = Record.Exception(() => controller.TryBeginSync(ScrollSyncSource.Preview));
        Assert.Null(ex);
    }

    #endregion
}
