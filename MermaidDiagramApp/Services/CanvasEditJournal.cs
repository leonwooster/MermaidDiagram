using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Per-tab canvas undo / redo (spec §6.7, C12). TextControlBox keeps one undo stack for every tab, so canvas
    /// Ctrl+Z records each applied <see cref="SourceEdit"/> here with its exact inverse. <see cref="TryUndo"/> /
    /// <see cref="TryRedo"/> hand back the edit to apply (through the host's single-undo-step apply) only when the
    /// editor still has the lines the edit expects; a mismatch means the user typed, so that tab's journal is
    /// cleared. At most <see cref="MaxEntriesPerTab"/> entries per tab (oldest dropped). Thread-safe, never throws.
    /// </summary>
    public sealed class CanvasEditJournal
    {
        public const int MaxEntriesPerTab = 100;

        private readonly object _gate = new();
        private readonly Dictionary<string, TabJournal> _tabs = new(StringComparer.Ordinal);

        /// <summary>One recorded change: <paramref name="Forward"/> redoes it, <paramref name="Inverse"/> undoes it.</summary>
        public sealed record Entry(SourceEdit Forward, SourceEdit Inverse);

        private sealed class TabJournal
        {
            public readonly LinkedList<Entry> Undo = new();
            public readonly Stack<Entry> Redo = new();
        }

        /// <summary>
        /// Records <paramref name="forward"/>, applied to <paramref name="linesBefore"/> (the editor lines before the
        /// edit). Clears the tab's redo stack. False (nothing recorded) when the tab id is blank or the edit does not
        /// match <paramref name="linesBefore"/>. Pure insertions / deletions are widened by one neighbouring line so
        /// both directions keep an expected-lines guard.
        /// </summary>
        public bool Record(string tabId, SourceEdit forward, IReadOnlyList<string> linesBefore)
        {
            if (string.IsNullOrEmpty(tabId) || forward == null || linesBefore == null) return false;
            if (!MermaidSourceEditService.MatchesExpected(linesBefore, forward)) return false;

            var widened = Widen(forward, linesBefore);
            var inverse = new SourceEdit(widened.StartLine, widened.NewLines.Count, widened.ExpectedOldLines.ToArray(), widened.NewLines.ToArray());
            lock (_gate)
            {
                if (!_tabs.TryGetValue(tabId, out var tab))
                {
                    tab = new TabJournal();
                    _tabs[tabId] = tab;
                }
                tab.Redo.Clear();
                tab.Undo.AddLast(new Entry(widened, inverse));
                while (tab.Undo.Count > MaxEntriesPerTab) tab.Undo.RemoveFirst();
            }
            return true;
        }

        /// <summary>
        /// The edit that undoes the tab's last recorded change, when <paramref name="currentLines"/> still holds its
        /// result (the entry moves to the redo stack). On a mismatch the tab's journal is cleared and false returned.
        /// False with a null edit when there is nothing to undo (the host then falls back to the editor's Undo).
        /// </summary>
        public bool TryUndo(string tabId, IReadOnlyList<string> currentLines, out SourceEdit? edit)
        {
            edit = null;
            if (string.IsNullOrEmpty(tabId) || currentLines == null) return false;
            lock (_gate)
            {
                if (!_tabs.TryGetValue(tabId, out var tab) || tab.Undo.Count == 0) return false;
                var entry = tab.Undo.Last!.Value;
                if (!MermaidSourceEditService.MatchesExpected(currentLines, entry.Inverse))
                {
                    _tabs.Remove(tabId);
                    return false;
                }
                tab.Undo.RemoveLast();
                tab.Redo.Push(entry);
                edit = entry.Inverse;
                return true;
            }
        }

        /// <summary>The edit that redoes the last undone change; same guard and clearing rules as <see cref="TryUndo"/>.</summary>
        public bool TryRedo(string tabId, IReadOnlyList<string> currentLines, out SourceEdit? edit)
        {
            edit = null;
            if (string.IsNullOrEmpty(tabId) || currentLines == null) return false;
            lock (_gate)
            {
                if (!_tabs.TryGetValue(tabId, out var tab) || tab.Redo.Count == 0) return false;
                var entry = tab.Redo.Peek();
                if (!MermaidSourceEditService.MatchesExpected(currentLines, entry.Forward))
                {
                    _tabs.Remove(tabId);
                    return false;
                }
                tab.Redo.Pop();
                tab.Undo.AddLast(entry);
                while (tab.Undo.Count > MaxEntriesPerTab) tab.Undo.RemoveFirst();
                edit = entry.Forward;
                return true;
            }
        }

        public bool CanUndo(string tabId)
        {
            lock (_gate) return !string.IsNullOrEmpty(tabId) && _tabs.TryGetValue(tabId, out var tab) && tab.Undo.Count > 0;
        }

        public bool CanRedo(string tabId)
        {
            lock (_gate) return !string.IsNullOrEmpty(tabId) && _tabs.TryGetValue(tabId, out var tab) && tab.Redo.Count > 0;
        }

        public int UndoCount(string tabId)
        {
            lock (_gate) return !string.IsNullOrEmpty(tabId) && _tabs.TryGetValue(tabId, out var tab) ? tab.Undo.Count : 0;
        }

        public int RedoCount(string tabId)
        {
            lock (_gate) return !string.IsNullOrEmpty(tabId) && _tabs.TryGetValue(tabId, out var tab) ? tab.Redo.Count : 0;
        }

        /// <summary>Forgets a tab's history (e.g. the user typed or the file was reloaded).</summary>
        public void Clear(string tabId)
        {
            if (string.IsNullOrEmpty(tabId)) return;
            lock (_gate) _tabs.Remove(tabId);
        }

        /// <summary>Forgets a closed tab.</summary>
        public void RemoveTab(string tabId) => Clear(tabId);

        /// <summary>Number of tabs with history.</summary>
        public int TabCount
        {
            get { lock (_gate) return _tabs.Count; }
        }

        /// <summary>
        /// A pure insertion (nothing removed) or deletion (nothing inserted) has no lines on one side to check, so it
        /// is widened with the line before it (or after it at the top of the document).
        /// </summary>
        private static SourceEdit Widen(SourceEdit edit, IReadOnlyList<string> before)
        {
            if (edit.RemoveLineCount > 0 && edit.NewLines.Count > 0) return edit;
            var start = edit.StartLine - 1; // 0-based
            if (start > 0)
            {
                var context = before[start - 1];
                return new SourceEdit(edit.StartLine - 1, edit.RemoveLineCount + 1,
                    new[] { context }.Concat(edit.NewLines).ToArray(), new[] { context }.Concat(edit.ExpectedOldLines).ToArray());
            }
            var after = start + edit.RemoveLineCount;
            if (after < before.Count)
            {
                var context = before[after];
                return new SourceEdit(edit.StartLine, edit.RemoveLineCount + 1,
                    edit.NewLines.Concat(new[] { context }).ToArray(), edit.ExpectedOldLines.Concat(new[] { context }).ToArray());
            }
            return edit;
        }
    }
}
