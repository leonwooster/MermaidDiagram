using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for MarkdownDiffService: the LCS line diff, unified diff text, side-by-side pairing and
/// the themed HTML diff page.
/// </summary>
public sealed class MarkdownDiffServiceTests
{
    private static string Kinds(DiffResult result) =>
        string.Concat(result.Lines.Select(l => l.Kind switch
        {
            DiffLineKind.Added => '+',
            DiffLineKind.Removed => '-',
            _ => ' '
        }));

    /// <summary>Rebuilds both sides from the diff; a correct diff always reproduces the inputs.</summary>
    private static void AssertReconstructs(string left, string right, DiffResult result)
    {
        var leftLines = result.Lines.Where(l => l.Kind != DiffLineKind.Added).Select(l => l.Text);
        var rightLines = result.Lines.Where(l => l.Kind != DiffLineKind.Removed).Select(l => l.Text);
        Assert.Equal(MarkdownDiffService.SplitLines(left), leftLines);
        Assert.Equal(MarkdownDiffService.SplitLines(right), rightLines);

        // Line numbers are consecutive on each side
        Assert.Equal(Enumerable.Range(1, leftLines.Count()), result.Lines.Where(l => l.LeftLineNumber.HasValue).Select(l => l.LeftLineNumber!.Value));
        Assert.Equal(Enumerable.Range(1, rightLines.Count()), result.Lines.Where(l => l.RightLineNumber.HasValue).Select(l => l.RightLineNumber!.Value));
    }

    #region ComputeDiff

    [Fact]
    public void IdenticalFiles_HaveNoChanges()
    {
        const string text = "# Title\n\nSome text\n";

        var result = MarkdownDiffService.ComputeDiff(text, text);

        Assert.False(result.Summary.HasChanges);
        Assert.Equal(new DiffSummary(0, 0, 3, false), result.Summary);
        Assert.All(result.Lines, l => Assert.Equal(DiffLineKind.Unchanged, l.Kind));
        Assert.Equal("HEAD", result.LeftLabel);
        Assert.Equal("Current", result.RightLabel);
    }

    [Fact]
    public void OnlyLineEndingsDiffer_HasNoChanges()
    {
        var result = MarkdownDiffService.ComputeDiff("a\r\nb\r\n", "a\nb\n");

        Assert.False(result.Summary.HasChanges);
    }

    [Fact]
    public void TrailingNewline_DoesNotAddALine()
    {
        Assert.Equal(new[] { "a", "b" }, MarkdownDiffService.SplitLines("a\nb\n"));
        Assert.Equal(new[] { "a", "b", "" }, MarkdownDiffService.SplitLines("a\nb\n\n"));
        Assert.Equal(new[] { "a", "b" }, MarkdownDiffService.SplitLines("a\rb"));
        Assert.Empty(MarkdownDiffService.SplitLines(""));
        Assert.Empty(MarkdownDiffService.SplitLines(null));
    }

    [Fact]
    public void Additions_AreMarkedWithRightLineNumbers()
    {
        const string left = "a\nb\nc\n";
        const string right = "a\nb\nnew 1\nnew 2\nc\n";

        var result = MarkdownDiffService.ComputeDiff(left, right);

        Assert.Equal("  ++ ", Kinds(result));
        var added = result.Lines.Where(l => l.Kind == DiffLineKind.Added).ToList();
        Assert.Equal(new[] { "new 1", "new 2" }, added.Select(l => l.Text));
        Assert.Equal(new int?[] { 3, 4 }, added.Select(l => l.RightLineNumber));
        Assert.All(added, l => Assert.Null(l.LeftLineNumber));
        Assert.Equal(new DiffSummary(2, 0, 3, true), result.Summary);
        AssertReconstructs(left, right, result);
    }

    [Fact]
    public void Removals_AreMarkedWithLeftLineNumbers()
    {
        const string left = "a\nold\nb\n";
        const string right = "a\nb\n";

        var result = MarkdownDiffService.ComputeDiff(left, right);

        Assert.Equal(" - ", Kinds(result));
        var removed = Assert.Single(result.Lines, l => l.Kind == DiffLineKind.Removed);
        Assert.Equal(new DiffLine(DiffLineKind.Removed, 2, null, "old"), removed);
        Assert.Equal(new DiffSummary(0, 1, 2, true), result.Summary);
        AssertReconstructs(left, right, result);
    }

