using System.Collections.Concurrent;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// AutoExportScheduler (v1.6 Watch &amp; Auto-Export): per-path debounce and coalescing,
/// single-flight with one rerun, skip-unchanged against the last successful export, disable
/// cancelling pending work, Manual bypassing the skip, and errors captured instead of thrown.
/// </summary>
public sealed class AutoExportSchedulerTests
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(400);

    private const string PathA = "C:/docs/a.md";
    private const string PathB = "C:/docs/b.md";

    private readonly ConcurrentQueue<string> _exports = new();
    private readonly ConcurrentQueue<AutoExportRun> _runs = new();

    private static BatchExportSummary Ok(string path) =>
        new(1, 1, 0, new[] { new BatchExportItemResult(path, path + ".png", true, null) });

    private static BatchExportSummary Failed(string path) =>
        new(1, 0, 1, new[] { new BatchExportItemResult(path, null, false, "boom") });

    private AutoExportScheduler Create(Func<string, CancellationToken, Task<BatchExportSummary>>? export = null, Func<string, string?>? hashOf = null)
    {
        export ??= (path, _) =>
        {
            _exports.Enqueue(path);
            return Task.FromResult(Ok(path));
        };
        var scheduler = new AutoExportScheduler(export, Debounce, hashOf) { IsEnabled = true };
        scheduler.RunCompleted += (_, run) => _runs.Enqueue(run);
        return scheduler;
    }

    [Fact]
    public void Defaults()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(750), AutoExportScheduler.DefaultDebounce);
        using var scheduler = new AutoExportScheduler((p, _) => Task.FromResult(Ok(p)));
        Assert.False(scheduler.IsEnabled);
    }

    [Fact]
    public async Task Burst_IsCoalescedIntoOneRun_WithLatestTrigger()
    {
        using var scheduler = Create();

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h2");
        scheduler.Trigger(PathA, AutoExportTrigger.ExternalChange, "h3");
        await Task.Delay(Settle);
        await scheduler.FlushAsync();

        Assert.Single(_exports);
        var run = Assert.Single(_runs);
        Assert.Equal(PathA, run.SourcePath);
        Assert.Equal(AutoExportTrigger.ExternalChange, run.Trigger);
        Assert.True(run.Succeeded);
        Assert.Equal("h3", scheduler.GetLastSuccessfulHash(PathA));
    }

    [Fact]
    public async Task DifferentPaths_AreIndependent()
    {
        using var scheduler = Create();

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "a");
        scheduler.Trigger(PathB, AutoExportTrigger.Save, "b");
        await scheduler.FlushAsync();

        Assert.Equal(new[] { PathA, PathB }, _exports.OrderBy(p => p));
    }

    [Fact]
    public async Task Debounce_DelaysTheRun()
    {
        using var scheduler = Create();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        Assert.True(scheduler.IsBusy(PathA));
        Assert.Empty(_exports);

        // Poll instead of one fixed sleep: a loaded CI machine can start the run late, never early
        await WaitUntilAsync(() => !_exports.IsEmpty && !scheduler.IsBusy(PathA), TimeSpan.FromSeconds(5));
        Assert.Single(_exports);
        Assert.False(scheduler.IsBusy(PathA));
        Assert.True(stopwatch.Elapsed >= Debounce - TimeSpan.FromMilliseconds(20), $"ran after {stopwatch.Elapsed.TotalMilliseconds:0} ms");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
    }

    [Fact]
    public async Task TriggerDuringRun_RunsExactlyOnceMore()
    {
        var gate = new TaskCompletionSource();
        var calls = 0;
        using var scheduler = Create(async (path, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1) await gate.Task;
            _exports.Enqueue(path);
            return Ok(path);
        });

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await Task.Delay(Settle); // first run is now blocked in export
        Assert.Equal(1, Volatile.Read(ref calls));

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h2");
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h3");
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h4");
        await Task.Delay(Settle);
        Assert.Equal(1, Volatile.Read(ref calls)); // single-flight

        gate.SetResult();
        await Task.Delay(Settle);
        await scheduler.FlushAsync();

        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Equal(2, _runs.Count);
        Assert.Equal("h4", scheduler.GetLastSuccessfulHash(PathA));
    }

    [Fact]
    public async Task SameHashAsLastSuccessfulExport_IsSkipped()
    {
        using var scheduler = Create();

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        scheduler.Trigger(PathA, AutoExportTrigger.ExternalChange, "h1");
        await Task.Delay(Settle);
        await scheduler.FlushAsync();

        Assert.Single(_exports);
        Assert.False(scheduler.IsBusy(PathA));
    }

    [Fact]
    public async Task ChangedAndRevertedWithinDebounce_IsSkipped()
    {
        using var scheduler = Create();
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h2");
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();

        Assert.Single(_exports);
    }

    [Fact]
    public async Task FailedExport_IsRetriedForTheSameHash()
    {
        var fail = true;
        using var scheduler = Create((path, _) =>
        {
            _exports.Enqueue(path);
            return Task.FromResult(fail ? Failed(path) : Ok(path));
        });

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();
        Assert.False(_runs.Single().Succeeded);
        Assert.Null(scheduler.GetLastSuccessfulHash(PathA));

        fail = false;
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();

        Assert.Equal(2, _exports.Count);
        Assert.True(_runs.Last().Succeeded);
    }

    [Fact]
    public async Task Manual_RunsEvenWhenUnchanged()
    {
        using var scheduler = Create();
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();

        scheduler.Trigger(PathA, AutoExportTrigger.Manual, "h1");
        await Task.Delay(Settle);
        await scheduler.FlushAsync();

        Assert.Equal(2, _exports.Count);
        Assert.Equal(AutoExportTrigger.Manual, _runs.Last().Trigger);
    }

    [Fact]
    public async Task Disable_CancelsPending_AndIgnoresNewTriggers()
    {
        using var scheduler = Create();

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        scheduler.IsEnabled = false;
        scheduler.Trigger(PathB, AutoExportTrigger.Save, "h2");
        await Task.Delay(Settle);
        await scheduler.FlushAsync();

        Assert.Empty(_exports);
        Assert.Empty(_runs);
        Assert.False(scheduler.IsBusy(PathA));
    }

    [Fact]
    public async Task Disable_LetsTheRunInFlightComplete_WithoutRerun()
    {
        var gate = new TaskCompletionSource();
        using var scheduler = Create(async (path, _) =>
        {
            await gate.Task;
            _exports.Enqueue(path);
            return Ok(path);
        });

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await Task.Delay(Settle);
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h2"); // marks dirty
        scheduler.IsEnabled = false;
        gate.SetResult();
        await scheduler.FlushAsync();
        await Task.Delay(Settle);

        Assert.Single(_exports);
        Assert.Single(_runs);
    }

    [Fact]
    public async Task Exceptions_BecomeRunErrors()
    {
        using var scheduler = Create((_, _) => throw new IOException("disk full"));

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();

        var run = Assert.Single(_runs);
        Assert.Equal("disk full", run.Error);
        Assert.Null(run.Summary);
        Assert.False(run.Succeeded);
    }

    [Fact]
    public async Task AsyncExceptions_AndNullSummary_BecomeRunErrors()
    {
        var calls = 0;
        using var scheduler = Create(async (_, _) =>
        {
            await Task.Yield();
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("renderer gone");
            return null!;
        });

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h2");
        await scheduler.FlushAsync();

        Assert.Equal(new[] { "renderer gone", "The export returned no result." }, _runs.Select(r => r.Error));
    }

    [Fact]
    public async Task RunCompletedHandlerException_IsSwallowed()
    {
        using var scheduler = Create();
        scheduler.RunCompleted += (_, _) => throw new InvalidOperationException("ui gone");

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h1");
        await scheduler.FlushAsync();
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h2");
        await scheduler.FlushAsync();

        Assert.Equal(2, _runs.Count);
    }

    [Fact]
    public async Task HashOf_IsRecordedAsLastSuccessfulHash()
    {
        using var scheduler = Create(hashOf: _ => "disk-hash");

        scheduler.Trigger(PathA, AutoExportTrigger.Save, "editor-hash");
        await scheduler.FlushAsync();
        scheduler.Trigger(PathA, AutoExportTrigger.ExternalChange, "disk-hash");
        await scheduler.FlushAsync();

        Assert.Single(_exports);
        Assert.Equal("disk-hash", scheduler.GetLastSuccessfulHash(PathA));
    }

    [Fact]
    public async Task BlankPath_AndDisposed_AreIgnored()
    {
        var scheduler = Create();
        scheduler.Trigger("", AutoExportTrigger.Save, "h");
        scheduler.Trigger(null!, AutoExportTrigger.Save, "h");
        scheduler.Dispose();
        scheduler.Trigger(PathA, AutoExportTrigger.Save, "h");
        await scheduler.FlushAsync();
        scheduler.Dispose();

        Assert.Empty(_exports);
    }
}
