using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Health score (spec §4.3): weights Structure/Complexity/Readability normalized to 100; per issue
    /// Error 10, Warn 4, Info 1; cycle issues × min(3, 1 + (members−2)/4); Info deducts at most 5 per
    /// category; a category never deducts more than its weight. Score = round(100 − Σ) clamped 0..100
    /// (away from zero); A ≥ 90, B ≥ 80, C ≥ 70, D ≥ 60, F below. Off issues and LINT000 never deduct.
    /// </summary>
    public static class LintHealthScorer
    {
        public const double ErrorPoints = 10;
        public const double WarnPoints = 4;
        public const double InfoPoints = 1;
        public const double InfoCapPerCategory = 5;

        public static double BasePoints(LintSeverity severity) => severity switch
        {
            LintSeverity.Error => ErrorPoints,
            LintSeverity.Warn => WarnPoints,
            LintSeverity.Info => InfoPoints,
            _ => 0
        };

        /// <summary>Multiplier for a cycle of <paramref name="members"/> nodes (1 for non-cycles, i.e. members &lt; 2).</summary>
        public static double CycleFactor(int members) => members < 2 ? 1 : System.Math.Min(3, 1 + (members - 2) / 4.0);

        /// <summary>Scores issues; <paramref name="cycleMembers"/> maps issue fingerprints to cycle sizes (optional).</summary>
        public static LintHealth Score(IReadOnlyList<LintIssue> issues, LintEffectiveConfig cfg, int elementCount, IReadOnlyDictionary<string, int>? cycleMembers = null)
        {
            var (ws, wc, wr) = cfg.NormalizedWeights();
            var weights = new Dictionary<LintCategory, double> { [LintCategory.Structure] = ws, [LintCategory.Complexity] = wc, [LintCategory.Readability] = wr };
            var categories = new List<LintCategoryScore>();
            double total = 0;
            foreach (var cat in new[] { LintCategory.Structure, LintCategory.Complexity, LintCategory.Readability })
            {
                double main = 0, info = 0;
                foreach (var issue in issues)
                {
                    if (issue.Category != cat || issue.RuleId == LintSuppressions.UnknownRuleId) continue;
                    var points = BasePoints(issue.Severity);
                    if (cycleMembers != null && cycleMembers.TryGetValue(issue.Fingerprint, out var members)) points *= CycleFactor(members);
                    if (issue.Severity == LintSeverity.Info) info += points;
                    else main += points;
                }

                var deduction = System.Math.Min(weights[cat], main + System.Math.Min(InfoCapPerCategory, info));
                total += deduction;
                var weight = (int)System.Math.Round(weights[cat], MidpointRounding.AwayFromZero);
                categories.Add(new LintCategoryScore(cat, weight, deduction,
                    Clamp((int)System.Math.Round(weights[cat] - deduction, MidpointRounding.AwayFromZero), 0, weight)));
            }

            var score = Clamp((int)System.Math.Round(100 - total, MidpointRounding.AwayFromZero), 0, 100);
            return new LintHealth(score, Grade(score), categories, elementCount);
        }

        public static char Grade(int score) => score >= 90 ? 'A' : score >= 80 ? 'B' : score >= 70 ? 'C' : score >= 60 ? 'D' : 'F';

        public static string GradeWord(char grade) => grade switch
        {
            'A' => "Excellent",
            'B' => "Good",
            'C' => "Fair",
            'D' => "Poor",
            _ => "Failing"
        };

        /// <summary>
        /// Document health: node-count-weighted mean of the analyzed diagrams (an empty diagram weighs 1).
        /// Null when no diagram was analyzed.
        /// </summary>
        public static LintHealth? Combine(IReadOnlyList<(LintHealth Health, int Nodes)> diagrams)
        {
            var list = diagrams.Where(d => d.Health != null).ToList();
            if (list.Count == 0) return null;
            double weightSum = list.Sum(d => (double)System.Math.Max(1, d.Nodes));
            double Weighted(Func<LintHealth, double> f) => list.Sum(d => f(d.Health) * System.Math.Max(1, d.Nodes)) / weightSum;
            var score = Clamp((int)System.Math.Round(Weighted(h => h.Score), MidpointRounding.AwayFromZero), 0, 100);
            var categories = new List<LintCategoryScore>();
            foreach (var cat in new[] { LintCategory.Structure, LintCategory.Complexity, LintCategory.Readability })
            {
                var first = list[0].Health.Categories.First(c => c.Category == cat);
                var deduction = Weighted(h => h.Categories.First(c => c.Category == cat).Deduction);
                categories.Add(new LintCategoryScore(cat, first.Weight, System.Math.Round(deduction, 2, MidpointRounding.AwayFromZero),
                    Clamp((int)System.Math.Round(Weighted(h => h.Categories.First(c => c.Category == cat).Score), MidpointRounding.AwayFromZero), 0, first.Weight)));
            }

            return new LintHealth(score, Grade(score), categories, list.Sum(d => d.Health.ElementCount));
        }

        /// <summary>Workspace health: plain mean of document scores (null when none).</summary>
        public static int? WorkspaceScore(IEnumerable<LintHealth?> documents)
        {
            var scores = documents.Where(h => h != null).Select(h => h!.Score).ToList();
            if (scores.Count == 0) return null;
            return (int)System.Math.Round(scores.Average(), MidpointRounding.AwayFromZero);
        }

        private static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }
}
