using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One open file tab remembered between launches. Preview scroll is in CSS pixels; the editor
    /// position is the TextControlBox vertical scroll offset plus the caret line as a fallback.
    /// </summary>
    public sealed record SessionTab(
        string FilePath,
        double PreviewScrollX = 0,
        double PreviewScrollY = 0,
        int EditorFirstLine = 0,
        double EditorVerticalScroll = 0);

    /// <summary>
    /// The open file tabs (in tab order) and which of them was active, saved to
    /// <c>Data\session.json</c>. Untitled tabs are never part of a session.
    /// </summary>
    public sealed record SessionState(int Version, IReadOnlyList<SessionTab> Tabs, int ActiveIndex)
    {
        /// <summary>
        /// Format version written by this build. v1.5 fields are additive optional properties, so
        /// the format stays at 1 and older builds still read the tabs.
        /// </summary>
        public const int CurrentVersion = 1;

        /// <summary>Split Compare as it was at shutdown (v1.5); null = closed.</summary>
        public SplitCompareSession? SplitCompare { get; init; }

        /// <summary>Reopen Closed Tab history (v1.5), newest first, at most 10 file tabs.</summary>
        public IReadOnlyList<ClosedTabEntry> RecentlyClosed { get; init; } = Array.Empty<ClosedTabEntry>();

        /// <summary>No tabs: nothing to restore.</summary>
        public static SessionState Empty { get; } = new(CurrentVersion, Array.Empty<SessionTab>(), -1);

        public bool IsEmpty => Tabs.Count == 0;
    }

    /// <summary>What the Split Compare pane shows: another open tab or a read-only reference file.</summary>
    public enum CompareSourceKind
    {
        Tab,
        File
    }

    /// <summary>Split Compare view: rendered preview or read-only source text.</summary>
    public enum CompareViewMode
    {
        Preview,
        Source
    }

    /// <summary>
    /// Saved Split Compare state (<c>"splitCompare"</c> in <c>session.json</c>, v1.5).
    /// <paramref name="FilePath"/> is the compared tab's path or the reference file;
    /// <paramref name="Ratio"/> is the compare pane's share of the preview area (0.25–0.75).
    /// </summary>
    public sealed record SplitCompareSession(
        bool IsOpen,
        CompareSourceKind Source,
        string? FilePath,
        CompareViewMode View = CompareViewMode.Preview,
        double Ratio = SplitCompareSession.DefaultRatio)
    {
        public const double DefaultRatio = 0.5;
        public const double MinRatio = 0.25;
        public const double MaxRatio = 0.75;

        /// <summary>Non-finite ratios become <see cref="DefaultRatio"/>; others are clamped to 0.25–0.75.</summary>
        public static double ClampRatio(double ratio) =>
            double.IsFinite(ratio) ? System.Math.Clamp(ratio, MinRatio, MaxRatio) : DefaultRatio;
    }

    /// <summary>
    /// What to reopen: the usable tabs in their saved order, the index (into <see cref="Tabs"/>)
    /// to activate (-1 when nothing survived), and the saved paths that were skipped.
    /// </summary>
    public sealed record SessionRestorePlan(
        IReadOnlyList<SessionTab> Tabs,
        int ActiveIndex,
        IReadOnlyList<string> MissingPaths)
    {
        public static SessionRestorePlan Empty { get; } =
            new(Array.Empty<SessionTab>(), -1, Array.Empty<string>());
    }

    /// <summary>
    /// How a launch with requested files (command line / Explorer / forwarded) combines with the
    /// restored session: the full ordered list of files that end up open, and the one to activate.
    /// </summary>
    public sealed record StartupOpenPlan(IReadOnlyList<string> OpenPaths, string? ActivePath);
}
