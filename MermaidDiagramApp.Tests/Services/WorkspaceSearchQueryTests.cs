using System.Diagnostics;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for v1.5.0 Search in Workspace: WorkspaceSearchQuery (plain / whole word / regex, invalid
/// regex, timeouts), the WorkspaceIndexService.Search(query) overload (match counting, forwarding
/// equivalence with the v1.4 overload) and excerpt splitting.
/// </summary>
public sealed class WorkspaceSearchQueryTests : IDisposable
{
    private readonly string _root;

    public WorkspaceSearchQueryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "WorkspaceSearchQueryTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static IReadOnlyList<SearchMatch> Matches(WorkspaceSearchQuery query, string line)
    {
        Assert.True(query.TryCreateMatcher(out var matcher, out var error), error);
        return matcher!.FindAll(line);
    }

    private static WorkspaceSearchOutcome SearchText(string text, WorkspaceSearchQuery query, int maxResults = 500)
    {
        var file = new WorkspaceFile("/virtual/doc.md", "doc.md");
        return WorkspaceIndexService.Search(new[] { file }, query, maxResults, readFile: _ => text);
    }

    // ---------- Compile ----------

    [Fact]
    public void TryCompile_EmptyQuery_IsFalseWithoutError()
    {
        Assert.False(new WorkspaceSearchQuery("").TryCompile(out var error));
        Assert.Null(error);
        Assert.True(new WorkspaceSearchQuery("").IsEmpty);
    }

    [Fact]
    public void TryCompile_InvalidRegex_ReportsMessage()
    {
        Assert.False(new WorkspaceSearchQuery("(unclosed", IsRegex: true).TryCompile(out var error));
        Assert.NotNull(error);
        Assert.StartsWith("Invalid regular expression: ", error);
    }

    [Fact]
    public void TryCompile_RegexMetacharacters_AreLiteralInPlainMode()
    {
        Assert.True(new WorkspaceSearchQuery("(unclosed").TryCompile(out var error));
        Assert.Null(error);
        Assert.Single(Matches(new WorkspaceSearchQuery("(unclosed"), "a (unclosed b"));
    }

    [Fact]
    public void RegexTimeout_Is250Milliseconds()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), WorkspaceSearchQuery.RegexTimeout);
    }

    // ---------- Matching ----------

    [Fact]
    public void Plain_IgnoresCaseByDefault_AndFindsAllNonOverlapping()
    {
        var matches = Matches(new WorkspaceSearchQuery("ab"), "AB ab aB abab");
        Assert.Equal(new[] { 0, 3, 6, 9, 11 }, matches.Select(m => m.Index).ToArray());
        Assert.All(matches, m => Assert.Equal(2, m.Length));
        Assert.Equal(2, Matches(new WorkspaceSearchQuery("aa"), "aaaa").Count);
    }

    [Fact]
    public void Plain_CaseSensitive()
    {
        var matches = Matches(new WorkspaceSearchQuery("Gateway", CaseSensitive: true), "gateway Gateway GATEWAY");
        Assert.Equal(8, Assert.Single(matches).Index);
    }

    [Fact]
    public void WholeWord_Plain_RequiresBoundariesOnWordEdges()
    {
        var query = new WorkspaceSearchQuery("cat", WholeWord: true);
        var matches = Matches(query, "cat concat cats cat_x (cat) CAT");
        Assert.Equal(new[] { 0, 23, 28 }, matches.Select(m => m.Index).ToArray());
    }

    [Fact]
    public void WholeWord_QueryEdgeNotWordChar_NoBoundaryNeededThere()
    {
        // "-->" has no word characters, so it matches inside "A-->B"
        Assert.Single(Matches(new WorkspaceSearchQuery("-->", WholeWord: true), "A-->B"));
        // ".md" needs a boundary only after "d"
        var matches = Matches(new WorkspaceSearchQuery(".md", WholeWord: true), "a.md a.mdx");
        Assert.Equal(1, Assert.Single(matches).Index);
    }

    [Fact]
    public void Regex_FindsAllMatches_WithMatchLengths()
    {
        var matches = Matches(new WorkspaceSearchQuery(@"\d+", IsRegex: true), "a1 b22 c333");
        Assert.Equal(new[] { (1, 1), (4, 2), (8, 3) }, matches.Select(m => (m.Index, m.Length)).ToArray());
    }

    [Fact]
    public void Regex_IgnoreCaseUnlessMatchCase()
    {
        Assert.Equal(2, Matches(new WorkspaceSearchQuery("node[a-z]", IsRegex: true), "NodeA nodeb").Count);
        Assert.Single(Matches(new WorkspaceSearchQuery("node[a-z]", CaseSensitive: true, IsRegex: true), "NodeA nodeb"));
    }

    [Fact]
    public void Regex_WholeWord_FiltersMatchesInsideWords()
    {
        var matches = Matches(new WorkspaceSearchQuery("foo", WholeWord: true, IsRegex: true), "foobar foo xfoo");
        Assert.Equal(7, Assert.Single(matches).Index);
    }

    [Theory]
    [InlineData("^")]
    [InlineData("$")]
    [InlineData("x*")]
    [InlineData(@"\b")]
    public void Regex_ZeroLengthMatches_AreSkipped(string pattern)
    {
        Assert.Empty(Matches(new WorkspaceSearchQuery(pattern, IsRegex: true), "abc def"));
        var outcome = SearchText("abc\ndef", new WorkspaceSearchQuery(pattern, IsRegex: true));
        Assert.Empty(outcome.Results);
    }

    [Fact]
    public void Regex_MixedZeroAndNonZeroLength_KeepsRealMatches()
    {
        var matches = Matches(new WorkspaceSearchQuery("x*", IsRegex: true), "axxb x");
        Assert.Equal(new[] { (1, 2), (5, 1) }, matches.Select(m => (m.Index, m.Length)).ToArray());
    }

    // ---------- Search overload ----------

    [Fact]
    public void Search_CountsEveryMatchOnTheLine_HighlightsFirst()
    {
        var outcome = SearchText("x ab ab ab\nnone\nab", new WorkspaceSearchQuery("ab"));

        Assert.Equal(2, outcome.Results.Count);
        var first = outcome.Results[0];
        Assert.Equal(1, first.LineNumber);
        Assert.Equal(3, first.Column);
        Assert.Equal(2, first.MatchLength);
        Assert.Equal(3, first.MatchCountOnLine);
        Assert.Equal(1, outcome.Results[1].MatchCountOnLine);
        Assert.Equal(4, outcome.TotalMatches);
        Assert.Equal(1, outcome.FilesWithMatches);
    }

    [Fact]
    public void Search_RegexMatchLength_IsTheMatchedText()
    {
        var outcome = SearchText("call Gateway.retry()", new WorkspaceSearchQuery(@"Gate\w+", IsRegex: true));
        var result = Assert.Single(outcome.Results);
        Assert.Equal(6, result.Column);
        Assert.Equal(7, result.MatchLength);
        Assert.Equal(new ExcerptParts("call ", "Gateway", ".retry()"), WorkspaceIndexService.SplitExcerpt(result));
    }

    [Fact]
    public void Search_InvalidRegex_FindsNothing()
    {
        var outcome = SearchText("anything", new WorkspaceSearchQuery("[", IsRegex: true));
        Assert.Empty(outcome.Results);
        Assert.Equal(0, outcome.FilesSearched);
        Assert.Equal(0, outcome.TotalMatches);
    }

    [Fact]
    public void Search_CatastrophicRegex_TimesOutAndSkipsOnlyThatFile()
    {
        var evil = Write("evil.md", new string('a', 50_000) + "!");
        var good = Write("good.md", "aaa\n");
        var files = WorkspaceIndexService.IndexFiles(_root);

        var stopwatch = Stopwatch.StartNew();
        var outcome = WorkspaceIndexService.Search(files, new WorkspaceSearchQuery("(a+)+$", IsRegex: true));
        stopwatch.Stop();

        Assert.Equal(1, outcome.TimedOutFiles);
        var result = Assert.Single(outcome.Results);
        Assert.Equal(good, result.FullPath);
        Assert.DoesNotContain(outcome.Results, r => r.FullPath == evil);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public void Search_Truncates_AtMaxRows_CountingMatchesOfReturnedRowsOnly()
    {
        var outcome = SearchText("hit hit\nhit\nhit\nhit", new WorkspaceSearchQuery("hit"), maxResults: 2);
        Assert.Equal(2, outcome.Results.Count);
        Assert.True(outcome.IsTruncated);
        Assert.Equal(3, outcome.TotalMatches);
    }

    [Fact]
    public void Search_WholeWordAcrossFiles()
    {
        Write("a.md", "Gateway\nGateways");
        Write("b.md", "the gateway calls");
        var outcome = WorkspaceIndexService.Search(WorkspaceIndexService.IndexFiles(_root), new WorkspaceSearchQuery("gateway", WholeWord: true));

        Assert.Equal(new[] { ("a.md", 1), ("b.md", 1) }, outcome.Results.Select(r => (r.RelativePath, r.LineNumber)).ToArray());
        Assert.Equal(2, outcome.FilesWithMatches);
        Assert.Equal(2, outcome.FilesSearched);
    }

    [Fact]
    public void Search_NullQuery_FindsNothing()
    {
        var outcome = WorkspaceIndexService.Search(Array.Empty<WorkspaceFile>(), (WorkspaceSearchQuery)null!);
        Assert.Empty(outcome.Results);
    }

    [Fact]
    public void BoolOverload_ForwardsWithIdenticalResults()
    {
        Write("a.md", "Mermaid here\n  indented mermaid MERMAID\nnothing");
        Write("docs/b.md", "no\nmermaid");
        Write("big.md", new string('x', 2000) + " mermaid");
        var files = WorkspaceIndexService.IndexFiles(_root);

        foreach (var caseSensitive in new[] { false, true })
        {
            var legacy = WorkspaceIndexService.Search(files, "mermaid", caseSensitive, maxResults: 3, maxFileBytes: 1000);
            var modern = WorkspaceIndexService.Search(files, new WorkspaceSearchQuery("mermaid", caseSensitive), maxResults: 3, maxFileBytes: 1000);

            Assert.Equal(modern.Results, legacy.Results);
            Assert.Equal(modern.FilesSearched, legacy.FilesSearched);
            Assert.Equal(modern.FilesWithMatches, legacy.FilesWithMatches);
            Assert.Equal(modern.SkippedLargeFiles, legacy.SkippedLargeFiles);
            Assert.Equal(modern.IsTruncated, legacy.IsTruncated);
            Assert.Equal(modern.TotalMatches, legacy.TotalMatches);
        }
    }

    [Fact]
    public void Search_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => WorkspaceIndexService.Search(
            new[] { new WorkspaceFile("/x.md", "x.md") }, new WorkspaceSearchQuery("x"), cancellationToken: cts.Token));
    }

    // ---------- Excerpt split ----------

    [Fact]
    public void SplitExcerpt_ShortLine_TrimsIndentation()
    {
        var parts = WorkspaceIndexService.SplitExcerpt("\t  the Gateway calls  ", 7, 7);
        Assert.Equal(new ExcerptParts("the ", "Gateway", " calls"), parts);
    }

    [Fact]
    public void SplitExcerpt_LongLine_MatchesMakeExcerpt()
    {
        var line = new string('a', 300) + "NEEDLE" + new string('b', 300);
        var parts = WorkspaceIndexService.SplitExcerpt(line, 300, 6);

        Assert.Equal("NEEDLE", parts.Match);
        Assert.StartsWith("…", parts.Before);
        Assert.EndsWith("…", parts.After);
        Assert.Equal(WorkspaceIndexService.MakeExcerpt(line, 300, 6), parts.Before + parts.Match + parts.After);
    }

    [Fact]
    public void SplitExcerpt_MatchAtLineStart()
    {
        Assert.Equal(new ExcerptParts("", "abc", " def"), WorkspaceIndexService.SplitExcerpt("abc def", 0, 3));
    }

    [Fact]
    public void SplitExcerpt_MatchCutByShortening_NeverIncludesEllipsis()
    {
        var line = new string('a', 100) + new string('X', 400);
        var parts = WorkspaceIndexService.SplitExcerpt(line, 100, 400);

        Assert.DoesNotContain("…", parts.Match);
        Assert.All(parts.Match, c => Assert.Equal('X', c));
        Assert.Equal(WorkspaceIndexService.MakeExcerpt(line, 100, 400), parts.Before + parts.Match + parts.After);
    }

    [Fact]
    public void SplitExcerpt_FromResult_UsesStoredPosition()
    {
        var line = "    " + new string('z', 250) + " target " + new string('y', 250);
        var result = Assert.Single(SearchText(line, new WorkspaceSearchQuery("target")).Results);

        var parts = WorkspaceIndexService.SplitExcerpt(result);
        Assert.Equal("target", parts.Match);
        Assert.Equal(result.Excerpt, parts.Before + parts.Match + parts.After);
    }

    [Fact]
    public void SplitExcerpt_ResultWithoutPosition_ShowsWholeExcerptAsBefore()
    {
        var result = new WorkspaceSearchResult("/a.md", "a.md", 1, 1, 3, "abc def");
        Assert.Equal(new ExcerptParts("abc def", "", ""), WorkspaceIndexService.SplitExcerpt(result));
        Assert.Equal(1, result.MatchCountOnLine);
    }
}
