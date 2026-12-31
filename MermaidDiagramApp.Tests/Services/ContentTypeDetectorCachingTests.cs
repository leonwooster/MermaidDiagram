using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Rendering;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Content detection results and content-keyed caching (unchanged text is not re-scanned).
/// </summary>
public class ContentTypeDetectorCachingTests
{
    private const string Flowchart = "graph TD\n    A[Start] --> B[End]";
    private const string MarkdownDoc = "# Title\n\nSome **bold** text.";
    private const string MarkdownWithMermaid = "# Title\n\n```mermaid\ngraph TD\nA-->B\n```";

    [Theory]
    [InlineData(Flowchart, "", ContentType.Mermaid)]
    [InlineData("sequenceDiagram\n  A->>B: hi", "", ContentType.Mermaid)]
    [InlineData("  FLOWCHART LR\nA-->B", "", ContentType.Mermaid)]
    [InlineData(MarkdownDoc, "", ContentType.Markdown)]
    [InlineData(MarkdownWithMermaid, "", ContentType.MarkdownWithMermaid)]
    [InlineData("# Notes\ngraph TD\nA-->B", "", ContentType.MarkdownWithMermaid)]
    [InlineData("just some words", "mmd", ContentType.Mermaid)]
    [InlineData("just some words", ".MD", ContentType.Markdown)]
    [InlineData("just some words", "markdown", ContentType.Markdown)]
    [InlineData("just some words", "", ContentType.Markdown)]
    [InlineData("| a | b |", "", ContentType.Markdown)]
    [InlineData("> quoted", "", ContentType.Markdown)]
    [InlineData("1. first", "", ContentType.Markdown)]
    [InlineData("see [link](http://x)", "", ContentType.Markdown)]
    [InlineData("__strong__", "", ContentType.Markdown)]
    public void DetectContentType_ClassifiesContent(string content, string extension, ContentType expected)
    {
        var detector = new ContentTypeDetector();

        Assert.Equal(expected, detector.DetectContentType(content, extension));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t")]
    public void DetectContentType_BlankContent_IsUnknown(string? content)
    {
        var detector = new ContentTypeDetector();

        Assert.Equal(ContentType.Unknown, detector.DetectContentType(content!, "md"));
        Assert.Equal(0, detector.AnalysisCount);
    }

    [Fact]
    public void MermaidKeyword_BeyondTenthLine_IsNotTreatedAsMermaid()
    {
        var content = string.Concat(Enumerable.Repeat("plain line\n", 10)) + "graph TD\nA-->B";
        var detector = new ContentTypeDetector();

        Assert.Equal(ContentType.Markdown, detector.DetectContentType(content, ""));
    }

    [Fact]
    public void MermaidKeyword_OnTenthLine_IsDetected()
    {
        var content = string.Concat(Enumerable.Repeat("plain line\n", 9)) + "graph TD\nA-->B";
        var detector = new ContentTypeDetector();

        Assert.Equal(ContentType.Mermaid, detector.DetectContentType(content, ""));
    }

    [Fact]
    public void SameContent_IsAnalyzedOnlyOnce()
    {
        var detector = new ContentTypeDetector();

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(ContentType.Mermaid, detector.DetectContentType(Flowchart, "mmd"));
        }

        Assert.Equal(1, detector.AnalysisCount);
    }

    [Fact]
    public void EqualContentInDifferentStringInstance_HitsCache()
    {
        var detector = new ContentTypeDetector();
        detector.DetectContentType(Flowchart, "");

        var copy = new string(Flowchart.ToCharArray());
        Assert.NotSame(Flowchart, copy);
        Assert.Equal(ContentType.Mermaid, detector.DetectContentType(copy, ""));

        Assert.Equal(1, detector.AnalysisCount);
    }

