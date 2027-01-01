using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>PlantUML page splitting, comment removal, refused lines and the text helpers (v2.0 spec §7.4, C21, §8.2).</summary>
public class PlantUmlLexerTests
{
    private static IReadOnlyList<PlantUmlLine> Lines(string text, List<PlantUmlWarning>? warnings = null) =>
        PlantUmlLexer.Tokenize(PlantUmlLexer.SplitBlocks(text, warnings)[0], warnings);

    [Fact]
    public void SplitLines_HandlesAllLineEndings()
    {
        Assert.Equal(new[] { "a", "b", "c", "d" }, PlantUmlLexer.SplitLines("a\r\nb\rc\nd"));
        Assert.Empty(PlantUmlLexer.SplitLines(null));
        Assert.Empty(PlantUmlLexer.SplitLines(""));
    }

    [Fact]
    public void SplitBlocks_OneBlock_BodyAndStartLine()
    {
        var blocks = PlantUmlLexer.SplitBlocks("intro\n@startuml\nA -> B\nB -> C\n@enduml\ntrailer");
        var b = Assert.Single(blocks);
        Assert.Equal(0, b.Index);
        Assert.Equal("uml", b.StartTag);
        Assert.Equal(3, b.StartLine);
        Assert.Equal(new[] { "A -> B", "B -> C" }, b.Lines);
        Assert.Equal("Page 1", b.Name);
    }

    [Theory]
    [InlineData("@startuml Name", "Name")]
    [InlineData("@startuml \"Quoted Name\"", "Quoted Name")]
    [InlineData("@startuml(id=abc)", "abc")]
    [InlineData("@startuml(id=abc, other=1)", "abc")]
    [InlineData("@STARTUML upper", "upper")]
    [InlineData("@startuml", "Page 1")]
    public void SplitBlocks_Names(string startLine, string name)
    {
        Assert.Equal(name, Assert.Single(PlantUmlLexer.SplitBlocks(startLine + "\nA -> B\n@enduml")).Name);
    }

    [Fact]
    public void SplitBlocks_LongNameIsTruncated()
    {
        var name = Assert.Single(PlantUmlLexer.SplitBlocks("@startuml " + new string('n', 300) + "\n@enduml")).Name;
        Assert.Equal(100, name.Length);
    }

    [Fact]
    public void SplitBlocks_OtherTags_KeepTheTag()
    {
        var blocks = PlantUmlLexer.SplitBlocks("@startmindmap\n* a\n@endmindmap\n@startuml\nA -> B\n@enduml");
        Assert.Equal(new[] { "mindmap", "uml" }, blocks.Select(b => b.StartTag));
        Assert.Equal(new[] { 0, 1 }, blocks.Select(b => b.Index));
    }

