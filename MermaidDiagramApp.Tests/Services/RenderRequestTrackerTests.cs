using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Render-ID staleness rules: only the most recently issued render may be applied.
/// </summary>
public class RenderRequestTrackerTests
{
    private static readonly Guid DocA = Guid.NewGuid();
    private static readonly Guid DocB = Guid.NewGuid();

    [Fact]
    public void NewTracker_HasNoRenders()
    {
        var tracker = new RenderRequestTracker();

        Assert.Equal(0, tracker.LatestRenderId);
        Assert.Equal(0, tracker.LastCompletedRenderId);
        Assert.Equal(Guid.Empty, tracker.LatestDocumentId);
        Assert.False(tracker.IsCurrent(0));
    }

    [Fact]
    public void Begin_IssuesMonotonicallyIncreasingIds()
    {
        var tracker = new RenderRequestTracker();

        var first = tracker.Begin(DocA);
        var second = tracker.Begin(DocA);
        var third = tracker.Begin(DocB);

        Assert.Equal(1, first.RenderId);
        Assert.Equal(2, second.RenderId);
        Assert.Equal(3, third.RenderId);
        Assert.Equal(DocB, tracker.LatestDocumentId);
        Assert.Equal(3, tracker.LatestRenderId);
    }

    [Fact]
    public void IsCurrent_OnlyLatestRequestIsCurrent()
    {
        var tracker = new RenderRequestTracker();
        var older = tracker.Begin(DocA);
        var latest = tracker.Begin(DocA);

        Assert.False(tracker.IsCurrent(older));
        Assert.False(tracker.IsCurrent(older.RenderId));
        Assert.True(tracker.IsCurrent(latest));
        Assert.True(tracker.IsCurrent(latest.RenderId));
    }

    [Fact]
    public void IsCurrent_TicketForDifferentDocumentIsStale()
    {
        var tracker = new RenderRequestTracker();
        var latest = tracker.Begin(DocA);

        // Same ID, but forged for another document (e.g. a result tagged with the wrong tab)
        Assert.False(tracker.IsCurrent(new RenderTicket(latest.RenderId, DocB)));
    }

    [Fact]
    public void TryComplete_AcceptsLatestOnlyOnce()
    {
        var tracker = new RenderRequestTracker();
        var ticket = tracker.Begin(DocA);

        Assert.True(tracker.TryComplete(ticket.RenderId));
        Assert.Equal(ticket.RenderId, tracker.LastCompletedRenderId);

        // Duplicate completion message
        Assert.False(tracker.TryComplete(ticket.RenderId));
    }

    [Fact]
    public void TryComplete_RejectsSupersededRender()
    {
        var tracker = new RenderRequestTracker();
        var stale = tracker.Begin(DocA);
        var latest = tracker.Begin(DocA);

        Assert.False(tracker.TryComplete(stale.RenderId));
        Assert.Equal(0, tracker.LastCompletedRenderId);
        Assert.True(tracker.TryComplete(latest.RenderId));
    }

    [Fact]
    public void TryComplete_RejectsOutOfOrderCompletionAfterNewerOne()
    {
        var tracker = new RenderRequestTracker();
        var first = tracker.Begin(DocA);
        var second = tracker.Begin(DocA);

        Assert.True(tracker.TryComplete(second.RenderId));
        // The older render finishing late must not overwrite the newer result
        Assert.False(tracker.TryComplete(first.RenderId));
        Assert.Equal(second.RenderId, tracker.LastCompletedRenderId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(999)]
    public void TryComplete_RejectsUnknownIds(long renderId)
    {
        var tracker = new RenderRequestTracker();
        tracker.Begin(DocA);

        Assert.False(tracker.TryComplete(renderId));
    }

    [Fact]
    public void Invalidate_SupersedesInFlightRender()
    {
        var tracker = new RenderRequestTracker();
        var inFlight = tracker.Begin(DocA);

        var cleared = tracker.Invalidate(DocB);

        Assert.False(tracker.IsCurrent(inFlight));
        Assert.False(tracker.TryComplete(inFlight.RenderId));
        Assert.True(tracker.IsCurrent(cleared));
        Assert.Equal(DocB, tracker.LatestDocumentId);
    }

    [Fact]
    public async Task Begin_IsThreadSafe_IdsAreUnique()
    {
        var tracker = new RenderRequestTracker();
        const int perTask = 500;

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => Enumerable.Range(0, perTask).Select(_ => tracker.Begin(DocA).RenderId).ToList()))
            .ToArray();
        var ids = (await Task.WhenAll(tasks)).SelectMany(list => list).ToList();

        Assert.Equal(8 * perTask, ids.Distinct().Count());
        Assert.Equal(8 * perTask, tracker.LatestRenderId);
    }
}
