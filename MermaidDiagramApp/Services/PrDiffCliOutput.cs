using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>One before/after SVG the <c>--diff-pr --svg</c> runner renders (highlighted source).</summary>
    internal sealed record PrDiffSvgJob(string Key, string RelativePath, string Code);

    /// <summary>
    /// Pure-ish helpers of the <c>--diff-pr</c> CLI runner (App.CliPrDiff.cs): which report to build,
    /// where its files go (always inside the output folder), which SVGs to render and what goes to
    /// stderr. Kept out of the WinUI partial so it can be unit-tested.
    /// </summary>
    internal static class PrDiffCliOutput
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        /// <summary><c>pr-diagram-diff.md</c> or <c>pr-diagram-diff.json</c>.</summary>
        public static string ReportFileName(PrDiffFormat format) =>
            format == PrDiffFormat.Json ? PrDiffReportBuilder.JsonFileName : PrDiffReportBuilder.MarkdownFileName;

        /// <summary>The Markdown or JSON report text.</summary>
        public static string BuildReport(PrDiffReport report, PrDiffFormat format, PrDiffReportOptions? options = null) =>
            format == PrDiffFormat.Json
                ? PrDiffReportBuilder.BuildJson(report, options)
                : PrDiffReportBuilder.BuildMarkdown(report, options);

        /// <summary>
        /// The SVGs to render for a PR diff (Mode A only): one per existing side of every changed
        /// diagram, from the highlighted source, with generated report-relative file names.
        /// </summary>
        public static IReadOnlyList<PrDiffSvgJob> PlanSvgJobs(PrDiffReport report)
        {
            var jobs = new List<PrDiffSvgJob>();
            if (report == null || report.Mode != PrDiffMode.RefDiff) return jobs;

            foreach (var file in report.Files)
            {
                foreach (var diagram in file.Diagrams)
                {
                    AddJob(jobs, file.Path, diagram, PrDiffSide.Before, diagram.BeforeCode);
                    AddJob(jobs, file.Path, diagram, PrDiffSide.After, diagram.AfterCode);
                }
            }
            return jobs;
        }

        private static void AddJob(List<PrDiffSvgJob> jobs, string path, PrDiagramChange diagram, PrDiffSide side, string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return;
            var highlighted = diagram.Diff == null ? code : PrDiffHighlightBuilder.Build(code, diagram.Diff, side);
            jobs.Add(new PrDiffSvgJob(
                PrDiffReportBuilder.SvgKey(path, diagram.Index, side),
                PrDiffReportBuilder.SvgFileName(path, diagram.Index, side),
                highlighted));
        }

        /// <summary>
        /// Full path of a report-relative file inside <paramref name="outputDir"/>; null when the path
        /// is rooted or would leave the output folder (path guard for every write).
        /// </summary>
        public static string? ResolveInsideOutput(string outputDir, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(outputDir) || string.IsNullOrWhiteSpace(relativePath)) return null;
            try
            {
                var normalized = relativePath.Replace('\\', '/');
                if (normalized.StartsWith('/') || Path.IsPathRooted(relativePath) || normalized.Contains(':')) return null;

                var root = Path.GetFullPath(outputDir);
                var full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
                var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return full.StartsWith(rootWithSeparator, comparison) ? full : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Writes UTF-8 (no BOM) text to a report-relative path, creating folders. Returns the full path.</summary>
        public static string WriteFile(string outputDir, string relativePath, string content)
        {
            var full = ResolveInsideOutput(outputDir, relativePath)
                ?? throw new InvalidOperationException($"Refusing to write '{relativePath}' outside the output folder.");
            var directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(full, content ?? string.Empty, Utf8NoBom);
            return full;
        }

        /// <summary>Writes <c>pr-diagram-diff.md</c>/<c>.json</c> into the output folder (created if missing).</summary>
        public static string WriteReport(string outputDir, PrDiffFormat format, string content) =>
            WriteFile(outputDir, ReportFileName(format), content);

        /// <summary>Errors and warnings of the report, one stderr line each ("error: …", "warning: …").</summary>
        public static IReadOnlyList<string> DescribeProblems(PrDiffReport report)
        {
            var lines = new List<string>();
            if (report == null) return lines;
            lines.AddRange(report.Errors.Select(e => "error: " + e));
            lines.AddRange(report.DriftChecks
                .Where(d => d.Status == DriftStatus.Error && !string.IsNullOrWhiteSpace(d.Message))
                .Select(d => $"error: {d.File}:{d.Line.ToString(CultureInfo.InvariantCulture)}: {d.Message}"));
            lines.AddRange(report.Warnings.Select(w => "warning: " + w));
            if (report.Truncated) lines.Add("warning: the report was truncated (too many changed files).");
            return lines;
        }

        /// <summary>The one-line stderr summary printed at the end of a run.</summary>
        public static string FormatSummary(PrDiffReport report, int exitCode)
        {
            var t = report.Totals;
            var code = exitCode.ToString(CultureInfo.InvariantCulture);
            if (report.Mode == PrDiffMode.DriftCheck)
            {
                var checkedCount = report.DriftChecks.Count;
                return $"Drift check: {Plural(checkedCount, "diagram")} checked, {t.DriftCount.ToString(CultureInfo.InvariantCulture)} drifted, " +
                       $"{Plural(t.ErrorCount, "error")} (exit code {code}).";
            }
            return $"PR diagram diff: {Plural(t.DiagramsChanged, "diagram")} changed in {Plural(t.FilesChanged, "file")}" +
                   (t.ErrorCount > 0 ? $", {Plural(t.ErrorCount, "error")}" : string.Empty) +
                   $" (exit code {code}).";
        }

        private static string Plural(int count, string noun) =>
            count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? string.Empty : "s");
    }
}
