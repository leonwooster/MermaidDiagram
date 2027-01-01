using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>What a <see cref="SourcePatch"/> does to its 1-based document line.</summary>
    internal enum SourcePatchKind { ReplaceLine, InsertAfter, InsertBefore, DeleteLine, ReplaceSpan }

    /// <summary>
    /// One primitive change on 1-based document <paramref name="Line"/>. <paramref name="Text"/> is the new
    /// line (ReplaceLine / InsertAfter / InsertBefore) or the replacement of columns
    /// <c>[Column, Column + Length)</c> (ReplaceSpan; empty removes them); DeleteLine ignores it.
    /// </summary>
    internal sealed record SourcePatch(SourcePatchKind Kind, int Line, string? Text, int Column = 0, int Length = 0)
    {
        public static SourcePatch Replace(int line, string text) => new(SourcePatchKind.ReplaceLine, line, text);

        public static SourcePatch After(int line, string text) => new(SourcePatchKind.InsertAfter, line, text);

        public static SourcePatch Before(int line, string text) => new(SourcePatchKind.InsertBefore, line, text);

        public static SourcePatch Delete(int line) => new(SourcePatchKind.DeleteLine, line, null);

        public static SourcePatch Span(int line, int column, int length, string text) => new(SourcePatchKind.ReplaceSpan, line, text, column, length);
    }

    /// <summary>
    /// Composes several line patches into ONE <see cref="SourceEdit"/> (one editor undo step, spec §6.3).
    /// The edit spans the first to the last touched line; untouched lines inside the span are copied
    /// byte-for-byte and <see cref="SourceEdit.ExpectedOldLines"/> is the original span, so the host's
    /// expected-lines guard still applies. Pure, never throws.
    /// </summary>
    internal static class MermaidSourcePatcher
    {
        public const string ConflictMessage = "Conflicting edits";
        public const string OutsideBlockMessage = "The edit is outside the diagram";
        public const string InvalidPatchMessage = "Invalid edit";

        /// <summary>
        /// Composes <paramref name="patches"/> (any order) into one edit. An empty list is a no-op: true with a
        /// null <paramref name="edit"/>. Overlapping patches (two line replacements / deletions of the same
        /// line, a line replacement plus a span edit, or intersecting spans) fail with
        /// <see cref="ConflictMessage"/>; a line outside the block's content lines fails with
        /// <see cref="OutsideBlockMessage"/>. Several inserts at the same anchor keep their list order.
        /// </summary>
        public static bool TryCompose(IReadOnlyList<string> lines, DiagramBlock block, IReadOnlyList<SourcePatch> patches,
                                      out SourceEdit? edit, out string? error)
        {
            edit = null;
            error = null;
            if (lines == null || block == null)
            {
                error = InvalidPatchMessage;
                return false;
            }
            if (patches == null || patches.Count == 0) return true;

            var first = System.Math.Max(1, block.ContentStartLine);
            var last = System.Math.Min(block.ContentEndLine, lines.Count);
            var plans = new Dictionary<int, LinePlan>();

            foreach (var patch in patches)
            {
                if (patch == null)
                {
                    error = InvalidPatchMessage;
                    return false;
                }
                if (patch.Line < first || patch.Line > last)
                {
                    error = OutsideBlockMessage;
                    return false;
                }
                if (patch.Kind != SourcePatchKind.DeleteLine && (patch.Text == null || patch.Text.IndexOf('\n') >= 0 || patch.Text.IndexOf('\r') >= 0))
                {
                    error = InvalidPatchMessage;
                    return false;
                }
                if (!plans.TryGetValue(patch.Line, out var plan))
                {
                    plan = new LinePlan();
                    plans[patch.Line] = plan;
                }

                var lineText = lines[patch.Line - 1] ?? string.Empty;
                switch (patch.Kind)
                {
                    case SourcePatchKind.InsertBefore:
                        plan.Before.Add(patch.Text!);
                        break;
                    case SourcePatchKind.InsertAfter:
                        plan.After.Add(patch.Text!);
                        break;
                    case SourcePatchKind.ReplaceLine:
                    case SourcePatchKind.DeleteLine:
                        if (plan.Whole || plan.Spans.Count > 0)
                        {
                            error = ConflictMessage;
                            return false;
                        }
                        plan.Whole = true;
                        plan.Replacement = patch.Kind == SourcePatchKind.ReplaceLine ? patch.Text : null;
                        break;
                    case SourcePatchKind.ReplaceSpan:
                        if (patch.Column < 0 || patch.Length < 0 || patch.Column > lineText.Length || patch.Length > lineText.Length - patch.Column)
                        {
                            error = InvalidPatchMessage;
                            return false;
                        }
                        if (plan.Whole || plan.Spans.Any(s => Overlaps(s, patch)))
                        {
                            error = ConflictMessage;
                            return false;
                        }
                        plan.Spans.Add(patch);
                        break;
                    default:
                        error = InvalidPatchMessage;
                        return false;
                }
            }

            var start = plans.Keys.Min();
            var end = plans.Keys.Max();
            var oldLines = new List<string>(end - start + 1);
            var newLines = new List<string>(end - start + 1);
            for (var line = start; line <= end; line++)
            {
                var text = lines[line - 1] ?? string.Empty;
                oldLines.Add(text);
                if (!plans.TryGetValue(line, out var plan))
                {
                    newLines.Add(text);
                    continue;
                }
                newLines.AddRange(plan.Before);
                if (plan.Whole)
                {
                    if (plan.Replacement != null) newLines.Add(plan.Replacement);
                }
                else if (plan.Spans.Count > 0)
                {
                    newLines.Add(ApplySpans(text, plan.Spans));
                }
                else
                {
                    newLines.Add(text);
                }
                newLines.AddRange(plan.After);
            }

            edit = new SourceEdit(start, oldLines.Count, newLines, oldLines);
            return true;
        }

        /// <summary>
        /// The indentation for a line inserted next to <paramref name="anchorLine"/> (1-based). With
        /// <paramref name="body"/> false it is the anchor's own indentation (a sibling). With
        /// <paramref name="body"/> true it is the indentation of the block the anchor opens (header,
        /// <c>subgraph</c>, <c>state X {</c>): the next non-blank line's indentation unless that line closes
        /// the block (<c>end</c>, <c>}</c>, a fence), else the anchor's indentation plus one unit (a tab for
        /// tab indentation, otherwise 4 spaces). Mirrors <c>MermaidSourceEditService.BodyIndent</c> for the header.
        /// </summary>
        public static string IndentFor(IReadOnlyList<string> lines, int anchorLine, bool body)
        {
            if (lines == null || anchorLine < 1 || anchorLine > lines.Count) return string.Empty;
            var anchorIndent = MermaidSourceEditService.LeadingWhitespace(lines[anchorLine - 1] ?? string.Empty);
            if (!body) return anchorIndent;

            for (var line = anchorLine + 1; line <= lines.Count; line++)
            {
                var text = lines[line - 1] ?? string.Empty;
                if (string.IsNullOrWhiteSpace(text)) continue;
                var trimmed = text.Trim();
                if (IsCloser(trimmed)) break;
                return MermaidSourceEditService.LeadingWhitespace(text);
            }
            return anchorIndent + Unit(anchorIndent);
        }

        /// <summary>One indentation level: a tab when <paramref name="indent"/> is tab-only and non-empty, else 4 spaces.</summary>
        public static string Unit(string indent) => indent.Length > 0 && indent.All(c => c == '\t') ? "\t" : "    ";

        private static bool IsCloser(string trimmed)
        {
            var code = trimmed;
            var comment = code.IndexOf("%%", StringComparison.Ordinal);
            if (comment >= 0) code = code.Substring(0, comment).TrimEnd();
            return code == "end" || code == "end;" || code == "}" || code.StartsWith("```", StringComparison.Ordinal) || code.StartsWith("~~~", StringComparison.Ordinal);
        }

        private static bool Overlaps(SourcePatch a, SourcePatch b)
        {
            // Two zero-length inserts at one column conflict (their order would be ambiguous); an insert at a span edge does not.
            if (a.Length == 0 && b.Length == 0) return a.Column == b.Column;
            if (a.Length == 0) return a.Column > b.Column && a.Column < b.Column + b.Length;
            if (b.Length == 0) return b.Column > a.Column && b.Column < a.Column + a.Length;
            return a.Column < b.Column + b.Length && b.Column < a.Column + a.Length;
        }

        private static string ApplySpans(string text, List<SourcePatch> spans)
        {
            var result = text;
            foreach (var span in spans.OrderByDescending(s => s.Column).ThenByDescending(s => s.Length))
            {
                result = result.Substring(0, span.Column) + span.Text + result.Substring(span.Column + span.Length);
            }
            return result;
        }

        private sealed class LinePlan
        {
            public readonly List<string> Before = new();
            public readonly List<string> After = new();
            public readonly List<SourcePatch> Spans = new();
            public bool Whole;
            public string? Replacement;
        }
    }

    /// <summary>A prepared canvas document: the text, its lines, the selected diagram block (shared by the v2.0 canvas services).</summary>
    internal sealed record CanvasDocument(string Source, string[] Lines, DiagramBlock Block)
    {
        /// <summary>Summary of a successful operation that left the text unchanged (no edit).</summary>
        public const string NoChangeSummary = "No change";

        /// <summary>Whether the blocks were enumerated as Markdown fences.</summary>
        public bool IsMarkdown { get; init; }

        public int DiagramIndex { get; init; }

        /// <summary>The same diagram in <paramref name="updated"/> text (for verifying a composed edit); false when it is gone.</summary>
        public bool TryReload(string updated, out CanvasDocument document) =>
            TryPrepare(updated, DiagramIndex, IsMarkdown, out document, out _);

        /// <summary>Composes <paramref name="patches"/> and applies them; false on a conflict or a stale span.</summary>
        public bool TryCompose(IReadOnlyList<SourcePatch> patches, out SourceEdit? edit, out string updated, out string? error)
        {
            updated = Source;
            if (!MermaidSourcePatcher.TryCompose(Lines, Block, patches, out edit, out error)) return false;
            if (edit == null) return true;
            if (!MermaidSourceEditService.TryApply(Source, edit, out updated))
            {
                error = MermaidCanvasEditService.StaleDiagramMessage;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Finds diagram <paramref name="diagramIndex"/> (0-based; Markdown fences when <paramref name="isMarkdown"/>
        /// is true or, when null, when the text has a mermaid fence). Fails with the stale-diagram message.
        /// </summary>
        public static bool TryPrepare(string? source, int diagramIndex, bool? isMarkdown, out CanvasDocument document, out CanvasEditResult? failure)
        {
            document = null!;
            failure = null;
            var text = source ?? string.Empty;
            var lines = MarkdownFenceScanner.SplitLines(text);
            var markdown = isMarkdown ?? MarkdownFenceScanner.Scan(lines).Any(f => f.IsMermaid);
            var blocks = MermaidElementLocator.EnumerateBlocks(text, markdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count)
            {
                failure = CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                return false;
            }
            var block = blocks[diagramIndex];
            if (block.HeaderLine <= 0 || block.HeaderLine > lines.Length)
            {
                failure = CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                return false;
            }
            document = new CanvasDocument(text, lines, block) { IsMarkdown = markdown, DiagramIndex = diagramIndex };
            return true;
        }

        /// <summary>Composes <paramref name="patches"/> into one edit, applies it and wraps the result.</summary>
        public CanvasEditResult Finish(IReadOnlyList<SourcePatch> patches, string summary, int modifiedLine = 0)
        {
            if (!MermaidSourcePatcher.TryCompose(Lines, Block, patches, out var edit, out var error))
            {
                return CanvasEditResult.Fail(Source, error == MermaidSourcePatcher.ConflictMessage ? error : MermaidCanvasEditService.StaleDiagramMessage);
            }
            if (edit == null) return new CanvasEditResult(true, Source, 0, summary, null);
            if (edit.NewLines.SequenceEqual(edit.ExpectedOldLines, StringComparer.Ordinal)) return new CanvasEditResult(true, Source, 0, NoChangeSummary, null);
            if (!MermaidSourceEditService.TryApply(Source, edit, out var updated)) return CanvasEditResult.Fail(Source, MermaidCanvasEditService.StaleDiagramMessage);
            return new CanvasEditResult(true, updated, modifiedLine > 0 ? modifiedLine : edit.StartLine, summary, null) { Edit = edit };
        }

        /// <summary>Runs <paramref name="operation"/>, turning any exception into a failed result (never throws).</summary>
        public static CanvasEditResult Guard(string? source, Func<CanvasEditResult> operation)
        {
            try
            {
                return operation();
            }
            catch (Exception)
            {
                return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
            }
        }

        /// <summary>Body indentation of the block (first non-blank line after the header).</summary>
        public string BodyIndent => MermaidSourceEditService.BodyIndent(Lines, Block);

        /// <summary>Last content line of the block that exists in <see cref="Lines"/>.</summary>
        public int LastLine => System.Math.Min(Block.ContentEndLine, Lines.Length);

        /// <summary>The last non-blank body line (the header when the body is empty).</summary>
        public int LastBodyLine
        {
            get
            {
                for (var line = LastLine; line > Block.HeaderLine; line--)
                {
                    if (!string.IsNullOrWhiteSpace(Lines[line - 1])) return line;
                }
                return Block.HeaderLine;
            }
        }

        /// <summary>
        /// The last non-blank body line before a trailing run of styling lines (<c>classDef|class|style|linkStyle|click</c>);
        /// the header when there is nothing else.
        /// </summary>
        public int InsertionAnchor
        {
            get
            {
                for (var line = LastLine; line > Block.HeaderLine; line--)
                {
                    var trimmed = Lines[line - 1].Trim();
                    if (trimmed.Length == 0 || IsStyling(trimmed)) continue;
                    return line;
                }
                return Block.HeaderLine;
            }
        }

        private static bool IsStyling(string trimmed)
        {
            foreach (var keyword in new[] { "classDef", "class", "style", "linkStyle", "click" })
            {
                if (trimmed.StartsWith(keyword, StringComparison.Ordinal)
                    && (trimmed.Length == keyword.Length || char.IsWhiteSpace(trimmed[keyword.Length]))) return true;
            }
            return false;
        }
    }
}
