using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Builds the standalone interactive walkthrough HTML (spec §5.6): the fully rendered diagram SVG
    /// (sanitized with the Snapshot profile, which keeps <c>data-ast</c>), the steps as JSON in
    /// <c>&lt;script type="application/json" id="mdd-walkthrough-data"&gt;</c> (with <c>&lt;/</c> escaped) and the
    /// hash-pinned <see cref="WalkthroughPlayerAssets.Script"/> under a strict CSP. No Mermaid runtime, no
    /// network. Notes/titles are text (HTML-escaped in markup, <c>textContent</c> in the player). Pure.
    /// </summary>
    public static class WalkthroughHtmlBuilder
    {
        public const int MaxSvgBytes = 8 * 1024 * 1024;
        public const int MaxOutputBytes = 12 * 1024 * 1024;
        public const string DataElementId = "mdd-walkthrough-data";
        public const string FileSuffix = ".walkthrough.html";

        private static readonly string ScriptDigest =
            Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(WalkthroughPlayerAssets.Script)));

        /// <summary><c>"sha256-" + Base64(SHA256(UTF8(Script)))</c>.</summary>
        public static string ScriptHash { get; } = "sha256-" + ScriptDigest;

        /// <summary>The page CSP (spec §5.6; literal pinned by V200 source scans).</summary>
        public static string ContentSecurityPolicy { get; } =
            "default-src 'none'; script-src 'sha256-" + ScriptDigest + "'; style-src 'unsafe-inline'; img-src data:; connect-src 'none'; base-uri 'none'; form-action 'none'";

        /// <summary>Suggested file name: <c>{stem}.walkthrough.html</c>.</summary>
        public static string SuggestFileName(string? stem) => WalkthroughPngPlanner.SanitizeStem(stem) + FileSuffix;

        /// <summary>The HTML; throws <see cref="InvalidOperationException"/> (with a user-facing message) when it can't be built.</summary>
        public static string Build(WalkthroughDocument doc, string fullSvg, WalkthroughExportOptions o)
        {
            var result = TryBuild(doc, fullSvg, o);
            return result.Success ? result.Html! : throw new InvalidOperationException(result.Error);
        }

        /// <summary>Builds the page; never throws. Fails for a missing walkthrough, an empty/oversized/unsanitizable SVG or an output over 12 MB.</summary>
        public static WalkthroughHtmlResult TryBuild(WalkthroughDocument? doc, string? fullSvg, WalkthroughExportOptions? o)
        {
            try
            {
                o ??= new WalkthroughExportOptions();
                if (doc == null || doc.Steps.Count == 0) return Fail("The walkthrough has no steps.");
                if (string.IsNullOrWhiteSpace(fullSvg)) return Fail("The diagram hasn't been rendered.");
                if (Encoding.UTF8.GetByteCount(fullSvg) > MaxSvgBytes) return Fail("The diagram SVG is larger than 8 MB.");

                var sanitized = SvgSanitizer.Sanitize(fullSvg, SvgSanitizeProfile.Snapshot);
                if (!sanitized.Success || string.IsNullOrWhiteSpace(sanitized.Svg)) return Fail("The diagram SVG couldn't be sanitized.");
                if (Encoding.UTF8.GetByteCount(sanitized.Svg) > MaxSvgBytes) return Fail("The diagram SVG is larger than 8 MB.");

                var title = string.IsNullOrWhiteSpace(o.Title) ? doc.Title : o.Title!.Trim();
                if (string.IsNullOrWhiteSpace(title)) title = "Walkthrough";

                var data = BuildDataJson(doc, title, o);
                // Defence in depth: the default encoder escapes '<', so this can't trigger
                data = data.Replace("</", "<\\/", StringComparison.Ordinal);

                var html = Compose(doc, title, o, sanitized.Svg!, data);
                var bytes = Encoding.UTF8.GetByteCount(html);
                if (bytes > MaxOutputBytes) return Fail("The walkthrough page would be larger than 12 MB.");
                return new WalkthroughHtmlResult(true, html, null, bytes);
            }
            catch (Exception ex)
            {
                return Fail("The walkthrough page couldn't be built: " + ex.GetType().Name);
            }
        }

        /// <summary>The embedded data: <c>{title, theme, introNotes, includeNotes, steps}</c> (notes omitted when not included).</summary>
        internal static string BuildDataJson(WalkthroughDocument doc, string title, WalkthroughExportOptions o)
        {
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["schema"] = 1,
                ["title"] = title,
                ["theme"] = o.Theme ?? "default",
                ["dark"] = o.Dark,
                ["diagramIndex"] = doc.DiagramIndex,
                ["introNotes"] = o.IncludeNotes ? doc.IntroNotes : null,
                ["includeNotes"] = o.IncludeNotes,
                ["steps"] = WalkthroughController.StepsPayload(doc.Steps, o.IncludeNotes)
            });
        }

        private static string Compose(WalkthroughDocument doc, string title, WalkthroughExportOptions o, string svg, string data)
        {
            var sb = new StringBuilder(svg.Length + data.Length + WalkthroughPlayerAssets.Script.Length + WalkthroughPlayerAssets.Css.Length + 4096);
            sb.Append("<!DOCTYPE html>\n");
            sb.Append("<html lang=\"en\" data-theme=\"").Append(o.Dark ? "dark" : "light").Append("\">\n");
            sb.Append("<head>\n");
            sb.Append("<meta charset=\"utf-8\">\n");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(Attr(ContentSecurityPolicy)).Append("\">\n");
            sb.Append("<meta name=\"referrer\" content=\"no-referrer\">\n");
            sb.Append("<meta name=\"generator\" content=\"MermaidDiagram\">\n");
            sb.Append("<title>").Append(Text(title)).Append("</title>\n");
            sb.Append("<style>").Append(WalkthroughPlayerAssets.Css).Append("</style>\n");
            sb.Append("</head>\n");
            sb.Append("<body>\n");
            sb.Append("<main id=\"wt\" class=\"wt\" role=\"region\" aria-label=\"Walkthrough\">\n");
            sb.Append("<div id=\"wt-viewport\" class=\"wt-viewport\"><div id=\"wt-stage\" class=\"wt-stage\">").Append(svg).Append("</div></div>\n");
            sb.Append("<div class=\"wt-progress\"><div id=\"wt-progress\" role=\"progressbar\" aria-label=\"Progress\" aria-valuemin=\"1\" aria-valuemax=\"")
              .Append(doc.Steps.Count).Append("\" aria-valuenow=\"1\" style=\"height:100%\"><div id=\"wt-progress-bar\"></div></div></div>\n");
            sb.Append("<div class=\"wt-bar\">\n");
            sb.Append("<button id=\"wt-prev\" type=\"button\" aria-label=\"Previous step\">&#8249;</button>\n");
            sb.Append("<div class=\"wt-info\"><div id=\"wt-caption\" aria-live=\"polite\">").Append(Text(doc.Steps[0].Title)).Append("</div><div id=\"wt-counter\">1 / ")
              .Append(doc.Steps.Count).Append("</div></div>\n");
            if (o.IncludeNotes) sb.Append("<button id=\"wt-notes-btn\" type=\"button\" aria-label=\"Toggle speaker notes\">Notes</button>\n");
            sb.Append("<button id=\"wt-fit\" type=\"button\" aria-label=\"Fit to window\">Fit</button>\n");
            sb.Append("<button id=\"wt-next\" type=\"button\" aria-label=\"Next step\">&#8250;</button>\n");
            sb.Append("</div>\n");
            if (o.IncludeNotes) sb.Append("<aside id=\"wt-notes\" class=\"wt-notes\" aria-label=\"Speaker notes\" hidden></aside>\n");
            sb.Append("</main>\n");

            // Readable without JavaScript: the step list (and notes), escaped
            sb.Append("<noscript><h1>").Append(Text(title)).Append("</h1>");
            if (o.IncludeNotes && !string.IsNullOrWhiteSpace(doc.IntroNotes)) sb.Append("<p>").Append(Text(doc.IntroNotes)).Append("</p>");
            sb.Append("<ol>");
            foreach (var step in doc.Steps)
            {
                sb.Append("<li>").Append(Text(step.Title));
                if (o.IncludeNotes && !string.IsNullOrWhiteSpace(step.Notes)) sb.Append("<p>").Append(Text(step.Notes)).Append("</p>");
                sb.Append("</li>");
            }
            sb.Append("</ol></noscript>\n");

            sb.Append("<script type=\"application/json\" id=\"").Append(DataElementId).Append("\">").Append(data).Append("</script>\n");
            sb.Append("<script>").Append(WalkthroughPlayerAssets.Script).Append("</script>\n");
            sb.Append("</body>\n");
            sb.Append("</html>\n");
            return sb.ToString();
        }

        /// <summary>HTML text escaping of <c>&amp; &lt; &gt; " '</c> (other characters verbatim).</summary>
        internal static string Text(string? value) =>
            (value ?? string.Empty).Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
                .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal);

        /// <summary>Attribute escaping that keeps <c>'</c> (so the CSP reads verbatim), as the snapshot service does.</summary>
        private static string Attr(string value) =>
            value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
                .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

        private static WalkthroughHtmlResult Fail(string error) => new(false, null, error, 0);
    }
}
