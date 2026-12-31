using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Spec §3.1.6: known secrets (raw, URL-encoded, JSON-escaped) and the seven credential patterns.</summary>
public sealed class AiSecretRedactorTests
{
    private const string R = AiSecretRedactor.Placeholder;

    [Fact]
    public void Null_ReturnsEmpty() => Assert.Equal("", AiSecretRedactor.Redact(null));

    [Fact]
    public void Empty_ReturnsEmpty() => Assert.Equal("", AiSecretRedactor.Redact(""));

    [Theory]
    [InlineData("Rendered 3 diagrams in 120 ms")]
    [InlineData("flowchart TD\n  A-->B")]
    [InlineData("The token count was 42")]
    [InlineData("Task-scheduler started")]
    public void OrdinaryText_IsUnchanged(string text) => Assert.Equal(text, AiSecretRedactor.Redact(text));

    [Fact]
    public void KnownSecret_IsReplaced()
    {
        var result = AiSecretRedactor.Redact("key was my-custom-secret-value!", new[] { "my-custom-secret-value" });
        Assert.Equal("key was " + R + "!", result);
    }

    [Fact]
    public void KnownSecret_UrlEncodedForm_IsReplaced()
    {
        var secret = "abc/def+ghi=jkl";
        var result = AiSecretRedactor.Redact("url: https://x.test/p/" + Uri.EscapeDataString(secret) + "/end", new[] { secret });
        Assert.DoesNotContain(Uri.EscapeDataString(secret), result);
        Assert.Contains(R, result);
    }

    [Fact]
    public void KnownSecret_LowercasePercentForm_IsReplaced()
    {
        var secret = "abc/def+ghi=jkl";
        var lower = "abc%2fdef%2bghi%3djkl";
        Assert.DoesNotContain(lower, AiSecretRedactor.Redact("x " + lower, new[] { secret }));
    }

    [Fact]
    public void KnownSecret_JsonEscapedForm_IsReplaced()
    {
        var secret = "pa\"ss\\word<123>";
        var escaped = System.Text.Json.JsonSerializer.Serialize(secret).Trim('"');
        var result = AiSecretRedactor.Redact("{\"echo\":\"" + escaped + "\"}", new[] { secret });
        Assert.DoesNotContain(escaped, result);
        Assert.Contains(R, result);
    }

    [Fact]
    public void KnownSecret_SlashEscapedForm_IsReplaced()
    {
        var result = AiSecretRedactor.Redact("{\"k\":\"ab\\/cdefghij\"}", new[] { "ab/cdefghij" });
        Assert.DoesNotContain("cdefghij", result);
    }

    [Fact]
    public void ShortKnownSecret_IsIgnored()
    {
        Assert.Equal("the cat sat", AiSecretRedactor.Redact("the cat sat", new[] { "cat" }));
    }

    [Fact]
    public void NullAndEmptyKnownSecrets_AreIgnored()
    {
        Assert.Equal("hello world", AiSecretRedactor.Redact("hello world", new string[] { null!, "", "   " }));
    }

    [Fact]
    public void MultipleKnownSecrets_AllReplaced()
    {
        var result = AiSecretRedactor.Redact("first-secret-1 and second-secret-2", new[] { "first-secret-1", "second-secret-2" });
        Assert.Equal(R + " and " + R, result);
    }