    [Fact]
    public void SplitBlocks_NoTag_WholeTextIsOneBarePage()
    {
        var b = Assert.Single(PlantUmlLexer.SplitBlocks("A -> B\nB -> C"));
        Assert.Equal(string.Empty, b.StartTag);
        Assert.Equal(1, b.StartLine);
        Assert.Equal(2, b.Lines.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\n \n\t")]
    public void SplitBlocks_Blank_IsEmpty(string? text)
    {
        Assert.Empty(PlantUmlLexer.SplitBlocks(text));
    }

    [Fact]
    public void SplitBlocks_Unclosed_WarnsAndKeepsBody()
    {
        var warnings = new List<PlantUmlWarning>();
        var b = Assert.Single(PlantUmlLexer.SplitBlocks("@startuml\nA -> B\nC -> D", warnings));
        Assert.Equal(2, b.Lines.Count);
        Assert.Contains(warnings, w => w.Code == PlantUmlWarningCodes.Unrecognized && w.Line == 1);
    }

    [Fact]
    public void SplitBlocks_StartInsideBlock_EndsThePreviousBlock()
    {
        var warnings = new List<PlantUmlWarning>();
        var blocks = PlantUmlLexer.SplitBlocks("@startuml\nA -> B\n@startuml\nC -> D\n@enduml", warnings);
        Assert.Equal(2, blocks.Count);
        Assert.Equal(new[] { "A -> B" }, blocks[0].Lines);
        Assert.Equal(new[] { "C -> D" }, blocks[1].Lines);
        Assert.Single(warnings);
    }

    [Fact]
    public void SplitBlocks_CapsAt16Pages()
    {
        var warnings = new List<PlantUmlWarning>();
        var text = string.Concat(Enumerable.Repeat("@startuml\nA -> B\n@enduml\n", 18));
        Assert.Equal(PlantUmlLexer.MaxPages, PlantUmlLexer.SplitBlocks(text, warnings).Count);
        var cap = Assert.Single(warnings, w => w.Code == PlantUmlWarningCodes.Cap);
        Assert.Contains("2 more", cap.Message);
    }

    [Fact]
    public void Tokenize_KeepsInputLineNumbers_AndTrims()
    {
        var lines = Lines("@startuml\n\n   A -> B   \n\nC -> D\n@enduml");
        Assert.Equal(new[] { new PlantUmlLine(3, "A -> B"), new PlantUmlLine(5, "C -> D") }, lines);
    }

    [Fact]
    public void Tokenize_LineComments_AreRemoved()
    {
        var lines = Lines("@startuml\n' whole line\n   ' indented\nA -> B : it's\n@enduml");
        Assert.Equal(new[] { "A -> B : it's" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void Tokenize_BlockComments_SpanLines()
    {
        var lines = Lines("@startuml\n/' start\nmiddle\nend '/ A -> B\nC /' x '/ -> D\n@enduml");
        Assert.Equal(new[] { "A -> B", "C  -> D" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void StripComments_QuotedTextIsNotAComment()
    {
        var inBlock = false;
        Assert.Equal("A -> B : \"/' not '/\"", PlantUmlLexer.StripComments("A -> B : \"/' not '/\"", ref inBlock));
        Assert.False(inBlock);
        Assert.Equal("x ", PlantUmlLexer.StripComments("x /' open", ref inBlock));
        Assert.True(inBlock);
        Assert.Equal(" y", PlantUmlLexer.StripComments("close '/ y", ref inBlock));
        Assert.False(inBlock);
    }

    [Theory]
    [InlineData("!include foo.puml", PlantUmlWarningCodes.Include)]
    [InlineData("!INCLUDE foo.puml", PlantUmlWarningCodes.Include)]
    [InlineData("!includesub foo.puml!X", PlantUmlWarningCodes.Include)]
    [InlineData("!define A B", PlantUmlWarningCodes.Preprocessor)]
    [InlineData("!if %true()", PlantUmlWarningCodes.Preprocessor)]
    [InlineData("!theme plain", PlantUmlWarningCodes.Styling)]
    [InlineData("skinparam x y", PlantUmlWarningCodes.Styling)]
    [InlineData("sprite $s [1x1/16] {", PlantUmlWarningCodes.Sprite)]
    [InlineData("hide empty members", PlantUmlWarningCodes.Dropped)]
    [InlineData("scale 2", PlantUmlWarningCodes.Dropped)]
    [InlineData("footer page", PlantUmlWarningCodes.Dropped)]
    public void Tokenize_RefusedLines_WarnAndDrop(string line, string code)
    {
        var warnings = new List<PlantUmlWarning>();
        var lines = Lines("@startuml\n" + line + "\n@enduml", warnings);
        Assert.Empty(lines);
        var w = Assert.Single(warnings);
        Assert.Equal(code, w.Code);
        Assert.Equal(2, w.Line);
        Assert.StartsWith("Line 2: ", w.Message);
    }

    [Fact]
    public void Tokenize_SkinparamWarnsOnce()
    {
        var warnings = new List<PlantUmlWarning>();
        Lines("@startuml\nskinparam a b\nskinparam c d\nA -> B\n@enduml", warnings);
        Assert.Single(warnings);
    }

    [Fact]
    public void Tokenize_NestedBracesInSkinparam_SkipUntilBalanced()
    {
        var lines = Lines("@startuml\nskinparam a {\n b {\n c d\n }\n}\nA -> B\n@enduml");
        Assert.Equal(new[] { "A -> B" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void Tokenize_MultilineHeaderAndLegend_Skipped()
    {
        var lines = Lines("@startuml\nheader\nsecret\nendheader\nlegend right\nlegend text\nendlegend\nA -> B\n@enduml");
        Assert.Equal(new[] { "A -> B" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void Tokenize_SpriteReference_IsRemovedFromLine()
    {
        var warnings = new List<PlantUmlWarning>();
        var lines = Lines("@startuml\nA -> B : <$icon> hi\n<$only>\n@enduml", warnings);
        Assert.Equal(new[] { "A -> B :  hi" }, lines.Select(l => l.Text));
        Assert.Equal(2, warnings.Count(w => w.Code == PlantUmlWarningCodes.Sprite));
    }

    [Fact]
    public void Tokenize_WithoutWarningList_DoesNotThrow()
    {
        var block = PlantUmlLexer.SplitBlocks("@startuml\n!include x\nA -> B\n@enduml")[0];
        Assert.Single(PlantUmlLexer.Tokenize(block));
        Assert.Empty(PlantUmlLexer.Tokenize(null!));
    }

    [Theory]
    [InlineData("\"abc\"", "abc")]
    [InlineData("  \"abc\"  ", "abc")]
    [InlineData("abc", "abc")]
    [InlineData("\"", "\"")]
    [InlineData(null, "")]
    [InlineData("\"a\"b\"", "a\"b")]
    public void Unquote(string? input, string expected)
    {
        Assert.Equal(expected, PlantUmlLexer.Unquote(input));
    }

    [Theory]
    [InlineData("Alice", true)]
    [InlineData("_x1", true)]
    [InlineData("1abc", false)]
    [InlineData("a-b", false)]
    [InlineData("end", false)]
    [InlineData("End", false)]
    [InlineData("class", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSimpleId(string? id, bool expected)
    {
        Assert.Equal(expected, PlantUmlLexer.IsSimpleId(id));
    }

    [Fact]
    public void IsSimpleId_RejectsVeryLongIds()
    {
        Assert.True(PlantUmlLexer.IsSimpleId(new string('a', 64)));
        Assert.False(PlantUmlLexer.IsSimpleId(new string('a', 65)));
    }

    [Theory]
    [InlineData("a\\nb", "a<br/>b")]
    [InlineData("say \"hi\"", "say #quot;hi#quot;")]
    [InlineData("a\tb", "a b")]
    [InlineData(null, "")]
    public void ToMermaidText(string? input, string expected)
    {
        Assert.Equal(expected, PlantUmlLexer.ToMermaidText(input));
    }

    [Theory]
    [InlineData("a<br/>b", "a\\nb")]
    [InlineData("a<BR>b", "a\\nb")]
    [InlineData("a<br />b", "a\\nb")]
    [InlineData("#quot;x#quot; &quot;y&quot;", "\"x\" \"y\"")]
    [InlineData("#35;1 #59;", "#1 ;")]
    [InlineData("two\nlines", "two lines")]
    public void ToPlantUmlText(string input, string expected)
    {
        Assert.Equal(expected, PlantUmlLexer.ToPlantUmlText(input));
    }

    [Theory]
    [InlineData("state X #red", "state X", true)]
    [InlineData("state X #AABBCC", "state X", true)]
    [InlineData("state X ##[dashed]blue", "state X", true)]
    [InlineData("state X", "state X", false)]
    [InlineData("A -> B : #1 issue", "A -> B : #1 issue", false)]
    public void StripColor(string input, string expected, bool had)
    {
        Assert.Equal(expected, PlantUmlLexer.StripColor(input, out var hadColor));
        Assert.Equal(had, hadColor);
    }

    [Fact]
    public void Shorten_CapsAt60()
    {
        Assert.Equal("short", PlantUmlLexer.Shorten("short"));
        var s = PlantUmlLexer.Shorten(new string('x', 100));
        Assert.Equal(60, s.Length);
        Assert.EndsWith("...", s);
    }

    [Property(MaxTest = 300)]
    public bool Fuzz_SplitAndTokenize_NeverThrow(NonNull<string> s)
    {
        try
        {
            var warnings = new List<PlantUmlWarning>();
            foreach (var block in PlantUmlLexer.SplitBlocks(s.Get, warnings))
            {
                foreach (var line in PlantUmlLexer.Tokenize(block, warnings))
                {
                    if (line.Text.Length == 0 || line.Number < 1) return false;
                }
            }
            return PlantUmlLexer.SplitBlocks(s.Get).Count <= PlantUmlLexer.MaxPages;
        }
        catch
        {
            return false;
        }
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_TextHelpers_NeverThrow(string? s)
    {
        try
        {
            _ = PlantUmlLexer.Unquote(s);
            _ = PlantUmlLexer.ToMermaidText(s);
            _ = PlantUmlLexer.ToPlantUmlText(s);
            _ = PlantUmlLexer.IsSimpleId(s);
            _ = PlantUmlLexer.StripColor(s ?? string.Empty, out _);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
