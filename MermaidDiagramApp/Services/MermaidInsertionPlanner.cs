using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>How <see cref="MermaidInsertionPlanner"/> inserts code into the editor.</summary>
    public enum InsertionMode
    {
        /// <summary>The code goes in as-is (a blank <c>.mmd</c> file is replaced by the diagram).</summary>
        RawAtCursor,

        /// <summary>A new <c>```mermaid</c> fence after the caret line (or after the enclosing non-mermaid fence).</summary>
        NewFenceAtCursor,

        /// <summary>Snippet body lines inside the diagram that holds the caret.</summary>
        IntoExistingDiagram,

        /// <summary>The selected lines are replaced by a new <c>```mermaid</c> fence.</summary>
        ReplaceSelection
    }

    /// <summary>
    /// The outcome of <see cref="MermaidInsertionPlanner.PlanInsert"/>. On success <paramref name="Edit"/>
    /// is one <see cref="SourceEdit"/> (one undo step) and <paramref name="CaretLineAfter"/> is the
    /// last inserted line (1-based). <paramref name="Description"/> is the UI sentence explaining what
    /// will happen; on failure it repeats <paramref name="Error"/>.
    /// </summary>
    public sealed record MermaidInsertionPlan(bool Success, InsertionMode Mode, SourceEdit? Edit, int CaretLineAfter, string Description, string? Error);

    /// <summary>
    /// Decides where Studio templates/snippets and AI-generated diagrams go in the editor and
    /// builds the edit. Pure; never throws.
    /// </summary>
    public static class MermaidInsertionPlanner
    {
        /// <summary>Refusal when a full diagram is inserted with the caret inside a mermaid fence.</summary>
        public const string InsideDiagramMessage = "The cursor is inside a diagram. Move it outside, or use Open in New Tab";

        /// <summary>Refusal when a full diagram is inserted into a non-blank <c>.mmd</c> file.</summary>
        public const string MmdHasDiagramMessage = "This .mmd file already has a diagram; use Open in New Tab";

        /// <summary>Refusal when a full diagram would replace a selection that touches a fenced block.</summary>
        public const string SelectionInsideFenceMessage = "The selection is inside a code block. Clear the selection or move it outside";

        /// <summary>Refusal for empty code.</summary>
        public const string NothingToInsertMessage = "Nothing to insert";

        /// <summary>
        /// Plans inserting <paramref name="code"/> into <paramref name="documentText"/>.
        /// <paramref name="caretLine"/>/<paramref name="caretColumn"/> are 1-based (clamped to the
        /// document). <paramref name="isFullDiagram"/> is true for a template or AI diagram and false
        /// for snippet body lines, which need the caret inside a diagram of <paramref name="requiredKind"/>
        /// (any diagram when null). <paramref name="selectionLines"/> (1-based, inclusive) is null when
        /// nothing is selected; it only matters for full diagrams in Markdown.
        /// </summary>
        public static MermaidInsertionPlan PlanInsert(string? documentText, bool isMarkdown, int caretLine, int caretColumn,
            string code, bool isFullDiagram, StudioDiagramKind? requiredKind = null, (int StartLine, int EndLine)? selectionLines = null)
        {
            var mode = isFullDiagram ? (isMarkdown ? InsertionMode.NewFenceAtCursor : InsertionMode.RawAtCursor) : InsertionMode.IntoExistingDiagram;
            try
            {
                var lines = MarkdownFenceScanner.SplitLines(documentText);
                var codeLines = NormalizeCode(code, stripFence: isFullDiagram);
                if (codeLines.Count == 0) return Fail(mode, NothingToInsertMessage);

                var caret = System.Math.Clamp(caretLine, 1, lines.Length);
                return isFullDiagram
                    ? PlanFullDiagram(lines, isMarkdown, caret, codeLines, selectionLines)
                    : PlanSnippet(documentText, lines, isMarkdown, caret, codeLines, requiredKind);
            }
            catch (Exception ex)
            {
                return Fail(mode, ex.Message);
            }
        }

        /// <summary>The refusal for a snippet that needs a <paramref name="kind"/> diagram ("Needs a packet diagram").</summary>
        public static string NeedsKindMessage(StudioDiagramKind kind)
        {
            var name = ModernDiagramStudioService.GetLocatorType(kind);
            return $"Needs {(kind == StudioDiagramKind.Architecture ? "an" : "a")} {name} diagram";
        }

        #region Full diagrams

        private static MermaidInsertionPlan PlanFullDiagram(string[] lines, bool isMarkdown, int caret, List<string> codeLines,
            (int StartLine, int EndLine)? selection)
        {
            var blank = lines.All(string.IsNullOrWhiteSpace);

            if (!isMarkdown)
            {
                if (!blank) return Fail(InsertionMode.RawAtCursor, MmdHasDiagramMessage);
                var newLines = codeLines.Concat(new[] { string.Empty }).ToList();
                var edit = new SourceEdit(1, lines.Length, newLines, lines);
                return new MermaidInsertionPlan(true, InsertionMode.RawAtCursor, edit, codeLines.Count,
                    "Replaces the empty file with the diagram", null);
            }

            var fenced = Fence(codeLines);
            if (blank)
            {
                var edit = new SourceEdit(1, lines.Length, fenced.Concat(new[] { string.Empty }).ToList(), lines);
                return new MermaidInsertionPlan(true, InsertionMode.NewFenceAtCursor, edit, fenced.Count,
                    "Inserts at line 1 inside a new ```mermaid fence", null);
            }

            var blocks = MarkdownFenceScanner.Scan(lines);

            if (selection is { } sel)
            {
                var start = System.Math.Clamp(System.Math.Min(sel.StartLine, sel.EndLine), 1, lines.Length);
                var end = System.Math.Clamp(System.Math.Max(sel.StartLine, sel.EndLine), 1, lines.Length);
                if (blocks.Any(b => b.OpenLine <= end && b.EndLine >= start))
                {
                    return Fail(InsertionMode.ReplaceSelection, SelectionInsideFenceMessage);
                }
                var old = lines.Skip(start - 1).Take(end - start + 1).ToList();
                var edit = new SourceEdit(start, old.Count, fenced, old);
                var description = start == end
                    ? $"Replaces line {start} with a new ```mermaid fence"
                    : $"Replaces lines {start}-{end} with a new ```mermaid fence";
                return new MermaidInsertionPlan(true, InsertionMode.ReplaceSelection, edit, start + fenced.Count - 1, description, null);
            }

            var enclosing = blocks.FirstOrDefault(b => caret >= b.OpenLine && caret <= b.EndLine);
            if (enclosing != null && enclosing.IsMermaid) return Fail(InsertionMode.NewFenceAtCursor, InsideDiagramMessage);

            var anchor = enclosing?.EndLine ?? caret;
            return InsertAfter(lines, anchor, fenced);
        }

        /// <summary>Inserts <paramref name="fenced"/> after line <paramref name="anchor"/> with one blank line around it unless one exists.</summary>
        private static MermaidInsertionPlan InsertAfter(string[] lines, int anchor, List<string> fenced)
        {
            var anchorText = lines[anchor - 1];
            var newLines = new List<string> { anchorText };
            if (!string.IsNullOrWhiteSpace(anchorText)) newLines.Add(string.Empty);
            var fenceLine = anchor + newLines.Count;
            newLines.AddRange(fenced);
            var lastInserted = anchor + newLines.Count - 1;
            var hasNext = anchor < lines.Length;
            if (hasNext && !string.IsNullOrWhiteSpace(lines[anchor])) newLines.Add(string.Empty);

            var edit = new SourceEdit(anchor, 1, newLines, new[] { anchorText });
            return new MermaidInsertionPlan(true, InsertionMode.NewFenceAtCursor, edit, lastInserted,
                $"Inserts at line {fenceLine} inside a new ```mermaid fence", null);
        }

        /// <summary>The code wrapped in a backtick fence longer than any backtick run inside it.</summary>
        private static List<string> Fence(List<string> codeLines)
        {
            var longest = 0;
            foreach (var line in codeLines)
            {
                var run = 0;
                foreach (var c in line)
                {
                    run = c == '`' ? run + 1 : 0;
                    longest = System.Math.Max(longest, run);
                }
            }
            var fence = new string('`', System.Math.Max(3, longest + 1));
            var result = new List<string>(codeLines.Count + 2) { fence + "mermaid" };
            result.AddRange(codeLines);
            result.Add(fence);
            return result;
        }

        #endregion

        #region Snippets

        private static MermaidInsertionPlan PlanSnippet(string? documentText, string[] lines, bool isMarkdown, int caret,
            List<string> codeLines, StudioDiagramKind? requiredKind)
        {
            var needs = requiredKind.HasValue ? NeedsKindMessage(requiredKind.Value) : "Needs a diagram";
            var blocks = MermaidElementLocator.EnumerateBlocks(documentText, isMarkdown);
            var block = blocks.FirstOrDefault(b => isMarkdown
                ? caret >= b.FenceLine && caret <= (b.CloseFenceLine ?? b.ContentEndLine)
                : true);
            if (block == null || block.HeaderLine <= 0) return Fail(InsertionMode.IntoExistingDiagram, needs);

            if (requiredKind.HasValue
                && !string.Equals(block.Type, ModernDiagramStudioService.GetLocatorType(requiredKind.Value), StringComparison.OrdinalIgnoreCase))
            {
                return Fail(InsertionMode.IntoExistingDiagram, needs);
            }

            // Never before the header (front matter, directives) nor after the last content line (the closing fence)
            var anchor = System.Math.Clamp(caret, block.HeaderLine, System.Math.Max(block.HeaderLine, block.ContentEndLine));
            var kind = requiredKind ?? ModernDiagramStudioService.FromLocatorType(block.Type);

            string indent;
            IEnumerable<string> body;
            if (kind == StudioDiagramKind.Kanban)
            {
                // Kanban nesting is indentation-based: snippet lines are relative to the column indentation
                indent = KanbanColumnIndent(lines, block);
                body = codeLines;
            }
            else
            {
                indent = BodyIndent(lines, block, anchor, kind);
                var common = codeLines.Where(l => l.Trim().Length > 0).Select(LeadingWhitespaceLength).DefaultIfEmpty(0).Min();
                body = codeLines.Select(l => l.Length >= common ? l.Substring(common) : l.TrimStart());
            }

            var inserted = body.Select(l => l.Trim().Length == 0 ? string.Empty : indent + l).ToList();
            var anchorText = lines[anchor - 1];
            var newLines = new List<string> { anchorText };
            newLines.AddRange(inserted);
            var edit = new SourceEdit(anchor, 1, newLines, new[] { anchorText });
            var name = kind.HasValue ? ModernDiagramStudioService.GetLocatorType(kind.Value) : block.Type;
            return new MermaidInsertionPlan(true, InsertionMode.IntoExistingDiagram, edit, anchor + inserted.Count,
                $"Inserts into the {name} diagram at line {anchor + 1}", null);
        }

        /// <summary>
        /// Indentation for snippet lines: the anchor line's, or (header or blank anchor) the nearest
        /// non-blank body line's; a kind default when the diagram has no body yet.
        /// </summary>
        private static string BodyIndent(string[] lines, DiagramBlock block, int anchor, StudioDiagramKind? kind)
        {
            var last = System.Math.Min(block.ContentEndLine, lines.Length);
            if (anchor != block.HeaderLine && !string.IsNullOrWhiteSpace(lines[anchor - 1])) return Leading(lines[anchor - 1]);

            for (var line = anchor - 1; line > block.HeaderLine; line--)
            {
                if (!string.IsNullOrWhiteSpace(lines[line - 1])) return Leading(lines[line - 1]);
            }
            for (var line = anchor + 1; line <= last; line++)
            {
                if (!string.IsNullOrWhiteSpace(lines[line - 1])) return Leading(lines[line - 1]);
            }
            return kind is StudioDiagramKind.Packet or StudioDiagramKind.Sankey ? Leading(lines[block.HeaderLine - 1]) : Leading(lines[block.HeaderLine - 1]) + "    ";
        }

        /// <summary>The smallest indentation of the kanban body (the columns); header indentation + 2 when empty.</summary>
        private static string KanbanColumnIndent(string[] lines, DiagramBlock block)
        {
            var last = System.Math.Min(block.ContentEndLine, lines.Length);
            string? best = null;
            for (var line = block.HeaderLine + 1; line <= last; line++)
            {
                var text = lines[line - 1];
                if (string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith("%%", StringComparison.Ordinal)) continue;
                var leading = Leading(text);
                if (best == null || leading.Length < best.Length) best = leading;
            }
            return best ?? Leading(lines[block.HeaderLine - 1]) + "  ";
        }

        #endregion

        private static List<string> NormalizeCode(string? code, bool stripFence)
        {
            var text = (code ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            if (stripFence) text = SnippetLibraryService.StripFence(text);
            var lines = text.Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            return lines;
        }

        private static string Leading(string line) => line.Substring(0, LeadingWhitespaceLength(line));

        private static int LeadingWhitespaceLength(string line)
        {
            var i = 0;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            return i;
        }

        private static MermaidInsertionPlan Fail(InsertionMode mode, string error) =>
            new(false, mode, null, 0, error, error);
    }
}
