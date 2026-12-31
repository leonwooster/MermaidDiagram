using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Full SVG strings must never reach the host log.
/// </summary>
public class LogSanitizerTests
{
    [Fact]
    public void Sanitize_ReplacesCompleteSvgWithPlaceholder()
    {
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><g><rect width=\"10\"/></g></svg>";

        var result = LogSanitizer.Sanitize($"Rendered: {svg} done");

        Assert.Equal($"Rendered: [svg: {svg.Length} chars] done", result);
        Assert.DoesNotContain("<svg", result);
        Assert.DoesNotContain("<rect", result);
    }

    [Fact]
    public void Sanitize_ReplacesUnterminatedSvg()
    {
        var result = LogSanitizer.Sanitize("partial <SVG viewBox=\"0 0 1 1\"><path d=\"M0\"/>", maxLength: 0);

        Assert.StartsWith("partial [svg: ", result);
        Assert.DoesNotContain("<path", result);
    }

    [Fact]
    public void Sanitize_HandlesMultipleSvgs()
    {
        var result = LogSanitizer.Sanitize("<svg>a</svg> and <svg>bb</svg>");

        Assert.Equal("[svg: 12 chars] and [svg: 13 chars]", result);
    }

    [Fact]
    public void Sanitize_TruncatesLongText()
    {
        var result = LogSanitizer.Sanitize(new string('a', 2000), maxLength: 100);

        Assert.Equal(103, result.Length);
        Assert.EndsWith("...", result);
    }

    [Fact]
    public void Sanitize_HugeSvgNeverLeaksEvenWithoutTruncation()
    {
        var svg = "<svg>" + string.Concat(Enumerable.Repeat("<circle r=\"1\"/>", 10_000)) + "</svg>";

        var result = LogSanitizer.Sanitize(svg, maxLength: 0);

        Assert.Equal($"[svg: {svg.Length} chars]", result);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("plain message", "plain message")]
    [InlineData("svg mentioned without markup", "svg mentioned without markup")]
    public void Sanitize_LeavesOrdinaryTextAlone(string? input, string expected)
    {
        Assert.Equal(expected, LogSanitizer.Sanitize(input));
    }
}
