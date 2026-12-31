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
        /// <summary>Format version written by this build.</summary>
        public const int CurrentVersion = 1;

        /// <summary>No tabs: nothing to restore.</summary>
        public static SessionState Empty { get; } = new(CurrentVersion, Array.Empty<SessionTab>(), -1);

        public bool IsEmpty => Tabs.Count == 0;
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
