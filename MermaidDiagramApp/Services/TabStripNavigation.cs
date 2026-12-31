using System;
using System.Globalization;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Enabled/visible state of the tab strip's scroll buttons.
    /// </summary>
    public readonly record struct TabScrollButtonState(bool IsOverflowing, bool CanScrollLeft, bool CanScrollRight);

    /// <summary>
    /// UI-independent logic for the main window's tab strip: Ctrl+Tab cycling, scroll-button
    /// state, scroll targets (reveal a tab, page left/right, mouse wheel) and display text.
    /// All offsets are horizontal pixels in the strip's scroll extent.
    /// </summary>
    public static class TabStripNavigation
    {
        /// <summary>Tabs never shrink below this width; the strip scrolls instead.</summary>
        public const double MinTabWidth = 120;

        /// <summary>Long file names are trimmed with an ellipsis beyond this width.</summary>
        public const double MaxTabWidth = 220;

        /// <summary>Space kept beside a revealed tab so its neighbour is partly visible.</summary>
        public const double RevealMargin = 24;

        /// <summary>Pixels scrolled per mouse-wheel notch (WHEEL_DELTA = 120).</summary>
        public const double WheelPixelsPerNotch = 80;

        private const double WheelDeltaPerNotch = 120;

        /// <summary>Tolerance for layout rounding when comparing offsets.</summary>
        private const double Epsilon = 0.5;

        /// <summary>
        /// Index of the tab Ctrl+Tab (forward) or Ctrl+Shift+Tab (backwards) moves to, wrapping
        /// around at both ends. Returns -1 when there are no tabs. An out-of-range current index
        /// starts from the first (forward) or last (backwards) tab.
        /// </summary>
        public static int GetCycledIndex(int currentIndex, int count, bool backwards)
        {
            if (count <= 0) return -1;
            if (currentIndex < 0 || currentIndex >= count)
            {
                return backwards ? count - 1 : 0;
            }

            var step = backwards ? -1 : 1;
            return ((currentIndex + step) % count + count) % count;
        }

        /// <summary>
        /// Final index for a tab dragged from <paramref name="fromIndex"/> and dropped on the tab at
        /// <paramref name="targetIndex"/>: before it, or after it when <paramref name="insertAfter"/>
        /// (the pointer is over its right half). Returns -1 if the indices are out of range or
        /// the drop would leave the tab where it is.
        /// </summary>
        public static int GetDropIndex(int fromIndex, int targetIndex, bool insertAfter, int count)
        {
            if (fromIndex < 0 || fromIndex >= count || targetIndex < 0 || targetIndex >= count)
            {
                return -1;
            }

            // Slot in the current order, then account for the dragged tab leaving its old slot
            var slot = insertAfter ? targetIndex + 1 : targetIndex;
            var toIndex = slot > fromIndex ? slot - 1 : slot;
            return toIndex == fromIndex ? -1 : toIndex;
        }

        /// <summary>
        /// Largest valid horizontal offset for the given extent and viewport widths.
        /// </summary>
        public static double GetMaxOffset(double extentWidth, double viewportWidth)
        {
            if (!double.IsFinite(extentWidth) || !double.IsFinite(viewportWidth)) return 0;
            return System.Math.Max(0, extentWidth - viewportWidth);
        }

        /// <summary>
        /// Clamps <paramref name="offset"/> to [0, max offset]; non-finite values become 0.
        /// </summary>
        public static double ClampOffset(double offset, double extentWidth, double viewportWidth)
        {
            if (!double.IsFinite(offset)) return 0;
            return System.Math.Clamp(offset, 0, GetMaxOffset(extentWidth, viewportWidth));
        }

        /// <summary>
        /// Whether the tabs overflow the viewport and which scroll buttons are enabled
        /// (disabled at the respective end).
        /// </summary>
        public static TabScrollButtonState GetScrollButtonState(double offset, double viewportWidth, double extentWidth)
        {
            var maxOffset = GetMaxOffset(extentWidth, viewportWidth);
            var isOverflowing = maxOffset > Epsilon;
            if (!isOverflowing) return new TabScrollButtonState(false, false, false);

            var clamped = ClampOffset(offset, extentWidth, viewportWidth);
            return new TabScrollButtonState(true, clamped > Epsilon, clamped < maxOffset - Epsilon);
        }

        /// <summary>
        /// Offset that brings the tab spanning [<paramref name="itemStart"/>, itemStart + itemWidth]
        /// fully into view, or null when it is already fully visible (so the user's scroll
        /// position is kept) or the layout is not measured yet.
        /// </summary>
        public static double? GetOffsetToReveal(
            double itemStart, double itemWidth, double offset, double viewportWidth, double extentWidth,
            double margin = RevealMargin)
        {
            if (!double.IsFinite(itemStart) || !double.IsFinite(itemWidth) || itemWidth <= 0
                || !double.IsFinite(viewportWidth) || viewportWidth <= 0)
            {
                return null;
            }

            var itemEnd = itemStart + itemWidth;
            var viewEnd = offset + viewportWidth;
            if (itemStart >= offset - Epsilon && itemEnd <= viewEnd + Epsilon)
            {
                return null;
            }

            // Never let the margin push a tab that barely fits out of view again
            margin = System.Math.Max(0, System.Math.Min(margin, (viewportWidth - itemWidth) / 2));

            var target = itemStart < offset || itemWidth >= viewportWidth
                ? itemStart - margin
                : itemEnd + margin - viewportWidth;

            target = ClampOffset(target, extentWidth, viewportWidth);
            return System.Math.Abs(target - offset) < Epsilon ? null : target;
        }

        /// <summary>
        /// Offset after clicking a scroll button: about one viewport (at least one tab) towards
        /// the start or the end, clamped to the valid range.
        /// </summary>
        public static double GetPageScrollOffset(double offset, double viewportWidth, double extentWidth, bool towardsEnd)
        {
            var step = System.Math.Max(viewportWidth * 0.8, MinTabWidth);
            return ClampOffset(towardsEnd ? offset + step : offset - step, extentWidth, viewportWidth);
        }

        /// <summary>
        /// Offset after a mouse-wheel event over the tab strip. Rolling a vertical wheel up
        /// (positive delta) scrolls towards the first tab; tilting a horizontal wheel right
        /// (positive delta) scrolls towards the last tab.
        /// </summary>
        public static double GetWheelScrollOffset(
            double offset, int wheelDelta, bool isHorizontalWheel, double viewportWidth, double extentWidth)
        {
            var pixels = wheelDelta / WheelDeltaPerNotch * WheelPixelsPerNotch;
            var target = isHorizontalWheel ? offset + pixels : offset - pixels;
            return ClampOffset(target, extentWidth, viewportWidth);
        }

        /// <summary>
        /// Text of a tab's entry in the "All open tabs" menu ("name *" when it has unsaved changes).
        /// </summary>
        public static string FormatMenuItemText(string fileName, bool isDirty) =>
            isDirty ? $"{fileName} *" : fileName;

        /// <summary>
        /// Tooltip for a tab or menu entry: full file name, then the full path (or a note for
        /// files that were never saved), then an unsaved-changes note.
        /// </summary>
        public static string FormatToolTip(string fileName, string? filePath, bool isDirty)
        {
            var location = string.IsNullOrEmpty(filePath) ? "Not saved to a file yet" : filePath;
            var text = $"{fileName}\n{location}";
            return isDirty ? text + "\nUnsaved changes" : text;
        }

        /// <summary>
        /// Screen-reader name of a tab.
        /// </summary>
        public static string FormatAccessibleName(string fileName, bool isDirty, bool isActive)
        {
            var name = isDirty ? $"{fileName}, unsaved changes" : fileName;
            return isActive ? $"{name}, active tab" : name;
        }

        /// <summary>
        /// Count shown on the "All open tabs" button.
        /// </summary>
        public static string FormatTabCount(int count) =>
            System.Math.Max(0, count).ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Tooltip / accessible name of the "All open tabs" button.
        /// </summary>
        public static string FormatAllTabsToolTip(int count) =>
            count == 1 ? "All open tabs (1 tab)" : $"All open tabs ({System.Math.Max(0, count)} tabs)";
    }
}
