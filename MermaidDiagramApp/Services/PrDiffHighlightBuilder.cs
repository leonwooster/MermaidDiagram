using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>Which version of a diagram a highlighted source is for.</summary>
    public enum PrDiffSide { Before, After }

    /// <summary>
    /// Highlighted Mermaid sources for PR diff reports (v1.7). For flowcharts it appends
    /// <c>classDef mddAdded/mddRemoved/mddModified</c>, <c>class id,… mddX</c> lines for the side's
    /// changed nodes and <c>linkStyle</c> lines for the side's changed edges (by
    /// <see cref="FlowchartStatementParser"/> edge ordinal of that side's code). The before side
    /// shows removed and modified elements, the after side added and modified ones. Other diagram
    /// types (and code that can't be parsed) are returned unchanged. The colours are GitHub's
    /// diff palette in generated Mermaid text (not XAML). Pure.
    /// </summary>
    public static class PrDiffHighlightBuilder
    {
        public const string AddedClassDef = "classDef mddAdded fill:#dafbe1,stroke:#1a7f37,stroke-width:2px";
        public const string RemovedClassDef = "classDef mddRemoved fill:#ffebe9,stroke:#cf222e,stroke-width:2px,stroke-dasharray:4 3";
        public const string ModifiedClassDef = "classDef mddModified fill:#fff8c5,stroke:#9a6700,stroke-width:2px";
        public const string AddedLinkStyle = "stroke:#1a7f37,stroke-width:3px";
        public const string RemovedLinkStyle = "stroke:#cf222e,stroke-width:3px";
        public const string ModifiedLinkStyle = "stroke:#9a6700,stroke-width:3px";

        public static string Build(string code, DiagramDiffResult diff, PrDiffSide side)
        {
            if (string.IsNullOrEmpty(code) || diff == null || !diff.IsStructural) return code ?? string.Empty;

            try
            {
                var lines = MarkdownFenceScanner.SplitLines(code);
                var block = MermaidElementLocator.EnumerateBlocks(code, isMarkdown: false).FirstOrDefault();
                if (block == null || block.Type != "flowchart") return code;
                var model = FlowchartStatementParser.Parse(lines, block);
                if (model == null) return code;

                var sideKind = side == PrDiffSide.Before ? DiagramChangeKind.Removed : DiagramChangeKind.Added;
                var sideClass = side == PrDiffSide.Before ? "mddRemoved" : "mddAdded";
                var nodeIds = new HashSet<string>(model.NodeIds, StringComparer.Ordinal);
                foreach (var id in model.Declarations.Keys) nodeIds.Add(id);

                var primaryNodes = diff.Nodes.Where(n => n.Kind == sideKind && nodeIds.Contains(n.Id) && IsSafeId(n.Id)).Select(n => n.Id).Distinct().ToList();
                var modifiedNodes = diff.Nodes.Where(n => n.Kind == DiagramChangeKind.Modified && nodeIds.Contains(n.Id) && IsSafeId(n.Id)).Select(n => n.Id).Distinct().ToList();

                var primaryEdges = new SortedSet<int>();
                var modifiedEdges = new SortedSet<int>();
                foreach (var edge in diff.Edges)
                {
                    if (edge.Kind != sideKind && edge.Kind != DiagramChangeKind.Modified) continue;
                    var match = model.Edges.FirstOrDefault(e => e.From == edge.From && e.To == edge.To && e.Occurrence == edge.Occurrence);
                    if (match == null) continue;
                    (edge.Kind == DiagramChangeKind.Modified ? modifiedEdges : primaryEdges).Add(match.Ordinal);
                }

                if (primaryNodes.Count == 0 && modifiedNodes.Count == 0 && primaryEdges.Count == 0 && modifiedEdges.Count == 0) return code;

                var builder = new StringBuilder(code.TrimEnd('\r', '\n', ' ', '\t'));
                var newline = code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                var indent = "    ";
                if (primaryNodes.Count > 0)
                {
                    builder.Append(newline).Append(indent).Append(side == PrDiffSide.Before ? RemovedClassDef : AddedClassDef);
                }
                if (modifiedNodes.Count > 0) builder.Append(newline).Append(indent).Append(ModifiedClassDef);
                if (primaryNodes.Count > 0) builder.Append(newline).Append(indent).Append("class ").Append(string.Join(",", primaryNodes)).Append(' ').Append(sideClass);
                if (modifiedNodes.Count > 0) builder.Append(newline).Append(indent).Append("class ").Append(string.Join(",", modifiedNodes)).Append(" mddModified");
                if (primaryEdges.Count > 0)
                {
                    builder.Append(newline).Append(indent).Append("linkStyle ").Append(JoinOrdinals(primaryEdges)).Append(' ')
                        .Append(side == PrDiffSide.Before ? RemovedLinkStyle : AddedLinkStyle);
                }
                if (modifiedEdges.Count > 0) builder.Append(newline).Append(indent).Append("linkStyle ").Append(JoinOrdinals(modifiedEdges)).Append(' ').Append(ModifiedLinkStyle);
                builder.Append(newline);
                return builder.ToString();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                return code;
            }
        }

        private static string JoinOrdinals(IEnumerable<int> ordinals) =>
            string.Join(",", ordinals.Select(o => o.ToString(CultureInfo.InvariantCulture)));

        /// <summary>Ids that can be listed in a <c>class</c> statement without breaking it.</summary>
        internal static bool IsSafeId(string id) =>
            id.Length > 0 && id.Length <= 200 && id.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');
    }
}
