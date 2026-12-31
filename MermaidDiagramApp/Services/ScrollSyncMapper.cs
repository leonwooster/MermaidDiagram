using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A point known to line up in both panes: a 0-based editor line (usually a heading or a
    /// diagram fence) and the preview scroll fraction (0.0 = top, 1.0 = bottom) where it is shown.
    /// </summary>
    public readonly record struct ScrollSyncAnchor(int Line, double Fraction);

    /// <summary>
    /// Pure math behind synchronized scrolling: converts the editor's top line to the preview's
    /// scroll fraction and back. Proportional mapping is the fallback; with anchors (heading lines
    /// and where the preview renders them) the mapping is piecewise linear between anchors, so
    /// headings stay aligned even when diagrams make some sections much taller in the preview.
    /// No WinUI types, so all of it is unit tested.
    /// </summary>
    public static class ScrollSyncMapper
    {
        /// <summary>
        /// Scroll fraction for an editor whose first visible line is <paramref name="topLine"/>
        /// (0-based). The last scrollable line (<c>totalLines - visibleLines</c>) maps to 1.0.
        /// </summary>
        public static double LineToFraction(int topLine, int totalLines, int visibleLines = 1)
        {
            var maxTop = MaxTopLine(totalLines, visibleLines);
            if (maxTop <= 0) return 0.0;
            return Clamp01((double)System.Math.Clamp(topLine, 0, maxTop) / maxTop);
        }

        /// <summary>
        /// Editor top line (0-based) for a preview scroll fraction. Result is always in
        /// <c>[0, max(0, totalLines - 1)]</c>; NaN is treated as the top.
        /// </summary>
        public static int FractionToLine(double fraction, int totalLines, int visibleLines = 1)
        {
            var maxTop = MaxTopLine(totalLines, visibleLines);
            var line = (int)System.Math.Round(Clamp01(fraction) * maxTop, MidpointRounding.AwayFromZero);
            return System.Math.Clamp(line, 0, System.Math.Max(0, totalLines - 1));
        }

        /// <summary>
        /// Piecewise linear line → fraction mapping through <paramref name="anchors"/>. The document
        /// start (line 0 → 0.0) and end (last line → 1.0) are implicit anchors. Anchors outside the
        /// document, with non-finite fractions, or that would make the mapping run backwards are
        /// ignored. With no usable anchors this is <see cref="LineToFraction"/>.
        /// </summary>
        public static double MapLineToFractionWithAnchors(
            int topLine, int totalLines, IEnumerable<ScrollSyncAnchor>? anchors, int visibleLines = 1)
        {
            var points = NormalizeAnchors(anchors, totalLines, visibleLines);
            if (points == null) return LineToFraction(topLine, totalLines, visibleLines);

            var line = System.Math.Clamp(topLine, points[0].Line, points[^1].Line);
            for (var i = 1; i < points.Count; i++)
            {
                var start = points[i - 1];
                var end = points[i];
                if (line > end.Line) continue;
                if (end.Line == start.Line) return Clamp01(end.Fraction);

                var t = (double)(line - start.Line) / (end.Line - start.Line);
                return Clamp01(start.Fraction + t * (end.Fraction - start.Fraction));
            }

            return Clamp01(points[^1].Fraction);
        }

        /// <summary>
        /// Inverse of <see cref="MapLineToFractionWithAnchors"/>: the editor top line for a preview
        /// scroll fraction, interpolated between the surrounding anchors.
        /// </summary>
        public static int MapFractionToLineWithAnchors(
            double fraction, int totalLines, IEnumerable<ScrollSyncAnchor>? anchors, int visibleLines = 1)
        {
            var points = NormalizeAnchors(anchors, totalLines, visibleLines);
            if (points == null) return FractionToLine(fraction, totalLines, visibleLines);

            var value = Clamp01(fraction);
            var maxLine = System.Math.Max(0, totalLines - 1);
            for (var i = 1; i < points.Count; i++)
            {
                var start = points[i - 1];
                var end = points[i];
                if (value > end.Fraction) continue;
                // Several lines at the same preview offset (e.g. a collapsed block): the first wins
                if (end.Fraction <= start.Fraction) return System.Math.Clamp(start.Line, 0, maxLine);

                var t = (value - start.Fraction) / (end.Fraction - start.Fraction);
                var line = start.Line + t * (end.Line - start.Line);
                return System.Math.Clamp((int)System.Math.Round(line, MidpointRounding.AwayFromZero), 0, maxLine);
            }

            return System.Math.Clamp(points[^1].Line, 0, maxLine);
        }

        /// <summary>
        /// Builds the anchor list used by the mapping: valid anchors sorted by line, made
        /// monotonic (a fraction lower than an earlier anchor's is dropped), framed by the
        /// document start and end. Null when there is nothing to interpolate through.
        /// </summary>
        internal static List<ScrollSyncAnchor>? NormalizeAnchors(
            IEnumerable<ScrollSyncAnchor>? anchors, int totalLines, int visibleLines)
        {
            if (anchors == null) return null;

            var maxTop = MaxTopLine(totalLines, visibleLines);
            if (maxTop <= 0) return null;

            var candidates = anchors
                .Where(a => a.Line > 0 && a.Line < maxTop && double.IsFinite(a.Fraction))
                .Select(a => new ScrollSyncAnchor(a.Line, Clamp01(a.Fraction)))
                .OrderBy(a => a.Line)
                .ThenBy(a => a.Fraction)
                .ToList();
            if (candidates.Count == 0) return null;

            var points = new List<ScrollSyncAnchor> { new(0, 0.0) };
            foreach (var anchor in candidates)
            {
                var last = points[^1];
                if (anchor.Line == last.Line || anchor.Fraction < last.Fraction) continue;
                points.Add(anchor);
            }

            points.Add(new ScrollSyncAnchor(maxTop, 1.0));
            return points.Count > 2 ? points : null;
        }

        private static int MaxTopLine(int totalLines, int visibleLines)
        {
            var total = System.Math.Max(0, totalLines);
            var visible = System.Math.Max(1, visibleLines);
            return System.Math.Max(0, total - visible);
        }

        private static double Clamp01(double value) =>
            double.IsNaN(value) ? 0.0 : System.Math.Clamp(value, 0.0, 1.0);
    }
}
