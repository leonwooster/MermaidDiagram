using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>STYLE001 duplicate-label: the same trimmed label (case-insensitive) on ≥ 2 distinct ids.</summary>
    public sealed class DuplicateLabelRule : LintRuleBase
    {
        public DuplicateLabelRule() : base("STYLE001", "duplicate-label", LintCategory.Readability, LintSeverity.Warn,
            "Several nodes show the same text, so readers can't tell them apart.", "flowchart", "state", "class", "er") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var groups = ctx.Nodes.Where(n => !n.IsPseudo && !ctx.IsIgnored(n.Id))
                .GroupBy(n => NormalizeLabel(n.Label), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Key.Length > 0 && g.Count() >= 2);
            foreach (var g in groups)
            {
                var nodes = g.OrderBy(n => n.Line).ToList();
                var second = nodes[1];
                yield return new LintFinding($"Label '{nodes[0].Label.Trim()}' is used by {nodes.Count} nodes: {string.Join(", ", nodes.Select(n => n.Id))}",
                    second.Line, Column(ctx, second.Line, second.Id), nodes.Select(n => ElementFor(ctx, n)).ToList(), new[] { LintAutoFixService.DedupeLabels });
            }
        }

        internal static string NormalizeLabel(string label) => Regex.Replace(label ?? string.Empty, @"\s+", " ").Trim();
    }

    /// <summary>STYLE002 inconsistent-id-casing: minority id styles when the majority is ≥ 60 %.</summary>
    public sealed class InconsistentIdCasingRule : LintRuleBase
    {
        public const double MajorityShare = 0.6;

        public InconsistentIdCasingRule() : base("STYLE002", "inconsistent-id-casing", LintCategory.Readability, LintSeverity.Info,
            "Ids mix naming styles (camelCase, PascalCase, snake_case, kebab-case, UPPER).", "flowchart", "state", "class", "er") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var nodes = ctx.Nodes.Where(n => !n.IsPseudo && !ctx.IsIgnored(n.Id)).ToList();
            var target = IdCasing.ResolveTarget(nodes.Select(n => n.Id), ctx.Config.IdCasing);
            if (target == null) yield break;
            foreach (var n in nodes)
            {
                if (IdCasing.Fits(n.Id, target)) continue;
                yield return new LintFinding($"Id '{n.Id}' doesn't follow the {target} style used by this diagram", n.Line, Column(ctx, n.Line, n.Id),
                    new[] { ElementFor(ctx, n) }, new[] { LintAutoFixService.NormalizeIdCasing });
            }
        }
    }

    /// <summary>STYLE003 unlabeled-edge: edges leaving decisions (default), every edge (<c>all</c>) or never (<c>off</c>).</summary>
    public sealed class UnlabeledEdgeRule : LintRuleBase
    {
        public UnlabeledEdgeRule() : base("STYLE003", "unlabeled-edge", LintCategory.Readability, LintSeverity.Info,
            "An edge without a label where one is expected (e.g. the branches of a decision).", "flowchart", "state") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var mode = ctx.Config.OptionString(Id, "requireEdgeLabels", ctx.Config.RequireEdgeLabels) ?? "decisions";
            if (mode == "off") yield break;
            foreach (var e in ctx.Edges)
            {
                if (!string.IsNullOrWhiteSpace(e.Label)) continue;
                var from = ctx.Node(e.From);
                if (from != null && from.IsPseudo) continue;
                if (mode == "decisions" && (from == null || !from.IsDecision)) continue;
                yield return new LintFinding(mode == "decisions" ? $"Edge {e.From} → {e.To} leaves a decision without a label" : $"Edge {e.From} → {e.To} has no label",
                    e.Line, Column(ctx, e.Line, e.From), new[] { EdgeRef(ctx, e) });
            }
        }
    }

    /// <summary>STYLE004 missing-direction: <c>flowchart</c>/<c>graph</c> header without TB/TD/BT/RL/LR (class/er/state with <c>options.allTypes</c>).</summary>
    public sealed class MissingDirectionRule : LintRuleBase
    {
        public MissingDirectionRule() : base("STYLE004", "missing-direction", LintCategory.Readability, LintSeverity.Info,
            "The diagram doesn't state its layout direction.", "flowchart", "class", "er", "state") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            if (ctx.DiagramType != "flowchart" && !ctx.Config.OptionBool(Id, "allTypes", false)) yield break;
            if (ctx.Direction != null || ctx.HeaderLine <= 0) yield break;
            var fixes = ctx.DiagramType == "flowchart" ? new[] { LintAutoFixService.AddDirection } : null;
            yield return new LintFinding("The diagram has no direction (TD, LR, …)", ctx.HeaderLine, Column(ctx, ctx.HeaderLine, null), Array.Empty<LintElementRef>(), fixes);
        }
    }

    /// <summary>STYLE005 long-label: longest label line (split on <c>&lt;br/&gt;</c> / newlines) &gt; maxLabelLength.</summary>
    public sealed class LongLabelRule : LintRuleBase
    {
        private static readonly Regex Breaks = new(@"<br\s*/?>|\\n|\n", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        public LongLabelRule() : base("STYLE005", "long-label", LintCategory.Readability, LintSeverity.Info,
            "A label is too long to read at a glance.", "flowchart", "state", "class", "er") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var max = ctx.Config.Threshold("maxLabelLength", Id);
            foreach (var n in ctx.Nodes)
            {
                if (n.IsPseudo || ctx.IsIgnored(n.Id)) continue;
                var longest = Breaks.Split(n.Label).Select(s => s.Trim().Length).DefaultIfEmpty(0).Max();
                if (longest <= max) continue;
                yield return new LintFinding($"Label of '{n.Id}' has a {longest}-character line (max {max})", n.Line, Column(ctx, n.Line, n.Id), new[] { ElementFor(ctx, n) });
            }
        }
    }

    /// <summary>STYLE006 generic-id (off by default): ids like <c>A</c>, <c>B1</c>, <c>node12</c> whose label says more.</summary>
    public sealed class GenericIdRule : LintRuleBase
    {
        private static readonly Regex Generic = new(@"^(?:[A-Za-z]|[A-Za-z]\d+|(?:node|n|id|step)\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        public GenericIdRule() : base("STYLE006", "generic-id", LintCategory.Readability, LintSeverity.Off,
            "Ids like A, B1 or node12 say nothing; derive them from the label.", "flowchart") { }

        public static bool IsGeneric(string id) => Generic.IsMatch(id);

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            foreach (var n in ctx.Nodes)
            {
                if (ctx.IsIgnored(n.Id) || !n.HasExplicitLabel || !IsGeneric(n.Id)) continue;
                if (string.Equals(n.Label.Trim(), n.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (IdCasing.Words(n.Label).Count == 0) continue;
                yield return new LintFinding($"Id '{n.Id}' is generic; its label is '{n.Label.Trim()}'", n.Line, Column(ctx, n.Line, n.Id),
                    new[] { ElementFor(ctx, n) }, new[] { LintAutoFixService.NormalizeIdCasing });
            }
        }
    }

    /// <summary>Id naming styles for STYLE002/STYLE006 and the <c>normalize-id-casing</c> fix.</summary>
    public static class IdCasing
    {
        public static IReadOnlyList<string> Styles { get; } = new[] { "camel", "pascal", "snake", "kebab", "upper" };

        private static readonly Regex Lower = new(@"^[a-z][a-z0-9]*$", RegexOptions.CultureInvariant);
        private static readonly Regex Camel = new(@"^[a-z][a-z0-9]*(?:[A-Z][a-z0-9]*)+$", RegexOptions.CultureInvariant);
        private static readonly Regex Pascal = new(@"^[A-Z][a-z0-9]+(?:[A-Z][a-z0-9]*)*$", RegexOptions.CultureInvariant);
        private static readonly Regex Snake = new(@"^[a-z][a-z0-9]*(?:_[a-z0-9]+)+$", RegexOptions.CultureInvariant);
        private static readonly Regex Kebab = new(@"^[a-z][a-z0-9]*(?:-[a-z0-9]+)+$", RegexOptions.CultureInvariant);
        private static readonly Regex Upper = new(@"^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*$", RegexOptions.CultureInvariant);

        /// <summary>Styles an id is compatible with (a single lowercase word fits camel, snake and kebab). Empty = other.</summary>
        public static IReadOnlyList<string> Classify(string id)
        {
            if (Lower.IsMatch(id)) return new[] { "camel", "snake", "kebab" };
            var list = new List<string>();
            if (Camel.IsMatch(id)) list.Add("camel");
            if (Pascal.IsMatch(id)) list.Add("pascal");
            if (Snake.IsMatch(id)) list.Add("snake");
            if (Kebab.IsMatch(id)) list.Add("kebab");
            if (Upper.IsMatch(id)) list.Add("upper");
            return list;
        }

        public static bool Fits(string id, string style) => Classify(id).Contains(style, StringComparer.Ordinal);

        /// <summary>
        /// The style to enforce: the configured one, or (auto) the style fitting the most ids when it fits
        /// ≥ 60 % of them and not all of them. Null when there is nothing to flag.
        /// </summary>
        public static string? ResolveTarget(IEnumerable<string> ids, string configured)
        {
            var list = ids.Distinct(StringComparer.Ordinal).ToList();
            if (list.Count == 0) return null;
            if (!string.IsNullOrEmpty(configured) && configured != "auto") return Styles.Contains(configured) ? configured : null;
            if (list.Count < 3) return null;
            string? best = null;
            var bestCount = 0;
            foreach (var style in Styles)
            {
                var count = list.Count(id => Fits(id, style));
                if (count > bestCount) { best = style; bestCount = count; }
            }

            if (best == null || bestCount == list.Count) return null;
            return bestCount >= MajorityShareCount(list.Count) ? best : null;
        }

        private static double MajorityShareCount(int total) => total * InconsistentIdCasingRule.MajorityShare;

        /// <summary>Words of an id or label: camel humps, <c>_</c>, <c>-</c>, spaces and punctuation split; letters/digits kept.</summary>
        public static IReadOnlyList<string> Words(string text)
        {
            var words = new List<string>();
            foreach (Match m in Regex.Matches(text ?? string.Empty, @"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+", RegexOptions.CultureInvariant))
            {
                words.Add(m.Value);
            }

            return words;
        }

        /// <summary>Formats <paramref name="text"/>'s words in <paramref name="style"/>; ids must start with a letter (prefix "n").</summary>
        public static string Format(string text, string style)
        {
            var words = Words(text).Select(w => w.ToLowerInvariant()).ToList();
            if (words.Count == 0) return text;
            string result = style switch
            {
                "pascal" => string.Concat(words.Select(Cap)),
                "snake" => string.Join("_", words),
                "kebab" => string.Join("-", words),
                "upper" => string.Join("_", words).ToUpperInvariant(),
                _ => words[0] + string.Concat(words.Skip(1).Select(Cap))
            };
            if (!char.IsLetter(result[0])) result = (style is "pascal" or "upper" ? "N" : "n") + result;
            return result;
        }

        private static string Cap(string w) => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w.Substring(1);
    }
}