    [Fact]
    public void ChangedLine_IsRemovedThenAdded()
    {
        var result = MarkdownDiffService.ComputeDiff("a\nb\nc", "a\nB\nc");

        Assert.Equal(" -+ ", Kinds(result));
        Assert.Equal("b", result.Lines[1].Text);
        Assert.Equal("B", result.Lines[2].Text);
    }

    [Fact]
    public void MixedEdits_ProduceAMinimalDiff()
    {
        const string left = "# Title\nintro\n```mermaid\ngraph TD\n  A-->B\n```\nold paragraph\nend\n";
        const string right = "# New Title\nintro\n```mermaid\ngraph TD\n  A-->B\n  B-->C\n```\nend\nappendix\n";

        var result = MarkdownDiffService.ComputeDiff(left, right);

        Assert.Equal(new DiffSummary(3, 2, 6, true), result.Summary);
        AssertReconstructs(left, right, result);
    }

    [Fact]
    public void ReorderedBlocks_KeepTheLongestCommonSubsequence()
    {
        const string left = "1\n2\n3\n4\n5\n6\n";
        const string right = "4\n5\n6\n1\n2\n3\n";

        var result = MarkdownDiffService.ComputeDiff(left, right);

        Assert.Equal(3, result.Summary.UnchangedLines);
        Assert.Equal(3, result.Summary.AddedLines);
        Assert.Equal(3, result.Summary.RemovedLines);
        AssertReconstructs(left, right, result);
    }

    [Fact]
    public void BothEmpty_HasNoLines()
    {
        var result = MarkdownDiffService.ComputeDiff("", null);

        Assert.Empty(result.Lines);
        Assert.Equal(new DiffSummary(0, 0, 0, false), result.Summary);
    }

    [Fact]
    public void EmptyLeft_EverythingIsAdded()
    {
        var result = MarkdownDiffService.ComputeDiff("", "a\nb\n");

        Assert.Equal("++", Kinds(result));
        Assert.Equal(new DiffSummary(2, 0, 0, true), result.Summary);
    }

    [Fact]
    public void EmptyRight_EverythingIsRemoved()
    {
        var result = MarkdownDiffService.ComputeDiff("a\nb\n", null);

        Assert.Equal("--", Kinds(result));
        Assert.Equal(new DiffSummary(0, 2, 0, true), result.Summary);
    }

    [Fact]
    public void CustomLabels_AreKept()
    {
        var result = MarkdownDiffService.ComputeDiff("a", "b", "main:readme.md", "readme.md (unsaved)");

        Assert.Equal("main:readme.md", result.LeftLabel);
        Assert.Equal("readme.md (unsaved)", result.RightLabel);
    }

    [Fact]
    public void WhitespaceChanges_AreChanges()
    {
        var result = MarkdownDiffService.ComputeDiff("a\n  b\n", "a\n    b\n");

        Assert.True(result.Summary.HasChanges);
    }

    [Fact]
    public void RandomEdits_AlwaysReconstructBothSides()
    {
        var random = new Random(1234);
        string[] vocabulary = { "a", "b", "c", "d", "# h", "", "```", "x" };
        for (var round = 0; round < 200; round++)
        {
            var left = string.Join("\n", Enumerable.Range(0, random.Next(0, 25)).Select(_ => vocabulary[random.Next(vocabulary.Length)]));
            var right = string.Join("\n", Enumerable.Range(0, random.Next(0, 25)).Select(_ => vocabulary[random.Next(vocabulary.Length)]));

            AssertReconstructs(left, right, MarkdownDiffService.ComputeDiff(left, right));
        }
    }

