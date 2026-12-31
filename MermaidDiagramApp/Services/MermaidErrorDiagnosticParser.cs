using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>A Mermaid diagram in a document: a fenced ```mermaid / ~~~mermaid block, or a whole .mmd file.</summary>
/// <param name="Index">0-based position among the document's diagrams (same order as the preview renders them).</param>
/// <param name="FenceLine">1-based line of the opening fence; 0 for a standalone diagram file.</param>
/// <param name="ContentStartLine">1-based document line of the diagram's first line.</param>
/// <param name="ContentLineCount">Number of diagram lines (between the fences).</param>
public sealed record MermaidBlockInfo(int Index, int FenceLine, int ContentStartLine, int ContentLineCount)
{
    /// <summary>1-based document line of the diagram's last line (the start line for an empty block).</summary>
    public int ContentEndLine => ContentLineCount > 0 ? ContentStartLine + ContentLineCount - 1 : ContentStartLine;
}

/// <summary>Where a Mermaid render error points in the editor.</summary>
/// <param name="DiagramIndex">0-based diagram the error belongs to.</param>
/// <param name="MermaidLine">1-based line reported by Mermaid (relative to the diagram), when the message has one.</param>
/// <param name="Column">1-based column reported by Mermaid, when the message has one.</param>
/// <param name="DocumentLine">1-based editor line to jump to.</param>
/// <param name="Summary">First line of the error message.</param>
public sealed record MermaidErrorDiagnostic(int DiagramIndex, int? MermaidLine, int? Column, int DocumentLine, string Summary)
{
    /// <summary>Banner text in the preview: "Syntax error on line 12 — Click to jump to editor".</summary>
    public string BannerText => MermaidErrorDiagnosticParser.FormatBannerText(DocumentLine, MermaidLine.HasValue);

    /// <summary>Short status bar text: "Mermaid error on line 12".</summary>
    public string StatusText => $"Mermaid error on line {DocumentLine}";
}

/// <summary>
/// Turns Mermaid syntax errors into editor positions: finds every Mermaid diagram in a
/// Markdown document (or treats a .mmd file as one diagram), reads the line (and column) out of
/// Mermaid 13's error messages, and maps it to the 1-based document line
/// (<c>contentStartLine + mermaidLine - 1</c>, clamped to the diagram and the document).
/// Pure and UI-independent.
/// </summary>
public static class MermaidErrorDiagnosticParser
{
    // Opening fence: optional indentation / blockquote markers, 3+ backticks or tildes, info string starting with "mermaid"
    private static readonly Regex OpeningFence = new(@"^(?<prefix>[ \t>]*)(?<fence>`{3,}|~{3,})[ \t]*(?<info>[^\r\n]*)$", RegexOptions.Compiled);

    // Mermaid / Jison / Langium error shapes, most specific first:
    //   "Parse error on line 3:", "Lexical error on line 2. Unrecognized text.",
    //   "Parser error on line 4, column 7: ...", "Lexer error on line 2, column 5: ...",
    //   "Syntax error in text ... line 5", "Error: ... at line 6 col 2", "line 7, col 3"
    private static readonly Regex[] LinePatterns =
    {
        new(@"\b(?:Parse|Parser|Lexical|Lexer|Syntax)\s+error\s+on\s+line\s+(?<line>\d+)(?:\s*[,:]?\s*col(?:umn)?\.?\s*:?\s*(?<col>\d+))?", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bline\s*:?\s*(?<line>\d+)\s*[,;]?\s*col(?:umn)?\.?\s*:?\s*(?<col>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(?:on|at)\s+line\s+(?<line>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bline\s*[:#]?\s*(?<line>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    };

    private static readonly Regex FrontMatterFence = new(@"^-{3}\s*$", RegexOptions.Compiled);
    private static readonly Regex CommentLine = new(@"^\s*%%(?!\{).+", RegexOptions.Compiled);
    private static readonly Regex DirectiveLine = new(@"^\s*%%\{[\s\S]*\}%%\s*$", RegexOptions.Compiled);

    private static readonly Regex ColumnOnly = new(@"\bcol(?:umn)?\.?\s*:?\s*(?<col>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Every fenced Mermaid block in a Markdown document, in document order. Fences may be
    /// indented or inside block quotes and use ``` or ~~~ (3 or more) with an info string whose
    /// first word is "mermaid". Mermaid fences inside other code blocks are ignored; an unclosed
    /// block runs to the end of the document. Handles LF, CRLF and CR.
    /// </summary>
    public static IReadOnlyList<MermaidBlockInfo> FindMermaidBlocks(string? documentText)
    {
        var blocks = new List<MermaidBlockInfo>();
        if (string.IsNullOrEmpty(documentText)) return blocks;

        var lineNumber = 0;
        string? openFence = null;     // fence characters of the open block
        var openIsMermaid = false;
        var openLine = 0;

        foreach (var line in WorkspaceIndexService.SplitLines(documentText))
        {
            lineNumber++;

            if (openFence == null)
            {
                var match = OpeningFence.Match(line);
                if (!match.Success) continue;

                var fence = match.Groups["fence"].Value;
                var info = match.Groups["info"].Value.Trim();
                // A backtick fence's info string can't contain backticks (CommonMark)
                if (fence[0] == '`' && info.Contains('`')) continue;

                openFence = fence;
                openLine = lineNumber;
                openIsMermaid = IsMermaidInfo(info);
            }
            else if (IsClosingFence(line, openFence))
            {
                if (openIsMermaid)
                {
                    blocks.Add(new MermaidBlockInfo(blocks.Count, openLine, openLine + 1, lineNumber - openLine - 1));
                }
                openFence = null;
            }
        }

        if (openFence != null && openIsMermaid)
        {
            blocks.Add(new MermaidBlockInfo(blocks.Count, openLine, openLine + 1, lineNumber - openLine));
        }

        return blocks;
    }

    /// <summary>
    /// The diagrams of a document: the fenced blocks of a Markdown document, or the whole text
    /// as one diagram starting at line 1 for a standalone .mmd / .mermaid file.
    /// </summary>
    public static IReadOnlyList<MermaidBlockInfo> GetDiagramBlocks(string? documentText, bool isStandaloneDiagram)
    {
        if (!isStandaloneDiagram) return FindMermaidBlocks(documentText);
        return new[] { new MermaidBlockInfo(0, 0, 1, CountLines(documentText)) };
    }

    /// <summary>
    /// Reads the 1-based line (and column, if present) out of a Mermaid error message.
    /// </summary>
    public static bool TryParseErrorLocation(string? errorMessage, out int line, out int? column)
    {
        line = 0;
        column = null;
        if (string.IsNullOrWhiteSpace(errorMessage)) return false;

        foreach (var pattern in LinePatterns)
        {
            var match = pattern.Match(errorMessage);
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups["line"].Value, out var parsed) || parsed <= 0) continue;

            line = parsed;
            var col = match.Groups["col"];
            if (col.Success && int.TryParse(col.Value, out var parsedColumn) && parsedColumn > 0)
            {
                column = parsedColumn;
            }
            else
            {
                // Only a column right after the line ("line 4 (col 7)"), not one quoted from the diagram text
                var after = match.Index + match.Length;
                var window = errorMessage.Substring(after, System.Math.Min(24, errorMessage.Length - after));
                var columnMatch = ColumnOnly.Match(window);
                if (columnMatch.Success && columnMatch.Index <= 4 && int.TryParse(columnMatch.Groups["col"].Value, out parsedColumn) && parsedColumn > 0)
                {
                    column = parsedColumn;
                }
            }
            return true;
        }

        return false;
    }

    /// <summary>
    /// Maps a line number from a Mermaid error back to the 1-based line of the diagram source.
    /// Before parsing, Mermaid removes YAML front matter (and the blank lines after it), blanks
    /// out <c>%%{init}%%</c> directives, deletes <c>%%</c> comment lines (with any blank lines just
    /// before them) and trims leading blank lines, so its line numbers count only the remaining
    /// lines. Without such lines this is the identity.
    /// </summary>
    public static int MapToSourceLine(string? diagramSource, int mermaidLine)
    {
        if (mermaidLine <= 0) mermaidLine = 1;
        if (string.IsNullOrEmpty(diagramSource)) return mermaidLine;

        var lines = new List<string>(WorkspaceIndexService.SplitLines(diagramSource));
        var removed = new bool[lines.Count];

        // Front matter: "---" on the very first line up to the next "---", plus following empty lines
        if (lines.Count > 1 && FrontMatterFence.IsMatch(lines[0]))
        {
            for (var j = 1; j < lines.Count; j++)
            {
                if (!FrontMatterFence.IsMatch(lines[j])) continue;
                for (var k = 0; k <= j; k++) removed[k] = true;
                for (var k = j + 1; k < lines.Count && lines[k].Length == 0; k++) removed[k] = true;
                break;
            }
        }

        // Directives leave an empty line behind; comment lines go, with the blank run before them
        var blank = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            blank[i] = string.IsNullOrWhiteSpace(lines[i]) || DirectiveLine.IsMatch(lines[i]);
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (removed[i] || !CommentLine.IsMatch(lines[i])) continue;
            removed[i] = true;
            for (var k = i - 1; k >= 0 && !removed[k] && blank[k]; k--) removed[k] = true;
        }

        // trimStart: leading blank lines
        for (var i = 0; i < lines.Count && (removed[i] || blank[i]); i++) removed[i] = true;

        var remaining = 0;
        var lastKept = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            if (removed[i]) continue;
            remaining++;
            lastKept = i;
            if (remaining == mermaidLine) return i + 1;
        }

        // Past the end (e.g. "unexpected end of input"): the last parsed line, else the reported one
        return lastKept >= 0 ? lastKept + 1 : System.Math.Min(mermaidLine, lines.Count);
    }

    /// <summary>
    /// Maps a diagram-relative Mermaid line to the 1-based document line:
    /// <c>block.ContentStartLine + mermaidLine - 1</c>, kept within the diagram's lines and then
    /// within <c>1..documentLineCount</c>.
    /// </summary>
    public static int ToDocumentLine(MermaidBlockInfo block, int mermaidLine, int documentLineCount)
    {
        if (block == null) throw new ArgumentNullException(nameof(block));

        var line = block.ContentStartLine + System.Math.Max(1, mermaidLine) - 1;
        if (block.ContentLineCount > 0)
        {
            line = System.Math.Clamp(line, block.ContentStartLine, block.ContentEndLine);
        }
        return ClampToDocument(line, documentLineCount);
    }

    /// <summary>
    /// Works out where to jump for a render error in diagram <paramref name="diagramIndex"/>.
    /// Without a line in the message the diagram's first line is used. When the index does not
    /// match a block (e.g. the text changed since the render), <paramref name="fallbackFenceLine"/>
    /// (the preview's data-line of the diagram; 0 if unknown) is used as the block's fence.
    /// Returns null if no position can be determined.
    /// </summary>
    public static MermaidErrorDiagnostic? Diagnose(
        string? documentText,
        bool isStandaloneDiagram,
        int diagramIndex,
        string? errorMessage,
        int fallbackFenceLine = 0)
    {
        var documentLineCount = CountLines(documentText);
        var blocks = GetDiagramBlocks(documentText, isStandaloneDiagram);

        MermaidBlockInfo? block = null;
        if (diagramIndex >= 0 && diagramIndex < blocks.Count)
        {
            block = blocks[diagramIndex];
        }
        else if (fallbackFenceLine > 0)
        {
            block = new MermaidBlockInfo(System.Math.Max(0, diagramIndex), fallbackFenceLine, fallbackFenceLine + 1, 0);
        }
        else if (isStandaloneDiagram && blocks.Count > 0)
        {
            block = blocks[0];
        }

        if (block == null) return null;

        var summary = Summarize(errorMessage);
        if (TryParseErrorLocation(errorMessage, out var mermaidLine, out var column))
        {
            var sourceLine = block.ContentLineCount > 0
                ? MapToSourceLine(GetBlockSource(documentText, block), mermaidLine)
                : mermaidLine;
            return new MermaidErrorDiagnostic(block.Index, mermaidLine, column, ToDocumentLine(block, sourceLine, documentLineCount), summary);
        }

        return new MermaidErrorDiagnostic(block.Index, null, null, ClampToDocument(block.ContentStartLine, documentLineCount), summary);
    }

    /// <summary>Preview banner text for an error at a document line.</summary>
    public static string FormatBannerText(int documentLine, bool hasExactLine = true) =>
        hasExactLine
            ? $"Syntax error on line {documentLine} — Click to jump to editor"
            : $"Syntax error in diagram (line {documentLine}) — Click to jump to editor";

    /// <summary>Number of lines in the text (an empty text has one empty line).</summary>
    public static int CountLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 1;

        var count = 1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') count++;
            else if (text[i] == '\r')
            {
                count++;
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
        }
        return count;
    }

    /// <summary>The diagram's own lines (between the fences), joined with '\n'.</summary>
    public static string GetBlockSource(string? documentText, MermaidBlockInfo block)
    {
        if (string.IsNullOrEmpty(documentText) || block == null || block.ContentLineCount <= 0) return string.Empty;

        var lines = new List<string>(block.ContentLineCount);
        var lineNumber = 0;
        foreach (var line in WorkspaceIndexService.SplitLines(documentText))
        {
            lineNumber++;
            if (lineNumber < block.ContentStartLine) continue;
            if (lineNumber > block.ContentEndLine) break;
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    private static int ClampToDocument(int line, int documentLineCount) =>
        System.Math.Clamp(line, 1, System.Math.Max(1, documentLineCount));

    private static bool IsMermaidInfo(string info)
    {
        if (info.Length == 0) return false;
        // "mermaid", "mermaid title", "{mermaid}" / "{.mermaid}" style attributes are not used by
        // markdown-it, so only the first word counts (case-sensitive, like the preview's language-mermaid)
        var end = 0;
        while (end < info.Length && !char.IsWhiteSpace(info[end]) && info[end] != '{') end++;
        return string.Equals(info.Substring(0, end), "mermaid", StringComparison.Ordinal);
    }

    private static bool IsClosingFence(string line, string openFence)
    {
        // Strip the same kind of prefix the opening fence may have had
        var i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t' || line[i] == '>')) i++;

        var fenceChar = openFence[0];
        var run = 0;
        while (i + run < line.Length && line[i + run] == fenceChar) run++;
        if (run < openFence.Length) return false;

        for (var j = i + run; j < line.Length; j++)
        {
            if (!char.IsWhiteSpace(line[j])) return false;
        }
        return true;
    }

    private static string Summarize(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage)) return "Mermaid syntax error";
        foreach (var line in WorkspaceIndexService.SplitLines(errorMessage.Trim()))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed.Length > 200 ? trimmed.Substring(0, 200) + "…" : trimmed;
        }
        return "Mermaid syntax error";
    }
}
