using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source to check the v1.2.0
/// wiring: session restore before requested files, session saved on close before teardown,
/// a single multi-file watcher, no hardcoded dark preview theme or chrome colours, and the
/// export / theme entry points in the XAML.
/// </summary>
public class V120WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    [Fact]
    public void Loaded_StartsSessionRestore_AfterContentLoaded_KeepsStartupOrder()
    {
        var loaded = ExtractBody(Source("MainWindow.xaml.cs"), "private async void MainWindow_Loaded(");

        var contentLoaded = loaded.IndexOf("_contentLoadedTcs.TrySetResult();", StringComparison.Ordinal);
        var restore = loaded.IndexOf("RestoreSessionAsync()", StringComparison.Ordinal);
        var webView = loaded.IndexOf("InitializeWebViewAsync()", StringComparison.Ordinal);
        Assert.True(contentLoaded >= 0 && restore > contentLoaded, "Session restore must start once the content (XamlRoot) is loaded");
        Assert.True(webView > restore, "Session restore runs in parallel with WebView2 initialization, not after it");
    }

    [Fact]
    public void ExternalFiles_WaitForSessionRestore()
    {
        var open = ExtractBody(Source("MainWindow.CommandLine.cs"), "internal async void OpenExternalFiles(");

        var contentLoaded = open.IndexOf("await _contentLoadedTcs.Task;", StringComparison.Ordinal);
        var session = open.IndexOf("await _sessionRestoredTcs.Task;", StringComparison.Ordinal);
        var core = open.IndexOf("OpenExternalFilesCoreAsync(", StringComparison.Ordinal);
        Assert.True(contentLoaded >= 0 && session > contentLoaded && core > session);
    }

    [Fact]
    public void RestoreSession_AlwaysReleasesWaitingFiles()
    {
        var source = Source("MainWindow.Session.cs");
        var restore = ExtractBody(source, "private async Task RestoreSessionAsync(");

        Assert.Contains("finally", restore);
        Assert.Contains("_sessionRestoredTcs.TrySetResult();", restore.Substring(restore.IndexOf("finally", StringComparison.Ordinal)));
        Assert.Contains("if (!_isSessionOwner)", restore);
        Assert.Contains("SessionService.Plan(", restore);
        Assert.Contains("SessionService.MergeWithRequestedFiles(", restore);
    }

    [Fact]
    public void Closed_SavesSessionBeforeCleanup()
    {
        var closed = ExtractBody(Source("MainWindow.xaml.cs"), "private void MainWindow_Closed(");

        var session = closed.IndexOf("SaveSessionNow();", StringComparison.Ordinal);
        var cleanup = closed.IndexOf("CleanupOnClose()", StringComparison.Ordinal);
        Assert.True(session >= 0 && session < cleanup, "The session must be written before the window is torn down");
        Assert.Contains("SaveEditorViewSettings();", closed);
    }

    [Fact]
    public void App_OnlyPrimaryWindowOwnsTheSession()
    {
        var app = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "App.xaml.cs"));

        Assert.Contains("ConfigureSession(", app);
        Assert.Contains("singleInstance.IsPrimary && !startupArgs.NewWindow", app);
        Assert.True(app.IndexOf("ConfigureSession(", StringComparison.Ordinal) < app.IndexOf("_window.Activate();", StringComparison.Ordinal),
            "The session owner flag must be set before the window loads");
    }

    [Fact]
    public void Exit_GoesThroughUnsavedChangesPrompt()
    {
        var exit = ExtractBody(Source("MainWindow.FileOps.cs"), "private async void Exit_Click(");

        Assert.Contains("ConfirmCloseWithUnsavedChangesAsync()", exit);
        Assert.Contains("Close();", exit);
        Assert.Contains("args.Cancel = true;", ExtractBody(Source("MainWindow.Session.cs"), "private async void AppWindow_Closing("));
    }

    [Fact]
    public void OnlyOneWatcherImplementation_WatchesAllTabs()
    {
        var fileOps = Source("MainWindow.FileOps.cs");
        Assert.DoesNotContain("new FileSystemWatcher", fileOps);
        Assert.DoesNotContain("_fileWatcher", Source("MainWindow.xaml.cs"));

        var watch = Source("MainWindow.FileWatch.cs");
        Assert.Contains("SetWatchedFiles(_tabService.Tabs", watch);
        Assert.Contains("ReloadDecision.Decide(", watch);
        Assert.Contains("RequestCheckAll()", watch);

        var mainWindowFiles = Directory.GetFiles(Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!, "MainWindow*.cs");
        Assert.All(mainWindowFiles, f => Assert.DoesNotContain("new FileSystemWatcher", File.ReadAllText(f)));
    }

    [Fact]
    public void PreviewTheme_IsNoLongerHardcodedDark()
    {
        Assert.DoesNotContain("ThemeMode.Dark", Source("MainWindow.WebView.cs"));
        Assert.DoesNotContain("ThemeMode.Dark", Source("MainWindow.RenderMode.cs"));
        Assert.Contains("Theme = PreviewTheme", Source("MainWindow.WebView.cs"));
    }

    [Fact]
    public void Chrome_UsesThemeTokens_NotHardcodedColours()
    {
        var xaml = Source("MainWindow.xaml");

        Assert.DoesNotMatch(new Regex(@"(Background|Foreground|Fill|BorderBrush)=""#[0-9A-Fa-f]{3,8}"""), xaml);
        Assert.DoesNotMatch(new Regex(@"(Background|Foreground)=""(White|Black)"""), xaml);
    }

    [Fact]
    public void Xaml_HasExportSplitButton_ThemeToggle_ThemeMenu_AndExternalChangeBar()
    {
        var xaml = Source("MainWindow.xaml");

        Assert.Contains("<SplitButton x:Name=\"ExportSplitButton\"", xaml);
        Assert.Contains("x:Name=\"ThemeToggleButton\"", xaml);
        Assert.Contains("GroupName=\"AppTheme\"", xaml);
        Assert.Contains("x:Name=\"ExternalChangeInfoBar\"", xaml);
        Assert.Contains("Click=\"ExportPdf_Click\"", xaml);
        Assert.Contains("Click=\"ExportHtml_Click\"", xaml);
        Assert.Contains("x:Name=\"ExportToWordMenuItem\"", xaml);
        Assert.Contains("Tag=\"custom\" Click=\"ExportPng_Click\"", xaml);
    }

    [Fact]
    public void PngExport_UsesVectorRasterizerFirst()
    {
        var export = Source("MainWindow.Export.cs");
        var png = ExtractBody(export, "private async Task<StorageFile?> ExportDiagramPngAsync(");

        var vector = png.IndexOf("_diagramExportService.RasterizeSvgToPngAsync(", StringComparison.Ordinal);
        var screenshot = png.IndexOf("ExportPngScreenshotFallbackAsync(", StringComparison.Ordinal);
        Assert.True(vector >= 0 && screenshot > vector, "The screenshot is only a fallback after vector rasterization");
    }

    [Fact]
    public void Pdf_UsesPrintToPdf_WithBackgrounds_NoHeaders()
    {
        var pdf = ExtractBody(Source("MainWindow.Export.cs"), "private async Task<StorageFile?> ExportPdfAsync(");

        Assert.Contains("PrintToPdfAsync(", pdf);
        Assert.Contains("ShouldPrintBackgrounds = true", pdf);
        Assert.Contains("ShouldPrintHeaderAndFooter = false", pdf);
        Assert.Contains("WithLightExportRenderAsync(", pdf);
    }

    [Fact]
    public void Renderer_ExposesThemeZoomAndExportHooks()
    {
        var html = Source(Path.Combine("Assets", "UnifiedRenderer.html"));

        Assert.Contains("window.setAppTheme = function", html);
        Assert.Contains("window.setPreviewZoom = function", html);
        Assert.Contains("window.getExportSvg = function", html);
        Assert.Contains("window.getExportDocument = function", html);
        Assert.Contains("window.setPrintStyles = function", html);
        Assert.Contains("type: 'previewZoom'", html);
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

    private static string ExtractBody(string source, string signatureStart)
    {
        var start = source.IndexOf(signatureStart, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{signatureStart}' not found");

        var open = source.IndexOf('{', start);
        var depth = 1;
        var i = open + 1;
        while (i < source.Length && depth > 0)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}') depth--;
            i++;
        }

        return source.Substring(open + 1, i - open - 2);
    }
}