    [Fact]
    public void LargeFileWithOneChange_IsFastAndExact()
    {
        var lines = Enumerable.Range(0, 50_000).Select(i => $"line {i}").ToArray();
        var changed = (string[])lines.Clone();
        changed[25_000] = "edited";

        var result = MarkdownDiffService.ComputeDiff(string.Join("\n", lines), string.Join("\n", changed));

        Assert.Equal(new DiffSummary(1, 1, 49_999, true), result.Summary);
    }

    [Fact]
    public void HugeRewrite_BeyondTheLcsLimit_IsStillCorrect()
    {
        var left = string.Join("\n", Enumerable.Range(0, 4000).Select(i => $"left {i}"));
        var right = string.Join("\n", Enumerable.Range(0, 4000).Select(i => $"right {i}"));

        var result = MarkdownDiffService.ComputeDiff(left, right);

        Assert.Equal(new DiffSummary(4000, 4000, 0, true), result.Summary);
        AssertReconstructs(left, right, result);
    }

    #endregion

    #region Unified diff

    [Fact]
    public void FormatUnifiedDiff_NoChanges_IsJustTheHeaders()
    {
        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff("a\n", "a\n"));

        Assert.Equal("--- HEAD\n+++ Current\n", text);
    }

    [Fact]
    public void FormatUnifiedDiff_SingleChange_WithContext()
    {
        const string left = "1\n2\n3\n4\n5\n6\n7\n8\n9\n";
        const string right = "1\n2\n3\n4\nfive\n6\n7\n8\n9\n";

        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff(left, right));

        Assert.Equal(
            "--- HEAD\n" +
            "+++ Current\n" +
            "@@ -2,7 +2,7 @@\n" +
            " 2\n 3\n 4\n-5\n+five\n 6\n 7\n 8\n",
            text);
    }

    [Fact]
    public void FormatUnifiedDiff_DistantChanges_AreSeparateHunks()
    {
        var left = string.Join("\n", Enumerable.Range(1, 30)) + "\n";
        var right = left.Replace("\n3\n", "\nthree\n").Replace("\n28\n", "\ntwenty-eight\n");

        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff(left, right));

        Assert.Contains("@@ -1,6 +1,6 @@\n", text);
        Assert.Contains("@@ -25,6 +25,6 @@\n", text);
        Assert.Equal(2, text.Split('\n').Count(l => l.StartsWith("@@")));
    }

    [Fact]
    public void FormatUnifiedDiff_NearbyChanges_MergeIntoOneHunk()
    {
        const string left = "1\n2\n3\n4\n5\n6\n7\n8\n";
        const string right = "1\nTWO\n3\n4\n5\n6\nSEVEN\n8\n";

        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff(left, right));

        Assert.Equal(1, text.Split('\n').Count(l => l.StartsWith("@@")));
        Assert.Contains("@@ -1,8 +1,8 @@\n", text);
    }

    [Fact]
    public void FormatUnifiedDiff_NewFile_UsesZeroStart()
    {
        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff("", "a\nb\n"));

        Assert.Equal("--- HEAD\n+++ Current\n@@ -0,0 +1,2 @@\n+a\n+b\n", text);
    }

    [Fact]
    public void FormatUnifiedDiff_DeletedFile()
    {
        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff("a\n", "", "a.md", "b.md"));

        Assert.Equal("--- a.md\n+++ b.md\n@@ -1 +0,0 @@\n-a\n", text);
    }

    [Fact]
    public void FormatUnifiedDiff_PureInsertion_StartsAfterPrecedingLine()
    {
        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff("a\nb\n", "a\nb\nc\n"), contextLines: 0);

        Assert.Equal("--- HEAD\n+++ Current\n@@ -2,0 +3 @@\n+c\n", text);
    }

    [Fact]
    public void FormatUnifiedDiff_MatchesGitForAMixedEdit()
    {
        // Expected output taken from `git diff --no-index -U3` on the same files
        const string left = "# Title\nintro\n\n```mermaid\ngraph TD\n  A-->B\n```\n\nold paragraph\nend\n";
        const string right = "# New Title\nintro\n\n```mermaid\ngraph TD\n  A-->B\n  B-->C\n```\n\nend\nappendix\n";

        var text = MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff(left, right, "a/doc.md", "b/doc.md"));

        Assert.Equal(
            "--- a/doc.md\n" +
            "+++ b/doc.md\n" +
            "@@ -1,10 +1,11 @@\n" +
            "-# Title\n" +
            "+# New Title\n" +
            " intro\n" +
            " \n" +
            " ```mermaid\n" +
            " graph TD\n" +
            "   A-->B\n" +
            "+  B-->C\n" +
            " ```\n" +
            " \n" +
            "-old paragraph\n" +
            " end\n" +
            "+appendix\n",
            text);
    }

    [Fact]
    public void FormatUnifiedDiff_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => MarkdownDiffService.FormatUnifiedDiff(null!));
    }

    #endregion

    #region Side by side

    [Fact]
    public void SideBySide_PairsRemovalsWithAdditions()
    {
        var result = MarkdownDiffService.ComputeDiff("a\nb\nc\nd\n", "a\nB\nd\nE\n");

        var rows = MarkdownDiffService.BuildSideBySideRows(result);

        Assert.Equal(new[] { "a|a", "b|B", "c|", "d|d", "|E" },
            rows.Select(r => $"{r.Left?.Text}|{r.Right?.Text}"));
        Assert.Same(rows[0].Left, rows[0].Right);
    }

    #endregion

    #region HTML

    [Fact]
    public void RenderHtmlDiff_EscapesFileTextAndLabels()
    {
        var result = MarkdownDiffService.ComputeDiff(
            "<script>alert('x')</script>\n",
            "<img src=x onerror=\"alert(1)\"> & more\n",
            "<b>HEAD</b>",
            "\"Current\"");

        var html = MarkdownDiffService.RenderHtmlDiff(result, isDarkTheme: false);

        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<b>HEAD", html);
        Assert.Contains("&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt;", html);
        Assert.Contains("&lt;img src=x onerror=&quot;alert(1)&quot;&gt; &amp; more", html);
        Assert.Contains("&lt;b&gt;HEAD&lt;/b&gt;", html);
    }

    [Fact]
    public void RenderHtmlDiff_MarksAddedAndRemovedRows()
    {
        var html = MarkdownDiffService.RenderHtmlDiff(MarkdownDiffService.ComputeDiff("a\nold\n", "a\nnew\n"), isDarkTheme: false);

        Assert.Contains("<tr class=\"removed\">", html);
        Assert.Contains("<tr class=\"added\">", html);
        Assert.Contains("<tr class=\"unchanged\">", html);
        Assert.Contains("<span class=\"diff-stat-added\">+1</span>", html);
        Assert.Contains("<span class=\"diff-stat-removed\">−1</span>", html);
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void RenderHtmlDiff_UsesThemePalette()
    {
        var result = MarkdownDiffService.ComputeDiff("a\n", "b\n");

        var dark = MarkdownDiffService.RenderHtmlDiff(result, isDarkTheme: true);
        var light = MarkdownDiffService.RenderHtmlDiff(result, isDarkTheme: false);

        Assert.Contains("<body class=\"dark-theme\">", dark);
        Assert.Contains("--bg: #202020", dark);
        Assert.Contains("<body class=\"light-theme\">", light);
        Assert.Contains("--bg: #ffffff", light);
        Assert.NotEqual(dark, light);
    }

    [Fact]
    public void RenderHtmlDiff_NoChanges_SaysSo()
    {
        var html = MarkdownDiffService.RenderHtmlDiff(MarkdownDiffService.ComputeDiff("same\n", "same\n"), isDarkTheme: true);

        Assert.Contains("No changes.", html);
        Assert.DoesNotContain("<table", html);
    }

    [Fact]
    public void RenderHtmlDiff_SideBySide_HasFillerCells()
    {
        var html = MarkdownDiffService.RenderHtmlDiff(MarkdownDiffService.ComputeDiff("a\n", "a\nb\n"), isDarkTheme: false, sideBySide: true);

        Assert.Contains("side-by-side", html);
        Assert.Contains("class=\"ln filler\"", html);
        Assert.Contains("<td class=\"code added\">b</td>", html);
    }

    #endregion
}
