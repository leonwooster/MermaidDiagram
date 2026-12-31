using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Live-preview debounce policy: debounce after typing stops, bounded by a max-wait during
/// continuous typing, with longer timings for large documents.
/// </summary>
public class PreviewRenderSchedulerTests
{
    private const int SmallDoc = 1_000;

    [Theory]
    [InlineData(0)]
    [InlineData(SmallDoc)]
    [InlineData(PreviewRenderScheduler.LargeDocumentThreshold)]
    public void GetTimings_SmallDocuments_UseNormalTimings(int length)
    {
        Assert.Equal(PreviewRenderScheduler.NormalTimings, PreviewRenderScheduler.GetTimings(length));
    }

    [Theory]
    [InlineData(PreviewRenderScheduler.LargeDocumentThreshold + 1)]
    [InlineData(PreviewRenderScheduler.VeryLargeDocumentThreshold)]
    public void GetTimings_LargeDocuments_UseLargeTimings(int length)
    {
        Assert.Equal(PreviewRenderScheduler.LargeTimings, PreviewRenderScheduler.GetTimings(length));
    }

    [Fact]
    public void GetTimings_VeryLargeDocuments_UseVeryLargeTimings()
    {
        Assert.Equal(PreviewRenderScheduler.VeryLargeTimings,
            PreviewRenderScheduler.GetTimings(PreviewRenderScheduler.VeryLargeDocumentThreshold + 1));
    }

    [Fact]
    public void Timings_GrowWithDocumentSize()
    {
        Assert.True(PreviewRenderScheduler.NormalTimings.Debounce < PreviewRenderScheduler.LargeTimings.Debounce);
        Assert.True(PreviewRenderScheduler.LargeTimings.Debounce < PreviewRenderScheduler.VeryLargeTimings.Debounce);
        foreach (var timings in new[] { PreviewRenderScheduler.NormalTimings, PreviewRenderScheduler.LargeTimings, PreviewRenderScheduler.VeryLargeTimings })
        {
            Assert.True(timings.Debounce <= timings.MaxWait);
        }
    }

    [Fact]
    public void NotifyChange_FirstEdit_WaitsFullDebounce()
    {
        var scheduler = new PreviewRenderScheduler();

        var delay = scheduler.NotifyChange(nowMs: 10_000, SmallDoc);

        Assert.Equal(PreviewRenderScheduler.NormalTimings.Debounce, delay);
        Assert.True(scheduler.HasPendingChange);
    }

    [Fact]
    public void NotifyChange_EachEditRestartsDebounce_UntilMaxWait()
    {
        var scheduler = new PreviewRenderScheduler();
        var debounceMs = (long)PreviewRenderScheduler.NormalTimings.Debounce.TotalMilliseconds; // 300
        var maxWaitMs = (long)PreviewRenderScheduler.NormalTimings.MaxWait.TotalMilliseconds;   // 1000

        Assert.Equal(debounceMs, scheduler.NotifyChange(0, SmallDoc).TotalMilliseconds);
        Assert.Equal(debounceMs, scheduler.NotifyChange(200, SmallDoc).TotalMilliseconds);
        Assert.Equal(debounceMs, scheduler.NotifyChange(400, SmallDoc).TotalMilliseconds);

        // At 800 ms only 200 ms remain before the max-wait deadline (first edit at 0)
        Assert.Equal(maxWaitMs - 800, scheduler.NotifyChange(800, SmallDoc).TotalMilliseconds);
    }

    [Fact]
    public void NotifyChange_PastMaxWait_RendersImmediately()
    {
        var scheduler = new PreviewRenderScheduler();
        scheduler.NotifyChange(0, SmallDoc);

        var delay = scheduler.NotifyChange(5_000, SmallDoc);

        Assert.Equal(TimeSpan.Zero, delay);
    }

    [Fact]
    public void Reset_StartsNewMaxWaitWindow()
    {
        var scheduler = new PreviewRenderScheduler();
        scheduler.NotifyChange(0, SmallDoc);
        scheduler.NotifyChange(900, SmallDoc);

        scheduler.Reset();
        Assert.False(scheduler.HasPendingChange);

        // A fresh edit after the render gets the full debounce again
        Assert.Equal(PreviewRenderScheduler.NormalTimings.Debounce, scheduler.NotifyChange(950, SmallDoc));
    }

    [Fact]
    public void NotifyChange_LargeDocument_UsesLongerDebounce()
    {
        var scheduler = new PreviewRenderScheduler();

        var delay = scheduler.NotifyChange(0, PreviewRenderScheduler.VeryLargeDocumentThreshold + 1);

        Assert.Equal(PreviewRenderScheduler.VeryLargeTimings.Debounce, delay);
    }

    [Fact]
    public void NotifyChange_NeverReturnsNegativeDelay_EvenIfClockGoesBackwards()
    {
        var scheduler = new PreviewRenderScheduler();
        scheduler.NotifyChange(10_000, SmallDoc);

        var delay = scheduler.NotifyChange(5_000, SmallDoc);

        Assert.True(delay >= TimeSpan.Zero);
    }

    [Fact]
    public void ContinuousTyping_RendersAtLeastOncePerMaxWait()
    {
        // Simulate a keystroke every 50 ms for 5 s: the timer fires when "now" reaches the
        // scheduled deadline; count renders and the longest gap between them.
        var scheduler = new PreviewRenderScheduler();
        var maxWaitMs = (long)PreviewRenderScheduler.NormalTimings.MaxWait.TotalMilliseconds;
        long? deadline = null;
        long lastRender = 0;
        long longestGap = 0;
        var renders = 0;

        for (long now = 0; now <= 5_000; now += 50)
        {
            if (deadline.HasValue && now >= deadline.Value)
            {
                renders++;
                longestGap = System.Math.Max(longestGap, now - lastRender);
                lastRender = now;
                scheduler.Reset();
            }

            deadline = now + (long)scheduler.NotifyChange(now, SmallDoc).TotalMilliseconds;
        }

        Assert.True(renders >= 4, $"Expected periodic renders during continuous typing, got {renders}");
        Assert.True(longestGap <= maxWaitMs + 50, $"Longest gap {longestGap} ms exceeded max-wait");
    }
}
