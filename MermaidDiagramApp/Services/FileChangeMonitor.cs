using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace MermaidDiagramApp.Services
{
    /// <summary>Kind of settled change reported by <see cref="FileChangeMonitor"/>.</summary>
    public enum FileChangeKind
    {
        /// <summary>The file (still) exists and may have new content.</summary>
        Changed,

        /// <summary>The file has been gone for longer than the delete grace period (deleted or moved away).</summary>
        Deleted
    }

    public sealed class FileChangeEventArgs : EventArgs
    {
        public FileChangeEventArgs(string path, FileChangeKind kind)
        {
            Path = path;
            Kind = kind;
        }

        public string Path { get; }
        public FileChangeKind Kind { get; }
    }

    /// <summary>
    /// Watches a set of files for external changes with one <see cref="FileSystemWatcher"/> per
    /// directory (shared and ref-counted by the files watched in it). Bursts of raw events per file
    /// are collapsed by a trailing debounce, so editors that save atomically (write temp file,
    /// delete/rename over the original: VS Code, Claude Code, Vim...) produce a single
    /// <see cref="FileChangeKind.Changed"/>. A file that stays missing for the delete grace period
    /// is reported as <see cref="FileChangeKind.Deleted"/>. Watcher errors (buffer overflow, network
    /// hiccups) re-create the watcher and re-check every file in that directory.
    /// <see cref="FileChanged"/> is raised on a thread-pool thread; it never says whether the content
    /// actually differs: callers compare content hashes (see <see cref="ReloadDecision"/>).
    /// </summary>
    public sealed class FileChangeMonitor : IDisposable
    {
        public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(300);
        public static readonly TimeSpan DefaultDeleteGrace = TimeSpan.FromMilliseconds(1500);

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        private readonly object _gate = new();
        private readonly TimeSpan _debounce;
        private readonly TimeSpan _deleteGrace;
        private readonly Func<string, bool> _fileExists;
        private readonly bool _useFileSystemWatchers;
        private readonly Dictionary<string, int> _fileRefCounts = new(PathComparer);
        private readonly Dictionary<string, DirectoryWatch> _directories = new(PathComparer);
        private readonly Dictionary<string, PendingCheck> _pending = new(PathComparer);
        private bool _disposed;

        public FileChangeMonitor()
            : this(DefaultDebounce, DefaultDeleteGrace)
        {
        }

        /// <param name="debounce">Quiet period after the last raw event before a file is checked.</param>
        /// <param name="deleteGrace">How long a file may be missing (atomic save in progress) before it counts as deleted.</param>
        /// <param name="fileExists">Existence check (tests can fake it); defaults to <see cref="File.Exists(string)"/>.</param>
        /// <param name="useFileSystemWatchers">False in tests that only drive <see cref="NotifyRawChange"/>.</param>
        public FileChangeMonitor(TimeSpan debounce, TimeSpan deleteGrace, Func<string, bool>? fileExists = null, bool useFileSystemWatchers = true)
        {
            if (debounce < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(debounce));
            if (deleteGrace < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(deleteGrace));
            _debounce = debounce;
            _deleteGrace = deleteGrace;
            _fileExists = fileExists ?? File.Exists;
            _useFileSystemWatchers = useFileSystemWatchers;
        }

        /// <summary>Raised (on a thread-pool thread) once a burst of changes to a watched file settles.</summary>
        public event EventHandler<FileChangeEventArgs>? FileChanged;

        /// <summary>Raised when a directory watcher failed and was re-created (for logging).</summary>
        public event EventHandler<string>? WatcherRecovered;

        /// <summary>Files currently watched (full paths).</summary>
        public IReadOnlyCollection<string> WatchedFiles
        {
            get { lock (_gate) return _fileRefCounts.Keys.ToList(); }
        }

        /// <summary>Number of directory watchers in use (one per distinct directory).</summary>
        public int DirectoryWatcherCount
        {
            get { lock (_gate) return _directories.Count; }
        }

        public bool IsWatching(string path)
        {
            var full = Normalize(path);
            if (full == null) return false;
            lock (_gate) return _fileRefCounts.ContainsKey(full);
        }

        /// <summary>
        /// Starts watching <paramref name="path"/> (ref-counted: every Watch needs a matching
        /// <see cref="Unwatch"/>). Returns false for paths that can't be watched.
        /// </summary>
        public bool Watch(string path)
        {
            var full = Normalize(path);
            var directory = full == null ? null : Path.GetDirectoryName(full);
            if (full == null || string.IsNullOrEmpty(directory)) return false;

            lock (_gate)
            {
                if (_disposed) return false;

                if (_fileRefCounts.TryGetValue(full, out var count))
                {
                    _fileRefCounts[full] = count + 1;
                    return true;
                }

                if (!_directories.TryGetValue(directory, out var watch))
                {
                    watch = new DirectoryWatch(directory);
                    _directories[directory] = watch;
                    if (_useFileSystemWatchers) StartWatcher(watch);
                }

                watch.Files.Add(full);
                _fileRefCounts[full] = 1;
                return true;
            }
        }

        /// <summary>Stops watching one reference of <paramref name="path"/>; the directory watcher goes when its last file does.</summary>
        public void Unwatch(string path)
        {
            var full = Normalize(path);
            if (full == null) return;

            lock (_gate)
            {
                if (!_fileRefCounts.TryGetValue(full, out var count)) return;
                if (count > 1)
                {
                    _fileRefCounts[full] = count - 1;
                    return;
                }

                _fileRefCounts.Remove(full);
                CancelPending(full);

                var directory = Path.GetDirectoryName(full);
                if (directory != null && _directories.TryGetValue(directory, out var watch))
                {
                    watch.Files.Remove(full);
                    if (watch.Files.Count == 0)
                    {
                        StopWatcher(watch);
                        _directories.Remove(directory);
                    }
                }
            }
        }

        /// <summary>
        /// Makes the watched set exactly <paramref name="paths"/> (each path watched once).
        /// Used when tabs open, close or change their file.
        /// </summary>
        public void SetWatchedFiles(IEnumerable<string> paths)
        {
            var wanted = new HashSet<string>(PathComparer);
            foreach (var path in paths ?? Enumerable.Empty<string>())
            {
                var full = Normalize(path);
                if (full != null) wanted.Add(full);
            }

            List<string> current;
            lock (_gate) current = _fileRefCounts.Keys.ToList();

            foreach (var path in current.Where(p => !wanted.Contains(p)))
            {
                lock (_gate) _fileRefCounts[path] = 1; // drop every reference
                Unwatch(path);
            }
            foreach (var path in wanted.Where(p => !current.Contains(p, PathComparer)))
            {
                Watch(path);
            }
        }

        /// <summary>
        /// Treats <paramref name="path"/> as touched (raw watcher event, or an explicit re-check such
        /// as window activation): it is checked once after the debounce. Ignored if not watched.
        /// </summary>
        public void NotifyRawChange(string path)
        {
            var full = Normalize(path);
            if (full == null) return;

            lock (_gate)
            {
                if (_disposed || !_fileRefCounts.ContainsKey(full)) return;

                if (_pending.TryGetValue(full, out var pending))
                {
                    // Restart the quiet period (also cancels a running delete-grace wait)
                    pending.InDeleteGrace = false;
                    pending.Timer.Change(_debounce, Timeout.InfiniteTimeSpan);
                    return;
                }

                pending = new PendingCheck(full);
                pending.Timer = new Timer(OnPendingTimer, pending, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _pending[full] = pending;
                pending.Timer.Change(_debounce, Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>Re-checks every watched file (window activation, resume, missed events on network drives).</summary>
        public void RequestCheckAll()
        {
            foreach (var path in WatchedFiles)
            {
                NotifyRawChange(path);
            }
        }

        private void OnPendingTimer(object? state)
        {
            var pending = (PendingCheck)state!;
            FileChangeKind? kind = null;

            lock (_gate)
            {
                if (_disposed || !_pending.TryGetValue(pending.Path, out var current) || !ReferenceEquals(current, pending)) return;

                bool exists;
                try { exists = _fileExists(pending.Path); }
                catch { exists = false; }

                if (exists)
                {
                    kind = FileChangeKind.Changed;
                }
                else if (!pending.InDeleteGrace && _deleteGrace > TimeSpan.Zero)
                {
                    // Possibly mid atomic-save (deleted, not yet renamed back): wait a little longer
                    pending.InDeleteGrace = true;
                    pending.Timer.Change(_deleteGrace, Timeout.InfiniteTimeSpan);
                    return;
                }
                else
                {
                    kind = FileChangeKind.Deleted;
                }

                _pending.Remove(pending.Path);
                pending.Timer.Dispose();
            }

            try
            {
                FileChanged?.Invoke(this, new FileChangeEventArgs(pending.Path, kind!.Value));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"FileChanged handler failed: {ex.Message}");
            }
        }

        private void CancelPending(string path)
        {
            if (_pending.TryGetValue(path, out var pending))
            {
                pending.Timer.Dispose();
                _pending.Remove(path);
            }
        }

        #region FileSystemWatcher

        private void StartWatcher(DirectoryWatch watch)
        {
            try
            {
                if (!Directory.Exists(watch.Directory)) return;

                // No filter: atomic saves create/rename temp files next to the target, and one
                // watcher serves every open file in the folder. FileName catches rename-over and
                // delete; LastWrite/Size catch in-place writes.
                var watcher = new FileSystemWatcher(watch.Directory)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                    InternalBufferSize = 64 * 1024
                };
                watcher.Changed += OnWatcherEvent;
                watcher.Created += OnWatcherEvent;
                watcher.Deleted += OnWatcherEvent;
                watcher.Renamed += OnWatcherRenamed;
                watcher.Error += (s, e) => OnWatcherError(watch, e.GetException());
                watcher.EnableRaisingEvents = true;
                watch.Watcher = watcher;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not watch '{watch.Directory}': {ex.Message}");
                watch.Watcher = null;
            }
        }

        private static void StopWatcher(DirectoryWatch watch)
        {
            var watcher = watch.Watcher;
            watch.Watcher = null;
            if (watcher == null) return;
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error disposing watcher: {ex.Message}");
            }
        }

        private void OnWatcherEvent(object sender, FileSystemEventArgs e) => NotifyRawChange(e.FullPath);

        private void OnWatcherRenamed(object sender, RenamedEventArgs e)
        {
            // Rename *to* a watched name = new content (atomic save); rename *away* = maybe moved/deleted
            NotifyRawChange(e.FullPath);
            NotifyRawChange(e.OldFullPath);
        }

        /// <summary>
        /// Buffer overflow / folder unavailable: re-create the directory's watcher and re-check
        /// all of its files, since changes may have been missed.
        /// </summary>
        internal void OnWatcherError(DirectoryWatch watch, Exception? error)
        {
            List<string> files;
            lock (_gate)
            {
                if (_disposed || !_directories.TryGetValue(watch.Directory, out var current) || !ReferenceEquals(current, watch)) return;
                StopWatcher(watch);
                if (_useFileSystemWatchers) StartWatcher(watch);
                files = watch.Files.ToList();
            }

            WatcherRecovered?.Invoke(this, $"{watch.Directory}: {error?.Message ?? "unknown error"}");
            foreach (var file in files)
            {
                NotifyRawChange(file);
            }
        }

        /// <summary>Simulates a watcher failure for the directory of <paramref name="path"/> (tests).</summary>
        internal void SimulateWatcherError(string path)
        {
            var full = Normalize(path);
            var directory = full == null ? null : Path.GetDirectoryName(full);
            DirectoryWatch? watch;
            lock (_gate)
            {
                if (directory == null || !_directories.TryGetValue(directory, out watch)) return;
            }
            OnWatcherError(watch, new InternalBufferOverflowException());
        }

        #endregion

        private static string? Normalize(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is System.Security.SecurityException)
            {
                return null;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;

                foreach (var pending in _pending.Values) pending.Timer.Dispose();
                _pending.Clear();
                foreach (var watch in _directories.Values) StopWatcher(watch);
                _directories.Clear();
                _fileRefCounts.Clear();
            }
        }

        internal sealed class DirectoryWatch
        {
            public DirectoryWatch(string directory) => Directory = directory;
            public string Directory { get; }
            public HashSet<string> Files { get; } = new(PathComparer);
            public FileSystemWatcher? Watcher { get; set; }
        }

        private sealed class PendingCheck
        {
            public PendingCheck(string path) => Path = path;
            public string Path { get; }
            public Timer Timer { get; set; } = null!;
            public bool InDeleteGrace { get; set; }
        }
    }
}
