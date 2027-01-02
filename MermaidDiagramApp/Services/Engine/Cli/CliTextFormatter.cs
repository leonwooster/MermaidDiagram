using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Text output: GCC-style finding lines (<c>path:line:col: severity RULE message</c>, clickable in CI logs),
    /// one health line per document and a summary. ANSI colours only when asked for or on a TTY without NO_COLOR.
    /// </summary>
    public static class CliTextFormatter
    {
        private const string Reset = "\u001b[0m";
        private const string Red = "\u001b[31m";
        private const string Yellow = "\u001b[33m";
        private const string Cyan = "\u001b[36m";
        private const string Green = "\u001b[32m";
        private const string Bold = "\u001b[1m";

        /// <summary>auto = terminal and no <c>NO_COLOR</c>; always; never.</summary>
        public static bool UseColor(string? mode, bool isTerminal, Func<string, string?> env) => (mode ?? "auto") switch
        {
            "always" => true,
            "never" => false,
            _ => isTerminal && string.IsNullOrEmpty(env("NO_COLOR")) && !string.Equals(env("TERM"), "dumb", StringComparison.Ordinal)
        };

        public static string FormatFinding(CliFinding f, bool color)
        {
            var word = CliRules.SeverityWord(f.Severity);
            if (color)
            {
                var c = f.Severity switch { LintSeverity.Error => Red, LintSeverity.Warn => Yellow, _ => Cyan };
                word = c + word + Reset;
            }

            return string.Create(CultureInfo.InvariantCulture, $"{f.Path}:{System.Math.Max(1, f.Line)}:{System.Math.Max(1, f.Column)}: {word} {f.RuleId} {f.Message}");
        }

        /// <summary>"docs/arch.md  Health B (84)  S 36/40 · C 24/30 · R 24/30".</summary>
        public static string FormatHealth(CliDocumentHealth doc, bool color)
        {
            if (doc.Ignored) return doc.Path + "  ignored by config";
            if (doc.Health == null) return doc.Path + "  Health –  not analyzed (supported: flowchart, sequence, class, ER, state)";
            var h = doc.Health;
            var grade = h.Grade.ToString();
            if (color) grade = (h.Score >= 80 ? Green : h.Score >= 60 ? Yellow : Red) + Bold + grade + Reset;
            var parts = h.Categories.Select(c => string.Create(CultureInfo.InvariantCulture, $"{CategoryLetter(c.Category)} {c.Score}/{c.Weight}"));
            return string.Create(CultureInfo.InvariantCulture, $"{doc.Path}  Health {grade} ({h.Score})  {string.Join(" · ", parts)}");
        }

        public static char CategoryLetter(LintCategory category) => category switch
        {
            LintCategory.Structure => 'S',
            LintCategory.Complexity => 'C',
            _ => 'R'
        };

        /// <summary>"3 files · 1 error · 2 warnings · 0 info".</summary>
        public static string FormatSummary(int files, IReadOnlyCollection<CliFinding> findings)
        {
            var errors = findings.Count(f => f.Severity == LintSeverity.Error);
            var warnings = findings.Count(f => f.Severity == LintSeverity.Warn);
            var infos = findings.Count(f => f.Severity == LintSeverity.Info);
            return string.Create(CultureInfo.InvariantCulture,
                $"{files} {(files == 1 ? "file" : "files")} · {errors} {(errors == 1 ? "error" : "errors")} · {warnings} {(warnings == 1 ? "warning" : "warnings")} · {infos} info");
        }

        /// <summary>The whole text report.</summary>
        public static string FormatReport(IReadOnlyList<CliFinding> findings, IReadOnlyList<CliDocumentHealth>? health, int files, bool color, bool quiet)
        {
            var sb = new StringBuilder();
            foreach (var f in SarifWriter.Order(findings)) sb.Append(FormatFinding(f, color)).Append('\n');
            if (!quiet && health != null)
            {
                foreach (var doc in health.OrderBy(d => d.Path, StringComparer.Ordinal)) sb.Append(FormatHealth(doc, color)).Append('\n');
            }

            sb.Append(FormatSummary(files, findings)).Append('\n');
            return sb.ToString();
        }

        public static string Paint(string text, string ansi, bool color) => color ? ansi + text + Reset : text;
    }
}
