using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>RollingFileLogSink redacts secrets in messages, state and exception text before writing.</summary>
public sealed class RollingFileLogSinkRedactionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mdd-v170-" + Guid.NewGuid());

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { /* best effort */ }
    }

    private async Task<string> WriteAndReadAsync(LogEntry entry)
    {
        using var sink = new RollingFileLogSink(_directory, "app.log", 10 * 1024 * 1024, 3);
        await sink.WriteAsync(entry);
        await sink.FlushAsync();
        return File.ReadAllText(sink.CurrentLogFilePath);
    }

    private static LogEntry Entry(string message, Exception? exception = null, IReadOnlyDictionary<string, object?>? state = null) =>
        new(DateTimeOffset.Now, LogLevel.Error, "Test", message, exception, state);

    [Fact]
    public async Task BearerToken_InMessage_IsRedacted()
    {
        var text = await WriteAndReadAsync(Entry("Calling API with Bearer abcdefghijklmnopqrstuvwxyz"));
        Assert.Contains("[REDACTED]", text);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwxyz", text);
    }

    [Fact]
    public async Task ApiKey_InExceptionMessage_IsRedacted()
    {
        var ex = new HttpRequestException("Incorrect API key provided: sk-proj-ABCDEFGHIJKLMNOPQRSTUV");
        var text = await WriteAndReadAsync(Entry("AI request failed", ex));
        Assert.Contains("AI request failed", text);
        Assert.Contains("HttpRequestException", text);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOPQRSTUV", text);
    }

    [Fact]
    public async Task Secret_InState_IsRedacted()
    {
        var state = new Dictionary<string, object?> { ["url"] = "https://x.test/v1?key=AIzaSyABCDEFGHIJKLMNOPQRSTUVWXYZ012345" };
        var text = await WriteAndReadAsync(Entry("request", state: state));
        Assert.DoesNotContain("ABCDEFGHIJKLMNOPQRSTUVWXYZ", text);
        Assert.Contains("?key=[REDACTED]", text);
    }

    [Fact]
    public async Task OrdinaryMessage_IsWrittenUnchanged()
    {
        var text = await WriteAndReadAsync(Entry("Rendered diagram 3 of 7 (flowchart)"));
        Assert.Contains("[Error] [Test] Rendered diagram 3 of 7 (flowchart)", text);
    }

    [Fact]
    public async Task AnthropicKeyHeader_InMessage_IsRedacted()
    {
        var text = await WriteAndReadAsync(Entry("x-api-key: sk-ant-api03-ZYXWVUTSRQPONMLKJIHG"));
        Assert.DoesNotContain("ZYXWVUTSRQPONMLKJIHG", text);
    }
}
