using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The workspace HTML bundle (§3.4): one self-contained page per document plus <c>index.html</c>.
    /// Markdown is rendered with Markdig (raw HTML disabled); Mermaid blocks render client-side from a
    /// single shared <c>assets/mermaid.min.js</c> started by <c>assets/bundle.js</c> (no inline script).
    /// Links are rewritten: <c>.md/.mmd/.mermaid</c> → the bundle page, <c>[[wiki]]</c> → the resolved page,
    /// external links get <c>rel="noopener noreferrer"</c>, broken links get <c>class="mdd-broken-link"</c> + a title.
    /// </summary>
    public static class WorkspaceHtmlBundleWriter
    {
        public const string ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:";
        public const string MermaidAssetPath = "assets/mermaid.min.js";
        public const string BundleAssetPath = "assets/bundle.js";
        public const string BrokenLinkClass = "mdd-broken-link";
        public const string WikiScheme = "wiki:";

        /// <summary>The init script written to <c>assets/bundle.js</c>.</summary>
        public const string BundleScript =
            "// MermaidDiagram workspace bundle: renders every pre.mermaid block offline.\n" +
            "(function () {\n" +
            "  'use strict';\n" +
            "  function start() {\n" +
            "    if (!window.mermaid) { return; }\n" +
            "    var dark = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;\n" +
            "    window.mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: dark ? 'dark' : 'default' });\n" +
            "    window.mermaid.run({ querySelector: 'pre.mermaid' });\n" +
            "  }\n" +
            "  if (document.readyState === 'loading') { document.addEventListener('DOMContentLoaded', start); } else { start(); }\n" +
            "})();\n";

        private const string Style =
            "body{font-family:'Segoe UI',system-ui,sans-serif;line-height:1.55;max-width:980px;margin:0 auto;padding:16px 24px;color:#1f2328;background:#fff}" +
            "@media (prefers-color-scheme: dark){body{color:#e6edf3;background:#0d1117}a{color:#58a6ff}}" +
            "nav{font-size:.9em;margin-bottom:16px}pre{overflow:auto}pre.mermaid{background:transparent;text-align:center}" +
            "code{font-family:Consolas,'Cascadia Mono',monospace}table{border-collapse:collapse}td,th{border:1px solid #8c959f;padding:4px 8px}" +
            "a.mdd-broken-link{color:#cf222e;text-decoration:line-through}";

        private static readonly MarkdownPipeline Pipeline = CreatePipeline();

        private static readonly Regex MermaidCodeBlock = new(
            @"<pre><code class=""language-mermaid"">(?<code>[\s\S]*?)</code></pre>", RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

        private static readonly Regex AnchorTag = new(@"<a href=""(?<href>[^""]*)""", RegexOptions.Compiled, TimeSpan.FromSeconds(2));

        private static readonly Regex SchemePattern = new(@"^(?<scheme>[A-Za-z][A-Za-z0-9+.\-]*):", RegexOptions.Compiled);

        /// <summary>A bundle page for one document. <paramref name="htmlPaths"/> maps source relative paths to page paths.</summary>
        public static string RenderDocument(WorkspaceLinkGraph graph, string sourceRelativePath, string text, IReadOnlyDictionary<string, string> htmlPaths,
                                            string? title = null)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            var rel = (sourceRelativePath ?? string.Empty).Replace('\\', '/');
            htmlPaths ??= new Dictionary<string, string>();
            var pagePath = htmlPaths.TryGetValue(rel, out var own) ? own : WorkspaceExportPlanner.StemOf(rel) + ".html";
            string body;
            if (!MermaidFileKinds.IsMarkdownPath(rel))
            {
                body = "<pre class=\"mermaid\">" + WebUtility.HtmlEncode((text ?? string.Empty).Replace("\r\n", "\n")) + "</pre>\n";
            }
            else
            {
                var html = Markdown.ToHtml(ReplaceWikiLinks(text ?? string.Empty), Pipeline);
                html = MermaidCodeBlock.Replace(html, m => "<pre class=\"mermaid\">" + m.Groups["code"].Value + "</pre>");
                body = RewriteLinks(html, graph, rel, pagePath, htmlPaths);
            }

            var docTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(rel) : title!;
            return Page(docTitle, pagePath, "<nav><a href=\"" + Attr(RelativeUrl(pagePath, WorkspaceExportPlanner.HtmlIndexFileName)) + "\">Index</a> · "
                + WebUtility.HtmlEncode(rel) + "</nav>\n<main>\n" + body + "</main>\n");
        }

        /// <summary><c>index.html</c>: summary, documents per folder, broken links.</summary>
        public static string RenderIndex(WorkspaceLinkGraph graph, IReadOnlyDictionary<string, string> htmlPaths, string? title = null)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            var s = graph.Summary;
            var sb = new StringBuilder();
            sb.Append("<main>\n<h1>").Append(WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(title) ? "Workspace" : title!)).Append("</h1>\n");
            sb.Append("<p>").Append(s.Documents).Append(" documents · ").Append(s.Diagrams).Append(" diagrams · ").Append(s.Links).Append(" links · ")
              .Append(s.Broken).Append(" broken · ").Append(s.Cycles).Append(" cycles</p>\n");
            foreach (var folder in graph.Nodes.Where(n => n.Kind == WorkspaceNodeKind.Document)
                         .GroupBy(n => n.RelativePath.Contains('/') ? n.RelativePath.Substring(0, n.RelativePath.LastIndexOf('/')) : string.Empty, StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append("<h2>").Append(WebUtility.HtmlEncode(folder.Key.Length == 0 ? "/" : folder.Key + "/")).Append("</h2>\n<ul>\n");
                foreach (var doc in folder.OrderBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append("<li>");
                    if (htmlPaths != null && htmlPaths.TryGetValue(doc.RelativePath, out var page))
                    {
                        sb.Append("<a href=\"").Append(Attr(page)).Append("\">").Append(WebUtility.HtmlEncode(doc.Title)).Append("</a>");
                    }
                    else
                    {
                        sb.Append(WebUtility.HtmlEncode(doc.Title));
                    }

                    sb.Append(" <small>").Append(WebUtility.HtmlEncode(doc.RelativePath)).Append("</small></li>\n");
                }

                sb.Append("</ul>\n");
            }

            var broken = graph.Diagnostics.Where(d => d.RuleId != WorkspaceLinkRules.OrphanDocument).ToList();
            if (broken.Count > 0)
            {
                sb.Append("<h2>Link problems</h2>\n<ul>\n");
                foreach (var d in broken)
                {
                    sb.Append("<li>").Append(d.RuleId).Append(' ').Append(WebUtility.HtmlEncode(d.Detail.SourceRelativePath)).Append(':').Append(d.Detail.Line)
                      .Append(" — ").Append(WebUtility.HtmlEncode(d.Detail.Message)).Append("</li>\n");
                }

                sb.Append("</ul>\n");
            }

            sb.Append("</main>\n");
            return Page(string.IsNullOrWhiteSpace(title) ? "Workspace" : title!, WorkspaceExportPlanner.HtmlIndexFileName, sb.ToString());
        }

        /// <summary>A relative URL from page <paramref name="fromPage"/> to <paramref name="toPath"/> (both relative to the bundle root).</summary>
        public static string RelativeUrl(string fromPage, string toPath)
        {
            var from = fromPage.Replace('\\', '/').Split('/');
            var to = toPath.Replace('\\', '/').Split('/');
            var common = 0;
            while (common < from.Length - 1 && common < to.Length - 1 && string.Equals(from[common], to[common], StringComparison.OrdinalIgnoreCase)) common++;
            var sb = new StringBuilder();
            for (var i = common; i < from.Length - 1; i++) sb.Append("../");
            sb.Append(string.Join("/", to.Skip(common).Select(Uri.EscapeDataString)));
            return sb.ToString();
        }

        private static string Page(string title, string pagePath, string body)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
            sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(ContentSecurityPolicy).Append("\">\n");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            sb.Append("<meta name=\"generator\" content=\"MermaidDiagram\">\n");
            sb.Append("<title>").Append(WebUtility.HtmlEncode(title)).Append("</title>\n");
            sb.Append("<style>").Append(Style).Append("</style>\n</head>\n<body>\n");
            sb.Append(body);
            sb.Append("<script src=\"").Append(Attr(RelativeUrl(pagePath, MermaidAssetPath))).Append("\"></script>\n");
            sb.Append("<script src=\"").Append(Attr(RelativeUrl(pagePath, BundleAssetPath))).Append("\"></script>\n");
            sb.Append("</body>\n</html>\n");
            return sb.ToString();
        }

        /// <summary>Turns <c>[[target#anchor|label]]</c> outside code into <c>[label](&lt;wiki:…&gt;)</c> before Markdig runs.</summary>
        internal static string ReplaceWikiLinks(string text)
        {
            var links = WikiLinkParser.Parse(text);
            if (links.Count == 0) return text;
            var lines = MarkdownFenceScanner.SplitLines(text);
            foreach (var group in links.GroupBy(l => l.Line))
            {
                var line = lines[group.Key - 1];
                foreach (var link in group.OrderByDescending(l => l.Column))
                {
                    var label = link.Label ?? DefaultLabel(link);
                    var escapedLabel = Regex.Replace(label, @"([\\\[\]*_`<>])", @"\$1");
                    var replacement = "[" + escapedLabel + "](<" + WikiScheme + Uri.EscapeDataString(link.RawTarget) + ">)";
                    line = line.Substring(0, link.Column - 1) + replacement + line.Substring(link.Column - 1 + link.Length);
                }

                lines[group.Key - 1] = line;
            }

            return string.Join("\n", lines);
        }

        private static string DefaultLabel(WikiLink link)
        {
            if (link.Target.Length == 0) return link.Anchor ?? string.Empty;
            var name = link.Target.Contains('/') ? link.Target.Substring(link.Target.LastIndexOf('/') + 1) : link.Target;
            return link.Anchor == null ? name : name + " › " + link.Anchor;
        }

        private static string RewriteLinks(string html, WorkspaceLinkGraph graph, string sourceRel, string pagePath, IReadOnlyDictionary<string, string> htmlPaths)
        {
            var broken = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var d in graph.Diagnostics)
            {
                if (d.RuleId is WorkspaceLinkRules.Cycle or WorkspaceLinkRules.OrphanDocument) continue;
                if (!string.Equals(d.Detail.SourceRelativePath, sourceRel, StringComparison.OrdinalIgnoreCase)) continue;
                broken.TryAdd(d.Detail.Target.Trim(), d.Detail.Message);
            }

            var wikiEdges = graph.Edges.Where(e => e.Link.IsWikiLink && !e.IsBroken
                                                   && string.Equals(e.Link.SourceRelativePath, sourceRel, StringComparison.OrdinalIgnoreCase)).ToList();
            var sourceFolder = sourceRel.Contains('/') ? sourceRel.Substring(0, sourceRel.LastIndexOf('/') + 1) : string.Empty;

            string BrokenAnchor(string message) =>
                "<a href=\"#\" class=\"" + BrokenLinkClass + "\" title=\"" + Attr(message) + "\"";

            return AnchorTag.Replace(html, m =>
            {
                var href = WebUtility.HtmlDecode(m.Groups["href"].Value);
                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(href);
                }
                catch (UriFormatException)
                {
                    decoded = href;
                }

                if (href.StartsWith(WikiScheme, StringComparison.OrdinalIgnoreCase))
                {
                    var raw = decoded.Substring(WikiScheme.Length).Trim();
                    if (broken.TryGetValue(raw, out var wikiMessage)) return BrokenAnchor(wikiMessage);
                    var edge = wikiEdges.FirstOrDefault(e => string.Equals(e.Link.RawTarget.Trim(), raw, StringComparison.Ordinal));
                    if (edge?.ToDocumentKey == null) return BrokenAnchor("Unresolved wiki link: " + raw);
                    var hash = raw.IndexOf('#');
                    var fragment = hash >= 0 ? "#" + Uri.EscapeDataString(raw.Substring(hash + 1).Trim()) : string.Empty;
                    if (string.Equals(edge.ToDocumentKey, sourceRel, StringComparison.OrdinalIgnoreCase)) return "<a href=\"" + Attr(fragment.Length == 0 ? "#" : fragment) + "\"";
                    if (!htmlPaths.TryGetValue(edge.ToDocumentKey, out var targetPage)) return BrokenAnchor("Not part of this export: " + edge.ToDocumentKey);
                    return "<a href=\"" + Attr(RelativeUrl(pagePath, targetPage) + fragment) + "\"";
                }

                if (href.StartsWith("#", StringComparison.Ordinal)) return m.Value;

                var scheme = SchemePattern.Match(href);
                if (scheme.Success && scheme.Groups["scheme"].Value.Length > 1)
                {
                    var name = scheme.Groups["scheme"].Value.ToLowerInvariant();
                    if (name is "http" or "https" or "mailto") return "<a href=\"" + Attr(href) + "\" rel=\"noopener noreferrer\"";
                    return BrokenAnchor(name + ": links are blocked");
                }

                if (broken.TryGetValue(href.Trim(), out var message) || broken.TryGetValue(decoded.Trim(), out message)) return BrokenAnchor(message);

                var fragmentIndex = decoded.IndexOf('#');
                var pathPart = fragmentIndex >= 0 ? decoded.Substring(0, fragmentIndex) : decoded;
                var frag = fragmentIndex >= 0 ? "#" + Uri.EscapeDataString(decoded.Substring(fragmentIndex + 1)) : string.Empty;
                if (!WorkspaceIndexService.IsSupportedFile(pathPart)) return m.Value;

                var targetRel = NormalizeRelative(pathPart.StartsWith("/", StringComparison.Ordinal) ? pathPart.TrimStart('/') : sourceFolder + pathPart);
                if (targetRel == null || !htmlPaths.TryGetValue(targetRel, out var page)) return m.Value;
                return "<a href=\"" + Attr(RelativeUrl(pagePath, page) + frag) + "\"";
            });
        }

        private static string? NormalizeRelative(string path)
        {
            var parts = new List<string>();
            foreach (var segment in path.Replace('\\', '/').Split('/'))
            {
                if (segment.Length == 0 || segment == ".") continue;
                if (segment == "..")
                {
                    if (parts.Count == 0) return null;
                    parts.RemoveAt(parts.Count - 1);
                    continue;
                }

                parts.Add(segment);
            }

            return string.Join("/", parts);
        }

        private static string Attr(string value) => WebUtility.HtmlEncode(value);

        private static MarkdownPipeline CreatePipeline()
        {
            var builder = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml();
            builder.Extensions.RemoveAll(extension => extension is Markdig.Extensions.Diagrams.DiagramExtension);
            return builder.Build();
        }
    }
}
