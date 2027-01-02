using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>Status of one edge/message in the overlay union diagram (occurrence per From/To pair in union order).</summary>
    public sealed record OverlayEdgeStatus(string From, string To, int Occ, string Status);

    /// <summary>A union diagram (after + removed elements) and the status maps the renderer applies ("added", "removed", …).</summary>
    public sealed record OverlaySource(string Code, IReadOnlyDictionary<string, string> NodeStatus, IReadOnlyList<OverlayEdgeStatus> EdgeStatus,
                                       IReadOnlyDictionary<string, string> SubgraphStatus);

    /// <summary>
    /// v2.1 overlay source (§2.6): the After diagram plus the removed elements, so one render shows everything.
    /// flowchart: removed nodes (original shape/label; removed subgraphs re-created around their removed nodes) and
    /// removed edges appended; state: removed states/transitions; class/ER: removed classes/entities with members/attributes
    /// and relationships; sequence: removed messages re-inserted at their before position as <c>A-->>B: ⌫ label</c>.
    /// A removed id that the After diagram uses for something else gets <see cref="RemovedSuffix"/>. Deterministic.
    /// Non-structural diagrams have no union (null; the renderer uses onion-skin).
    /// </summary>
    public static class DiffOverlaySourceBuilder
    {
        public const string RemovedSuffix = "__mdd_removed";
        public const string RemovedMessageMarker = "⌫ ";

        private const string Added = "added";
        private const string Removed = "removed";
        private const string Modified = "modified";
        private const string Unchanged = "unchanged";

        public static OverlaySource? Build(StructuralDiagramDiff d)
        {
            if (d == null) throw new ArgumentNullException(nameof(d));
            if (!d.IsStructural) return null;

            var beforeBlank = string.IsNullOrWhiteSpace(d.BeforeCode);
            var afterBlank = string.IsNullOrWhiteSpace(d.AfterCode);
            if (beforeBlank && afterBlank) return null;

            var type = d.DiagramType;
            var b = beforeBlank ? StructuralDiffEngine.Side.Empty : StructuralDiffEngine.Extract(d.BeforeCode!, type);
            var a = afterBlank ? StructuralDiffEngine.Side.Empty : StructuralDiffEngine.Extract(d.AfterCode!, type);

            // A diagram that was removed entirely: the before code is the union, everything removed
            if (afterBlank)
            {
                return new OverlaySource(Normalize(d.BeforeCode!),
                    Sorted(b.Nodes.Keys.Select(k => (k, Removed))),
                    EdgeStatuses(b.Edges.Select(e => (e.From!, e.To!, Removed))),
                    Sorted(b.Subgraphs.Keys.Select(k => (k, Removed))));
            }

            var renames = d.Changes.Where(c => c.RenamedFrom != null).ToDictionary(c => c.RenamedFrom!, c => c.Key, StringComparer.Ordinal);
            string MapId(string? id) => id != null && renames.TryGetValue(id, out var to) ? to : id ?? string.Empty;

            var nodeChange = ChangeMap(d, StructuralElementKind.Node, StructuralElementKind.State, StructuralElementKind.Participant);
            var edgeChange = ChangeMap(d, StructuralElementKind.Edge, StructuralElementKind.Message);
            var subgraphChange = ChangeMap(d, StructuralElementKind.Subgraph);

            var removedNodes = b.Nodes.Values.Where(n => !a.Nodes.ContainsKey(MapId(n.Id))).ToList();
            var remapped = b.Edges.Select(e => new StructuralDiffEngine.El
            {
                Kind = e.Kind, From = MapId(e.From), To = MapId(e.To), Label = e.Label, Style = e.Style, Line = e.Line
            }).ToList();
            StructuralDiffEngine.AssignEdgeKeys(remapped);
            var afterEdgeKeys = new HashSet<string>(a.Edges.Select(e => e.Key), StringComparer.Ordinal);
            var removedEdges = remapped.Where(e => !afterEdgeKeys.Contains(e.Key)).ToList();
            var removedSubgraphs = b.Subgraphs.Values.Where(s => !a.Subgraphs.ContainsKey(s.Id)).ToList();

            // Ids the after diagram already uses: removed ones that clash get the suffix
            var taken = new HashSet<string>(a.Nodes.Keys.Concat(a.Subgraphs.Keys), StringComparer.Ordinal);
            var removedIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var n in removedNodes) removedIds[n.Id] = taken.Contains(n.Id) ? n.Id + RemovedSuffix : n.Id;
            string UnionId(string id) => removedIds.TryGetValue(id, out var u) ? u : id;

            var nodeStatus = new List<(string, string)>();
            foreach (var n in a.Nodes.Values) nodeStatus.Add((n.Id, nodeChange.TryGetValue(n.Id, out var c) ? c : Unchanged));
            foreach (var n in removedNodes) nodeStatus.Add((UnionId(n.Id), Removed));
            var subgraphStatus = new List<(string, string)>();
            foreach (var s in a.Subgraphs.Values) subgraphStatus.Add((s.Id, subgraphChange.TryGetValue(s.Id, out var c) ? c : Unchanged));

            var lines = MarkdownFenceScanner.SplitLines(Normalize(d.AfterCode!)).ToList();
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            var beforeLines = beforeBlank ? Array.Empty<string>() : MarkdownFenceScanner.SplitLines(d.BeforeCode!);
            List<(string From, string To, string Status)> edgeOrder;

            switch (type)
            {
                case "sequence":
                    edgeOrder = BuildSequence(lines, a, remapped, afterEdgeKeys, edgeChange);
                    break;
                case "flowchart":
                {
                    var appended = new List<string>();
                    var removedSubgraphIds = new HashSet<string>(removedSubgraphs.Select(s => s.Id), StringComparer.Ordinal);
                    foreach (var sg in removedSubgraphs.OrderBy(s => s.Line).ThenBy(s => s.Id, StringComparer.Ordinal))
                    {
                        var members = removedNodes.Where(n => string.Equals(n.Parent, sg.Id, StringComparison.Ordinal)).ToList();
                        if (members.Count == 0) continue;
                        var sgId = taken.Contains(sg.Id) ? sg.Id + RemovedSuffix : sg.Id;
                        appended.Add("    subgraph " + sgId + "[\"" + Escape(sg.Label ?? sg.Id) + "\"]");
                        foreach (var n in members) appended.Add("        " + FlowNode(UnionId(n.Id), n));
                        appended.Add("    end");
                        subgraphStatus.Add((sgId, Removed));
                    }

                    foreach (var n in removedNodes.Where(n => n.Parent == null || !removedSubgraphIds.Contains(n.Parent)
                                                             || !removedSubgraphs.Any(s => s.Id == n.Parent)))
                    {
                        appended.Add("    " + FlowNode(UnionId(n.Id), n));
                    }

                    foreach (var e in removedEdges)
                    {
                        appended.Add("    " + UnionId(e.From!) + " " + FlowArrow(e.Style, e.Label) + " " + UnionId(e.To!));
                    }

                    Append(lines, appended);
                    edgeOrder = a.Edges.Select(e => (e.From!, e.To!, edgeChange.TryGetValue(e.Key, out var c) ? c : Unchanged))
                        .Concat(removedEdges.Select(e => (UnionId(e.From!), UnionId(e.To!), Removed))).ToList();
                    break;
                }
                default:
                {
                    var appended = new List<string>();
                    foreach (var n in removedNodes)
                    {
                        var id = UnionId(n.Id);
                        switch (type)
                        {
                            case "class":
                                appended.Add("    class " + id);
                                foreach (var m in b.Children.Values.Where(c => c.Parent == n.Id).OrderBy(c => c.Line))
                                {
                                    appended.Add("    " + id + " : " + m.Label);
                                }
                                break;
                            case "er":
                                var attrs = b.Children.Values.Where(c => c.Parent == n.Id).OrderBy(c => c.Line).ToList();
                                if (attrs.Count == 0)
                                {
                                    appended.Add("    " + id);
                                    break;
                                }

                                appended.Add("    " + id + " {");
                                foreach (var attr in attrs) appended.Add("        " + SourceLine(beforeLines, attr.Line));
                                appended.Add("    }");
                                break;
                            default: // state
                                var label = n.Label ?? n.Id;
                                appended.Add("    " + id + (string.Equals(label, n.Id, StringComparison.Ordinal) ? string.Empty : " : " + label.Replace("\n", " ")));
                                break;
                        }
                    }

                    var emittedLines = new HashSet<int>();
                    foreach (var e in removedEdges)
                    {
                        if (e.Line <= 0 || !emittedLines.Add(e.Line)) continue;
                        appended.Add("    " + RewriteIds(SourceLine(beforeLines, e.Line), removedIds));
                    }

                    Append(lines, appended);
                    edgeOrder = a.Edges.Select(e => (e.From!, e.To!, edgeChange.TryGetValue(e.Key, out var c) ? c : Unchanged))
                        .Concat(removedEdges.Select(e => (UnionId(e.From!), UnionId(e.To!), Removed))).ToList();
                    break;
                }
            }

            return new OverlaySource(string.Join("\n", lines) + "\n", Sorted(nodeStatus), EdgeStatuses(edgeOrder), Sorted(subgraphStatus));
        }

        private static List<(string From, string To, string Status)> BuildSequence(List<string> lines, StructuralDiffEngine.Side a,
            List<StructuralDiffEngine.El> before, HashSet<string> afterKeys, IReadOnlyDictionary<string, string> edgeChange)
        {
            var afterByKey = a.Edges.ToDictionary(e => e.Key, StringComparer.Ordinal);
            // Insertions keyed by the after line they follow (0 = before the first message)
            var inserts = new SortedDictionary<int, List<StructuralDiffEngine.El>>();
            var firstMessageLine = a.Edges.Count == 0 ? lines.Count + 1 : a.Edges.Min(e => e.Line);
            var anchor = 0;
            foreach (var e in before)
            {
                if (afterKeys.Contains(e.Key))
                {
                    anchor = afterByKey[e.Key].Line;
                    continue;
                }

                var at = anchor == 0 ? firstMessageLine - 1 : anchor;
                if (!inserts.TryGetValue(at, out var list)) inserts[at] = list = new List<StructuralDiffEngine.El>();
                list.Add(e);
            }

            var messagesByLine = a.Edges.GroupBy(e => e.Line).ToDictionary(g => g.Key, g => g.ToList());
            var result = new List<string>();
            var order = new List<(string, string, string)>();

            void EmitInserts(int afterLine)
            {
                if (!inserts.TryGetValue(afterLine, out var list)) return;
                foreach (var e in list)
                {
                    result.Add("    " + e.From + "-->>" + e.To + ": " + RemovedMessageMarker + (e.Label ?? string.Empty).Replace("\n", " "));
                    order.Add((e.From!, e.To!, Removed));
                }
            }

            EmitInserts(0);
            for (var i = 1; i <= lines.Count; i++)
            {
                result.Add(lines[i - 1]);
                if (messagesByLine.TryGetValue(i, out var msgs))
                {
                    foreach (var m in msgs) order.Add((m.From!, m.To!, edgeChange.TryGetValue(m.Key, out var c) ? c : Unchanged));
                }

                EmitInserts(i);
            }

            // Anything anchored past the end (defensive)
            foreach (var key in inserts.Keys.Where(k => k > lines.Count).ToList()) EmitInserts(key);
            lines.Clear();
            lines.AddRange(result);
            return order;
        }

        private static IReadOnlyDictionary<string, string> ChangeMap(StructuralDiagramDiff d, params StructuralElementKind[] kinds)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in d.Changes)
            {
                if (!kinds.Contains(c.Kind) || c.Change == DiagramChangeKind.Removed) continue;
                map[c.Key] = MermaidDiagramDiffService.StatusName(c.Change);
            }

            return map;
        }

        private static IReadOnlyList<OverlayEdgeStatus> EdgeStatuses(IEnumerable<(string From, string To, string Status)> ordered)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var result = new List<OverlayEdgeStatus>();
            foreach (var (from, to, status) in ordered)
            {
                var pair = from + "\u001f" + to;
                counts.TryGetValue(pair, out var occ);
                counts[pair] = occ + 1;
                result.Add(new OverlayEdgeStatus(from, to, occ, status));
            }

            return result;
        }

        private static IReadOnlyDictionary<string, string> Sorted(IEnumerable<(string Key, string Status)> items)
        {
            var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, status) in items) map[key] = status;
            return map;
        }

        private static void Append(List<string> lines, List<string> appended)
        {
            if (appended.Count == 0) return;
            lines.Add("    %% mdd-diff: removed elements");
            lines.AddRange(appended);
        }

        private static string Normalize(string code) => code.Replace("\r\n", "\n");

        private static string SourceLine(string[] lines, int line) =>
            line >= 1 && line <= lines.Length ? lines[line - 1].Trim() : string.Empty;

        private static string RewriteIds(string line, IReadOnlyDictionary<string, string> removedIds)
        {
            foreach (var (id, union) in removedIds)
            {
                if (id == union) continue;
                line = Regex.Replace(line, @"(?<![\w.\-])" + Regex.Escape(id) + @"(?![\w\-])", union.Replace("$", "$$"));
            }

            return line;
        }

        private static string Escape(string text) => text.Replace("\"", "#quot;").Replace("\n", "<br/>");

        private static string FlowNode(string id, StructuralDiffEngine.El n)
        {
            var label = string.IsNullOrEmpty(n.Label) ? n.Id : n.Label!;
            if (string.IsNullOrEmpty(n.Shape))
            {
                return string.Equals(label, n.Id, StringComparison.Ordinal) && id == n.Id ? id : id + "[\"" + Escape(label) + "\"]";
            }

            var shape = n.Shape!;
            var half = shape.Length / 2;
            var open = shape.Substring(0, half);
            var close = shape.Substring(half);
            if (open.Length == 0) { open = "["; close = "]"; }
            return id + open + "\"" + Escape(label) + "\"" + close;
        }

        /// <summary>Maps the v1.6 edge style back to a link: arrow/dotted/thick (± "&lt;"), or the raw link text.</summary>
        internal static string FlowArrow(string? style, string? label)
        {
            var arrow = style switch
            {
                null or "" or "arrow" => "-->",
                "dotted" => "-.->",
                "thick" => "==>",
                "<arrow" => "<-->",
                "<dotted" => "<-.->",
                "<thick" => "<==>",
                _ => style
            };
            return string.IsNullOrEmpty(label) ? arrow : arrow + "|\"" + Escape(label!).Replace("|", "#124;") + "\"|";
        }
    }
}
