using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Converters;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Input of Diagram History's Export Diff HTML. The SVGs come from the page's
    /// <c>getDiagramDiffSvgs()</c> and already carry the <c>mdd-diff-*</c> highlight classes; null
    /// means that side wasn't rendered (the report then shows the escaped source).
    /// </summary>
    public sealed record DiagramDiffReportInput(string DocumentName, string BeforeLabel, string AfterLabel, DiagramDiffResult Diff,
                                                string? BeforeSvg, string? AfterSvg, bool DarkTheme = false, DateTimeOffset? GeneratedAt = null);

    /// <summary>
    /// Builds the single-file diagram diff report: no script at all (CSP
    /// <c>default-src 'none'; style-src 'unsafe-inline'; img-src data:</c>), summary badges, the
    /// two highlighted diagrams side by side, and a change table. Every piece of document text is
    /// HTML-encoded and SVGs pass through <see cref="DiagramClipboardHelper.SanitizeSvg"/>. Pure.
    /// </summary>
    public static class DiagramDiffReportBuilder
    {
        public const string ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";

        public static string Build(DiagramDiffReportInput input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (input.Diff == null) throw new ArgumentException("The diff is required.", nameof(input));

            var diff = input.Diff;
            var documentName = string.IsNullOrWhiteSpace(input.DocumentName) ? "Untitled" : input.DocumentName;
            var beforeLabel = string.IsNullOrWhiteSpace(input.BeforeLabel) ? "Before" : input.BeforeLabel;
            var afterLabel = string.IsNullOrWhiteSpace(input.AfterLabel) ? "After" : input.AfterLabel;

            string? embeddedDiffCss = null;
            string? embeddedDiffBody = null;
            if (!diff.IsStructural && diff.TextDiff != null)
            {
                (embeddedDiffCss, embeddedDiffBody) = SplitHtmlDocument(MarkdownDiffService.RenderHtmlDiff(diff.TextDiff, input.DarkTheme, sideBySide: true));
            }

            var html = new StringBuilder();
            html.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
            html.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(ContentSecurityPolicy).Append("\">\n");
            html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            html.Append("<title>").Append(Encode($"Diagram diff: {documentName}")).Append("</title>\n<style>\n");
            if (embeddedDiffCss != null) html.Append(embeddedDiffCss).Append('\n');
            html.Append(input.DarkTheme ? DarkCss : LightCss).Append(BaseCss).Append("</style>\n</head>\n");
            html.Append("<body class=\"").Append(input.DarkTheme ? "dark-theme" : "light-theme").Append("\">\n");

            // Header
            html.Append("<header class=\"rpt-header\">\n<h1>").Append(Encode(documentName)).Append("</h1>\n");
            html.Append("<p class=\"rpt-versions\">").Append(Encode(beforeLabel)).Append(" → ").Append(Encode(afterLabel)).Append("</p>\n");
            var generated = (input.GeneratedAt ?? DateTimeOffset.Now).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            html.Append("<p class=\"rpt-meta\">").Append(Encode(DiagramTypeName(diff.DiagramType))).Append(" diagram · generated ")
                .Append(Encode(generated)).Append("</p>\n</header>\n");

            AppendBadges(html, diff);

            if (!diff.IsStructural)
            {
                html.Append("<p class=\"rpt-note\">").Append(Encode(
                    $"Visual highlights aren't available for {DiagramTypeName(diff.DiagramType)} diagrams. Showing a text diff.")).Append("</p>\n");
            }

            // Diagrams
            var (beforeSource, afterSource) = ReconstructSources(diff.TextDiff);
            html.Append("<section class=\"rpt-figures\">\n");
            AppendFigure(html, "before", beforeLabel, input.BeforeSvg, beforeSource);
            AppendFigure(html, "after", afterLabel, input.AfterSvg, afterSource);
            html.Append("</section>\n");

            if (diff.IsStructural)
            {
                AppendChangeTable(html, diff);
            }
            else if (embeddedDiffBody != null)
            {
                html.Append("<section class=\"rpt-text-diff\">\n<h2>Text diff</h2>\n").Append(embeddedDiffBody).Append("\n</section>\n");
            }

            html.Append("</body>\n</html>\n");
            return html.ToString();
        }

        private static void AppendBadges(StringBuilder html, DiagramDiffResult diff)
        {
            html.Append("<div class=\"rpt-badges\">");
            if (!diff.IsStructural)
            {
                var text = diff.TextDiff?.Summary;
                var label = text is { HasChanges: true }
                    ? $"+{text.AddedLines} / {V160Display.Minus}{text.RemovedLines} lines"
                    : "No changes";
                html.Append("<span class=\"rpt-badge rpt-badge-neutral\">").Append(Encode(label)).Append("</span>");
            }
            else if (!diff.Summary.HasChanges)
            {
                html.Append("<span class=\"rpt-badge rpt-badge-neutral\">").Append(Encode(V160Display.NoDiagramChangesText)).Append("</span>");
            }
            else
            {
                AppendBadge(html, "added", V160Display.AddedBadgeText(diff.Summary));
                AppendBadge(html, "removed", V160Display.RemovedBadgeText(diff.Summary));
                AppendBadge(html, "modified", V160Display.ModifiedBadgeText(diff.Summary));
            }
            html.Append("</div>\n");
        }

        private static void AppendBadge(StringBuilder html, string kind, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            html.Append("<span class=\"rpt-badge rpt-badge-").Append(kind).Append("\">").Append(Encode(text)).Append("</span>");
        }

        private static void AppendFigure(StringBuilder html, string side, string label, string? svg, string source)
        {
            html.Append("<figure class=\"rpt-figure rpt-").Append(side).Append("\">\n<figcaption>")
                .Append(Encode(label)).Append("</figcaption>\n<div class=\"rpt-stage\">");
            var clean = DiagramClipboardHelper.SanitizeSvg(svg);
            if (clean != null)
            {
                html.Append(clean);
            }
            else
            {
                html.Append("<p class=\"rpt-not-rendered\">Not rendered</p>");
                if (source.Length > 0) html.Append("<pre class=\"rpt-source\">").Append(Encode(source)).Append("</pre>");
            }
            html.Append("</div>\n</figure>\n");
        }

        private static void AppendChangeTable(StringBuilder html, DiagramDiffResult diff)
        {
            html.Append("<section class=\"rpt-changes\">\n<h2>Changes</h2>\n");
            var rows = diff.Nodes.Where(n => n.Kind != DiagramChangeKind.Unchanged)
                .Select(n => (n.Kind, Element: "Node " + n.Id, n.ChangeDetail, Before: DescribeNode(n.Before), After: DescribeNode(n.After)))
                .Concat(diff.Edges.Where(e => e.Kind != DiagramChangeKind.Unchanged)
                    .Select(e => (e.Kind, Element: DescribeEdgeName(e), e.ChangeDetail, Before: DescribeEdge(e.Before), After: DescribeEdge(e.After))))
                .ToList();

            if (rows.Count == 0)
            {
                html.Append("<p class=\"rpt-note\">").Append(Encode(V160Display.NoDiagramChangesText)).Append("</p>\n</section>\n");
                return;
            }

            html.Append("<table class=\"rpt-table\">\n<thead><tr><th>Kind</th><th>Element</th><th>Detail</th><th>Before</th><th>After</th></tr></thead>\n<tbody>\n");
            foreach (var row in rows)
            {
                var status = MermaidDiagramDiffService.StatusName(row.Kind);
                html.Append("<tr class=\"rpt-row-").Append(status).Append("\">")
                    .Append("<td><span class=\"rpt-kind rpt-kind-").Append(status).Append("\">")
                    .Append(Encode(V160Display.StatusGlyph(row.Kind) + " " + V160Display.StatusText(row.Kind))).Append("</span></td>")
                    .Append("<td>").Append(Encode(row.Element)).Append("</td>")
                    .Append("<td>").Append(Encode(row.ChangeDetail ?? string.Empty)).Append("</td>")
                    .Append("<td>").Append(Encode(row.Before)).Append("</td>")
                    .Append("<td>").Append(Encode(row.After)).Append("</td>")
                    .Append("</tr>\n");
            }
            html.Append("</tbody>\n</table>\n</section>\n");
        }

        private static string DescribeNode(DiagramGraphNode? node)
        {
            if (node == null) return string.Empty;
            return node.Shape == null ? node.Label : $"{node.Label} ({node.Shape})";
        }

        private static string DescribeEdgeName(EdgeDiff edge)
        {
            var name = $"Edge {edge.From} → {edge.To}";
            return edge.Occurrence > 0 ? $"{name} (#{edge.Occurrence + 1})" : name;
        }

        private static string DescribeEdge(DiagramGraphEdge? edge)
        {
            if (edge == null) return string.Empty;
            var parts = new List<string>(2);
            if (!string.IsNullOrEmpty(edge.Style)) parts.Add(edge.Style);
            if (!string.IsNullOrEmpty(edge.Label)) parts.Add("“" + edge.Label + "”");
            return string.Join(" ", parts);
        }

        /// <summary>Before / after text from the line diff (it holds every line of both sides).</summary>
        private static (string Before, string After) ReconstructSources(DiffResult? textDiff)
        {
            if (textDiff == null) return (string.Empty, string.Empty);
            var before = textDiff.Lines.Where(l => l.Kind != DiffLineKind.Added).Select(l => l.Text);
            var after = textDiff.Lines.Where(l => l.Kind != DiffLineKind.Removed).Select(l => l.Text);
            return (string.Join("\n", before), string.Join("\n", after));
        }

        private static readonly Regex StyleElement = new(@"<style>(?<css>.*?)</style>", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex BodyElement = new(@"<body[^>]*>(?<body>.*)</body>", RegexOptions.Compiled | RegexOptions.Singleline);

        /// <summary>The CSS and body markup of a <see cref="MarkdownDiffService.RenderHtmlDiff"/> page, for inlining.</summary>
        private static (string? Css, string? Body) SplitHtmlDocument(string document)
        {
            var css = StyleElement.Match(document);
            var body = BodyElement.Match(document);
            return (css.Success ? css.Groups["css"].Value : null, body.Success ? body.Groups["body"].Value.Trim() : null);
        }

        private static string DiagramTypeName(string? type) =>
            string.IsNullOrWhiteSpace(type) || type == "diagram" ? "this kind of" : type;

        private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

        // Same values as the page's --mdd-diff-* tokens (spec §1.2)
        private const string DarkCss = @":root { --rpt-bg: #202020; --rpt-fg: #e6e6e6; --rpt-muted: #8b8b8b; --rpt-border: #3a3a3a; --rpt-surface: #2b2b2b;
  --mdd-diff-added: #3fb950; --mdd-diff-added-fill: rgba(63,185,80,.18);
  --mdd-diff-removed: #f85149; --mdd-diff-removed-fill: rgba(248,81,73,.18);
  --mdd-diff-modified: #d29922; --mdd-diff-modified-fill: rgba(210,153,34,.20); }
";

        private const string LightCss = @":root { --rpt-bg: #ffffff; --rpt-fg: #24292f; --rpt-muted: #6e7781; --rpt-border: #d0d7de; --rpt-surface: #f6f8fa;
  --mdd-diff-added: #1a7f37; --mdd-diff-added-fill: rgba(26,127,55,.14);
  --mdd-diff-removed: #cf222e; --mdd-diff-removed-fill: rgba(207,34,46,.12);
  --mdd-diff-modified: #9a6700; --mdd-diff-modified-fill: rgba(154,103,0,.14); }
";

        private const string BaseCss = @"html, body { margin: 0; background: var(--rpt-bg); color: var(--rpt-fg); }
body { font-family: 'Segoe UI Variable Text', 'Segoe UI', sans-serif; font-size: 14px; padding: 24px; }
h1 { font-size: 22px; margin: 0 0 4px; }
h2 { font-size: 16px; margin: 24px 0 8px; }
.rpt-versions { margin: 0; font-size: 15px; }
.rpt-meta, .rpt-note { color: var(--rpt-muted); margin: 4px 0; }
.rpt-badges { display: flex; flex-wrap: wrap; gap: 8px; margin: 16px 0; }
.rpt-badge { border-radius: 4px; padding: 2px 8px; font-size: 12px; font-weight: 600; border: 1px solid transparent; }
.rpt-badge-added, .rpt-kind-added { color: var(--mdd-diff-added); background: var(--mdd-diff-added-fill); }
.rpt-badge-removed, .rpt-kind-removed { color: var(--mdd-diff-removed); background: var(--mdd-diff-removed-fill); }
.rpt-badge-modified, .rpt-kind-modified { color: var(--mdd-diff-modified); background: var(--mdd-diff-modified-fill); }
.rpt-badge-neutral { color: var(--rpt-muted); border-color: var(--rpt-border); }
.rpt-figures { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
@media (max-width: 720px) { .rpt-figures { grid-template-columns: 1fr; } }
.rpt-figure { margin: 0; border: 1px solid var(--rpt-border); border-radius: 8px; background: var(--rpt-surface); overflow: hidden; }
.rpt-figure figcaption { padding: 8px 12px; border-bottom: 1px solid var(--rpt-border); font-weight: 600; }
.rpt-stage { padding: 12px; overflow: auto; }
.rpt-stage svg { max-width: 100%; height: auto; }
.rpt-not-rendered { color: var(--rpt-muted); font-style: italic; margin: 0 0 8px; }
.rpt-source { font-family: 'Cascadia Mono', Consolas, monospace; font-size: 12px; white-space: pre-wrap; word-break: break-word; margin: 0; }
.rpt-table { width: 100%; border-collapse: collapse; }
.rpt-table th, .rpt-table td { text-align: left; padding: 6px 8px; border-bottom: 1px solid var(--rpt-border); vertical-align: top; word-break: break-word; }
.rpt-table th { color: var(--rpt-muted); font-weight: 600; }
.rpt-kind { border-radius: 4px; padding: 1px 6px; white-space: nowrap; font-weight: 600; }
.rpt-text-diff { margin-top: 16px; }
";
    }
}