    [Fact]
    public void ChangedContent_IsReanalyzed()
    {
        var detector = new ContentTypeDetector();

        Assert.Equal(ContentType.Mermaid, detector.DetectContentType(Flowchart, ""));
        Assert.Equal(ContentType.MarkdownWithMermaid, detector.DetectContentType("# Heading\n" + Flowchart, ""));

        Assert.Equal(2, detector.AnalysisCount);
    }

    [Fact]
    public void AlternatingBetweenDocuments_UsesCacheForBoth()
    {
        // e.g. switching back and forth between two tabs
        var detector = new ContentTypeDetector();

        for (var i = 0; i < 5; i++)
        {
            detector.DetectContentType(Flowchart, "mmd");
            detector.DetectContentType(MarkdownDoc, "md");
        }

        Assert.Equal(2, detector.AnalysisCount);
    }

    [Fact]
    public void SameContentDifferentExtension_IsCachedSeparately()
    {
        var detector = new ContentTypeDetector();

        Assert.Equal(ContentType.Mermaid, detector.DetectContentType("plain", "mmd"));
        Assert.Equal(ContentType.Markdown, detector.DetectContentType("plain", "md"));
        Assert.Equal(ContentType.Mermaid, detector.DetectContentType("plain", ".MMD"));

        Assert.Equal(2, detector.AnalysisCount);
    }

    [Fact]
    public void LargeDocument_RepeatedDetection_UsesLastResultSlot()
    {
        var large = "# Big\n" + new string('x', ContentTypeDetector.MaxCachedContentLength * 2);
        var detector = new ContentTypeDetector();

        detector.DetectContentType(large, "md");
        detector.DetectContentType(large, "md");

        Assert.Equal(1, detector.AnalysisCount);
    }

    [Fact]
    public void ClearCache_ForcesReanalysis()
    {
        var detector = new ContentTypeDetector();
        detector.DetectContentType(Flowchart, "");

        detector.ClearCache();
        detector.DetectContentType(Flowchart, "");

        Assert.Equal(2, detector.AnalysisCount);
    }

    [Fact]
    public void CacheIsBounded_AndStaysCorrectAfterEviction()
    {
        var detector = new ContentTypeDetector();

        for (var i = 0; i < ContentTypeDetector.MaxCacheEntries * 3; i++)
        {
            Assert.Equal(ContentType.Mermaid, detector.DetectContentType($"graph TD\nA{i}-->B", ""));
        }

        Assert.Equal(ContentType.Markdown, detector.DetectContentType(MarkdownDoc, ""));
    }

    [Fact]
    public void RegisterDetectionRule_OverridesAndInvalidatesCache()
    {
        var detector = new ContentTypeDetector();
        Assert.Equal(ContentType.Mermaid, detector.DetectContentType(Flowchart, "txt"));

        detector.RegisterDetectionRule(".TXT", _ => ContentType.Markdown);

        Assert.Equal(ContentType.Markdown, detector.DetectContentType(Flowchart, "txt"));
    }

    [Fact]
    public async Task ConcurrentDetection_IsConsistent()
    {
        var detector = new ContentTypeDetector();
        var inputs = new[] { (Flowchart, ContentType.Mermaid), (MarkdownDoc, ContentType.Markdown), (MarkdownWithMermaid, ContentType.MarkdownWithMermaid) };

        var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 300; i++)
            {
                var (content, expected) = inputs[(i + t) % inputs.Length];
                Assert.Equal(expected, detector.DetectContentType(content, ""));
            }
        }));

        await Task.WhenAll(tasks);
    }

    [Fact]
    public void FirstLines_ReturnsUpToRequestedLineCount()
    {
        Assert.Equal("a\nb", ContentTypeDetector.FirstLines("a\nb\nc", 2).ToString());
        Assert.Equal("a\nb\nc", ContentTypeDetector.FirstLines("a\nb\nc", 10).ToString());
        Assert.Equal(string.Empty, ContentTypeDetector.FirstLines("\nb", 1).ToString());
    }
}
