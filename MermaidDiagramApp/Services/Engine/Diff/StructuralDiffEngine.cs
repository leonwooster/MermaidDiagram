using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 structural diff (§2.5) on top of <see cref="MermaidDiagramDiffService"/> (kept unchanged; its
    /// result stays available as <see cref="StructuralDiagramDiff.Legacy"/> for the renderer). Adds flowchart
    /// subgraphs and membership (makeUniq, <see cref="FlowchartSubgraphIndex"/>), class members, ER attributes,
    /// class namespaces, state composites, sequence messages keyed by (from, to, label, occurrence) and
    /// participant order, deterministic rename detection, diagram pairing and churn/stability metrics.
    /// Pure: no IO; same input gives the same output.
    /// </summary>
    public static class StructuralDiffEngine
    {
        public const double RenameNeighbourhoodThreshold = 0.5;

        public static readonly IReadOnlyList<string> StructuralTypes = new[] { "flowchart", "sequence", "class", "state", "er" };

        /// <summary>Compares two versions of one diagram (code without fences). Lines are 1-based code lines.</summary>
        public static StructuralDiagramDiff CompareDiagram(string? before, string? after, int pairIndex = 0, string? title = null) =>
            CompareCore(before, after, pairIndex, title, 1, 1, DiagramPairingMethod.Index);

        /// <summary>
        /// Pairs the diagrams of two document versions (<see cref="DiagramPairing"/>) and compares each pair. Lines are
        /// document lines. A <c>.mmd</c> document (<paramref name="isMarkdown"/> false) is one diagram.
        /// </summary>
        public static StructuralDocumentDiff CompareDocuments(string? before, string? after, bool isMarkdown)
        {
            var pairs = DiagramPairing.Pair(DiagramPairing.Extract(before, isMarkdown), DiagramPairing.Extract(after, isMarkdown));
            var diagrams = new List<StructuralDiagramDiff>(pairs.Count);
            var added = new List<int>();
            var removed = new List<int>();
            for (var i = 0; i < pairs.Count; i++)
            {
                var p = pairs[i];
                var title = p.After?.DisplayTitle ?? p.Before!.DisplayTitle;
                var diff = CompareCore(p.Before?.Code, p.After?.Code, i, title,
                    p.Before?.ContentStartLine ?? 1, p.After?.ContentStartLine ?? 1, p.Method) with
                {
                    BeforeIndex = p.Before?.Index,
                    AfterIndex = p.After?.Index,
                    BeforeStartLine = p.Before?.ContentStartLine ?? 0,
                    AfterStartLine = p.After?.ContentStartLine ?? 0
                };
                diagrams.Add(diff);
                if (p.Before == null) added.Add(p.After!.Index);
                if (p.After == null) removed.Add(p.Before!.Index);
            }

            var totals = Metrics(
                diagrams.Sum(d => d.Metrics.Added), diagrams.Sum(d => d.Metrics.Removed), diagrams.Sum(d => d.Metrics.Modified),
                diagrams.Sum(d => d.Metrics.Unchanged), diagrams.Sum(d => d.Metrics.Renamed));
            return new StructuralDocumentDiff(diagrams, totals, added, removed);
        }

        /// <summary>Rounds like the spec: 1 decimal, midpoint away from zero.</summary>
        public static double Round1(double value) => System.Math.Round(value, 1, MidpointRounding.AwayFromZero);

        internal static StructuralDiffMetrics Metrics(int added, int removed, int modified, int unchanged, int renamed)
        {
            var union = added + removed + modified + unchanged;
            var churn = Round1((added + removed + modified) / (double)System.Math.Max(1, union) * 100.0);
            var stability = Round1(100.0 - System.Math.Min(100.0, churn));
            return new StructuralDiffMetrics(added, removed, modified, unchanged, renamed, churn, stability,
                removed + modified + unchanged, added + modified + unchanged);
        }

        private static StructuralDiagramDiff CompareCore(string? before, string? after, int pairIndex, string? title,
                                                         int beforeStartLine, int afterStartLine, DiagramPairingMethod pairedBy)
        {
            var legacy = MermaidDiagramDiffService.Compare(before, after);
            var textDiff = legacy.TextDiff ?? MarkdownDiffService.ComputeDiff(before ?? string.Empty, after ?? string.Empty, "Before", "After");
            var unified = MarkdownDiffService.FormatUnifiedDiff(textDiff, MarkdownDiffService.DefaultContextLines);

            if (!legacy.IsStructural)
            {
                var s = textDiff.Summary;
                var metrics = Metrics(s.AddedLines, s.RemovedLines, 0, s.UnchangedLines, 0);
                return new StructuralDiagramDiff(pairIndex, title, legacy.DiagramType, false, legacy, Array.Empty<StructuralElementChange>(),
                    metrics, unified, before, after, pairedBy);
            }

            var type = legacy.DiagramType;
            var b = string.IsNullOrWhiteSpace(before) ? Side.Empty : Extract(before!, type);
            var a = string.IsNullOrWhiteSpace(after) ? Side.Empty : Extract(after!, type);
            var changes = Compare(b, a, type, beforeStartLine - 1, afterStartLine - 1, out var unchanged, out var renamed);

            var m = Metrics(changes.Count(c => c.Change == DiagramChangeKind.Added), changes.Count(c => c.Change == DiagramChangeKind.Removed),
                changes.Count(c => c.Change == DiagramChangeKind.Modified), unchanged, renamed);
            return new StructuralDiagramDiff(pairIndex, title, type, true, legacy, changes, m, unified, before, after, pairedBy);
        }

        #region Extraction

        internal sealed class El
        {
            public StructuralElementKind Kind;
            public string Key = string.Empty;
            public string Id = string.Empty;
            public string? Label;
            public string? Shape;
            public string? Style;
            public int Line;
            public string? Parent;
            public int Order = -1;
            public string? Members;
            public string? From;
            public string? To;
            public string? Type;
        }

        internal sealed class Side
        {
            public static Side Empty => new();
            public Dictionary<string, El> Nodes { get; } = new(StringComparer.Ordinal);
            public List<El> Edges { get; } = new();
            public Dictionary<string, El> Subgraphs { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, El> Children { get; } = new(StringComparer.Ordinal);
        }

        private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static Side Extract(string code, string type)
        {
            var side = new Side();
            var graph = MermaidDiagramDiffService.ParseGraph(code);
            var lines = MarkdownFenceScanner.SplitLines(code);
            var block = MermaidElementLocator.EnumerateBlocks(code, isMarkdown: false).FirstOrDefault();
            var nodeKind = type switch
            {
                "state" => StructuralElementKind.State,
                "sequence" => StructuralElementKind.Participant,
                _ => StructuralElementKind.Node
            };

            foreach (var node in graph.Nodes.Values.OrderBy(n => n.Line).ThenBy(n => n.Id, StringComparer.Ordinal))
            {
                if (node.Id is MermaidDiagramDiffService.StateStartId or MermaidDiagramDiffService.StateEndId) continue;
                side.Nodes[node.Id] = new El { Kind = nodeKind, Key = node.Id, Id = node.Id, Label = node.Label, Shape = node.Shape, Line = node.Line };
            }

            if (type == "sequence")
            {
                var order = 0;
                foreach (var p in side.Nodes.Values.OrderBy(n => n.Line).ThenBy(n => n.Id, StringComparer.Ordinal)) p.Order = order++;
            }

            foreach (var edge in graph.Edges)
            {
                side.Edges.Add(new El
                {
                    Kind = type == "sequence" ? StructuralElementKind.Message : StructuralElementKind.Edge,
                    From = edge.From, To = edge.To, Label = edge.Label, Style = edge.Style, Line = edge.Line
                });
            }

            AssignEdgeKeys(side.Edges);
            if (block == null) return side;

            try
            {
                switch (type)
                {
                    case "flowchart": ExtractFlowchart(side, lines, block); break;
                    case "class": ExtractClass(side, lines, block); break;
                    case "er": ExtractEr(side, lines, block); break;
                    case "state": ExtractState(side, lines, block); break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException or RegexMatchTimeoutException)
            {
                System.Diagnostics.Debug.WriteLine($"Structural diff extraction skipped: {ex.Message}");
            }

            return side;
        }

        /// <summary>Edges: <c>From&gt;To#occ</c> per (from, to); messages: <c>From&gt;To:label#occ</c> per (from, to, label).</summary>
        internal static void AssignEdgeKeys(List<El> edges)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in edges)
            {
                var baseKey = e.Kind == StructuralElementKind.Message
                    ? e.From + ">" + e.To + ":" + MermaidDiagramDiffService.NormalizeLabel(e.Label)
                    : e.From + ">" + e.To;
                counts.TryGetValue(baseKey, out var occ);
                counts[baseKey] = occ + 1;
                e.Key = baseKey + "#" + occ.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static void ExtractFlowchart(Side side, string[] lines, DiagramBlock block)
        {
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null) return;
            var index = FlowchartSubgraphIndex.Build(model, lines);
            foreach (var span in index.Subgraphs)
            {
                side.Subgraphs[span.Id] = new El
                {
                    Kind = StructuralElementKind.Subgraph, Key = span.Id, Id = span.Id, Label = span.Title, Parent = span.ParentId, Line = span.StartLine
                };
                side.Nodes.Remove(span.Id);
            }

            foreach (var node in side.Nodes.Values) node.Parent = index.SubgraphOf(node.Id);
        }

        private static void ExtractClass(Side side, string[] lines, DiagramBlock block)
        {
            var model = ClassStatementParser.Parse(lines, block);
            if (model == null) return;
            foreach (var ns in model.Namespaces)
            {
                side.Subgraphs[ns.Name] = new El { Kind = StructuralElementKind.Subgraph, Key = ns.Name, Id = ns.Name, Label = ns.Name, Line = ns.StartLine };
            }

            foreach (var cls in model.Classes)
            {
                if (!side.Nodes.TryGetValue(cls.Name, out var node))
                {
                    node = new El { Kind = StructuralElementKind.Node, Key = cls.Name, Id = cls.Name, Label = cls.Name, Line = cls.FirstLine };
                    side.Nodes[cls.Name] = node;
                }

                node.Parent = cls.Declarations.Select(d => d.Namespace).FirstOrDefault(n => n != null);
                var keys = new List<string>();
                foreach (var member in cls.Members)
                {
                    var text = Spaces.Replace(member.Text, " ").Trim();
                    if (text.Length == 0) continue;
                    var key = cls.Name + "." + text;
                    if (side.Children.ContainsKey(key)) continue;
                    side.Children[key] = new El
                    {
                        Kind = StructuralElementKind.ClassMember, Key = key, Id = text, Label = text, Line = member.Line, Parent = cls.Name
                    };
                    keys.Add(text);
                }

                node.Members = string.Join("\n", keys.OrderBy(k => k, StringComparer.Ordinal));
            }
        }

        private static void ExtractEr(Side side, string[] lines, DiagramBlock block)
        {
            var model = ErStatementParser.Parse(lines, block);
            if (model == null) return;
            foreach (var entity in model.Entities)
            {
                if (!side.Nodes.TryGetValue(entity.Name, out var node))
                {
                    node = new El { Kind = StructuralElementKind.Node, Key = entity.Name, Id = entity.Name, Label = entity.Name, Line = entity.FirstLine };
                    side.Nodes[entity.Name] = node;
                }

                var sigs = new List<string>();
                foreach (var attr in entity.Attributes)
                {
                    var key = entity.Name + "." + attr.Name;
                    if (side.Children.ContainsKey(key)) continue;
                    var label = Spaces.Replace($"{attr.Type} {attr.Name} {attr.Keys}", " ").Trim();
                    side.Children[key] = new El
                    {
                        Kind = StructuralElementKind.ErAttribute, Key = key, Id = attr.Name, Label = label, Type = attr.Type,
                        Style = attr.Keys, Line = attr.Line, Parent = entity.Name
                    };
                    sigs.Add(label);
                }

                node.Members = string.Join("\n", sigs.OrderBy(k => k, StringComparer.Ordinal));
            }
        }

        private static void ExtractState(Side side, string[] lines, DiagramBlock block)
        {
            var model = StateStatementParser.Parse(lines, block);
            if (model == null) return;
            foreach (var state in model.States)
            {
                if (state.IsPseudo) continue;
                if (!side.Nodes.TryGetValue(state.Id, out var node))
                {
                    node = new El { Kind = StructuralElementKind.State, Key = state.Id, Id = state.Id, Label = state.DisplayName ?? state.Id, Line = state.FirstLine };
                    side.Nodes[state.Id] = node;
                }

                node.Parent = state.ParentId;
                if (state.Kind is StateNodeKind.Choice or StateNodeKind.Fork or StateNodeKind.Join or StateNodeKind.Composite)
                {
                    node.Shape = state.Kind.ToString().ToLowerInvariant();
                }
            }
        }

        #endregion

        #region Compare

        private static List<StructuralElementChange> Compare(Side b, Side a, string type, int beforeOffset, int afterOffset,
                                                             out int unchanged, out int renamedCount)
        {
            var changes = new List<StructuralElementChange>();
            unchanged = 0;
            int? BL(El? e) => e == null || e.Line <= 0 ? null : e.Line + beforeOffset;
            int? AL(El? e) => e == null || e.Line <= 0 ? null : e.Line + afterOffset;

            // Renames: removed R + added A with equal labels and overlapping neighbourhoods
            var renames = type == "sequence" ? new Dictionary<string, string>(StringComparer.Ordinal) : DetectRenames(b, a);
            renamedCount = renames.Count;
            var renamedTargets = new HashSet<string>(renames.Values, StringComparer.Ordinal);
            string MapId(string? id) => id != null && renames.TryGetValue(id, out var to) ? to : id ?? string.Empty;

            // Participant order among common participants
            var orderChanged = new HashSet<string>(StringComparer.Ordinal);
            if (type == "sequence")
            {
                var common = b.Nodes.Keys.Where(a.Nodes.ContainsKey).ToList();
                var beforeOrder = common.OrderBy(id => b.Nodes[id].Order).ToList();
                var afterOrder = common.OrderBy(id => a.Nodes[id].Order).ToList();
                for (var i = 0; i < beforeOrder.Count; i++)
                {
                    if (!string.Equals(beforeOrder[i], afterOrder[i], StringComparison.Ordinal)) orderChanged.Add(beforeOrder[i]);
                }
            }

            // Nodes
            foreach (var old in b.Nodes.Values)
            {
                var newId = MapId(old.Id);
                if (!a.Nodes.TryGetValue(newId, out var cur))
                {
                    changes.Add(new StructuralElementChange(old.Kind, old.Key, DiagramChangeKind.Removed, ElementChange.None,
                        old.Label, null, BL(old), null, old.Parent, null));
                    continue;
                }

                var details = ElementChange.None;
                if (MermaidDiagramDiffService.NormalizeLabel(old.Label) != MermaidDiagramDiffService.NormalizeLabel(cur.Label)) details |= ElementChange.Label;
                if (!string.Equals(old.Shape, cur.Shape, StringComparison.Ordinal)) details |= ElementChange.Shape;
                if (!string.Equals(MapId(old.Parent) is { Length: > 0 } p ? p : null, cur.Parent, StringComparison.Ordinal)) details |= ElementChange.Membership;
                if (!string.Equals(old.Members ?? string.Empty, cur.Members ?? string.Empty, StringComparison.Ordinal)) details |= ElementChange.Members;
                if (orderChanged.Contains(old.Id)) details |= ElementChange.Order;
                var renamedFrom = renames.ContainsKey(old.Id) ? old.Id : null;

                if (details == ElementChange.None && renamedFrom == null)
                {
                    unchanged++;
                    continue;
                }

                changes.Add(new StructuralElementChange(cur.Kind, cur.Key, DiagramChangeKind.Modified, details,
                    old.Label, cur.Label, BL(old), AL(cur), (details & ElementChange.Membership) != 0 ? cur.Parent : cur.Parent ?? old.Parent, renamedFrom));
            }

            foreach (var cur in a.Nodes.Values)
            {
                if (b.Nodes.ContainsKey(cur.Id) && !renamedTargets.Contains(cur.Id)) continue;
                if (renamedTargets.Contains(cur.Id)) continue;
                changes.Add(new StructuralElementChange(cur.Kind, cur.Key, DiagramChangeKind.Added, ElementChange.None,
                    null, cur.Label, null, AL(cur), cur.Parent, null));
            }

            // Edges / messages: before endpoints go through the rename map first
            var remapped = b.Edges.Select(e => new El
            {
                Kind = e.Kind, From = MapId(e.From), To = MapId(e.To), Label = e.Label, Style = e.Style, Line = e.Line
            }).ToList();
            AssignEdgeKeys(remapped);
            var afterEdges = new Dictionary<string, El>(StringComparer.Ordinal);
            foreach (var e in a.Edges) afterEdges[e.Key] = e;
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var old in remapped)
            {
                seenKeys.Add(old.Key);
                if (!afterEdges.TryGetValue(old.Key, out var cur))
                {
                    changes.Add(new StructuralElementChange(old.Kind, old.Key, DiagramChangeKind.Removed, ElementChange.None,
                        old.Label, null, BL(old), null, null, null));
                    continue;
                }

                var details = ElementChange.None;
                if (!string.Equals(old.Style, cur.Style, StringComparison.Ordinal)) details |= ElementChange.Style;
                if (old.Kind == StructuralElementKind.Edge
                    && MermaidDiagramDiffService.NormalizeLabel(old.Label) != MermaidDiagramDiffService.NormalizeLabel(cur.Label)) details |= ElementChange.Label;
                if (details == ElementChange.None)
                {
                    unchanged++;
                    continue;
                }

                changes.Add(new StructuralElementChange(cur.Kind, cur.Key, DiagramChangeKind.Modified, details,
                    old.Label, cur.Label, BL(old), AL(cur), null, null));
            }

            foreach (var cur in a.Edges)
            {
                if (seenKeys.Contains(cur.Key)) continue;
                changes.Add(new StructuralElementChange(cur.Kind, cur.Key, DiagramChangeKind.Added, ElementChange.None,
                    null, cur.Label, null, AL(cur), null, null));
            }

            // Subgraphs (flowchart subgraphs, class namespaces)
            foreach (var old in b.Subgraphs.Values)
            {
                if (!a.Subgraphs.TryGetValue(old.Id, out var cur))
                {
                    changes.Add(new StructuralElementChange(StructuralElementKind.Subgraph, old.Key, DiagramChangeKind.Removed, ElementChange.None,
                        old.Label, null, BL(old), null, old.Parent, null));
                    continue;
                }

                var details = ElementChange.None;
                if (MermaidDiagramDiffService.NormalizeLabel(old.Label) != MermaidDiagramDiffService.NormalizeLabel(cur.Label)) details |= ElementChange.Label;
                if (!string.Equals(old.Parent, cur.Parent, StringComparison.Ordinal)) details |= ElementChange.Membership;
                if (details == ElementChange.None)
                {
                    unchanged++;
                    continue;
                }

                changes.Add(new StructuralElementChange(StructuralElementKind.Subgraph, cur.Key, DiagramChangeKind.Modified, details,
                    old.Label, cur.Label, BL(old), AL(cur), cur.Parent, null));
            }

            foreach (var cur in a.Subgraphs.Values)
            {
                if (b.Subgraphs.ContainsKey(cur.Id)) continue;
                changes.Add(new StructuralElementChange(StructuralElementKind.Subgraph, cur.Key, DiagramChangeKind.Added, ElementChange.None,
                    null, cur.Label, null, AL(cur), cur.Parent, null));
            }

            // Children (class members, ER attributes); a renamed parent carries its children
            var oldChildren = new Dictionary<string, El>(StringComparer.Ordinal);
            foreach (var child in b.Children.Values)
            {
                var parent = MapId(child.Parent);
                var key = parent + "." + (child.Kind == StructuralElementKind.ClassMember ? child.Label : child.Id);
                oldChildren[key] = child;
            }

            foreach (var (key, old) in oldChildren)
            {
                if (!a.Children.TryGetValue(key, out var cur))
                {
                    changes.Add(new StructuralElementChange(old.Kind, key, DiagramChangeKind.Removed, ElementChange.None,
                        old.Label, null, BL(old), null, MapId(old.Parent), null));
                    continue;
                }

                var details = ElementChange.None;
                if (!string.Equals(old.Type, cur.Type, StringComparison.Ordinal)) details |= ElementChange.Type;
                if (!string.Equals(old.Style, cur.Style, StringComparison.Ordinal)) details |= ElementChange.Label;
                if (details == ElementChange.None)
                {
                    unchanged++;
                    continue;
                }

                changes.Add(new StructuralElementChange(cur.Kind, key, DiagramChangeKind.Modified, details,
                    old.Label, cur.Label, BL(old), AL(cur), cur.Parent, null));
            }

            foreach (var (key, cur) in a.Children)
            {
                if (oldChildren.ContainsKey(key)) continue;
                changes.Add(new StructuralElementChange(cur.Kind, key, DiagramChangeKind.Added, ElementChange.None,
                    null, cur.Label, null, AL(cur), cur.Parent, null));
            }

            return changes
                .OrderBy(c => (c.Change == DiagramChangeKind.Removed ? c.BeforeLine : c.AfterLine ?? c.BeforeLine) ?? int.MaxValue)
                .ThenBy(c => (int)c.Kind)
                .ThenBy(c => ChangeOrder(c.Change))
                .ThenBy(c => c.Key, StringComparer.Ordinal)
                .ToList();
        }

        private static int ChangeOrder(DiagramChangeKind kind) => kind switch
        {
            DiagramChangeKind.Removed => 0,
            DiagramChangeKind.Modified => 1,
            DiagramChangeKind.Added => 2,
            _ => 3
        };

        /// <summary>
        /// Pairs removed R with added A when their trimmed labels are equal (case-sensitive) and the Jaccard overlap of
        /// neighbour labels is ≥ 0.5 (both neighbourhoods non-empty). R in source order; best score wins, ties by A's line.
        /// </summary>
        internal static Dictionary<string, string> DetectRenames(Side b, Side a)
        {
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            var removed = b.Nodes.Values.Where(n => !a.Nodes.ContainsKey(n.Id)).OrderBy(n => n.Line).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
            var added = a.Nodes.Values.Where(n => !b.Nodes.ContainsKey(n.Id)).OrderBy(n => n.Line).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
            if (removed.Count == 0 || added.Count == 0) return renames;

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in removed)
            {
                var label = (r.Label ?? string.Empty).Trim();
                if (label.Length == 0 || string.Equals(label, r.Id, StringComparison.Ordinal)) continue;
                var rn = Neighbours(b, r.Id);
                if (rn.Count == 0) continue;

                El? best = null;
                var bestScore = -1.0;
                foreach (var cand in added)
                {
                    if (used.Contains(cand.Id) || !string.Equals((cand.Label ?? string.Empty).Trim(), label, StringComparison.Ordinal)) continue;
                    var an = Neighbours(a, cand.Id);
                    if (an.Count == 0) continue;
                    var score = DiagramPairing.Jaccard(rn, an);
                    if (score >= RenameNeighbourhoodThreshold && score > bestScore)
                    {
                        best = cand;
                        bestScore = score;
                    }
                }

                if (best == null) continue;
                renames[r.Id] = best.Id;
                used.Add(best.Id);
            }

            return renames;
        }

        private static HashSet<string> Neighbours(Side side, string id)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            string LabelOf(string other) =>
                side.Nodes.TryGetValue(other, out var n) ? MermaidDiagramDiffService.NormalizeLabel(n.Label ?? other) : other;
            foreach (var e in side.Edges)
            {
                if (string.Equals(e.From, id, StringComparison.Ordinal) && !string.Equals(e.To, id, StringComparison.Ordinal)) set.Add("→" + LabelOf(e.To!));
                else if (string.Equals(e.To, id, StringComparison.Ordinal) && !string.Equals(e.From, id, StringComparison.Ordinal)) set.Add("←" + LabelOf(e.From!));
            }

            return set;
        }

        #endregion
    }
}
