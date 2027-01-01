using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginLogFilterTests
{
    private const string Id = "acme.sample";
    private DateTimeOffset _now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private PluginLogFilter Filter(Func<string, IEnumerable<string>?>? secrets = null) => new(() => _now, secrets);

    [Fact]
    public void AcceptsLine_WithPluginPrefixAndLevel()
    {
        var decision = Filter().Filter(Id, PluginLogLevel.Warning, "hello");
        Assert.True(decision.Accepted);
        Assert.Equal("[plugin acme.sample] warn: hello", decision.Text);
        Assert.False(decision.IsThrottleNotice);
    }

    [Theory]
    [InlineData(PluginLogLevel.Info, "info")]
    [InlineData(PluginLogLevel.Warning, "warn")]
    [InlineData(PluginLogLevel.Error, "error")]
    public void LevelNames(PluginLogLevel level, string name) =>
        Assert.Contains($" {name}: ", Filter().Filter(Id, level, "x").Text);

    [Fact]
    public void TruncatesTo500Characters()
    {
        var text = PluginLogFilter.Clean(new string('a', 2000));
        Assert.Equal(PluginLogFilter.MaxLineLength + 3, text.Length);
        Assert.EndsWith("...", text);
    }

    [Theory]
    [InlineData("line1\nline2", "line1 line2")]
    [InlineData("a\r\nb", "a  b")]
    [InlineData("tab\there", "tab here")]
    [InlineData("bidi\u202Eevil", "bidi evil")]
    [InlineData("sep\u2028x", "sep x")]
    public void FlattensControlCharacters_NoLogForging(string input, string expected) =>
        Assert.Equal(expected, PluginLogFilter.Clean(input));

    [Fact]
    public void ReplacesSvgMarkup()
    {
        var text = PluginLogFilter.Clean("before <svg width='1'><rect/></svg> after");
        Assert.Contains("[svg:", text);
        Assert.DoesNotContain("<rect", text);
    }

    [Fact]
    public void RedactsKnownSecrets()
    {
        const string secret = "plantuml-token-abcdef123456";
        var decision = Filter(_ => new[] { secret }).Filter(Id, PluginLogLevel.Info, "using " + secret + " now");
        Assert.DoesNotContain(secret, decision.Text);
        Assert.Contains(AiSecretRedactor.Placeholder, decision.Text);
    }

    [Fact]
    public void KnownSecretsAreLookedUpForTheLoggingPlugin()
    {
        string? asked = null;
        Filter(id => { asked = id; return null; }).Filter(Id, PluginLogLevel.Info, "x");
        Assert.Equal(Id, asked);
    }

    [Theory]
    [InlineData("Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("key sk-ant-api03-abcdefghijklmnopqrstuv")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("api_key=supersecretvalue123")]
    public void RedactsCredentialPatterns(string input)
    {
        var text = PluginLogFilter.Clean(input);
        Assert.Contains(AiSecretRedactor.Placeholder, text);
    }

    [Fact]
    public void RedactsBeforeTruncating_SoACutNeverExposesHalfASecret()
    {
        const string secret = "plantuml-token-abcdef123456";
        var input = new string('a', 490) + secret;
        var text = PluginLogFilter.Clean(input, new[] { secret });
        Assert.DoesNotContain("plantuml-tok", text);
    }

    [Fact]
    public void SecretLookupThrowing_StillRedactsPatterns_AndNeverThrows()
    {
        var decision = Filter(_ => throw new InvalidOperationException()).Filter(Id, PluginLogLevel.Info, "Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123");
        Assert.True(decision.Accepted);
        Assert.Contains(AiSecretRedactor.Placeholder, decision.Text);
    }

    [Fact]
    public void RateLimit_20PerSecond_ThenOneThrottleNotice_ThenDropped()
    {
        var filter = Filter();
        for (var i = 0; i < PluginLogFilter.MaxLinesPerSecond; i++)
        {
            Assert.False(filter.Filter(Id, PluginLogLevel.Info, "x" + i).IsThrottleNotice);
        }
        var notice = filter.Filter(Id, PluginLogLevel.Info, "over");
        Assert.True(notice.Accepted);
        Assert.True(notice.IsThrottleNotice);
        Assert.Contains(PluginLogFilter.ThrottledNotice, notice.Text);
        Assert.False(filter.Filter(Id, PluginLogLevel.Info, "more").Accepted);
        Assert.False(filter.Filter(Id, PluginLogLevel.Info, "more").Accepted);
    }

    [Fact]
    public void RateLimit_RefillsOverTime()
    {
        var filter = Filter();
        for (var i = 0; i < 25; i++) filter.Filter(Id, PluginLogLevel.Info, "x");
        Assert.False(filter.Filter(Id, PluginLogLevel.Info, "x").Accepted);
        _now = _now.AddSeconds(1);
        var after = filter.Filter(Id, PluginLogLevel.Info, "back");
        Assert.True(after.Accepted);
        Assert.False(after.IsThrottleNotice);
    }

    [Fact]
    public void RateLimit_IsPerPlugin()
    {
        var filter = Filter();
        for (var i = 0; i < 30; i++) filter.Filter(Id, PluginLogLevel.Info, "x");
        Assert.True(filter.Filter("acme.other", PluginLogLevel.Info, "y").Accepted);
    }

    [Fact]
    public void Reset_ClearsRateLimit()
    {
        var filter = Filter();
        for (var i = 0; i < 30; i++) filter.Filter(Id, PluginLogLevel.Info, "x");
        filter.Reset(Id);
        var decision = filter.Filter(Id, PluginLogLevel.Info, "fresh");
        Assert.True(decision.Accepted);
        Assert.False(decision.IsThrottleNotice);
    }

    [Theory]
    [InlineData(null, "unknown")]
    [InlineData("", "unknown")]
    [InlineData("evil\nid", "evil id")]
    public void PluginId_IsCleaned(string? id, string shown) =>
        Assert.StartsWith($"[plugin {shown}]", Filter().Filter(id, PluginLogLevel.Info, "m").Text);

    [Fact]
    public void NullOrEmptyMessage_IsEmpty()
    {
        Assert.Equal(string.Empty, PluginLogFilter.Clean(null));
        Assert.Equal("[plugin acme.sample] info: ", Filter().Filter(Id, PluginLogLevel.Info, null).Text);
    }

    [Fact]
    public void HugeInput_IsCappedAndStillBounded()
    {
        var text = PluginLogFilter.Clean(new string('z', 5_000_000));
        Assert.True(text.Length <= PluginLogFilter.MaxLineLength + 3);
    }
}
