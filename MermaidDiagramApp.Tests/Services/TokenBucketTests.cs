using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class TokenBucketTests
{
    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
    }

    [Fact]
    public void StartsFull_BurstThenEmpty()
    {
        var clock = new FakeClock();
        var bucket = new TokenBucket(20, 40, () => clock.Now);
        for (var i = 0; i < 40; i++) Assert.True(bucket.TryTake(), $"take {i}");
        Assert.False(bucket.TryTake());
    }

    [Fact]
    public void Refills_AtRate()
    {
        var clock = new FakeClock();
        var bucket = new TokenBucket(20, 40, () => clock.Now);
        for (var i = 0; i < 40; i++) bucket.TryTake();
        clock.Advance(0.5);
        for (var i = 0; i < 10; i++) Assert.True(bucket.TryTake(), $"refilled {i}");
        Assert.False(bucket.TryTake());
    }

    [Fact]
    public void Refill_CappedAtCapacity()
    {
        var clock = new FakeClock();
        var bucket = new TokenBucket(20, 40, () => clock.Now);
        clock.Advance(3600);
        Assert.Equal(40, bucket.Available, 6);
    }

    [Fact]
    public void Cost_Two_ForDocSync()
    {
        var clock = new FakeClock();
        var bucket = new TokenBucket(20, 40, () => clock.Now);
        for (var i = 0; i < 20; i++) Assert.True(bucket.TryTake(2));
        Assert.False(bucket.TryTake(2));
        Assert.False(bucket.TryTake(1));
    }

    [Fact]
    public void FailedTake_ConsumesNothing()
    {
        var clock = new FakeClock();
        var bucket = new TokenBucket(1, 3, () => clock.Now);
        bucket.TryTake(2);
        Assert.False(bucket.TryTake(2));
        Assert.True(bucket.TryTake(1));
    }

    [Fact]
    public void ClockGoingBackwards_MintsNothing()
    {
        var clock = new FakeClock();
        var bucket = new TokenBucket(20, 40, () => clock.Now);
        for (var i = 0; i < 40; i++) bucket.TryTake();
        clock.Advance(-100);
        Assert.False(bucket.TryTake());
    }

    [Fact]
    public void SustainedRate_20PerSecond_NeverThrottled()
    {
        var clock = new FakeClock();
        var bucket = new TokenBucket(20, 40, () => clock.Now);
        for (var i = 0; i < 1000; i++)
        {
            clock.Advance(0.05);
            Assert.True(bucket.TryTake());
        }
    }

    [Theory]
    [InlineData(0, 40)]
    [InlineData(-1, 40)]
    [InlineData(20, 0)]
    [InlineData(double.NaN, 40)]
    public void InvalidParameters_Throw(double rate, double capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TokenBucket(rate, capacity));
    }

    [Fact]
    public void NegativeCost_Refused()
    {
        Assert.False(new TokenBucket(1, 1).TryTake(-1));
    }
}
