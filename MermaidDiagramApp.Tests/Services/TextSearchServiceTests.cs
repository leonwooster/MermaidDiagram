using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Find &amp; replace logic behind the editor's Find &amp; Replace bar.
/// </summary>
public class TextSearchServiceTests
{
    private static int[] Indices(IReadOnlyList<SearchMatch> matches) => matches.Select(m => m.Index).ToArray();

    private static readonly SearchOptions CaseSensitive = new() { CaseSensitive = true };
    private static readonly SearchOptions WholeWord = new() { WholeWord = true };

    #region FindAll

    [Fact]
    public void FindAll_IsCaseInsensitiveByDefault()
    {
        var matches = TextSearchService.FindAll("Foo foo FOO", "foo", SearchOptions.Default);

        Assert.Equal(new[] { 0, 4, 8 }, Indices(matches));
        Assert.All(matches, m => Assert.Equal(3, m.Length));
    }

    [Fact]
    public void FindAll_CaseSensitive_MatchesExactCaseOnly()
    {
        Assert.Equal(new[] { 4 }, Indices(TextSearchService.FindAll("Foo foo FOO", "foo", CaseSensitive)));
        Assert.Equal(new[] { 0 }, Indices(TextSearchService.FindAll("Foo foo FOO", "Foo", CaseSensitive)));
    }

    [Fact]
    public void FindAll_CaseInsensitive_HandlesNonAsciiLetters()
    {
        Assert.Equal(new[] { 0, 4 }, Indices(TextSearchService.FindAll("ÄÖÜ äöü", "äöü")));
    }

    [Fact]
    public void FindAll_WholeWord_RejectsMatchesInsideWords()
    {
        // "concat" and "cat_x" (underscore is a word character) are not whole words
        var matches = TextSearchService.FindAll("cat concat cat_x cat. (cat)", "cat", WholeWord);

        Assert.Equal(new[] { 0, 17, 23 }, Indices(matches));
    }

    [Fact]
    public void FindAll_WholeWord_TreatsDigitsAsWordCharacters()
    {
        Assert.Equal(new[] { 0 }, Indices(TextSearchService.FindAll("v2 v22 2v2", "v2", WholeWord)));
    }

    [Fact]
    public void FindAll_WholeWord_KeepsSearchingAfterRejectedCandidate()
    {
        Assert.Equal(new[] { 5 }, Indices(TextSearchService.FindAll("xfoo foo", "foo", WholeWord)));
    }

    [Fact]
    public void FindAll_WholeWord_OnlyChecksEdgesThatAreWordCharacters()
    {
        // "-x" starts with punctuation, so only the end needs a word boundary
        Assert.Equal(new[] { 1 }, Indices(TextSearchService.FindAll("a-x b-xy", "-x", WholeWord)));
    }

    [Fact]
    public void FindAll_WholeWordAndCaseSensitive_Combine()
    {
        var options = new SearchOptions { CaseSensitive = true, WholeWord = true };

        Assert.Equal(new[] { 0, 8 }, Indices(TextSearchService.FindAll("Cat cat Cat Cats", "Cat", options)));
    }

    [Theory]
    [InlineData("aaaa", "aa", new[] { 0, 2 })]
    [InlineData("aaa", "aa", new[] { 0 })]
    [InlineData("abababa", "aba", new[] { 0, 4 })]
    public void FindAll_MatchesDoNotOverlap(string text, string query, int[] expected)
    {
        Assert.Equal(expected, Indices(TextSearchService.FindAll(text, query)));
    }

    [Theory]
    [InlineData("some text", "")]
    [InlineData("some text", null)]
    [InlineData("", "text")]
    [InlineData(null, "text")]
    [InlineData("short", "much longer query")]
    [InlineData("nothing here", "missing")]
    public void FindAll_EmptyOrMissing_ReturnsNoMatches(string? text, string? query)
    {
        Assert.Empty(TextSearchService.FindAll(text, query, SearchOptions.Default));
    }

    [Fact]
    public void FindAll_NullOptions_UsesDefaults()
    {
        Assert.Equal(new[] { 0, 4 }, Indices(TextSearchService.FindAll("Abc abc", "abc", null)));
    }

