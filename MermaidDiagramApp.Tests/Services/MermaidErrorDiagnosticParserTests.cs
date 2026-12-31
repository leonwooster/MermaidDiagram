using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Click-to-jump Mermaid diagnostics: mapping fenced ```mermaid / ~~~mermaid blocks (and whole
/// .mmd files) to document lines, reading line/column out of Mermaid 13 error messages, and
/// computing the editor line (contentStart + mermaidLine - 1, clamped).
/// </summary>
public class MermaidErrorDiagnosticParserTests
{
    private static string Lines(params string[] lines) => string.Join("\n", lines);

    // ---------- Block discovery ----------

    [Fact]
    public void FindMermaidBlocks_SingleBlock_LineNumbers()
    {
        var doc = Lines(
            "# Title",              // 1
            "",                     // 2
            "```mermaid",           // 3
            "graph TD",             // 4
            "  A --> B",            // 5
            "```",                  // 6
            "after");               // 7

        var block = Assert.Single(MermaidErrorDiagnosticParser.FindMermaidBlocks(doc));

        Assert.Equal(0, block.Index);
        Assert.Equal(3, block.FenceLine);
        Assert.Equal(4, block.ContentStartLine);
        Assert.Equal(2, block.ContentLineCount);
        Assert.Equal(5, block.ContentEndLine);
    }

    [Fact]
    public void FindMermaidBlocks_MultipleBlocks_InOrder_IgnoringOtherCodeBlocks()
    {
        var doc = Lines(
            "```mermaid",           // 1
            "pie",                  // 2
            "```",                  // 3
            "```js",                // 4
            "const x = 1;",         // 5
            "```",                  // 6
            "text",                 // 7
            "~~~mermaid",           // 8
            "sequenceDiagram",      // 9
            "  A->>B: hi",          // 10
            "~~~");                 // 11

        var blocks = MermaidErrorDiagnosticParser.FindMermaidBlocks(doc);

        Assert.Equal(2, blocks.Count);
        Assert.Equal((0, 1, 2), (blocks[0].Index, blocks[0].FenceLine, blocks[0].ContentStartLine));
        Assert.Equal((1, 8, 9), (blocks[1].Index, blocks[1].FenceLine, blocks[1].ContentStartLine));
        Assert.Equal(2, blocks[1].ContentLineCount);
    }

    [Fact]
    public void FindMermaidBlocks_HandlesCrLf_SameAsLf()
    {
        var lf = Lines("intro", "```mermaid", "graph LR", "A-->B", "```", "", "```mermaid", "pie", "```");
        var crlf = lf.Replace("\n", "\r\n");

        var fromLf = MermaidErrorDiagnosticParser.FindMermaidBlocks(lf);
        var fromCrLf = MermaidErrorDiagnosticParser.FindMermaidBlocks(crlf);

        Assert.Equal(fromLf, fromCrLf);
        Assert.Equal(new[] { 2, 7 }, fromCrLf.Select(b => b.FenceLine).ToArray());
    }

    [Theory]
    [InlineData("```mermaid")]
    [InlineData("``` mermaid")]
    [InlineData("```mermaid title=\"Flow\"")]
    [InlineData("````mermaid")]
    [InlineData("~~~ mermaid")]
    [InlineData("   ```mermaid")]
    [InlineData("\t```mermaid")]
    [InlineData("> ```mermaid")]
    public void FindMermaidBlocks_AcceptsInfoStringsAndIndentedFences(string fence)
    {
        var closing = fence.TrimStart(' ', '\t', '>').StartsWith("~") ? "~~~" : fence.Contains("````") ? "````" : "```";
        var doc = Lines("text", fence, "graph TD", "A-->B", closing);

        var block = Assert.Single(MermaidErrorDiagnosticParser.FindMermaidBlocks(doc));

        Assert.Equal(2, block.FenceLine);
        Assert.Equal(3, block.ContentStartLine);
        Assert.Equal(2, block.ContentLineCount);
    }

    [Theory]
    [InlineData("```js")]
    [InlineData("```")]
    [InlineData("```mermaidish")]
    [InlineData("```Mermaid")]
    public void FindMermaidBlocks_IgnoresNonMermaidFences(string fence)
    {
        var doc = Lines(fence, "graph TD", "```");

        Assert.Empty(MermaidErrorDiagnosticParser.FindMermaidBlocks(doc));
    }

    [Fact]
    public void FindMermaidBlocks_MermaidFenceInsideAnotherCodeBlock_IsNotADiagram()
    {
        var doc = Lines(
            "````markdown",         // 1
            "```mermaid",           // 2 (example text, not a diagram)
            "graph TD",             // 3
            "```",                  // 4 (shorter than the opening fence: still inside)
            "````",                 // 5
            "```mermaid",           // 6
            "pie",                  // 7
            "```");                 // 8

        var block = Assert.Single(MermaidErrorDiagnosticParser.FindMermaidBlocks(doc));

        Assert.Equal(6, block.FenceLine);
    }

    [Fact]
    public void FindMermaidBlocks_TildeFenceIsNotClosedByBackticks()
    {
        var doc = Lines("~~~mermaid", "graph TD", "```", "A-->B", "~~~");

        var block = Assert.Single(MermaidErrorDiagnosticParser.FindMermaidBlocks(doc));

        Assert.Equal(3, block.ContentLineCount);
    }

    [Fact]
    public void FindMermaidBlocks_UnclosedBlock_RunsToEndOfDocument()
    {
        var doc = Lines("```mermaid", "graph TD", "A-->");

        var block = Assert.Single(MermaidErrorDiagnosticParser.FindMermaidBlocks(doc));

        Assert.Equal(2, block.ContentStartLine);
        Assert.Equal(2, block.ContentLineCount);
    }

    [Fact]
    public void FindMermaidBlocks_EmptyDocument()
    {
        Assert.Empty(MermaidErrorDiagnosticParser.FindMermaidBlocks(""));
        Assert.Empty(MermaidErrorDiagnosticParser.FindMermaidBlocks(null));
    }

    [Fact]
    public void GetDiagramBlocks_StandaloneMmd_IsOneBlockStartingAtLine1()
    {
        var mmd = Lines("graph TD", "A-->B", "B-->C");

        var block = Assert.Single(MermaidErrorDiagnosticParser.GetDiagramBlocks(mmd, isStandaloneDiagram: true));

        Assert.Equal(0, block.Index);
        Assert.Equal(0, block.FenceLine);
        Assert.Equal(1, block.ContentStartLine);
        Assert.Equal(3, block.ContentLineCount);
    }

    // ---------- Error message parsing (Mermaid 13) ----------

    [Theory]
    [InlineData("Parse error on line 3:\n...A --> B C\n----------------^\nExpecting 'SEMI', 'NEWLINE', got 'NODE_STRING'", 3, null)]
    [InlineData("Lexical error on line 2. Unrecognized text.\n...graph TD;A-->B[\n------^", 2, null)]
    [InlineData("Parsing failed: Lexer error on line 4, column 7: unexpected character: ->@<- at offset: 31", 4, 7)]
    [InlineData("Parsing failed: Parser error on line 2, column 1: Expecting token of type 'EOF' but found `foo`.", 2, 1)]
    [InlineData("Syntax error in text on line 12", 12, null)]
    [InlineData("Error: unexpected token at line 6 col 2", 6, 2)]
    [InlineData("line 7, col 3: something went wrong", 7, 3)]
    [InlineData("Diagram error (line: 9)", 9, null)]
    public void TryParseErrorLocation_ReadsLineAndColumn(string message, int line, int? column)
    {
        Assert.True(MermaidErrorDiagnosticParser.TryParseErrorLocation(message, out var parsedLine, out var parsedColumn));
        Assert.Equal(line, parsedLine);
        Assert.Equal(column, parsedColumn);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("No diagram type detected matching given configuration for text: hello")]
    [InlineData("Parse error on line 0:")]
    public void TryParseErrorLocation_WithoutLine_ReturnsFalse(string? message)
    {
        Assert.False(MermaidErrorDiagnosticParser.TryParseErrorLocation(message, out _, out _));
    }

    [Fact]
    public void TryParseErrorLocation_IgnoresColumnTextQuotedFromTheDiagram()
    {
        var message = "Parse error on line 2:\n...A[col 5] -->\n-------^";

        Assert.True(MermaidErrorDiagnosticParser.TryParseErrorLocation(message, out var line, out var column));
        Assert.Equal(2, line);
        Assert.Null(column);
    }

    // ---------- Document line mapping ----------

    [Fact]
    public void ToDocumentLine_IsContentStartPlusLineMinusOne()
    {
        var block = new MermaidBlockInfo(0, 9, 10, 5);

        Assert.Equal(10, MermaidErrorDiagnosticParser.ToDocumentLine(block, 1, 100));
        Assert.Equal(12, MermaidErrorDiagnosticParser.ToDocumentLine(block, 3, 100));
    }

    [Fact]
    public void ToDocumentLine_ClampsToTheBlockAndDocument()
    {
        var block = new MermaidBlockInfo(0, 9, 10, 5); // lines 10..14

        Assert.Equal(14, MermaidErrorDiagnosticParser.ToDocumentLine(block, 99, 100));
        Assert.Equal(10, MermaidErrorDiagnosticParser.ToDocumentLine(block, 0, 100));
        Assert.Equal(12, MermaidErrorDiagnosticParser.ToDocumentLine(block, 4, 12));
    }

    [Fact]
    public void MapToSourceLine_Identity_WithoutCommentsOrFrontMatter()
    {
        var source = Lines("graph TD", "A-->B", "B-->");

        Assert.Equal(3, MermaidErrorDiagnosticParser.MapToSourceLine(source, 3));
    }

    [Fact]
    public void MapToSourceLine_SkipsCommentLinesAndLeadingBlanks()
    {
        var source = Lines(
            "",                     // 1 trimmed
            "%% comment",           // 2 removed
            "graph TD",             // 3 -> Mermaid line 1
            "%% another",           // 4 removed
            "  A-->B",              // 5 -> 2
            "  B-->");              // 6 -> 3

        Assert.Equal(3, MermaidErrorDiagnosticParser.MapToSourceLine(source, 1));
        Assert.Equal(6, MermaidErrorDiagnosticParser.MapToSourceLine(source, 3));
    }

    [Fact]
    public void MapToSourceLine_SkipsFrontMatter()
    {
        var source = Lines("---", "title: Flow", "---", "graph TD", "A-->");

        Assert.Equal(5, MermaidErrorDiagnosticParser.MapToSourceLine(source, 2));
    }

    [Fact]
    public void MapToSourceLine_KeepsDirectivesAsLines()
    {
        var source = Lines("graph TD", "%%{init: {'theme':'dark'}}%%", "A-->");

        Assert.Equal(3, MermaidErrorDiagnosticParser.MapToSourceLine(source, 3));
    }

    [Fact]
    public void MapToSourceLine_PastTheEnd_IsLastLine()
    {
        Assert.Equal(2, MermaidErrorDiagnosticParser.MapToSourceLine(Lines("graph TD", "A-->"), 5));
    }

    // ---------- Diagnose ----------

    [Fact]
    public void Diagnose_MarkdownBlock_MapsToDocumentLine()
    {
        var doc = Lines(
            "# Notes",              // 1
            "```mermaid",           // 2
            "pie",                  // 3
            "\"A\": 1",             // 4
            "```",                  // 5
            "",                     // 6
            "```mermaid",           // 7
            "graph TD",             // 8
            "  A --> B",            // 9
            "  B --> ",             // 10
            "```");                 // 11

        var diagnostic = MermaidErrorDiagnosticParser.Diagnose(doc, false, 1, "Parse error on line 3:\n...B -->\n---^");

        Assert.NotNull(diagnostic);
        Assert.Equal(1, diagnostic!.DiagramIndex);
        Assert.Equal(3, diagnostic.MermaidLine);
        Assert.Equal(10, diagnostic.DocumentLine);
        Assert.Equal("Parse error on line 3:", diagnostic.Summary);
        Assert.Equal("Syntax error on line 10 — Click to jump to editor", diagnostic.BannerText);
        Assert.Equal("Mermaid error on line 10", diagnostic.StatusText);
    }

    [Fact]
    public void Diagnose_MarkdownBlock_WithCrLf()
    {
        var doc = string.Join("\r\n", "intro", "", "```mermaid", "graph TD", "A-->", "```");

        var diagnostic = MermaidErrorDiagnosticParser.Diagnose(doc, false, 0, "Parse error on line 2:");

        Assert.Equal(5, diagnostic!.DocumentLine);
    }

    [Fact]
    public void Diagnose_MarkdownBlock_AccountsForMermaidComments()
    {
        var doc = Lines(
            "```mermaid",           // 1
            "%% layout notes",      // 2 (Mermaid drops it)
            "graph TD",             // 3 -> Mermaid line 1
            "  A -->",              // 4 -> Mermaid line 2
            "```");

        var diagnostic = MermaidErrorDiagnosticParser.Diagnose(doc, false, 0, "Parse error on line 2:");

        Assert.Equal(4, diagnostic!.DocumentLine);
    }

    [Fact]
    public void Diagnose_StandaloneMmd_UsesLineDirectly()
    {
        var mmd = Lines("graph TD", "A-->B", "B-->C", "C-->");

        var diagnostic = MermaidErrorDiagnosticParser.Diagnose(mmd, true, 0, "Parse error on line 4:");

        Assert.Equal(4, diagnostic!.DocumentLine);
        Assert.Equal(4, diagnostic.MermaidLine);
    }

    [Fact]
    public void Diagnose_StandaloneMmd_ClampsToDocument()
    {
        var mmd = Lines("graph TD", "A-->");

        var diagnostic = MermaidErrorDiagnosticParser.Diagnose(mmd, true, 0, "Parse error on line 40:");

        Assert.Equal(2, diagnostic!.DocumentLine);
    }

    [Fact]
    public void Diagnose_WithoutLineInMessage_UsesDiagramStart()
    {
        var doc = Lines("text", "```mermaid", "nonsense", "```");

        var diagnostic = MermaidErrorDiagnosticParser.Diagnose(doc, false, 0, "No diagram type detected");

        Assert.Equal(3, diagnostic!.DocumentLine);
        Assert.Null(diagnostic.MermaidLine);
        Assert.Contains("Click to jump to editor", diagnostic.BannerText);
    }

    [Fact]
    public void Diagnose_UnknownIndex_FallsBackToFenceLine()
    {
        var doc = Lines("a", "b", "c", "d", "e", "f", "g", "h");

        var diagnostic = MermaidErrorDiagnosticParser.Diagnose(doc, false, 3, "Parse error on line 2:", fallbackFenceLine: 4);

        Assert.Equal(6, diagnostic!.DocumentLine); // fence 4, content from 5, line 2 -> 6
    }

    [Fact]
    public void Diagnose_UnknownIndex_NoFallback_ReturnsNull()
    {
        Assert.Null(MermaidErrorDiagnosticParser.Diagnose("no diagrams", false, 0, "Parse error on line 1:"));
    }

    [Fact]
    public void Diagnose_EmptySummary_HasDefault()
    {
        var diagnostic = MermaidErrorDiagnosticParser.Diagnose("graph TD", true, 0, null);

        Assert.Equal("Mermaid syntax error", diagnostic!.Summary);
        Assert.Equal(1, diagnostic.DocumentLine);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("a", 1)]
    [InlineData("a\nb", 2)]
    [InlineData("a\r\nb\r\n", 3)]
    [InlineData("a\rb", 2)]
    public void CountLines(string text, int expected)
    {
        Assert.Equal(expected, MermaidErrorDiagnosticParser.CountLines(text));
    }
}
