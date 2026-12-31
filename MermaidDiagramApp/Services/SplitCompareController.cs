using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>What the compare pane is showing right now.</summary>
    public enum CompareDisplay
    {
        /// <summary>Nothing picked (or the compared tab was closed): the empty state.</summary>
        Empty,

        /// <summary>Another open tab.</summary>
        Tab,

        /// <summary>A read-only reference file that is not open as a tab.</summary>
        File
    }

    /// <summary>Kind of a Compare target picker entry.</summary>
    public enum CompareTargetKind
    {
        Tab,
        File,

        /// <summary>"Open reference file…"</summary>
        Browse
    }

    /// <summary>One entry of the Compare target picker.</summary>
    public sealed record CompareTargetCandidate(string DisplayName, string Detail, CompareTargetKind Kind, Guid? TabId = null, string? FilePath = null);

    /// <summary>
    /// Pure state machine behind Split Compare (§3.1.2): which tab or reference file is compared
    /// with the active tab, the view (preview / source) and the pane ratio. The host owns the
    /// columns and WebView2; it forwards tab events here and redraws on <see cref="StateChanged"/>.
    /// </summary>
    public sealed class SplitCompareController
    {
        /// <summary>Reference files larger than this are not loaded.</summary>
        public const long MaxReferenceFileBytes = 5 * 1024 * 1024;

        /// <summary>Minimum width of the compare column while open.</summary>
        public const double MinPaneWidth = 240;

        public const string BuilderModeMessage = "Split Compare is unavailable in Diagram Builder";
        public const string FileTooLargeMessage = "File too large to compare";
        public const string EmptyStateMessage = "Pick an open tab or a reference file to compare";
        public const string BrowseDisplayName = "Open reference file…";

        public bool IsOpen { get; private set; }

        public CompareDisplay Display { get; private set; } = CompareDisplay.Empty;

        /// <summary>The compared tab while <see cref="Display"/> is <see cref="CompareDisplay.Tab"/>.</summary>
        public Guid? TargetTabId { get; private set; }

        /// <summary>The reference file while <see cref="Display"/> is <see cref="CompareDisplay.File"/>.</summary>
        public string? ReferenceFilePath { get; private set; }

        /// <summary>The tab compared most recently; reused by the next <see cref="Open"/> when still open.</summary>
        public Guid? LastTargetTabId { get; private set; }

        public CompareViewMode View { get; private set; } = CompareViewMode.Preview;

        public double Ratio { get; private set; } = SplitCompareSession.DefaultRatio;

        /// <summary>Swap is only possible with a compared tab (never with a reference file).</summary>
        public bool CanSwap => IsOpen && Display == CompareDisplay.Tab && TargetTabId.HasValue;

        public event EventHandler? StateChanged;

        /// <summary>
        /// Opens the pane. The target is <paramref name="explicitTabId"/> (tab menu "Compare with
        /// Active Tab"), else the last compared tab if it is still open, else the most recently
        /// active other tab (<paramref name="mruIds"/>, newest first), else the empty state.
        /// </summary>
        public void Open(Guid? explicitTabId, IReadOnlyList<TabState> tabs, Guid? activeId, IReadOnlyList<Guid>? mruIds = null)
        {
            if (tabs == null) throw new ArgumentNullException(nameof(tabs));

            Guid? target = null;
            if (explicitTabId is { } id && id != activeId && tabs.Any(t => t.Id == id))
            {
                target = id;
            }
            target ??= PickDefaultTarget(tabs, activeId, mruIds, LastTargetTabId);

            IsOpen = true;
            if (target.HasValue) ShowTab(target.Value);
            else if (Display != CompareDisplay.File || ReferenceFilePath == null) ShowEmpty();
            Raise();
        }

        /// <summary>Opens the pane on a reference file (already size-checked by the host).</summary>
        public void OpenReferenceFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A file path is required.", nameof(filePath));

            IsOpen = true;
            Display = CompareDisplay.File;
            ReferenceFilePath = filePath;
            TargetTabId = null;
            Raise();
        }

        /// <summary>Compares with another tab (picker selection). Ignored for the active tab.</summary>
        public bool SetTargetTab(Guid tabId, Guid? activeId)
        {
            if (tabId == activeId) return false;
            ShowTab(tabId);
            Raise();
            return true;
        }

        /// <summary>Closes the pane, remembering the compared tab for the next open.</summary>
        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            Raise();
        }

        /// <summary>
        /// The active tab changed. If the new active tab is the compared one, the pane swaps to show
        /// the previously active tab (rule 2). Returns true when the target changed.
        /// </summary>
        public bool OnActiveTabChanged(Guid? newActiveId, Guid? previousActiveId)
        {
            if (!IsOpen || Display != CompareDisplay.Tab || TargetTabId != newActiveId || newActiveId == null) return false;

            if (previousActiveId.HasValue && previousActiveId != newActiveId) ShowTab(previousActiveId.Value);
            else ShowEmpty();
            Raise();
            return true;
        }

        /// <summary>A tab was closed: the pane shows the empty state if it was the compared tab (rule 3); it never closes itself.</summary>
        public bool OnTabClosed(Guid tabId)
        {
            if (LastTargetTabId == tabId) LastTargetTabId = null;
            if (Display != CompareDisplay.Tab || TargetTabId != tabId) return false;

            ShowEmpty();
            Raise();
            return true;
        }

        /// <summary>The reference file can no longer be read (deleted / moved): back to the empty state.</summary>
        public bool OnReferenceFileMissing()
        {
            if (Display != CompareDisplay.File) return false;
            ShowEmpty();
            Raise();
            return true;
        }

        /// <summary>
        /// "Make this the active tab": returns the tab the host should activate (the compared tab),
        /// or null when swapping is not possible. The host's activation then triggers
        /// <see cref="OnActiveTabChanged"/>, which puts the previously active tab in the pane.
        /// </summary>
        public Guid? GetSwapTarget() => CanSwap ? TargetTabId : null;

        public void SetView(CompareViewMode view)
        {
            if (View == view) return;
            View = view;
            Raise();
        }

        /// <summary>Stores a new pane ratio (splitter drag), clamped to 0.25–0.75.</summary>
        public void SetRatio(double ratio)
        {
            var clamped = SplitCompareSession.ClampRatio(ratio);
            if (System.Math.Abs(clamped - Ratio) < 1e-9) return;
            Ratio = clamped;
            Raise();
        }

        /// <summary>
        /// The target used when none is given: the remembered tab when still open and not active,
        /// else the most recently active other tab, else the first other tab in strip order (so a
        /// second tab is always offered), else null.
        /// </summary>
        public static Guid? PickDefaultTarget(IReadOnlyList<TabState> tabs, Guid? activeId, IReadOnlyList<Guid>? mruIds, Guid? rememberedId = null)
        {
            if (tabs == null) throw new ArgumentNullException(nameof(tabs));

            bool IsCandidate(Guid id) => id != activeId && tabs.Any(t => t.Id == id);

            if (rememberedId is { } remembered && IsCandidate(remembered)) return remembered;
            if (mruIds != null)
            {
                foreach (var id in mruIds)
                {
                    if (IsCandidate(id)) return id;
                }
            }
            return tabs.FirstOrDefault(t => t.Id != activeId)?.Id;
        }

        /// <summary>
        /// Picker entries: every open tab except the active one (strip order), the current reference
        /// file if any, then "Open reference file…". Untitled tabs show "Untitled".
        /// </summary>
        public IReadOnlyList<CompareTargetCandidate> BuildTargetCandidates(IReadOnlyList<TabState> tabs, Guid? activeId)
        {
            if (tabs == null) throw new ArgumentNullException(nameof(tabs));

            var items = tabs
                .Where(t => t.Id != activeId)
                .Select(t => new CompareTargetCandidate(t.FileName, t.FilePath ?? string.Empty, CompareTargetKind.Tab, t.Id, string.IsNullOrEmpty(t.FilePath) ? null : t.FilePath))
                .ToList();
            if (Display == CompareDisplay.File && ReferenceFilePath != null)
            {
                items.Add(new CompareTargetCandidate(System.IO.Path.GetFileName(ReferenceFilePath), ReferenceFilePath, CompareTargetKind.File, null, ReferenceFilePath));
            }
            items.Add(new CompareTargetCandidate(BrowseDisplayName, string.Empty, CompareTargetKind.Browse));
            return items;
        }

        /// <summary>Whether Split Compare may open (rule 8: not in Diagram Builder).</summary>
        public static bool CanOpen(bool builderModeActive) => !builderModeActive;

        public static bool IsReferenceFileTooLarge(long lengthInBytes) => lengthInBytes > MaxReferenceFileBytes;

        /// <summary>Star width of the compare column so it takes <paramref name="ratio"/> of the preview area.</summary>
        public static double GetCompareStarWidth(double previewStarWidth, double ratio)
        {
            var r = SplitCompareSession.ClampRatio(ratio);
            var preview = double.IsFinite(previewStarWidth) && previewStarWidth > 0 ? previewStarWidth : 1;
            return preview * r / (1 - r);
        }

        /// <summary>Ratio after a splitter drag, from the actual preview and compare widths (clamped).</summary>
        public static double GetRatioFromWidths(double previewWidth, double compareWidth)
        {
            var total = previewWidth + compareWidth;
            if (!double.IsFinite(total) || total <= 0 || compareWidth < 0 || previewWidth < 0) return SplitCompareSession.DefaultRatio;
            return SplitCompareSession.ClampRatio(compareWidth / total);
        }

        /// <summary>
        /// Session snapshot. <paramref name="pathForTab"/> maps the compared tab to its file;
        /// a compared Untitled tab can't be restored, so it saves as closed.
        /// </summary>
        public SplitCompareSession ToSession(Func<Guid, string?> pathForTab)
        {
            if (pathForTab == null) throw new ArgumentNullException(nameof(pathForTab));

            switch (Display)
            {
                case CompareDisplay.Tab when TargetTabId is { } id:
                    var path = pathForTab(id);
                    return string.IsNullOrWhiteSpace(path)
                        ? new SplitCompareSession(false, CompareSourceKind.Tab, null, View, Ratio)
                        : new SplitCompareSession(IsOpen, CompareSourceKind.Tab, path, View, Ratio);
                case CompareDisplay.File when ReferenceFilePath != null:
                    return new SplitCompareSession(IsOpen, CompareSourceKind.File, ReferenceFilePath, View, Ratio);
                default:
                    return new SplitCompareSession(false, CompareSourceKind.Tab, null, View, Ratio);
            }
        }

        /// <summary>
        /// Applies a planned session (<see cref="SessionService.PlanSplitCompare"/>). A null plan
        /// leaves the pane closed. <paramref name="tabIdForPath"/> finds the restored tab.
        /// </summary>
        public void Restore(SplitCompareSession? planned, Func<string, Guid?> tabIdForPath)
        {
            if (tabIdForPath == null) throw new ArgumentNullException(nameof(tabIdForPath));
            if (planned == null) return;

            View = planned.View;
            Ratio = SplitCompareSession.ClampRatio(planned.Ratio);
            if (!planned.IsOpen || string.IsNullOrWhiteSpace(planned.FilePath))
            {
                Raise();
                return;
            }

            if (planned.Source == CompareSourceKind.File)
            {
                IsOpen = true;
                Display = CompareDisplay.File;
                ReferenceFilePath = planned.FilePath;
                TargetTabId = null;
            }
            else if (tabIdForPath(planned.FilePath) is { } id)
            {
                IsOpen = true;
                ShowTab(id);
            }
            Raise();
        }

        private void ShowTab(Guid id)
        {
            Display = CompareDisplay.Tab;
            TargetTabId = id;
            LastTargetTabId = id;
            ReferenceFilePath = null;
        }

        private void ShowEmpty()
        {
            Display = CompareDisplay.Empty;
            TargetTabId = null;
            ReferenceFilePath = null;
        }

        private void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
