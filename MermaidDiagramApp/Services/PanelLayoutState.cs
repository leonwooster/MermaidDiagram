using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Which of the editor (left) and preview (right) panels are shown.
    /// </summary>
    public enum PanelLayoutMode
    {
        Split,
        EditorOnly,
        PreviewOnly
    }

    /// <summary>
    /// Unit of a <see cref="PanelWidth"/>. Mirrors WinUI's GridUnitType so the state
    /// can be tested without a WinUI runtime.
    /// </summary>
    public enum PanelWidthUnit
    {
        Auto,
        Pixel,
        Star
    }

    /// <summary>
    /// A UI-independent column width (value + unit), convertible to/from GridLength.
    /// </summary>
    public readonly record struct PanelWidth(double Value, PanelWidthUnit Unit)
    {
        public static PanelWidth Star(double value) => new(value, PanelWidthUnit.Star);
        public static PanelWidth Pixel(double value) => new(value, PanelWidthUnit.Pixel);

        /// <summary>
        /// True when a column with this width would take up no space.
        /// </summary>
        public bool IsCollapsed => Unit != PanelWidthUnit.Auto && Value <= 0;

        public override string ToString() => Unit switch
        {
            PanelWidthUnit.Auto => "Auto",
            PanelWidthUnit.Star => $"{Value}*",
            _ => $"{Value}px"
        };
    }

    /// <summary>
    /// Tracks the editor/preview panel layout mode, the cycle order
    /// (Split → Editor only → Preview only → Split), the button label/icon/tooltip
    /// for each mode, and the split-view column widths to restore when returning to Split.
    /// </summary>
    public sealed class PanelLayoutState
    {
        /// <summary>
        /// Keyboard shortcut that cycles the layout (shown in tooltips and menus).
        /// </summary>
        public const string ShortcutText = "F8";

        /// <summary>
        /// Default split widths, matching the 30/70 ratio in MainWindow.xaml.
        /// </summary>
        public static readonly PanelWidth DefaultEditorWidth = PanelWidth.Star(3);
        public static readonly PanelWidth DefaultPreviewWidth = PanelWidth.Star(7);

        public PanelLayoutMode Mode { get; private set; } = PanelLayoutMode.Split;

        /// <summary>
        /// Editor column width to restore when returning to Split view.
        /// </summary>
        public PanelWidth SplitEditorWidth { get; private set; } = DefaultEditorWidth;

        /// <summary>
        /// Preview column width to restore when returning to Split view.
        /// </summary>
        public PanelWidth SplitPreviewWidth { get; private set; } = DefaultPreviewWidth;

        public bool IsEditorVisible => IsEditorVisibleIn(Mode);
        public bool IsPreviewVisible => IsPreviewVisibleIn(Mode);
        public bool IsSplitterVisible => Mode == PanelLayoutMode.Split;

        public PanelLayoutMode NextMode => GetNextMode(Mode);
        public string Label => GetLabel(Mode);
        public string Glyph => GetGlyph(Mode);
        public string DisplayName => GetDisplayName(Mode);

        /// <summary>
        /// Tooltip describing the current mode and what the next click does.
        /// </summary>
        public string ToolTip =>
            $"Layout: {DisplayName}\nClick to switch to {GetDisplayName(NextMode)} ({ShortcutText})";

        /// <summary>
        /// Editor column width to apply for the current mode.
        /// </summary>
        public PanelWidth EditorWidth => Mode switch
        {
            PanelLayoutMode.Split => SplitEditorWidth,
            PanelLayoutMode.EditorOnly => PanelWidth.Star(1),
            _ => PanelWidth.Pixel(0)
        };

        /// <summary>
        /// Preview column width to apply for the current mode.
        /// </summary>
        public PanelWidth PreviewWidth => Mode switch
        {
            PanelLayoutMode.Split => SplitPreviewWidth,
            PanelLayoutMode.PreviewOnly => PanelWidth.Star(1),
            _ => PanelWidth.Pixel(0)
        };

        public static PanelLayoutMode GetNextMode(PanelLayoutMode mode) => mode switch
        {
            PanelLayoutMode.Split => PanelLayoutMode.EditorOnly,
            PanelLayoutMode.EditorOnly => PanelLayoutMode.PreviewOnly,
            _ => PanelLayoutMode.Split
        };

        public static bool IsEditorVisibleIn(PanelLayoutMode mode) => mode != PanelLayoutMode.PreviewOnly;

        public static bool IsPreviewVisibleIn(PanelLayoutMode mode) => mode != PanelLayoutMode.EditorOnly;

        /// <summary>
        /// Short label shown on the toggle button.
        /// </summary>
        public static string GetLabel(PanelLayoutMode mode) => mode switch
        {
            PanelLayoutMode.EditorOnly => "Editor",
            PanelLayoutMode.PreviewOnly => "Preview",
            _ => "Split"
        };

        /// <summary>
        /// Full name used in tooltips and the View menu.
        /// </summary>
        public static string GetDisplayName(PanelLayoutMode mode) => mode switch
        {
            PanelLayoutMode.EditorOnly => "Editor Only",
            PanelLayoutMode.PreviewOnly => "Preview Only",
            _ => "Split View"
        };

        /// <summary>
        /// Segoe Fluent Icons glyph for the mode: TwoPage, Edit, Preview.
        /// </summary>
        public static string GetGlyph(PanelLayoutMode mode) => mode switch
        {
            PanelLayoutMode.EditorOnly => "",
            PanelLayoutMode.PreviewOnly => "",
            _ => ""
        };

        /// <summary>
        /// Remembers the current column widths as the split widths, but only while in
        /// Split view and only if both panels actually have space (the splitter may have
        /// changed them since the last capture).
        /// </summary>
        public void CaptureSplitWidths(PanelWidth editorWidth, PanelWidth previewWidth)
        {
            if (Mode != PanelLayoutMode.Split) return;
            if (editorWidth.IsCollapsed || previewWidth.IsCollapsed) return;

            SplitEditorWidth = editorWidth;
            SplitPreviewWidth = previewWidth;
        }

        /// <summary>
        /// Switches to <paramref name="mode"/>. When leaving Split view the given current
        /// column widths are remembered so they can be restored on return.
        /// Returns false if the mode was already active.
        /// </summary>
        public bool SetMode(PanelLayoutMode mode, PanelWidth currentEditorWidth, PanelWidth currentPreviewWidth)
        {
            if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
            if (mode == Mode) return false;

            CaptureSplitWidths(currentEditorWidth, currentPreviewWidth);
            Mode = mode;
            return true;
        }

        /// <summary>
        /// Puts the state back to a previously saved mode and split widths (app startup).
        /// Unknown modes fall back to Split; collapsed or Auto split widths are ignored and the
        /// current split widths are kept.
        /// </summary>
        public void Restore(PanelLayoutMode mode, PanelWidth splitEditorWidth, PanelWidth splitPreviewWidth)
        {
            Mode = Enum.IsDefined(mode) ? mode : PanelLayoutMode.Split;

            if (splitEditorWidth.Unit != PanelWidthUnit.Auto && splitPreviewWidth.Unit != PanelWidthUnit.Auto
                && !splitEditorWidth.IsCollapsed && !splitPreviewWidth.IsCollapsed)
            {
                SplitEditorWidth = splitEditorWidth;
                SplitPreviewWidth = splitPreviewWidth;
            }
        }

        /// <summary>
        /// Advances to the next mode in the cycle and returns it.
        /// </summary>
        public PanelLayoutMode Cycle(PanelWidth currentEditorWidth, PanelWidth currentPreviewWidth)
        {
            SetMode(NextMode, currentEditorWidth, currentPreviewWidth);
            return Mode;
        }
    }
}
