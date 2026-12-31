using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A closed file tab that Reopen Closed Tab (Ctrl+Shift+T) can bring back: its file, its
    /// position in the tab strip when it was closed and its editor / preview scroll positions.
    /// </summary>
    public sealed record ClosedTabEntry(
        string FilePath,
        int Index = 0,
        int EditorFirstLine = 0,
        double EditorVerticalScroll = 0,
        double PreviewScrollX = 0,
        double PreviewScrollY = 0);

    /// <summary>
    /// Most-recently-closed-first stack of file tabs (up to <see cref="Capacity"/>). Untitled tabs
    /// are never recorded: their content was explicitly discarded or saved elsewhere. Closing the
    /// same file again replaces its older entry. Not thread-safe; used from the UI thread.
    /// </summary>
    public sealed class ClosedTabHistory
    {
        public const int DefaultCapacity = 20;

        /// <summary>How many entries <c>session.json</c> keeps (<see cref="Snapshot"/> default).</summary>
        public const int DefaultSessionEntries = 10;

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        // Newest first
        private readonly List<ClosedTabEntry> _entries = new();

        public ClosedTabHistory(int capacity = DefaultCapacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
        }

        public int Capacity { get; }

        public int Count => _entries.Count;

        public bool IsEmpty => _entries.Count == 0;

        /// <summary>Raised whenever the entries change (e.g. to enable or disable the menu item).</summary>
        public event EventHandler? Changed;

        /// <summary>
        /// Records a closed tab at tab-strip <paramref name="index"/>. Returns false (and records
        /// nothing) for Untitled tabs.
        /// </summary>
        public bool Push(TabState tab, int index)
        {
            if (tab == null) throw new ArgumentNullException(nameof(tab));
            if (string.IsNullOrWhiteSpace(tab.FilePath)) return false;

            return Push(new ClosedTabEntry(
                tab.FilePath,
                index,
                tab.EditorFirstLine,
                tab.EditorVerticalScroll,
                tab.ScrollLeft,
                tab.ScrollTop));
        }

        /// <summary>Records an entry (newest). An older entry for the same path is replaced.</summary>
        public bool Push(ClosedTabEntry entry)
        {
            var normalized = Normalize(entry);
            if (normalized == null) return false;

            _entries.RemoveAll(e => PathComparer.Equals(e.FilePath, normalized.FilePath));
            _entries.Insert(0, normalized);
            if (_entries.Count > Capacity) _entries.RemoveRange(Capacity, _entries.Count - Capacity);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary>The newest entry without removing it; null when empty.</summary>
        public ClosedTabEntry? Peek() => _entries.Count > 0 ? _entries[0] : null;

        /// <summary>
        /// Removes and returns the newest entry whose file is still readable. Newer entries whose
        /// files are gone are dropped on the way and listed in <paramref name="dropped"/> (for a
        /// status note). False when nothing reopenable is left.
        /// </summary>
        public bool TryPopReopenable(Func<string, bool> isReadable, out ClosedTabEntry entry, out IReadOnlyList<string> dropped)
        {
            if (isReadable == null) throw new ArgumentNullException(nameof(isReadable));

            entry = null!;
            var droppedPaths = new List<string>();
            dropped = droppedPaths;
            var changed = false;
            var found = false;

            while (_entries.Count > 0)
            {
                var candidate = _entries[0];
                _entries.RemoveAt(0);
                changed = true;

                bool readable;
                try { readable = isReadable(candidate.FilePath); }
                catch { readable = false; }

                if (readable)
                {
                    entry = candidate;
                    found = true;
                    break;
                }
                droppedPaths.Add(candidate.FilePath);
            }

            if (changed) Changed?.Invoke(this, EventArgs.Empty);
            return found;
        }

        /// <summary>Forgets the entry for <paramref name="filePath"/> (e.g. the file was opened again another way).</summary>
        public bool Remove(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            var removed = _entries.RemoveAll(e => PathComparer.Equals(e.FilePath, filePath)) > 0;
            if (removed) Changed?.Invoke(this, EventArgs.Empty);
            return removed;
        }

        public void Clear()
        {
            if (_entries.Count == 0) return;
            _entries.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The newest <paramref name="max"/> entries, newest first (for <c>session.json</c>).</summary>
        public IReadOnlyList<ClosedTabEntry> Snapshot(int max = DefaultSessionEntries) =>
            _entries.Take(System.Math.Max(0, max)).ToList();

        /// <summary>
        /// Replaces the history with saved entries (newest first). Invalid entries and duplicate
        /// paths (first wins) are skipped; at most <see cref="Capacity"/> are kept.
        /// </summary>
        public void Load(IEnumerable<ClosedTabEntry>? entries)
        {
            _entries.Clear();
            if (entries != null)
            {
                var seen = new HashSet<string>(PathComparer);
                foreach (var entry in entries)
                {
                    var normalized = Normalize(entry);
                    if (normalized == null || !seen.Add(normalized.FilePath)) continue;
                    _entries.Add(normalized);
                    if (_entries.Count >= Capacity) break;
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Where a reopened tab goes: its old index, clamped to the current tab count.</summary>
        public static int GetReinsertIndex(ClosedTabEntry entry, int tabCount)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            return System.Math.Clamp(entry.Index, 0, System.Math.Max(0, tabCount));
        }

        /// <summary>Status note for files that could not be reopened, or null when none were dropped.</summary>
        public static string? DescribeDropped(IReadOnlyList<string> droppedPaths)
        {
            if (droppedPaths == null || droppedPaths.Count == 0) return null;
            return droppedPaths.Count == 1
                ? $"“{System.IO.Path.GetFileName(droppedPaths[0])}” no longer exists"
                : $"{droppedPaths.Count} closed files no longer exist";
        }

        public const string NothingToReopenMessage = "No closed tabs to reopen";

        private static ClosedTabEntry? Normalize(ClosedTabEntry? entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.FilePath)) return null;
            static double Finite(double value) => double.IsFinite(value) ? System.Math.Max(0, value) : 0;
            return entry with
            {
                Index = System.Math.Max(0, entry.Index),
                EditorFirstLine = System.Math.Max(0, entry.EditorFirstLine),
                EditorVerticalScroll = Finite(entry.EditorVerticalScroll),
                PreviewScrollX = Finite(entry.PreviewScrollX),
                PreviewScrollY = Finite(entry.PreviewScrollY)
            };
        }
    }
}
