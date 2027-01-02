using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// <c>INDEX.md</c> for a workspace export (§3.4): summary, documents per folder, diagram catalogue
    /// (with links to exported images), backlinks, broken links, cycles and a Mermaid flowchart of
    /// document links capped at <see cref="DefaultMaxGraphNodes"/> nodes. Deterministic, LF newlines.
    /// </summary>
    public static class WorkspaceMarkdownIndexBuilder
    {
        public const int DefaultMaxGraphNodes = 150;

        /// <param name="imagePaths">Diagram key (<c>path#diagram-N</c>) → exported image (relative to the output folder).</param>
        public static string Build(WorkspaceLinkGraph graph, IReadOnlyDictionary<string, string>? imagePaths = null, string? title = null,
                                   int maxGraphNodes = DefaultMaxGraphNodes)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            imagePaths ??= new Dictionary<string, string>();
            var s = graph.Summary;
            var sb = new StringBuilder();
            sb.Append("# ").Append(Escape(string.IsNullOrWhiteSpace(title) ? "Workspace index" : title!)).Append("\n\n");
            sb.Append("| Documents | Diagrams | Links | External | Broken | Cycles | Orphans |\n|---:|---:|---:|---:|---:|---:|---:|\n");
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"| {s.Documents} | {s.Diagrams} | {s.Links} | {s.ExternalLinks} | {s.Broken} | {s.Cycles} | {s.OrphanDocuments} |\n\n"));
            if (graph.Truncated) sb.Append("> The workspace has more files than the scan limit; this index is incomplete.\n\n");

            var documents = graph.Nodes.Where(n => n.Kind == WorkspaceNodeKind.Document).ToList();
            var diagrams = graph.Nodes.Where(n => n.Kind == WorkspaceNodeKind.Diagram).ToList();

            // Documents per folder
            sb.Append("## Documents\n\n");
            if (documents.Count == 0) sb.Append("_No documents._\n\n");
            foreach (var folder in documents.GroupBy(d => FolderOf(d.RelativePath), StringComparer.OrdinalIgnoreCase)
                                            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append("### ").Append(folder.Key.Length == 0 ? "/" : Escape(folder.Key + "/")).Append("\n\n");
                sb.Append("| Document | Title | Diagrams | Types |\n|---|---|---:|---|\n");
                foreach (var doc in folder.OrderBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    var own = diagrams.Where(d => string.Equals(d.RelativePath, doc.RelativePath, StringComparison.OrdinalIgnoreCase)).ToList();
                    var types = string.Join(", ", own.Select(d => d.DiagramType ?? "diagram").Distinct(StringComparer.Ordinal));
                    sb.Append("| ").Append(Link(Path.GetFileName(doc.RelativePath), doc.RelativePath)).Append(" | ").Append(Cell(doc.Title))
                      .Append(" | ").Append(own.Count.ToString(CultureInfo.InvariantCulture)).Append(" | ").Append(Cell(types)).Append(" |\n");
                }

                sb.Append('\n');
            }

            // Diagram catalogue
            sb.Append("## Diagram catalogue\n\n");
            if (diagrams.Count == 0)
            {
                sb.Append("_No diagrams._\n\n");
            }
            else
            {
                sb.Append("| Diagram | Id | Title | Type | Image |\n|---|---|---|---|---|\n");
                foreach (var d in diagrams.OrderBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.DiagramIndex))
                {
                    imagePaths.TryGetValue(d.Key, out var image);
                    sb.Append("| ").Append(Link($"{d.RelativePath} #{d.DiagramIndex}", d.RelativePath + "#diagram-" + d.DiagramIndex))
                      .Append(" | ").Append(d.DiagramId == null ? string.Empty : "`" + d.DiagramId + "`")
                      .Append(" | ").Append(Cell(d.Title))
                      .Append(" | ").Append(Cell(d.DiagramType ?? "diagram"))
                      .Append(" | ").Append(image == null ? string.Empty : Link(Path.GetExtension(image).TrimStart('.').ToUpperInvariant(), image))
                      .Append(" |\n");
                }

                sb.Append('\n');
            }

            // Backlinks
            sb.Append("## Backlinks\n\n");
            if (graph.Backlinks.Count == 0) sb.Append("_No links between documents._\n\n");
            foreach (var entry in graph.Backlinks.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
            {
                var sources = entry.Value.Select(e => e.FromDocumentKey).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
                sb.Append("- ").Append(Link(entry.Key, entry.Key)).Append(" ← ").Append(string.Join(", ", sources.Select(x => Link(x, x)))).Append('\n');
            }

            if (graph.Backlinks.Count > 0) sb.Append('\n');

            // Broken links
            var broken = graph.Diagnostics.Where(d => d.RuleId != WorkspaceLinkRules.Cycle && d.RuleId != WorkspaceLinkRules.OrphanDocument).ToList();
            sb.Append("## Broken links\n\n");
            if (broken.Count == 0)
            {
                sb.Append("_No broken links._\n\n");
            }
            else
            {
                sb.Append("| Rule | Location | Target | Problem |\n|---|---|---|---|\n");
                foreach (var d in broken)
                {
                    sb.Append("| ").Append(d.RuleId).Append(" | ")
                      .Append(Cell(d.Detail.SourceRelativePath + ":" + d.Detail.Line.ToString(CultureInfo.InvariantCulture))).Append(" | ")
                      .Append(Code(d.Detail.Target)).Append(" | ").Append(Cell(d.Detail.Message)).Append(" |\n");
                }

                sb.Append('\n');
            }

            // Cycles
            var cycles = graph.Diagnostics.Where(d => d.RuleId == WorkspaceLinkRules.Cycle && d.CyclePath != null).ToList();
            sb.Append("## Cycles\n\n");
            if (cycles.Count == 0) sb.Append("_No cycles._\n\n");
            foreach (var c in cycles) sb.Append("- ").Append(Cell(string.Join(" → ", c.CyclePath!))).Append('\n');
            if (cycles.Count > 0) sb.Append('\n');

            // Link graph
            sb.Append("## Link graph\n\n");
            sb.Append(BuildLinkGraph(graph, maxGraphNodes));
            return sb.ToString();
        }

        /// <summary>A Mermaid flowchart of document links (documents with links first, capped).</summary>
        public static string BuildLinkGraph(WorkspaceLinkGraph graph, int maxNodes = DefaultMaxGraphNodes)
        {
            var documents = graph.Nodes.Where(n => n.Kind == WorkspaceNodeKind.Document).ToList();
            var pairs = graph.Edges
                .Where(e => !e.IsBroken && e.ToDocumentKey != null && !string.Equals(e.FromDocumentKey, e.ToDocumentKey, StringComparison.OrdinalIgnoreCase))
                .Select(e => (From: e.FromDocumentKey, To: e.ToDocumentKey!, Back: e.IsBackReference))
                .Distinct()
                .ToList();
            var linked = new HashSet<string>(pairs.SelectMany(p => new[] { p.From, p.To }), StringComparer.OrdinalIgnoreCase);
            var ordered = documents.OrderBy(d => linked.Contains(d.Key) ? 0 : 1).ThenBy(d => d.Key, StringComparer.OrdinalIgnoreCase).ToList();
            var cap = System.Math.Max(1, maxNodes);
            var shown = ordered.Take(cap).ToList();
            var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder("```mermaid\nflowchart LR\n");
            for (var i = 0; i < shown.Count; i++)
            {
                ids[shown[i].Key] = "d" + i.ToString(CultureInfo.InvariantCulture);
                sb.Append("  ").Append(ids[shown[i].Key]).Append("[\"").Append(MermaidLabel(shown[i].RelativePath)).Append("\"]\n");
            }

            foreach (var (from, to, back) in pairs.OrderBy(p => p.From, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.To, StringComparer.OrdinalIgnoreCase))
            {
                if (!ids.TryGetValue(from, out var a) || !ids.TryGetValue(to, out var b)) continue;
                sb.Append("  ").Append(a).Append(back ? " -.-> " : " --> ").Append(b).Append('\n');
            }

            sb.Append("```\n");
            if (ordered.Count > shown.Count)
            {
                sb.Append('\n').Append(string.Create(CultureInfo.InvariantCulture, $"…and {ordered.Count - shown.Count} more documents not shown.\n"));
            }

            return sb.ToString();
        }

        private static string FolderOf(string rel)
        {
            var slash = rel.LastIndexOf('/');
            return slash < 0 ? string.Empty : rel.Substring(0, slash);
        }

        private static string Link(string text, string target) =>
            "[" + Escape(text).Replace("[", "\\[").Replace("]", "\\]") + "](<" + target.Replace("<", "%3C").Replace(">", "%3E").Replace(" ", "%20") + ">)";

        private static string Code(string text)
        {
            var value = Cell(text);
            return value.Length == 0 ? string.Empty : "`" + value.Replace("`", "'") + "`";
        }

        private static string Cell(string? text) => WorkspaceExportReportWriter.Cell(text ?? string.Empty);

        private static string Escape(string text) => Cell(text);

        private static string MermaidLabel(string text) =>
            text.Replace("\"", "#quot;").Replace("\r", " ").Replace("\n", " ");
    }
}
