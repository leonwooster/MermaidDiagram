using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>One diagram of a document: code without fences, its 0-based index, type, anchors and first code line.</summary>
    public sealed record DiagramSource(int Index, string Code, string Type, string? Id, string? Title, string? Heading, int ContentStartLine)
    {
        /// <summary>Display title: front matter title / accTitle, else the nearest Markdown heading, else "Diagram N".</summary>
        public string DisplayTitle => Title ?? Heading ?? $"Diagram {Index + 1}";
    }

    /// <summary>A matched (or unmatched) before/after diagram.</summary>
    public sealed record DiagramSourcePair(DiagramSource? Before, DiagramSource? After, DiagramPairingMethod Method);

    /// <summary>
    /// v2.1 diagram pairing (fixes v1.6 index-only pairing): 1) <c>%% @id</c> / front matter <c>id</c>,
    /// 2) front matter <c>title</c> / <c>accTitle</c>, 3) same type and node-id Jaccard ≥ 0.6 (greedy, stable),
    /// 4) remaining diagrams in order. Only unique keys pair in steps 1–2. Pure and deterministic.
    /// </summary>
    public static class DiagramPairing
    {
        public const double ContentThreshold = 0.6;

        private static readonly Regex IdDirective = new(@"^\s*%%\s*@id\s+(?<id>\S+)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex AccTitle = new(@"^\s*accTitle\s*:\s*(?<t>.+?)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex FrontKey = new(@"^(?<k>id|title)\s*:\s*(?<v>.*?)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex AtxHeading = new(@"^ {0,3}#{1,6}[ \t]+(?<text>.*?)(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled);

        /// <summary>The diagrams of a document (a <c>.mmd</c> file is one diagram).</summary>
        public static IReadOnlyList<DiagramSource> Extract(string? document, bool isMarkdown)
        {
            var result = new List<DiagramSource>();
            if (string.IsNullOrEmpty(document)) return result;
            var lines = MarkdownFenceScanner.SplitLines(document);
            var blocks = MermaidElementLocator.EnumerateBlocks(document, isMarkdown);
            if (blocks.Count == 0) return result;

            var inFence = new bool[lines.Length + 2];
            if (isMarkdown)
            {
                foreach (var fence in MarkdownFenceScanner.Scan(lines))
                {
                    var last = fence.CloseLine ?? lines.Length;
                    for (var line = fence.OpenLine; line <= last && line <= lines.Length; line++) inFence[line] = true;
                }
            }

            foreach (var block in blocks)
            {
                var code = new StringBuilder();
                var codeLines = new List<string>();
                for (var line = block.ContentStartLine; line <= block.ContentEndLine && line <= lines.Length; line++)
                {
                    if (line > block.ContentStartLine) code.Append('\n');
                    code.Append(lines[line - 1]);
                    codeLines.Add(lines[line - 1]);
                }

                string? heading = null;
                if (isMarkdown)
                {
                    for (var line = block.FenceLine - 1; line >= 1; line--)
                    {
                        if (inFence[line]) continue;
                        var m = AtxHeading.Match(lines[line - 1]);
                        if (!m.Success) continue;
                        var text = m.Groups["text"].Value.Trim();
                        if (text.Length > 0) { heading = text; break; }
                    }
                }

                ReadAnchors(codeLines, out var id, out var title);
                result.Add(new DiagramSource(block.Index, code.ToString(), block.Type, id, title, heading, block.ContentStartLine));
            }

            return result;
        }

        /// <summary><c>%% @id</c> or front matter <c>id:</c>; front matter <c>title:</c> or <c>accTitle:</c>.</summary>
        internal static void ReadAnchors(IReadOnlyList<string> codeLines, out string? id, out string? title)
        {
            id = null;
            title = null;
            var start = 0;
            if (codeLines.Count > 0 && codeLines[0].Trim() == "---")
            {
                for (var i = 1; i < codeLines.Count; i++)
                {
                    if (codeLines[i].Trim() == "---") { start = i + 1; break; }
                    var m = FrontKey.Match(codeLines[i]);
                    if (!m.Success) continue;
                    var value = Unquote(m.Groups["v"].Value);
                    if (value.Length == 0) continue;
                    if (m.Groups["k"].Value == "id") id ??= value;
                    else title ??= value;
                }
            }

            for (var i = start; i < codeLines.Count; i++)
            {
                var line = codeLines[i];
                var idMatch = IdDirective.Match(line);
                if (idMatch.Success) { id ??= idMatch.Groups["id"].Value; continue; }
                if (title == null)
                {
                    var acc = AccTitle.Match(line);
                    if (acc.Success) title = acc.Groups["t"].Value;
                }
            }
        }

        private static string Unquote(string value)
        {
            var v = value.Trim();
            if (v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\''))) v = v.Substring(1, v.Length - 2);
            return v.Trim();
        }

        /// <summary>Pairs two diagram lists. The result follows the after order; removed diagrams sit where they were.</summary>
        public static IReadOnlyList<DiagramSourcePair> Pair(IReadOnlyList<DiagramSource> before, IReadOnlyList<DiagramSource> after)
        {
            before ??= Array.Empty<DiagramSource>();
            after ??= Array.Empty<DiagramSource>();
            var beforeToAfter = new Dictionary<int, (int After, DiagramPairingMethod Method)>();
            var afterTaken = new HashSet<int>();

            void MatchByKey(Func<DiagramSource, string?> key, StringComparer comparer, DiagramPairingMethod method)
            {
                var b = before.Where(d => !beforeToAfter.ContainsKey(d.Index) && key(d) != null).GroupBy(d => key(d)!, comparer)
                    .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), comparer);
                var a = after.Where(d => !afterTaken.Contains(d.Index) && key(d) != null).GroupBy(d => key(d)!, comparer)
                    .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), comparer);
                foreach (var bd in before)
                {
                    var k = key(bd);
                    if (k == null || !b.ContainsKey(k) || !a.TryGetValue(k, out var ad)) continue;
                    beforeToAfter[bd.Index] = (ad.Index, method);
                    afterTaken.Add(ad.Index);
                }
            }

            MatchByKey(d => d.Id, StringComparer.OrdinalIgnoreCase, DiagramPairingMethod.Id);
            MatchByKey(d => d.Title, StringComparer.Ordinal, DiagramPairingMethod.Title);

            // Content: same type and Jaccard ≥ threshold, best score first (ties: before index, after index)
            var candidates = new List<(double Score, int B, int A)>();
            var keysCache = new Dictionary<(bool, int), HashSet<string>>();
            HashSet<string> Keys(bool isBefore, DiagramSource d)
            {
                if (!keysCache.TryGetValue((isBefore, d.Index), out var set)) keysCache[(isBefore, d.Index)] = set = ContentKeys(d.Code);
                return set;
            }

            foreach (var bd in before.Where(d => !beforeToAfter.ContainsKey(d.Index)))
            {
                foreach (var ad in after.Where(d => !afterTaken.Contains(d.Index)))
                {
                    if (!string.Equals(bd.Type, ad.Type, StringComparison.Ordinal)) continue;
                    var score = Jaccard(Keys(true, bd), Keys(false, ad));
                    if (score >= ContentThreshold) candidates.Add((score, bd.Index, ad.Index));
                }
            }

            foreach (var c in candidates.OrderByDescending(c => c.Score).ThenBy(c => c.B).ThenBy(c => c.A))
            {
                if (beforeToAfter.ContainsKey(c.B) || afterTaken.Contains(c.A)) continue;
                beforeToAfter[c.B] = (c.A, DiagramPairingMethod.Content);
                afterTaken.Add(c.A);
            }

            // Index fallback: the remaining diagrams in order
            var restBefore = before.Where(d => !beforeToAfter.ContainsKey(d.Index)).ToList();
            var restAfter = after.Where(d => !afterTaken.Contains(d.Index)).ToList();
            for (var i = 0; i < System.Math.Min(restBefore.Count, restAfter.Count); i++)
            {
                beforeToAfter[restBefore[i].Index] = (restAfter[i].Index, DiagramPairingMethod.Index);
                afterTaken.Add(restAfter[i].Index);
            }

            // Order: after diagrams in order; a removed diagram goes right after the pair of its predecessor
            var afterToBefore = beforeToAfter.ToDictionary(p => p.Value.After, p => (Before: p.Key, p.Value.Method));
            var byBefore = before.ToDictionary(d => d.Index);
            var result = new List<DiagramSourcePair>();
            var removed = before.Where(d => !beforeToAfter.ContainsKey(d.Index)).ToList();
            var emitted = new HashSet<int>();

            void EmitRemovedBefore(int beforeIndexLimit)
            {
                foreach (var r in removed)
                {
                    if (r.Index < beforeIndexLimit && emitted.Add(r.Index)) result.Add(new DiagramSourcePair(r, null, DiagramPairingMethod.Unpaired));
                }
            }

            foreach (var ad in after)
            {
                if (afterToBefore.TryGetValue(ad.Index, out var match))
                {
                    EmitRemovedBefore(match.Before);
                    result.Add(new DiagramSourcePair(byBefore[match.Before], ad, match.Method));
                }
                else
                {
                    result.Add(new DiagramSourcePair(null, ad, DiagramPairingMethod.Unpaired));
                }
            }

            EmitRemovedBefore(int.MaxValue);
            return result;
        }

        /// <summary>Node ids for structural types, otherwise trimmed non-empty lines.</summary>
        internal static HashSet<string> ContentKeys(string code)
        {
            var graph = MermaidDiagramDiffService.ParseGraph(code);
            if (graph.IsStructural && graph.Nodes.Count > 0) return new HashSet<string>(graph.Nodes.Keys, StringComparer.Ordinal);
            return new HashSet<string>(MarkdownFenceScanner.SplitLines(code).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("%%", StringComparison.Ordinal)), StringComparer.Ordinal);
        }

        internal static double Jaccard(ISet<string> a, ISet<string> b)
        {
            if (a.Count == 0 && b.Count == 0) return 0;
            var intersection = a.Count(b.Contains);
            var union = a.Count + b.Count - intersection;
            return union == 0 ? 0 : (double)intersection / union;
        }
    }
}
