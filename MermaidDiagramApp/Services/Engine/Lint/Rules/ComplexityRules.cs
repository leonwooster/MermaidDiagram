using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>ARCH004 dense-subgraph: direct members &gt; maxNodesPerSubgraph.</summary>
    public sealed class DenseSubgraphRule : LintRuleBase
    {
        public DenseSubgraphRule() : base("ARCH004", "dense-subgraph", LintCategory.Complexity, LintSeverity.Warn,
            "A subgraph (or composite state / namespace) holds too many nodes directly.", "flowchart", "state", "class") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var max = ctx.Config.Threshold("maxNodesPerSubgraph", Id);
            foreach (var sg in ctx.Subgraphs)
            {
                if (sg.Members.Count <= max) continue;
                var fixes = new List<string> { LintAutoFixService.AnnotateDenseSubgraph };
                if (ctx.DiagramType == "flowchart" && !sg.HasNestedSubgraphs) fixes.Add(LintAutoFixService.SplitDenseSubgraph);
                yield return new LintFinding($"Subgraph '{sg.Id}' has {sg.Members.Count} nodes (max {max})", sg.StartLine,
                    Column(ctx, sg.StartLine, null), new[] { LintElementRef.Subgraph(sg.Id) }, fixes);
            }
        }
    }

    /// <summary>ARCH005 high-fan-out / ARCH006 high-fan-in (distinct neighbours).</summary>
    public sealed class FanRule : LintRuleBase
    {
        private readonly bool _out;

        private FanRule(bool outgoing)
            : base(outgoing ? "ARCH005" : "ARCH006", outgoing ? "high-fan-out" : "high-fan-in", LintCategory.Complexity, LintSeverity.Warn,
                outgoing ? "A node points at too many other nodes." : "Too many nodes point at one node.",
                "flowchart", "class", "er", "state", "sequence")
        {
            _out = outgoing;
        }

        public static FanRule Out() => new(true);
        public static FanRule In() => new(false);

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var max = ctx.Config.Threshold(_out ? "maxFanOut" : "maxFanIn", Id);
            foreach (var n in ctx.Nodes)
            {
                if (n.IsPseudo || ctx.IsIgnored(n.Id)) continue;
                var degree = _out ? ctx.OutDegree(n.Id) : ctx.InDegree(n.Id);
                if (degree <= max) continue;
                var what = ctx.DiagramType == "sequence" ? "participants" : "nodes";
                var message = _out ? $"'{n.Id}' has {degree} outgoing connections to distinct {what} (max {max})"
                                   : $"'{n.Id}' has {degree} incoming connections from distinct {what} (max {max})";
                yield return new LintFinding(message, n.Line, Column(ctx, n.Line, n.Id), new[] { ElementFor(ctx, n) });
            }
        }
    }

    /// <summary>ARCH007 crossing-hotspot: estimated (or layout) crossings &gt; maxCrossings.</summary>
    public sealed class CrossingHotspotRule : LintRuleBase
    {
        public CrossingHotspotRule() : base("ARCH007", "crossing-hotspot", LintCategory.Complexity, LintSeverity.Warn,
            "Many edges cross each other, which makes the layout hard to follow.", "flowchart", "state") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var max = ctx.Config.Threshold("maxCrossings", Id);
            var estimate = CrossingEstimator.Estimate(ctx);
            if (estimate.Crossings <= max) yield break;
            var top = Enumerable.Range(0, System.Math.Min(ctx.Edges.Count, estimate.PerEdge.Count))
                .Where(i => estimate.PerEdge[i] > 0)
                .OrderByDescending(i => estimate.PerEdge[i]).ThenBy(i => i)
                .Take(5).Select(i => ctx.Edges[i]).ToList();
            var line = ctx.HeaderLine > 0 ? ctx.HeaderLine : ctx.Block.ContentStartLine;
            var approx = estimate.FromLayout ? string.Empty : "≈";
            yield return new LintFinding($"{approx}{estimate.Crossings} edge crossings (max {max})", line, Column(ctx, line, null),
                top.Select(e => EdgeRef(ctx, e)).ToList());
        }
    }

    /// <summary>ARCH008 excessive-nesting: subgraph / composite / block depth &gt; maxNesting.</summary>
    public sealed class ExcessiveNestingRule : LintRuleBase
    {
        public ExcessiveNestingRule() : base("ARCH008", "excessive-nesting", LintCategory.Complexity, LintSeverity.Warn,
            "Subgraphs, composite states or sequence blocks are nested too deeply.", "flowchart", "state", "sequence") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var max = ctx.Config.Threshold("maxNesting", Id);
            foreach (var sg in ctx.Subgraphs)
            {
                if (sg.Depth != max + 1) continue; // report the first level that is too deep
                var what = ctx.DiagramType == "sequence" ? $"'{sg.Title}' block" : $"Subgraph '{sg.Id}'";
                var element = ctx.DiagramType == "sequence" ? new LintElementRef("subgraph", sg.Id) : LintElementRef.Subgraph(sg.Id);
                var deepest = ctx.Subgraphs.Where(s => s.StartLine >= sg.StartLine && s.EndLine <= sg.EndLine).Max(s => s.Depth);
                yield return new LintFinding($"{what} is nested {deepest} levels deep (max {max})", sg.StartLine, Column(ctx, sg.StartLine, null), new[] { element });
            }
        }
    }

    /// <summary>ARCH009 oversized-diagram: nodes &gt; maxNodes or edges &gt; maxEdges.</summary>
    public sealed class OversizedDiagramRule : LintRuleBase
    {
        public OversizedDiagramRule() : base("ARCH009", "oversized-diagram", LintCategory.Complexity, LintSeverity.Info,
            "The diagram has too many nodes or edges to read comfortably.", "flowchart", "sequence", "class", "er", "state") { }

        public override IEnumerable<LintFinding> Analyze(LintContext ctx)
        {
            var maxNodes = ctx.Config.Threshold("maxNodes", Id);
            var maxEdges = ctx.Config.Threshold("maxEdges", Id);
            var nodes = ctx.Nodes.Count(n => !n.IsPseudo);
            var edges = ctx.Edges.Count;
            if (nodes <= maxNodes && edges <= maxEdges) yield break;
            var line = ctx.HeaderLine > 0 ? ctx.HeaderLine : ctx.Block.ContentStartLine;
            yield return new LintFinding($"Diagram has {nodes} nodes and {edges} edges (max {maxNodes} nodes, {maxEdges} edges); consider splitting it",
                line, Column(ctx, line, null), Array.Empty<LintElementRef>());
        }
    }
}
