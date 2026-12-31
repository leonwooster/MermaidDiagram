using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>What Watch &amp; Auto-Export writes, where, and when (persisted by <see cref="AutoExportSettingsService"/>).</summary>
    public sealed record AutoExportProfile(BatchExportFormat Format, string OutputFolder)
    {
        public string? ThemePresetId { get; init; }
        public bool DiagramsOnly { get; init; }

        /// <summary>Pack: folder layout instead of .zip.</summary>
        public bool PackAsFolder { get; init; }

        public bool OnSave { get; init; } = true;
        public bool OnExternalChange { get; init; } = true;
    }

    /// <summary>Why an auto-export was requested.</summary>
    public enum AutoExportTrigger
    {
        Save,
        ExternalChange,

        /// <summary>"Export Now": runs without the debounce and even when the content is unchanged.</summary>
        Manual
    }

    /// <summary>One finished auto-export: the summary on success / partial failure, or the error when the export threw.</summary>
    public sealed record AutoExportRun(string SourcePath, AutoExportTrigger Trigger, DateTimeOffset StartedAt, BatchExportSummary? Summary, string? Error)
    {
        /// <summary>No exception and no failed output.</summary>
        public bool Succeeded => Error == null && Summary != null && Summary.FailedCount == 0;
    }

    /// <summary>
    /// Runs auto-exports for saved / externally changed documents:
    /// <list type="bullet">
    /// <item>triggers are debounced per path and coalesced (the latest hash and trigger win);</item>
    /// <item>single-flight per path: a trigger during a run marks the path dirty and it runs once more afterwards;</item>
    /// <item>a trigger whose content hash equals the hash of the last <b>successful</b> export of that path is skipped
    /// (<see cref="AutoExportTrigger.Manual"/> always runs, without the debounce);</item>
    /// <item>turning <see cref="IsEnabled"/> off cancels pending triggers; a run in flight completes;</item>
    /// <item>exceptions become <see cref="AutoExportRun.Error"/>: the scheduler never throws.</item>
    /// </list>
    /// <see cref="RunCompleted"/> is raised on a thread-pool thread (the UI marshals to its dispatcher).
    /// </summary>
    public sealed class AutoExportScheduler : IDisposable
    {
        public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(750);

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        private readonly object _gate = new();
        private readonly Func<string, CancellationToken, Task<BatchExportSummary>> _export;
        private readonly TimeSpan _debounce;
        private readonly Func<string, string?>? _hashOf;
        private readonly Dictionary<string, PathState> _paths = new(PathComparer);
        private readonly CancellationTokenSource _disposeCts = new();
        private bool _enabled;
        private bool _disposed;

        /// <param name="export">Exports one document (full path); its summary decides success.</param>
        /// <param name="debounce">Quiet period per path before a run (default 750 ms).</param>
        /// <param name="hashOf">Current content hash of a path at run time (e.g. of the file on disk); null or a
        /// null result uses the hash passed to <see cref="Trigger"/>. Recorded as the "last successful" hash.</param>
        public AutoExportScheduler(Func<string, CancellationToken, Task<BatchExportSummary>> export,
                                   TimeSpan? debounce = null, Func<string, string?>? hashOf = null)
        {
            _export = export ?? throw new ArgumentNullException(nameof(export));
            _debounce = debounce is { } d && d >= TimeSpan.Zero ? d : DefaultDebounce;
            _hashOf = hashOf;
        }

        /// <summary>Raised after every run that actually exported (not for skipped triggers).</summary>
        public event EventHandler<AutoExportRun>? RunCompleted;

        /// <summary>Off by default (the enabled state is session-only). Turning it off cancels pending triggers.</summary>
        public bool IsEnabled
        {
            get { lock (_gate) return _enabled; }
            set
            {
                lock (_gate)
                {
                    if (_disposed) return;
                    _enabled = value;
                    if (value) return;

                    foreach (var state in _paths.Values)
                    {
                        state.CancelTimer();
                        state.Dirty = false;
                    }
                }
            }
        }

        /// <summary>True while a path has a pending trigger or a run in flight.</summary>
        public bool IsBusy(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            lock (_gate)
            {
                return _paths.TryGetValue(path, out var state) && (state.Timer != null || state.Running != null);
            }
        }

        /// <summary>The hash of the last successful export of <paramref name="path"/>, if any.</summary>
        public string? GetLastSuccessfulHash(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            lock (_gate) return _paths.TryGetValue(path, out var state) ? state.LastSuccessHash : null;
        }

        /// <summary>Requests an export of <paramref name="path"/> (ignored while disabled). Never throws.</summary>
        public void Trigger(string path, AutoExportTrigger trigger, string contentHash)
        {
            if (string.IsNullOrWhiteSpace(path)) return;

            lock (_gate)
            {
                if (_disposed || !_enabled) return;

                if (!_paths.TryGetValue(path, out var state))
                {
                    state = new PathState(path);
                    _paths[path] = state;
                }

                var idle = state.Timer == null && state.Running == null;
                if (trigger != AutoExportTrigger.Manual && idle
                    && contentHash != null && string.Equals(contentHash, state.LastSuccessHash, StringComparison.Ordinal))
                {
                    return; // saved without a change: nothing new to export
                }

                state.LatestHash = contentHash;
                state.LatestTrigger = trigger;
                state.Force |= trigger == AutoExportTrigger.Manual;

                if (state.Running != null)
                {
                    state.Dirty = true;
                    return;
                }

                ScheduleLocked(state, trigger == AutoExportTrigger.Manual ? TimeSpan.Zero : _debounce);
            }
        }

        /// <summary>
        /// Runs every pending trigger now and waits until no run is in flight (including reruns).
        /// For tests and shutdown; never throws.
        /// </summary>
        public async Task FlushAsync()
        {
            for (var round = 0; round < 1000; round++)
            {
                List<Task> running;
                lock (_gate)
                {
                    foreach (var state in _paths.Values.Where(s => s.Timer != null && s.Running == null).ToList())
                    {
                        state.CancelTimer();
                        StartRunLocked(state);
                    }
                    running = _paths.Values.Where(s => s.Running != null).Select(s => s.Running!).ToList();
                }

                if (running.Count == 0) return;
                try
                {
                    await Task.WhenAll(running).ConfigureAwait(false);
                }
                catch
                {
                    // Runs capture their own errors; nothing to do here
                }
            }
        }

        private void ScheduleLocked(PathState state, TimeSpan delay)
        {
            if (state.Timer == null)
            {
                state.Timer = new Timer(OnTimer, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            state.DueAt = Environment.TickCount64 + (long)delay.TotalMilliseconds;
            state.Timer.Change(delay, Timeout.InfiniteTimeSpan);
        }

        private void OnTimer(object? argument)
        {
            var state = (PathState)argument!;
            lock (_gate)
            {
                if (_disposed || state.Timer == null) return;
                // A callback already queued before the timer was re-armed: the new due time still stands
                if (Environment.TickCount64 < state.DueAt - 5) return;
                state.CancelTimer();
                if (!_enabled) return;
                if (state.Running != null)
                {
                    state.Dirty = true;
                    return;
                }
                StartRunLocked(state);
            }
        }

        /// <summary>Starts a run for <paramref name="state"/> unless its latest content was already exported.</summary>
        private void StartRunLocked(PathState state)
        {
            if (!state.Force && state.LatestHash != null
                && string.Equals(state.LatestHash, state.LastSuccessHash, StringComparison.Ordinal))
            {
                return; // changed and changed back within the debounce
            }

            var trigger = state.LatestTrigger;
            var hash = state.LatestHash;
            state.Force = false;
            state.Dirty = false;
            state.Running = RunAsync(state, trigger, hash);
        }

        private async Task RunAsync(PathState state, AutoExportTrigger trigger, string? triggerHash)
        {
            await Task.Yield(); // never run the export on the caller's thread / inside the lock

            var startedAt = DateTimeOffset.Now;
            string? runHash = triggerHash;
            BatchExportSummary? summary = null;
            string? error = null;

            try
            {
                if (_hashOf != null)
                {
                    try { runHash = _hashOf(state.Path) ?? triggerHash; }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Auto-export hash failed: {ex.Message}"); }
                }

                summary = await _export(state.Path, _disposeCts.Token).ConfigureAwait(false);
                if (summary == null) error = "The export returned no result.";
            }
            catch (OperationCanceledException)
            {
                error = "The export was cancelled.";
            }
            catch (Exception ex)
            {
                error = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            }

            var run = new AutoExportRun(state.Path, trigger, startedAt, summary, error);

            lock (_gate)
            {
                if (run.Succeeded) state.LastSuccessHash = runHash;
                state.Running = null;

                if (state.Dirty && _enabled && !_disposed)
                {
                    state.Dirty = false;
                    ScheduleLocked(state, state.Force ? TimeSpan.Zero : _debounce);
                }
            }

            try
            {
                RunCompleted?.Invoke(this, run);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Auto-export RunCompleted handler failed: {ex.Message}");
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _enabled = false;
                foreach (var state in _paths.Values) state.CancelTimer();
            }

            try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }
        }

        private sealed class PathState
        {
            public PathState(string path) => Path = path;

            public string Path { get; }
            public Timer? Timer { get; set; }
            public long DueAt { get; set; }
            public Task? Running { get; set; }
            public bool Dirty { get; set; }
            public bool Force { get; set; }
            public string? LatestHash { get; set; }
            public AutoExportTrigger LatestTrigger { get; set; }
            public string? LastSuccessHash { get; set; }

            public void CancelTimer()
            {
                Timer?.Dispose();
                Timer = null;
            }
        }
    }
}
