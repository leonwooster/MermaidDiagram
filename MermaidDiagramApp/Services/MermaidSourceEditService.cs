using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A line-based edit: replace <paramref name="RemoveLineCount"/> lines starting at 1-based
    /// <paramref name="StartLine"/> with <paramref name="NewLines"/>. <paramref name="ExpectedOldLines"/>
    /// are the lines being replaced as they were when the edit was computed; the host refuses the
    /// edit when the editor no longer has them (the user typed in the meantime). Every edit made by
    /// <see cref="MermaidSourceEditService"/> replaces at least one line, so the check always applies.
    /// </summary>
    public sealed record SourceEdit(int StartLine, int RemoveLineCount, IReadOnlyList<string> NewLines, IReadOnlyList<string> ExpectedOldLines)
    {
        /// <summary>
        /// The character range to select in <c>string.Join("\n", lines)</c> and the text to put
        /// there, so the host can apply the edit as one <c>SetSelection</c> + <c>SelectedText</c>
        /// (one undo step). Removing lines without replacement also removes their line break.
        /// </summary>
        public (int Start, int Length, string Text) GetReplacement(IReadOnlyList<string> lines)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            var first = System.Math.Clamp(StartLine - 1, 0, lines.Count);
            var count = System.Math.Clamp(RemoveLineCount, 0, lines.Count - first);

            var start = 0;
            for (var i = 0; i < first; i++) start += lines[i].Length + 1;
            var length = 0;
            for (var i = first; i < first + count; i++) length += lines[i].Length + (i < first + count - 1 ? 1 : 0);

            var text = string.Join("\n", NewLines);
            if (NewLines.Count == 0 && count > 0)
            {
                if (first + count < lines.Count) length += 1;           // the line break after the removed lines
                else if (first > 0) { start -= 1; length += 1; }       // last lines: the line break before them
            }
            else if (count == 0 && NewLines.Count > 0)
            {
                text += "\n";
            }
            return (start, length, text);
        }
    }

    /// <summary>
    /// Safe, deterministic source edits behind the Diagram Inspector popover: renaming a node /
    /// subgraph / participant / state / class label and setting or removing a flowchart / class
    /// <c>click</c> link. Every operation is a pure function of the text and an
    /// <see cref="ElementLocation"/> / <see cref="DiagramBlock"/> from <see cref="MermaidElementLocator"/>.
    /// </summary>
    public static class MermaidSourceEditService
    {
        public const int MaxLabelLength = 500;

        /// <summary>Characters that force a flowchart label into <c>"…"</c> quotes.</summary>
        private const string LabelSpecialCharacters = "[](){}<>\"|#;";

        private static readonly string[] AllowedSchemes = { "http", "https", "mailto" };

        private static readonly Regex Html5Entities = new(@"&(colon|tab|newline);?", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SchemePattern = new(@"^(?<scheme>[a-z][a-z0-9+.\-]*):", RegexOptions.Compiled);

        #region Rename

        /// <summary>
        /// Builds the edit that renames the element at <paramref name="location"/> to
        /// <paramref name="newLabel"/> (§3.3.5). False with an inline <paramref name="error"/> for
        /// an invalid label, a stale location or an unsupported element.
        /// </summary>
        public static bool TryRenameLabel(string? text, ElementLocation location, string? newLabel, out SourceEdit? edit, out string? error)
        {
            edit = null;
            if (location == null) throw new ArgumentNullException(nameof(location));

            error = ValidateLabel(newLabel);
            if (error != null) return false;
            var label = newLabel!;

            var lines = MarkdownFenceScanner.SplitLines(text);
            if (location.Line < 1 || location.Line > lines.Length)
            {
                error = "The source changed. Click the element again.";
                return false;
            }
            var line = lines[location.Line - 1];

            switch (location.DeclarationKind)
            {
                case MermaidElementLocator.DeclarationShape:
                case MermaidElementLocator.DeclarationSubgraphBracket:
                {
                    if (location.ShapeStart < 0 || location.ShapeEnd > line.Length || location.ShapeOpen == null || location.ShapeClose == null)
                    {
                        error = "The source changed. Click the element again.";
                        return false;
                    }
                    var shape = EscapeLabel(label, location.ShapeOpen, location.ShapeClose, location.IsQuoted);
                    edit = ReplaceLine(location.Line, line, line.Substring(0, location.ShapeStart) + shape + line.Substring(location.ShapeEnd));
                    return true;
                }

                case MermaidElementLocator.DeclarationSubgraphTitle:
                {
                    var title = NeedsQuoting(label) || location.IsQuoted ? "\"" + EncodeQuotes(label) + "\"" : label;
                    var start = location.IsQuoted ? location.LabelStart - 1 : location.LabelStart;
                    var end = location.LabelStart + location.LabelLength + (location.IsQuoted ? 1 : 0);
                    if (!InRange(line, start, end)) break;
                    edit = ReplaceLine(location.Line, line, line.Substring(0, start) + title + line.Substring(end));
                    return true;
                }

                case MermaidElementLocator.DeclarationParticipantAs:
                case MermaidElementLocator.DeclarationStateDescription:
                {
                    if (!InRange(line, location.LabelStart, location.LabelStart + location.LabelLength)) break;
                    edit = ReplaceSpan(location.Line, line, location.LabelStart, location.LabelLength, label);
                    return true;
                }

                case MermaidElementLocator.DeclarationStateAlias:
                case MermaidElementLocator.DeclarationClassLabel:
                {
                    if (!InRange(line, location.LabelStart, location.LabelStart + location.LabelLength)) break;
                    edit = ReplaceSpan(location.Line, line, location.LabelStart, location.LabelLength, EncodeQuotes(label));
                    return true;
                }

                case MermaidElementLocator.DeclarationEntityAlias:
                {
                    if (!InRange(line, location.LabelStart, location.LabelStart + location.LabelLength)) break;
                    var value = location.IsQuoted ? EncodeQuotes(label) : label.Contains(']') || label.Contains('"') ? null : label;
                    if (value == null)
                    {
                        error = "Entity aliases can't contain ] or \"";
                        return false;
                    }
                    edit = ReplaceSpan(location.Line, line, location.LabelStart, location.LabelLength, value);
                    return true;
                }

                case MermaidElementLocator.DeclarationParticipant:
                {
                    // "participant A" → "participant A as New"
                    var idEnd = location.IdStart + location.Id.Length;
                    if (location.IdStart < 0 || !InRange(line, location.IdStart, idEnd)) break;
                    var after = idEnd;
                    if (after + 1 < line.Length && line[after] == '@' && line[after + 1] == '{')
                    {
                        var close = line.IndexOf('}', after);
                        if (close > 0) after = close + 1;
                    }
                    edit = ReplaceLine(location.Line, line, line.Substring(0, after) + " as " + label + line.Substring(after).TrimEnd());
                    return true;
                }

                case MermaidElementLocator.DeclarationImplicit:
                case MermaidElementLocator.DeclarationBare:
                    return TryInsertDeclaration(lines, location, label, out edit, out error);
            }

            error ??= "The source changed. Click the element again.";
            return false;
        }

        /// <summary>Inserts a declaration with the label right after the diagram header line.</summary>
        private static bool TryInsertDeclaration(string[] lines, ElementLocation location, string label, out SourceEdit? edit, out string? error)
        {
            edit = null;
            error = null;
            string declaration;
            switch (location.Kind)
            {
                case "node":
                    declaration = location.Id + "[\"" + EncodeQuotes(label) + "\"]";
                    break;
                case "participant":
                case "actor":
                    declaration = location.Kind + " " + location.Id + " as " + label;
                    break;
                case "state":
                    declaration = location.Id + " : " + label;
                    break;
                case "class":
                    declaration = "class " + location.Id + "[\"" + EncodeQuotes(label) + "\"]";
                    break;
                default:
                    error = location.Kind == "entity"
                        ? "Renaming is supported for ER entities with an alias only"
                        : "This element can't be renamed";
                    return false;
            }

            var header = location.Block.HeaderLine;
            if (header < 1 || header > lines.Length)
            {
                error = "The source changed. Click the element again.";
                return false;
            }

            var headerText = lines[header - 1];
            edit = new SourceEdit(header, 1, new[] { headerText, BodyIndent(lines, location.Block) + declaration }, new[] { headerText });
            return true;
        }

        /// <summary>
        /// A flowchart shape around <paramref name="label"/>: plain (<c>[Label]</c>) when safe, otherwise
        /// quoted (<c>["Label"]</c>) with <c>"</c> written as <c>#quot;</c>. <paramref name="forceQuotes"/>
        /// keeps an originally quoted label quoted.
        /// </summary>
        public static string EscapeLabel(string label, string shapeOpen, string shapeClose, bool forceQuotes = false)
        {
            if (label == null) throw new ArgumentNullException(nameof(label));
            var inner = forceQuotes || NeedsQuoting(label) ? "\"" + EncodeQuotes(label) + "\"" : label;
            return shapeOpen + inner + shapeClose;
        }

        /// <summary><see cref="EscapeLabel(string, string, string, bool)"/> with the standard closer for <paramref name="shapeOpen"/>.</summary>
        public static string EscapeLabel(string label, string shapeOpen) => EscapeLabel(label, shapeOpen, DefaultCloser(shapeOpen));

        /// <summary>True when the label contains <c>[](){}&lt;&gt;"|#;</c> or starts / ends with whitespace.</summary>
        public static bool NeedsQuoting(string label) =>
            !string.IsNullOrEmpty(label)
            && (label.IndexOfAny(LabelSpecialCharacters.ToCharArray()) >= 0 || char.IsWhiteSpace(label[0]) || char.IsWhiteSpace(label[^1]));

        /// <summary>Null when <paramref name="label"/> can be written, otherwise the inline error.</summary>
        public static string? ValidateLabel(string? label)
        {
            if (string.IsNullOrWhiteSpace(label)) return "Enter a label";
            if (label.Contains('\n') || label.Contains('\r')) return "Use <br/> for line breaks";
            if (label.Length > MaxLabelLength) return $"Labels are limited to {MaxLabelLength} characters";
            return null;
        }

        private static string DefaultCloser(string open) => open switch
        {
            "(((" => ")))",
            "((" => "))",
            "([" => "])",
            "[[" => "]]",
            "[(" => ")]",
            "{{" => "}}",
            "[/" => "/]",
            "[\\" => "\\]",
            "(" => ")",
            "{" => "}",
            ">" => "]",
            _ => "]"
        };

        private static string EncodeQuotes(string label) => label.Replace("\"", "#quot;", StringComparison.Ordinal);

        #endregion

        #region Links

        /// <summary>
        /// Sets the <c>click</c> link of <paramref name="id"/> in <paramref name="block"/>:
        /// <c>click A href "URL" "Tooltip"</c>. An existing <c>click A …</c> line in the block is
        /// replaced; otherwise the line is inserted before the closing fence (Markdown) or after the
        /// last diagram line (<c>.mmd</c>), indented like the previous diagram line. An empty
        /// <paramref name="url"/> removes the link. Flowchart and class diagrams only.
        /// </summary>
        public static bool TrySetClickLink(string? text, DiagramBlock block, string id, string? url, string? tooltip, out SourceEdit? edit, out string? error)
        {
            edit = null;
            error = null;
            if (block == null) throw new ArgumentNullException(nameof(block));

            if (string.IsNullOrWhiteSpace(url)) return TryRemoveClickLink(text, block, id, out edit, out error);

            if (!SupportsLinks(block.Type))
            {
                error = "Links are supported on flowchart and class diagram nodes";
                return false;
            }
            if (string.IsNullOrWhiteSpace(id))
            {
                error = "The element has no id";
                return false;
            }

            var target = url.Trim();
            if (!IsAllowedLinkTarget(target))
            {
                error = "Use an http, https, mailto or relative link";
                return false;
            }
            if (tooltip != null && (tooltip.Contains('\n') || tooltip.Contains('\r')))
            {
                error = "Tooltips must be a single line";
                return false;
            }

            var clickLine = "click " + id + " href \"" + target.Replace("\"", "%22", StringComparison.Ordinal) + "\""
                + (string.IsNullOrWhiteSpace(tooltip) ? string.Empty : " \"" + EncodeQuotes(tooltip.Trim()) + "\"");

            var lines = MarkdownFenceScanner.SplitLines(text);
            var existing = FindClickLines(lines, block, id);
            if (existing.Count > 0)
            {
                var lineNumber = existing[0];
                var old = lines[lineNumber - 1];
                edit = ReplaceLine(lineNumber, old, LeadingWhitespace(old) + clickLine);
                return true;
            }

            var lastContent = LastNonBlankLine(lines, block);
            if (lastContent < 1)
            {
                error = "The source changed. Click the element again.";
                return false;
            }
            var indented = LeadingWhitespace(lines[lastContent - 1]) + clickLine;

            if (block.CloseFenceLine is { } fence && fence <= lines.Length)
            {
                var fenceText = lines[fence - 1];
                edit = new SourceEdit(fence, 1, new[] { indented, fenceText }, new[] { fenceText });
            }
            else
            {
                var lastText = lines[lastContent - 1];
                edit = new SourceEdit(lastContent, 1, new[] { lastText, indented }, new[] { lastText });
            }
            return true;
        }

        /// <summary>Deletes every <c>click &lt;id&gt;</c> line of <paramref name="id"/> in the block.</summary>
        public static bool TryRemoveClickLink(string? text, DiagramBlock block, string id, out SourceEdit? edit, out string? error)
        {
            edit = null;
            error = null;
            if (block == null) throw new ArgumentNullException(nameof(block));

            var lines = MarkdownFenceScanner.SplitLines(text);
            var clicks = string.IsNullOrWhiteSpace(id) ? new List<int>() : FindClickLines(lines, block, id);
            if (clicks.Count == 0)
            {
                error = "There is no link to remove";
                return false;
            }

            var first = clicks[0];
            var last = clicks[^1];
            var old = lines.Skip(first - 1).Take(last - first + 1).ToList();
            var kept = new List<string>();
            for (var line = first; line <= last; line++)
            {
                if (!clicks.Contains(line)) kept.Add(lines[line - 1]);
            }
            edit = new SourceEdit(first, old.Count, kept, old);
            return true;
        }

        /// <summary>
        /// Link targets allowed in <c>click</c> lines: <c>http</c>, <c>https</c>, <c>mailto</c> or a
        /// relative path with no scheme. Whitespace / control characters and HTML entities can't be
        /// used to disguise another scheme (<c>java&#9;script:</c>, <c>javascript&amp;colon;</c>);
        /// protocol-relative and UNC paths are rejected.
        /// </summary>
        public static bool IsAllowedLinkTarget(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;

            // HTML5 named entities WebUtility doesn't decode but browsers do in href attributes
            var decoded = DecodeLinkEntities(url);
            foreach (var candidate in new[] { url, decoded })
            {
                var value = CompactForSchemeCheck(candidate);
                if (value.Length == 0) return false;
                if (value.StartsWith("//", StringComparison.Ordinal) || value.StartsWith("\\", StringComparison.Ordinal) || value.StartsWith("/\\", StringComparison.Ordinal)) return false;

                var scheme = SchemePattern.Match(value);
                if (scheme.Success && !AllowedSchemes.Contains(scheme.Groups["scheme"].Value)) return false;
                if (!scheme.Success && value.Contains(':'))
                {
                    // "x/y:z" is a relative path; ":" before any "/" with odd characters is a disguised scheme
                    var colon = value.IndexOf(':');
                    var slash = value.IndexOfAny(new[] { '/', '?', '#' });
                    if (slash < 0 || colon < slash) return false;
                }
            }
            return true;
        }

        /// <summary>
        /// <see cref="WebUtility.HtmlDecode"/> plus the HTML5 named entities browsers decode in href
        /// attributes but WebUtility doesn't (<c>&amp;colon;</c> → ':', <c>&amp;tab;</c> / <c>&amp;newline;</c> → removed).
        /// Shared with <see cref="CrossFileLinkResolverService"/>.
        /// </summary>
        internal static string DecodeLinkEntities(string url) =>
            Html5Entities.Replace(WebUtility.HtmlDecode(url), m => m.Value.StartsWith("&colon", StringComparison.OrdinalIgnoreCase) ? ":" : string.Empty);

        /// <summary>
        /// Lower-cased <paramref name="candidate"/> without whitespace, control and zero-width characters,
        /// so <c>java\tscript:</c> can't hide its scheme. Shared with <see cref="CrossFileLinkResolverService"/>.
        /// </summary>
        internal static string CompactForSchemeCheck(string candidate)
        {
            var compact = new StringBuilder(candidate.Length);
            foreach (var c in candidate)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '​' or '‌' or '‍' or '﻿') continue;
                compact.Append(char.ToLowerInvariant(c));
            }
            return compact.ToString();
        }

        /// <summary>Flowchart and class diagrams support <c>click</c> links.</summary>
        public static bool SupportsLinks(string? diagramType) => diagramType is "flowchart" or "class";

        private static List<int> FindClickLines(string[] lines, DiagramBlock block, string id)
        {
            var pattern = new Regex(@"^\s*click\s+" + Regex.Escape(id) + @"(?:\s|$)");
            var result = new List<int>();
            for (var line = block.ContentStartLine; line <= block.ContentEndLine && line <= lines.Length; line++)
            {
                if (pattern.IsMatch(lines[line - 1])) result.Add(line);
            }
            return result;
        }

        private static int LastNonBlankLine(string[] lines, DiagramBlock block)
        {
            for (var line = System.Math.Min(block.ContentEndLine, lines.Length); line >= block.ContentStartLine; line--)
            {
                if (!string.IsNullOrWhiteSpace(lines[line - 1])) return line;
            }
            return 0;
        }

        #endregion

        #region Applying

        /// <summary>True when <paramref name="text"/> still has the edit's expected lines.</summary>
        public static bool MatchesExpected(string? text, SourceEdit edit) => MatchesExpected(MarkdownFenceScanner.SplitLines(text), edit);

        /// <summary>True when <paramref name="lines"/> (e.g. the editor's lines) still have the edit's expected lines.</summary>
        public static bool MatchesExpected(IReadOnlyList<string> lines, SourceEdit edit)
        {
            if (lines == null || edit == null) return false;
            if (edit.StartLine < 1 || edit.RemoveLineCount != edit.ExpectedOldLines.Count) return false;
            if (edit.StartLine - 1 + edit.RemoveLineCount > lines.Count) return false;
            for (var i = 0; i < edit.RemoveLineCount; i++)
            {
                if (!string.Equals(lines[edit.StartLine - 1 + i], edit.ExpectedOldLines[i], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        /// <summary>
        /// Applies <paramref name="edit"/>; false (and the text unchanged) when the expected lines
        /// don't match. Keeps CRLF line endings when the text uses them.
        /// </summary>
        public static bool TryApply(string? text, SourceEdit edit, out string result)
        {
            result = text ?? string.Empty;
            if (edit == null) return false;

            var lines = MarkdownFenceScanner.SplitLines(text).ToList();
            if (!MatchesExpected(lines, edit)) return false;

            lines.RemoveRange(edit.StartLine - 1, edit.RemoveLineCount);
            lines.InsertRange(edit.StartLine - 1, edit.NewLines);
            var newline = (text ?? string.Empty).Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            result = string.Join(newline, lines);
            return true;
        }

        /// <summary>Applies <paramref name="edit"/> or throws <see cref="InvalidOperationException"/> when the source changed.</summary>
        public static string Apply(string? text, SourceEdit edit) =>
            TryApply(text, edit, out var result)
                ? result
                : throw new InvalidOperationException("The source changed. Click the element again.");

        #endregion

        private static SourceEdit ReplaceLine(int lineNumber, string oldLine, string newLine) =>
            new(lineNumber, 1, new[] { newLine }, new[] { oldLine });

        private static SourceEdit ReplaceSpan(int lineNumber, string line, int start, int length, string replacement) =>
            ReplaceLine(lineNumber, line, line.Substring(0, start) + replacement + line.Substring(start + length));

        private static bool InRange(string line, int start, int end) => start >= 0 && end >= start && end <= line.Length;

        internal static string LeadingWhitespace(string line)
        {
            var i = 0;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            return line.Substring(0, i);
        }

        /// <summary>Indentation of the first non-blank line after the header, else the header's indentation + 4 spaces.</summary>
        internal static string BodyIndent(string[] lines, DiagramBlock block)
        {
            for (var line = block.HeaderLine + 1; line <= block.ContentEndLine && line <= lines.Length; line++)
            {
                if (!string.IsNullOrWhiteSpace(lines[line - 1])) return LeadingWhitespace(lines[line - 1]);
            }
            return LeadingWhitespace(lines[block.HeaderLine - 1]) + "    ";
        }
    }
}
