using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 architecture linter and layout health analyzer (spec §4.7). Pure and thread-safe
    /// (rules are stateless); the GUI runs it on a background thread, the CLI directly.
    /// </summary>
    public sealed class LintEngine
    {
        private static readonly Regex TitleLine = new(@"^\s*(?:title\s*:?\s+|accTitle\s*:\s*)(?<t>.+?)\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        private readonly IReadOnlyList<ILintRule> _rules;

        public LintEngine(IReadOnlyList<ILintRule>? rules = null)
        {
            _rules = rules ?? LintRuleCatalog.All;
        }

        public IReadOnlyList<ILintRule> Rules => _rules;

        /// <summary>
        /// Lints every diagram of a document. <paramref name="layouts"/> is keyed by 1-based diagram index.
        /// Ignored paths (config <c>ignore</c>) return an empty result with <c>Ignored = true</c>.
        /// </summary>
        public LintDocumentResult LintDocument(string relativePath, string text, bool isMarkdown, LintEffectiveConfig cfg,
            IReadOnlyDictionary<int, LintLayoutHint>? layouts = null, CancellationToken ct = default)
        {
            cfg ??= LintEffectiveConfig.Default;
            relativePath = (relativePath ?? string.Empty).Replace('\\', '/');
            if (cfg.IsIgnored(relativePath))
            {
                return new LintDocumentResult(relativePath, Array.Empty<LintDiagramResult>(), null, cfg.Diagnostics, true);
            }

            var lines = MarkdownFenceScanner.SplitLines(text);
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            var fileDisabled = !isMarkdown && LintSuppressions.Parse(lines, 1, lines.Length).DisablesAll;
            var results = new List<LintDiagramResult>();
            foreach (var block in blocks)
            {
                ct.ThrowIfCancellationRequested();
                LintLayoutHint? layout = null;
                layouts?.TryGetValue(block.Index + 1, out layout);
                results.Add(LintBlock(relativePath, lines, block, cfg, layout, fileDisabled));
            }

            var health = LintHealthScorer.Combine(results.Where(r => r.Health != null).Select(r => (r.Health!, r.Metrics.Nodes)).ToList());
            return new LintDocumentResult(relativePath, results, health, cfg.Diagnostics, false);
        }

        /// <summary>
        /// Lints many documents (the workspace scan's file list, workspace-relative <c>/</c> paths).
        /// Files that can't be read or aren't .md/.markdown/.mmd/.mermaid are skipped.
        /// </summary>
        /// <summary>Spec §4.7 entry point: lints every document node of the workspace link graph.</summary>
        public IReadOnlyList<LintDocumentResult> LintWorkspace(WorkspaceLinkGraph graph, Func<string, string?> readText,
            Func<string, LintEffectiveConfig> configFor, CancellationToken ct = default) =>
            LintWorkspace(graph.Nodes.Where(n => n.Kind == WorkspaceNodeKind.Document).Select(n => n.RelativePath), readText, configFor, ct);

        public IReadOnlyList<LintDocumentResult> LintWorkspace(IEnumerable<string> relativePaths, Func<string, string?> readText,
            Func<string, LintEffectiveConfig> configFor, CancellationToken ct = default)
        {
            var results = new List<LintDocumentResult>();
            foreach (var path in relativePaths.Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                if (!MermaidFileKinds.IsDiagramDocumentPath(path)) continue;
                var text = readText(path);
                if (text == null) continue;
                results.Add(LintDocument(path, text, MermaidFileKinds.IsMarkdownPath(path), configFor(path) ?? LintEffectiveConfig.Default, null, ct));
            }

            return results;
        }

        /// <summary>One diagram (used by the auto-fix service to re-lint the current text).</summary>
        public LintDiagramResult LintBlock(string relativePath, string[] lines, DiagramBlock block, LintEffectiveConfig cfg, LintLayoutHint? layout = null, bool fileDisabled = false)
        {
            var title = FindTitle(lines, block);
            var line = block.HeaderLine > 0 ? block.HeaderLine : block.ContentStartLine;
            var empty = new LintGraphMetrics(0, 0, 0, 0, 0, 0, 0, 0, 0, false);
            if (!cfg.AnalyzesType(block.Type)) return new LintDiagramResult(block.Index + 1, block.Type, title, line, Array.Empty<LintIssue>(), null, empty);
            var ctx = LintContextBuilder.Build(block, lines, cfg, layout);
            if (ctx == null) return new LintDiagramResult(block.Index + 1, block.Type, title, line, Array.Empty<LintIssue>(), null, empty);

            var suppressions = LintSuppressions.Parse(lines, block.ContentStartLine, block.ContentEndLine);
            var issues = new List<LintIssue>();
            var cycles = new Dictionary<string, int>(StringComparer.Ordinal);
            var disabled = fileDisabled || suppressions.DisablesAll;
            foreach (var rule in _rules)
            {
                var applies = rule.DiagramTypes.Contains(ctx.DiagramType)
                              || (rule is CyclicDependencyRule && ctx.DiagramType == "state" && cfg.OptionBool(rule.Id, "includeState", false));
                if (!applies || (rule is CyclicDependencyRule && !CyclicDependencyRule.AppliesTo(ctx))) continue;
                var severity = cfg.SeverityFor(rule);
                if (severity == LintSeverity.Off || disabled) continue;
                foreach (var f in rule.Analyze(ctx))
                {
                    if (suppressions.IsSuppressed(rule.Id, f.Line)) continue;
                    var issue = MakeIssue(rule.Id, rule.Name, rule.Category, severity, f, relativePath, block.Index + 1);
                    if (f.CycleMembers >= 2) cycles[issue.Fingerprint] = f.CycleMembers;
                    issues.Add(issue);
                }
            }

            foreach (var (l, id) in suppressions.UnknownIds)
            {
                issues.Add(MakeIssue(LintSuppressions.UnknownRuleId, LintSuppressions.UnknownRuleName, LintCategory.Readability, LintSeverity.Info,
                    new LintFinding($"Unknown rule id '{id}' in a mermaidlint directive", l, 1, Array.Empty<LintElementRef>()), relativePath, block.Index + 1, id));
            }

            issues = issues.OrderBy(i => i.Line).ThenBy(i => i.Column).ThenBy(i => i.RuleId, StringComparer.Ordinal).ThenBy(i => i.Fingerprint, StringComparer.Ordinal).ToList();
            var metrics = ComputeMetrics(ctx);
            var health = LintHealthScorer.Score(issues, cfg, metrics.Nodes + metrics.Edges, cycles);
            return new LintDiagramResult(block.Index + 1, block.Type, title, line, issues, health, metrics);
        }

        /// <summary>Graph metrics of a context (crossings estimated unless the context has a layout).</summary>
        public static LintGraphMetrics ComputeMetrics(LintContext ctx)
        {
            var (keys, adjacency) = ctx.NodeGraph(n => !n.IsPseudo);
            var sccs = GraphAlgorithms.StronglyConnectedComponents(keys.Count, adjacency);
            var cycles = sccs.Count(s => s.Count > 1 || adjacency[s[0]].Contains(s[0]));
            var components = GraphAlgorithms.WeakComponents(keys.Count, adjacency).Count;
            var real = ctx.Nodes.Where(n => !n.IsPseudo).ToList();
            var maxIn = real.Count == 0 ? 0 : real.Max(n => ctx.InDegree(n.Id));
            var maxOut = real.Count == 0 ? 0 : real.Max(n => ctx.OutDegree(n.Id));
            var crossing = CrossingEstimator.Estimate(ctx);
            return new LintGraphMetrics(real.Count, ctx.Edges.Count, ctx.DiagramType == "sequence" ? 0 : ctx.Subgraphs.Count, ctx.MaxNesting,
                components, cycles, maxIn, maxOut, crossing.Crossings, crossing.FromLayout);
        }

        internal static LintIssue MakeIssue(string ruleId, string ruleName, LintCategory category, LintSeverity severity, LintFinding f,
            string relativePath, int diagramIndex, string? extraKey = null)
        {
            var keys = f.Elements.Select(e => e.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (extraKey != null) keys.Add(extraKey);
            var fingerprint = Fingerprint(ruleId, relativePath, diagramIndex, keys);
            return new LintIssue(ruleId, ruleName, category, severity, f.Message, relativePath, diagramIndex, f.Line, System.Math.Max(1, f.Column),
                f.Elements, f.FixIds ?? Array.Empty<string>(), fingerprint);
        }

        /// <summary>First 16 hex of SHA-256("ruleId|path|d&lt;index&gt;|sorted keys"): survives line moves.</summary>
        public static string Fingerprint(string ruleId, string relativePath, int diagramIndex, IEnumerable<string> sortedKeys)
        {
            var text = ruleId + "|" + (relativePath ?? string.Empty).Replace('\\', '/') + "|d" + diagramIndex + "|" + string.Join(",", sortedKeys);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
            return Convert.ToHexString(hash).ToLowerInvariant().Substring(0, 16);
        }

        private static string? FindTitle(string[] lines, DiagramBlock block)
        {
            var end = System.Math.Min(block.ContentEndLine, lines.Length);
            var inFront = false;
            for (var l = block.ContentStartLine; l <= end; l++)
            {
                var t = lines[l - 1].Trim();
                if (l == block.ContentStartLine && t == "---") { inFront = true; continue; }
                if (inFront)
                {
                    if (t == "---") { inFront = false; continue; }
                    if (t.StartsWith("title:", StringComparison.Ordinal)) return t.Substring(6).Trim().Trim('"', '\'');
                    continue;
                }

                if (l > (block.HeaderLine > 0 ? block.HeaderLine + 3 : l)) break;
                var m = TitleLine.Match(lines[l - 1]);
                if (m.Success) return m.Groups["t"].Value;
            }

            return null;
        }
    }
}
