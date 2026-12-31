using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Batched background log writer: non-blocking writes, ordered output, flush/dispose, rotation.
/// </summary>
public sealed class RollingFileLogSinkTests : IDisposable
{
    private readonly string _directory;

    public RollingFileLogSinkTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "LogSinkTests-" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public async Task WriteAsync_CompletesImmediately_AndFlushPersistsInOrder()
    {
        using var sink = new RollingFileLogSink(_directory, "app.log", 10 * 1024 * 1024, 5);

        for (var i = 0; i < 2000; i++)
        {
            var write = sink.WriteAsync(Entry($"message {i}"));
            Assert.True(write.IsCompleted);
        }
        await sink.FlushAsync();

        var lines = File.ReadAllLines(sink.CurrentLogFilePath);
        Assert.Equal(2000, lines.Length);
        for (var i = 0; i < 2000; i++)
        {
            Assert.EndsWith($"message {i}", lines[i]);
        }
    }

    [Fact]
    public void Dispose_WritesQueuedEntries()
    {
        var sink = new RollingFileLogSink(_directory, "app.log", 10 * 1024 * 1024, 5);
        for (var i = 0; i < 100; i++)
        {
            sink.WriteAsync(Entry($"queued {i}"));
        }

        sink.Dispose();

        Assert.Equal(100, File.ReadAllLines(Path.Combine(_directory, "app.log")).Length);
    }

    [Fact]
    public void Dispose_IsIdempotent_AndLaterWritesAreDropped()
    {
        var sink = new RollingFileLogSink(_directory, "app.log", 1024 * 1024, 5);
        sink.WriteAsync(Entry("before"));
        sink.Dispose();
        sink.Dispose();

        var exception = Record.Exception(() => sink.WriteAsync(Entry("after")).Wait());
        Assert.Null(exception);
        Assert.True(sink.Flush(TimeSpan.FromSeconds(5)));

        var lines = File.ReadAllLines(Path.Combine(_directory, "app.log"));
        Assert.Single(lines);
        Assert.EndsWith("before", lines[0]);
    }

    [Fact]
    public void Flush_WithTimeout_ReturnsTrueWhenDrained()
    {
        using var sink = new RollingFileLogSink(_directory, "app.log", 1024 * 1024, 5);
        sink.WriteAsync(Entry("hello"));

        Assert.True(sink.Flush(TimeSpan.FromSeconds(5)));
        Assert.Contains("hello", File.ReadAllText(sink.CurrentLogFilePath));
    }

    [Fact]
    public async Task Format_IncludesLevelCategoryStateAndException()
    {
        using var sink = new RollingFileLogSink(_directory, "app.log", 1024 * 1024, 5);
        var state = new Dictionary<string, object?> { ["renderId"] = 7 };

        await sink.WriteAsync(new LogEntry(DateTimeOffset.Now, LogLevel.Warning, "Cat.Egory", "something", new InvalidOperationException("boom"), state));
        await sink.FlushAsync();

        var text = File.ReadAllText(sink.CurrentLogFilePath);
        Assert.Contains("[Warning] [Cat.Egory] something | renderId=7", text);
        Assert.Contains("InvalidOperationException: boom", text);
    }

    [Fact]
    public async Task ConcurrentWriters_LoseNothing()
    {
        using var sink = new RollingFileLogSink(_directory, "app.log", 50 * 1024 * 1024, 5);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 250; i++)
            {
                sink.WriteAsync(Entry($"t{t}-{i}"));
            }
        })));
        await sink.FlushAsync();

        Assert.Equal(2000, File.ReadAllLines(sink.CurrentLogFilePath).Length);
    }

    [Fact]
    public async Task Rotation_ArchivesFullFile_AndKeepsRetentionLimit()
    {
        using var sink = new RollingFileLogSink(_directory, "app.log", 2048, 2);

        for (var round = 0; round < 6; round++)
        {
            for (var i = 0; i < 20; i++)
            {
                await sink.WriteAsync(Entry($"round {round} line {i} " + new string('x', 40)));
            }
            await sink.FlushAsync();
        }

        var archives = Directory.GetFiles(_directory, "app-*.log");
        Assert.InRange(archives.Length, 1, 2);
        Assert.True(File.Exists(Path.Combine(_directory, "app.log")));
        Assert.Contains("round 5", File.ReadAllText(Path.Combine(_directory, "app.log")));
    }

    [Theory]
    [InlineData("", "app.log", 1, 1)]
    [InlineData("dir", "", 1, 1)]
    [InlineData("dir", "app.log", 0, 1)]
    [InlineData("dir", "app.log", 1, 0)]
    public void Constructor_ValidatesArguments(string dir, string file, long limit, int retained)
    {
        var directory = string.IsNullOrEmpty(dir) ? dir : Path.Combine(_directory, dir);
        Assert.ThrowsAny<ArgumentException>(() => new RollingFileLogSink(directory, file, limit, retained));
    }

    [Fact]
    public void LoggingConfiguration_DefaultsToInformation()
    {
        Assert.Equal(LogLevel.Information, new LoggingConfiguration().MinimumLevel);
    }

    private static LogEntry Entry(string message) =>
        new(DateTimeOffset.Now, LogLevel.Information, "Test", message);
}
