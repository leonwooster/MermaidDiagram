using System;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Debounce timings for a document of a given size.
/// </summary>
/// <param name="Debounce">Quiet period after the last edit before rendering.</param>
/// <param name="MaxWait">Longest a pending edit may wait while the user keeps typing.</param>
public readonly record struct PreviewDebounceTimings(TimeSpan Debounce, TimeSpan MaxWait);

/// <summary>
/// Decides when the live preview should re-render while the user types: a short debounce after
/// typing stops, a max-wait so continuous typing still refreshes periodically, and longer timings
/// for large documents. Holds no timer itself — the caller (MainWindow) arms a UI timer with the
/// returned delay — so the policy is deterministic and unit-testable.
/// </summary>
public sealed class PreviewRenderScheduler
{
    /// <summary>Documents larger than this (in characters) use <see cref="LargeTimings"/>.</summary>
    public const int LargeDocumentThreshold = 50 * 1024;

    /// <summary>Documents larger than this (in characters) use <see cref="VeryLargeTimings"/>.</summary>
    public const int VeryLargeDocumentThreshold = 100 * 1024;

    public static readonly PreviewDebounceTimings NormalTimings =
        new(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(1000));

    public static readonly PreviewDebounceTimings LargeTimings =
        new(TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(1500));

    public static readonly PreviewDebounceTimings VeryLargeTimings =
        new(TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(2500));

    private long? _firstPendingChangeMs;

    /// <summary>
    /// True while an edit is waiting to be rendered.
    /// </summary>
    public bool HasPendingChange => _firstPendingChangeMs.HasValue;

    /// <summary>
    /// Returns the debounce timings for a document of <paramref name="documentLength"/> characters.
    /// </summary>
    public static PreviewDebounceTimings GetTimings(int documentLength) => documentLength switch
    {
        > VeryLargeDocumentThreshold => VeryLargeTimings,
        > LargeDocumentThreshold => LargeTimings,
        _ => NormalTimings
    };

    /// <summary>
    /// Records an edit at <paramref name="nowMs"/> (a monotonic millisecond clock such as
    /// <see cref="Environment.TickCount64"/>) and returns how long to wait before rendering:
    /// the debounce period, capped so no edit waits longer than the max-wait since the first
    /// unrendered edit.
    /// </summary>
    public TimeSpan NotifyChange(long nowMs, int documentLength)
    {
        _firstPendingChangeMs ??= nowMs;

        var timings = GetTimings(documentLength);
        var debounceMs = (long)timings.Debounce.TotalMilliseconds;
        var maxWaitDeadline = _firstPendingChangeMs.Value + (long)timings.MaxWait.TotalMilliseconds;
        var delayMs = System.Math.Min(debounceMs, maxWaitDeadline - nowMs);

        return TimeSpan.FromMilliseconds(System.Math.Max(0, delayMs));
    }

    /// <summary>
    /// Clears the pending state. Call when a render starts (debounced or immediate).
    /// </summary>
    public void Reset()
    {
        _firstPendingChangeMs = null;
    }
}
