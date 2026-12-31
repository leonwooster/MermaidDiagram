using System;
using Microsoft.UI.Windowing;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Everything Focus / Presentation Mode (F11) changes, captured before entering it so the
    /// exact window and panel layout can be put back on exit.
    /// </summary>
    /// <param name="PresenterKind">Window presenter (Overlapped, FullScreen, CompactOverlay, Default).</param>
    /// <param name="IsMenuBarVisible">Menu bar row.</param>
    /// <param name="IsToolbarVisible">Command area on the right of the menu bar (Export, theme, outline, layout).</param>
    /// <param name="IsTabStripVisible">Tab bar.</param>
    /// <param name="IsSidebarOpen">Left sidebar (Files / Outline).</param>
    /// <param name="PanelMode">Split / Editor Only / Preview Only.</param>
    /// <param name="IsStatusBarVisible">Status bar.</param>
    public sealed record FocusModeLayout(
        AppWindowPresenterKind PresenterKind,
        bool IsMenuBarVisible,
        bool IsToolbarVisible,
        bool IsTabStripVisible,
        bool IsSidebarOpen,
        PanelLayoutMode PanelMode,
        bool IsStatusBarVisible)
    {
        /// <summary>
        /// The Focus Mode layout: full screen, no chrome or sidebar, only the rendered preview.
        /// </summary>
        public static FocusModeLayout Focused { get; } = new(
            AppWindowPresenterKind.FullScreen,
            IsMenuBarVisible: false,
            IsToolbarVisible: false,
            IsTabStripVisible: false,
            IsSidebarOpen: false,
            PanelMode: PanelLayoutMode.PreviewOnly,
            IsStatusBarVisible: false);
    }

    /// <summary>
    /// State machine behind Focus / Presentation Mode. Pure: MainWindow captures the current
    /// layout, applies whatever layout <see cref="Enter"/> / <see cref="Exit"/> return, and the
    /// controller remembers the prior layout in between. Entering twice or exiting while not in
    /// Focus Mode does nothing (returns null), so repeated F11 / Esc presses can't corrupt the
    /// saved layout.
    /// </summary>
    public sealed class FocusModeController
    {
        /// <summary>Hint shown briefly after entering Focus Mode.</summary>
        public const string EnterHint = "Focus Mode — press F11 or Esc to exit";

        public bool IsActive { get; private set; }

        /// <summary>Layout captured when Focus Mode was entered; null while inactive.</summary>
        public FocusModeLayout? PriorLayout { get; private set; }

        /// <summary>Raised after entering or leaving Focus Mode.</summary>
        public event EventHandler<bool>? ActiveChanged;

        /// <summary>
        /// Enters Focus Mode, remembering <paramref name="current"/>. Returns the layout to apply,
        /// or null when Focus Mode is already active (the first captured layout is kept).
        /// </summary>
        public FocusModeLayout? Enter(FocusModeLayout current)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            if (IsActive) return null;

            PriorLayout = current;
            IsActive = true;
            ActiveChanged?.Invoke(this, true);
            return FocusModeLayout.Focused;
        }

        /// <summary>
        /// Leaves Focus Mode. Returns the exact layout captured on entry (window presenter included;
        /// <see cref="GetRestorePresenter"/> maps it to the presenter to set), or null when Focus
        /// Mode was not active.
        /// </summary>
        public FocusModeLayout? Exit()
        {
            if (!IsActive) return null;

            var prior = PriorLayout;
            PriorLayout = null;
            IsActive = false;
            ActiveChanged?.Invoke(this, false);
            return prior;
        }

        /// <summary>
        /// Enters (capturing the layout through <paramref name="captureCurrent"/>) or exits.
        /// Returns the layout to apply.
        /// </summary>
        public FocusModeLayout? Toggle(Func<FocusModeLayout> captureCurrent)
        {
            if (captureCurrent == null) throw new ArgumentNullException(nameof(captureCurrent));
            return IsActive ? Exit() : Enter(captureCurrent());
        }

        /// <summary>
        /// Whether Esc should leave Focus Mode: only while it is active and nothing else that Esc
        /// closes first (a dialog, Quick Open / search overlay, the Find bar, a flyout) is open.
        /// </summary>
        public bool ShouldExitOnEscape(bool isModalOpen, bool isFindBarOpen) =>
            IsActive && !isModalOpen && !isFindBarOpen;

        /// <summary>
        /// The presenter to restore: the captured one (a window that was already full screen
        /// stays full screen), except that the generic "Default" kind maps to Overlapped, the
        /// normal resizable window.
        /// </summary>
        public static AppWindowPresenterKind GetRestorePresenter(FocusModeLayout prior)
        {
            if (prior == null) throw new ArgumentNullException(nameof(prior));
            return prior.PresenterKind switch
            {
                AppWindowPresenterKind.CompactOverlay => AppWindowPresenterKind.CompactOverlay,
                AppWindowPresenterKind.FullScreen => AppWindowPresenterKind.FullScreen,
                _ => AppWindowPresenterKind.Overlapped
            };
        }
    }
}
