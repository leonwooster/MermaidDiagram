using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>LogSanitizer.RedactSecrets: pattern-only redaction; Sanitize is unchanged.</summary>
public sealed class LogSanitizerRedactSecretsTests
{
    private const string R = AiSecretRedactor.Placeholder;

    [Fact]
    public void Null_ReturnsEmpty() => Assert.Equal("", LogSanitizer.RedactSecrets(null));

    [Fact]
    public void PlainText_IsUnchanged() => Assert.Equal("Opened file C:\\docs\\a.md", LogSanitizer.RedactSecrets("Opened file C:\\docs\\a.md"));

    [Theory]
    [InlineData("Request failed: Bearer abcdefghijklmnop")]
    [InlineData("OpenAI said: Incorrect API key provided: sk-proj-ABCDEFGHIJKLMNOPQRST")]
    [InlineData("Anthropic: sk-ant-api03-ABCDEFGHIJKLMNOPQRST")]
    [InlineData("Gemini: AIzaSyABCDEFGHIJKLMNOPQRSTUVWXYZ0123456")]
    [InlineData("headers x-api-key: ABCDEFGHIJKLMNOP")]
    [InlineData("GET https://x.test/models?key=ABCDEFGHIJKLMNOP")]
    [InlineData("{\"apiKey\":\"ABCDEFGHIJKLMNOP\"}")]
    public void Secrets_AreRedacted(string text)
    {
        var result = LogSanitizer.RedactSecrets(text);
        Assert.Contains(R, result);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOP", result);
    }

    [Fact]
    public void DoesNotTruncateLongText()
    {
        var text = new string('x', 5000);
        Assert.Equal(5000, LogSanitizer.RedactSecrets(text).Length);
    }

    [Fact]
    public void DoesNotReplaceSvg()
    {
        var text = "<svg><g/></svg>";
        Assert.Equal(text, LogSanitizer.RedactSecrets(text));
    }

    [Fact]
    public void Sanitize_IsUnchanged_DoesNotRedact()
    {
        // Sanitize keeps its v1.6 behaviour (SVG placeholder + truncation only).
        Assert.Equal("Bearer abcdefghijklmnop", LogSanitizer.Sanitize("Bearer abcdefghijklmnop"));
        Assert.Equal("abc...", LogSanitizer.Sanitize("abcdef", 3));
    }

    [Fact]
    public void MultilineExceptionText_AllLinesRedacted()
    {
        var text = "System.Net.Http.HttpRequestException: bad sk-AAAAAAAAAAAAAAAAAAAAAA\n   at X.Y()\n Authorization: Bearer BBBBBBBBBBBBBBBB";
        var result = LogSanitizer.RedactSecrets(text);
        Assert.DoesNotContain("AAAAAAAAAAAAAAAA", result);
        Assert.DoesNotContain("BBBBBBBBBBBBBBBB", result);
        Assert.Contains("at X.Y()", result);
    }
}
