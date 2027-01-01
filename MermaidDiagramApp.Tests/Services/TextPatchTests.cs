using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class TextPatchTests
{
    private static TextPatch RoundTrip(string oldText, string newText)
    {
        var patch = TextPatch.Compute(oldText, newText);
        Assert.Equal(newText, TextPatch.Apply(oldText, patch));
        return patch;
    }

    [Fact]
    public void Identical_EmptyPatch()
    {
        var patch = TextPatch.Compute("abc", "abc");
        Assert.True(patch.IsEmpty);
        Assert.Equal(0, patch.Length);
    }

    [Fact]
    public void Insert_Middle()
    {
        var p = RoundTrip("abcdef", "abcXYZdef");
        Assert.Equal((3, 0, "XYZ"), (p.Start, p.Length, p.Replacement));
    }

    [Fact]
    public void Delete_Middle()
    {
        var p = RoundTrip("abcXYZdef", "abcdef");
        Assert.Equal((3, 3, ""), (p.Start, p.Length, p.Replacement));
    }

    [Fact]
    public void Replace_Middle()
    {
        var p = RoundTrip("graph TD\nA-->B\n", "graph TD\nA-->C\n");
        Assert.Equal(13, p.Start);
        Assert.Equal(1, p.Length);
        Assert.Equal("C", p.Replacement);
    }

    [Theory]
    [InlineData("", "abc")]
    [InlineData("abc", "")]
    [InlineData("abc", "xyz")]
    [InlineData("aaa", "aaaa")]
    [InlineData("aaaa", "aaa")]
    [InlineData("abab", "ab")]
    [InlineData("x", "xx")]
    public void EdgeCases_RoundTrip(string a, string b)
    {
        RoundTrip(a, b);
    }

    [Fact]
    public void Nulls_AreEmpty()
    {
        Assert.True(TextPatch.Compute(null, null).IsEmpty);
        Assert.Equal("x", TextPatch.Apply(null, TextPatch.Compute(null, "x")));
    }

    [Fact]
    public void RepeatedChars_PatchIsMinimal()
    {
        var p = RoundTrip("aaaa", "aaaaa");
        Assert.Equal(0, p.Length);
        Assert.Equal("a", p.Replacement);
    }

    [Fact]
    public void Surrogates_NotSplit_WhenSharedHighSurrogate()
    {
        // 😀 = D83D DE00, 😁 = D83D DE01: they share the high surrogate
        var oldText = "x😀y";
        var newText = "x😁y";
        var p = RoundTrip(oldText, newText);
        Assert.Equal(1, p.Start);
        Assert.Equal(2, p.Length);
        Assert.Equal("😁", p.Replacement);
    }

    [Fact]
    public void Surrogates_NotSplit_InSuffix()
    {
        // U+1F600 vs U+2F600-ish: differing high surrogate, same low surrogate
        var oldText = "a😀";
        var newText = "a🨀";
        var p = RoundTrip(oldText, newText);
        Assert.Equal(1, p.Start);
        Assert.Equal(2, p.Length);
        Assert.Equal("🨀", p.Replacement);
    }

    [Fact]
    public void Surrogates_InsertEmojiBetweenEmojis()
    {
        var p = RoundTrip("😀😀", "😀😁😀");
        Assert.False(char.IsLowSurrogate(p.Replacement[0]));
        Assert.True(p.Start % 2 == 0);
    }

    [Fact]
    public void CrLf_NotSplit_WhenInsertingBetweenCrAndLf()
    {
        var p = RoundTrip("a\r\nb", "a\rX\nb");
        Assert.True(p.Start <= 1);
    }

    [Fact]
    public void CrLf_LineInsert_RoundTrips()
    {
        var p = RoundTrip("a\r\nc\r\n", "a\r\nb\r\nc\r\n");
        Assert.Equal("a\r\nb\r\nc\r\n", TextPatch.Apply("a\r\nc\r\n", p));
        Assert.Equal(3, p.Start);
    }

    [Fact]
    public void Apply_OutOfRange_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TextPatch.Apply("abc", new TextPatch(2, 5, "x")));
    }

    [Fact]
    public void MapCaret_BeforeChange_Unchanged()
    {
        var p = TextPatch.Compute("hello world", "hello brave world");
        Assert.Equal(2, TextPatch.MapCaret(2, p));
        Assert.Equal(6, TextPatch.MapCaret(6, p));
    }

    [Fact]
    public void MapCaret_AfterChange_Shifted()
    {
        var p = TextPatch.Compute("hello world", "hello brave world");
        Assert.Equal(11 + 6, TextPatch.MapCaret(11, p));
    }

    [Fact]
    public void MapCaret_AfterDeletion_ShiftedBack()
    {
        var p = TextPatch.Compute("abcXYZdef", "abcdef");
        Assert.Equal(5, TextPatch.MapCaret(8, p));
    }

    [Fact]
    public void MapCaret_InsideReplacedRange_MovesToEnd()
    {
        var p = TextPatch.Compute("abcXYZdef", "abcQdef");
        Assert.Equal(4, TextPatch.MapCaret(4, p));
        Assert.Equal(4, TextPatch.MapCaret(5, p));
    }

    [Fact]
    public void MapCaret_Negative_ClampedToZero()
    {
        Assert.Equal(0, TextPatch.MapCaret(-3, new TextPatch(0, 0, "x")));
    }

    [Fact]
    public void RandomEdits_AlwaysRoundTrip()
    {
        var rng = new Random(42);
        const string alphabet = "ab\r\n😀x";
        for (var i = 0; i < 500; i++)
        {
            string Make() => new(Enumerable.Range(0, rng.Next(0, 12)).Select(_ => alphabet[rng.Next(alphabet.Length)]).ToArray());
            var a = Make();
            var b = Make();
            RoundTrip(a, b);
        }
    }
}