    [Fact]
    public void FindAll_FindsMatchesAcrossLinesAndAtTheEnd()
    {
        var matches = TextSearchService.FindAll("end\nmiddle end\nend", "end");

        Assert.Equal(new[] { 0, 11, 15 }, Indices(matches));
        Assert.Equal(18, matches[^1].End);
    }

    #endregion

    #region FindNextIndex / FindPreviousIndex

    private static readonly IReadOnlyList<SearchMatch> ThreeMatches = new[]
    {
        new SearchMatch(2, 3),
        new SearchMatch(10, 3),
        new SearchMatch(20, 3)
    };

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    [InlineData(10, 1)]
    [InlineData(11, 2)]
    [InlineData(20, 2)]
    [InlineData(21, 0)] // past the last match: wraps to the first
    [InlineData(500, 0)]
    public void FindNextIndex_ReturnsFirstMatchAtOrAfterCaret(int caret, int expected)
    {
        Assert.Equal(expected, TextSearchService.FindNextIndex(ThreeMatches, caret));
    }

    [Theory]
    [InlineData(0, 2)] // before the first match: wraps to the last
    [InlineData(2, 2)]
    [InlineData(3, 0)]
    [InlineData(10, 0)]
    [InlineData(11, 1)]
    [InlineData(25, 2)]
    public void FindPreviousIndex_ReturnsLastMatchBeforeCaret(int caret, int expected)
    {
        Assert.Equal(expected, TextSearchService.FindPreviousIndex(ThreeMatches, caret));
    }

    [Fact]
    public void FindNextAndPrevious_NoMatches_ReturnMinusOne()
    {
        Assert.Equal(-1, TextSearchService.FindNextIndex(Array.Empty<SearchMatch>(), 5));
        Assert.Equal(-1, TextSearchService.FindPreviousIndex(Array.Empty<SearchMatch>(), 5));
    }

    [Fact]
    public void FindNextAndPrevious_FromSelectedMatch_MoveToNeighbours()
    {
        // The UI passes the selection end for "next" and the selection start for "previous"
        var selected = ThreeMatches[1];

        Assert.Equal(2, TextSearchService.FindNextIndex(ThreeMatches, selected.End));
        Assert.Equal(0, TextSearchService.FindPreviousIndex(ThreeMatches, selected.Index));
    }

    [Fact]
    public void FindNextAndPrevious_SingleMatch_AlwaysReturnsIt()
    {
        var single = new[] { new SearchMatch(4, 2) };

        Assert.Equal(0, TextSearchService.FindNextIndex(single, 0));
        Assert.Equal(0, TextSearchService.FindNextIndex(single, 6));
        Assert.Equal(0, TextSearchService.FindPreviousIndex(single, 0));
        Assert.Equal(0, TextSearchService.FindPreviousIndex(single, 6));
    }

    #endregion

    #region ReplaceMatch / ReplaceAll

    [Theory]
    [InlineData("hello world", 6, 5, "there", "hello there")]
    [InlineData("hello world", 0, 5, "Hi", "Hi world")]
    [InlineData("hello world", 6, 5, "", "hello ")]
    [InlineData("a.b", 1, 1, "<dot>", "a<dot>b")]
    public void ReplaceMatch_ReplacesOnlyThatMatch(string text, int index, int length, string replacement, string expected)
    {
        Assert.Equal(expected, TextSearchService.ReplaceMatch(text, new SearchMatch(index, length), replacement));
    }

