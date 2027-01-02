using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Builds the normalized lint graph of one diagram block from the existing pure parsers
    /// (spec §4.1). Null for unsupported types or a block the parser can't read.
    /// </summary>
    public static class LintContextBuilder
    {
        private static readonly Regex DirectionLine = new(@"^\s*direction\s+(?<d>TB|TD|BT|RL|LR)\b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        public static LintContext? Build(DiagramBlock block, string[] lines, LintEffectiveConfig cfg, LintLayoutHint? layout = null)
        {
            if (block == null || lines == null) return null;
            cfg ??= LintEffectiveConfig.Default;
            try
            {
                return block.Type switch
                {
                    "flowchart" => BuildFlowchart(block, lines, cfg, layout),
                    "sequence" => BuildSequence(block, lines, cfg, layout),
                    "class" => BuildClass(block, lines, cfg, layout),
                    "er" => BuildEr(block, lines, cfg, layout),
                    "state" => BuildState(block, lines, cfg, layout),
                    _ => null
                };
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        private static LintContext? BuildFlowchart(DiagramBlock block, string[] lines, LintEffectiveConfig cfg, LintLayoutHint? layout)
        {
            var model = FlowchartStatementParser.Parse(lines, block);
            if (model == null) return null;
            var index = FlowchartSubgraphIndex.Build(model, lines);
            var spans = index.Subgraphs.ToDictionary(s => s.Id, StringComparer.Ordinal);

            var firstLine = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var st in model.Statements)
            {
                foreach (var group in st.Groups)
                {
                    foreach (var n in group) firstLine.TryAdd(n.Id, st.Line);
                }
            }

            var nodes = new List<LintNode>();
            foreach (var id in model.NodeIds)
            {
                if (model.SubgraphIds.Contains(id)) continue;
                model.Declarations.TryGetValue(id, out var decl);
                var parent = index.SubgraphOf(id);
                var depth = parent != null && spans.TryGetValue(parent, out var ps) ? ps.Depth + 1 : 0;
                var label = decl?.Label;
                nodes.Add(new LintNode(id, string.IsNullOrEmpty(label) ? id : label!, "node", firstLine.TryGetValue(id, out var l) ? l : block.ContentStartLine)
                {
                    Shape = decl?.ShapeOpen,
                    ParentId = parent,
                    Depth = depth,
                    IsDecision = decl?.ShapeOpen is "{" or "{{",
                    HasExplicitLabel = !string.IsNullOrEmpty(label)
                });
            }

            var edges = model.Edges.Select(e => new LintEdge(e.From, e.To, e.Occurrence, e.Label, e.Line) { Style = e.Style?.ToString() }).ToList();
            var subgraphs = index.Subgraphs.Select(s => new LintSubgraph(
                    s.Id, s.Title, s.ParentId, s.Depth + 1,
                    nodes.Where(n => n.ParentId == s.Id).Select(n => n.Id).ToList(), s.StartLine, s.EndLine)
                {
                    HasNestedSubgraphs = index.Subgraphs.Any(c => c.ParentId == s.Id)
                })
                .ToList();

            var ctx = new LintContext(block, "flowchart", lines, nodes, edges, subgraphs, cfg, layout)
            {
                Flowchart = model,
                SubgraphIndex = index,
                MaxNesting = subgraphs.Count == 0 ? 0 : subgraphs.Max(s => s.Depth),
                HasParserWarnings = index.Subgraphs.Any(s => !s.IsClosed)
            };
            if (block.HeaderLine > 0 && FlowchartHeaderReader.TryReadDirection(lines[block.HeaderLine - 1], out var dir)) ctx.Direction = dir;
            return ctx;
        }

        private static LintContext? BuildSequence(DiagramBlock block, string[] lines, LintEffectiveConfig cfg, LintLayoutHint? layout)
        {
            var model = SequenceStatementParser.Parse(lines, block);
            if (model == null) return null;
            var declared = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var d in model.Declarations) declared.TryAdd(d.Id, d.Line);
            var firstMessage = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var m in model.Messages)
            {
                firstMessage.TryAdd(m.From, m.Line);
                firstMessage.TryAdd(m.To, m.Line);
            }

            var nodes = model.ParticipantIds.Select(id =>
            {
                var decl = model.Declarations.FirstOrDefault(d => d.Id == id);
                var line = declared.TryGetValue(id, out var dl) ? dl : firstMessage.TryGetValue(id, out var ml) ? ml : block.ContentStartLine;
                return new LintNode(id, string.IsNullOrWhiteSpace(decl?.Alias) ? id : decl!.Alias!.Trim(), "participant", line)
                {
                    HasExplicitLabel = !string.IsNullOrWhiteSpace(decl?.Alias)
                };
            }).ToList();

            var occ = new Dictionary<(string, string), int>();
            var edges = new List<LintEdge>();
            foreach (var m in model.Messages)
            {
                var key = (m.From, m.To);
                occ.TryGetValue(key, out var o);
                occ[key] = o + 1;
                edges.Add(new LintEdge(m.From, m.To, o, m.Label, m.Line));
            }

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in model.Messages) { used.Add(m.From); used.Add(m.To); }
            foreach (var n in model.Notes) foreach (var p in n.Participants) used.Add(p.Trim());

            var blocks = model.Blocks.Select((b, i) => new LintSubgraph($"{b.Keyword}@{b.StartLine}", b.Keyword, null, b.Depth + 1, Array.Empty<string>(), b.StartLine, b.EndLine == 0 ? block.ContentEndLine : b.EndLine)).ToList();
            return new LintContext(block, "sequence", lines, nodes, edges, blocks, cfg, layout)
            {
                Sequence = model,
                MaxNesting = blocks.Count == 0 ? 0 : blocks.Max(b => b.Depth),
                UsedParticipants = used,
                DeclaredParticipants = declared,
                HasParserWarnings = model.OpenDepth > 0
            };
        }

        private static LintContext? BuildClass(DiagramBlock block, string[] lines, LintEffectiveConfig cfg, LintLayoutHint? layout)
        {
            var model = ClassStatementParser.Parse(lines, block);
            if (model == null) return null;
            var nodes = model.Classes.Select(c =>
            {
                var ns = c.Declarations.Select(d => d.Namespace).FirstOrDefault(n => n != null);
                var label = c.Declarations.Select(d => d.Label).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                return new LintNode(c.Name, string.IsNullOrWhiteSpace(label) ? c.Name : label!, "class", c.FirstLine)
                {
                    ParentId = ns,
                    Depth = ns == null ? 0 : 1,
                    MemberCount = c.Members.Count,
                    HasExplicitLabel = !string.IsNullOrWhiteSpace(label)
                };
            }).ToList();
            var edges = model.Relationships.Select(r => new LintEdge(r.Left, r.Right, r.Occurrence, r.Label, r.Line) { Style = r.Arrow }).ToList();
            var subgraphs = model.Namespaces.Select(n => new LintSubgraph(n.Name, n.Name, null, 1,
                nodes.Where(x => x.ParentId == n.Name).Select(x => x.Id).ToList(), n.StartLine, n.EndLine == 0 ? block.ContentEndLine : n.EndLine)).ToList();
            var ctx = new LintContext(block, "class", lines, nodes, edges, subgraphs, cfg, layout)
            {
                Class = model,
                MaxNesting = subgraphs.Count == 0 ? 0 : 1,
                HasParserWarnings = model.HasOpenBlock
            };
            ctx.Direction = FindDirection(lines, block);
            return ctx;
        }

        private static LintContext? BuildEr(DiagramBlock block, string[] lines, LintEffectiveConfig cfg, LintLayoutHint? layout)
        {
            var model = ErStatementParser.Parse(lines, block);
            if (model == null) return null;
            var nodes = model.Entities.Select(e => new LintNode(e.Name, e.Name, "entity", e.FirstLine)
            {
                MemberCount = e.Attributes.Count(),
                HasPrimaryKey = e.Attributes.Any(a => a.Keys != null && Regex.IsMatch(a.Keys, @"\bPK\b"))
            }).ToList();
            var edges = model.Relationships.Select(r => new LintEdge(r.Left, r.Right, r.Occurrence, r.Label, r.Line)).ToList();
            var ctx = new LintContext(block, "er", lines, nodes, edges, Array.Empty<LintSubgraph>(), cfg, layout)
            {
                Er = model,
                HasParserWarnings = model.HasOpenBlock
            };
            ctx.Direction = FindDirection(lines, block);
            return ctx;
        }

        private static LintContext? BuildState(DiagramBlock block, string[] lines, LintEffectiveConfig cfg, LintLayoutHint? layout)
        {
            var model = StateStatementParser.Parse(lines, block);
            if (model == null) return null;
            var byId = model.States.ToDictionary(s => s.Id, StringComparer.Ordinal);
            int DepthOf(string? parent)
            {
                var d = 0;
                var guard = 0;
                while (parent != null && byId.TryGetValue(parent, out var p) && guard++ < 64)
                {
                    d++;
                    parent = p.ParentId;
                }

                return d;
            }

            var nodes = model.States.Where(s => s.Kind != StateNodeKind.Composite).Select(s =>
            {
                var label = s.IsPseudo ? s.Id : (s.DisplayName ?? s.Id);
                return new LintNode(s.Id, label, "state", s.FirstLine)
                {
                    ParentId = s.ParentId,
                    Depth = DepthOf(s.ParentId),
                    IsPseudo = s.IsPseudo,
                    IsDecision = s.Kind == StateNodeKind.Choice,
                    HasExplicitLabel = s.DisplayName != null && s.DisplayName != s.Id
                };
            }).ToList();

            var occ = new Dictionary<(string, string), int>();
            var edges = new List<LintEdge>();
            foreach (var t in model.Transitions)
            {
                occ.TryGetValue((t.From, t.To), out var o);
                occ[(t.From, t.To)] = o + 1;
                edges.Add(new LintEdge(t.From, t.To, o, t.Label, t.Line));
            }

            var composites = model.States.Where(s => s.Kind == StateNodeKind.Composite).ToList();
            var subgraphs = composites.Select(c => new LintSubgraph(c.Id, c.DisplayName ?? c.Id, c.ParentId, DepthOf(c.ParentId) + 1,
                    nodes.Where(n => n.ParentId == c.Id && !n.IsPseudo).Select(n => n.Id).ToList(),
                    c.BlockStartLine > 0 ? c.BlockStartLine : c.FirstLine, c.BlockEndLine > 0 ? c.BlockEndLine : c.FirstLine)
                {
                    HasNestedSubgraphs = composites.Any(x => x.ParentId == c.Id)
                })
                .ToList();
            return new LintContext(block, "state", lines, nodes, edges, subgraphs, cfg, layout)
            {
                State = model,
                Direction = model.Direction,
                MaxNesting = subgraphs.Count == 0 ? 0 : subgraphs.Max(s => s.Depth),
                HasParserWarnings = model.Warnings.Count > 0 || model.HasOpenBlock || model.ExceededNesting
            };
        }

        private static string? FindDirection(string[] lines, DiagramBlock block)
        {
            for (var l = block.ContentStartLine; l <= block.ContentEndLine && l <= lines.Length; l++)
            {
                var m = DirectionLine.Match(lines[l - 1]);
                if (m.Success) return m.Groups["d"].Value;
            }

            return null;
        }
    }
}
