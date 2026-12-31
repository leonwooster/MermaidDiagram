using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MermaidDiagramApp.Services
{
    /// <summary>One Mermaid diagram found in the workspace (a row of the Diagrams sidebar view).</summary>
    /// <param name="FullPath">Absolute path of the file.</param>
    /// <param name="RelativePath">Workspace-relative path with '/' separators.</param>
    /// <param name="Line">1-based line of the opening fence (Markdown) or 1 (.mmd / .mermaid).</param>
    /// <param name="Ordinal">1-based position of the diagram within its file.</param>
    /// <param name="Type">Short diagram type ("flowchart", "sequence", …, "diagram" when unknown).</param>
    /// <param name="Title">Display title (front matter title, title statement, nearest heading, or "{file} #{n}").</param>
    /// <param name="Heading">Nearest preceding Markdown heading when it differs from <paramref name="Title"/>; else null.</param>
    public sealed record DiagramIndexEntry(
        string FullPath,
        string RelativePath,
        int Line,
        int Ordinal,
        string Type,
        string Title,
        string? Heading)
    {
        /// <summary>"relative/path.md:14".</summary>
        public string Location => $"{RelativePath}:{Line}";
    }

    /// <summary>Everything an index run found, plus what it had to skip.</summary>
    public sealed record DiagramIndexOutcome(
        IReadOnlyList<DiagramIndexEntry> Entries,
        int FilesScanned,
        int FilesWithDiagrams,
        int SkippedLargeFiles);

    /// <summary>A diagram type and how many indexed diagrams have it.</summary>
    public sealed record DiagramTypeCount(string Type, int Count);

    /// <summary>
    /// Pure cross-file Diagram Index: finds the Mermaid diagrams in workspace documents
    /// (<c>```mermaid</c> / <c>~~~mermaid</c> fences in Markdown, whole .mmd / .mermaid files),
    /// detects each diagram's type and a display title, and filters / counts the result.
    /// </summary>
    public static class MermaidDiagramIndexService
    {
        public const string UnknownType = "diagram";

        private static readonly Regex AtxHeading = new(@"^ {0,3}#{1,6}(?:[ \t]+(?<text>.*?))?(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex TitleStatement = new(@"^title(?:[ \t]*:[ \t]*|[ \t]+)(?<text>.+)$", RegexOptions.Compiled);
        private static readonly Regex HeaderInlineTitle = new(@"^\S+(?:[ \t]+\S+)*?[ \t]+title[ \t]+(?<text>.+)$", RegexOptions.Compiled);
        private static readonly Regex FrontMatterTitle = new(@"^title[ \t]*:[ \t]*(?<text>.*)$", RegexOptions.Compiled);

        /// <summary>First keyword → type. Compared case-insensitively.</summary>
        private static readonly Dictionary<string, string> TypeKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            ["graph"] = "flowchart",
            ["flowchart"] = "flowchart",
            ["flowchart-elk"] = "flowchart",
            ["sequenceDiagram"] = "sequence",
            ["classDiagram"] = "class",
            ["classDiagram-v2"] = "class",
            ["stateDiagram"] = "state",
            ["stateDiagram-v2"] = "state",
            ["erDiagram"] = "er",
            ["gantt"] = "gantt",
            ["pie"] = "pie",
            ["mindmap"] = "mindmap",
            ["journey"] = "journey",
            ["gitGraph"] = "git",
            ["timeline"] = "timeline",
            ["quadrantChart"] = "quadrant",
            ["requirementDiagram"] = "requirement",
            ["sankey"] = "sankey",
            ["sankey-beta"] = "sankey",
            ["xychart"] = "xychart",
            ["xychart-beta"] = "xychart",
            ["block"] = "block",
            ["block-beta"] = "block",
            ["packet"] = "packet",
            ["packet-beta"] = "packet",
            ["architecture"] = "architecture",
            ["architecture-beta"] = "architecture",
            ["kanban"] = "kanban",
            ["radar"] = "radar",
            ["radar-beta"] = "radar"
        };

        /// <summary>
        /// Indexes every file. Text comes from <paramref name="readFile"/> when it returns non-null
        /// (open tabs' unsaved text), else from disk. Files over <paramref name="maxFileBytes"/> are
        /// skipped and counted; missing or unreadable files are ignored.
        /// </summary>
        public static DiagramIndexOutcome Index(
            IEnumerable<WorkspaceFile> files,
            Func<WorkspaceFile, string?>? readFile = null,
            long maxFileBytes = WorkspaceIndexService.DefaultMaxSearchFileBytes,
            CancellationToken cancellationToken = default)
        {
            if (files == null) throw new ArgumentNullException(nameof(files));

            var entries = new List<DiagramIndexEntry>();
            var scanned = 0;
            var withDiagrams = 0;
            var skippedLarge = 0;

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file == null) continue;

                string? text = readFile?.Invoke(file);
                if (text == null)
                {
                    try
                    {
                        var info = new FileInfo(file.FullPath);
                        if (!info.Exists) continue;
                        if (info.Length > maxFileBytes)
                        {
                            skippedLarge++;
                            continue;
                        }
                        text = File.ReadAllText(file.FullPath, Encoding.UTF8);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
                    {
                        continue;
                    }
                }
                else if (text.Length > maxFileBytes)
                {
                    skippedLarge++;
                    continue;
                }

                scanned++;
                var found = IndexText(file, text);
                if (found.Count > 0) withDiagrams++;
                entries.AddRange(found);
            }

            return new DiagramIndexOutcome(entries, scanned, withDiagrams, skippedLarge);
        }

        /// <summary>The diagrams of one document, in order. .mmd / .mermaid files are one diagram.</summary>
        public static IReadOnlyList<DiagramIndexEntry> IndexText(WorkspaceFile file, string? text)
        {
            if (file == null) throw new ArgumentNullException(nameof(file));
            var entries = new List<DiagramIndexEntry>();
            if (string.IsNullOrWhiteSpace(text)) return entries;

            var fileName = file.Name;
            if (BatchExportService.IsMermaidPath(file.FullPath))
            {
                var title = FindTitleInCode(text) ?? $"{fileName} #1";
                entries.Add(new DiagramIndexEntry(file.FullPath, file.RelativePath, 1, 1, DetectDiagramType(text), title, null));
                return entries;
            }

            var lines = MarkdownFenceScanner.SplitLines(text);
            var blocks = MarkdownFenceScanner.Scan(lines);
            var inFence = MarkdownFenceScanner.IsInsideFence(lines);
            var ordinal = 0;

            foreach (var block in blocks)
            {
                if (!block.IsMermaid) continue;
                var code = block.Content;
                if (string.IsNullOrWhiteSpace(code)) continue;

                ordinal++;
                var heading = FindPrecedingHeading(lines, inFence, block.OpenLine - 1);
                var title = FindTitleInCode(code) ?? heading ?? $"{fileName} #{ordinal}";
                entries.Add(new DiagramIndexEntry(
                    file.FullPath,
                    file.RelativePath,
                    block.OpenLine,
                    ordinal,
                    DetectDiagramType(code),
                    title,
                    heading != null && !string.Equals(heading, title, StringComparison.Ordinal) ? heading : null));
            }

            return entries;
        }

        /// <summary>
        /// The diagram type from the first significant line, after blank lines, <c>%%</c> comments
        /// and <c>%%{init}%%</c> directives and a <c>---</c> front matter block.
        /// </summary>
        public static string DetectDiagramType(string? code)
        {
            var header = FindHeaderLine(MarkdownFenceScanner.SplitLines(code), out _);
            if (header == null) return UnknownType;

            var keyword = header.Split(new[] { ' ', '\t', ';', ':', '{' }, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            if (TypeKeywords.TryGetValue(keyword, out var type)) return type;
            if (keyword.StartsWith("C4", StringComparison.OrdinalIgnoreCase) && keyword.Length > 2) return "c4";
            return UnknownType;
        }

        /// <summary>
        /// Case-insensitive substring filter over title, heading, type and relative path, plus an
        /// exact type filter (null or empty = all types).
        /// </summary>
        public static IReadOnlyList<DiagramIndexEntry> Filter(IEnumerable<DiagramIndexEntry> entries, string? query, string? type)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            var text = query?.Trim() ?? string.Empty;
            var typeFilter = type?.Trim();

            return entries.Where(entry =>
                    (string.IsNullOrEmpty(typeFilter) || string.Equals(entry.Type, typeFilter, StringComparison.OrdinalIgnoreCase))
                    && (text.Length == 0
                        || Contains(entry.Title, text)
                        || Contains(entry.Heading, text)
                        || Contains(entry.Type, text)
                        || Contains(entry.RelativePath, text)))
                .ToList();
        }

        /// <summary>Diagram counts per type, most common first (ties alphabetical).</summary>
        public static IReadOnlyList<DiagramTypeCount> CountByType(IEnumerable<DiagramIndexEntry> entries)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            return entries
                .GroupBy(e => e.Type, StringComparer.OrdinalIgnoreCase)
                .Select(g => new DiagramTypeCount(g.Key, g.Count()))
                .OrderByDescending(c => c.Count)
                .ThenBy(c => c.Type, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Front matter <c>title:</c>, else a <c>title</c> statement; null when neither exists.</summary>
        internal static string? FindTitleInCode(string code)
        {
            var lines = MarkdownFenceScanner.SplitLines(code);
            var header = FindHeaderLine(lines, out var headerIndex);

            // 1. Front matter at the top of the diagram
            var first = 0;
            while (first < lines.Length && string.IsNullOrWhiteSpace(lines[first])) first++;
            if (first < lines.Length && lines[first].Trim() == "---")
            {
                for (var i = first + 1; i < lines.Length && lines[i].Trim() != "---"; i++)
                {
                    var match = FrontMatterTitle.Match(lines[i].TrimEnd());
                    if (!match.Success) continue;
                    var value = Unquote(match.Groups["text"].Value);
                    if (value.Length > 0) return value;
                }
            }

            if (header == null) return null;

            // 2. A title statement: "pie title Pets" on the header line, or a "title ..." line
            var inline = HeaderInlineTitle.Match(header);
            if (inline.Success)
            {
                var value = Unquote(inline.Groups["text"].Value);
                if (value.Length > 0) return value;
            }
            for (var i = headerIndex + 1; i < lines.Length; i++)
            {
                var match = TitleStatement.Match(lines[i].Trim());
                if (!match.Success) continue;
                var value = Unquote(match.Groups["text"].Value);
                if (value.Length > 0) return value;
            }
            return null;
        }

        /// <summary>The first significant (trimmed) line and its index; null when there is none.</summary>
        private static string? FindHeaderLine(IReadOnlyList<string> lines, out int index)
        {
            index = -1;
            var i = 0;
            while (i < lines.Count && string.IsNullOrWhiteSpace(lines[i])) i++;

            if (i < lines.Count && lines[i].Trim() == "---")
            {
                var close = i + 1;
                while (close < lines.Count && lines[close].Trim() != "---") close++;
                if (close < lines.Count) i = close + 1;
            }

            for (; i < lines.Count; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal)) continue;
                index = i;
                return trimmed;
            }
            return null;
        }

        /// <summary>Text of the nearest ATX heading above <paramref name="beforeIndex"/> (0-based), outside code fences.</summary>
        private static string? FindPrecedingHeading(IReadOnlyList<string> lines, bool[] inFence, int beforeIndex)
        {
            for (var i = System.Math.Min(beforeIndex, lines.Count) - 1; i >= 0; i--)
            {
                if (inFence[i]) continue;
                var match = AtxHeading.Match(lines[i]);
                if (!match.Success) continue;
                var text = match.Groups["text"].Value.Trim();
                if (text.Length > 0) return text;
            }
            return null;
        }

        private static string Unquote(string value)
        {
            var text = value.Trim();
            if (text.Length >= 2 && (text[0] == '"' && text[^1] == '"' || text[0] == '\'' && text[^1] == '\''))
            {
                text = text.Substring(1, text.Length - 2).Trim();
            }
            return text;
        }

        private static bool Contains(string? value, string query) =>
            value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