    [Fact]
    public void ReplaceMatch_NullReplacement_RemovesMatch()
    {
        Assert.Equal("ac", TextSearchService.ReplaceMatch("abc", new SearchMatch(1, 1), null));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(2, 5)]
    [InlineData(10, 0)]
    public void ReplaceMatch_OutOfRange_Throws(int index, int length)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TextSearchService.ReplaceMatch("abcd", new SearchMatch(index, length), "x"));
    }

    [Theory]
    [InlineData("a cat and a cat", "cat", "dog", "a dog and a dog", 2)]
    [InlineData("foo bar foo", "foo", "x", "x bar x", 2)]
    [InlineData("a.b.c", ".", "--", "a--b--c", 2)]
    [InlineData("a, b, c", ", ", "", "abc", 2)]
    [InlineData("Cat cat CAT", "cat", "dog", "dog dog dog", 3)]
    [InlineData("aa", "a", "aa", "aaaa", 2)] // replacement containing the query is not re-matched
    public void ReplaceAll_ReturnsNewTextAndCount(string text, string query, string replacement, string expected, int expectedCount)
    {
        var result = TextSearchService.ReplaceAll(text, query, replacement, SearchOptions.Default);

        Assert.Equal(expected, result.Text);
        Assert.Equal(expectedCount, result.Count);
    }

    [Fact]
    public void ReplaceAll_RespectsCaseSensitiveAndWholeWord()
    {
        Assert.Equal(new ReplaceResult("Cat dog CAT", 1), TextSearchService.ReplaceAll("Cat cat CAT", "cat", "dog", CaseSensitive));
        Assert.Equal(new ReplaceResult("dog concat", 1), TextSearchService.ReplaceAll("cat concat", "cat", "dog", WholeWord));
    }

    [Theory]
    [InlineData("nothing here", "missing")]
    [InlineData("some text", "")]
    public void ReplaceAll_NoMatches_ReturnsOriginalTextAndZero(string text, string query)
    {
        var result = TextSearchService.ReplaceAll(text, query, "x");

        Assert.Equal(text, result.Text);
        Assert.Equal(0, result.Count);
    }

    [Fact]
    public void ReplaceAll_IsEquivalentToReplacingEachMatchFromTheEnd()
    {
        const string text = "one two one three one";
        var expected = text;
        foreach (var match in TextSearchService.FindAll(text, "one").Reverse())
        {
            expected = TextSearchService.ReplaceMatch(expected, match, "1");
        }

        Assert.Equal(expected, TextSearchService.ReplaceAll(text, "one", "1").Text);
        Assert.Equal("1 two 1 three 1", expected);
    }

    #endregion

    #region Match counter and positions

    [Theory]
    [InlineData(-1, 0, false, "")]
    [InlineData(-1, 0, true, "No results")]
    [InlineData(2, 12, true, "3 of 12")]
    [InlineData(0, 1, true, "1 of 1")]
    [InlineData(-1, 12, true, "12 results")]
    [InlineData(-1, 1, true, "1 result")]
    [InlineData(12, 12, true, "12 results")]
    public void FormatMatchCounter_DescribesState(int current, int count, bool hasQuery, string expected)
    {
        Assert.Equal(expected, TextSearchService.FormatMatchCounter(current, count, hasQuery));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(2, 0, 2)]
    [InlineData(3, 1, 0)]
    [InlineData(4, 1, 1)]
    [InlineData(7, 2, 0)]
    [InlineData(8, 2, 1)]
    [InlineData(100, 2, 2)]
    public void GetLineAndColumn_CountsEachLineBreakOnce(int index, int expectedLine, int expectedColumn)
    {
        Assert.Equal((expectedLine, expectedColumn), TextSearchService.GetLineAndColumn("ab\ncd\r\nef", index));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(2, 1, 8)]
    [InlineData(1, 99, 5)] // column clamped to the line length
    [InlineData(5, 0, 9)]  // line past the end: end of text
    public void GetIndex_IsInverseOfGetLineAndColumn(int line, int column, int expectedIndex)
    {
        Assert.Equal(expectedIndex, TextSearchService.GetIndex("ab\ncd\r\nef", line, column));
    }

    [Fact]
    public void GetIndex_RoundTripsEveryMatchPosition()
    {
        const string text = "first match\nsecond match here\n\nmatch";
        foreach (var match in TextSearchService.FindAll(text, "match"))
        {
            var (line, column) = TextSearchService.GetLineAndColumn(text, match.Index);
            Assert.Equal(match.Index, TextSearchService.GetIndex(text, line, column));
        }
    }

    #endregion
}