    [Theory]
    [InlineData("Incorrect API key provided: sk-abcdefghijklmnopqrstuvwx.")]
    [InlineData("Incorrect API key provided: sk-proj-ABCDEFGHIJKLMNOP_qrstuv-wxyz.")]
    [InlineData("bad key SK-ABCDEFGHIJKLMNOPQRSTUV")]
    public void OpenAiKeys_AreRedacted(string text)
    {
        var result = AiSecretRedactor.Redact(text);
        Assert.Contains(R, result);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOP", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnthropicKey_IsRedacted()
    {
        var result = AiSecretRedactor.Redact("invalid x-api-key sk-ant-api03-AbCdEfGhIjKlMnOpQrStUv");
        Assert.DoesNotContain("AbCdEfGhIjKlMnOp", result);
    }

    [Fact]
    public void GoogleKey_IsRedacted()
    {
        var result = AiSecretRedactor.Redact("API key not valid: AIzaSyD-0123456789abcdefghijklmnopqrstu");
        Assert.DoesNotContain("0123456789abcdefghij", result);
        Assert.Contains(R, result);
    }

    [Fact]
    public void ShortSkPrefix_IsNotRedacted()
    {
        Assert.Equal("use sk-short here", AiSecretRedactor.Redact("use sk-short here"));
    }

    [Theory]
    [InlineData("Authorization: Bearer abcdefgh12345678")]
    [InlineData("header bearer eyJhbGciOiJIUzI1NiJ9.payload.sig")]
    public void BearerTokens_AreRedacted_KeepingScheme(string text)
    {
        var result = AiSecretRedactor.Redact(text);
        Assert.Contains("earer " + R, result);
        Assert.DoesNotContain("abcdefgh12345678", result);
        Assert.DoesNotContain("payload", result);
    }

    [Theory]
    [InlineData("x-api-key: supersecretvalue", "supersecretvalue")]
    [InlineData("x-goog-api-key=zzzzzzzzzz", "zzzzzzzzzz")]
    [InlineData("api_key = \"hunter22hunter\"", "hunter22hunter")]
    [InlineData("apikey:qwertyuiop", "qwertyuiop")]
    [InlineData("Authorization: Basic dXNlcjpwYXNz", "dXNlcjpwYXNz")]
    public void HeaderAssignments_AreRedacted(string text, string secret)
    {
        var result = AiSecretRedactor.Redact(text);
        Assert.DoesNotContain(secret, result);
        Assert.Contains(R, result);
    }

    [Theory]
    [InlineData("https://x.test/v1/models?key=AAAABBBBCCCC&alt=json", "?key=" + R + "&alt=json")]
    [InlineData("GET /x?a=1&api_key=s3cr3t", "&api_key=" + R)]
    [InlineData("GET /x?token=abc", "?token=" + R)]
    [InlineData("GET /x?apikey=abc def", "?apikey=" + R + " def")]
    public void QueryParameters_AreRedacted_KeepingName(string text, string expectedFragment)
    {
        Assert.Contains(expectedFragment, AiSecretRedactor.Redact(text));
    }

    [Theory]
    [InlineData("{\"apiKey\": \"abc123\"}", "{\"apiKey\":\"" + R + "\"}")]
    [InlineData("{\"api_key\":\"x\"}", "{\"api_key\":\"" + R + "\"}")]
    [InlineData("{\"token\" : \"t0k\"}", "{\"token\":\"" + R + "\"}")]
    [InlineData("{\"secret\":\"\"}", "{\"secret\":\"" + R + "\"}")]
    public void JsonSecretProperties_AreRedacted(string text, string expected)
    {
        Assert.Equal(expected, AiSecretRedactor.Redact(text));
    }

    [Fact]
    public void JsonOtherProperties_AreKept()
    {
        Assert.Equal("{\"max_tokens\":100,\"model\":\"gpt\"}", AiSecretRedactor.Redact("{\"max_tokens\":100,\"model\":\"gpt\"}"));
    }

    [Fact]
    public void AlreadyRedactedText_IsStable()
    {
        var once = AiSecretRedactor.Redact("Authorization: Bearer abcdefgh12345678 x-api-key: sk-ant-AAAAAAAAAAAAAAAAAAAA");
        Assert.Equal(once, AiSecretRedactor.Redact(once));
    }

    [Fact]
    public void RedactPatterns_IgnoresKnownSecretsButAppliesPatterns()
    {
        Assert.Equal("plain-custom-value", AiSecretRedactor.RedactPatterns("plain-custom-value"));
        Assert.Contains(R, AiSecretRedactor.RedactPatterns("sk-abcdefghijklmnopqrstuvwx"));
    }

    [Fact]
    public void HugeInput_NeverThrows()
    {
        var text = new string('k', 200_000) + " sk-" + new string('a', 50);
        var result = AiSecretRedactor.Redact(text, new[] { "nonexistent-secret" });
        Assert.DoesNotContain(new string('a', 50), result);
    }
}
