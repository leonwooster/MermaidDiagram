using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A diagram of a document as a link target. <see cref="DiagramIndex"/> is 1-based;
    /// <see cref="Line"/> is the <c>%% @id</c> line when present, else the fence (Markdown) or header line.
    /// </summary>
    public sealed record DiagramAnchor(string RelativePath, int DiagramIndex, string? Id, string? Title, string Type, int Line);

    /// <summary>A raw <c>%% @id</c> / front matter <c>id:</c> declaration, valid or not (for validation).</summary>
    public sealed record DiagramIdDeclaration(int DiagramIndex, string Id, int Line, bool IsValid, bool FromFrontMatter);

    /// <summary>
    /// v2.1 named diagram anchors (§3.1): <c>%% @id checkout-flow</c> inside a diagram, or front
    /// matter <c>id: checkout-flow</c>. Titles come from front matter <c>title</c>, else <c>accTitle</c>. Pure.
    /// </summary>
    public static class DiagramIdIndex
    {
        private static readonly Regex IdPattern = new(@"^[A-Za-z][A-Za-z0-9._-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex IdDirective = new(@"^\s*%%\s*@id\b[ \t]*(?<id>\S*)[ \t]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex FrontKey = new(@"^(?<key>id|title)\s*:\s*(?<value>.*?)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex AccTitle = new(@"^\s*accTitle\s*:\s*(?<value>.+?)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>True for <c>^[A-Za-z][A-Za-z0-9._-]{0,63}$</c>.</summary>
        public static bool IsValidId(string? id) => !string.IsNullOrEmpty(id) && IdPattern.IsMatch(id);

        /// <summary>One anchor per diagram (document order). Invalid ids are dropped (Id null); the first valid id of a diagram wins.</summary>
        public static IReadOnlyList<DiagramAnchor> Build(string relativePath, string? text, bool isMarkdown)
        {
            var path = (relativePath ?? string.Empty).Replace('\\', '/');
            var result = new List<DiagramAnchor>();
            if (string.IsNullOrEmpty(text)) return result;

            var lines = MarkdownFenceScanner.SplitLines(text);
            var declarations = ScanDeclarations(lines, text, isMarkdown, out var blocks, out var titles);
            foreach (var block in blocks)
            {
                var id = declarations.FirstOrDefault(d => d.DiagramIndex == block.Index + 1 && d.IsValid);
                var line = id?.Line ?? (block.FenceLine > 0 ? block.FenceLine : block.HeaderLine > 0 ? block.HeaderLine : block.ContentStartLine);
                titles.TryGetValue(block.Index, out var title);
                result.Add(new DiagramAnchor(path, block.Index + 1, id?.Id, title, block.Type, line));
            }

            return result;
        }

        /// <summary>Every id declaration (valid or not) in document order.</summary>
        public static IReadOnlyList<DiagramIdDeclaration> ScanDeclarations(string? text, bool isMarkdown)
        {
            if (string.IsNullOrEmpty(text)) return Array.Empty<DiagramIdDeclaration>();
            return ScanDeclarations(MarkdownFenceScanner.SplitLines(text), text, isMarkdown, out _, out _);
        }

        /// <summary>Valid ids declared by more than one diagram of the document (case-insensitive), with every declaration.</summary>
        public static IReadOnlyList<IReadOnlyList<DiagramIdDeclaration>> FindDuplicates(IReadOnlyList<DiagramIdDeclaration> declarations) =>
            declarations.Where(d => d.IsValid)
                .GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(d => d.DiagramIndex).Distinct().Count() > 1)
                .Select(g => (IReadOnlyList<DiagramIdDeclaration>)g.ToList())
                .ToList();

        /// <summary>The anchor whose id equals <paramref name="id"/> (case-insensitive), else null.</summary>
        public static DiagramAnchor? Find(IReadOnlyList<DiagramAnchor> anchors, string? id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var anchor in anchors)
            {
                if (anchor.Id != null && string.Equals(anchor.Id, id, StringComparison.OrdinalIgnoreCase)) return anchor;
            }

            return null;
        }

        private static List<DiagramIdDeclaration> ScanDeclarations(string[] lines, string text, bool isMarkdown,
            out IReadOnlyList<DiagramBlock> blocks, out Dictionary<int, string> titles)
        {
            var result = new List<DiagramIdDeclaration>();
            titles = new Dictionary<int, string>();
            blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            foreach (var block in blocks)
            {
                var last = System.Math.Min(block.ContentEndLine, lines.Length);
                var (frontStart, frontEnd) = FindFrontMatter(lines, block.ContentStartLine, last);
                string? frontTitle = null;
                string? accTitle = null;
                for (var lineNumber = block.ContentStartLine; lineNumber <= last; lineNumber++)
                {
                    var line = lines[lineNumber - 1];
                    if (frontStart > 0 && lineNumber > frontStart && lineNumber < frontEnd)
                    {
                        var key = FrontKey.Match(line.Trim());
                        if (!key.Success || line.Length > 0 && char.IsWhiteSpace(line[0])) continue;
                        var value = Unquote(key.Groups["value"].Value);
                        if (key.Groups["key"].Value == "id")
                        {
                            if (value.Length > 0) result.Add(new DiagramIdDeclaration(block.Index + 1, value, lineNumber, IsValidId(value), true));
                        }
                        else if (value.Length > 0)
                        {
                            frontTitle ??= value;
                        }

                        continue;
                    }

                    if (line.IndexOf('%') >= 0)
                    {
                        var directive = IdDirective.Match(line);
                        if (directive.Success)
                        {
                            var id = directive.Groups["id"].Value;
                            result.Add(new DiagramIdDeclaration(block.Index + 1, id, lineNumber, IsValidId(id), false));
                            continue;
                        }
                    }

                    if (accTitle == null && line.IndexOf("accTitle", StringComparison.Ordinal) >= 0)
                    {
                        var acc = AccTitle.Match(line);
                        if (acc.Success) accTitle = acc.Groups["value"].Value;
                    }
                }

                var title = frontTitle ?? accTitle;
                if (!string.IsNullOrWhiteSpace(title)) titles[block.Index] = title!;
            }

            return result;
        }

        /// <summary>A leading <c>---</c> … <c>---</c> block (first non-blank content line). (0, 0) when none.</summary>
        private static (int Start, int End) FindFrontMatter(string[] lines, int start, int end)
        {
            var i = start;
            while (i <= end && string.IsNullOrWhiteSpace(lines[i - 1])) i++;
            if (i > end || lines[i - 1].Trim() != "---") return (0, 0);
            for (var j = i + 1; j <= end; j++)
            {
                if (lines[j - 1].Trim() == "---") return (i, j);
            }

            return (0, 0);
        }

        private static string Unquote(string value)
        {
            var v = value.Trim();
            if (v.Length >= 2 && (v[0] == '"' && v[^1] == '"' || v[0] == '\'' && v[^1] == '\'')) v = v.Substring(1, v.Length - 2).Trim();
            return v;
        }
    }
}
