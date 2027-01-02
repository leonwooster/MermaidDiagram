using System;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 SVG-in-PPTX (§5.1): the Office 2016 <c>asvg:svgBlip</c> extension on a PNG blip, so
    /// PowerPoint 2016+ renders the vector image and older readers use the PNG. The host sanitizes
    /// SVGs with <c>SvgSanitizer</c>; <see cref="IsSafe"/> is the engine's defence-in-depth string check.
    /// </summary>
    public static class PptxSvgBlip
    {
        public const string ExtensionUri = "{96DAC541-7B7A-43D3-8B79-37D633B846F1}";
        public const string SvgNamespace = "http://schemas.microsoft.com/office/drawing/2016/SVG/main";
        public const string ContentType = "image/svg+xml";

        /// <summary>Larger SVGs are dropped (the PNG stays).</summary>
        public const int MaxSvgChars = 16 * 1024 * 1024;

        private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace Asvg = SvgNamespace;

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);
        private static readonly Regex ExternalHref = new(@"\bhref\s*=\s*([""'])\s*(?!#|data:image/)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex EventAttribute = new(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex HtmlInForeignObject = new(@"<foreignObject\b[\s\S]*?(?:xhtml|<(?:html|body|div|span|p|iframe|img|a|input|button|style)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>
        /// True when <paramref name="svg"/> looks like a plain SVG document: an <c>&lt;svg</c> root, no
        /// <c>&lt;script</c>, no DOCTYPE/ENTITY, no event attributes, no <c>javascript:</c>, no
        /// <c>foreignObject</c> carrying HTML and no external <c>href</c> (only <c>#id</c> and
        /// <c>data:image/</c>).
        /// </summary>
        public static bool IsSafe(string? svg, out string? reason)
        {
            reason = null;
            if (string.IsNullOrWhiteSpace(svg)) { reason = "empty"; return false; }
            if (svg.Length > MaxSvgChars) { reason = "too large"; return false; }
            if (svg.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) < 0) { reason = "not an SVG document"; return false; }
            if (svg.IndexOf("<script", StringComparison.OrdinalIgnoreCase) >= 0) { reason = "contains a script"; return false; }
            if (svg.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) >= 0 || svg.IndexOf("<!ENTITY", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                reason = "contains a DOCTYPE";
                return false;
            }
            if (svg.IndexOf("javascript:", StringComparison.OrdinalIgnoreCase) >= 0) { reason = "contains a javascript: URL"; return false; }

            try
            {
                if (EventAttribute.IsMatch(svg)) { reason = "contains an event attribute"; return false; }
                if (HtmlInForeignObject.IsMatch(svg)) { reason = "contains HTML in foreignObject"; return false; }
                if (ExternalHref.IsMatch(svg)) { reason = "contains an external reference"; return false; }
            }
            catch (RegexMatchTimeoutException)
            {
                reason = "could not be checked";
                return false;
            }

            return true;
        }

        public static bool IsSafe(string? svg) => IsSafe(svg, out _);

        /// <summary><c>&lt;a:extLst&gt;&lt;a:ext uri=…&gt;&lt;asvg:svgBlip r:embed=…/&gt;&lt;/a:ext&gt;&lt;/a:extLst&gt;</c> for a blip.</summary>
        public static XElement BuildExtensionList(string svgRelationshipId) =>
            new(A + "extLst",
                new XElement(A + "ext", new XAttribute("uri", ExtensionUri),
                    new XElement(Asvg + "svgBlip",
                        new XAttribute(XNamespace.Xmlns + "asvg", Asvg),
                        new XAttribute(R + "embed", svgRelationshipId))));
    }
}
