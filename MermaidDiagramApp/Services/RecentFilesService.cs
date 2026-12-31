using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Service for managing recently opened files.
    /// File-existence checks and JSON saves run on the thread pool: the async methods never touch
    /// the disk on the caller's thread, and the synchronous methods (kept for compatibility) update
    /// the list immediately and save in the background. All members are thread-safe.
    /// </summary>
    public class RecentFilesService
    {
        private const int MaxRecentFiles = 100;
        private const string RecentFilesFileName = "recent-files.json";
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        private readonly object _gate = new();
        private readonly SemaphoreSlim _saveLock = new(1, 1);
        private readonly List<RecentFileEntry> _recentFiles = new();
        private readonly string _settingsFilePath;
        private Task _lastSave = Task.CompletedTask;

        public RecentFilesService()
            : this(Path.Combine(AppEnvironment.LocalDataPath, RecentFilesFileName))
        {
        }

        /// <summary>
        /// Creates a service persisted to an explicit file (used by tests).
        /// </summary>
        internal RecentFilesService(string settingsFilePath)
        {
            _settingsFilePath = settingsFilePath ?? throw new ArgumentNullException(nameof(settingsFilePath));
            LoadRecentFiles();
        }

        /// <summary>
        /// Gets a snapshot of the recent files list (most recent first)
        /// </summary>
        public IReadOnlyList<RecentFileEntry> RecentFiles
        {
            get
            {
                lock (_gate)
                {
                    return _recentFiles.ToArray();
                }
            }
        }

        /// <summary>
        /// Adds a file to the recent files list (if it exists) and saves in the background.
        /// Prefer <see cref="AddRecentFileAsync"/> on the UI thread.
        /// </summary>
        public void AddRecentFile(string filePath)
        {
            var fullPath = TryGetFullPath(filePath);
            if (fullPath == null || !File.Exists(fullPath))
                return;

            InsertAtTop(fullPath);
            QueueSave();
        }

        /// <summary>
        /// Adds a file to the recent files list. The existence check and the save run off the
        /// calling thread. Returns false if the path is empty or the file does not exist.
        /// </summary>
        public async Task<bool> AddRecentFileAsync(string filePath)
        {
            var fullPath = TryGetFullPath(filePath);
            if (fullPath == null)
                return false;

            var exists = await Task.Run(() => File.Exists(fullPath)).ConfigureAwait(false);
            if (!exists)
                return false;

            InsertAtTop(fullPath);
            await QueueSave().ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Removes a file from the recent files list
        /// </summary>
        public void RemoveRecentFile(string filePath)
        {
            RemoveCore(filePath);
            QueueSave();
        }

        /// <summary>
        /// Removes a file from the recent files list and completes when the change is saved.
        /// </summary>
        public Task RemoveRecentFileAsync(string filePath)
        {
            RemoveCore(filePath);
            return QueueSave();
        }

        /// <summary>
        /// Clears all recent files
        /// </summary>
        public void ClearRecentFiles()
        {
            ClearCore();
            QueueSave();
        }

        /// <summary>
        /// Clears all recent files and completes when the change is saved.
        /// </summary>
        public Task ClearRecentFilesAsync()
        {
            ClearCore();
            return QueueSave();
        }

        /// <summary>
        /// Cleans up recent files list by removing non-existent files
        /// (checks on the calling thread; prefer <see cref="CleanupRecentFilesAsync"/>).
        /// </summary>
        public void CleanupRecentFiles()
        {
            var missing = FindMissing(RecentFiles);
            if (RemoveAll(missing) > 0)
            {
                QueueSave();
            }
        }

        /// <summary>
        /// Removes entries whose files no longer exist. Existence checks (which can be slow for
        /// network or removable drives) and the save run on the thread pool.
        /// Returns the number of entries removed.
        /// </summary>
        public async Task<int> CleanupRecentFilesAsync()
        {
            var snapshot = RecentFiles;
            var missing = await Task.Run(() => FindMissing(snapshot)).ConfigureAwait(false);
            var removed = RemoveAll(missing);
            if (removed > 0)
            {
                await QueueSave().ConfigureAwait(false);
            }
            return removed;
        }

        /// <summary>
        /// Completes when the most recently requested save has been written.
        /// </summary>
        public Task FlushAsync()
        {
            lock (_gate)
            {
                return _lastSave;
            }
        }

        private static string? TryGetFullPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            try
            {
                return Path.GetFullPath(filePath);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void InsertAtTop(string fullPath)
        {
            lock (_gate)
            {
                // Remove if already exists (to move to top)
                _recentFiles.RemoveAll(f => string.Equals(f.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));

                _recentFiles.Insert(0, new RecentFileEntry
                {
                    FilePath = fullPath,
                    FileName = Path.GetFileName(fullPath),
                    LastOpened = DateTime.Now
                });

                // Trim to max size
                if (_recentFiles.Count > MaxRecentFiles)
                {
                    _recentFiles.RemoveRange(MaxRecentFiles, _recentFiles.Count - MaxRecentFiles);
                }
            }
        }

        private void RemoveCore(string filePath)
        {
            lock (_gate)
            {
                _recentFiles.RemoveAll(f => string.Equals(f.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void ClearCore()
        {
            lock (_gate)
            {
                _recentFiles.Clear();
            }
        }

        private static HashSet<string> FindMissing(IEnumerable<RecentFileEntry> entries) =>
            entries
                .Where(e => !File.Exists(e.FilePath))
                .Select(e => e.FilePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        private int RemoveAll(HashSet<string> filePaths)
        {
            if (filePaths.Count == 0) return 0;
            lock (_gate)
            {
                return _recentFiles.RemoveAll(e => filePaths.Contains(e.FilePath));
            }
        }

        /// <summary>
        /// Loads the saved list. Existence is not checked here (it would hit the disk once per
        /// entry during startup); call <see cref="CleanupRecentFilesAsync"/> afterwards.
        /// </summary>
        private void LoadRecentFiles()
        {
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    var json = File.ReadAllText(_settingsFilePath);
                    var entries = JsonSerializer.Deserialize<List<RecentFileEntry>>(json);
                    if (entries != null)
                    {
                        lock (_gate)
                        {
                            _recentFiles.Clear();
                            _recentFiles.AddRange(entries
                                .Where(e => !string.IsNullOrWhiteSpace(e.FilePath))
                                .GroupBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase)
                                .Select(g => g.First())
                                .Take(MaxRecentFiles));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Log error but don't crash
                System.Diagnostics.Debug.WriteLine($"Error loading recent files: {ex.Message}");
            }
        }

        /// <summary>
        /// Starts a background save of the current list. Saves are serialized and each writes the
        /// latest snapshot, so the file always ends up matching the newest state.
        /// </summary>
        private Task QueueSave()
        {
            lock (_gate)
            {
                _lastSave = Task.Run(SaveRecentFilesAsync);
                return _lastSave;
            }
        }

        private async Task SaveRecentFilesAsync()
        {
            await _saveLock.WaitAsync().ConfigureAwait(false);
            try
            {
                string json;
                lock (_gate)
                {
                    json = JsonSerializer.Serialize(_recentFiles, JsonOptions);
                }

                var directory = Path.GetDirectoryName(_settingsFilePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // Write then swap so a crash mid-write never leaves a truncated file
                var tempPath = _settingsFilePath + ".tmp";
                await File.WriteAllTextAsync(tempPath, json).ConfigureAwait(false);
                File.Move(tempPath, _settingsFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                // Log error but don't crash
                System.Diagnostics.Debug.WriteLine($"Error saving recent files: {ex.Message}");
            }
            finally
            {
                _saveLock.Release();
            }
        }
    }

    /// <summary>
    /// Represents a recent file entry
    /// </summary>
    public class RecentFileEntry
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public DateTime LastOpened { get; set; }
    }
}
