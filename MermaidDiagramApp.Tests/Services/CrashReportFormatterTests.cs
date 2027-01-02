using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0.1: unhandled and startup exceptions are written to app.log with type, HRESULT, message, inner
/// exceptions and stack traces (CrashReportFormatter), and App hooks every unhandled-exception source.
/// </summary>
public class CrashReportFormatterTests
{
    [Theory]
    [InlineData(unchecked((int)0x802B000A), "0x802B000A")]
    [InlineData(unchecked((int)0x80004003), "0x80004003")]
    [InlineData(0, "0x00000000")]
    public void FormatHResult_IsUnsignedUpperHex(int hresult, string expected)
    {
        Assert.Equal(expected, CrashReportFormatter.FormatHResult(hresult));
    }

    [Fact]
    public void Format_ListsSourceTypeHResultMessageAndStackTrace()
    {
        var ex = Thrown(() => throw new InvalidOperationException("boom"));

        var report = CrashReportFormatter.Format("OnLaunched", ex, isTerminating: true);

        Assert.StartsWith("Unhandled exception (OnLaunched) - the app is terminating", report);
        Assert.Contains("Exception: System.InvalidOperationException (HResult 0x80131509)", report);
        Assert.Contains("Message: boom", report);
        Assert.Contains("Stack trace:", report);
        Assert.Contains(nameof(Format_ListsSourceTypeHResultMessageAndStackTrace), report);
    }

    [Fact]
    public void Format_WalksTheInnerExceptionChain_WithEachHResult()
    {
        // The WinUI shape: a XAML parse failure (0x802B000A) wrapping the handler's NullReferenceException
        var inner = Thrown(() => throw new NullReferenceException("Object reference not set to an instance of an object."));
        var outer = new COMException("XAML parsing failed", inner) { HResult = unchecked((int)0x802B000A) };

        var report = CrashReportFormatter.Format("Application.UnhandledException (UI thread)", outer);

        Assert.Contains("Exception: System.Runtime.InteropServices.COMException (HResult 0x802B000A)", report);
        Assert.Contains("Message: XAML parsing failed", report);
        Assert.Contains("  Inner exception: System.NullReferenceException (HResult 0x80004003)", report);
        Assert.Contains("  Message: Object reference not set", report);
        Assert.True(report.IndexOf("COMException", StringComparison.Ordinal) < report.IndexOf("NullReferenceException", StringComparison.Ordinal));
        Assert.DoesNotContain("terminating", report);
    }

    [Fact]
    public void Format_ListsEveryAggregateInnerException()
    {
        var aggregate = new AggregateException(new IOException("disk"), new TimeoutException("slow"));

        var report = CrashReportFormatter.Format("TaskScheduler.UnobservedTaskException", aggregate);

        Assert.Contains("Inner exception: System.IO.IOException", report);
        Assert.Contains("Message: disk", report);
        Assert.Contains("Inner exception: System.TimeoutException", report);
        Assert.Contains("Message: slow", report);
        Assert.Contains("Stack trace: (none)", report);
    }

    [Fact]
    public void Format_IncludesTheReportedMessage_OnlyWhenItDiffers()
    {
        var ex = new InvalidOperationException("same");

        Assert.DoesNotContain("Reported message", CrashReportFormatter.Format("s", ex, "same"));
        Assert.Contains("Reported message: XAML parsing failed [Line: 12 Position: 5]",
            CrashReportFormatter.Format("s", ex, "XAML parsing failed [Line: 12 Position: 5]"));
    }

    [Fact]
    public void Format_WithoutAnException_StillReportsSourceAndMessage()
    {
        var report = CrashReportFormatter.Format("AppDomain.UnhandledException", null, "a non-Exception object", isTerminating: true);

        Assert.Contains("(AppDomain.UnhandledException)", report);
        Assert.Contains("Reported message: a non-Exception object", report);
        Assert.Contains("(no exception object)", report);
        Assert.Equal("Unhandled exception (unknown source)\n(no exception object)",
            CrashReportFormatter.Format("  ", null).Replace("\r\n", "\n"));
    }

    [Fact]
    public void Format_StopsAtMaxDepth()
    {
        Exception ex = new InvalidOperationException("leaf");
        for (var i = 0; i < CrashReportFormatter.MaxDepth + 5; i++) ex = new InvalidOperationException($"level {i}", ex);

        var report = CrashReportFormatter.Format("deep", ex);

        Assert.Contains("further inner exceptions omitted", report);
        Assert.DoesNotContain("Message: leaf", report);
    }

    // ---------- App.xaml.cs wiring (source scan: App can't be constructed in unit tests) ----------

    [Fact]
    public void App_HooksAllUnhandledExceptionSources_BeforeServicesAreBuilt()
    {
        var app = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "App.xaml.cs"));

        var hooks = Body(app, "private void HookUnhandledExceptionLogging(");
        Assert.Contains("this.UnhandledException +=", hooks);
        Assert.Contains("AppDomain.CurrentDomain.UnhandledException +=", hooks);
        Assert.Contains("TaskScheduler.UnobservedTaskException +=", hooks);
        Assert.DoesNotContain("Handled = true", hooks);

        var ctor = Body(app, "public App(");
        var logging = ctor.IndexOf("InitializeLogging();", StringComparison.Ordinal);
        var logger = ctor.IndexOf("_logger = LoggingService.Instance.GetLogger<App>();", StringComparison.Ordinal);
        var hook = ctor.IndexOf("HookUnhandledExceptionLogging();", StringComparison.Ordinal);
        var services = ctor.IndexOf("Services = ConfigureServices();", StringComparison.Ordinal);
        Assert.True(logging >= 0 && logging < logger && logger < hook && hook < services,
            $"InitializeLogging {logging}, logger {logger}, hooks {hook}, ConfigureServices {services}");
    }

    [Fact]
    public void App_OnLaunched_LogsAndFlushesStartupFailures_ThenRethrows()
    {
        var app = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "App.xaml.cs"));

        var launched = Body(app, "protected override void OnLaunched(");
        var window = launched.IndexOf("new MainWindow(", StringComparison.Ordinal);
        var catchAt = launched.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        Assert.True(launched.TrimStart('{', ' ', '\r', '\n').Contains("try") && window > 0 && catchAt > window);
        Assert.Matches(new Regex(@"catch \(Exception ex\)\s*\{\s*LogFatalException\([^;]*isTerminating: true\);\s*throw;\s*\}"), launched);

        var fatal = Body(app, "private void LogFatalException(");
        Assert.Contains("CrashReportFormatter.Format(source, exception, reportedMessage, isTerminating)", fatal);
        Assert.Contains("LoggingService.Instance.Shutdown();", fatal);
        Assert.Contains("LoggingService.Instance.Flush(", fatal);
    }

    private static Exception Thrown(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex;
        }
        throw new InvalidOperationException("did not throw");
    }

    /// <summary>The brace-balanced body that follows the first occurrence of <paramref name="signature"/>.</summary>
    private static string Body(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} not found");
        var open = source.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source.Substring(open, i - open + 1);
        }
        throw new InvalidOperationException($"Unbalanced braces after {signature}");
    }

    private static string FindRepoFile(string folder, string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, folder, fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException($"Could not find {folder}/{fileName}");
    }
}
