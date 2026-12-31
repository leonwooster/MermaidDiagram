using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Options for <see cref="PrDiffReportBuilder"/>. <see cref="SvgPaths"/> maps
    /// <see cref="PrDiffReportBuilder.SvgKey"/> keys to report-relative image paths (only with <c>--svg</c>).
    /// </summary>
    public sealed record PrDiffReportOptions
    {
        public const int DefaultMaxChars = 60_000;

        public IReadOnlyDictionary<string, string>? SvgPaths { get; init; }

        /// <summary>GitHub comments are limited to 65,536 characters; the Markdown report stays below this.</summary>
        public int MaxChars { get; init; } = DefaultMaxChars;

        /// <summary>Used for the JSON <c>exitCode</c> (Mode A with <c>--fail-on-drift</c>).</summary>
        public bool FailOnDrift { get; init; }

        /// <summary>Overrides the tool version (tests); null uses the installed app version.</summary>
        public string? ToolVersion { get; init; }
    }

    /// <summary>
    /// Markdown (PR comment) and JSON reports for <c>--diff-pr</c> (v1.7). Everything that comes
    /// from diagrams or paths is escaped so it can't break tables, fences or HTML, @-mention people
    /// or autolink issues. Pure.
    /// </summary>
    public static class PrDiffReportBuilder
    {
        public const string MarkerComment = "<!-- mermaid-diagram-pr-diff v1 -->";
        public const string RefDiffHeading = "## 🧜 Mermaid diagram changes";
        public const string DriftHeading = "## 🧜 Diagram drift check";
        public const int MaxLabelLength = 80;
        public const int MaxDetailedDiagrams = 30;
        public const int MaxListedElements = 25;
        public const int SchemaVersion = 1;
        public const string ToolName = "MermaidDiagram";
        public const string MarkdownFileName = "pr-diagram-diff.md";
        public const string JsonFileName = "pr-diagram-diff.json";
        public const string DiagramsFolderName = "diagrams";

        private static readonly Regex IssueReference = new(@"(?<!&)#(?=\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        private static readonly Regex BacktickRun = new("`+", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        #region Escaping (pure, tested)

        /// <summary>
        /// Plain text for Markdown/HTML: <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c> as entities; Markdown
        /// punctuation (<c>\ ` * _ [ ] |</c>) backslash-escaped; newlines → space; <c>@</c> → <c>&amp;#64;</c>;
        /// <c>#123</c> → <c>#&amp;#8203;123</c>.
        /// </summary>
        public static string EscapeText(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var builder = new StringBuilder(text.Length + 8);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                switch (c)
                {
                    case '#' when i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]):
                        builder.Append("#&#8203;");
                        break;
                    case '&': builder.Append("&amp;"); break;
                    case '<': builder.Append("&lt;"); break;
                    case '>': builder.Append("&gt;"); break;
                    case '@': builder.Append("&#64;"); break;
                    case '\r': break;
                    case '\n': case '\t': builder.Append(' '); break;
                    case '\\': case '`': case '*': case '_': case '[': case ']': case '|':
                        builder.Append('\\').Append(c);
                        break;
                    default:
                        if (!char.IsControl(c)) builder.Append(c);
                        break;
                }
            }
            return builder.ToString();
        }

        /// <summary>A table cell: <see cref="EscapeText"/> (which turns <c>|</c> into <c>\|</c> and newlines into spaces).</summary>
        public static string EscapeTableCell(string? text) => EscapeText(text);

        /// <summary><c>#123</c> → <c>#&amp;#8203;123</c> (a zero-width space stops issue autolinks).</summary>
        public static string NeutralizeIssueReferences(string? text) =>
            string.IsNullOrEmpty(text) ? string.Empty : IssueReference.Replace(text, "#&#8203;");

        /// <summary>At most <paramref name="max"/> characters; longer text is cut and ends with "…".</summary>
        public static string CapLabel(string? text, int max = MaxLabelLength)
        {
            var value = (text ?? string.Empty).Replace("\r", string.Empty).Replace('\n', ' ').Trim();
            if (max < 1) max = 1;
            return value.Length <= max ? value : value.Substring(0, max - 1).TrimEnd() + "…";
        }

        /// <summary>Length of the longest run of backticks in <paramref name="text"/> (0 when none).</summary>
        public static int LongestBacktickRun(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var longest = 0;
            foreach (Match run in BacktickRun.Matches(text)) longest = System.Math.Max(longest, run.Length);
            return longest;
        }

        /// <summary>
        /// An inline code span whose backtick fence is longer than any run in the content (padded with
        /// spaces when the content starts or ends with a backtick). Newlines → space. In tables
        /// (<paramref name="inTable"/>) <c>|</c> becomes <c>\|</c>, which GFM requires even inside code.
        /// </summary>
        public static string CodeSpan(string? text, bool inTable = false)
        {
            var value = (text ?? string.Empty).Replace("\r", string.Empty).Replace('\n', ' ');
            if (inTable) value = value.Replace("|", "\\|", StringComparison.Ordinal);
            if (value.Length == 0) return "` `";
            var fence = new string('`', LongestBacktickRun(value) + 1);
            var pad = value.StartsWith('`') || value.EndsWith('`') ? " " : string.Empty;
            return fence + pad + value + pad + fence;
        }

        /// <summary>A fenced block (<c>```lang</c>) whose fence is longer than any backtick run in <paramref name="code"/> (at least 3).</summary>
        public static string Fence(string? code, string language)
        {
            var body = (code ?? string.Empty).Replace("\r\n", "\n").TrimEnd('\n');
            var fence = new string('`', System.Math.Max(3, LongestBacktickRun(body) + 1));
            return fence + language + "\n" + body + "\n" + fence;
        }

        /// <summary>A <c>```mermaid</c> block that the code can't break out of.</summary>
        public static string MermaidFence(string? code) => Fence(code, "mermaid");

        /// <summary>Lowercase <c>[a-z0-9-]</c> slug of a path (<c>docs/architecture.md</c> → <c>docs-architecture-md</c>); "file" when empty.</summary>
        public static string Slug(string? path)
        {
            var builder = new StringBuilder();
            foreach (var c in (path ?? string.Empty).ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) builder.Append(c);
                else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
            }
            var slug = builder.ToString().Trim('-');
            if (slug.Length > 80) slug = slug.Substring(0, 80).Trim('-');
            return slug.Length == 0 ? "file" : slug;
        }

        /// <summary><c>&lt;details id&gt;</c> anchor: <c>d-</c> + slug + <c>-</c> + 1-based diagram number.</summary>
        public static string Anchor(string? path, int index) =>
            "d-" + Slug(path) + "-" + (System.Math.Max(0, index) + 1).ToString(CultureInfo.InvariantCulture);

        /// <summary>Report-relative SVG path: <c>diagrams/{slug}-d{n}-{before|after}.svg</c> (n 1-based).</summary>
        public static string SvgFileName(string? path, int index, PrDiffSide side) =>
            DiagramsFolderName + "/" + Slug(path) + "-d" + (System.Math.Max(0, index) + 1).ToString(CultureInfo.InvariantCulture)
            + (side == PrDiffSide.Before ? "-before" : "-after") + ".svg";

        /// <summary>Key of <see cref="PrDiffReportOptions.SvgPaths"/> for a diagram side.</summary>
        public static string SvgKey(string path, int index, PrDiffSide side) =>
            path + "\u001f" + index.ToString(CultureInfo.InvariantCulture) + "\u001f" + (side == PrDiffSide.Before ? "before" : "after");

        /// <summary>The first 7 characters of a hash.</summary>
        public static string ShortHash(string? hash) =>
            string.IsNullOrEmpty(hash) ? string.Empty : hash.Length <= 7 ? hash : hash.Substring(0, 7);

        #endregion

        #region Markdown

        private enum Detail { Full, NoMermaid, NoLists }

        public static string BuildMarkdown(PrDiffReport report, PrDiffReportOptions? options = null)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            options ??= new PrDiffReportOptions();
            var max = options.MaxChars > 0 ? options.MaxChars : PrDiffReportOptions.DefaultMaxChars;
            var total = report.Mode == PrDiffMode.RefDiff
                ? report.Files.Sum(f => f.Diagrams.Count)
                : report.DriftChecks.Count(d => d.Status != DriftStatus.Clean);
            var detailed = System.Math.Min(total, MaxDetailedDiagrams);

            foreach (var level in new[] { Detail.Full, Detail.NoMermaid, Detail.NoLists })
            {
                var text = Render(report, options, level, detailed, int.MaxValue, 0);
                if (text.Length <= max) return text;
            }

            // Still too long: drop details from the end, then table rows
            for (var keep = detailed - 1; keep >= 0; keep--)
            {
                var text = Render(report, options, Detail.NoLists, keep, int.MaxValue, total - keep);
                if (text.Length <= max) return text;
            }
            var rows = report.Mode == PrDiffMode.RefDiff ? total : report.DriftChecks.Count;
            for (var keepRows = rows - 1; keepRows >= 0; keepRows--)
            {
                var text = Render(report, options, Detail.NoLists, 0, keepRows, total);
                if (text.Length <= max || keepRows == 0) return text;
            }
            return Render(report, options, Detail.NoLists, 0, 0, total);
        }

        private static string Render(PrDiffReport report, PrDiffReportOptions options, Detail level, int detailLimit, int rowLimit, int truncatedCount)
        {
            var md = new StringBuilder();
            md.Append(MarkerComment).Append('\n');
            if (report.Mode == PrDiffMode.RefDiff) RenderRefDiff(md, report, options, level, detailLimit, rowLimit);
            else RenderDrift(md, report, level, detailLimit, rowLimit);

            if (truncatedCount == 0 && level != Detail.Full)
            {
                md.Append(level == Detail.NoMermaid
                    ? "_Report shortened: before/after Mermaid sources omitted. Use --format json for the full data._\n\n"
                    : "_Report shortened: Mermaid sources and element lists omitted. Use --format json for the full data._\n\n");
            }
            else if (truncatedCount > 0)
            {
                md.Append("_Report truncated (").Append(truncatedCount.ToString(CultureInfo.InvariantCulture))
                  .Append(" more diagram").Append(truncatedCount == 1 ? "" : "s")
                  .Append("). Use --format json for the full data._\n\n");
            }

            var footer = new List<string>();
            if (report.Mode == PrDiffMode.RefDiff && report.FilesWithoutDiagramChanges > 0)
            {
                var n = report.FilesWithoutDiagramChanges;
                footer.Add($"_{n.ToString(CultureInfo.InvariantCulture)} file{(n == 1 ? "" : "s")} changed without diagram changes._");
            }
            footer.Add("_Generated by " + ToolName + " " + EscapeText(GetToolVersion(options)) + "_");
            md.Append(string.Join(" · ", footer)).Append('\n');
            return md.ToString();
        }

        private static void RenderRefDiff(StringBuilder md, PrDiffReport report, PrDiffReportOptions options, Detail level, int detailLimit, int rowLimit)
        {
            md.Append(RefDiffHeading).Append("\n\n");

            var baseText = "**base** " + CodeSpan(report.BaseRef ?? "?")
                + (string.IsNullOrEmpty(report.BaseHash) ? string.Empty : " (" + CodeSpan(ShortHash(report.BaseHash)) + ")");
            var headText = report.HeadRef == null
                ? "**head** working tree"
                : "**head** " + CodeSpan(report.HeadRef) + (string.IsNullOrEmpty(report.HeadHash) ? string.Empty : " (" + CodeSpan(ShortHash(report.HeadHash)) + ")");
            var files = report.Totals.FilesChanged;
            var diagrams = report.Totals.DiagramsChanged;
            md.Append(baseText).Append(" → ").Append(headText)
              .Append(" · **").Append(files.ToString(CultureInfo.InvariantCulture)).Append(files == 1 ? " file" : " files").Append("**")
              .Append(" · **").Append(diagrams.ToString(CultureInfo.InvariantCulture)).Append(diagrams == 1 ? " diagram changed" : " diagrams changed").Append("**\n\n");

            RenderProblems(md, report);

            var all = report.Files.SelectMany(f => f.Diagrams.Select(d => (File: f, Diagram: d))).ToList();
            if (all.Count == 0)
            {
                md.Append(report.Errors.Count > 0 ? "_No diagram changes could be computed._\n\n" : "_No diagram changes._\n\n");
                return;
            }

            md.Append("| File | Diagram | Type | Nodes | Edges | |\n|---|---|---|---|---|---|\n");
            for (var i = 0; i < all.Count && i < rowLimit; i++)
            {
                var (file, diagram) = all[i];
                md.Append("| ").Append(CodeSpan(file.Path, inTable: true))
                  .Append(file.OldPath != null && file.Status == PrFileStatus.Renamed ? " ← " + CodeSpan(file.OldPath, inTable: true) : string.Empty)
                  .Append(StatusSuffix(file.Status))
                  .Append(" | ").Append(DiagramCell(diagram))
                  .Append(" | ").Append(EscapeTableCell(diagram.DiagramType))
                  .Append(" | ").Append(NodesCell(diagram.Diff))
                  .Append(" | ").Append(EdgesCell(diagram.Diff))
                  .Append(" | ").Append(i < detailLimit ? "[details](#" + Anchor(file.Path, diagram.Index) + ")" : string.Empty)
                  .Append(" |\n");
            }
            md.Append('\n');

            if (all.Count > MaxDetailedDiagrams && detailLimit >= MaxDetailedDiagrams)
            {
                md.Append("_Details are shown for the first ").Append(MaxDetailedDiagrams.ToString(CultureInfo.InvariantCulture))
                  .Append(" of ").Append(all.Count.ToString(CultureInfo.InvariantCulture)).Append(" changed diagrams._\n\n");
            }

            for (var i = 0; i < all.Count && i < detailLimit; i++)
            {
                var (file, diagram) = all[i];
                RenderDiagramDetails(md, file, diagram, options, level);
            }
        }

        private static string StatusSuffix(PrFileStatus status) => status switch
        {
            PrFileStatus.Added => " (added)",
            PrFileStatus.Deleted => " (deleted)",
            PrFileStatus.Renamed => " (renamed)",
            _ => string.Empty
        };

        private static string DiagramCell(PrDiagramChange diagram)
        {
            var number = (diagram.Index + 1).ToString(CultureInfo.InvariantCulture);
            return IsDefaultTitle(diagram) ? number : number + " · " + EscapeTableCell(CapLabel(diagram.Title));
        }

        private static bool IsDefaultTitle(PrDiagramChange diagram) =>
            string.IsNullOrWhiteSpace(diagram.Title) || diagram.Title == $"Diagram {diagram.Index + 1}";

        private static string NodesCell(DiagramDiffResult diff)
        {
            if (!diff.IsStructural) return "—";
            var s = diff.Summary;
            var parts = new List<string>();
            if (s.AddedNodes > 0) parts.Add("🟢 +" + s.AddedNodes.ToString(CultureInfo.InvariantCulture));
            if (s.RemovedNodes > 0) parts.Add("🔴 −" + s.RemovedNodes.ToString(CultureInfo.InvariantCulture));
            if (s.ModifiedNodes > 0) parts.Add("🟡 ~" + s.ModifiedNodes.ToString(CultureInfo.InvariantCulture));
            return parts.Count == 0 ? "—" : string.Join(" · ", parts);
        }

        private static string EdgesCell(DiagramDiffResult diff)
        {
            if (!diff.IsStructural)
            {
                var text = diff.TextDiff?.Summary;
                return text == null ? "—"
                    : "text: 🟢 +" + text.AddedLines.ToString(CultureInfo.InvariantCulture) + " / 🔴 −" + text.RemovedLines.ToString(CultureInfo.InvariantCulture) + " lines";
            }
            var s = diff.Summary;
            if (s.AddedEdges + s.RemovedEdges + s.ModifiedEdges == 0) return "—";
            var cell = "🟢 +" + s.AddedEdges.ToString(CultureInfo.InvariantCulture) + " / 🔴 −" + s.RemovedEdges.ToString(CultureInfo.InvariantCulture);
            if (s.ModifiedEdges > 0) cell += " · 🟡 ~" + s.ModifiedEdges.ToString(CultureInfo.InvariantCulture);
            return cell;
        }

        private static void RenderDiagramDetails(StringBuilder md, PrFileChange file, PrDiagramChange diagram, PrDiffReportOptions options, Detail level)
        {
            var number = (diagram.Index + 1).ToString(CultureInfo.InvariantCulture);
            md.Append("<details id=\"").Append(Anchor(file.Path, diagram.Index)).Append("\"><summary><b>")
              .Append(EscapeText(file.Path)).Append("</b> · Diagram ").Append(number);
            if (!IsDefaultTitle(diagram)) md.Append(" · ").Append(EscapeText(CapLabel(diagram.Title)));
            md.Append("</summary>\n\n");

            var diff = diagram.Diff;
            if (level != Detail.NoLists)
            {
                if (diff.IsStructural)
                {
                    AppendNodeList(md, "🟢 **Added nodes:**", diff.Nodes.Where(n => n.Kind == DiagramChangeKind.Added).ToList(), false);
                    AppendNodeList(md, "🔴 **Removed nodes:**", diff.Nodes.Where(n => n.Kind == DiagramChangeKind.Removed).ToList(), false);
                    AppendNodeList(md, "🟡 **Modified nodes:**", diff.Nodes.Where(n => n.Kind == DiagramChangeKind.Modified).ToList(), true);
                    AppendEdgeList(md, "🟢 **Added edges:**", diff.Edges.Where(e => e.Kind == DiagramChangeKind.Added).ToList(), false);
                    AppendEdgeList(md, "🔴 **Removed edges:**", diff.Edges.Where(e => e.Kind == DiagramChangeKind.Removed).ToList(), false);
                    AppendEdgeList(md, "🟡 **Modified edges:**", diff.Edges.Where(e => e.Kind == DiagramChangeKind.Modified).ToList(), true);
                    if (!diff.Summary.HasChanges) md.Append("- No node or edge changes (text only).\n");
                }
                else
                {
                    var text = diff.TextDiff?.Summary;
                    md.Append("- Text diff (").Append(EscapeText(diff.DiagramType)).Append(" diagrams aren't compared structurally): ")
                      .Append("+").Append((text?.AddedLines ?? 0).ToString(CultureInfo.InvariantCulture))
                      .Append(" / −").Append((text?.RemovedLines ?? 0).ToString(CultureInfo.InvariantCulture)).Append(" lines\n");
                }
                md.Append('\n');
            }

            if (level == Detail.Full)
            {
                if (diagram.BeforeCode != null)
                {
                    md.Append("**Before** (removed elements highlighted)\n\n")
                      .Append(MermaidFence(PrDiffHighlightBuilder.Build(diagram.BeforeCode, diff, PrDiffSide.Before))).Append("\n\n");
                }
                if (diagram.AfterCode != null)
                {
                    md.Append("**After** (added and modified elements highlighted)\n\n")
                      .Append(MermaidFence(PrDiffHighlightBuilder.Build(diagram.AfterCode, diff, PrDiffSide.After))).Append("\n\n");
                }
            }

            AppendSvg(md, options, file.Path, diagram.Index, PrDiffSide.Before, number);
            AppendSvg(md, options, file.Path, diagram.Index, PrDiffSide.After, number);
            md.Append("</details>\n\n");
        }

        private static void AppendSvg(StringBuilder md, PrDiffReportOptions options, string path, int index, PrDiffSide side, string number)
        {
            if (options.SvgPaths == null || !options.SvgPaths.TryGetValue(SvgKey(path, index, side), out var svg) || string.IsNullOrWhiteSpace(svg)) return;
            // Only generated, relative [a-z0-9-/.] paths: nothing from the diagram reaches the URL
            var safe = svg.Replace('\\', '/');
            if (safe.Contains("..", StringComparison.Ordinal) || safe.StartsWith('/') || !safe.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '-' or '/' or '.' or '_')) return;
            md.Append("![Diagram ").Append(number).Append(side == PrDiffSide.Before ? " before" : " after").Append("](").Append(safe).Append(")\n\n");
        }

        private static void AppendNodeList(StringBuilder md, string heading, IReadOnlyList<NodeDiff> nodes, bool modified)
        {
            if (nodes.Count == 0) return;
            var items = nodes.Take(MaxListedElements).Select(n =>
            {
                var node = n.After ?? n.Before;
                var item = CodeSpan(CapLabel(n.Id));
                if (modified)
                {
                    var details = new List<string>();
                    if (n.Before != null && n.After != null && MermaidDiagramDiffService.NormalizeLabel(n.Before.Label) != MermaidDiagramDiffService.NormalizeLabel(n.After.Label))
                    {
                        details.Add("label \"" + EscapeText(CapLabel(n.Before.Label)) + "\" → \"" + EscapeText(CapLabel(n.After.Label)) + "\"");
                    }
                    if (n.Before != null && n.After != null && !string.Equals(n.Before.Shape, n.After.Shape, StringComparison.Ordinal))
                    {
                        details.Add("shape " + CodeSpan(n.Before.Shape ?? "none") + " → " + CodeSpan(n.After.Shape ?? "none"));
                    }
                    if (details.Count == 0 && n.ChangeDetail != null) details.Add(EscapeText(n.ChangeDetail));
                    return details.Count == 0 ? item : item + ": " + string.Join(", ", details);
                }
                return node != null && !string.Equals(node.Label, n.Id, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(node.Label)
                    ? item + " (" + EscapeText(CapLabel(node.Label)) + ")"
                    : item;
            }).ToList();
            md.Append("- ").Append(heading).Append(' ').Append(string.Join(", ", items));
            if (nodes.Count > MaxListedElements) md.Append(", … (+").Append((nodes.Count - MaxListedElements).ToString(CultureInfo.InvariantCulture)).Append(" more)");
            md.Append('\n');
        }

        private static void AppendEdgeList(StringBuilder md, string heading, IReadOnlyList<EdgeDiff> edges, bool modified)
        {
            if (edges.Count == 0) return;
            var items = edges.Take(MaxListedElements).Select(e =>
            {
                var item = CodeSpan(CapLabel(e.From) + " → " + CapLabel(e.To));
                var label = (e.After ?? e.Before)?.Label;
                if (modified && e.ChangeDetail != null) return item + ": " + EscapeText(e.ChangeDetail);
                return string.IsNullOrWhiteSpace(label) ? item : item + " (" + EscapeText(CapLabel(label)) + ")";
            }).ToList();
            md.Append("- ").Append(heading).Append(' ').Append(string.Join(", ", items));
            if (edges.Count > MaxListedElements) md.Append(", … (+").Append((edges.Count - MaxListedElements).ToString(CultureInfo.InvariantCulture)).Append(" more)");
            md.Append('\n');
        }

        private static void RenderProblems(StringBuilder md, PrDiffReport report)
        {
            foreach (var error in report.Errors) md.Append("> ⚠️ **Error:** ").Append(EscapeText(error)).Append("\n\n");
            if (report.Warnings.Count > 0)
            {
                foreach (var warning in report.Warnings) md.Append("- ⚠️ ").Append(EscapeText(warning)).Append('\n');
                md.Append('\n');
            }
            if (report.Notes.Count > 0)
            {
                foreach (var note in report.Notes) md.Append("- ℹ️ ").Append(EscapeText(note)).Append('\n');
                md.Append('\n');
            }
        }

        private static void RenderDrift(StringBuilder md, PrDiffReport report, Detail level, int detailLimit, int rowLimit)
        {
            md.Append(DriftHeading).Append("\n\n");
            var checks = report.DriftChecks;
            var drift = checks.Count(c => c.Status == DriftStatus.Drift);
            var errors = checks.Count(c => c.Status == DriftStatus.Error);
            var clean = checks.Count(c => c.Status == DriftStatus.Clean);
            md.Append("**").Append(checks.Count.ToString(CultureInfo.InvariantCulture)).Append(checks.Count == 1 ? " check" : " checks").Append("**")
              .Append(" · ✅ ").Append(clean.ToString(CultureInfo.InvariantCulture)).Append(" clean")
              .Append(" · ❌ ").Append(drift.ToString(CultureInfo.InvariantCulture)).Append(" drift")
              .Append(" · ⚠️ ").Append(errors.ToString(CultureInfo.InvariantCulture)).Append(errors == 1 ? " error" : " errors").Append("\n\n");

            RenderProblems(md, report);
            if (checks.Count == 0)
            {
                md.Append("_No drift checks ran._\n\n");
                return;
            }

            md.Append("| Status | File | Diagram | Source | Mode | Summary |\n|---|---|---|---|---|---|\n");
            var detailed = 0;
            var anchors = new Dictionary<DriftCheckResult, string>();
            foreach (var check in checks)
            {
                if (check.Status == DriftStatus.Clean) continue;
                if (detailed >= detailLimit) break;
                anchors[check] = Anchor(check.File, check.DiagramIndex);
                detailed++;
            }

            for (var i = 0; i < checks.Count && i < rowLimit; i++)
            {
                var check = checks[i];
                md.Append("| ").Append(check.Status switch { DriftStatus.Clean => "✅ Clean", DriftStatus.Drift => "❌ Drift", _ => "⚠️ Error" })
                  .Append(" | ").Append(CodeSpan(check.File, inTable: true)).Append(":").Append(check.Line.ToString(CultureInfo.InvariantCulture))
                  .Append(" | ").Append((check.DiagramIndex + 1).ToString(CultureInfo.InvariantCulture))
                  .Append(" | ").Append(CodeSpan(check.Source, inTable: true))
                  .Append(" | ").Append(CliPrDiffOptionsParser.GetGeneratorModeName(check.Mode))
                  .Append(" | ").Append(DriftSummary(check));
                if (anchors.TryGetValue(check, out var anchor)) md.Append(" · [details](#").Append(anchor).Append(')');
                md.Append(" |\n");
            }
            md.Append('\n');

            foreach (var (check, anchor) in anchors)
            {
                md.Append("<details id=\"").Append(anchor).Append("\"><summary><b>").Append(EscapeText(check.File)).Append("</b> · Diagram ")
                  .Append((check.DiagramIndex + 1).ToString(CultureInfo.InvariantCulture)).Append(" · ").Append(check.Status == DriftStatus.Drift ? "drift" : "error")
                  .Append("</summary>\n\n");
                if (!string.IsNullOrEmpty(check.Message)) md.Append(EscapeText(check.Message)).Append("\n\n");
                if (level != Detail.NoLists && check.Diff is { IsStructural: true } diff && diff.Summary.HasChanges)
                {
                    AppendNodeList(md, "🟢 **Missing from the committed diagram:**", diff.Nodes.Where(n => n.Kind == DiagramChangeKind.Added).ToList(), false);
                    AppendNodeList(md, "🔴 **No longer generated:**", diff.Nodes.Where(n => n.Kind == DiagramChangeKind.Removed).ToList(), false);
                    AppendNodeList(md, "🟡 **Changed:**", diff.Nodes.Where(n => n.Kind == DiagramChangeKind.Modified).ToList(), true);
                    AppendEdgeList(md, "🟢 **Missing edges:**", diff.Edges.Where(e => e.Kind == DiagramChangeKind.Added).ToList(), false);
                    AppendEdgeList(md, "🔴 **Stale edges:**", diff.Edges.Where(e => e.Kind == DiagramChangeKind.Removed).ToList(), false);
                    md.Append('\n');
                }
                if (level == Detail.Full && check.CanonicalTextDiff is { } textDiff && textDiff.Summary.HasChanges)
                {
                    md.Append(Fence(MarkdownDiffService.FormatUnifiedDiff(textDiff), "diff")).Append("\n\n");
                }
                md.Append("</details>\n\n");
            }
        }

        private static string DriftSummary(DriftCheckResult check)
        {
            switch (check.Status)
            {
                case DriftStatus.Clean:
                    return "Up to date";
                case DriftStatus.Error:
                    return EscapeTableCell(CapLabel(check.Message ?? "Error", 120));
                default:
                    var text = check.CanonicalTextDiff?.Summary;
                    var parts = new List<string>();
                    if (check.Diff is { IsStructural: true } diff && diff.Summary.HasChanges)
                    {
                        var s = diff.Summary;
                        parts.Add("nodes 🟢 +" + s.AddedNodes.ToString(CultureInfo.InvariantCulture) + " / 🔴 −" + s.RemovedNodes.ToString(CultureInfo.InvariantCulture)
                                  + (s.ModifiedNodes > 0 ? " / 🟡 ~" + s.ModifiedNodes.ToString(CultureInfo.InvariantCulture) : string.Empty));
                        parts.Add("edges 🟢 +" + s.AddedEdges.ToString(CultureInfo.InvariantCulture) + " / 🔴 −" + s.RemovedEdges.ToString(CultureInfo.InvariantCulture));
                    }
                    if (text != null) parts.Add("+" + text.AddedLines.ToString(CultureInfo.InvariantCulture) + " / −" + text.RemovedLines.ToString(CultureInfo.InvariantCulture) + " lines");
                    return parts.Count == 0 ? "Out of date" : string.Join(" · ", parts);
            }
        }

        private static string GetToolVersion(PrDiffReportOptions options) =>
            string.IsNullOrWhiteSpace(options.ToolVersion) ? AppUpdateService.GetInstalledVersion() : options.ToolVersion.Trim();

        #endregion

        #region JSON

        /// <summary>
        /// The JSON report (schema version 1, camelCase, indented). Diagram <c>index</c> is 0-based
        /// (the Markdown report shows 1-based numbers). Only changed nodes and edges are listed.
        /// The repository's local path is not included.
        /// </summary>
        public static string BuildJson(PrDiffReport report, PrDiffReportOptions? options = null)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            options ??= new PrDiffReportOptions();

            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteNumber("schemaVersion", SchemaVersion);
                w.WriteString("tool", ToolName);
                w.WriteString("toolVersion", GetToolVersion(options));
                w.WriteString("mode", report.Mode == PrDiffMode.RefDiff ? "refDiff" : "driftCheck");

                w.WriteStartObject("base");
                WriteNullableString(w, "ref", report.BaseRef);
                WriteNullableString(w, "hash", report.BaseHash);
                w.WriteEndObject();

                w.WriteStartObject("head");
                WriteNullableString(w, "ref", report.HeadRef);
                WriteNullableString(w, "hash", report.HeadHash);
                w.WriteBoolean("workingTree", report.HeadIsWorkingTree);
                w.WriteEndObject();

                var t = report.Totals;
                w.WriteStartObject("totals");
                w.WriteNumber("filesChanged", t.FilesChanged);
                w.WriteNumber("diagramsChanged", t.DiagramsChanged);
                w.WriteNumber("addedNodes", t.AddedNodes);
                w.WriteNumber("removedNodes", t.RemovedNodes);
                w.WriteNumber("modifiedNodes", t.ModifiedNodes);
                w.WriteNumber("addedEdges", t.AddedEdges);
                w.WriteNumber("removedEdges", t.RemovedEdges);
                w.WriteNumber("modifiedEdges", t.ModifiedEdges);
                w.WriteNumber("driftCount", t.DriftCount);
                w.WriteNumber("errorCount", t.ErrorCount);
                w.WriteNumber("filesWithoutDiagramChanges", report.FilesWithoutDiagramChanges);
                w.WriteEndObject();

                w.WriteStartArray("files");
                foreach (var file in report.Files) WriteFile(w, file, options);
                w.WriteEndArray();

                w.WriteStartArray("drift");
                foreach (var check in report.DriftChecks) WriteDrift(w, check);
                w.WriteEndArray();

                WriteStrings(w, "warnings", report.Warnings);
                WriteStrings(w, "errors", report.Errors);
                WriteStrings(w, "notes", report.Notes);
                w.WriteBoolean("truncated", report.Truncated);
                w.WriteNumber("exitCode", PrDiagramDiffService.GetExitCode(report, options.FailOnDrift));
                w.WriteString("generatedAt", report.GeneratedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WriteFile(Utf8JsonWriter w, PrFileChange file, PrDiffReportOptions options)
        {
            w.WriteStartObject();
            w.WriteString("path", file.Path);
            WriteNullableString(w, "oldPath", file.OldPath);
            w.WriteString("status", file.Status.ToString().ToLowerInvariant());
            w.WriteNumber("unchangedDiagrams", file.UnchangedDiagramCount);
            w.WriteStartArray("diagrams");
            foreach (var diagram in file.Diagrams)
            {
                var diff = diagram.Diff;
                w.WriteStartObject();
                w.WriteNumber("index", diagram.Index);
                w.WriteString("title", diagram.Title);
                w.WriteString("type", diagram.DiagramType);
                w.WriteBoolean("structural", diff.IsStructural);
                w.WriteNumber("line", diagram.Line);
                WriteSummary(w, diff);
                WriteElements(w, diff);
                w.WriteStartObject("svg");
                WriteNullableString(w, "before", LookupSvg(options, file.Path, diagram.Index, PrDiffSide.Before));
                WriteNullableString(w, "after", LookupSvg(options, file.Path, diagram.Index, PrDiffSide.After));
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }

        private static void WriteDrift(Utf8JsonWriter w, DriftCheckResult check)
        {
            w.WriteStartObject();
            w.WriteString("file", check.File);
            w.WriteNumber("line", check.Line);
            w.WriteNumber("index", check.DiagramIndex);
            w.WriteString("source", check.Source);
            w.WriteString("mode", CliPrDiffOptionsParser.GetGeneratorModeName(check.Mode));
            w.WriteString("status", check.Status.ToString().ToLowerInvariant());
            WriteNullableString(w, "message", check.Message);
            if (check.Diff != null)
            {
                w.WriteBoolean("structural", check.Diff.IsStructural);
                WriteSummary(w, check.Diff);
                WriteElements(w, check.Diff);
            }
            else
            {
                w.WriteNull("summary");
            }
            WriteNullableString(w, "canonicalDiff",
                check.CanonicalTextDiff is { Summary.HasChanges: true } textDiff ? MarkdownDiffService.FormatUnifiedDiff(textDiff) : null);
            w.WriteEndObject();
        }

        private static void WriteSummary(Utf8JsonWriter w, DiagramDiffResult diff)
        {
            var s = diff.Summary;
            w.WriteStartObject("summary");
            w.WriteNumber("addedNodes", s.AddedNodes);
            w.WriteNumber("removedNodes", s.RemovedNodes);
            w.WriteNumber("modifiedNodes", s.ModifiedNodes);
            w.WriteNumber("addedEdges", s.AddedEdges);
            w.WriteNumber("removedEdges", s.RemovedEdges);
            w.WriteNumber("modifiedEdges", s.ModifiedEdges);
            if (diff.TextDiff != null)
            {
                w.WriteNumber("addedLines", diff.TextDiff.Summary.AddedLines);
                w.WriteNumber("removedLines", diff.TextDiff.Summary.RemovedLines);
            }
            w.WriteEndObject();
        }

        private static void WriteElements(Utf8JsonWriter w, DiagramDiffResult diff)
        {
            w.WriteStartArray("nodes");
            foreach (var node in diff.Nodes)
            {
                if (node.Kind == DiagramChangeKind.Unchanged) continue;
                w.WriteStartObject();
                w.WriteString("id", node.Id);
                w.WriteString("change", MermaidDiagramDiffService.StatusName(node.Kind));
                WriteNullableString(w, "label", (node.After ?? node.Before)?.Label);
                WriteNullableString(w, "detail", node.ChangeDetail);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("edges");
            foreach (var edge in diff.Edges)
            {
                if (edge.Kind == DiagramChangeKind.Unchanged) continue;
                w.WriteStartObject();
                w.WriteString("from", edge.From);
                w.WriteString("to", edge.To);
                w.WriteNumber("occurrence", edge.Occurrence);
                w.WriteString("change", MermaidDiagramDiffService.StatusName(edge.Kind));
                WriteNullableString(w, "detail", edge.ChangeDetail);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        private static string? LookupSvg(PrDiffReportOptions options, string path, int index, PrDiffSide side) =>
            options.SvgPaths != null && options.SvgPaths.TryGetValue(SvgKey(path, index, side), out var svg) && !string.IsNullOrWhiteSpace(svg) ? svg : null;

        private static void WriteNullableString(Utf8JsonWriter w, string name, string? value)
        {
            if (value == null) w.WriteNull(name);
            else w.WriteString(name, value);
        }

        private static void WriteStrings(Utf8JsonWriter w, string name, IReadOnlyList<string> values)
        {
            w.WriteStartArray(name);
            foreach (var value in values) w.WriteStringValue(value);
            w.WriteEndArray();
        }

        #endregion
    }
}
