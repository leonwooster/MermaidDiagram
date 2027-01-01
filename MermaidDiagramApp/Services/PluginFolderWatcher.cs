using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MermaidDiagramApp.Services
{
    /// <summary>A user plugin folder changed (after the debounce).</summary>
    public sealed class PluginFolderChangedEventArgs : EventArgs
    {
        public PluginFolderChangedEventArgs(string pluginFolder, string folderName)
        {
            PluginFolder = pluginFolder;
            FolderName = folderName;
        }

        /// <summary>Full path of the plugin folder (a direct child of the plugins folder).</summary>
        public string PluginFolder { get; }

        /// <summary>The folder's name (normally the plugin id).</summary>
        public string FolderName { get; }
    }

    /// <summary>
    /// Developer Mode hot reload (spec §3.1, §4.1, C22): watches the user plugins folder (never bundled plugins) and raises
    /// <see cref="FolderChanged"/> once per plugin folder after changes stop for the debounce interval (500 ms). Changes in
    /// <c>.staging</c>, <c>.trash</c> and other dot folders are ignored. The <see cref="FileSystemWatcher"/> lives here, not
    /// in <c>MainWindow*.cs</c> (V120). Events are raised on a thread-pool thread; handlers must marshal to the UI.
    /// <see cref="NotifyRawChange"/> is the seam tests (and the watcher callbacks) use. Never throws from callbacks.
    /// </summary>
    public sealed class PluginFolderWatcher : IDisposable
    {
        public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(500);

        private readonly object _gate = new();
        private readonly string _pluginsFolder;
        private readonly TimeSpan _debounce;
        private readonly Dictionary<string, Timer> _pending = new(StringComparer.Ordinal);
        private FileSystemWatcher? _watcher;
        private bool _disposed;

        public PluginFolderWatcher(string pluginsFolder, TimeSpan? debounce = null)
        {
            if (string.IsNullOrWhiteSpace(pluginsFolder)) throw new ArgumentException("A plugins folder is required.", nameof(pluginsFolder));
            _pluginsFolder = PluginPathSafety.TrimSeparators(Path.GetFullPath(pluginsFolder));
            _debounce = debounce is { } d && d > TimeSpan.Zero ? d : DefaultDebounce;
        }

        public event EventHandler<PluginFolderChangedEventArgs>? FolderChanged;

        public string PluginsFolder => _pluginsFolder;

        public bool IsRunning
        {
            get { lock (_gate) return _watcher != null; }
        }

        /// <summary>Starts watching (creates the plugins folder if needed). False when the watcher can't start.</summary>
        public bool Start()
        {
            lock (_gate)
            {
                if (_disposed) return false;
                if (_watcher != null) return true;
                try
                {
                    Directory.CreateDirectory(_pluginsFolder);
                    var watcher = new FileSystemWatcher(_pluginsFolder)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    watcher.Changed += OnFileSystemEvent;
                    watcher.Created += OnFileSystemEvent;
                    watcher.Deleted += OnFileSystemEvent;
                    watcher.Renamed += OnRenamed;
                    watcher.Error += OnError;
                    watcher.EnableRaisingEvents = true;
                    _watcher = watcher;
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Plugin folder watcher couldn't start ({ex.GetType().Name}).");
                    return false;
                }
            }
        }

        /// <summary>Stops watching and drops pending notifications.</summary>
        public void Stop()
        {
            lock (_gate)
            {
                if (_watcher != null)
                {
                    try
                    {
                        _watcher.EnableRaisingEvents = false;
                        _watcher.Dispose();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Plugin folder watcher couldn't stop cleanly ({ex.GetType().Name}).");
                    }
                    _watcher = null;
                }
                foreach (var timer in _pending.Values) timer.Dispose();
                _pending.Clear();
            }
        }

        /// <summary>
        /// Maps a changed path to its plugin folder and (re)starts that folder's debounce timer. Paths outside the plugins
        /// folder, the folder itself and dot folders are ignored. Returns the folder name scheduled, or null.
        /// </summary>
        public string? NotifyRawChange(string? fullPath)
        {
            var name = GetPluginFolderName(_pluginsFolder, fullPath);
            if (name == null) return null;
            lock (_gate)
            {
                if (_disposed) return null;
                if (_pending.TryGetValue(name, out var timer))
                {
                    timer.Change(_debounce, Timeout.InfiniteTimeSpan);
                }
                else
                {
                    _pending[name] = new Timer(OnDebounceElapsed, name, _debounce, Timeout.InfiniteTimeSpan);
                }
            }
            return name;
        }

        /// <summary>The first segment of <paramref name="fullPath"/> below <paramref name="pluginsFolder"/>; null when outside or dot-named.</summary>
        public static string? GetPluginFolderName(string pluginsFolder, string? fullPath)
        {
            if (string.IsNullOrWhiteSpace(pluginsFolder) || string.IsNullOrWhiteSpace(fullPath)) return null;
            try
            {
                var root = PluginPathSafety.TrimSeparators(Path.GetFullPath(pluginsFolder));
                var full = Path.GetFullPath(fullPath);
                if (!PluginPathSafety.IsStrictlyInside(root, full)) return null;
                var relative = full.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var separator = relative.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
                var first = separator >= 0 ? relative.Substring(0, separator) : relative;
                if (first.Length == 0 || first.StartsWith(".", StringComparison.Ordinal)) return null;
                return first;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void OnFileSystemEvent(object sender, FileSystemEventArgs e) => NotifyRawChange(e.FullPath);

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            NotifyRawChange(e.OldFullPath);
            NotifyRawChange(e.FullPath);
        }

        private void OnError(object sender, ErrorEventArgs e)
        {
            System.Diagnostics.Debug.WriteLine($"Plugin folder watcher error ({e.GetException()?.GetType().Name}).");
        }

        private void OnDebounceElapsed(object? state)
        {
            var name = (string)state!;
            lock (_gate)
            {
                if (_pending.TryGetValue(name, out var timer))
                {
                    timer.Dispose();
                    _pending.Remove(name);
                }
                if (_disposed) return;
            }

            try
            {
                FolderChanged?.Invoke(this, new PluginFolderChangedEventArgs(Path.Combine(_pluginsFolder, name), name));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin folder change handler failed ({ex.GetType().Name}).");
            }
        }

        public void Dispose()
        {
            Stop();
            lock (_gate) _disposed = true;
        }
    }
}
