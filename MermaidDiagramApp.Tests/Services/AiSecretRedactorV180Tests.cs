using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Tests.Services;

public class AiSecretRedactorV180Tests
{
    private const string R = AiSecretRedactor.Placeholder;

    [Theory]
    [InlineData("ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8")]
    [InlineData("gho_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8")]
    [InlineData("ghu_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8")]
    [InlineData("ghs_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8")]
    [InlineData("ghr_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8")]
    [InlineData("github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz0123456789ABCDEFGHIJKLMNOPQRS")]
    [InlineData("secret_0123456789abcdefghijABCDEFGHIJ0123456789")]
    [InlineData("ntn_0123456789abcdefghijABCDEFGHIJ0123456789xyz")]
    [InlineData("ATATT3xFfGF0aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789-_=ABCDEF")]
    public void PublishTokens_AreRedacted(string token)
    {
        var result = AiSecretRedactor.RedactPatterns("failed with " + token + " (401)");
        Assert.Equal("failed with " + R + " (401)", result);
    }

    [Theory]
    [InlineData("token=ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8")]
    [InlineData("\"ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8\"")]
    [InlineData("(ntn_0123456789abcdefghijABCDEFGHIJ0123456789xyz)")]
    public void Tokens_InPunctuation_AreRedacted(string text)
    {
        var result = AiSecretRedactor.RedactPatterns(text);
        Assert.DoesNotContain("A1b2C3d4E5f6G7h8", result);
        Assert.DoesNotContain("0123456789abcdefghij", result);
    }

    [Theory]
    [InlineData("The secret_sauce is documented")]
    [InlineData("secret_0123456789")]
    [InlineData("ntn_short_value")]
    [InlineData("ghp_tooShort")]
    [InlineData("flowchart LR\n  ghp_node --> ntn_node\n  ATATT --> B")]
    [InlineData("see ATATTACK docs")]
    [InlineData("mysecret_0123456789abcdefghijABCDEFGHIJ0123456789")]
    [InlineData("Rendered 3 diagrams with GitHub and Notion")]
    public void ProseAndMermaid_AreUnchanged(string text) =>
        Assert.Equal(text, AiSecretRedactor.RedactPatterns(text));

    [Fact]
    public void LowercasePrefixes_AreCaseSensitive()
    {
        const string text = "GHP_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8";
        Assert.Equal(text, AiSecretRedactor.RedactPatterns(text));
    }

    [Fact]
    public void AuthorizationTokenHeader_IsFullyRedacted()
    {
        var result = AiSecretRedactor.RedactPatterns("Authorization: token ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8");
        Assert.DoesNotContain("ghp_", result);
        Assert.Contains(R, result);
    }

    [Fact]
    public void ExistingPatterns_StillWork()
    {
        Assert.Equal("key " + R, AiSecretRedactor.RedactPatterns("key sk-abcdefghijklmnopqrstuvwx"));
        Assert.Equal("Authorization: Bearer " + R, AiSecretRedactor.RedactPatterns("Authorization: Bearer abcdefgh12345678"));
    }

    [Fact]
    public void LogSanitizer_UsesNewPatterns()
    {
        var line = LogSanitizer.RedactSecrets("publish to notion with ntn_0123456789abcdefghijABCDEFGHIJ0123456789xyz failed");
        Assert.Equal("publish to notion with " + R + " failed", line);
    }

    [Fact]
    public void RedactionIsIdempotent()
    {
        var once = AiSecretRedactor.RedactPatterns("ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8 and ATATT3xFfGF0aBcDeFgHiJkLmNoPqRsTuVwXyZ");
        Assert.Equal(once, AiSecretRedactor.RedactPatterns(once));
    }

    [Fact]
    public void MultipleTokens_InOneLine_AreAllRedacted()
    {
        var result = AiSecretRedactor.RedactPatterns("a ghp_A1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q7r8 b secret_0123456789abcdefghijABCDEFGHIJ0123456789 c");
        Assert.Equal("a " + R + " b " + R + " c", result);
    }
}
