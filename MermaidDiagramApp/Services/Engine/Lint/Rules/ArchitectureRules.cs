using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>ARCH001 cyclic-dependency: each SCC of size &gt; 1, or a self-loop.</summary>
    public sealed class CyclicDependencyRule : LintRuleBase
    {
        public CyclicDependencyRule() : base("ARCH001", "cyclic-dependency", LintCategory.Structure, LintSeverity.Warn,
            "Nodes that depend on each other in a cycle (strongly connected components).", "flowchart", "class", "er") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var (keys, adjacency) = ctx.NodeGraph(n => !n.IsPseudo);
            var sccs = GraphAlgorithms.StronglyConnectedComponents(keys.Count, adjacency);
            foreach (var scc in sccs)
            {
                var selfLoop = scc.Count == 1 && adjacency[scc[0]].Contains(scc[0]);
                if (scc.Count < 2 && !selfLoop) continue;
                var members = scc.Select(i => keys[i]).ToList();
                var cycle = GraphAlgorithms.ShortestCycleInComponent(scc, adjacency) ?? new[] { scc[0], scc[0] };
                var path = cycle.Select(i => keys[i]).ToList();
                var elements = members.Select(id => ElementFor(ctx, ctx.Node(id)!)).ToList();
                for (var i = 0; i + 1 < path.Count; i++) elements.Add(LintElementRef.Edge(path[i], path[i + 1]));
                var first = members.Select(id => ctx.Node(id)!).OrderBy(n => n.Line).First();
                var message = selfLoop
                    ? $"'{members[0]}' depends on itself"
                    : $"Cycle of {members.Count} nodes: {string.Join(" → ", path)}";
                yield return new LintFinding(message, first.Line, Column(ctx, first.Line, first.Id), elements) { CycleMembers = System.Math.Max(2, members.Count) };
            }
        }

        /// <summary>State diagrams are only checked with <c>rules.ARCH001.options.includeState</c>.</summary>
        public static bool AppliesTo(LintContext ctx) => ctx.DiagramType != "state" || ctx.Config.OptionBool("ARCH001", "includeState", false);
    }

    /// <summary>ARCH002 orphan-node: degree 0.</summary>
    public sealed class OrphanNodeRule : LintRuleBase
    {
        public const string DefaultLegendPattern = "(?i)^\\s*(legend|key)\\b";

        public OrphanNodeRule() : base("ARCH002", "orphan-node", LintCategory.Structure, LintSeverity.Warn,
            "A node with no incoming or outgoing edges.", "flowchart", "class", "er", "state") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var legend = ctx.Config.OptionString(Id, "legendPattern", DefaultLegendPattern)!;
            Regex? legendRegex = null;
            try { legendRegex = new Regex(legend, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
            catch (ArgumentException) { }

            foreach (var n in ctx.Nodes)
            {
                if (n.IsPseudo || ctx.IsIgnored(n.Id) || ctx.Degree(n.Id) > 0) continue;
                if (ctx.DiagramType == "state" && ctx.Subgraphs.Any(s => s.Id == n.Id)) continue;
                if (n.ParentId != null && legendRegex != null)
                {
                    var sg = ctx.Subgraphs.FirstOrDefault(s => s.Id == n.ParentId);
                    bool isLegend;
                    try { isLegend = sg != null && (legendRegex.IsMatch(sg.Title) || legendRegex.IsMatch(sg.Id)); }
                    catch (RegexMatchTimeoutException) { isLegend = false; }
                    if (isLegend) continue;
                }

                yield return new LintFinding($"'{n.Id}' has no connections", n.Line, Column(ctx, n.Line, n.Id),
                    new[] { ElementFor(ctx, n) }, new[] { LintAutoFixService.RemoveOrphans });
            }
        }
    }

    /// <summary>ARCH003 disconnected-components: more than one weak component with ≥ 2 nodes.</summary>
    public sealed class DisconnectedComponentsRule : LintRuleBase
    {
        public DisconnectedComponentsRule() : base("ARCH003", "disconnected-components", LintCategory.Structure, LintSeverity.Info,
            "The diagram splits into several unconnected groups of nodes.", "flowchart", "class", "er") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var (keys, adjacency) = ctx.NodeGraph(n => !n.IsPseudo);
            var groups = GraphAlgorithms.WeakComponents(keys.Count, adjacency).Where(g => g.Count >= 2).ToList();
            if (groups.Count <= 1) yield break;
            var firsts = groups.Select(g => ctx.Node(keys[g[0]])!).ToList();
            var line = ctx.HeaderLine > 0 ? ctx.HeaderLine : firsts[0].Line;
            yield return new LintFinding($"{groups.Count} disconnected groups of nodes (starting at {string.Join(", ", firsts.Select(f => f.Id))})",
                line, Column(ctx, line, null), firsts.Select(f => ElementFor(ctx, f)).ToList());
        }
    }
}
