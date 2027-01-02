using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 walkthrough slide decorations (§5.1): a <c>wedgeRoundRectCallout</c> beside the spotlight
    /// box whose tail points at the box centre, and the "3 / 8" step badge. Pure placement maths plus
    /// DrawingML shapes; all positions are EMUs.
    /// </summary>
    public static class PptxCalloutWriter
    {
        public const long CalloutWidth = 3200400;   // 3.5 in
        public const long CalloutHeight = 1005840;  // 1.1 in
        public const long Gap = 228600;             // 0.25 in
        public const long Margin = 182880;          // 0.2 in
        public const int CalloutFontSize = 1400;    // 14 pt
        public const int BadgeFontSize = 1400;

        /// <summary>Badge: top-right corner of the slide, above the title's right end.</summary>
        public static readonly PptxRect BadgeBox = new(PptxDeckBuilderService.SlideWidthEmu - 1371600 - Margin, Margin, 1371600, 457200);

        private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";

        /// <summary>The focus box (fractions 0..1 of <paramref name="picture"/>) in slide EMUs, clamped to the picture.</summary>
        public static PptxRect MapFocus(PptxCallout callout, PptxRect picture)
        {
            static double C(double v) => double.IsNaN(v) ? 0 : System.Math.Clamp(v, 0, 1);
            var x = C(callout.X);
            var y = C(callout.Y);
            var w = System.Math.Min(C(callout.Width), 1 - x);
            var h = System.Math.Min(C(callout.Height), 1 - y);
            return new PptxRect(
                picture.X + (long)System.Math.Round(picture.Cx * x, MidpointRounding.AwayFromZero),
                picture.Y + (long)System.Math.Round(picture.Cy * y, MidpointRounding.AwayFromZero),
                System.Math.Max(1, (long)System.Math.Round(picture.Cx * w, MidpointRounding.AwayFromZero)),
                System.Math.Max(1, (long)System.Math.Round(picture.Cy * h, MidpointRounding.AwayFromZero)));
        }

        /// <summary>
        /// Where the callout goes: right of the focus box if it fits on the slide, else below, else
        /// above, else left; always clamped inside the slide margins.
        /// </summary>
        public static PptxRect PlaceCallout(PptxRect focus, long slideWidth = PptxDeckBuilderService.SlideWidthEmu, long slideHeight = PptxDeckBuilderService.SlideHeightEmu)
        {
            var centerY = focus.Y + focus.Cy / 2;
            var centerX = focus.X + focus.Cx / 2;
            long x, y;
            if (focus.X + focus.Cx + Gap + CalloutWidth <= slideWidth - Margin)
            {
                x = focus.X + focus.Cx + Gap;
                y = centerY - CalloutHeight / 2;
            }
            else if (focus.Y + focus.Cy + Gap + CalloutHeight <= slideHeight - Margin)
            {
                x = centerX - CalloutWidth / 2;
                y = focus.Y + focus.Cy + Gap;
            }
            else if (focus.Y - Gap - CalloutHeight >= Margin)
            {
                x = centerX - CalloutWidth / 2;
                y = focus.Y - Gap - CalloutHeight;
            }
            else
            {
                x = focus.X - Gap - CalloutWidth;
                y = centerY - CalloutHeight / 2;
            }

            x = System.Math.Clamp(x, Margin, slideWidth - Margin - CalloutWidth);
            y = System.Math.Clamp(y, Margin, slideHeight - Margin - CalloutHeight);
            return new PptxRect(x, y, CalloutWidth, CalloutHeight);
        }

        /// <summary>The callout's adj1/adj2 (1/100000 of its size, relative to its centre) so the tail tip sits on the focus centre.</summary>
        public static (long Adj1, long Adj2) TailAdjustments(PptxRect callout, PptxRect focus)
        {
            var tipX = focus.X + focus.Cx / 2.0;
            var tipY = focus.Y + focus.Cy / 2.0;
            var cx = callout.X + callout.Cx / 2.0;
            var cy = callout.Y + callout.Cy / 2.0;
            var adj1 = (long)System.Math.Round((tipX - cx) / callout.Cx * 100000, MidpointRounding.AwayFromZero);
            var adj2 = (long)System.Math.Round((tipY - cy) / callout.Cy * 100000, MidpointRounding.AwayFromZero);
            return (adj1, adj2);
        }

        /// <summary>The callout shape (<c>p:sp</c>) for <paramref name="callout"/> on a picture at <paramref name="picture"/>.</summary>
        public static XElement BuildCallout(int shapeId, PptxCallout callout, PptxRect picture)
        {
            var focus = MapFocus(callout, picture);
            var box = PlaceCallout(focus);
            var (adj1, adj2) = TailAdjustments(box, focus);
            var text = OneLine(callout.Text);
            return new XElement(P + "sp",
                new XElement(P + "nvSpPr",
                    new XElement(P + "cNvPr", new XAttribute("id", shapeId), new XAttribute("name", "Callout " + shapeId.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("descr", "Callout: " + text)),
                    new XElement(P + "cNvSpPr"),
                    new XElement(P + "nvPr")),
                new XElement(P + "spPr",
                    Xfrm(box),
                    new XElement(A + "prstGeom", new XAttribute("prst", "wedgeRoundRectCallout"),
                        new XElement(A + "avLst",
                            Guide("adj1", adj1),
                            Guide("adj2", adj2),
                            Guide("adj3", 16667))),
                    new XElement(A + "solidFill",
                        new XElement(A + "schemeClr", new XAttribute("val", "accent1"),
                            new XElement(A + "lumMod", new XAttribute("val", 10000)),
                            new XElement(A + "lumOff", new XAttribute("val", 90000)))),
                    new XElement(A + "ln", new XAttribute("w", 12700),
                        new XElement(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", "accent1"))))),
                TextBody(text, CalloutFontSize, "l", "1F2328"));
        }

        /// <summary>The step badge (<c>ellipse</c>) with text such as "3 / 8".</summary>
        public static XElement BuildStepBadge(int shapeId, string text)
        {
            var label = OneLine(text);
            return new XElement(P + "sp",
                new XElement(P + "nvSpPr",
                    new XElement(P + "cNvPr", new XAttribute("id", shapeId), new XAttribute("name", "Step Badge " + shapeId.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("descr", "Step " + label)),
                    new XElement(P + "cNvSpPr"),
                    new XElement(P + "nvPr")),
                new XElement(P + "spPr",
                    Xfrm(BadgeBox),
                    new XElement(A + "prstGeom", new XAttribute("prst", "ellipse"), new XElement(A + "avLst")),
                    new XElement(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", "accent1"))),
                    new XElement(A + "ln", new XElement(A + "noFill"))),
                TextBody(label, BadgeFontSize, "ctr", "FFFFFF"));
        }

        private static XElement Guide(string name, long value) =>
            new(A + "gd", new XAttribute("name", name), new XAttribute("fmla", "val " + value.ToString(CultureInfo.InvariantCulture)));

        private static XElement Xfrm(PptxRect rect) => new(A + "xfrm",
            new XElement(A + "off", new XAttribute("x", rect.X), new XAttribute("y", rect.Y)),
            new XElement(A + "ext", new XAttribute("cx", rect.Cx), new XAttribute("cy", rect.Cy)));

        private static XElement TextBody(string text, int size, string align, string colorHex)
        {
            var paragraph = new XElement(A + "p", new XElement(A + "pPr", new XAttribute("algn", align)));
            if (text.Length > 0)
            {
                paragraph.Add(new XElement(A + "r",
                    new XElement(A + "rPr", new XAttribute("lang", "en-US"), new XAttribute("sz", size), new XAttribute("dirty", 0),
                        new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", colorHex)))),
                    new XElement(A + "t", text)));
            }
            paragraph.Add(new XElement(A + "endParaRPr", new XAttribute("lang", "en-US"), new XAttribute("sz", size), new XAttribute("dirty", 0)));
            return new XElement(P + "txBody",
                new XElement(A + "bodyPr", new XAttribute("wrap", "square"), new XAttribute("lIns", 91440), new XAttribute("rIns", 91440),
                    new XAttribute("anchor", "ctr"), new XElement(A + "normAutofit")),
                new XElement(A + "lstStyle"),
                paragraph);
        }

        private static string OneLine(string? text)
        {
            var clean = PptxDeckBuilderService.SanitizeXmlText(text).Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
            while (clean.Contains("  ", StringComparison.Ordinal)) clean = clean.Replace("  ", " ", StringComparison.Ordinal);
            return clean;
        }
    }
}
