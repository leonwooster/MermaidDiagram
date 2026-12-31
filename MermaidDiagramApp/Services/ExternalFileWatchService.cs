using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>A real content change (or deletion) of a watched file. <paramref name="ContentHash"/> is null when deleted.</summary>
    public sealed record ExternalFileChange(string Path, FileChangeKind Kind, string? ContentHash);

    /// <summary>
    /// Content-aware file watching for Watch &amp; Auto-Export (GUI) and <c>--watch</c> (CLI):
    /// <list type="bullet">
    /// <item><see cref="WatchFiles"/>: an exact set of files, through an owned <see cref="FileChangeMonitor"/>
    /// (per-directory watchers, atomic-save aware, delete grace).</item>
    /// <item><see cref="WatchFolder"/>: one recursive <see cref="FileSystemWatcher"/> (IncludeSubdirectories)
    /// for a whole folder, filtered by an include predicate, ignoring everything under the output
    /// folder so exports never retrigger themselves. A buffer overflow re-arms the watcher and re-hashes
    /// the matching files.</item>
    /// </list>
    /// <see cref="Changed"/> is raised (on a thread-pool thread) only when the SHA-256 of the file
    /// (<see cref="ContentHasher"/>) differs from the last known hash for that path and isn't one of our
    /// own writes announced with <see cref="RegisterSelfWrite"/> within <see cref="SelfWriteWindow"/>.
    /// A deleted file is reported once. Never throws from watcher callbacks.
    /// </summary>
    public sealed class ExternalFileWatchService : IDisposable
    {
        public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(500);
        public static readonly TimeSpan SelfWriteWindow = TimeSpan.FromSeconds(10);

        /// <summary>Folder mode never primes more files than this (a huge tree is still watched, just not pre-hashed).</summary>
        internal const int MaxPrimedFiles = 20000;

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        private readonly object _gate = new();
        private readonly TimeSpan _debounce;
        private readonly TimeSpan _deleteGrace;
        private readonly Func<string, Task<string?>> _readText;
        private readonly bool _customReader;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Func<string, bool> _fileExists;
        private readonly bool _useFileSystemWatchers;
        private readonly FileChangeMonitor _monitor;

        // Last known content hash per path; a null value means "known to be deleted"
        private readonly Dictionary<string, string?> _known = new(PathComparer);
        private readonly Dictionary<string, List<SelfWrite>> _selfWrites = new(PathComparer);
        private readonly Dictionary<string, PendingCheck> _pending = new(PathComparer);

        private string? _folder;
        private Func<string, bool>? _include;
        private string? _excludeDirectory;
        private FileSystemWatcher? _folderWatcher;
        private bool _disposed;

        /// <param name="debounce">Quiet period after the last raw event before a file is hashed (default 500 ms).</param>
        /// <param name="readText">Reads a file; null when it is missing or can't be read. Defaults to the file system.</param>
        /// <param name="clock">Current time for the self-write window (tests fake it).</param>
        /// <param name="useFileSystemWatchers">False in tests that only drive <see cref="NotifyRawChange"/>.</param>
        public ExternalFileWatchService(TimeSpan? debounce = null, Func<string, Task<string?>>? readText = null,
                                        Func<DateTimeOffset>? clock = null, bool useFileSystemWatchers = true)
            : this(debounce, readText, clock, useFileSystemWatchers, fileExists: null, deleteGrace: null)
        {
        }

        /// <param name="fileExists">Existence check that tells "deleted" from "unreadable" (tests fake it).</param>
        /// <param name="deleteGrace">How long a missing file may stay missing (atomic save) before it counts as deleted.</param>
        internal ExternalFileWatchService(TimeSpan? debounce, Func<string, Task<string?>>? readText, Func<DateTimeOffset>? clock,
                                          bool useFileSystemWatchers, Func<string, bool>? fileExists, TimeSpan? deleteGrace)
        {
            _debounce = debounce is { } d && d >= TimeSpan.Zero ? d : DefaultDebounce;
            _deleteGrace = deleteGrace is { } g && g >= TimeSpan.Zero ? g : FileChangeMonitor.DefaultDeleteGrace;
            _readText = readText ?? ReadFileAsync;
            _customReader = readText != null;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _fileExists = fileExists ?? File.Exists;
            _useFileSystemWatchers = useFileSystemWatchers;

            _monitor = new FileChangeMonitor(_debounce, _deleteGrace, SafeExists, useFileSystemWatchers);
            _monitor.FileChanged += (_, e) => _ = EvaluateAsync(e.Path);
        }

        /// <summary>Raised on a thread-pool thread, only for real content changes and deletions.</summary>
        public event EventHandler<ExternalFileChange>? Changed;

        /// <summary>The watched folder (full path), or null when not in folder mode.</summary>
        public string? WatchedFolder
        {
            get { lock (_gate) return _folder; }
        }

        /// <summary>Makes the exact-file watch set <paramref name="paths"/> (delegates to <see cref="FileChangeMonitor.SetWatchedFiles"/>).</summary>
        public void WatchFiles(IEnumerable<string> paths)
        {
            lock (_gate)
            {
                if (_disposed) return;
            }
            _monitor.SetWatchedFiles(paths ?? Enumerable.Empty<string>());
        }

        /// <summary>
        /// Watches <paramref name="folder"/> and everything below it (replacing any previous folder).
        /// Only paths for which <paramref name="include"/> returns true count; anything under
        /// <paramref name="excludeDirectory"/> (the output root) is ignored. The included files present
        /// now become the baseline (their current hashes), unless <see cref="SetKnownHash"/> already set one.
        /// Returns false when the folder doesn't exist or can't be watched.
        /// </summary>
        public bool WatchFolder(string folder, Func<string, bool> include, string? excludeDirectory)
        {
            if (include == null) throw new ArgumentNullException(nameof(include));
            var full = Normalize(folder);
            if (full == null) return false;
            if (_useFileSystemWatchers && !SafeDirectoryExists(full)) return false;

            lock (_gate)
            {
                if (_disposed) return false;
                StopFolderWatcherLocked();
                _folder = TrimSeparators(full);
                _include = include;
                var exclude = string.IsNullOrWhiteSpace(excludeDirectory) ? null : Normalize(excludeDirectory);
                _excludeDirectory = exclude == null ? null : TrimSeparators(exclude);
            }

            PrimeBaselines(full);

            lock (_gate)
            {
                if (_disposed) return false;
                if (_useFileSystemWatchers && !StartFolderWatcherLocked()) return false;
            }
            return true;
        }

        /// <summary>
        /// Announces our own write of <paramref name="contentHash"/> to <paramref name="path"/> (call
        /// before saving): the matching change within <see cref="SelfWriteWindow"/> is swallowed and
        /// becomes the known hash.
        /// </summary>
        public void RegisterSelfWrite(string path, string contentHash)
        {
            var full = Normalize(path);
            if (full == null || string.IsNullOrEmpty(contentHash)) return;
            lock (_gate)
            {
                if (!_selfWrites.TryGetValue(full, out var list))
                {
                    list = new List<SelfWrite>();
                    _selfWrites[full] = list;
                }
                list.Add(new SelfWrite(contentHash, _clock() + SelfWriteWindow));
            }
        }

        /// <summary>Sets the baseline hash of <paramref name="path"/> (after loading or exporting it).</summary>
        public void SetKnownHash(string path, string contentHash)
        {
            var full = Normalize(path);
            if (full == null || string.IsNullOrEmpty(contentHash)) return;
            lock (_gate) _known[full] = contentHash;
        }

        /// <summary>
        /// Treats <paramref name="path"/> as touched (raw watcher event, tests, window activation
        /// re-check): it is hashed once after the debounce. Ignored unless it is a watched file or an
        /// included path inside the watched folder.
        /// </summary>
        internal void NotifyRawChange(string path)
        {
            var full = Normalize(path);
            if (full == null) return;

            if (IsInWatchedFolder(full))
            {
                ScheduleFolderCheck(full);
            }
            else
            {
                _monitor.NotifyRawChange(full);
            }
        }

        #region Evaluation

        private async Task EvaluateAsync(string path)
        {
            try
            {
                string? text;
                try { text = await _readText(path).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Could not read '{path}': {ex.Message}");
                    text = null;
                }

                ExternalFileChange? change;
                if (text != null)
                {
                    change = Decide(path, ContentHasher.Hash(text));
                }
                else if (!SafeExists(path))
                {
                    change = Decide(path, null);
                }
                else
                {
                    return; // exists but unreadable (locked mid-save): the writer's next event retries
                }

                if (change != null) Raise(change);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"External change check failed for '{path}': {ex.Message}");
            }
        }

        /// <summary>Compares with the known hash and pending self-writes; returns the change to report, if any.</summary>
        private ExternalFileChange? Decide(string path, string? hash)
        {
            lock (_gate)
            {
                if (_disposed) return null;

                var hadKnown = _known.TryGetValue(path, out var known);
                if (hash == null)
                {
                    if (hadKnown && known == null) return null; // already reported as deleted
                    _known[path] = null;
                    return new ExternalFileChange(path, FileChangeKind.Deleted, null);
                }

                if (hadKnown && string.Equals(known, hash, StringComparison.Ordinal)) return null;

                if (ConsumeSelfWrite(path, hash))
                {
                    _known[path] = hash;
                    return null;
                }

                _known[path] = hash;
                return new ExternalFileChange(path, FileChangeKind.Changed, hash);
            }
        }

        /// <summary>Drops expired self-writes of <paramref name="path"/> and consumes the one matching <paramref name="hash"/>.</summary>
        private bool ConsumeSelfWrite(string path, string hash)
        {
            if (!_selfWrites.TryGetValue(path, out var list)) return false;

            var now = _clock();
            list.RemoveAll(w => w.ExpiresAt < now);
            var index = list.FindIndex(w => string.Equals(w.Hash, hash, StringComparison.Ordinal));
            if (index >= 0) list.RemoveAt(index);
            if (list.Count == 0) _selfWrites.Remove(path);
            return index >= 0;
        }

        private void Raise(ExternalFileChange change)
        {
            try
            {
                Changed?.Invoke(this, change);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ExternalFileWatchService.Changed handler failed: {ex.Message}");
            }
        }

        #endregion

        #region Folder mode

        private bool IsInWatchedFolder(string fullPath)
        {
            Func<string, bool>? include;
            lock (_gate)
            {
                if (_disposed || _folder == null) return false;
                if (!IsUnder(fullPath, _folder)) return false;
                if (_excludeDirectory != null && IsUnder(fullPath, _excludeDirectory)) return false;
                include = _include;
            }

            try
            {
                return include != null && include(fullPath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Include filter failed for '{fullPath}': {ex.Message}");
                return false;
            }
        }

        /// <summary>Per-path trailing debounce; a missing file gets the delete grace before it counts as deleted.</summary>
        private void ScheduleFolderCheck(string path)
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (_pending.TryGetValue(path, out var pending))
                {
                    pending.InDeleteGrace = false;
                    pending.Timer.Change(_debounce, Timeout.InfiniteTimeSpan);
                    return;
                }

                pending = new PendingCheck(path);
                pending.Timer = new Timer(OnFolderTimer, pending, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _pending[path] = pending;
                pending.Timer.Change(_debounce, Timeout.InfiniteTimeSpan);
            }
        }

        private void OnFolderTimer(object? state)
        {
            var pending = (PendingCheck)state!;
            lock (_gate)
            {
                if (_disposed || !_pending.TryGetValue(pending.Path, out var current) || !ReferenceEquals(current, pending)) return;

                if (!SafeExists(pending.Path) && !pending.InDeleteGrace && _deleteGrace > TimeSpan.Zero
                    && !(_known.TryGetValue(pending.Path, out var known) && known == null))
                {
                    // Possibly mid atomic-save (deleted, not yet renamed back): wait a little longer
                    pending.InDeleteGrace = true;
                    pending.Timer.Change(_deleteGrace, Timeout.InfiniteTimeSpan);
                    return;
                }

                _pending.Remove(pending.Path);
                pending.Timer.Dispose();
            }

            _ = EvaluateAsync(pending.Path);
        }

        /// <summary>Hashes the included files present now as the baseline (existing baselines win).</summary>
        private void PrimeBaselines(string folder)
        {
            foreach (var file in EnumerateIncluded(folder).Take(MaxPrimedFiles))
            {
                string? text;
                try
                {
                    if (_customReader)
                    {
                        // Never block on a custom reader: only a synchronously completed read primes
                        var task = _readText(file);
                        text = task.IsCompletedSuccessfully ? task.Result : null;
                    }
                    else
                    {
                        text = ReadFileSync(file);
                    }
                }
                catch (Exception)
                {
                    text = null;
                }
                if (text == null) continue;

                var hash = ContentHasher.Hash(text);
                lock (_gate) _known.TryAdd(file, hash);
            }
        }

        private IEnumerable<string> EnumerateIncluded(string folder)
        {
            IEnumerable<string> files;
            try
            {
                if (!SafeDirectoryExists(folder)) return Enumerable.Empty<string>();
                files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return Enumerable.Empty<string>();
            }

            return SafeEnumerate(files).Where(IsInWatchedFolder);
        }

        private static IEnumerable<string> SafeEnumerate(IEnumerable<string> source)
        {
            using var enumerator = source.GetEnumerator();
            while (true)
            {
                string current;
                try
                {
                    if (!enumerator.MoveNext()) yield break;
                    current = enumerator.Current;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    yield break;
                }
                yield return current;
            }
        }

        private bool StartFolderWatcherLocked()
        {
            if (_folder == null) return false;
            try
            {
                // One recursive watcher for the whole tree. FileName/DirectoryName catch creates,
                // deletes and renames (atomic saves, moved folders); LastWrite/Size catch in-place writes.
                var watcher = new FileSystemWatcher(_folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024
                };
                watcher.Changed += OnFolderEvent;
                watcher.Created += OnFolderEvent;
                watcher.Deleted += OnFolderEvent;
                watcher.Renamed += OnFolderRenamed;
                watcher.Error += (s, e) => OnFolderWatcherError(e.GetException());
                watcher.EnableRaisingEvents = true;
                _folderWatcher = watcher;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not watch folder '{_folder}': {ex.Message}");
                _folderWatcher = null;
                return false;
            }
        }

        private void StopFolderWatcherLocked()
        {
            var watcher = _folderWatcher;
            _folderWatcher = null;
            if (watcher == null) return;
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error disposing folder watcher: {ex.Message}");
            }
        }

        private void OnFolderEvent(object sender, FileSystemEventArgs e) => OnFolderPath(e.FullPath);

        private void OnFolderRenamed(object sender, RenamedEventArgs e)
        {
            OnFolderPath(e.FullPath);
            OnFolderPath(e.OldFullPath);
        }

        /// <summary>A file event goes to its debounce; a directory event (moved / deleted folder) touches the files in it.</summary>
        private void OnFolderPath(string path)
        {
            try
            {
                var full = Normalize(path);
                if (full == null) return;

                if (SafeDirectoryExists(full))
                {
                    foreach (var file in EnumerateIncluded(full).Take(MaxPrimedFiles)) ScheduleFolderCheck(file);
                    return;
                }

                if (IsInWatchedFolder(full))
                {
                    ScheduleFolderCheck(full);
                    return;
                }

                // Possibly a folder that was deleted or moved away: re-check the known files below it
                List<string> below;
                var prefix = TrimSeparators(full);
                lock (_gate) below = _known.Where(k => k.Value != null && IsUnder(k.Key, prefix)).Select(k => k.Key).ToList();
                foreach (var file in below) ScheduleFolderCheck(file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Folder watch event failed for '{path}': {ex.Message}");
            }
        }

        /// <summary>
        /// Buffer overflow / folder unavailable: re-arm the watcher and re-check every included file
        /// (and every known file, so deletions are noticed), since events may have been missed.
        /// </summary>
        internal void OnFolderWatcherError(Exception? error)
        {
            string? folder;
            List<string> known;
            lock (_gate)
            {
                if (_disposed || _folder == null) return;
                StopFolderWatcherLocked();
                if (_useFileSystemWatchers) StartFolderWatcherLocked();
                folder = _folder;
                known = _known.Where(k => k.Value != null && IsUnder(k.Key, folder)).Select(k => k.Key).ToList();
            }

            System.Diagnostics.Debug.WriteLine($"Folder watcher recovered ({folder}): {error?.Message ?? "unknown error"}");
            var paths = new HashSet<string>(EnumerateIncluded(folder), PathComparer);
            paths.UnionWith(known);
            foreach (var path in paths) ScheduleFolderCheck(path);
        }

        #endregion

        #region Helpers

        private bool SafeExists(string path)
        {
            try { return _fileExists(path); }
            catch { return false; }
        }

        private static bool SafeDirectoryExists(string path)
        {
            try { return Directory.Exists(path); }
            catch { return false; }
        }

        private static bool IsUnder(string path, string directory) =>
            path.Equals(directory, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(directory + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private static string TrimSeparators(string path)
        {
            var root = Path.GetPathRoot(path) ?? string.Empty;
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }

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

        private static async Task<string?> ReadFileAsync(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static string? ReadFileSync(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        #endregion

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;

                foreach (var pending in _pending.Values) pending.Timer.Dispose();
                _pending.Clear();
                StopFolderWatcherLocked();
                _folder = null;
                _include = null;
            }
            _monitor.Dispose();
        }

        private readonly record struct SelfWrite(string Hash, DateTimeOffset ExpiresAt);

        private sealed class PendingCheck
        {
            public PendingCheck(string path) => Path = path;
            public string Path { get; }
            public Timer Timer { get; set; } = null!;
            public bool InDeleteGrace { get; set; }
        }
    }
}
