using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Builds an automatic walkthrough for a diagram without <c>%% @step</c> lines (spec §5.2):
    /// <list type="bullet">
    /// <item>flowchart: Kahn topological order (ties by first appearance, cycles broken at the earliest
    /// remaining node); one step per node, or per subgraph with <see cref="WalkthroughAutoOptions.GroupBySubgraph"/>;</item>
    /// <item>sequence: one step per message with both participants;</item>
    /// <item>state: BFS from <c>[*]</c> (a composite's inner <c>[*]</c> first), unreached states after, in declaration order;</item>
    /// <item>ER / class: one step per entity / class in declaration order;</item>
    /// <item>any other family: the single "Whole picture" step.</item>
    /// </list>
    /// Each step also reveals every edge whose two ends are visible (in source order). The last step is
    /// always "Whole picture" (<c>show=* focus=none zoom=fit</c>). Deterministic; never throws.
    /// </summary>
    public static class WalkthroughAutoStepper
    {
        public const string WholePictureTitle = "Whole picture";
        public const int MaxTitleLength = 60;

        public static WalkthroughDocument Generate(string? diagramSource, int diagramIndex, WalkthroughAutoOptions? options = null)
        {
            options ??= new WalkthroughAutoOptions();
            var maxSteps = System.Math.Clamp(options.MaxSteps, 2, WalkthroughDirectiveParser.MaxSteps);
            diagramIndex = System.Math.Max(0, diagramIndex);
            var warnings = new List<string>();
            WalkthroughDiagramInfo info;
            var reveal = new Revealer();
            try
            {
                var source = diagramSource ?? string.Empty;
                if (source.Length > WalkthroughDirectiveParser.MaxSourceLength)
                {
                    warnings.Add("The diagram is too long for an automatic walkthrough; showing the whole picture.");
                    source = string.Empty;
                }
                info = WalkthroughDiagramInfo.Analyze(source, diagramIndex);
                warnings.AddRange(info.Warnings);
                reveal.Edges.AddRange(info.Targets.Where(t => t.Kind == WalkthroughTargetKinds.Edge));
                switch (info.Type)
                {
                    case "flowchart": Flowchart(info, options.GroupBySubgraph, reveal); break;
                    case "sequence": Sequence(info, reveal); break;
                    case "state": State(info, reveal); break;
                    case "er":
                    case "class": InOrder(info, reveal); break;
                }
            }
            catch (Exception ex)
            {
                warnings.Add("The automatic walkthrough couldn't read the diagram: " + ex.GetType().Name);
                info = new WalkthroughDiagramInfo();
                reveal = new Revealer();
            }

            var steps = reveal.Steps;
            if (steps.Count > maxSteps - 1)
            {
                warnings.Add($"The automatic walkthrough shows the first {maxSteps - 1} steps; the rest appear in the whole picture.");
                steps = steps.Take(maxSteps - 1).ToList();
            }

            var result = new List<WalkthroughStep>(steps.Count + 1);
            foreach (var step in steps) result.Add(step with { Index = result.Count });
            result.Add(new WalkthroughStep(result.Count, WholePictureTitle, null, new[] { WalkthroughTarget.Everything },
                Array.Empty<WalkthroughTarget>(), WalkthroughDirectiveParser.ZoomFit, 0));

            var title = string.IsNullOrEmpty(info.Title) ? $"Diagram {diagramIndex + 1}" : info.Title;
            return new WalkthroughDocument(diagramIndex, title, null, result, warnings) { DiagramType = info.Type };
        }

        /// <summary>Accumulates visibility and emits one step per <see cref="Add"/>.</summary>
        private sealed class Revealer
        {
            private readonly List<WalkthroughTarget> _visible = new();
            private readonly HashSet<WalkthroughTarget> _visibleSet = new();
            private readonly HashSet<string> _visibleIds = new(StringComparer.Ordinal);

            public readonly List<WalkthroughTarget> Edges = new();
            public readonly List<WalkthroughStep> Steps = new();

            public bool IsVisible(string id) => _visibleIds.Contains(id);

            public void Add(string title, IEnumerable<WalkthroughTarget> items)
            {
                var added = new List<WalkthroughTarget>();
                foreach (var item in items)
                {
                    if (!_visibleSet.Add(item)) continue;
                    _visible.Add(item);
                    added.Add(item);
                    if (item.Kind is WalkthroughTargetKinds.Node or WalkthroughTargetKinds.Cluster or WalkthroughTargetKinds.Participant) _visibleIds.Add(item.Id);
                }
                if (added.Count == 0) return;

                foreach (var edge in Edges)
                {
                    if (_visibleSet.Contains(edge) || !_visibleIds.Contains(edge.From!) || !_visibleIds.Contains(edge.To!)) continue;
                    _visibleSet.Add(edge);
                    _visible.Add(edge);
                    added.Add(edge);
                }

                if (_visible.Count > WalkthroughDirectiveParser.MaxTargetsPerStep) return; // the whole picture covers the rest
                Steps.Add(new WalkthroughStep(Steps.Count, title, null, _visible.ToArray(), added.Take(WalkthroughDirectiveParser.MaxTargetsPerStep).ToArray(),
                    WalkthroughDirectiveParser.ZoomAuto, 0));
            }
        }

        private static string TitleFor(WalkthroughDiagramInfo info, string id)
        {
            var title = WalkthroughDiagramInfo.CleanTitle(info.Labels.TryGetValue(id, out var label) ? label : id, MaxTitleLength);
            return title.Length == 0 ? WalkthroughDiagramInfo.CleanTitle(id, MaxTitleLength) : title;
        }

        private static void Flowchart(WalkthroughDiagramInfo info, bool groupBySubgraph, Revealer reveal)
        {
            var model = FlowchartStatementParser.Parse(info.Lines, info.Block!);
            if (model == null) return;
            var structure = DrawioFlowchartStructure.Build(model, info.Lines);
            var parents = structure.Subgraphs.ToDictionary(s => s.Id, s => s.ParentId, StringComparer.Ordinal);

            var nodes = model.NodeIds.Where(id => !model.SubgraphIds.Contains(id)).ToList();
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < nodes.Count; i++) order[nodes[i]] = i;

            var indegree = new int[nodes.Count];
            var outgoing = new List<int>[nodes.Count];
            for (var i = 0; i < nodes.Count; i++) outgoing[i] = new List<int>();
            foreach (var edge in model.Edges)
            {
                if (!order.TryGetValue(edge.From, out var from) || !order.TryGetValue(edge.To, out var to) || from == to) continue;
                outgoing[from].Add(to);
                indegree[to]++;
            }

            var remaining = new SortedSet<int>(Enumerable.Range(0, nodes.Count));
            var ready = new SortedSet<int>(Enumerable.Range(0, nodes.Count).Where(i => indegree[i] == 0));

            void MarkRevealed(int node)
            {
                if (!remaining.Remove(node)) return;
                ready.Remove(node);
                foreach (var next in outgoing[node])
                {
                    if (--indegree[next] == 0 && remaining.Contains(next)) ready.Add(next);
                }
            }

            IEnumerable<WalkthroughTarget> ClusterChain(string? subgraph)
            {
                var chain = new List<string>();
                var guard = 0;
                while (subgraph != null && guard++ < 256)
                {
                    chain.Insert(0, subgraph);
                    subgraph = parents.TryGetValue(subgraph, out var parent) ? parent : null;
                }
                return chain.Select(WalkthroughTarget.ForCluster);
            }

            var guardSteps = 0;
            while (remaining.Count > 0 && guardSteps++ < 100_000)
            {
                // A cycle: break it at the earliest-declared remaining node
                var node = ready.Count > 0 ? ready.Min : remaining.Min;
                var id = nodes[node];
                structure.Membership.TryGetValue(id, out var subgraph);

                if (groupBySubgraph && subgraph != null)
                {
                    var members = Enumerable.Range(0, nodes.Count)
                        .Where(i => remaining.Contains(i) && structure.Membership.TryGetValue(nodes[i], out var s) && s == subgraph)
                        .ToList();
                    foreach (var member in members) MarkRevealed(member);
                    var items = ClusterChain(subgraph).Concat(members.Select(i => WalkthroughTarget.ForNode(nodes[i])));
                    reveal.Add(TitleFor(info, subgraph), items);
                }
                else
                {
                    MarkRevealed(node);
                    reveal.Add(TitleFor(info, id), ClusterChain(subgraph).Append(WalkthroughTarget.ForNode(id)));
                }
            }
        }

        private static void Sequence(WalkthroughDiagramInfo info, Revealer reveal)
        {
            var model = SequenceStatementParser.Parse(info.Lines, info.Block!);
            if (model == null) return;
            foreach (var message in model.Messages)
            {
                var label = WalkthroughDiagramInfo.CleanTitle(message.Label, MaxTitleLength);
                if (label.Length == 0) label = WalkthroughDiagramInfo.CleanTitle(TitleFor(info, message.From) + " → " + TitleFor(info, message.To), MaxTitleLength);
                reveal.Add(label, new[]
                {
                    WalkthroughTarget.ForParticipant(message.From),
                    WalkthroughTarget.ForParticipant(message.To),
                    WalkthroughTarget.ForMessage(message.Index + 1)
                });
            }
        }

        private static void State(WalkthroughDiagramInfo info, Revealer reveal)
        {
            var model = StateStatementParser.Parse(info.Lines, info.Block!);
            if (model == null) return;

            var neighbours = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var adjacentPseudo = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var state in model.States)
            {
                neighbours[state.Id] = new List<string>();
                adjacentPseudo[state.Id] = new List<string>();
            }
            foreach (var state in model.States)
            {
                // A composite is entered through its own [*]
                var innerStart = state.Id + StateStatementParser.StartSuffix;
                if (state.Kind == StateNodeKind.Composite && model.Find(innerStart) != null) neighbours[state.Id].Add(innerStart);
            }
            foreach (var transition in model.Transitions)
            {
                if (!neighbours.ContainsKey(transition.From) || !neighbours.ContainsKey(transition.To)) continue;
                neighbours[transition.From].Add(transition.To);
                if (model.Find(transition.From)!.IsPseudo) adjacentPseudo[transition.To].Add(transition.From);
                if (model.Find(transition.To)!.IsPseudo) adjacentPseudo[transition.From].Add(transition.To);
            }

            var visited = new HashSet<string>(StringComparer.Ordinal);
            var order = new List<string>();
            var seeds = new List<string>();
            if (model.Find(StateStatementParser.StartSuffix) != null) seeds.Add(StateStatementParser.StartSuffix);
            seeds.AddRange(model.States.Select(s => s.Id));
            foreach (var seed in seeds)
            {
                if (!visited.Add(seed)) continue;
                var queue = new Queue<string>();
                queue.Enqueue(seed);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    order.Add(current);
                    foreach (var next in neighbours[current])
                    {
                        if (visited.Add(next)) queue.Enqueue(next);
                    }
                }
            }

            foreach (var id in order)
            {
                var state = model.Find(id)!;
                if (state.IsPseudo) continue;

                var items = new List<WalkthroughTarget>();
                var chain = new List<string>();
                var parent = state.ParentId;
                var guard = 0;
                while (parent != null && guard++ < StateStatementParser.MaxNesting + 2)
                {
                    chain.Insert(0, parent);
                    parent = model.Find(parent)?.ParentId;
                }
                items.AddRange(chain.Select(c => WalkthroughTarget.ForNode(WalkthroughDiagramInfo.MapStateId(model, c))));
                items.Add(WalkthroughTarget.ForNode(WalkthroughDiagramInfo.MapStateId(model, id)));
                items.AddRange(adjacentPseudo[id].Select(p => WalkthroughTarget.ForNode(WalkthroughDiagramInfo.MapStateId(model, p))));
                reveal.Add(TitleFor(info, WalkthroughDiagramInfo.MapStateId(model, id)), items);
            }
        }

        private static void InOrder(WalkthroughDiagramInfo info, Revealer reveal)
        {
            foreach (var node in info.Targets.Where(t => t.Kind == WalkthroughTargetKinds.Node).ToList())
            {
                reveal.Add(TitleFor(info, node.Id), new[] { node });
            }
        }
    }
}
